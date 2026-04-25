namespace DurableHomeRepairWorkflow.Domain;

public sealed class HomeRepairAssessment
{
    public string IssueType { get; set; } = string.Empty;

    public string Severity { get; set; } = "Medium";

    public bool EmergencyDispatchNeeded { get; set; }

    public bool SameDayVisitNeeded { get; set; }

    public bool PropertyUnsafe { get; set; }

    public bool VulnerableOccupant { get; set; }

    public string Summary { get; set; } = string.Empty;
}

public sealed class HomeRepairPolicyDecision
{
    public string DefaultAction { get; set; } = string.Empty;

    public string DefaultUrgency { get; set; } = "Medium";

    public List<string> EligibleOptions { get; set; } = [];

    public decimal MaxApprovalAmountUsd { get; set; }

    public bool AutoExecutable { get; set; }

    public string PolicySummary { get; set; } = string.Empty;
}

public sealed class HomeRepairWorkflowDraft
{
    public HomeRepairAssessment Assessment { get; set; } = new();

    public HomeRepairPlan Plan { get; set; } = new();
}
