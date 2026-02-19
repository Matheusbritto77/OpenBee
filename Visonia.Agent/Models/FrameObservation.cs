namespace OpenBee.Agent.Models;

public sealed class FrameObservation
{
    public required IReadOnlyList<ScreenFrame> Frames { get; init; }

    public ScreenFrame Latest => Frames.Count == 0
        ? throw new InvalidOperationException("Observation sem frames.")
        : Frames[^1];
}
