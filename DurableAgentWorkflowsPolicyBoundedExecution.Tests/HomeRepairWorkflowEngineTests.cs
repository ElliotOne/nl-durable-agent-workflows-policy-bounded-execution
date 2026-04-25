using DurableHomeRepairWorkflow.App;
using DurableHomeRepairWorkflow.Domain;
using DurableHomeRepairWorkflow.Llm;
using DurableHomeRepairWorkflow.Persistence;
using DurableHomeRepairWorkflow.Services;

namespace DurableHomeRepairWorkflow.Tests;

public sealed class HomeRepairWorkflowEngineTests
{
    [Fact]
    public async Task StartAsync_ClosesGuidanceOnly_WhenIssueIsLowRisk()
    {
        using var sandbox = new TempSandbox();
        var engine = CreateEngine(
            sandbox.RootPath,
            new StubAgentWorkflow(
                draft: new HomeRepairWorkflowDraft
                {
                    Assessment = new HomeRepairAssessment
                    {
                        IssueType = "GeneralRepair",
                        Severity = "Low",
                        Summary = "Minor cosmetic issue."
                    },
                    Plan = new HomeRepairPlan
                    {
                        Summary = "Guidance only",
                        IssueCategory = "GeneralRepair",
                        OperationalUrgency = "Low",
                        EligibleOptions = ["GuidanceOnly"],
                        RecommendedAction = "GuidanceOnly",
                        AutoExecutable = false,
                        ApprovalAmountUsd = 0,
                        CustomerMessage = "Please monitor and send photos.",
                        DispatchMessage = "No dispatch required.",
                        PolicyReason = "Minor issue.",
                        Confidence = "medium"
                    }
                },
                review: new HomeRepairAutonomousReview
                {
                    Decision = "Approve",
                    ReviewedAction = "GuidanceOnly",
                    ReviewedApprovalAmountUsd = 0,
                    Rationale = "Guidance-only is appropriate.",
                    Confidence = "high"
                }),
            new CountingActionGateway());

        var workflow = await engine.StartAsync(CreateRequest("Small crack in a cupboard door."));

        Assert.Equal(WorkflowStatus.ClosedGuidanceOnly, workflow.Status);
        Assert.Null(workflow.ActionResult);
    }

