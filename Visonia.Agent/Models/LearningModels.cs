namespace OpenBee.Agent.Models;

public sealed record LearningSessionRequest
{
    public required string TaskName { get; init; }
    public required string AppContext { get; init; }
    public required string SuccessCriteria { get; init; }
    public required string ForbiddenOutcomes { get; init; }
}

public sealed record LearningSessionInfo
{
    public required string SessionId { get; init; }
    public required string TaskName { get; init; }
    public required string AppContext { get; init; }
    public required string SuccessCriteria { get; init; }
    public required string ForbiddenOutcomes { get; init; }
    public required string Status { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public int CapturedEvents { get; init; }
}

public sealed record LearningFrameEvent
{
    public required string SessionId { get; init; }
    public required int Sequence { get; init; }
    public required DateTimeOffset CapturedAt { get; init; }
    public required string EvidencePath { get; init; }
    public required string FrameHash { get; init; }
    public double HashDistance { get; init; }
    public double ActivityScore { get; init; }
    public double CursorX { get; init; }
    public double CursorY { get; init; }
    public string Annotation { get; init; } = string.Empty;
    public string MetadataJson { get; init; } = "{}";
}

public sealed record ProceduralStep
{
    public required int Index { get; init; }
    public required string Action { get; init; }
    public required string Target { get; init; }
    public required string Confirmation { get; init; }
}

public sealed record RecoveryPath
{
    public required string Trigger { get; init; }
    public required string Action { get; init; }
}

public sealed class ProceduralMemoryDocument
{
    public required string MemoryId { get; init; }
    public required int Version { get; init; }
    public required string Status { get; init; }
    public required string TaskName { get; init; }
    public required string AppContext { get; init; }
    public required IReadOnlyList<string> IntentTags { get; init; }
    public required IReadOnlyList<string> Preconditions { get; init; }
    public required IReadOnlyList<ProceduralStep> Steps { get; init; }
    public required IReadOnlyList<string> Postconditions { get; init; }
    public required IReadOnlyList<RecoveryPath> RecoveryPaths { get; init; }
    public required IReadOnlyList<string> EvidenceRefs { get; init; }
    public required IReadOnlyList<string> NegativePatterns { get; init; }
    public required double Confidence { get; init; }
    public required string SourceSummary { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}

public sealed record ProceduralMemoryMatch
{
    public required ProceduralMemoryDocument Memory { get; init; }
    public required double Score { get; init; }
}

public sealed record LearningStopResult
{
    public required LearningSessionInfo Session { get; init; }
    public ProceduralMemoryDocument? GeneratedMemory { get; init; }
    public string Summary { get; init; } = string.Empty;
}

public sealed record LearningSynthesisDraft
{
    public required string TaskName { get; init; }
    public required string AppContext { get; init; }
    public required IReadOnlyList<string> IntentTags { get; init; }
    public required IReadOnlyList<string> Preconditions { get; init; }
    public required IReadOnlyList<ProceduralStep> Steps { get; init; }
    public required IReadOnlyList<string> Postconditions { get; init; }
    public required IReadOnlyList<RecoveryPath> RecoveryPaths { get; init; }
    public required IReadOnlyList<string> NegativePatterns { get; init; }
    public required double Confidence { get; init; }
    public required string SourceSummary { get; init; }
}
