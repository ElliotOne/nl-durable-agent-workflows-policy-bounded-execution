using System.Text.Json;
using DurableHomeRepairWorkflow.Domain;
using DurableHomeRepairWorkflow.Services;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using System.ClientModel;

namespace DurableHomeRepairWorkflow.Llm;

public sealed class AgentFrameworkHomeRepairAgentWorkflow : IHomeRepairAgentWorkflow
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly AIAgent _coordinatorAgent;
    private readonly AIAgent _reviewerAgent;
    private readonly string _modelId;
    private readonly TimeSpan _timeout;
    private readonly IWorkflowRuntimeLogger _runtimeLogger;

    public AgentFrameworkHomeRepairAgentWorkflow(
        Uri baseUri,
        string apiKey,
        string modelId,
        TimeSpan timeout,
        IWorkflowRuntimeLogger? runtimeLogger = null)
    {
        IChatClient chatClient =
            new ChatClient(
                modelId,
                new ApiKeyCredential(apiKey),
                new OpenAIClientOptions
                {
                    Endpoint = baseUri
                })
            .AsIChatClient();

        _coordinatorAgent = new ChatClientAgent(
            chatClient,
            new ChatClientAgentOptions
            {
                Name = "CoordinatorAgent",
                Instructions = BuildCoordinatorInstructions()
            });

        _reviewerAgent = new ChatClientAgent(
            chatClient,
            new ChatClientAgentOptions
            {
                Name = "ReviewerAgent",
                Instructions = BuildReviewerInstructions()
            });

        _modelId = modelId;
        _timeout = timeout;
        _runtimeLogger = runtimeLogger ?? NullWorkflowRuntimeLogger.Instance;
    }

    public async Task<HomeRepairAuthoringAgentResult> AuthorAsync(
        HomeRepairRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await RunAgentAsync(
            _coordinatorAgent,
            "CoordinatorAgent",
            "Create one grounded workflow draft with both issue assessment and the next repair action.",
            BuildAuthoringPrompt(request),
            cancellationToken);

        var payload = ExtractJsonObject(result.RawResponse, "CoordinatorAgent");
        var draft = JsonSerializer.Deserialize<HomeRepairWorkflowDraft>(payload, JsonOptions);
        if (!IsValid(draft))
        {
            throw new HomeRepairAgentWorkflowException("CoordinatorAgent returned an invalid workflow draft.", [result.Trace]);
        }

        Normalize(draft!);
        result.Trace.OutcomeSummary = $"{draft!.Assessment.IssueType} / {draft.Plan.RecommendedAction} / confidence={draft.Plan.Confidence}";
        _runtimeLogger.Write(
            "CoordinatorAgent",
            $"Structured draft accepted.\n" +
            $"Issue type: {draft.Assessment.IssueType}\n" +
            $"Severity: {draft.Assessment.Severity}\n" +
            $"Proposed action: {draft.Plan.RecommendedAction}\n" +
            $"Proposed approval: ${draft.Plan.ApprovalAmountUsd}\n" +
            $"Confidence: {draft.Plan.Confidence}");

        return new HomeRepairAuthoringAgentResult
        {
            Draft = draft,
            Trace = result.Trace
        };
    }

    public async Task<HomeRepairReviewAgentResult> ReviewAsync(
        HomeRepairRequest request,
        HomeRepairAssessment assessment,
        HomeRepairPolicyDecision policyDecision,
        HomeRepairPlan alignedPlan,
        CancellationToken cancellationToken = default)
    {
        var result = await RunAgentAsync(
            _reviewerAgent,
            "ReviewerAgent",
            "Challenge the aligned repair plan and keep the workflow safe, grounded, and autonomous.",
            BuildReviewerPrompt(request, assessment, policyDecision, alignedPlan),
            cancellationToken);

        var payload = ExtractJsonObject(result.RawResponse, "ReviewerAgent");
        var review = JsonSerializer.Deserialize<HomeRepairAutonomousReview>(payload, JsonOptions);
        if (!IsValid(review))
        {
            throw new HomeRepairAgentWorkflowException("ReviewerAgent returned an invalid review decision.", [result.Trace]);
        }

        Normalize(review!);
        result.Trace.OutcomeSummary = $"{review!.Decision} / action={review.ReviewedAction} / confidence={review.Confidence}";
        _runtimeLogger.Write(
            "ReviewerAgent",
            $"Review accepted.\n" +
            $"Decision: {review.Decision}\n" +
            $"Reviewed action: {review.ReviewedAction}\n" +
            $"Reviewed approval: ${review.ReviewedApprovalAmountUsd}\n" +
            $"Confidence: {review.Confidence}");

        return new HomeRepairReviewAgentResult
        {
            Review = review,
            Trace = result.Trace
        };
    }

    private async Task<AgentCallResult> RunAgentAsync(
        AIAgent agent,
        string agentName,
        string purpose,
        string prompt,
        CancellationToken cancellationToken)
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            _runtimeLogger.Write(
                agentName,
                $"Sending prompt to model '{_modelId}'.\n" +
                $"Purpose: {purpose}\n" +
                $"Prompt preview:\n{prompt}");

            var response = await agent.RunAsync(prompt, cancellationToken: timeoutCts.Token);
            var rawResponse = GetLastText(response);
            _runtimeLogger.Write(agentName, $"Raw model response:\n{rawResponse}");

            return new AgentCallResult(
                rawResponse,
                new AiAgentTrace
                {
                    AgentName = agentName,
                    Purpose = purpose,
                    Success = true,
                    PromptPreview = BuildPromptPreview(prompt),
                    RawResponse = rawResponse,
                    OutcomeSummary = BuildOutcomePreview(rawResponse),
                    StartedAtUtc = startedAtUtc,
                    CompletedAtUtc = DateTimeOffset.UtcNow
                });
        }
        catch (Exception ex)
        {
            _runtimeLogger.Write(agentName, $"Agent call failed: {ex.Message}");
            throw new HomeRepairAgentWorkflowException(
                $"{agentName} failed: {ex.Message}",
                [
                    new AiAgentTrace
                    {
                        AgentName = agentName,
                        Purpose = purpose,
                        Success = false,
                        PromptPreview = BuildPromptPreview(prompt),
                        ErrorMessage = ex.Message,
                        OutcomeSummary = "Agent call failed.",
                        StartedAtUtc = startedAtUtc,
                        CompletedAtUtc = DateTimeOffset.UtcNow
                    }
                ]);
        }
    }

    public static string BuildCoordinatorInstructions() =>
        """
        You are CoordinatorAgent in a durable home repair workflow.

        Your job is to read the customer request and produce one grounded workflow draft:
        1. a compact structured assessment of the issue
        2. a proposed next-step repair plan

        Non-negotiable rules:
        1. Stay grounded in the customer text only.
        2. Do not invent diagnostics, technician findings, or policy rules.
        3. Prefer one clear next action instead of a long checklist.
        4. If the case is ambiguous, say so in the summary and use conservative actions.
        5. Return JSON only.

        Return only valid JSON with this exact schema:
        {
          "assessment": {
            "issueType": "WaterLeak|HeatingOutage|ElectricalHazard|ApplianceFailure|StructuralDamage|GeneralRepair|Unknown",
            "severity": "Low|Medium|High|Critical",
            "emergencyDispatchNeeded": false,
            "sameDayVisitNeeded": false,
            "propertyUnsafe": false,
            "vulnerableOccupant": false,
            "summary": "string"
          },
          "plan": {
            "summary": "string",
            "issueCategory": "string",
            "operationalUrgency": "Low|Medium|High",
            "eligibleOptions": ["string"],
            "recommendedAction": "string",
            "autoExecutable": true,
            "approvalAmountUsd": 0,
            "customerMessage": "string",
            "dispatchMessage": "string",
            "policyReason": "string",
            "confidence": "high|medium|low",
            "policyCorrections": []
          }
        }
        """;

    public static string BuildReviewerInstructions() =>
        """
        You are ReviewerAgent in a durable home repair workflow.

        You receive the original customer request, a structured issue assessment, a deterministic policy envelope,
        and a policy-aligned proposed plan. Your job is to challenge weak plans without turning the workflow into
        a human-approval bottleneck.

        Non-negotiable rules:
        1. Keep only actions that are supported by the request and allowed by the supplied policy envelope.
        2. Prefer Approve when the plan is already reasonable.
        3. Use ReplaceAction only when another policy-eligible action is clearly safer or more appropriate.
        4. Use CloseGuidanceOnly only when the evidence is too weak for autonomous work.
        5. Return JSON only.

        Return only valid JSON with this exact schema:
        {
          "decision": "Approve|ReplaceAction|FallbackToDefault|CloseGuidanceOnly",
          "reviewedAction": "string",
          "reviewedApprovalAmountUsd": 0,
          "rationale": "string",
          "confidence": "high|medium|low"
        }
        """;

    private static string BuildRequestContext(HomeRepairRequest request) =>
        $"""
        Customer: {request.CustomerName}
        Property address: {request.PropertyAddress}
        Issue title: {request.IssueTitle}
        Preferred window: {request.PreferredWindow}
        Access notes: {request.AccessNotes}
        Vulnerable occupant: {request.HasVulnerableOccupant}
        Desired outcome: {request.DesiredOutcome}
        Problem description: {request.ProblemDescription}
        """;

    private static string BuildAuthoringPrompt(HomeRepairRequest request) =>
        $"""
        {BuildRequestContext(request)}

        Produce the structured workflow draft as valid JSON only.
        """;

    private static string BuildReviewerPrompt(
        HomeRepairRequest request,
        HomeRepairAssessment assessment,
        HomeRepairPolicyDecision policyDecision,
        HomeRepairPlan alignedPlan) =>
        $"""
        Original customer request:
        {BuildRequestContext(request)}

        Assessment JSON:
        {JsonSerializer.Serialize(assessment, JsonOptions)}

        Policy envelope JSON:
        {JsonSerializer.Serialize(policyDecision, JsonOptions)}

        Policy-aligned plan JSON:
        {JsonSerializer.Serialize(alignedPlan, JsonOptions)}

        Review the aligned plan and return the final review JSON only.
        """;

    private static string GetLastText(AgentRunResponse response)
    {
        var text = response.Messages.LastOrDefault(message => !string.IsNullOrWhiteSpace(message.Text))?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException("Agent returned an empty response.");
        }

        return text;
    }

    private static string ExtractJsonObject(string response, string agentName)
    {
        var start = response.IndexOf('{');
        var end = response.LastIndexOf('}');

        if (start < 0 || end <= start)
        {
            throw new InvalidOperationException($"{agentName} response did not contain a valid JSON object.");
        }

        return response[start..(end + 1)];
    }

    private static bool IsValid(HomeRepairWorkflowDraft? draft)
    {
        return draft is not null
            && IsValid(draft.Assessment)
            && IsValid(draft.Plan);
    }

    private static bool IsValid(HomeRepairAssessment? assessment)
    {
        return assessment is not null
            && !string.IsNullOrWhiteSpace(assessment.IssueType)
            && !string.IsNullOrWhiteSpace(assessment.Severity)
            && !string.IsNullOrWhiteSpace(assessment.Summary);
    }

    private static bool IsValid(HomeRepairPlan? plan)
    {
        return plan is not null
            && !string.IsNullOrWhiteSpace(plan.Summary)
            && !string.IsNullOrWhiteSpace(plan.IssueCategory)
            && !string.IsNullOrWhiteSpace(plan.RecommendedAction)
            && !string.IsNullOrWhiteSpace(plan.CustomerMessage)
            && !string.IsNullOrWhiteSpace(plan.DispatchMessage)
            && !string.IsNullOrWhiteSpace(plan.PolicyReason);
    }

    private static bool IsValid(HomeRepairAutonomousReview? review)
    {
        return review is not null
            && !string.IsNullOrWhiteSpace(review.Decision)
            && !string.IsNullOrWhiteSpace(review.ReviewedAction)
            && !string.IsNullOrWhiteSpace(review.Rationale);
    }

    private static void Normalize(HomeRepairWorkflowDraft draft)
    {
        Normalize(draft.Assessment);
        Normalize(draft.Plan);
        draft.Plan.IssueCategory = draft.Assessment.IssueType;
    }

    private static void Normalize(HomeRepairAssessment assessment)
    {
        assessment.IssueType = assessment.IssueType.Trim();
        assessment.Severity = NormalizeSeverity(assessment.Severity);
        assessment.Summary = assessment.Summary.Trim();
    }

    private static void Normalize(HomeRepairPlan plan)
    {
        plan.Summary = plan.Summary.Trim();
        plan.IssueCategory = plan.IssueCategory.Trim();
        plan.OperationalUrgency = plan.OperationalUrgency is "Low" or "Medium" or "High"
            ? plan.OperationalUrgency
            : "Medium";
        plan.RecommendedAction = plan.RecommendedAction.Trim();
        plan.ApprovalAmountUsd = Math.Max(0, plan.ApprovalAmountUsd);
        plan.CustomerMessage = plan.CustomerMessage.Trim();
        plan.DispatchMessage = plan.DispatchMessage.Trim();
        plan.PolicyReason = plan.PolicyReason.Trim();
        plan.Confidence = NormalizeConfidence(plan.Confidence);
        plan.PolicyCorrections ??= [];
        plan.EligibleOptions ??= [];
    }

    private static void Normalize(HomeRepairAutonomousReview review)
    {
        review.Decision = review.Decision is "Approve" or "ReplaceAction" or "FallbackToDefault" or "CloseGuidanceOnly"
            ? review.Decision
            : "FallbackToDefault";
        review.ReviewedAction = string.IsNullOrWhiteSpace(review.ReviewedAction) ? "GuidanceOnly" : review.ReviewedAction.Trim();
        review.ReviewedApprovalAmountUsd = Math.Max(0, review.ReviewedApprovalAmountUsd);
        review.Rationale = review.Rationale.Trim();
        review.Confidence = NormalizeConfidence(review.Confidence);
    }

    private static string NormalizeSeverity(string severity)
    {
        return severity.Trim() switch
        {
            "Low" or "Medium" or "High" or "Critical" => severity.Trim(),
            _ => "Medium"
        };
    }

    private static string NormalizeConfidence(string confidence)
    {
        var value = confidence.Trim().ToLowerInvariant();
        return value is "high" or "medium" or "low" ? value : "medium";
    }

    private static string BuildPromptPreview(string userPrompt)
    {
        return userPrompt.Length <= 180
            ? userPrompt
            : userPrompt[..180] + "...";
    }

    private static string BuildOutcomePreview(string rawResponse)
    {
        var flattened = rawResponse
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        return flattened.Length <= 140
            ? flattened
            : flattened[..140] + "...";
    }

    private sealed record AgentCallResult(string RawResponse, AiAgentTrace Trace);
}
