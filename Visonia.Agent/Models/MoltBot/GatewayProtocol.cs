using System.Text.Json.Serialization;

namespace OpenBee.Agent.Models.MoltBot;

public record GatewayFrame
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "req"; // "req", "res", "event"

    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("method")]
    public string? Method { get; init; }

    [JsonPropertyName("params")]
    public object? Params { get; init; }

    [JsonPropertyName("event")]
    public string? Event { get; init; }

    [JsonPropertyName("payload")]
    public object? Payload { get; init; }

    [JsonPropertyName("ok")]
    public bool? Ok { get; init; }

    [JsonPropertyName("error")]
    public GatewayError? Error { get; init; }
}

public record GatewayError
{
    [JsonPropertyName("code")]
    public string Code { get; init; } = "UNKNOWN";

    [JsonPropertyName("message")]
    public string Message { get; init; } = "";
}

public record ConnectParams
{
    [JsonPropertyName("minProtocol")]
    public int MinProtocol { get; init; } = 14;

    [JsonPropertyName("maxProtocol")]
    public int MaxProtocol { get; init; } = 14;

    [JsonPropertyName("client")]
    public GatewayClientInfo Client { get; init; } = new();

    [JsonPropertyName("caps")]
    public string[] Caps { get; init; } = Array.Empty<string>();

    [JsonPropertyName("commands")]
    public string[]? Commands { get; init; }

    [JsonPropertyName("auth")]
    public GatewayAuth? Auth { get; init; }

    [JsonPropertyName("role")]
    public string Role { get; init; } = "node";

    [JsonPropertyName("scopes")]
    public string[] Scopes { get; init; } = Array.Empty<string>();

    [JsonPropertyName("device")]
    public object? Device { get; init; }
}

public record GatewayClientInfo
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "openbee-agent";

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("version")]
    public string Version { get; init; } = "1.0.0";

    [JsonPropertyName("platform")]
    public string Platform { get; init; } = "win32";

    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "node";

    [JsonPropertyName("instanceId")]
    public string? InstanceId { get; init; }
}

public record GatewayAuth
{
    [JsonPropertyName("token")]
    public string? Token { get; init; }

    [JsonPropertyName("password")]
    public string? Password { get; init; }
}

public record NodeInvokeRequest
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("nodeId")]
    public string NodeId { get; init; } = "";

    [JsonPropertyName("command")]
    public string Command { get; init; } = "";

    [JsonPropertyName("paramsJSON")]
    public string? ParamsJson { get; init; }
}

public record NodeInvokeResult
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("payloadJSON")]
    public string? PayloadJson { get; init; }

    [JsonPropertyName("error")]
    public GatewayError? Error { get; init; }
}
