namespace DurableHomeRepairWorkflow.Domain;

public enum WorkflowStatus
{
    ReadyForExecution,
    ResolutionCompleted,
    ClosedGuidanceOnly,
    Failed,
    AwaitingApproval = ReadyForExecution,
    ApprovedForExecution = ReadyForExecution,
    Rejected = Failed
}

public enum StepStatus
{
    Pending,
    Completed,
    Failed,
    Skipped
}

public sealed class WorkflowCheckpoint
{
    public string StepName { get; set; } = string.Empty;

    public StepStatus Status { get; set; }

    public int AttemptCount { get; set; }

    public string Message { get; set; } = string.Empty;

    public string? Actor { get; set; }

    public DateTimeOffset RecordedAtUtc { get; set; }
}

public sealed class AiAgentTrace
{
    public string AgentName { get; set; } = string.Empty;

    public string Purpose { get; set; } = string.Empty;

    public bool Success { get; set; }

    public string PromptPreview { get; set; } = string.Empty;

    public string RawResponse { get; set; } = string.Empty;

    public string OutcomeSummary { get; set; } = string.Empty;

    public string? ErrorMessage { get; set; }

    public DateTimeOffset StartedAtUtc { get; set; }

    public DateTimeOffset CompletedAtUtc { get; set; }
}

public sealed class RecoveryActionResult
{
    public string ActionId { get; set; } = string.Empty;

    public string ActionType { get; set; } = string.Empty;

    public string ProviderName { get; set; } = string.Empty;

    public decimal AmountUsd { get; set; }

    public string ReferenceCode { get; set; } = string.Empty;

    public string Notes { get; set; } = string.Empty;

    public DateTimeOffset ExecutedAtUtc { get; set; }

    public bool WasDuplicate { get; set; }
}

public sealed class HomeRepairWorkflow
{
    public string WorkflowId { get; set; } = string.Empty;

    public WorkflowStatus Status { get; set; }

    public HomeRepairRequest Request { get; set; } = new();

    public HomeRepairAssessment? Assessment { get; set; }

    public HomeRepairPlan? Plan { get; set; }

    public HomeRepairAutonomousReview? Review { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public RecoveryActionResult? ActionResult { get; set; }

    public string? LastError { get; set; }

    public int Revision { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public List<WorkflowCheckpoint> Checkpoints { get; set; } = [];

    public List<AiAgentTrace> AgentTrace { get; set; } = [];
}

public sealed class HomeRepairAutonomousReview
{
    public string Decision { get; set; } = "Approve";

    public string ReviewedAction { get; set; } = string.Empty;

    public decimal ReviewedApprovalAmountUsd { get; set; }

    public string Rationale { get; set; } = string.Empty;

    public string Confidence { get; set; } = "medium";
}
