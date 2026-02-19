using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models.MoltBot;

namespace OpenBee.Agent.Services.MoltBot;

public sealed class MoltBotNodeService : IDisposable
{
    private readonly AgentOptions _options;
    private readonly MoltBotCommandHandler _commandHandler;
    private readonly CancellationTokenSource _cts = new();
    private ClientWebSocket? _ws;
    private bool _disposed;

    public MoltBotNodeService(AgentOptions options, MoltBotCommandHandler commandHandler)
    {
        _options = options;
        _commandHandler = commandHandler;
    }

    public async Task StartAsync()
    {
        if (!_options.MoltBotEnabled)
        {
            TerminalUi.WriteInfo("MoltBot Node desabilitado em configuração.");
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.MoltBotUrl))
        {
            TerminalUi.WriteWarning("MoltBotEnabled=true, mas MoltBotUrl não foi configurada. Conexão não iniciada.");
            return;
        }

        if (!TryBuildGatewayUri(_options.MoltBotUrl, out var _, out var parseError))
        {
            TerminalUi.WriteError($"MoltBotUrl inválida: {parseError}. Conexão não iniciada.");
            return;
        }

        TerminalUi.WriteInfo($"Iniciando conexão MoltBot Node ({_options.MoltBotUrl})...");
        _ = Task.Run(() => ConnectionLoop(_cts.Token));
        await Task.Yield();
    }

    private async Task ConnectionLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using (_ws = new ClientWebSocket())
                {
                    if (!TryBuildGatewayUri(_options.MoltBotUrl, out var uri, out var parseError))
                    {
                        throw new InvalidOperationException($"MoltBotUrl inválida: {parseError}");
                    }

                    await _ws.ConnectAsync(uri, ct);
                    
                    TerminalUi.WriteSuccess("Conectado ao MoltBot Gateway!");

                    // 1. Enviar Connect
                    await SendConnectAsync(ct);

                    // 2. Loop de Mensagens
                    await ReceiveLoop(ct);
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    var detail = ex.Message;
                    if (detail.Contains("status code '401'", StringComparison.OrdinalIgnoreCase))
                    {
                        detail += " Verifique se o gateway exige token (MoltBotToken) ou password (MoltBotPassword) e se os valores batem com gateway.auth.";
                    }

                    TerminalUi.WriteWarning($"MoltBot Node: Conexão perdida ou falha ao conectar: {detail}. Tentando em 5s...");
                    await Task.Delay(5000, ct);
                }
            }
        }
    }

    private async Task SendConnectAsync(CancellationToken ct)
    {
        var connectReq = new GatewayFrame
        {
            Type = "req",
            Id = Guid.NewGuid().ToString("N"),
            Method = "connect",
            Params = new ConnectParams
            {
                MinProtocol = 14,
                MaxProtocol = 14,
                Client = new GatewayClientInfo
                {
                    Id = "node-host", // Identificador esperado pelo MoltBot para nodes
                    DisplayName = _options.MoltBotDisplayName,
                    Version = "1.0.0",
                    Platform = "win32",
                    Mode = "node",
                    InstanceId = _options.MoltBotNodeId
                },
                Role = "node",
                Scopes = new[] { "node" },
                Caps = new[] { "system", "ui_automation" },
                Commands = new[] 
                { 
                    "system.run", 
                    "system.which", 
                    "openbee.mouse_move", 
                    "openbee.mouse_click", 
                    "openbee.keyboard_type",
                    "openbee.keyboard_press",
                    "openbee.mouse_scroll",
                    "openbee.mouse_drag",
                    "openbee.wait",
                    "openbee.vision_get_frames"
                },
                Auth = !string.IsNullOrWhiteSpace(_options.MoltBotToken) || !string.IsNullOrWhiteSpace(_options.MoltBotPassword)
                    ? new GatewayAuth { Token = _options.MoltBotToken, Password = _options.MoltBotPassword }
                    : null
            }
        };

        await SendFrameAsync(connectReq, ct);
    }

    private async Task ReceiveLoop(CancellationToken ct)
    {
        var buffer = new byte[1024 * 64]; // 64KB buffer
        while (_ws?.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close) break;

            var json = Encoding.UTF8.GetString(buffer, 0, result.Count);
            _ = Task.Run(() => HandleMessageAsync(json, ct)); // Processa em paralelo para não travar o loop
        }
    }

    private async Task HandleMessageAsync(string json, CancellationToken ct)
    {
        try
        {
            var frame = JsonSerializer.Deserialize<GatewayFrame>(json);
            if (frame == null) return;

            // Heartbeat / Tick
            if (frame.Type == "event" && frame.Event == "tick")
            {
                // Responder com tick (alguns gateways esperam) ou apenas ignorar se for unidirecional
                return;
            }

            // Invocação de comando
            if (frame.Type == "event" && frame.Event == "node.invoke.request")
            {
                var payloadJson = frame.Payload?.ToString();
                if (payloadJson == null) return;

                var invokeReq = JsonSerializer.Deserialize<NodeInvokeRequest>(payloadJson);
                if (invokeReq == null) return;

                TerminalUi.WriteInfo($"🚀 MoltBot chamando: {invokeReq.Command}");
                
                var result = await _commandHandler.HandleAsync(invokeReq, ct);
                
                // Enviar resultado
                var resultFrame = new GatewayFrame
                {
                    Type = "req",
                    Id = Guid.NewGuid().ToString("N"),
                    Method = "node.invoke.result",
                    Params = result
                };

                await SendFrameAsync(resultFrame, ct);
                
                if (result.Ok) TerminalUi.WriteSuccess($"✅ {invokeReq.Command} concluído.");
                else TerminalUi.WriteError($"❌ {invokeReq.Command} falhou: {result.Error?.Message}");
            }
            
            // Tratamento de resposta a connect e outros
            if (frame.Type == "res")
            {
                if (frame.Ok == true)
                {
                    // Sucesso no comando enviado (ex: connect)
                }
                else
                {
                    TerminalUi.WriteError($"Erro do Gateway: {frame.Error?.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            TerminalUi.WriteError($"Erro ao processar mensagem MoltBot: {ex.Message}");
        }
    }

    private async Task SendFrameAsync(GatewayFrame frame, CancellationToken ct)
    {
        if (_ws?.State != WebSocketState.Open) return;
        
        var json = JsonSerializer.Serialize(frame);
        var bytes = Encoding.UTF8.GetBytes(json);
        await _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _cts.Cancel();
        _cts.Dispose();
        _ws?.Dispose();
        _disposed = true;
    }

    private static bool TryBuildGatewayUri(string rawUrl, out Uri uri, out string error)
    {
        uri = new Uri("ws://localhost");
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "URL vazia";
            return false;
        }

        var normalized = rawUrl.Trim();
        if (!normalized.Contains("://", StringComparison.Ordinal))
        {
            normalized = "wss://" + normalized;
        }
        else if (normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "ws://" + normalized["http://".Length..];
        }
        else if (normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "wss://" + normalized["https://".Length..];
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var parsedUri) || parsedUri is null)
        {
            error = "formato inválido";
            return false;
        }

        if (parsedUri.Scheme is not ("ws" or "wss"))
        {
            error = "scheme deve ser ws:// ou wss://";
            return false;
        }

        uri = parsedUri;
        return true;
    }
}
