using System.Text.Json.Serialization;

namespace OpenBee.Agent.Models;

public sealed class ClickVerification
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "uncertain";

    [JsonPropertyName("target")]
    public VisionTarget? Target { get; set; }

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonIgnore]
    public string NormalizedStatus => Status.Trim().ToLowerInvariant();

    public static ClickVerification Uncertain(string reason)
    {
        return new ClickVerification
        {
            Status = "uncertain",
            Reason = reason,
            Target = null
        };
    }
}
