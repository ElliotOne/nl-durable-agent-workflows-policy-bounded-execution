using DurableHomeRepairWorkflow.Domain;

namespace DurableHomeRepairWorkflow.Services;

public interface IRecoveryActionGateway
{
    Task<RecoveryActionResult> ExecuteAsync(
        HomeRepairRequest request,
        HomeRepairPlan plan,
        string idempotencyKey,
        CancellationToken cancellationToken = default);
}