    [Fact]
    public async Task StartAsync_CorrectsInvalidModelAction_AndAutoExecutesPolicySafeOption()
    {
        using var sandbox = new TempSandbox();
        var actionGateway = new CountingActionGateway();
        var engine = CreateEngine(
            sandbox.RootPath,
            new StubAgentWorkflow(
                draft: new HomeRepairWorkflowDraft
                {
                    Assessment = new HomeRepairAssessment
                    {
                        IssueType = "WaterLeak",
                        Severity = "High",
                        SameDayVisitNeeded = true,
                        VulnerableOccupant = true,
                        Summary = "Active water leak in kitchen."
                    },
                    Plan = new HomeRepairPlan
                    {
                        Summary = "Offer reimbursement only",
                        IssueCategory = "WaterLeak",
                        OperationalUrgency = "Medium",
                        EligibleOptions = ["QueueSpecialistReview"],
                        RecommendedAction = "QueueSpecialistReview",
                        AutoExecutable = false,
                        ApprovalAmountUsd = 900,
                        CustomerMessage = "We will reimburse you later.",
                        DispatchMessage = "No dispatch.",
                        PolicyReason = "Model guessed a passive path.",
                        Confidence = "high"
                    }
                },
                review: new HomeRepairAutonomousReview
                {
                    Decision = "Approve",
                    ReviewedAction = "ScheduleUrgentVisit",
                    ReviewedApprovalAmountUsd = 0,
                    Rationale = "An urgent visit is the correct safe action.",
                    Confidence = "high"
                }),
            actionGateway);

        var workflow = await engine.StartAsync(CreateRequest("Water leaking under the sink across the floor."));

        Assert.Equal(WorkflowStatus.ResolutionCompleted, workflow.Status);
        Assert.NotNull(workflow.ActionResult);
        Assert.Equal("ScheduleUrgentVisit", workflow.Plan!.RecommendedAction);
        Assert.NotEmpty(workflow.Plan.PolicyCorrections);
        Assert.Contains("urgent visit", workflow.Plan.CustomerMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("urgent slot", workflow.Plan.DispatchMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, actionGateway.CallCount);
    }

    [Fact]
    public async Task StartAsync_ReviewerCanDowngradeToPolicyDefault_BeforeExecution()
    {
        using var sandbox = new TempSandbox();
        var actionGateway = new CountingActionGateway();
        var engine = CreateEngine(
            sandbox.RootPath,
            new StubAgentWorkflow(
                draft: new HomeRepairWorkflowDraft
                {
                    Assessment = new HomeRepairAssessment
                    {
                        IssueType = "ElectricalHazard",
                        Severity = "High",
                        PropertyUnsafe = true,
                        Summary = "Sparking socket in hallway."
                    },
                    Plan = new HomeRepairPlan
                    {
                        Summary = "Schedule a standard visit later this week.",
                        IssueCategory = "ElectricalHazard",
                        OperationalUrgency = "Low",
                        EligibleOptions = ["ScheduleStandardVisit"],
                        RecommendedAction = "ScheduleStandardVisit",
                        AutoExecutable = false,
                        ApprovalAmountUsd = 0,
                        CustomerMessage = "We can come later this week.",
                        DispatchMessage = "Standard electrician visit.",
                        PolicyReason = "Model underestimated risk.",
                        Confidence = "medium"
                    }
                },
                review: new HomeRepairAutonomousReview
                {
                    Decision = "FallbackToDefault",
                    ReviewedAction = "DispatchEmergencyTechnician",
                    ReviewedApprovalAmountUsd = 0,
                    Rationale = "Unsafe electrical issues should use the deterministic emergency path.",
                    Confidence = "medium"
                }),
            actionGateway);

        var workflow = await engine.StartAsync(CreateRequest("A wall socket is sparking and smells hot."));

        Assert.Equal(WorkflowStatus.ResolutionCompleted, workflow.Status);
        Assert.Equal("DispatchEmergencyTechnician", workflow.Plan!.RecommendedAction);
        Assert.Equal(1, actionGateway.CallCount);
    }

    [Fact]
    public async Task ResumePendingExecutionsAsync_ReusesExistingExecutionResult()
    {
        using var sandbox = new TempSandbox();
        var config = CreateConfig(sandbox.RootPath);
        var timeProvider = new FixedTimeProvider(new DateTimeOffset(2026, 4, 24, 8, 0, 0, TimeSpan.Zero));
        var store = new JsonWorkflowStore(sandbox.RootPath);
        var actionGateway = new FileBackedRecoveryActionGateway(
            sandbox.RootPath,
            config.DispatchProviderName,
            config.ActionLeadTimeMinutes,
            timeProvider);

        var engine = new HomeRepairWorkflowEngine(
            store,
            new StubAgentWorkflow(new HomeRepairWorkflowDraft(), new HomeRepairAutonomousReview()),
            new HomeRepairPolicyEngine(config),
            actionGateway,
            timeProvider);

        var request = CreateRequest("The boiler is not producing heat.");
        request.WorkflowId = "HMR-TEST-001";
        request.CreatedAtUtc = timeProvider.GetUtcNow();

        var plan = new HomeRepairPlan
        {
            Summary = "Book urgent heating visit",
            IssueCategory = "HeatingOutage",
            OperationalUrgency = "High",
            EligibleOptions = ["ScheduleUrgentVisit", "ScheduleStandardVisit"],
            RecommendedAction = "ScheduleUrgentVisit",
            AutoExecutable = true,
            ApprovalAmountUsd = 0,
            CustomerMessage = "An urgent heating visit will be booked.",
            DispatchMessage = "Book the next urgent heating slot.",
            PolicyReason = "Heating outage with urgency.",
            Confidence = "high"
        };

        var existing = await actionGateway.ExecuteAsync(request, plan, "home-repair-HMR-TEST-001");

        await store.SaveAsync(new HomeRepairWorkflow
        {
            WorkflowId = request.WorkflowId,
            Status = WorkflowStatus.ReadyForExecution,
            Request = request,
            Plan = plan,
            IdempotencyKey = "home-repair-HMR-TEST-001",
            CreatedAtUtc = timeProvider.GetUtcNow(),
            UpdatedAtUtc = timeProvider.GetUtcNow(),
            Revision = 1,
            Checkpoints =
            [
                new WorkflowCheckpoint
                {
                    StepName = "execution",
                    Status = StepStatus.Pending,
                    AttemptCount = 1,
                    Message = "Execution was interrupted before restart.",
                    RecordedAtUtc = timeProvider.GetUtcNow()
                }
            ]
        });

        var resumed = await engine.ResumePendingExecutionsAsync();
        var recovered = Assert.Single(resumed);

        Assert.Equal(WorkflowStatus.ResolutionCompleted, recovered.Status);
        Assert.NotNull(recovered.ActionResult);
        Assert.Equal(existing.ActionId, recovered.ActionResult!.ActionId);
        Assert.True(recovered.ActionResult.WasDuplicate);
    }

    private static HomeRepairRequest CreateRequest(string problemDescription)
    {
        return new HomeRepairRequest
        {
            CustomerName = "Maya Patel",
            PropertyAddress = "18 Birch Mews, Manchester",
            IssueTitle = "Repair request",
            PreferredWindow = "Tomorrow morning",
            AccessNotes = "Call on arrival.",
            DesiredOutcome = "Make the home safe quickly.",
            ProblemDescription = problemDescription,
            HasVulnerableOccupant = true
        };
    }

    private static HomeRepairWorkflowEngine CreateEngine(
        string rootPath,
        IHomeRepairAgentWorkflow agentWorkflow,
        IRecoveryActionGateway actionGateway)
    {
        var config = CreateConfig(rootPath);
        return new HomeRepairWorkflowEngine(
            new JsonWorkflowStore(rootPath),
            agentWorkflow,
            new HomeRepairPolicyEngine(config),
            actionGateway,
            new FixedTimeProvider(new DateTimeOffset(2026, 4, 24, 8, 0, 0, TimeSpan.Zero)));
    }

    private static AppConfig CreateConfig(string rootPath)
    {
        return new AppConfig
        {
            DataDirectory = rootPath,
            DispatchProviderName = "North Home Response",
            ActionLeadTimeMinutes = 20,
            AutonomousApprovalCapUsd = 250m,
            AgentBaseUrl = "http://localhost:11434/v1",
            AgentApiKey = "ollama",
            AgentModelId = "qwen3:8b",
            AgentTimeoutSeconds = 60
        };
    }

    private sealed class StubAgentWorkflow(
        HomeRepairWorkflowDraft draft,
        HomeRepairAutonomousReview review) : IHomeRepairAgentWorkflow
    {
        public Task<HomeRepairAuthoringAgentResult> AuthorAsync(HomeRepairRequest request, CancellationToken cancellationToken = default)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HomeRepairAuthoringAgentResult
            {
                Draft = draft,
                Trace = new AiAgentTrace
                {
                    AgentName = "CoordinatorAgent",
                    Purpose = "Test authoring",
                    Success = true,
                    OutcomeSummary = $"{draft.Assessment.IssueType} -> {draft.Plan.RecommendedAction}"
                }
            });
        }

