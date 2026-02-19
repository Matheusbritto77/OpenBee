namespace OpenBee.Agent.Models;

public sealed class AgentToolCall
{
    public required string CallId { get; init; }
    public required string Name { get; init; }
    public required string ArgumentsJson { get; init; }
}

public sealed class AgentModelResponse
{
    public required string ResponseId { get; init; }
    public required string OutputText { get; init; }
    public required IReadOnlyList<AgentToolCall> ToolCalls { get; init; }
}

public sealed record ToolExecutionResult
{
    public required string CallId { get; init; }
    public required string Name { get; init; }
    public required string OutputJson { get; init; }
    public bool RequestedFinish { get; init; }
}
