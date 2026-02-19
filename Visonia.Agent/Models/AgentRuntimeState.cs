namespace OpenBee.Agent.Models;

public sealed class AgentRuntimeState
{
    public int Iteration { get; private set; }
    public string LastAction { get; private set; } = "none";
    public string LastReason { get; private set; } = "inicialização";

    public void Register(VisionPlan plan)
    {
        Iteration++;
        LastAction = string.IsNullOrWhiteSpace(plan.Action) ? "noop" : plan.NormalizedAction;
        LastReason = string.IsNullOrWhiteSpace(plan.Reason) ? "sem justificativa" : plan.Reason;
    }
}
