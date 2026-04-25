using DurableHomeRepairWorkflow.App;
using DurableHomeRepairWorkflow.Domain;
using DurableHomeRepairWorkflow.Llm;
using DurableHomeRepairWorkflow.Persistence;
using DurableHomeRepairWorkflow.Services;
using Microsoft.Extensions.Configuration;

var configuration = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables(prefix: "REPAIRWF_")
    .Build();

var config = AppConfig.Load(configuration);
config.Validate();

var dataDirectory = config.ResolveDataDirectory(Directory.GetCurrentDirectory());
Directory.CreateDirectory(dataDirectory);

var runtimeLogger = new ConsoleWorkflowRuntimeLogger();
var workflowStore = new JsonWorkflowStore(dataDirectory);
var policyEngine = new HomeRepairPolicyEngine(config);
var timeProvider = TimeProvider.System;
IHomeRepairAgentWorkflow agentWorkflow = new AgentFrameworkHomeRepairAgentWorkflow(
    new Uri(config.AgentBaseUrl),
    config.AgentApiKey,
    config.AgentModelId,
    TimeSpan.FromSeconds(config.AgentTimeoutSeconds),
    runtimeLogger);

var actionGateway = new FileBackedRecoveryActionGateway(
    dataDirectory,
    config.DispatchProviderName,
    config.ActionLeadTimeMinutes,
    timeProvider);

var engine = new HomeRepairWorkflowEngine(
    workflowStore,
    agentWorkflow,
    policyEngine,
    actionGateway,
    timeProvider,
    runtimeLogger);

var resumed = await engine.ResumePendingExecutionsAsync();
WriteBanner(config, dataDirectory, resumed.Count);

while (true)
{
    await PrintDashboardAsync(engine);
    Console.WriteLine("1. Run sample repair case");
    Console.WriteLine("2. Run custom repair case");
    Console.WriteLine("3. Browse workflow queue");
    Console.WriteLine("4. Open workflow trace");
    Console.WriteLine("5. Resume pending executions");
    Console.WriteLine("0. Exit");
    Console.Write("> ");

    var choice = Console.ReadLine()?.Trim();
    Console.WriteLine();

    switch (choice)
    {
        case "1":
            await CreateSampleCaseAsync(engine);
            break;
        case "2":
            await CreateCustomCaseAsync(engine);
            break;
        case "3":
            await BrowseQueueAsync(engine);
            break;
        case "4":
            await ViewWorkflowAsync(engine);
            break;
        case "5":
            await ResumePendingAsync(engine);
            break;
        case "0":
            return;
        default:
            Console.WriteLine("Unknown choice.");
            break;
    }

    Console.WriteLine();
}

static async Task CreateSampleCaseAsync(HomeRepairWorkflowEngine engine)
{
    var samples = SampleCaseFactory.Create();
    for (var i = 0; i < samples.Count; i++)
    {
        Console.WriteLine($"{i + 1}. {samples[i].IssueTitle} for {samples[i].CustomerName}");
    }

    Console.Write("Choose a sample: ");
    if (!int.TryParse(Console.ReadLine(), out var index) || index < 1 || index > samples.Count)
    {
        Console.WriteLine("Invalid sample choice.");
        return;
    }

    var template = samples[index - 1];
    var request = new HomeRepairRequest
    {
        CustomerName = template.CustomerName,
        PropertyAddress = template.PropertyAddress,
        IssueTitle = template.IssueTitle,
        ProblemDescription = template.ProblemDescription,
        DesiredOutcome = template.DesiredOutcome,
        PreferredWindow = template.PreferredWindow,
        AccessNotes = template.AccessNotes,
        HasVulnerableOccupant = template.HasVulnerableOccupant
    };

    var workflow = await engine.StartAsync(request);
    PrintRunResult(workflow);
}

