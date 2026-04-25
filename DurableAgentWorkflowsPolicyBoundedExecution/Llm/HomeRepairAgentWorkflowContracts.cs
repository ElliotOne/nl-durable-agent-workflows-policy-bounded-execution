using DurableHomeRepairWorkflow.Domain;

namespace DurableHomeRepairWorkflow.Llm;

public sealed class HomeRepairAuthoringAgentResult
{
    public HomeRepairWorkflowDraft Draft { get; set; } = new();

    public AiAgentTrace Trace { get; set; } = new();
}

public sealed class HomeRepairReviewAgentResult
{
    public HomeRepairAutonomousReview Review { get; set; } = new();

    public AiAgentTrace Trace { get; set; } = new();
}

public sealed class HomeRepairAgentWorkflowException : Exception
{
    public HomeRepairAgentWorkflowException(string message, IReadOnlyList<AiAgentTrace> trace)
        : base(message)
    {
        Trace = trace;
    }

    public IReadOnlyList<AiAgentTrace> Trace { get; }
}
