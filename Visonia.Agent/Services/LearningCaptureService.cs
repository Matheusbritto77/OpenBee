using System.Drawing;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Threading.Channels;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class LearningCaptureService : IAsyncDisposable
{
    private readonly AgentOptions _options;
    private readonly ScreenCaptureService _captureService;
    private readonly ProceduralMemoryService _memoryService;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private CancellationTokenSource? _runCts;
    private Task? _captureTask;
    private Task? _persistTask;
    private Channel<CapturedSample>? _channel;
    private string? _sessionId;
    private int _storedKeyframes;
    private bool _running;

    public LearningCaptureService(
        AgentOptions options,
        ScreenCaptureService captureService,
        ProceduralMemoryService memoryService)
    {
        _options = options;
        _captureService = captureService;
        _memoryService = memoryService;
    }

    public bool IsRunning => _running;

    public async Task StartAsync(string sessionId, CancellationToken cancellationToken)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (_running)
            {
                throw new InvalidOperationException("Captura de aprendizado ja esta ativa.");
            }

            _sessionId = sessionId;
            _storedKeyframes = 0;
            _channel = Channel.CreateBounded<CapturedSample>(new BoundedChannelOptions(48)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.DropOldest
            });

            _runCts = new CancellationTokenSource();
            _captureTask = Task.Run(() => CaptureLoopAsync(_runCts.Token), _runCts.Token);
            _persistTask = Task.Run(() => PersistLoopAsync(_runCts.Token), _runCts.Token);
            _running = true;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (!_running)
            {
                return;
            }

            _runCts?.Cancel();
            if (_channel is not null)
            {
                _channel.Writer.TryComplete();
            }

            if (_captureTask is not null)
            {
                try { await _captureTask; } catch (OperationCanceledException) { }
            }

            if (_persistTask is not null)
            {
                try { await _persistTask; } catch (OperationCanceledException) { }
            }

            _sessionId = null;
            _runCts?.Dispose();
            _runCts = null;
            _captureTask = null;
            _persistTask = null;
            _channel = null;
            _running = false;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task CaptureLoopAsync(CancellationToken cancellationToken)
    {
        if (_sessionId is null || _channel is null)
        {
            return;
        }

        var baseIntervalMs = Math.Max(80, 1000 / Math.Max(1, _options.LearningBaseFps));
        var burstIntervalMs = Math.Max(50, 1000 / Math.Max(2, _options.LearningBurstFps));
        var burstDuration = TimeSpan.FromMilliseconds(Math.Max(600, _options.LearningBurstDurationMs));

        ulong? previousHash = null;
        (double X, double Y)? previousCursor = null;
        var burstUntil = DateTimeOffset.MinValue;
        var lastStoredAt = DateTimeOffset.MinValue;
        var sequence = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            if (_storedKeyframes >= Math.Max(20, _options.LearningMaxKeyframesPerSession))
            {
                await Task.Delay(baseIntervalMs, cancellationToken);
                continue;
            }

            ScreenFrame frame;
            try
            {
                frame = _captureService.Capture(_options.FrameMaxWidth);
            }
            catch
            {
                await Task.Delay(baseIntervalMs, cancellationToken);
                continue;
            }

            var frameHash = ComputePerceptualHash(frame.PngBytes);
            var cursor = frame.CursorNormalized();

            var hashDistance = previousHash.HasValue
                ? ComputeNormalizedHashDistance(previousHash.Value, frameHash)
                : 1.0;
            var cursorDistance = previousCursor.HasValue
                ? Math.Sqrt(
                    Math.Pow(cursor.X - previousCursor.Value.X, 2) +
                    Math.Pow(cursor.Y - previousCursor.Value.Y, 2))
                : 0.0;

            var activityScore = Math.Clamp((hashDistance * 0.72) + (Math.Min(1.0, cursorDistance * 3.0) * 0.28), 0, 1);
            if (activityScore >= 0.075)
            {
                burstUntil = DateTimeOffset.UtcNow.Add(burstDuration);
            }

            var inBurst = DateTimeOffset.UtcNow <= burstUntil;
            var minSpacingMs = inBurst ? 120 : 420;
            var shouldStore =
                previousHash is null ||
                hashDistance >= _options.LearningKeyframeMinHashDistance ||
                activityScore >= 0.11 ||
                (DateTimeOffset.UtcNow - lastStoredAt).TotalMilliseconds >= minSpacingMs;

            if (shouldStore)
            {
                sequence++;
                var sample = new CapturedSample
                {
                    Sequence = sequence,
                    CapturedAt = frame.CapturedAt,
                    Frame = frame,
                    FrameHash = frameHash,
                    HashDistance = hashDistance,
                    ActivityScore = activityScore,
                    CursorX = cursor.X,
                    CursorY = cursor.Y,
                    InBurst = inBurst
                };

                await _channel.Writer.WriteAsync(sample, cancellationToken);
                lastStoredAt = DateTimeOffset.UtcNow;
            }

            previousHash = frameHash;
            previousCursor = cursor;
            var delay = inBurst ? burstIntervalMs : baseIntervalMs;
            await Task.Delay(delay, cancellationToken);
        }
    }

    private async Task PersistLoopAsync(CancellationToken cancellationToken)
    {
        if (_sessionId is null || _channel is null)
        {
            return;
        }

        var evidenceDir = Path.Combine(_memoryService.EvidenceRootPath, _sessionId);
        Directory.CreateDirectory(evidenceDir);

        await foreach (var sample in _channel.Reader.ReadAllAsync(cancellationToken))
        {
            if (_storedKeyframes >= Math.Max(20, _options.LearningMaxKeyframesPerSession))
            {
                continue;
            }

            try
            {
                var fileName = $"{sample.Sequence:00000}_{sample.CapturedAt:yyyyMMdd_HHmmssfff}.jpg";
                var fullPath = Path.Combine(evidenceDir, fileName);
                await File.WriteAllBytesAsync(fullPath, sample.Frame.PngBytes, cancellationToken);

                var metadata = JsonSerializer.Serialize(new
                {
                    burst = sample.InBurst,
                    frame_width = sample.Frame.FrameWidth,
                    frame_height = sample.Frame.FrameHeight
                });

                var frameEvent = new LearningFrameEvent
                {
                    SessionId = _sessionId,
                    Sequence = sample.Sequence,
                    CapturedAt = sample.CapturedAt,
                    EvidencePath = fullPath,
                    FrameHash = sample.FrameHash.ToString("X16", CultureInfo.InvariantCulture),
                    HashDistance = sample.HashDistance,
                    ActivityScore = sample.ActivityScore,
                    CursorX = sample.CursorX,
                    CursorY = sample.CursorY,
                    Annotation = string.Empty,
                    MetadataJson = metadata
                };

                await _memoryService.RecordFrameEventAsync(frameEvent, cancellationToken);
                _storedKeyframes++;
            }
            catch
            {
                // continua com o proximo sample sem derrubar a sessao.
            }
        }
    }

    private static ulong ComputePerceptualHash(byte[] imageBytes)
    {
        using var sourceStream = new MemoryStream(imageBytes);
        using var source = new Bitmap(sourceStream);
        using var scaled = new Bitmap(8, 8);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.DrawImage(source, 0, 0, 8, 8);
        }

        var values = new byte[64];
        var sum = 0;
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var pixel = scaled.GetPixel(x, y);
                var gray = (byte)((pixel.R * 0.299) + (pixel.G * 0.587) + (pixel.B * 0.114));
                values[(y * 8) + x] = gray;
                sum += gray;
            }
        }

        var avg = sum / 64.0;
        ulong hash = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] >= avg)
            {
                hash |= 1UL << i;
            }
        }

        return hash;
    }

    private static double ComputeNormalizedHashDistance(ulong left, ulong right)
    {
        var xor = left ^ right;
        var bits = BitOperations.PopCount(xor);
        return bits / 64.0;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _lifecycleLock.Dispose();
    }

    private sealed class CapturedSample
    {
        public required int Sequence { get; init; }
        public required DateTimeOffset CapturedAt { get; init; }
        public required ScreenFrame Frame { get; init; }
        public required ulong FrameHash { get; init; }
        public required double HashDistance { get; init; }
        public required double ActivityScore { get; init; }
        public required double CursorX { get; init; }
        public required double CursorY { get; init; }
        public required bool InBurst { get; init; }
    }
}
