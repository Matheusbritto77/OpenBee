using System.Text.Json.Serialization;

namespace OpenBee.Agent.Models;

public sealed class VisionPlan
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = "noop";

    [JsonPropertyName("target")]
    public VisionTarget? Target { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("keys")]
    public string[]? Keys { get; set; }

    [JsonPropertyName("scroll_delta")]
    public int? ScrollDelta { get; set; }

    [JsonPropertyName("wait_ms")]
    public int? WaitMs { get; set; }

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonIgnore]
    public string NormalizedAction => Action.Trim().ToLowerInvariant();

    [JsonIgnore]
    public bool IsPointerAction => NormalizedAction is "move" or "click" or "double_click";

    [JsonIgnore]
    public bool IsCriticalAction
    
    
     => NormalizedAction is "click" or "double_click" or "type" or "hotkey";

    public static VisionPlan Noop(string reason)
    {
        return new VisionPlan
        {
            Action = "noop",
            Confidence = 0,
            Reason = reason
        };
    }
}

public sealed class VisionTarget

{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    [JsonPropertyName("hint")]
    public string? Hint { get; set; }
}
