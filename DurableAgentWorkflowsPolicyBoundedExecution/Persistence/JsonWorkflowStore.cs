using System.Text.Json;
using System.Text.Json.Serialization;
using DurableHomeRepairWorkflow.Domain;

namespace DurableHomeRepairWorkflow.Persistence;

public sealed class JsonWorkflowStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _workflowDirectory;

    public JsonWorkflowStore(string dataDirectory)
    {
        _workflowDirectory = Path.Combine(dataDirectory, "workflows");
        Directory.CreateDirectory(_workflowDirectory);
    }

    public async Task SaveAsync(HomeRepairWorkflow workflow, CancellationToken cancellationToken = default)
    {
        var path = GetWorkflowPath(workflow.WorkflowId);
        var json = JsonSerializer.Serialize(workflow, JsonOptions);
        await File.WriteAllTextAsync(path, json, cancellationToken);
    }

    public async Task<HomeRepairWorkflow?> GetAsync(string workflowId, CancellationToken cancellationToken = default)
    {
        var path = GetWorkflowPath(workflowId);
        if (!File.Exists(path))
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<HomeRepairWorkflow>(json, JsonOptions);
    }

    public async Task<IReadOnlyList<HomeRepairWorkflow>> ListAsync(CancellationToken cancellationToken = default)
    {
        var files = Directory.GetFiles(_workflowDirectory, "*.json", SearchOption.TopDirectoryOnly);
        var workflows = new List<HomeRepairWorkflow>(files.Length);

        foreach (var file in files)
        {
            var json = await File.ReadAllTextAsync(file, cancellationToken);
            var workflow = JsonSerializer.Deserialize<HomeRepairWorkflow>(json, JsonOptions);
            if (workflow is not null)
            {
                workflows.Add(workflow);
            }
        }

        return workflows
            .OrderByDescending(workflow => workflow.UpdatedAtUtc)
            .ThenBy(workflow => workflow.WorkflowId, StringComparer.Ordinal)
            .ToList();
    }

    private string GetWorkflowPath(string workflowId)
    {
        return Path.Combine(_workflowDirectory, $"{workflowId}.json");
    }
}
