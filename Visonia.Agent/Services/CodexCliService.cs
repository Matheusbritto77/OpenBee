using System.Diagnostics;
using System.Text;

namespace OpenBee.Agent.Services;

public static class CodexCliService
{
    public static async Task EnsureLoggedInAsync(
        string workingDirectory,
        int timeoutSeconds,
        string? configuredExecutable,
        CancellationToken cancellationToken)
    {
        var codexExe = ResolveCodexExecutable(configuredExecutable);
        var status = await RunProcessAsync(
            codexExe,
            new[] { "login", "status" },
            workingDirectory,
            TimeSpan.FromSeconds(Math.Max(10, timeoutSeconds)),
            cancellationToken);

        var statusOutput = $"{status.StdOut}\n{status.StdErr}";
        if (status.ExitCode == 0 && statusOutput.Contains("logged in", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Console.WriteLine("  ℹ️  Sessao Codex nao encontrada. Iniciando login por device auth...");
        var login = await RunProcessAsync(
            codexExe,
            new[] { "login", "--device-auth" },
            workingDirectory,
            TimeSpan.FromSeconds(Math.Max(30, timeoutSeconds)),
            cancellationToken,
            printOutputToConsole: true);

        if (login.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "Falha no login Codex CLI. Execute manualmente: `codex login --device-auth`.");
        }
    }

    public static async Task<string> RunExecAsync(
        string workingDirectory,
        string? configuredExecutable,
        string model,
        string prompt,
        IReadOnlyList<string> imagePaths,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var codexExe = ResolveCodexExecutable(configuredExecutable);
        var outputPath = Path.Combine(Path.GetTempPath(), $"codex_last_{Guid.NewGuid():N}.txt");
        try
        {
            var args = new List<string>
            {
                "exec",
                "--skip-git-repo-check",
                "--sandbox",
                "read-only",
                "--output-last-message",
                outputPath
            };

            if (!string.IsNullOrWhiteSpace(model))
            {
                args.Add("--model");
                args.Add(model.Trim());
            }

            foreach (var image in imagePaths)
            {
                if (!string.IsNullOrWhiteSpace(image))
                {
                    args.Add("--image");
                    args.Add(image);
                }
            }

            var run = await RunProcessAsync(
                codexExe,
                args,
                workingDirectory,
                TimeSpan.FromSeconds(Math.Max(20, timeoutSeconds)),
                cancellationToken,
                stdinText: prompt);

            var lastMessage = File.Exists(outputPath)
                ? await File.ReadAllTextAsync(outputPath, cancellationToken)
                : string.Empty;

            if (run.ExitCode != 0)
            {
                var stderrTail = Tail(run.StdErr, 800);
                var stdoutTail = Tail(run.StdOut, 800);
                throw new InvalidOperationException(
                    $"codex exec falhou (exit={run.ExitCode}). stderr={stderrTail} stdout={stdoutTail}");
            }

            return string.IsNullOrWhiteSpace(lastMessage) ? run.StdOut : lastMessage;
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                try { File.Delete(outputPath); } catch { }
            }
        }
    }

    private static async Task<ProcessResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        bool printOutputToConsole = false,
        string? stdinText = null)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdinText is not null,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in args)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stdout.AppendLine(e.Data);
                if (printOutputToConsole)
                {
                    Console.WriteLine($"  ℹ️  {e.Data}");
                }
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stderr.AppendLine(e.Data);
                if (printOutputToConsole)
                {
                    Console.WriteLine($"  ℹ️  {e.Data}");
                }
            }
        };

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Falha ao iniciar processo: {fileName}");
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Nao foi possivel iniciar '{fileName}'. Configure Agent.CodexCliExecutable ou CODEX_CLI_EXECUTABLE com o caminho completo do codex. Detalhe: {ex.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (stdinText is not null)
        {
            await process.StandardInput.WriteAsync(stdinText);
            await process.StandardInput.FlushAsync();
            process.StandardInput.Close();
        }

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }

            throw new TimeoutException($"Timeout ao executar: {fileName} {string.Join(' ', args)}");
        }

        return new ProcessResult
        {
            ExitCode = process.ExitCode,
            StdOut = stdout.ToString(),
            StdErr = stderr.ToString()
        };
    }

    private static string ResolveCodexExecutable(string? configuredExecutable)
    {
        if (!string.IsNullOrWhiteSpace(configuredExecutable))
        {
            var candidate = configuredExecutable.Trim().Trim('"');
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var envExecutable = Environment.GetEnvironmentVariable("CODEX_CLI_EXECUTABLE");
        if (!string.IsNullOrWhiteSpace(envExecutable))
        {
            var candidate = envExecutable.Trim().Trim('"');
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var fromPath = TryResolveFromWhere();
        if (!string.IsNullOrWhiteSpace(fromPath))
        {
            return fromPath;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appDataRoaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var candidates = new[]
        {
            Path.Combine(appDataRoaming, "npm", "codex.cmd"),
            Path.Combine(appDataRoaming, "npm", "codex"),
            Path.Combine(localAppData, "Programs", "OpenAI Codex", "codex.exe"),
            Path.Combine(localAppData, "Programs", "codex", "codex.exe"),
            Path.Combine(userProfile, ".cargo", "bin", "codex.exe"),
            Path.Combine(userProfile, ".cargo", "bin", "codex"),
            "codex"
        };

        foreach (var candidate in candidates)
        {
            if (string.Equals(candidate, "codex", StringComparison.Ordinal))
            {
                continue;
            }

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "codex";
    }

    private static string TryResolveFromWhere()
    {
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "where.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            process.StartInfo.ArgumentList.Add("codex");
            if (!process.Start())
            {
                return string.Empty;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(1200);
            if (process.ExitCode != 0)
            {
                return string.Empty;
            }

            var first = output
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();

            return string.IsNullOrWhiteSpace(first) ? string.Empty : first;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string Tail(string input, int max)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var value = input.Trim();
        return value.Length <= max ? value : value[^max..];
    }

    private sealed class ProcessResult
    {
        public required int ExitCode { get; init; }
        public required string StdOut { get; init; }
        public required string StdErr { get; init; }
    }
}
