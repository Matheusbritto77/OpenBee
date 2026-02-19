using System.Text.Json;
using OpenBee.Agent.Models.MoltBot;
using OpenBee.Agent.Services;

namespace OpenBee.Agent.Services.MoltBot;

public sealed class MoltBotCommandHandler
{
    private readonly DesktopToolExecutor _toolExecutor;
    private readonly ScreenCaptureService _captureService;

    public MoltBotCommandHandler(DesktopToolExecutor toolExecutor, ScreenCaptureService captureService)
    {
        _toolExecutor = toolExecutor;
        _captureService = captureService;
    }

    public async Task<NodeInvokeResult> HandleAsync(NodeInvokeRequest request, CancellationToken ct)
    {
        try
        {
            return request.Command switch
            {
                "system.run" => await HandleSystemRunAsync(request, ct),
                "system.which" => await HandleSystemWhichAsync(request, ct),
                _ when request.Command.StartsWith("openbee.") => await HandleOpenBeeToolAsync(request, ct),
                _ => new NodeInvokeResult
                {
                    Id = request.Id,
                    Ok = false,
                    Error = new GatewayError { Code = "UNAVAILABLE", Message = $"Comando '{request.Command}' não suportado pelo OpenBee." }
                }
            };
        }
        catch (Exception ex)
        {
            return new NodeInvokeResult
            {
                Id = request.Id,
                Ok = false,
                Error = new GatewayError { Code = "INTERNAL_ERROR", Message = ex.Message }
            };
        }
    }

    private async Task<NodeInvokeResult> HandleSystemRunAsync(NodeInvokeRequest request, CancellationToken ct)
    {
        // MoltBot system.run params: { "command": ["cmd", "arg1"], "cwd": "...", "timeoutMs": 5000 }
        using var doc = JsonDocument.Parse(request.ParamsJson ?? "{}");
        var root = doc.RootElement;

        if (!root.TryGetProperty("command", out var cmdArr) || cmdArr.ValueKind != JsonValueKind.Array)
        {
            throw new Exception("Parâmetro 'command' (array) é obrigatório.");
        }

        var args = cmdArr.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        var cmd = args[0];
        var cmdArgs = string.Join(" ", args.Skip(1));

        // Por simplicidade e segurança inicial, usamos a ferramenta nativa se disponível ou Process direto
        // O OpenBee não tem uma ferramenta "run_shell" genérica exposta via ToolExecutor ainda (ele usa ferramentas específicas)
        // Mas podemos implementar aqui.

        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = cmd,
            Arguments = cmdArgs,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (root.TryGetProperty("cwd", out var cwdNode)) startInfo.WorkingDirectory = cwdNode.GetString() ?? "";

        using var process = System.Diagnostics.Process.Start(startInfo);
        if (process == null) throw new Exception("Falha ao iniciar processo.");

        var stdout = await process.StandardOutput.ReadToEndAsync(ct);
        var stderr = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        var resultObj = new
        {
            exitCode = process.ExitCode,
            stdout,
            stderr,
            success = process.ExitCode == 0
        };

        return new NodeInvokeResult
        {
            Id = request.Id,
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(resultObj)
        };
    }

    private async Task<NodeInvokeResult> HandleSystemWhichAsync(NodeInvokeRequest request, CancellationToken ct)
    {
        await Task.Yield();
        // MoltBot system.which params: { "bins": ["git", "node"] }
        using var doc = JsonDocument.Parse(request.ParamsJson ?? "{}");
        var bins = doc.RootElement.GetProperty("bins").EnumerateArray().Select(x => x.GetString() ?? "").ToList();
        
        var found = new Dictionary<string, string>();
        foreach (var bin in bins)
        {
            var path = FindInPath(bin);
            if (path != null) found[bin] = path;
        }

        return new NodeInvokeResult
        {
            Id = request.Id,
            Ok = true,
            PayloadJson = JsonSerializer.Serialize(new { bins = found })
        };
    }

    private async Task<NodeInvokeResult> HandleOpenBeeToolAsync(NodeInvokeRequest request, CancellationToken ct)
    {
        // Traduz 'openbee.mouse_move' para 'mouse_move' e chama o executor
        var toolName = request.Command.Replace("openbee.", "");
        
        // Simula um Observation para o executor (pode precisar de frames frescos)
        var observation = await _captureService.TryCaptureObservationAsync(1, 1920, 0, ct);
        if (observation == null) throw new Exception("Falha ao capturar tela para ferramenta.");

        var toolCall = new Models.AgentToolCall
        {
            CallId = "moltbot-" + Guid.NewGuid().ToString("N"),
            Name = toolName,
            ArgumentsJson = request.ParamsJson ?? "{}"
        };

        var result = await _toolExecutor.ExecuteAsync(toolCall, observation, ct);

        return new NodeInvokeResult
        {
            Id = request.Id,
            Ok = true, // No protocolo do Gateway, 'ok' costuma ser true se a chamada foi processada, mesmo que a tool retorne erro no JSON
            PayloadJson = result.OutputJson
        };
    }

    private static string? FindInPath(string bin)
    {
        var paths = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? Array.Empty<string>();
        var exts = Environment.GetEnvironmentVariable("PATHEXT")?.Split(Path.PathSeparator) ?? new[] { ".exe", ".cmd", ".bat", ".com" };

        foreach (var path in paths)
        {
            foreach (var ext in exts)
            {
                var full = Path.Combine(path, bin + ext);
                if (File.Exists(full)) return full;
                
                var simple = Path.Combine(path, bin);
                if (File.Exists(simple)) return simple;
            }
        }
        return null;
    }
}
