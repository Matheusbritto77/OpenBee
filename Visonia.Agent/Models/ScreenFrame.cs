namespace OpenBee.Agent.Models;

public sealed class ScreenFrame
{
    public required byte[] PngBytes { get; init; }
    public required int FrameWidth { get; init; }
    public required int FrameHeight { get; init; }
    public required int SourceWidth { get; init; }
    public required int SourceHeight { get; init; }
    public required int VirtualLeft { get; init; }
    public required int VirtualTop { get; init; }
    public required int CursorX { get; init; }
    public required int CursorY { get; init; }
    public required DateTimeOffset CapturedAt { get; init; }

    public string MimeType { get; init; } = "image/jpeg";

    public string ToDataUrl() =>
        $"data:{MimeType};base64,{Convert.ToBase64String(PngBytes)}";

    public (double X, double Y) CursorNormalized()
    {
        if (SourceWidth <= 0 || SourceHeight <= 0)
        {
            return (0.0, 0.0);
        }

        var xDenominator = Math.Max(1, SourceWidth - 1);
        var yDenominator = Math.Max(1, SourceHeight - 1);

        var x = (CursorX - VirtualLeft) / (double)xDenominator;
        var y = (CursorY - VirtualTop) / (double)yDenominator;

        return (Math.Clamp(x, 0.0, 1.0), Math.Clamp(y, 0.0, 1.0));
    }
}
