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
            TerminalUi.Initialize();
            TerminalUi.ShowSplash();

            var options = OptionsLoader.Load(Environment.CurrentDirectory);
            var firstPrompt = ResolveCliPrompt(args);

            TerminalUi.ShowConfig(options.Model, options.Mission);

            using var httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(options.HttpTimeoutSeconds)
            };

            using var captureService = new ScreenCaptureService(options);
            using var inputService = new InputControlService(options);
            using var cleanupService = new FrameCleanupService();

            var modelClient = new OpenAiToolAgentClient(httpClient, options);
            var safetyPolicy = new ToolSafetyPolicy(options);
            var toolExecutor = new DesktopToolExecutor(options, inputService, captureService, safetyPolicy);
            var conversation = new ConversationState();
            using var runLock = new SemaphoreSlim(1, 1);

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cancellation.Cancel();
            };

            TerminalUi.ShowReady();

            async Task<AgentTurnResult> ExecuteTaskAsync(string prompt, CancellationToken ct)
            {
                await runLock.WaitAsync(ct);
                try
                {
                    var runner = new AgentRunner(options, captureService, modelClient, toolExecutor, cleanupService);
                    var result = await runner.RunAsync(prompt, conversation, ct);

                    if (result.Status != AgentRunStatus.StoppedByUser)
                    {
                        conversation.AddUser(prompt);
                        conversation.AddAssistant(result.AssistantText);
                    }

                    return result;
                }
                finally
                {
                    runLock.Release();
                }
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
                    });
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

