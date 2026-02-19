using System.Windows.Forms;
using OpenBee.Agent.Models;
using OpenBee.Agent.Services;

namespace OpenBee.Agent;

public static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        // Log de emergência caso o console não abra
        try 
        {
            // Configurações de DPI para Windows 10/11
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
        catch (Exception ex)
        {
            File.WriteAllText("boot_error.log", $"Erro na inicialização visual: {ex.Message}");
        }

        try
        {
            var startedAt = DateTimeOffset.Now;
            TerminalUi.Initialize();
            TerminalUi.ShowSplash();

            var configDirectory = AppContext.BaseDirectory;
            var options = OptionsLoader.Load(configDirectory);
            var firstPrompt = ResolveCliPrompt(args);

            TerminalUi.ShowConfig(options.Model, options.Mission);
            TerminalUi.WriteInfo($"Config carregada de: {Path.Combine(configDirectory, "appsettings.json")}");

            using var httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(options.HttpTimeoutSeconds)
            };

            if (string.Equals(options.AuthMode, "codex_cli", StringComparison.OrdinalIgnoreCase))
            {
                TerminalUi.WriteInfo("AuthMode=codex_cli. Verificando login do Codex CLI...");
                await CodexCliService.EnsureLoggedInAsync(
                    Environment.CurrentDirectory,
                    options.CodexOAuthTimeoutSeconds,
                    options.CodexCliExecutable,
                    CancellationToken.None);
                TerminalUi.WriteSuccess("Codex CLI autenticado com sucesso.");
            }
            else if (string.Equals(options.AuthMode, "codex_oauth2", StringComparison.OrdinalIgnoreCase))
            {
                TerminalUi.WriteInfo("AuthMode=codex_oauth2. Verificando sessao OAuth2...");
                var oauthService = new CodexOAuthService(options, httpClient, configDirectory);
                options.ApiKey = await oauthService.ResolveAccessTokenAsync(CancellationToken.None);
                TerminalUi.WriteSuccess("Login OAuth2 ativo. Token carregado para uso do agente.");
            }

            using var captureService = new ScreenCaptureService(options);
            using var inputService = new InputControlService(options);
            using var cleanupService = new FrameCleanupService();

            var modelClient = new OpenAiToolAgentClient(httpClient, options);
            await using var memoryService = new ConversationMemoryService(options, httpClient, configDirectory);
            await memoryService.InitializeAsync(CancellationToken.None);
            await using var proceduralMemoryService = new ProceduralMemoryService(options, httpClient, configDirectory);
            await proceduralMemoryService.InitializeAsync(CancellationToken.None);
            await using var learningCaptureService = new LearningCaptureService(options, captureService, proceduralMemoryService);
            var safetyPolicy = new ToolSafetyPolicy(options);
            var toolExecutor = new DesktopToolExecutor(options, inputService, captureService, safetyPolicy);
            var conversation = new ConversationState();
            using var runLock = new SemaphoreSlim(1, 1);
            var learningState = new LearningRuntimeState();

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cancellation.Cancel();
            };

            await using var webPanelService = new WebControlPanelService(
                options,
                Path.Combine(configDirectory, "appsettings.json"),
                statusFactory: () => new
                {
                    appName = "OpenBee.Agent",
                    version = "v1.0.0 (Honeycomb)",
                    model = options.Model,
                    authMode = options.AuthMode,
                    mission = options.Mission,
                    processName = Environment.ProcessPath is null ? "OpenBee.Agent" : Path.GetFileNameWithoutExtension(Environment.ProcessPath),
                    processId = Environment.ProcessId,
                    uptime = (DateTimeOffset.Now - startedAt).ToString(@"dd\.hh\:mm\:ss"),
                    startedAt = startedAt,
                    isBusy = runLock.CurrentCount == 0,
                    learningEnabled = options.LearningEnabled,
                    learningActive = learningState.IsActive,
                    learningSessionId = learningState.SessionId,
                    telegramEnabled = options.TelegramBotEnabled
                },
                screenshotFactory: () => captureService.Capture(options.FrameMaxWidth).PngBytes);

            if (options.WebPanelEnabled)
            {
                webPanelService.Start(cancellation.Token);
            }

            TerminalUi.ShowReady();

            async Task<AgentTurnResult> ExecuteTaskAsync(string prompt, CancellationToken ct)
            {
                await runLock.WaitAsync(ct);
                try
                {
                    if (learningState.IsActive)
                    {
                        return new AgentTurnResult
                        {
                            Status = AgentRunStatus.Completed,
                            AssistantText = "Modo aprendizado ativo. Use 'aprender off' para retomar execucao de tarefas."
                        };
                    }

                    var runner = new AgentRunner(options, captureService, modelClient, toolExecutor, cleanupService);
                    var conversationContext = await memoryService.BuildContextAsync(prompt, conversation, ct);
                    var proceduralContext = options.LearningEnabled
                        ? await proceduralMemoryService.BuildExecutionContextAsync(prompt, ct)
                        : string.Empty;

                    var mergedContext = string.IsNullOrWhiteSpace(proceduralContext)
                        ? conversationContext
                        : conversationContext + Environment.NewLine + Environment.NewLine + proceduralContext;

                    var result = await runner.RunAsync(prompt, mergedContext, ct);

                    if (result.Status != AgentRunStatus.StoppedByUser)
                    {
                        conversation.AddUser(prompt);
                        conversation.AddAssistant(result.AssistantText);
                        await memoryService.RememberTurnAsync(prompt, result.AssistantText, ct);
                    }

                    return result;
                }
                finally
                {
                    runLock.Release();
                }
            }

            async Task<bool> HandleLearningCommandAsync(string prompt, CancellationToken ct)
            {
                var trimmed = prompt.Trim();
                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    return false;
                }

                var normalized = trimmed.ToLowerInvariant();
                if (!normalized.StartsWith("aprender", StringComparison.Ordinal)
                    && !normalized.StartsWith("learn", StringComparison.Ordinal))
                {
                    return false;
                }

                if (!options.LearningEnabled)
                {
                    TerminalUi.WriteWarning("Learning mode esta desativado na configuracao.");
                    return true;
                }

                var commandParts = trimmed.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var action = commandParts.Length >= 2 ? commandParts[1].Trim().ToLowerInvariant() : "help";
                var remainder = commandParts.Length >= 3 ? commandParts[2].Trim() : string.Empty;

                switch (action)
                {
                    case "on":
                        if (learningState.IsActive)
                        {
                            TerminalUi.WriteWarning($"Modo aprendizado ja ativo na sessao {learningState.SessionId}.");
                            return true;
                        }

                        var request = ReadLearningSessionRequest();
                        var started = await proceduralMemoryService.StartLearningSessionAsync(request, ct);
                        await learningCaptureService.StartAsync(started.SessionId, ct);
                        learningState.Activate(started);
                        TerminalUi.WriteSuccess($"Modo aprendizado ativado (sessao: {started.SessionId}).");
                        TerminalUi.WriteInfo("Agora o agente registra keyframes e anotacoes. Digite observacoes livres e finalize com 'aprender off'.");
                        return true;

                    case "off":
                        if (!learningState.IsActive)
                        {
                            TerminalUi.WriteWarning("Nenhuma sessao de aprendizado ativa.");
                            return true;
                        }

                        await learningCaptureService.StopAsync(ct);
                        var stopped = await proceduralMemoryService.StopLearningSessionAsync(
                            learningState.SessionId,
                            options.LearningAutoSynthesizeOnStop,
                            ct);
                        learningState.Deactivate();
                        TerminalUi.WriteSuccess(stopped.Summary);
                        if (stopped.GeneratedMemory is not null)
                        {
                            TerminalUi.WriteInfo(
                                $"Memoria ativa: {stopped.GeneratedMemory.MemoryId}@v{stopped.GeneratedMemory.Version} (confianca {stopped.GeneratedMemory.Confidence:F2}).");
                        }

                        return true;

                    case "status":
                        if (learningState.IsActive)
                        {
                            TerminalUi.WriteInfo(
                                $"Aprendizado ativo: sessao={learningState.SessionId}, tarefa='{learningState.TaskName}', keyframes_em_captura={(learningCaptureService.IsRunning ? "sim" : "nao")}.");
                        }
                        else
                        {
                            var recent = await proceduralMemoryService.ListRecentSessionsAsync(3, ct);
                            if (recent.Count == 0)
                            {
                                TerminalUi.WriteInfo("Nenhuma sessao de aprendizado registrada.");
                            }
                            else
                            {
                                foreach (var session in recent)
                                {
                                    TerminalUi.WriteInfo(
                                        $"Sessao {session.SessionId} [{session.Status}] keyframes={session.CapturedEvents} tarefa='{session.TaskName}'.");
                                }
                            }
                        }

                        return true;

                    case "listar":
                        var limit = 6;
                        if (!string.IsNullOrWhiteSpace(remainder) && int.TryParse(remainder, out var parsedLimit))
                        {
                            limit = parsedLimit;
                        }

                        var memories = await proceduralMemoryService.ListLatestMemoriesAsync(limit, statusFilter: null, ct);
                        if (memories.Count == 0)
                        {
                            TerminalUi.WriteInfo("Nenhuma memoria procedural registrada.");
                            return true;
                        }

                        foreach (var memory in memories)
                        {
                            TerminalUi.WriteInfo(
                                $"{memory.MemoryId}@v{memory.Version} [{memory.Status}] conf={memory.Confidence:F2} tarefa='{memory.TaskName}'.");
                        }

                        return true;

                    case "reforcar":
                        {
                            var (id, note) = SplitFirstToken(remainder);
                            if (string.IsNullOrWhiteSpace(id))
                            {
                                TerminalUi.WriteWarning("Uso: aprender reforcar <memory_id|id|memory@vN> [nota]");
                                return true;
                            }

                            var reinforced = await proceduralMemoryService.ReinforceMemoryAsync(id, note, ct);
                            if (reinforced is null)
                            {
                                TerminalUi.WriteWarning("Memoria nao encontrada para reforco.");
                                return true;
                            }

                            TerminalUi.WriteSuccess($"Reforco aplicado: {reinforced.MemoryId}@v{reinforced.Version}.");
                            return true;
                        }

                    case "corrigir":
                        {
                            var (id, correction) = SplitFirstToken(remainder);
                            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(correction))
                            {
                                TerminalUi.WriteWarning("Uso: aprender corrigir <memory_id|id|memory@vN> <correcao>");
                                return true;
                            }

                            var corrected = await proceduralMemoryService.CorrectMemoryAsync(id, correction, ct);
                            if (corrected is null)
                            {
                                TerminalUi.WriteWarning("Memoria nao encontrada para correcao.");
                                return true;
                            }

                            TerminalUi.WriteSuccess($"Correcao registrada: {corrected.MemoryId}@v{corrected.Version}.");
                            return true;
                        }

                    case "remover":
                        {
                            var (id, reason) = SplitFirstToken(remainder);
                            if (string.IsNullOrWhiteSpace(id))
                            {
                                TerminalUi.WriteWarning("Uso: aprender remover <memory_id|id|memory@vN> [motivo]");
                                return true;
                            }

                            var removed = await proceduralMemoryService.DeprecateMemoryAsync(id, reason, ct);
                            if (removed is null)
                            {
                                TerminalUi.WriteWarning("Memoria nao encontrada para remover.");
                                return true;
                            }

                            TerminalUi.WriteSuccess($"Memoria desativada via nova versao: {removed.MemoryId}@v{removed.Version}.");
                            return true;
                        }

                    default:
                        TerminalUi.WriteInfo("Comandos aprendizado:");
                        TerminalUi.WriteInfo("  aprender on");
                        TerminalUi.WriteInfo("  aprender off");
                        TerminalUi.WriteInfo("  aprender status");
                        TerminalUi.WriteInfo("  aprender listar [limite]");
                        TerminalUi.WriteInfo("  aprender reforcar <id> [nota]");
                        TerminalUi.WriteInfo("  aprender corrigir <id> <correcao>");
                        TerminalUi.WriteInfo("  aprender remover <id> [motivo]");
                        return true;
                }
            }

            LearningSessionRequest ReadLearningSessionRequest()
            {
                TerminalUi.WriteInfo("Modo aprendizado: responda 4 perguntas para criar o objetivo.");
                Console.Write("  1) Qual tarefa vamos aprender? ");
                var taskName = Console.ReadLine();
                Console.Write("  2) Qual app/site/contexto principal? ");
                var appContext = Console.ReadLine();
                Console.Write("  3) Como validar que deu certo? ");
                var successCriteria = Console.ReadLine();
                Console.Write("  4) O que nao pode acontecer? ");
                var forbidden = Console.ReadLine();

                return new LearningSessionRequest
                {
                    TaskName = string.IsNullOrWhiteSpace(taskName) ? "Tarefa sem nome" : taskName.Trim(),
                    AppContext = string.IsNullOrWhiteSpace(appContext) ? "Desktop Windows" : appContext.Trim(),
                    SuccessCriteria = string.IsNullOrWhiteSpace(successCriteria) ? "Resultado esperado visivel no frame." : successCriteria.Trim(),
                    ForbiddenOutcomes = string.IsNullOrWhiteSpace(forbidden) ? "Nao executar acoes destrutivas." : forbidden.Trim()
                };
            }

            static (string First, string Remaining) SplitFirstToken(string input)
            {
                var text = input?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(text))
                {
                    return (string.Empty, string.Empty);
                }

                var firstSpace = text.IndexOf(' ');
                if (firstSpace < 0)
                {
                    return (text, string.Empty);
                }

                var first = text[..firstSpace].Trim();
                var rest = text[(firstSpace + 1)..].Trim();
                return (first, rest);
            }

            using var telegramHttpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(90)
            };
            Task? telegramTask = null;
            TelegramBotService? telegramBot = null;
            if (options.TelegramBotEnabled && !string.IsNullOrWhiteSpace(options.TelegramBotToken))
            {
                telegramBot = new TelegramBotService(
                    options,
                    telegramHttpClient,
                    captureService,
                    async (prompt, ct) =>
                    {
                        var result = await ExecuteTaskAsync(prompt, ct);
                        return result.AssistantText;
                    },
                    isAgentBusy: () => runLock.CurrentCount == 0);
                telegramTask = telegramBot.StartAsync(cancellation.Token);
            }
            else if (options.TelegramBotEnabled)
            {
                TerminalUi.WriteWarning("TelegramBotEnabled=true, mas TelegramBotToken nao foi definido.");
            }

            var pendingPrompt = firstPrompt;
            while (!cancellation.IsCancellationRequested)
            {
                var taskPrompt = ReadPrompt(pendingPrompt, options.Mission);
                pendingPrompt = null;

                if (ShouldExit(taskPrompt))
                {
                    TerminalUi.WriteShutdown("comando do usuário");
                    break;
                }

                if (await HandleLearningCommandAsync(taskPrompt, cancellation.Token))
                {
                    continue;
                }

                if (learningState.IsActive)
                {
                    await proceduralMemoryService.AddAnnotationAsync(learningState.SessionId, taskPrompt, cancellation.Token);
                    TerminalUi.WriteInfo("Anotacao de aprendizado registrada. Continue ou use 'aprender off'.");
                    continue;
                }

                var result = await ExecuteTaskAsync(taskPrompt, cancellation.Token);

                if (result.Status == AgentRunStatus.StoppedByUser)
                {
                    TerminalUi.WriteShutdown("parado pelo usuário");
                    break;
                }

                if (string.IsNullOrWhiteSpace(result.AssistantText))
                {
                    TerminalUi.WriteWarning("Resposta vazia do agente.");
                }

                TerminalUi.WriteInfo("Digite a próxima mensagem (ou 'sair').");
            }

            if (learningState.IsActive)
            {
                try
                {
                    await learningCaptureService.StopAsync(CancellationToken.None);
                    var stopped = await proceduralMemoryService.StopLearningSessionAsync(
                        learningState.SessionId,
                        options.LearningAutoSynthesizeOnStop,
                        CancellationToken.None);
                    TerminalUi.WriteInfo(stopped.Summary);
                }
                catch (Exception ex)
                {
                    TerminalUi.WriteWarning($"Falha ao encerrar sessao de aprendizado: {ex.Message}");
                }

                learningState.Deactivate();
            }

            if (!cancellation.IsCancellationRequested)
            {
                cancellation.Cancel();
            }

            if (telegramTask is not null)
            {
                try
                {
                    await telegramTask;
                }
                catch (OperationCanceledException)
                {
                }
            }
            telegramBot?.Dispose();

            return 0;
        }
        catch (OperationCanceledException)
        {
            TerminalUi.WriteShutdown("cancelado");
            return 0;
        }
        catch (Exception ex)
        {
            var errorMsg = $"Falha fatal: {ex.Message}\n{ex.StackTrace}";
            try {
                TerminalUi.WriteError(errorMsg);
                File.WriteAllText("crash.log", errorMsg);
                Console.WriteLine("\nErro gravado em crash.log. Pressione qualquer tecla para sair...");
                Console.ReadKey();
            } catch { /* ignorar falha no log */ }
            return 1;
        }
    }

    private sealed class LearningRuntimeState
    {
        public bool IsActive { get; private set; }
        public string SessionId { get; private set; } = string.Empty;
        public string TaskName { get; private set; } = string.Empty;

        public void Activate(LearningSessionInfo session)
        {
            IsActive = true;
            SessionId = session.SessionId;
            TaskName = session.TaskName;
        }

        public void Deactivate()
        {
            IsActive = false;
            SessionId = string.Empty;
            TaskName = string.Empty;
        }
    }

    private static string? ResolveCliPrompt(string[] cliArgs)
    {
        if (cliArgs.Length <= 0) return null;
        var fromArgs = string.Join(' ', cliArgs).Trim();
        return string.IsNullOrWhiteSpace(fromArgs) ? null : fromArgs.Trim();
    }

    private static string ReadPrompt(string? pendingPrompt, string fallbackMission)
    {
        if (!string.IsNullOrWhiteSpace(pendingPrompt)) return pendingPrompt;
        TerminalUi.WritePrompt();
        var fromConsole = Console.ReadLine();
        return string.IsNullOrWhiteSpace(fromConsole) ? fallbackMission : fromConsole.Trim();
    }

    private static bool ShouldExit(string prompt)
    {
        var normalized = prompt.Trim().ToLowerInvariant();
        return normalized is "sair" or "exit" or "quit";
    }
}