        public Task<HomeRepairReviewAgentResult> ReviewAsync(
            HomeRepairRequest request,
            HomeRepairAssessment assessment,
            HomeRepairPolicyDecision policyDecision,
            HomeRepairPlan alignedPlan,
            CancellationToken cancellationToken = default)
        {
            _ = request;
            _ = assessment;
            _ = policyDecision;
            _ = alignedPlan;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HomeRepairReviewAgentResult
            {
                Review = review,
                Trace = new AiAgentTrace
                {
                    AgentName = "ReviewerAgent",
                    Purpose = "Test review",
                    Success = true,
                    OutcomeSummary = review.Decision
                }
            });
        }
    }

    private sealed class CountingActionGateway : IRecoveryActionGateway
    {
        public int CallCount { get; private set; }

        public Task<RecoveryActionResult> ExecuteAsync(
            HomeRepairRequest request,
            HomeRepairPlan plan,
            string idempotencyKey,
            CancellationToken cancellationToken = default)
        {
            _ = request;
            _ = plan;
            _ = idempotencyKey;
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;

            return Task.FromResult(new RecoveryActionResult
            {
                ActionId = "ACT-COUNTING",
                ActionType = plan.RecommendedAction,
                ProviderName = "North Home Response",
                AmountUsd = plan.ApprovalAmountUsd,
                ReferenceCode = "TEST-001",
                Notes = "Test action",
                ExecutedAtUtc = DateTimeOffset.UtcNow
            });
        }
    }

    private sealed class TempSandbox : IDisposable
    {
        public TempSandbox()
        {
            RootPath = Path.Combine(Path.GetTempPath(), "DurableHomeRepairWorkflow.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(RootPath);
        }

        public string RootPath { get; }

        public void Dispose()
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
