using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class ScreenCaptureService : IDisposable
{
    private const int CursorHighlightRadius = 18;
    private const int CursorHighlightThickness = 3;
    private const string JpegMime = "image/jpeg";

    private readonly int _jpegQuality;

    public ScreenCaptureService(AgentOptions options)
    {
        _jpegQuality = Math.Clamp(options.FrameQuality, 10, 100);
    }

    public async Task<FrameObservation> CaptureObservationAsync(
        int frameCount,
        int frameMaxWidth,
        int frameIntervalMs,
        CancellationToken cancellationToken)
    {
        var count = Math.Max(1, frameCount);
        var frames = new List<ScreenFrame>(count);

        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            frames.Add(Capture(frameMaxWidth));

            if (i + 1 < count && frameIntervalMs > 0)
            {
                await Task.Delay(frameIntervalMs, cancellationToken);
            }
        }

        return new FrameObservation { Frames = frames };
    }

    public ScreenFrame Capture(int frameMaxWidth)
    {
        var virtualScreen = SystemInformation.VirtualScreen;
        using var fullResolution = CaptureDesktop(virtualScreen);

        _ = NativeMethods.GetCursorPos(out var cursorPoint);

        Bitmap? scaled = null;
        var output = fullResolution;

        if (frameMaxWidth > 0 && fullResolution.Width > frameMaxWidth)
        {
            scaled = ScaleDown(fullResolution, frameMaxWidth);
            output = scaled;
        }

        DrawCursorHighlight(output, cursorPoint, virtualScreen);

        var jpegBytes = SaveJpeg(output);

        var frame = new ScreenFrame
        {
            PngBytes = jpegBytes,
            MimeType = JpegMime,
            FrameWidth = output.Width,
            FrameHeight = output.Height,
            SourceWidth = virtualScreen.Width,
            SourceHeight = virtualScreen.Height,
            VirtualLeft = virtualScreen.Left,
            VirtualTop = virtualScreen.Top,
            CursorX = cursorPoint.X,
            CursorY = cursorPoint.Y,
            CapturedAt = DateTimeOffset.UtcNow
        };

        scaled?.Dispose();
        return frame;
    }

    /// <summary>
    /// Captura uma região específica da tela em alta resolução (zoom).
    /// Coordenadas normalizadas [0..1] definem o centro do crop.
    /// </summary>
    public ScreenFrame CaptureZoom(double centerX, double centerY, int zoomLevel)
    {
        var virtualScreen = SystemInformation.VirtualScreen;
        using var fullResolution = CaptureDesktop(virtualScreen);

        _ = NativeMethods.GetCursorPos(out var cursorPoint);

        var clampedZoom = Math.Clamp(zoomLevel, 2, 6);

        var cropWidth = virtualScreen.Width / clampedZoom;
        var cropHeight = virtualScreen.Height / clampedZoom;

        var absX = centerX * virtualScreen.Width;
        var absY = centerY * virtualScreen.Height;

        var cropLeft = (int)Math.Clamp(absX - cropWidth / 2.0, 0, virtualScreen.Width - cropWidth);
        var cropTop = (int)Math.Clamp(absY - cropHeight / 2.0, 0, virtualScreen.Height - cropHeight);
        var cropW = (int)cropWidth;
        var cropH = (int)cropHeight;

        var outputWidth = Math.Min(1920, cropW * clampedZoom);
        var outputHeight = (int)(outputWidth * ((double)cropH / cropW));

        using var cropped = new Bitmap(outputWidth, outputHeight, PixelFormat.Format32bppArgb);
        using (var gfx = Graphics.FromImage(cropped))
        {
            gfx.InterpolationMode = InterpolationMode.HighQualityBicubic;
            gfx.SmoothingMode = SmoothingMode.HighQuality;
            gfx.CompositingQuality = CompositingQuality.HighQuality;
            gfx.PixelOffsetMode = PixelOffsetMode.HighQuality;
            gfx.DrawImage(
                fullResolution,
                new Rectangle(0, 0, outputWidth, outputHeight),
                new Rectangle(cropLeft, cropTop, cropW, cropH),
                GraphicsUnit.Pixel);
        }

        var cursorInCropX = (cursorPoint.X - virtualScreen.Left - cropLeft) / (double)cropW * outputWidth;
        var cursorInCropY = (cursorPoint.Y - virtualScreen.Top - cropTop) / (double)cropH * outputHeight;

        if (cursorInCropX >= 0 && cursorInCropX < outputWidth && cursorInCropY >= 0 && cursorInCropY < outputHeight)
        {
            using var gfx = Graphics.FromImage(cropped);
            gfx.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Color.FromArgb(220, 0, 255, 100), CursorHighlightThickness);
            gfx.DrawEllipse(pen,
                (float)(cursorInCropX - CursorHighlightRadius),
                (float)(cursorInCropY - CursorHighlightRadius),
                CursorHighlightRadius * 2,
                CursorHighlightRadius * 2);
        }

        var jpegBytes = SaveJpeg(cropped);

        return new ScreenFrame
        {
            PngBytes = jpegBytes,
            MimeType = JpegMime,
            FrameWidth = outputWidth,
            FrameHeight = outputHeight,
            SourceWidth = cropW,
            SourceHeight = cropH,
            VirtualLeft = virtualScreen.Left + cropLeft,
            VirtualTop = virtualScreen.Top + cropTop,
            CursorX = cursorPoint.X,
            CursorY = cursorPoint.Y,
            CapturedAt = DateTimeOffset.UtcNow
        };
    }

    /// <summary>
    /// Captura segura que retorna null se o desktop estiver indisponível.
    /// </summary>
    public async Task<FrameObservation?> TryCaptureObservationAsync(
        int frameCount,
        int frameMaxWidth,
        int frameIntervalMs,
        CancellationToken cancellationToken)
    {
        try
        {
            return await CaptureObservationAsync(frameCount, frameMaxWidth, frameIntervalMs, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Captura o desktop inteiro em resolução nativa com Format32bppArgb.
    /// </summary>
    private static Bitmap CaptureDesktop(Rectangle virtualScreen)
    {
        var bitmap = new Bitmap(virtualScreen.Width, virtualScreen.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(
            virtualScreen.Left,
            virtualScreen.Top,
            0,
            0,
            virtualScreen.Size,
            CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    /// <summary>
    /// Redimensiona mantendo qualidade máxima de interpolação.
    /// </summary>
    private static Bitmap ScaleDown(Bitmap source, int targetWidth)
    {
        var scale = targetWidth / (double)source.Width;
        var targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));

        var scaled = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        using var gfx = Graphics.FromImage(scaled);
        gfx.InterpolationMode = InterpolationMode.HighQualityBicubic;
        gfx.SmoothingMode = SmoothingMode.HighQuality;
        gfx.CompositingQuality = CompositingQuality.HighQuality;
        gfx.PixelOffsetMode = PixelOffsetMode.HighQuality;
        gfx.DrawImage(source, 0, 0, targetWidth, targetHeight);
        return scaled;
    }

    /// <summary>
    /// Codifica imagem em JPEG com qualidade configurável.
    /// JPEG com quality 92 oferece ~5x menos bytes que PNG mantendo nitidez excelente.
    /// </summary>
    private byte[] SaveJpeg(Bitmap bitmap)
    {
        var jpegCodec = GetJpegCodecInfo();
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, (long)_jpegQuality);

        using var buffer = new MemoryStream();
        bitmap.Save(buffer, jpegCodec, encoderParams);
        return buffer.ToArray();
    }

    /// <summary>
    /// Localiza o codec JPEG registrado no sistema.
    /// </summary>
    private static ImageCodecInfo GetJpegCodecInfo()
    {
        var codecs = ImageCodecInfo.GetImageEncoders();
        return codecs.First(c => c.MimeType == JpegMime);
    }

    /// <summary>
    /// Desenha anel colorido e crosshair ao redor da posição do cursor no frame.
    /// </summary>
    private static void DrawCursorHighlight(Bitmap output, PointStruct cursor, Rectangle virtualScreen)
    {
        var scaleX = output.Width / (double)virtualScreen.Width;
        var scaleY = output.Height / (double)virtualScreen.Height;

        var cx = (int)((cursor.X - virtualScreen.Left) * scaleX);
        var cy = (int)((cursor.Y - virtualScreen.Top) * scaleY);

        if (cx < 0 || cx >= output.Width || cy < 0 || cy >= output.Height) return;

        using var gfx = Graphics.FromImage(output);
        gfx.SmoothingMode = SmoothingMode.AntiAlias;

        using var outerPen = new Pen(Color.FromArgb(200, 255, 50, 50), CursorHighlightThickness);
        gfx.DrawEllipse(outerPen,
            cx - CursorHighlightRadius,
            cy - CursorHighlightRadius,
            CursorHighlightRadius * 2,
            CursorHighlightRadius * 2);

        var crossSize = 6;
        using var crossPen = new Pen(Color.FromArgb(220, 255, 255, 0), 2);
        gfx.DrawLine(crossPen, cx - crossSize, cy, cx + crossSize, cy);
        gfx.DrawLine(crossPen, cx, cy - crossSize, cx, cy + crossSize);
    }

    public void Dispose()
    {
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out PointStruct point);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PointStruct
    {
        public int X;
        public int Y;
    }
}