static async Task CreateCustomCaseAsync(HomeRepairWorkflowEngine engine)
{
    var request = new HomeRepairRequest
    {
        CustomerName = Prompt("Customer name"),
        PropertyAddress = Prompt("Property address"),
        IssueTitle = Prompt("Issue title"),
        PreferredWindow = Prompt("Preferred visit window"),
        AccessNotes = Prompt("Access notes"),
        DesiredOutcome = Prompt("Desired outcome"),
        ProblemDescription = Prompt("Problem description"),
        HasVulnerableOccupant = ParseYesNo(Prompt("Vulnerable occupant? (y/n)"))
    };

    var workflow = await engine.StartAsync(request);
    PrintRunResult(workflow);
}

static async Task BrowseQueueAsync(HomeRepairWorkflowEngine engine)
{
    var workflows = await engine.ListAsync();
    if (workflows.Count == 0)
    {
        Console.WriteLine("No workflows found.");
        return;
    }

    PrintWorkflowGroups(workflows);
}

static async Task ViewWorkflowAsync(HomeRepairWorkflowEngine engine)
{
    var workflowId = Prompt("Workflow ID");
    var workflow = await engine.GetAsync(workflowId);
    if (workflow is null)
    {
        Console.WriteLine("Workflow not found.");
        return;
    }

    PrintWorkflowDetails(workflow);
}

static async Task ResumePendingAsync(HomeRepairWorkflowEngine engine)
{
    var resumed = await engine.ResumePendingExecutionsAsync();
    if (resumed.Count == 0)
    {
        Console.WriteLine("No pending executions required recovery.");
        return;
    }

    Console.WriteLine($"Recovered {resumed.Count} workflow(s):");
    foreach (var workflow in resumed)
    {
        Console.WriteLine($"- {workflow.WorkflowId} -> {DescribeStage(workflow)}");
    }
}

static async Task PrintDashboardAsync(HomeRepairWorkflowEngine engine)
{
    var workflows = await engine.ListAsync();
    Console.WriteLine("Durable Home Repair Workflow");
    Console.WriteLine($"  Pending execution:  {workflows.Count(workflow => workflow.Status == WorkflowStatus.ReadyForExecution)}");
    Console.WriteLine($"  Guidance-only close:{workflows.Count(workflow => workflow.Status == WorkflowStatus.ClosedGuidanceOnly),3}");
    Console.WriteLine($"  Action completed:   {workflows.Count(workflow => workflow.Status == WorkflowStatus.ResolutionCompleted),3}");
    Console.WriteLine($"  Failed:             {workflows.Count(workflow => workflow.Status == WorkflowStatus.Failed),3}");
    Console.WriteLine();
}

static void WriteBanner(AppConfig config, string dataDirectory, int resumedCount)
{
    Console.WriteLine("Durable AI Home Repair Workflow");
    Console.WriteLine($"Agents:  CoordinatorAgent + ReviewerAgent on {config.AgentModelId}");
    Console.WriteLine($"Provider:{config.AgentBaseUrl}");
    Console.WriteLine($"Guardrail: deterministic repair policy with ${config.AutonomousApprovalCapUsd} approval cap");
    Console.WriteLine($"Store:   {dataDirectory}");
    Console.WriteLine("Live logs: agent prompts, model responses, policy decisions, and execution steps are printed during runs");
    if (resumedCount > 0)
    {
        Console.WriteLine($"Recovery:{resumedCount,4} pending execution(s) resumed on startup");
    }

    Console.WriteLine();
}

