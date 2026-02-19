using System.Drawing;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public static class CoordinateMapper
{
    public static Point ToAbsolute(ScreenFrame frame, VisionTarget target)
    {
        return ToAbsolute(frame, target.X, target.Y);
    }

    public static Point ToAbsolute(ScreenFrame frame, double normalizedX, double normalizedY)
    {
        var nx = Math.Clamp(normalizedX, 0.0, 1.0);
        var ny = Math.Clamp(normalizedY, 0.0, 1.0);

        var pxX = (int)Math.Round(nx * Math.Max(0, frame.SourceWidth - 1));
        var pxY = (int)Math.Round(ny * Math.Max(0, frame.SourceHeight - 1));

        return new Point(frame.VirtualLeft + pxX, frame.VirtualTop + pxY);
    }

    public static (double X, double Y) ToNormalized(ScreenFrame frame, int absoluteX, int absoluteY)
    {
        var widthDenominator = Math.Max(1, frame.SourceWidth - 1);
        var heightDenominator = Math.Max(1, frame.SourceHeight - 1);

        var normalizedX = (absoluteX - frame.VirtualLeft) / (double)widthDenominator;
        var normalizedY = (absoluteY - frame.VirtualTop) / (double)heightDenominator;

        return (Math.Clamp(normalizedX, 0.0, 1.0), Math.Clamp(normalizedY, 0.0, 1.0));
    }

    public static (double XStep, double YStep) PixelStep(ScreenFrame frame)
    {
        var xStep = 1.0 / Math.Max(1, frame.SourceWidth - 1);
        var yStep = 1.0 / Math.Max(1, frame.SourceHeight - 1);
        return (xStep, yStep);
    }
}
