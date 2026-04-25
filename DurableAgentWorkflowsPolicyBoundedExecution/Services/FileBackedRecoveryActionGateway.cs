using System.Text.Json;
using DurableHomeRepairWorkflow.Domain;

namespace DurableHomeRepairWorkflow.Services;

public sealed class FileBackedRecoveryActionGateway : IRecoveryActionGateway
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _ledgerPath;
    private readonly string _providerName;
    private readonly int _actionLeadTimeMinutes;
    private readonly TimeProvider _timeProvider;

    public FileBackedRecoveryActionGateway(
        string dataDirectory,
        string providerName,
        int actionLeadTimeMinutes,
        TimeProvider timeProvider)
    {
        Directory.CreateDirectory(dataDirectory);
        _ledgerPath = Path.Combine(dataDirectory, "resolution-action-ledger.json");
        _providerName = providerName;
        _actionLeadTimeMinutes = actionLeadTimeMinutes;
        _timeProvider = timeProvider;
    }

    public async Task<RecoveryActionResult> ExecuteAsync(
        HomeRepairRequest request,
        HomeRepairPlan plan,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var ledger = await LoadLedgerAsync(cancellationToken);
        if (ledger.TryGetValue(idempotencyKey, out var existing))
        {
            return Clone(existing, wasDuplicate: true);
        }

        var nowUtc = _timeProvider.GetUtcNow();
        var result = new RecoveryActionResult
        {
            ActionId = $"ACT-{Guid.NewGuid():N}"[..12].ToUpperInvariant(),
            ActionType = plan.RecommendedAction,
            ProviderName = _providerName,
            AmountUsd = plan.ApprovalAmountUsd,
            ReferenceCode = BuildReferenceCode(plan.RecommendedAction),
            Notes = BuildNotes(request, plan, nowUtc),
            ExecutedAtUtc = nowUtc,
            WasDuplicate = false
        };

        ledger[idempotencyKey] = result;
        await SaveLedgerAsync(ledger, cancellationToken);
        return Clone(result, wasDuplicate: false);
    }

    private async Task<Dictionary<string, RecoveryActionResult>> LoadLedgerAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_ledgerPath))
        {
            return new Dictionary<string, RecoveryActionResult>(StringComparer.Ordinal);
        }

        var json = await File.ReadAllTextAsync(_ledgerPath, cancellationToken);
        var ledger = JsonSerializer.Deserialize<Dictionary<string, RecoveryActionResult>>(json, JsonOptions);
        return ledger is null
            ? new Dictionary<string, RecoveryActionResult>(StringComparer.Ordinal)
            : new Dictionary<string, RecoveryActionResult>(ledger, StringComparer.Ordinal);
    }

    private async Task SaveLedgerAsync(
        Dictionary<string, RecoveryActionResult> ledger,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(ledger, JsonOptions);
        await File.WriteAllTextAsync(_ledgerPath, json, cancellationToken);
    }

    private string BuildNotes(HomeRepairRequest request, HomeRepairPlan plan, DateTimeOffset nowUtc)
    {
        var executionEta = nowUtc.AddMinutes(_actionLeadTimeMinutes).ToString("u");
        return $"{plan.RecommendedAction} for {request.CustomerName} at {request.PropertyAddress}. " +
               $"Preferred window: {request.PreferredWindow}. " +
               $"ETA for dispatch handling: {executionEta}. " +
               $"Dispatch note: {plan.DispatchMessage}";
    }

    private static string BuildReferenceCode(string actionType)
    {
        var prefix = actionType switch
        {
            "DispatchEmergencyTechnician" => "EMERG",
            "ScheduleUrgentVisit" => "URGENT",
            "ScheduleStandardVisit" => "VISIT",
            "QueueSpecialistReview" => "SPEC",
            "AuthorizeTemporaryFix" => "FIX",
            _ => "GUIDE"
        };

        return $"{prefix}-{Guid.NewGuid():N}"[..Math.Min(15, prefix.Length + 9)].ToUpperInvariant();
    }

    private static RecoveryActionResult Clone(RecoveryActionResult result, bool wasDuplicate)
    {
        return new RecoveryActionResult
        {
            ActionId = result.ActionId,
            ActionType = result.ActionType,
            ProviderName = result.ProviderName,
            AmountUsd = result.AmountUsd,
            ReferenceCode = result.ReferenceCode,
            Notes = result.Notes,
            ExecutedAtUtc = result.ExecutedAtUtc,
            WasDuplicate = wasDuplicate
        };
    }
}
