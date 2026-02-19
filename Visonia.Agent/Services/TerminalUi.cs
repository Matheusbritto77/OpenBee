namespace OpenBee.Agent.Services;

/// <summary>
/// Renderiza interface visual no terminal com cores, ASCII art e formatação moderna.
/// </summary>
public static class TerminalUi
{
    private const string Version = "1.0.0";
    private const string Codename = "Honeycomb";

    /// <summary>
    /// Configura o terminal para suporte completo a UTF-8 e cores ANSI.
    /// </summary>
    public static void Initialize()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.InputEncoding = System.Text.Encoding.UTF8;

        try
        {
            Console.Title = $"🐝 OpenBee Agent v{Version}";
        }
        catch { /* ambiente sem suporte a título */ }

        EnableVirtualTerminal();
    }

    /// <summary>
    /// Exibe a splash screen com abelha ASCII e informações do agente.
    /// </summary>
    public static void ShowSplash()
    {
        Console.Clear();

        WriteGradientLine("╔══════════════════════════════════════════════════════════════════╗", ConsoleColor.DarkYellow);
        WriteGradientLine("║                                                                  ║", ConsoleColor.DarkYellow);

        WriteCentered("          \\     /", ConsoleColor.Yellow);
        WriteCentered("       .-.(\\_V_/).-.", ConsoleColor.Yellow);
        WriteCentered("      /   (o   o)   \\", ConsoleColor.Yellow);
        WriteCentered("     |  .-\\  ^  /-.  |", ConsoleColor.Yellow);
        WriteCentered("     | /   |===|   \\ |", ConsoleColor.DarkYellow);
        WriteCentered("      \\    |===|    /", ConsoleColor.DarkYellow);
        WriteCentered("       '._/|___|\\_.'", ConsoleColor.DarkYellow);
        WriteCentered("          /  |  \\", ConsoleColor.DarkYellow);
        WriteCentered("         /___|___\\", ConsoleColor.DarkYellow);

        Console.WriteLine();

        WriteColorLine("       ██████╗ ██████╗ ███████╗███╗   ██╗", ConsoleColor.DarkYellow);
        WriteColorLine("      ██╔═══██╗██╔══██╗██╔════╝████╗  ██║", ConsoleColor.DarkYellow);
        WriteColorLine("      ██║   ██║██████╔╝█████╗  ██╔██╗ ██║", ConsoleColor.Yellow);
        WriteColorLine("      ██║   ██║██╔═══╝ ██╔══╝  ██║╚██╗██║", ConsoleColor.Yellow);
        WriteColorLine("      ╚██████╔╝██║     ███████╗██║ ╚████║", ConsoleColor.DarkYellow);
        WriteColorLine("       ╚═════╝ ╚═╝     ╚══════╝╚═╝  ╚═══╝", ConsoleColor.DarkYellow);

        WriteColorLine("      ██████╗ ███████╗███████╗", ConsoleColor.Yellow);
        WriteColorLine("      ██╔══██╗██╔════╝██╔════╝", ConsoleColor.Yellow);
        WriteColorLine("      ██████╔╝█████╗  █████╗  ", ConsoleColor.DarkYellow);
        WriteColorLine("      ██╔══██╗██╔══╝  ██╔══╝  ", ConsoleColor.DarkYellow);
        WriteColorLine("      ██████╔╝███████╗███████╗", ConsoleColor.Yellow);
        WriteColorLine("      ╚═════╝ ╚══════╝╚══════╝", ConsoleColor.Yellow);

        Console.WriteLine();

        WriteGradientLine("║                                                                  ║", ConsoleColor.DarkYellow);
        WriteGradientLine("╚══════════════════════════════════════════════════════════════════╝", ConsoleColor.DarkYellow);

        Console.WriteLine();

        WriteLabel("  🐝 Versão", $"v{Version} ({Codename})");
        WriteLabel("  ⚡ Runtime", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
        WriteLabel("  🖥️  SO", System.Runtime.InteropServices.RuntimeInformation.OSDescription);
        WriteLabel("  🕐 Início", DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss"));

        Console.WriteLine();
        WriteSeparator();
    }

    /// <summary>
    /// Exibe informações de configuração do agente no boot.
    /// </summary>
    public static void ShowConfig(string model, string mission)
    {
        WriteSection("⚙️  Configuração");
        WriteLabel("  🤖 Modelo", model);
        WriteLabel("  🎯 Missão", mission.Length > 60 ? mission[..57] + "..." : mission);
        WriteSeparator();
    }

    /// <summary>
    /// Exibe mensagem de prontidão com instruções de uso.
    /// </summary>
    public static void ShowReady()
    {
        Console.WriteLine();
        WriteColorLine("  ✅ OpenBee está pronto para operar!", ConsoleColor.Green);
        WriteColorLine("  📝 Digite sua tarefa abaixo ou pressione Esc para parar.", ConsoleColor.DarkGray);
        WriteSeparator();
    }

    /// <summary>
    /// Prompt bonito para entrada do usuário.
    /// </summary>
    public static void WritePrompt()
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.Write("  🐝 ");
        Console.ForegroundColor = ConsoleColor.White;
        Console.Write("OpenBee");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write(" › ");
        Console.ResetColor();
    }

    /// <summary>
    /// Mensagem de ação da IA.
    /// </summary>
    public static void WriteAiMessage(string text)
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.Write("  🤖 IA: ");
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine(text);
        Console.ResetColor();
    }

    /// <summary>
    /// Mensagem de planejamento da IA (modo verbose).
    /// </summary>
    public static void WriteAiPlan(string text)
    {
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.Write("  💭 Planejamento: ");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.WriteLine(text);
        Console.ResetColor();
    }

    /// <summary>
    /// Resultado de execução de ferramenta.
    /// </summary>
    public static void WriteToolResult(string toolName, string output)
    {
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.Write($"  🔧 {toolName}");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write(" → ");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.WriteLine(output.Length > 200 ? output[..197] + "..." : output);
        Console.ResetColor();
    }

    /// <summary>
    /// Mensagem de aviso.
    /// </summary>
    public static void WriteWarning(string text)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"  ⚠️  {text}");
        Console.ResetColor();
    }

    /// <summary>
    /// Mensagem de erro.
    /// </summary>
    public static void WriteError(string text)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"  ❌ {text}");
        Console.ResetColor();
    }

    /// <summary>
    /// Mensagem de sucesso.
    /// </summary>
    public static void WriteSuccess(string text)
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"  ✅ {text}");
        Console.ResetColor();
    }

    /// <summary>
    /// Info geral.
    /// </summary>
    public static void WriteInfo(string text)
    {
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.WriteLine($"  ℹ️  {text}");
        Console.ResetColor();
    }

    /// <summary>
    /// Mensagem de guard/bloqueio.
    /// </summary>
    public static void WriteGuard(string text)
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"  🛡️  {text}");
        Console.ResetColor();
    }

    /// <summary>
    /// Banner de desktop indisponível (UAC, etc).
    /// </summary>
    public static void WriteDesktopUnavailable()
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("  ╔══════════════════════════════════════════════════════════════╗");
        Console.WriteLine("  ║  ⏸️  Desktop indisponível (possível UAC ou tela bloqueada)   ║");
        Console.WriteLine("  ║     O agente está PAUSADO.                                  ║");
        Console.WriteLine("  ║                                                              ║");
        Console.WriteLine("  ║  🔑 Resolva manualmente:                                    ║");
        Console.WriteLine("  ║     • Se for UAC, clique em Sim/Yes                         ║");
        Console.WriteLine("  ║     • Se a tela estiver bloqueada, desbloqueie               ║");
        Console.WriteLine("  ║                                                              ║");
        Console.WriteLine("  ║  O agente retomará automaticamente.                         ║");
        Console.WriteLine("  ╚══════════════════════════════════════════════════════════════╝");
        Console.ResetColor();
        Console.WriteLine();
    }

    /// <summary>
    /// Mensagem de desktop recuperado.
    /// </summary>
    public static void WriteDesktopRecovered()
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("  ▶️  Desktop acessível novamente. Retomando operação...");
        Console.ResetColor();
    }

    /// <summary>
    /// Mensagem de aguardando desktop (retry periódico).
    /// </summary>
    public static void WriteDesktopWaiting(int elapsedSeconds)
    {
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"  ⏳ Aguardando desktop... ({elapsedSeconds}s)");
        Console.ResetColor();
    }

    /// <summary>
    /// Timeout de desktop.
    /// </summary>
    public static void WriteDesktopTimeout()
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine("  ⛔ Desktop indisponível por tempo prolongado. Abortando turno.");
        Console.ResetColor();
    }

    /// <summary>
    /// Encerramento do agente.
    /// </summary>
    public static void WriteShutdown(string reason)
    {
        Console.WriteLine();
        WriteSeparator();
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"  🐝 OpenBee encerrado — {reason}");
        Console.ResetColor();
        WriteSeparator();
    }

    // ──────────────────── Helpers ────────────────────

    private static void WriteLabel(string label, string value)
    {
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write($"{label}: ");
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine(value);
        Console.ResetColor();
    }

    private static void WriteSection(string title)
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.WriteLine($"  ── {title} ──────────────────────────────────────────────");
        Console.ResetColor();
    }

    private static void WriteSeparator()
    {
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine("  ─────────────────────────────────────────────────────────────");
        Console.ResetColor();
    }

    private static void WriteColorLine(string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.WriteLine(text);
        Console.ResetColor();
    }

    private static void WriteGradientLine(string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.WriteLine($"  {text}");
        Console.ResetColor();
    }

    private static void WriteCentered(string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.WriteLine($"            {text}");
        Console.ResetColor();
    }

    /// <summary>
    /// Habilita Virtual Terminal Processing para cores ANSI no Windows.
    /// </summary>
    private static void EnableVirtualTerminal()
    {
        try
        {
            var stdHandle = GetStdHandle(-11); // STD_OUTPUT_HANDLE
            if (GetConsoleMode(stdHandle, out var mode))
            {
                SetConsoleMode(stdHandle, mode | 0x0004); // ENABLE_VIRTUAL_TERMINAL_PROCESSING
            }
        }
        catch { /* ambiente sem suporte */ }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}
