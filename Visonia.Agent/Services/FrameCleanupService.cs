namespace OpenBee.Agent.Services;

/// <summary>
/// Serviço responsável pela limpeza automática de frames antigos
/// salvos em disco (diretório de debug/log) e pressão de memória.
/// </summary>
public sealed class FrameCleanupService : IDisposable
{
    private const int DefaultMaxAgeMinutes = 5;
    private const int DefaultCleanupIntervalMs = 30_000;

    private readonly string _frameDirectory;
    private readonly int _maxAgeMinutes;
    private readonly System.Threading.Timer _cleanupTimer;
    private readonly object _lock = new();
    private bool _disposed;

    public FrameCleanupService(string? frameDirectory = null, int maxAgeMinutes = DefaultMaxAgeMinutes)
    {
        _frameDirectory = frameDirectory ?? Path.Combine(Path.GetTempPath(), "visonia_frames");
        _maxAgeMinutes = Math.Max(1, maxAgeMinutes);
        _cleanupTimer = new System.Threading.Timer(OnCleanupTick, null, DefaultCleanupIntervalMs, DefaultCleanupIntervalMs);
    }

    /// <summary>
    /// Retorna o diretório configurado para frames temporários.
    /// </summary>
    public string FrameDirectory => _frameDirectory;

    /// <summary>
    /// Garante que o diretório de frames existe.
    /// </summary>
    public void EnsureDirectory()
    {
        lock (_lock)
        {
            if (!Directory.Exists(_frameDirectory))
            {
                Directory.CreateDirectory(_frameDirectory);
            }
        }
    }

    /// <summary>
    /// Remove todos os arquivos de imagem mais antigos que o limite configurado.
    /// </summary>
    public int PurgeExpiredFrames()
    {
        lock (_lock)
        {
            return !Directory.Exists(_frameDirectory) ? 0 : ExecutePurge();
        }
    }

    /// <summary>
    /// Remove TODOS os frames do diretório, independente da idade.
    /// Útil ao finalizar uma sessão.
    /// </summary>
    public int PurgeAllFrames()
    {
        lock (_lock)
        {
            return !Directory.Exists(_frameDirectory) ? 0 : ExecuteFullPurge();
        }
    }

    /// <summary>
    /// Remove data URLs pesados de resultados antigos para reduzir pressão de memória.
    /// Retorna quantidade de strings limpas.
    /// </summary>
    public static int SanitizeRecentResults(Queue<Models.ToolExecutionResult> results, int keepRecent = 4)
    {
        var sanitized = 0;
        var items = results.ToArray();
        var cutoff = Math.Max(0, items.Length - keepRecent);

        for (var i = 0; i < cutoff; i++)
        {
            var item = items[i];
            if (!ContainsHeavyPayload(item.OutputJson)) continue;

            items[i] = item with { OutputJson = StripDataUrls(item.OutputJson) };
            sanitized++;
        }

        if (sanitized <= 0) return sanitized;

        results.Clear();
        foreach (var item in items)
        {
            results.Enqueue(item);
        }

        return sanitized;
    }

    private void OnCleanupTick(object? state)
    {
        try
        {
            var removed = PurgeExpiredFrames();
            if (removed > 0)
            {
                Console.WriteLine($"[CLEANUP] {removed} frame(s) expirado(s) removido(s).");
            }
        }
        catch
        {
            // silencia erros de cleanup para não interromper o agente
        }
    }

    private int ExecutePurge()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-_maxAgeMinutes);
        var removed = 0;

        foreach (var file in EnumerateFrameFiles())
        {
            if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;

            TryDelete(file);
            removed++;
        }

        return removed;
    }

    private int ExecuteFullPurge()
    {
        var removed = 0;

        foreach (var file in EnumerateFrameFiles())
        {
            TryDelete(file);
            removed++;
        }

        return removed;
    }

    private IEnumerable<string> EnumerateFrameFiles()
    {
        var extensions = new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp", "*.webp" };

        return extensions.SelectMany(ext =>
            Directory.EnumerateFiles(_frameDirectory, ext, SearchOption.TopDirectoryOnly));
    }

    private static void TryDelete(string filePath)
    {
        try { File.Delete(filePath); }
        catch { /* arquivo em uso ou sem permissão — ignora */ }
    }

    private static bool ContainsHeavyPayload(string json) =>
        json.Contains("data:image/", StringComparison.OrdinalIgnoreCase) ||
        json.Length > 10_000;

    private static string StripDataUrls(string json)
    {
        const string marker = "\"data:image/";
        var result = json;
        var idx = result.IndexOf(marker, StringComparison.OrdinalIgnoreCase);

        while (idx >= 0)
        {
            var quoteStart = idx + 1; // posição do 'd' em data:
            var quoteEnd = result.IndexOf('"', quoteStart + 10);
            result = quoteEnd > quoteStart
                ? result[..quoteStart] + "[frame_data_removed]" + result[quoteEnd..]
                : result[..quoteStart] + "[frame_data_removed]\"";

            idx = result.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cleanupTimer.Dispose();

        var removed = PurgeAllFrames();
        if (removed > 0)
        {
            Console.WriteLine($"[CLEANUP] Sessao encerrada — {removed} frame(s) removido(s).");
        }
    }
}
