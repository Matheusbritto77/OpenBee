using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenBee.Agent.Configuration;

namespace OpenBee.Agent.Services;

public sealed class CodexOAuthService
{
    private readonly AgentOptions _options;
    private readonly HttpClient _httpClient;
    private readonly string _tokenStorePath;

    public CodexOAuthService(AgentOptions options, HttpClient httpClient, string baseDirectory)
    {
        _options = options;
        _httpClient = httpClient;

        var tokenPath = options.CodexOAuthTokenStorePath;
        if (!Path.IsPathRooted(tokenPath))
        {
            tokenPath = Path.GetFullPath(Path.Combine(baseDirectory, tokenPath));
        }

        var parent = Path.GetDirectoryName(tokenPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        _tokenStorePath = tokenPath;
    }

    public async Task<string> ResolveAccessTokenAsync(CancellationToken cancellationToken)
    {
        var cached = await LoadTokenAsync(cancellationToken);
        if (cached is not null && !cached.IsExpiredSoon())
        {
            return cached.AccessToken;
        }

        if (cached is not null && !string.IsNullOrWhiteSpace(cached.RefreshToken))
        {
            var refreshed = await TryRefreshAsync(cached.RefreshToken, cancellationToken);
            if (refreshed is not null)
            {
                await SaveTokenAsync(refreshed, cancellationToken);
                return refreshed.AccessToken;
            }
        }

        var token = await LoginInteractiveAsync(cancellationToken);
        await SaveTokenAsync(token, cancellationToken);
        return token.AccessToken;
    }

    private async Task<OAuthToken?> TryRefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _options.CodexOAuthTokenUrl);
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = _options.CodexOAuthClientId
            });

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return ParseToken(body, refreshToken);
        }
        catch
        {
            return null;
        }
    }

    private async Task<OAuthToken> LoginInteractiveAsync(CancellationToken cancellationToken)
    {
        var redirectUri = $"http://127.0.0.1:{_options.CodexOAuthRedirectPort}/callback/";
        var state = Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
        var codeVerifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var codeChallenge = Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(codeVerifier)));
        var scope = string.IsNullOrWhiteSpace(_options.CodexOAuthScopes) ? "openid profile offline_access" : _options.CodexOAuthScopes.Trim();

        var authUrl = BuildAuthorizeUrl(
            _options.CodexOAuthAuthorizeUrl,
            _options.CodexOAuthClientId,
            redirectUri,
            scope,
            state,
            codeChallenge);

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        OpenBrowser(authUrl);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(30, _options.CodexOAuthTimeoutSeconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        HttpListenerContext callbackContext;
        try
        {
            var contextTask = listener.GetContextAsync();
            var completed = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, linked.Token));
            if (completed != contextTask)
            {
                throw new TimeoutException("Timeout aguardando callback OAuth2.");
            }

            callbackContext = await contextTask;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("Timeout aguardando callback OAuth2.");
        }
        finally
        {
            listener.Stop();
        }

        var query = callbackContext.Request.QueryString;
        var receivedState = query["state"] ?? string.Empty;
        var code = query["code"] ?? string.Empty;
        var error = query["error"] ?? string.Empty;

        await RespondCallbackAsync(callbackContext.Response, string.IsNullOrWhiteSpace(error), cancellationToken);

        if (!string.IsNullOrWhiteSpace(error))
        {
            throw new InvalidOperationException($"OAuth2 retornou erro: {error}");
        }

        if (!string.Equals(state, receivedState, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("State OAuth2 invalido.");
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            throw new InvalidOperationException("Callback OAuth2 sem authorization code.");
        }

        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, _options.CodexOAuthTokenUrl);
        tokenRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = _options.CodexOAuthClientId,
            ["code_verifier"] = codeVerifier
        });

        using var tokenResponse = await _httpClient.SendAsync(tokenRequest, cancellationToken);
        var tokenBody = await tokenResponse.Content.ReadAsStringAsync(cancellationToken);
        if (!tokenResponse.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Falha ao trocar authorization_code por token: {(int)tokenResponse.StatusCode}");
        }

        return ParseToken(tokenBody, string.Empty)
            ?? throw new InvalidOperationException("Resposta de token OAuth2 invalida.");
    }

    private static async Task RespondCallbackAsync(HttpListenerResponse response, bool success, CancellationToken cancellationToken)
    {
        var html = success
            ? "<html><body><h2>Login concluido.</h2><p>Voce pode voltar para o OpenBee.</p></body></html>"
            : "<html><body><h2>Falha no login.</h2><p>Verifique o terminal.</p></body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellationToken);
        response.OutputStream.Close();
    }

    private static string BuildAuthorizeUrl(
        string authorizeUrl,
        string clientId,
        string redirectUri,
        string scope,
        string state,
        string codeChallenge)
    {
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = scope,
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256"
        };

        var qs = string.Join("&", query.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        var separator = authorizeUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return authorizeUrl + separator + qs;
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Nao foi possivel abrir o navegador para OAuth2: {ex.Message}");
        }
    }

    private async Task<OAuthToken?> LoadTokenAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_tokenStorePath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(_tokenStorePath, cancellationToken);
            return JsonSerializer.Deserialize<OAuthToken>(json);
        }
        catch
        {
            return null;
        }
    }

    private async Task SaveTokenAsync(OAuthToken token, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(token, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(_tokenStorePath, json, cancellationToken);
    }

    private static OAuthToken? ParseToken(string json, string fallbackRefreshToken)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var accessToken = root.TryGetProperty("access_token", out var accessNode) && accessNode.ValueKind == JsonValueKind.String
                ? accessNode.GetString() ?? string.Empty
                : string.Empty;
            var refreshToken = root.TryGetProperty("refresh_token", out var refreshNode) && refreshNode.ValueKind == JsonValueKind.String
                ? refreshNode.GetString() ?? string.Empty
                : fallbackRefreshToken;
            var expiresIn = root.TryGetProperty("expires_in", out var expiresNode) && expiresNode.TryGetInt32(out var numericExpires)
                ? numericExpires
                : 3600;

            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return null;
            }

            return new OAuthToken
            {
                AccessToken = accessToken.Trim(),
                RefreshToken = refreshToken?.Trim() ?? string.Empty,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn))
            };
        }
        catch
        {
            return null;
        }
    }

    private static string Base64UrlEncode(byte[] input)
    {
        return Convert.ToBase64String(input)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private sealed class OAuthToken
    {
        public required string AccessToken { get; init; }
        public string RefreshToken { get; init; } = string.Empty;
        public DateTimeOffset ExpiresAtUtc { get; init; }

        public bool IsExpiredSoon()
        {
            return DateTimeOffset.UtcNow.AddMinutes(2) >= ExpiresAtUtc;
        }
    }
}
