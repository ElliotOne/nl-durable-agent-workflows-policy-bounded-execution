namespace DurableHomeRepairWorkflow.Domain;

public sealed class HomeRepairPlan
{
    public string Summary { get; set; } = string.Empty;

    public string IssueCategory { get; set; } = string.Empty;

    public string OperationalUrgency { get; set; } = "Medium";

    public List<string> EligibleOptions { get; set; } = [];

    public string RecommendedAction { get; set; } = string.Empty;

    public bool AutoExecutable { get; set; }

    public decimal ApprovalAmountUsd { get; set; }

    public string CustomerMessage { get; set; } = string.Empty;

    public string DispatchMessage { get; set; } = string.Empty;

    public string PolicyReason { get; set; } = string.Empty;

    public string Confidence { get; set; } = "medium";

    public List<string> PolicyCorrections { get; set; } = [];
}
