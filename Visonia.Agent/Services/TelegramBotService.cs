using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using OpenBee.Agent.Configuration;

namespace OpenBee.Agent.Services;

public sealed class TelegramBotService : IDisposable
{
    private readonly AgentOptions _options;
    private readonly HttpClient _httpClient;
    private readonly ScreenCaptureService _captureService;
    private readonly Func<string, CancellationToken, Task<string>> _promptHandler;
    private readonly Func<bool> _isAgentBusy;
    private long _updateOffset;
    private bool _started;
    private readonly string _baseUrl;
    private readonly Channel<TelegramPromptRequest> _promptQueue = Channel.CreateUnbounded<TelegramPromptRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Channel<TelegramScreenshotRequest> _screenshotQueue = Channel.CreateUnbounded<TelegramScreenshotRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private Task? _promptWorkerTask;
    private Task? _screenshotWorkerTask;

    public TelegramBotService(
        AgentOptions options,
        HttpClient httpClient,
        ScreenCaptureService captureService,
        Func<string, CancellationToken, Task<string>> promptHandler,
        Func<bool> isAgentBusy)
    {
        _options = options;
        _httpClient = httpClient;
        _captureService = captureService;
        _promptHandler = promptHandler;
        _isAgentBusy = isAgentBusy;
        _baseUrl = $"https://api.telegram.org/bot{_options.TelegramBotToken.Trim()}";
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        TerminalUi.WriteInfo("Telegram bot habilitado. Iniciando polling...");
        _promptWorkerTask = Task.Run(() => ProcessPromptQueueAsync(cancellationToken), cancellationToken);
        _screenshotWorkerTask = Task.Run(() => ProcessScreenshotQueueAsync(cancellationToken), cancellationToken);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var updates = await GetUpdatesAsync(cancellationToken);
                    foreach (var update in updates)
                    {
                        _updateOffset = Math.Max(_updateOffset, update.UpdateId + 1);
                        await HandleUpdateAsync(update, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    TerminalUi.WriteWarning($"Telegram bot: falha no polling ({ex.Message}). Novo ciclo em 3s.");
                    await Task.Delay(3000, cancellationToken);
                }
            }
        }
        finally
        {
            _promptQueue.Writer.TryComplete();
            _screenshotQueue.Writer.TryComplete();

            if (_promptWorkerTask is not null)
            {
                await IgnoreCancellationAsync(_promptWorkerTask);
            }

            if (_screenshotWorkerTask is not null)
            {
                await IgnoreCancellationAsync(_screenshotWorkerTask);
            }
        }
    }

    private async Task HandleUpdateAsync(TelegramUpdate update, CancellationToken cancellationToken)
    {
        var message = update.Message;
        if (message is null || string.IsNullOrWhiteSpace(message.Text))
        {
            return;
        }

        if (!IsAllowedChat(message.ChatId))
        {
            return;
        }

        var incomingText = message.Text.Trim();
        TerminalUi.WriteInfo($"Telegram [{message.ChatId}]: {incomingText}");

        if (incomingText.Equals("/start", StringComparison.OrdinalIgnoreCase) ||
            incomingText.Equals("/help", StringComparison.OrdinalIgnoreCase))
        {
            await SendMessageAsync(message.ChatId,
                "Comandos:\n" +
                "/screenshot - envia a captura atual da tela\n" +
                "/status - confirma que o agente esta online\n" +
                "Qualquer outra mensagem sera tratada como tarefa para o agente.",
                cancellationToken);
            return;
        }

        if (incomingText.Equals("/status", StringComparison.OrdinalIgnoreCase))
        {
            await SendMessageAsync(message.ChatId, "Agente online e pronto.", cancellationToken);
            return;
        }

        if (incomingText.Equals("/screenshot", StringComparison.OrdinalIgnoreCase))
        {
            await _screenshotQueue.Writer.WriteAsync(
                new TelegramScreenshotRequest
                {
                    ChatId = message.ChatId
                },
                cancellationToken);
            return;
        }

        if (_isAgentBusy())
        {
            await SendMessageAsync(
                message.ChatId,
                "OpenBee está executando uma tarefa agora. Durante execução, no Telegram só é permitido /screenshot (e /status).",
                cancellationToken);
            return;
        }

        await SendMessageAsync(message.ChatId, "Recebido. Executando tarefa...", cancellationToken);
        await _promptQueue.Writer.WriteAsync(
            new TelegramPromptRequest
            {
                ChatId = message.ChatId,
                Prompt = incomingText
            },
            cancellationToken);
    }

    private async Task ProcessPromptQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (var request in _promptQueue.Reader.ReadAllAsync(cancellationToken))
        {
            if (_isAgentBusy())
            {
                await SendMessageAsync(
                    request.ChatId,
                    "Comando ignorado: há uma tarefa em execução. Use /screenshot para acompanhar.",
                    cancellationToken);
                continue;
            }

            string answer;
            try
            {
                answer = await _promptHandler(request.Prompt, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                answer = $"Falha ao processar tarefa: {ex.Message}";
            }

            await SendMessageAsync(request.ChatId, Truncate(answer, 3500), cancellationToken);
        }
    }

    private async Task ProcessScreenshotQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (var request in _screenshotQueue.Reader.ReadAllAsync(cancellationToken))
        {
            await SendScreenshotAsync(request.ChatId, cancellationToken);
        }
    }

    private async Task SendScreenshotAsync(long chatId, CancellationToken cancellationToken)
    {
        try
        {
            var frame = _captureService.Capture(_options.FrameMaxWidth);
            using var formData = new MultipartFormDataContent();
            formData.Add(new StringContent(chatId.ToString()), "chat_id");
            formData.Add(new StringContent("Captura atual da tela."), "caption");

            var photoContent = new ByteArrayContent(frame.PngBytes);
            photoContent.Headers.ContentType = new MediaTypeHeaderValue(frame.MimeType);
            formData.Add(photoContent, "photo", "screenshot.jpg");

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/sendPhoto")
            {
                Content = formData
            };

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Telegram sendPhoto {(int)response.StatusCode}: {Trim(body, 240)}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await SendMessageAsync(chatId, $"Falha ao capturar/enviar tela: {ex.Message}", cancellationToken);
        }
    }

    private async Task<List<TelegramUpdate>> GetUpdatesAsync(CancellationToken cancellationToken)
    {
        var payload = new
        {
            offset = _updateOffset,
            timeout = 25,
            allowed_updates = new[] { "message" }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/getUpdates")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Telegram getUpdates {(int)response.StatusCode}: {Trim(body, 240)}");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var okNode) || !okNode.GetBoolean())
        {
            return [];
        }

        if (!root.TryGetProperty("result", out var resultNode) || resultNode.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<TelegramUpdate>();
        foreach (var item in resultNode.EnumerateArray())
        {
            if (!item.TryGetProperty("update_id", out var updateIdNode) || !updateIdNode.TryGetInt64(out var updateId))
            {
                continue;
            }

            if (!item.TryGetProperty("message", out var messageNode) || messageNode.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!messageNode.TryGetProperty("chat", out var chatNode) ||
                !chatNode.TryGetProperty("id", out var chatIdNode) ||
                !chatIdNode.TryGetInt64(out var chatId))
            {
                continue;
            }

            var text = messageNode.TryGetProperty("text", out var textNode) && textNode.ValueKind == JsonValueKind.String
                ? textNode.GetString()
                : null;

            list.Add(new TelegramUpdate
            {
                UpdateId = updateId,
                Message = new TelegramMessage
                {
                    ChatId = chatId,
                    Text = text
                }
            });
        }

        return list;
    }

    private async Task SendMessageAsync(long chatId, string text, CancellationToken cancellationToken)
    {
        var payload = new
        {
            chat_id = chatId,
            text
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/sendMessage")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        _ = await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private bool IsAllowedChat(long chatId)
    {
        if (string.IsNullOrWhiteSpace(_options.TelegramAllowedChatId))
        {
            return true;
        }

        return long.TryParse(_options.TelegramAllowedChatId, out var allowedId) && allowedId == chatId;
    }

    private static string Trim(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Trim();
        return value.Length <= maxLen ? value : value[..maxLen];
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Sem resposta.";
        }

        return text.Length <= maxLen ? text : text[..maxLen];
    }

    public void Dispose()
    {
    }

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed class TelegramUpdate
    {
        public required long UpdateId { get; init; }
        public TelegramMessage? Message { get; init; }
    }

    private sealed class TelegramMessage
    {
        public required long ChatId { get; init; }
        public string? Text { get; init; }
    }

    private sealed class TelegramPromptRequest
    {
        public required long ChatId { get; init; }
        public required string Prompt { get; init; }
    }

    private sealed class TelegramScreenshotRequest
    {
        public required long ChatId { get; init; }
    }
}
