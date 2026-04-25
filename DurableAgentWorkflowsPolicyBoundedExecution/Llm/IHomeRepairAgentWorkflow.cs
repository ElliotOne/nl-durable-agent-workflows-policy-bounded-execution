using DurableHomeRepairWorkflow.Domain;

namespace DurableHomeRepairWorkflow.Llm;

public interface IHomeRepairAgentWorkflow
{
    Task<HomeRepairAuthoringAgentResult> AuthorAsync(
        HomeRepairRequest request,
        CancellationToken cancellationToken = default);

    Task<HomeRepairReviewAgentResult> ReviewAsync(
        HomeRepairRequest request,
        HomeRepairAssessment assessment,
        HomeRepairPolicyDecision policyDecision,
        HomeRepairPlan alignedPlan,
        CancellationToken cancellationToken = default);
}
