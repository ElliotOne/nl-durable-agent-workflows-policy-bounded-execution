namespace DurableHomeRepairWorkflow.Domain;

public sealed class HomeRepairRequest
{
    public string WorkflowId { get; set; } = string.Empty;

    public string CustomerName { get; set; } = string.Empty;

    public string PropertyAddress { get; set; } = string.Empty;

    public string IssueTitle { get; set; } = string.Empty;

    public string ProblemDescription { get; set; } = string.Empty;

    public string DesiredOutcome { get; set; } = string.Empty;

    public string PreferredWindow { get; set; } = string.Empty;

    public string AccessNotes { get; set; } = string.Empty;

    public bool HasVulnerableOccupant { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
}
