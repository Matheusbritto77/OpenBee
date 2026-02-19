namespace OpenBee.Agent.Services;

public static class TerminalUi
{
    private const string Version = "1.0.0";
    private const string Codename = "Honeycomb";

    public static void Initialize()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.InputEncoding = System.Text.Encoding.UTF8;
        TrySetUtf8CodePage();

        try
        {
            Console.Title = $"OpenBee Agent v{Version}";
        }
        catch
        {
        }

        EnableVirtualTerminal();
    }

    public static void ShowSplash()
    {
        Console.Clear();
        WriteBar(ConsoleColor.DarkYellow);
        WriteLineCentered("OPENBEE AGENT", ConsoleColor.White);
        WriteLineCentered("terminal-first desktop automation", ConsoleColor.DarkYellow);
        WriteBar(ConsoleColor.DarkYellow);
        Console.WriteLine();

        WriteAsciiLogo();
        Console.WriteLine();

        WritePanel(
            "Runtime",
            [
                ("Version", $"v{Version} ({Codename})"),
                ("Framework", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription),
                ("OS", System.Runtime.InteropServices.RuntimeInformation.OSDescription),
                ("Started", DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss"))
            ]);
    }

    public static void ShowConfig(string model, string mission)
    {
        WritePanel(
            "Configuration",
            [
                ("Model", model),
                ("Mission", FitText(mission, 74))
            ]);
    }

    public static void ShowReady()
    {
        WriteSuccess("OpenBee ready.");
        WriteInfo("Type your task and press Enter. Press Esc to stop.");
        WriteThinSeparator();
    }

    public static void WritePrompt()
    {
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.DarkYellow;
        Console.Write("openbee");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write("@local");
        Console.ForegroundColor = ConsoleColor.White;
        Console.Write(" $ ");
        Console.ResetColor();
    }

    public static void WriteAiMessage(string text) => WriteTagged("AI", text, ConsoleColor.Cyan);
    public static void WriteAiPlan(string text) => WriteTagged("PLAN", text, ConsoleColor.DarkCyan);
    public static void WriteWarning(string text) => WriteTagged("WARN", text, ConsoleColor.Yellow);
    public static void WriteError(string text) => WriteTagged("ERROR", text, ConsoleColor.Red);
    public static void WriteSuccess(string text) => WriteTagged("OK", text, ConsoleColor.Green);
    public static void WriteInfo(string text) => WriteTagged("INFO", text, ConsoleColor.DarkCyan);
    public static void WriteGuard(string text) => WriteTagged("GUARD", text, ConsoleColor.DarkYellow);

    public static void WriteToolResult(string toolName, string output)
    {
        var trimmed = FitText(output, 220);
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.Write("TOOL ");
        Console.ForegroundColor = ConsoleColor.White;
        Console.Write(toolName);
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write(" -> ");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.WriteLine(trimmed);
        Console.ResetColor();
    }

    public static void WriteDesktopUnavailable()
    {
        WritePanel(
            "Desktop Unavailable",
            [
                ("State", "paused (possible UAC / lock screen)"),
                ("Action", "resolve manually and OpenBee will auto-resume"),
                ("Hints", "click Yes on UAC or unlock desktop")
            ],
            ConsoleColor.Yellow);
    }

    public static void WriteDesktopRecovered()
    {
        WriteSuccess("Desktop is available again. Resuming.");
    }

    public static void WriteDesktopWaiting(int elapsedSeconds)
    {
        WriteInfo($"Waiting for desktop availability... {elapsedSeconds}s");
    }

    public static void WriteDesktopTimeout()
    {
        WriteError("Desktop unavailable for too long. Aborting turn.");
    }

    public static void WriteShutdown(string reason)
    {
        Console.WriteLine();
        WriteBar(ConsoleColor.DarkYellow);
        WriteTagged("BYE", $"OpenBee stopped: {reason}", ConsoleColor.DarkYellow);
        WriteBar(ConsoleColor.DarkYellow);
    }

    private static void WriteAsciiLogo()
    {
        var lines = new[]
        {
            "  ██████╗ ██████╗ ███████╗███╗   ██╗      ██████╗ ███████╗███████╗",
            " ██╔═══██╗██╔══██╗██╔════╝████╗  ██║      ██╔══██╗██╔════╝██╔════╝",
            " ██║   ██║██████╔╝█████╗  ██╔██╗ ██║█████╗██████╔╝█████╗  █████╗",
            " ██║   ██║██╔═══╝ ██╔══╝  ██║╚██╗██║╚════╝██╔══██╗██╔══╝  ██╔══╝",
            " ╚██████╔╝██║     ███████╗██║ ╚████║      ██████╔╝███████╗███████╗",
            "  ╚═════╝ ╚═╝     ╚══════╝╚═╝  ╚═══╝      ╚═════╝ ╚══════╝╚══════╝"
        };

        foreach (var line in lines)
        {
            WriteLineCentered(line, ConsoleColor.Yellow);
        }
    }

    private static void WritePanel(string title, IEnumerable<(string Key, string Value)> rows, ConsoleColor? accent = null)
    {
        var borderColor = accent ?? ConsoleColor.DarkYellow;
        var width = Math.Max(68, Math.Min(96, Console.WindowWidth - 2));
        var innerWidth = width - 2;

        Console.ForegroundColor = borderColor;
        Console.WriteLine("+" + new string('-', innerWidth) + "+");
        Console.ResetColor();

        Console.ForegroundColor = ConsoleColor.White;
        Console.Write("| ");
        Console.Write(title);
        Console.ForegroundColor = ConsoleColor.DarkGray;
        var pad = innerWidth - title.Length - 1;
        if (pad > 0)
        {
            Console.Write(new string(' ', pad));
        }

        Console.WriteLine("|");
        Console.ResetColor();

        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine("|" + new string('-', innerWidth) + "|");
        Console.ResetColor();

        foreach (var (key, value) in rows)
        {
            var line = $"{key,-14}: {value}";
            line = line.Length > innerWidth ? line[..innerWidth] : line.PadRight(innerWidth);
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write("|");
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(line);
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine("|");
            Console.ResetColor();
        }

        Console.ForegroundColor = borderColor;
        Console.WriteLine("+" + new string('-', innerWidth) + "+");
        Console.ResetColor();
        Console.WriteLine();
    }

    private static void WriteTagged(string tag, string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.Write($"[{tag}] ");
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine(text);
        Console.ResetColor();
    }

    private static void WriteBar(ConsoleColor color)
    {
        var width = Math.Max(40, Math.Min(96, Console.WindowWidth - 2));
        Console.ForegroundColor = color;
        Console.WriteLine(new string('═', width));
        Console.ResetColor();
    }

    private static void WriteThinSeparator()
    {
        var width = Math.Max(40, Math.Min(96, Console.WindowWidth - 2));
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine(new string('─', width));
        Console.ResetColor();
    }

    private static void WriteLineCentered(string text, ConsoleColor color)
    {
        var width = Math.Max(40, Math.Min(96, Console.WindowWidth - 2));
        var left = Math.Max(0, (width - text.Length) / 2);
        Console.ForegroundColor = color;
        Console.WriteLine(new string(' ', left) + text);
        Console.ResetColor();
    }

    private static string FitText(string value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value.Length <= max ? value : value[..(max - 3)] + "...";
    }

    private static void EnableVirtualTerminal()
    {
        try
        {
            var stdHandle = GetStdHandle(-11);
            if (GetConsoleMode(stdHandle, out var mode))
            {
                SetConsoleMode(stdHandle, mode | 0x0004);
            }
        }
        catch
        {
        }
    }

    private static void TrySetUtf8CodePage()
    {
        try
        {
            // 65001 = UTF-8 code page. Helps terminals render unicode/emoji better.
            SetConsoleOutputCP(65001);
            SetConsoleCP(65001);
        }
        catch
        {
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleOutputCP(uint wCodePageID);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleCP(uint wCodePageID);
}