static void PrintRunResult(HomeRepairWorkflow workflow)
{
    Console.WriteLine($"Run ID:          {workflow.WorkflowId}");
    Console.WriteLine($"Pipeline step:   {DescribeStage(workflow)}");

    if (workflow.Plan is not null)
    {
        Console.WriteLine($"Recommended:     {workflow.Plan.RecommendedAction}");
        Console.WriteLine($"Urgency:         {workflow.Plan.OperationalUrgency}");
        Console.WriteLine($"Auto executable: {workflow.Plan.AutoExecutable}");
        Console.WriteLine($"Approval:        ${workflow.Plan.ApprovalAmountUsd}");
        Console.WriteLine($"Why:             {workflow.Plan.PolicyReason}");
        Console.WriteLine($"Customer msg:    {workflow.Plan.CustomerMessage}");
    }

    if (workflow.Review is not null)
    {
        Console.WriteLine($"Reviewer verdict:{workflow.Review.Decision,10}");
        Console.WriteLine($"Reviewer why:    {workflow.Review.Rationale}");
    }

    if (workflow.ActionResult is not null)
    {
        Console.WriteLine($"Action result:   {workflow.ActionResult.ActionType} -> {workflow.ActionResult.ActionId} ({workflow.ActionResult.ReferenceCode})");
    }

    if (!string.IsNullOrWhiteSpace(workflow.LastError))
    {
        Console.WriteLine($"Failure:         {workflow.LastError}");
    }

    if (workflow.AgentTrace.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("Agent trace");
        foreach (var trace in workflow.AgentTrace)
        {
            Console.WriteLine($"  {trace.AgentName}: {trace.OutcomeSummary}");
        }
    }
}

