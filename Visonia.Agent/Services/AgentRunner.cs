using System.Text.Json;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class AgentRunner
{
    private const int VisionFramesPerTurn = 1;
    private const int MinTurnsBeforeFinish = 1;
    private const int MaxDesktopUnavailableRetries = 60;
    private const int DesktopUnavailableWaitMs = 2000;

    private static readonly HashSet<string> PassiveTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "wait", "vision_get_frames", "vision_zoom", "finish_task"
    };

    private readonly AgentOptions _options;
    private readonly ScreenCaptureService _captureService;
    private readonly OpenAiToolAgentClient _modelClient;
    private readonly DesktopToolExecutor _toolExecutor;
    private readonly FrameCleanupService _cleanupService;
    private readonly Queue<ToolExecutionResult> _recentResults = new();

    public AgentRunner(
        AgentOptions options,
        ScreenCaptureService captureService,
        OpenAiToolAgentClient modelClient,
        DesktopToolExecutor toolExecutor,
        FrameCleanupService cleanupService)
    {
        _options = options;
        _captureService = captureService;
        _modelClient = modelClient;
        _toolExecutor = toolExecutor;
        _cleanupService = cleanupService;
    }

    public async Task<AgentTurnResult> RunAsync(
        string userPrompt,
        string conversationContext,
        CancellationToken cancellationToken)
    {
        var effectivePrompt = string.IsNullOrWhiteSpace(userPrompt) ? _options.Mission : userPrompt.Trim();
        var assistantText = string.Empty;
        var lastActionTurn = 0;

        TerminalUi.WriteInfo($"Modelo: {_options.Model}");
        TerminalUi.WriteInfo($"Tarefa: {effectivePrompt}");

        for (var turn = 1; turn <= _options.MaxTurnsPerSession; turn++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (EscapePressed())
            {
                TerminalUi.WriteWarning("Parada manual via Esc.");
                return Result(AgentRunStatus.StoppedByUser, assistantText);
            }

            var observation = await CaptureOrWaitForDesktopAsync(cancellationToken);
            if (observation is null)
            {
                return Result(AgentRunStatus.StoppedByUser, "Desktop indisponivel por tempo prolongado.");
            }

            AgentModelResponse modelResponse;
            try
            {
                modelResponse = await _modelClient.CreateTurnAsync(
                    effectivePrompt,
                    conversationContext,
                    turn,
                    _recentResults.ToArray(),
                    observation,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                TerminalUi.WriteError($"Chamada ao modelo falhou: {ex.Message}");
                await Task.Delay(_options.LoopDelayMs, cancellationToken);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(modelResponse.OutputText))
            {
                assistantText = modelResponse.OutputText.Trim();
            }

            if (modelResponse.ToolCalls.Count == 0)
            {
                TerminalUi.WriteAiMessage(!string.IsNullOrWhiteSpace(assistantText) ? assistantText : "Concluído.");

                return Result(AgentRunStatus.Completed, assistantText);
            }

            if (_options.VerboseModelText && !string.IsNullOrWhiteSpace(modelResponse.OutputText))
            {
                TerminalUi.WriteAiPlan(modelResponse.OutputText);
            }

            var perTurnLimit = _options.MaxToolCallsPerTurn;
            var toolCalls = perTurnLimit <= 0
                ? modelResponse.ToolCalls.ToArray()
                : modelResponse.ToolCalls.Take(perTurnLimit).ToArray();
            var hasDesktopActionThisTurn = false;

            foreach (var toolCall in toolCalls)
            {
                var normalizedName = toolCall.Name.Trim().ToLowerInvariant();
                var isDesktopAction = !PassiveTools.Contains(normalizedName);

                if (isDesktopAction)
                {
                    hasDesktopActionThisTurn = true;
                }

                ToolExecutionResult execution;
                try
                {
                    execution = await _toolExecutor.ExecuteAsync(toolCall, observation, cancellationToken);
                }
                catch (Exception ex)
                {
                    execution = new ToolExecutionResult
                    {
                        CallId = toolCall.CallId,
                        Name = toolCall.Name,
                        OutputJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message }),
                        RequestedFinish = false
                    };
                }

                Remember(execution);
                if (_options.VerboseModelText)
                {
                    TerminalUi.WriteToolResult(execution.Name, execution.OutputJson);
                }

                if (execution.RequestedFinish)
                {
                    var turnsSinceAction = turn - lastActionTurn;
                    if (hasDesktopActionThisTurn || turnsSinceAction < MinTurnsBeforeFinish)
                    {
                        TerminalUi.WriteGuard("finish_task bloqueado — ação desktop no mesmo turno ou sem verificação visual. Forçando mais uma iteração.");
                        execution = new ToolExecutionResult
                        {
                            CallId = toolCall.CallId,
                            Name = toolCall.Name,
                            OutputJson = JsonSerializer.Serialize(new { ok = false, blocked = true, reason = "Voce precisa esperar (use wait) e verificar visualmente nos frames se a tarefa foi concluida antes de chamar finish_task." }),
                            RequestedFinish = false
                        };
                        Remember(execution);
                        break;
                    }

                    var summary = TryExtractSummary(execution.OutputJson);
                    if (string.IsNullOrWhiteSpace(assistantText))
                    {
                        assistantText = summary;
                    }

                    if (string.IsNullOrWhiteSpace(assistantText))
                    {
                        assistantText = "Tarefa concluida.";
                    }

                    TerminalUi.WriteAiMessage(assistantText);
                    return Result(AgentRunStatus.Completed, assistantText);
                }
            }

            if (hasDesktopActionThisTurn)
            {
                lastActionTurn = turn;
            }

            if (perTurnLimit > 0 && modelResponse.ToolCalls.Count > toolCalls.Length)
            {
                TerminalUi.WriteWarning($"{modelResponse.ToolCalls.Count - toolCalls.Length} tool calls ignoradas por limite.");
            }

            FrameCleanupService.SanitizeRecentResults(_recentResults);

            await Task.Delay(_options.LoopDelayMs, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(assistantText))
        {
            assistantText = "Nao consegui finalizar dentro do limite de iteracoes.";
        }

        TerminalUi.WriteAiMessage(assistantText);
        return Result(AgentRunStatus.MaxTurnsReached, assistantText);
    }

    /// <summary>
    /// Tenta capturar frames. Se o desktop estiver indisponível (UAC, tela bloqueada),
    /// pausa o agente e avisa o usuário para resolver manualmente.
    /// Fica aguardando até o desktop voltar ou atingir o limite de retries.
    /// </summary>
    private async Task<FrameObservation?> CaptureOrWaitForDesktopAsync(CancellationToken cancellationToken)
    {
        var observation = await _captureService.TryCaptureObservationAsync(
            VisionFramesPerTurn,
            _options.FrameMaxWidth,
            _options.FrameIntervalMs,
            cancellationToken);

        if (observation is not null) return observation;

        TerminalUi.WriteDesktopUnavailable();

        for (var retry = 1; retry <= MaxDesktopUnavailableRetries; retry++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(DesktopUnavailableWaitMs, cancellationToken);

            observation = await _captureService.TryCaptureObservationAsync(
                VisionFramesPerTurn,
                _options.FrameMaxWidth,
                _options.FrameIntervalMs,
                cancellationToken);

            if (observation is not null)
            {
                TerminalUi.WriteDesktopRecovered();
                return observation;
            }

            if (retry % 15 == 0)
            {
                TerminalUi.WriteDesktopWaiting(retry * DesktopUnavailableWaitMs / 1000);
            }
        }

        TerminalUi.WriteDesktopTimeout();
        return null;
    }

    private void Remember(ToolExecutionResult result)
    {
        _recentResults.Enqueue(result);
        while (_recentResults.Count > 12)
        {
            _recentResults.Dequeue();
        }
    }

    private static AgentTurnResult Result(AgentRunStatus status, string assistantText)
    {
        return new AgentTurnResult
        {
            Status = status,
            AssistantText = assistantText
        };
    }

    private static bool EscapePressed()
    {
        if (Console.IsInputRedirected)
        {
            return false;
        }

        try
        {
            return Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Escape;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string TryExtractSummary(string outputJson)
    {
        if (string.IsNullOrWhiteSpace(outputJson))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(outputJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("summary", out var summaryNode) && summaryNode.ValueKind == JsonValueKind.String)
            {
                return summaryNode.GetString() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
            return string.Empty;
        }

        return string.Empty;
    }
}

public sealed class AgentTurnResult
{
    public required AgentRunStatus Status { get; init; }
    public required string AssistantText { get; init; }
}

public enum AgentRunStatus
{
    Completed,
    MaxTurnsReached,
    StoppedByUser
}
