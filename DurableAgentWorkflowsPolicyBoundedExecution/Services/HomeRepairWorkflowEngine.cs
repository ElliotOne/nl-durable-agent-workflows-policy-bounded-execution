using DurableHomeRepairWorkflow.Domain;
using DurableHomeRepairWorkflow.Llm;
using DurableHomeRepairWorkflow.Persistence;

namespace DurableHomeRepairWorkflow.Services;

public sealed class HomeRepairWorkflowEngine(
    JsonWorkflowStore workflowStore,
    IHomeRepairAgentWorkflow agentWorkflow,
    HomeRepairPolicyEngine policyEngine,
    IRecoveryActionGateway actionGateway,
    TimeProvider timeProvider,
    IWorkflowRuntimeLogger? runtimeLogger = null)
{
    private readonly IWorkflowRuntimeLogger _runtimeLogger = runtimeLogger ?? NullWorkflowRuntimeLogger.Instance;

    public async Task<HomeRepairWorkflow> StartAsync(
        HomeRepairRequest request,
        CancellationToken cancellationToken = default)
    {
        policyEngine.ValidateRequest(request);

        var nowUtc = timeProvider.GetUtcNow();
        request.WorkflowId = string.IsNullOrWhiteSpace(request.WorkflowId)
            ? CreateWorkflowId(nowUtc)
            : request.WorkflowId.Trim();

        if (request.CreatedAtUtc == default)
        {
            request.CreatedAtUtc = nowUtc;
        }

        var workflow = new HomeRepairWorkflow
        {
            WorkflowId = request.WorkflowId,
            Request = request,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            IdempotencyKey = $"home-repair-{request.WorkflowId}",
            Revision = 0
        };

        _runtimeLogger.Write(
            "workflow",
            $"Starting {workflow.WorkflowId} for {request.CustomerName}.\n" +
            $"Issue: {request.IssueTitle}\n" +
            $"Desired outcome: {request.DesiredOutcome}\n" +
            $"Problem: {request.ProblemDescription}");

        RecordCheckpoint(workflow, "intake", StepStatus.Completed, 1, "Home repair request captured.", actor: "system");

        try
        {
            _runtimeLogger.Write("workflow", "Invoking CoordinatorAgent to classify the issue and draft the next action.");
            var authoringResult = await agentWorkflow.AuthorAsync(request, cancellationToken);
            workflow.Assessment = authoringResult.Draft.Assessment;
            workflow.Plan = authoringResult.Draft.Plan;
            workflow.AgentTrace.Add(authoringResult.Trace);
            RecordTraceCheckpoint(workflow, authoringResult.Trace);

            var policyDecision = policyEngine.Evaluate(authoringResult.Draft.Assessment);
            _runtimeLogger.Write(
                "PolicyEngine",
                $"Policy envelope selected.\n" +
                $"Default action: {policyDecision.DefaultAction}\n" +
                $"Urgency: {policyDecision.DefaultUrgency}\n" +
                $"Eligible options: {string.Join(", ", policyDecision.EligibleOptions)}\n" +
                $"Approval cap: ${policyDecision.MaxApprovalAmountUsd}\n" +
                $"Auto executable: {policyDecision.AutoExecutable}");
            RecordCheckpoint(workflow, "PolicyEngine", StepStatus.Completed, 1, $"{policyDecision.PolicySummary} Default action: {policyDecision.DefaultAction}.", actor: "PolicyEngine");

            workflow.Plan = policyEngine.AlignPlan(authoringResult.Draft.Plan, authoringResult.Draft.Assessment, policyDecision);
            _runtimeLogger.Write(
                "PolicyEngine",
                $"Aligned plan.\n" +
                $"Model proposed: {authoringResult.Draft.Plan.RecommendedAction}\n" +
                $"Action: {workflow.Plan.RecommendedAction}\n" +
                $"Urgency: {workflow.Plan.OperationalUrgency}\n" +
                $"Approval amount: ${workflow.Plan.ApprovalAmountUsd}\n" +
                $"Auto executable: {workflow.Plan.AutoExecutable}\n" +
                $"Corrections: {(workflow.Plan.PolicyCorrections.Count == 0 ? "none" : string.Join(" | ", workflow.Plan.PolicyCorrections))}");
            if (workflow.Plan.PolicyCorrections.Count > 0)
            {
                _runtimeLogger.Write(
                    "PolicyEngine",
                    $"Policy changed the model output.\n" +
                    $"Original model action: {authoringResult.Draft.Plan.RecommendedAction}\n" +
                    $"Final aligned action: {workflow.Plan.RecommendedAction}\n" +
                    $"Reason: {string.Join(" | ", workflow.Plan.PolicyCorrections)}");
            }

            RecordCheckpoint(workflow, "alignment", StepStatus.Completed, 1, BuildAlignmentMessage(workflow.Plan), actor: "PolicyEngine");

            _runtimeLogger.Write("workflow", "Invoking ReviewerAgent to critique the policy-aligned plan before execution.");
            var reviewResult = await agentWorkflow.ReviewAsync(request, workflow.Assessment, policyDecision, workflow.Plan, cancellationToken);
            workflow.Review = reviewResult.Review;
            workflow.AgentTrace.Add(reviewResult.Trace);
            RecordTraceCheckpoint(workflow, reviewResult.Trace);

            workflow.Plan = policyEngine.ApplyAutonomousReview(workflow.Plan, reviewResult.Review, policyDecision);
            _runtimeLogger.Write(
                "PolicyEngine",
                $"Final plan after review.\n" +
                $"Reviewer decision: {reviewResult.Review.Decision}\n" +
                $"Final action: {workflow.Plan.RecommendedAction}\n" +
                $"Approval amount: ${workflow.Plan.ApprovalAmountUsd}\n" +
                $"Auto executable: {workflow.Plan.AutoExecutable}");
            RecordCheckpoint(workflow, "finalize", StepStatus.Completed, 1, BuildFinalizationMessage(workflow.Plan, workflow.Review), actor: "PolicyEngine");

            if (workflow.Plan.RecommendedAction == "GuidanceOnly")
            {
                workflow.Status = WorkflowStatus.ClosedGuidanceOnly;
                _runtimeLogger.Write("workflow", "Workflow closed in guidance-only mode. No action gateway call will run.");
                RecordCheckpoint(workflow, "execution", StepStatus.Skipped, 0, "No execution step needed for guidance-only outcomes.");
                await SaveAsync(workflow, cancellationToken);
                return workflow;
            }

            workflow.Status = WorkflowStatus.ReadyForExecution;
            _runtimeLogger.Write("workflow", $"Workflow is ready for durable execution of '{workflow.Plan.RecommendedAction}'.");
            RecordCheckpoint(workflow, "execution", StepStatus.Pending, 0, "Repair action is ready for autonomous durable execution.", actor: "action-gateway");
            await SaveAsync(workflow, cancellationToken);
            return await TryExecuteAsync(workflow, cancellationToken);
        }
        catch (HomeRepairAgentWorkflowException ex)
        {
            workflow.Status = WorkflowStatus.Failed;
            var trace = workflow.AgentTrace.Concat(ex.Trace).ToList();
            workflow.AgentTrace = trace;
            workflow.LastError = ex.Message;
            foreach (var item in ex.Trace)
            {
                RecordTraceCheckpoint(workflow, item);
            }

            _runtimeLogger.Write("workflow", $"Workflow failed inside the agent stage: {ex.Message}");
            RecordCheckpoint(workflow, "reasoning", StepStatus.Failed, 1, ex.Message, actor: "agent-workflow");
        }
        catch (Exception ex)
        {
            workflow.Status = WorkflowStatus.Failed;
            workflow.LastError = ex.Message;
            _runtimeLogger.Write("workflow", $"Workflow failed unexpectedly: {ex.Message}");
            RecordCheckpoint(workflow, "reasoning", StepStatus.Failed, 1, ex.Message, actor: "agent-workflow");
        }

        await SaveAsync(workflow, cancellationToken);
        return workflow;
    }

    public Task<IReadOnlyList<HomeRepairWorkflow>> ListAsync(CancellationToken cancellationToken = default)
        => workflowStore.ListAsync(cancellationToken);

    public Task<HomeRepairWorkflow?> GetAsync(string workflowId, CancellationToken cancellationToken = default)
        => workflowStore.GetAsync(workflowId, cancellationToken);

    public async Task<IReadOnlyList<HomeRepairWorkflow>> ResumePendingExecutionsAsync(CancellationToken cancellationToken = default)
    {
        var workflows = await workflowStore.ListAsync(cancellationToken);
        var ready = workflows
            .Where(workflow => workflow.Status == WorkflowStatus.ReadyForExecution && workflow.ActionResult is null)
            .ToList();

        var resumed = new List<HomeRepairWorkflow>(ready.Count);
        foreach (var workflow in ready)
        {
            _runtimeLogger.Write("workflow", $"Resuming pending execution for {workflow.WorkflowId}.");
            resumed.Add(await TryExecuteAsync(workflow, cancellationToken));
        }

        return resumed;
    }

    private async Task<HomeRepairWorkflow> TryExecuteAsync(
        HomeRepairWorkflow workflow,
        CancellationToken cancellationToken)
    {
        if (workflow.Plan is null)
        {
            workflow.Status = WorkflowStatus.Failed;
            workflow.LastError = "Cannot execute a repair action without a repair plan.";
            RecordCheckpoint(workflow, "execution", StepStatus.Failed, 1, workflow.LastError);
            await SaveAsync(workflow, cancellationToken);
            return workflow;
        }

        var executionCheckpoint = workflow.Checkpoints.FirstOrDefault(checkpoint => checkpoint.StepName == "execution");
        var attempt = executionCheckpoint?.AttemptCount + 1 ?? 1;
        _runtimeLogger.Write("action-gateway", $"Executing '{workflow.Plan.RecommendedAction}' for workflow {workflow.WorkflowId}. Attempt {attempt}.");
        RecordCheckpoint(workflow, "execution", StepStatus.Pending, attempt, $"Executing action {workflow.Plan.RecommendedAction}.", actor: "action-gateway");
        await SaveAsync(workflow, cancellationToken);

        try
        {
            var result = await actionGateway.ExecuteAsync(workflow.Request, workflow.Plan, workflow.IdempotencyKey, cancellationToken);
            _runtimeLogger.Write(
                "action-gateway",
                $"Execution completed.\n" +
                $"Action ID: {result.ActionId}\n" +
                $"Type: {result.ActionType}\n" +
                $"Reference: {result.ReferenceCode}\n" +
                $"Was duplicate: {result.WasDuplicate}");
            workflow.ActionResult = result;
            workflow.Status = WorkflowStatus.ResolutionCompleted;
            workflow.LastError = null;
            RecordCheckpoint(
                workflow,
                "execution",
                StepStatus.Completed,
                attempt,
                result.WasDuplicate
                    ? $"Recovered existing execution result {result.ActionId} from idempotency ledger."
                    : $"Executed {result.ActionType} as action {result.ActionId}.",
                actor: "action-gateway");
        }
        catch (Exception ex)
        {
            workflow.Status = WorkflowStatus.ReadyForExecution;
            workflow.LastError = ex.Message;
            _runtimeLogger.Write("action-gateway", $"Execution failed: {ex.Message}");
            RecordCheckpoint(workflow, "execution", StepStatus.Failed, attempt, ex.Message, actor: "action-gateway");
        }

        await SaveAsync(workflow, cancellationToken);
        return workflow;
    }

    private async Task SaveAsync(HomeRepairWorkflow workflow, CancellationToken cancellationToken)
    {
        workflow.Revision++;
        workflow.UpdatedAtUtc = timeProvider.GetUtcNow();
        await workflowStore.SaveAsync(workflow, cancellationToken);
    }

    private void RecordCheckpoint(
        HomeRepairWorkflow workflow,
        string stepName,
        StepStatus status,
        int attemptCount,
        string message,
        string? actor = null)
    {
        var checkpoint = workflow.Checkpoints.FirstOrDefault(existing => existing.StepName == stepName);
        if (checkpoint is null)
        {
            checkpoint = new WorkflowCheckpoint
            {
                StepName = stepName
            };
            workflow.Checkpoints.Add(checkpoint);
        }

        checkpoint.Status = status;
        checkpoint.AttemptCount = attemptCount;
        checkpoint.Message = message;
        checkpoint.Actor = actor;
        checkpoint.RecordedAtUtc = timeProvider.GetUtcNow();
        _runtimeLogger.Write(stepName, $"{status} | attempt {attemptCount} | {message}");
    }

    private void RecordTraceCheckpoint(HomeRepairWorkflow workflow, AiAgentTrace trace)
    {
        RecordCheckpoint(
            workflow,
            trace.AgentName,
            trace.Success ? StepStatus.Completed : StepStatus.Failed,
            1,
            trace.OutcomeSummary,
            trace.AgentName);
    }

    private static string BuildAlignmentMessage(HomeRepairPlan plan)
    {
        return plan.PolicyCorrections.Count == 0
            ? $"Model output aligned cleanly to policy. Action: {plan.RecommendedAction}."
            : $"Policy corrections applied: {string.Join(" ", plan.PolicyCorrections)}";
    }

    private static string BuildFinalizationMessage(HomeRepairPlan plan, HomeRepairAutonomousReview? review)
    {
        if (review is null)
        {
            return $"Final action: {plan.RecommendedAction}.";
        }

        return $"ReviewerAgent verdict: {review.Decision}. Final action: {plan.RecommendedAction}.";
    }

    private static string CreateWorkflowId(DateTimeOffset nowUtc)
    {
        return $"HMR-{nowUtc:yyyyMMddHHmmss}-{Random.Shared.Next(100, 999)}";
    }
}