static void PrintWorkflowDetails(HomeRepairWorkflow workflow)
{
    Console.WriteLine($"Workflow: {workflow.WorkflowId}");
    Console.WriteLine($"Pipeline step: {DescribeStage(workflow)}");
    Console.WriteLine($"Created: {workflow.CreatedAtUtc:u}");
    Console.WriteLine($"Updated: {workflow.UpdatedAtUtc:u}");
    Console.WriteLine($"Customer: {workflow.Request.CustomerName}");
    Console.WriteLine($"Address: {workflow.Request.PropertyAddress}");
    Console.WriteLine($"Issue: {workflow.Request.IssueTitle}");
    Console.WriteLine($"Preferred window: {workflow.Request.PreferredWindow}");
    Console.WriteLine($"Access notes: {workflow.Request.AccessNotes}");
    Console.WriteLine($"Desired outcome: {workflow.Request.DesiredOutcome}");
    Console.WriteLine($"Report: {workflow.Request.ProblemDescription}");
    Console.WriteLine();

    if (workflow.Assessment is not null)
    {
        Console.WriteLine("Coordinator Assessment");
        Console.WriteLine($"  Type: {workflow.Assessment.IssueType}");
        Console.WriteLine($"  Severity: {workflow.Assessment.Severity}");
        Console.WriteLine($"  Emergency dispatch: {workflow.Assessment.EmergencyDispatchNeeded}");
        Console.WriteLine($"  Same-day visit: {workflow.Assessment.SameDayVisitNeeded}");
        Console.WriteLine($"  Property unsafe: {workflow.Assessment.PropertyUnsafe}");
        Console.WriteLine($"  Vulnerable occupant: {workflow.Assessment.VulnerableOccupant}");
        Console.WriteLine($"  Summary: {workflow.Assessment.Summary}");
        Console.WriteLine();
    }

    if (workflow.Plan is not null)
    {
        Console.WriteLine("Repair Plan");
        Console.WriteLine($"  Category: {workflow.Plan.IssueCategory}");
        Console.WriteLine($"  Action: {workflow.Plan.RecommendedAction}");
        Console.WriteLine($"  Eligible options: {string.Join(", ", workflow.Plan.EligibleOptions)}");
        Console.WriteLine($"  Auto executable: {workflow.Plan.AutoExecutable}");
        Console.WriteLine($"  Approval amount: ${workflow.Plan.ApprovalAmountUsd}");
        Console.WriteLine($"  Confidence: {workflow.Plan.Confidence}");
        Console.WriteLine($"  Summary: {workflow.Plan.Summary}");
        Console.WriteLine($"  Policy reason: {workflow.Plan.PolicyReason}");
        Console.WriteLine($"  Customer message: {workflow.Plan.CustomerMessage}");
        Console.WriteLine($"  Dispatch message: {workflow.Plan.DispatchMessage}");
        if (workflow.Plan.PolicyCorrections.Count > 0)
        {
            Console.WriteLine($"  Guardrail notes: {string.Join(" ", workflow.Plan.PolicyCorrections)}");
        }

        Console.WriteLine();
    }

    if (workflow.Review is not null)
    {
        Console.WriteLine("ReviewerAgent Output");
        Console.WriteLine($"  Decision: {workflow.Review.Decision}");
        Console.WriteLine($"  Reviewed action: {workflow.Review.ReviewedAction}");
        Console.WriteLine($"  Reviewed approval: ${workflow.Review.ReviewedApprovalAmountUsd}");
        Console.WriteLine($"  Confidence: {workflow.Review.Confidence}");
        Console.WriteLine($"  Rationale: {workflow.Review.Rationale}");
        Console.WriteLine();
    }

    if (workflow.ActionResult is not null)
    {
        Console.WriteLine("Executed Action");
        Console.WriteLine($"  Action ID: {workflow.ActionResult.ActionId}");
        Console.WriteLine($"  Type: {workflow.ActionResult.ActionType}");
        Console.WriteLine($"  Provider: {workflow.ActionResult.ProviderName}");
        Console.WriteLine($"  Amount: ${workflow.ActionResult.AmountUsd}");
        Console.WriteLine($"  Reference: {workflow.ActionResult.ReferenceCode}");
        Console.WriteLine($"  Notes: {workflow.ActionResult.Notes}");
        Console.WriteLine();
    }

    if (workflow.AgentTrace.Count > 0)
    {
        Console.WriteLine("Agent Workflow Trace");
        foreach (var trace in workflow.AgentTrace.OrderBy(trace => trace.StartedAtUtc))
        {
            Console.WriteLine($"- {trace.AgentName} | success={trace.Success} | started={trace.StartedAtUtc:u}");
            Console.WriteLine($"  purpose: {trace.Purpose}");
            Console.WriteLine($"  outcome: {trace.OutcomeSummary}");
            Console.WriteLine($"  prompt:  {trace.PromptPreview}");
        }

        Console.WriteLine();
    }

    Console.WriteLine("Checkpoints");
    foreach (var checkpoint in workflow.Checkpoints.OrderBy(checkpoint => checkpoint.RecordedAtUtc))
    {
        Console.WriteLine($"- {checkpoint.StepName} | {checkpoint.Status} | attempt {checkpoint.AttemptCount} | {checkpoint.Message}");
    }
}

static void PrintWorkflowGroups(IReadOnlyList<HomeRepairWorkflow> workflows)
{
    foreach (var workflow in workflows)
    {
        Console.WriteLine($"{workflow.WorkflowId} | {workflow.Request.CustomerName} | {workflow.Request.IssueTitle} | {DescribeStage(workflow)}");
    }
}

static string DescribeStage(HomeRepairWorkflow workflow)
{
    return workflow.Status switch
    {
        WorkflowStatus.ResolutionCompleted when workflow.ActionResult is not null => $"Executed {workflow.ActionResult.ActionType}",
        WorkflowStatus.ClosedGuidanceOnly => "Closed with customer guidance",
        WorkflowStatus.ReadyForExecution => $"Ready to execute {workflow.Plan?.RecommendedAction ?? "action"}",
        WorkflowStatus.Failed => "Failed",
        _ => workflow.Status.ToString()
    };
}

static string Prompt(string label)
{
    Console.Write($"{label}: ");
    return Console.ReadLine()?.Trim() ?? string.Empty;
}

static bool ParseYesNo(string value)
{
    return value.Equals("y", StringComparison.OrdinalIgnoreCase)
        || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
        || value.Equals("true", StringComparison.OrdinalIgnoreCase);
}
