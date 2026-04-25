using Microsoft.Extensions.Configuration;

namespace DurableHomeRepairWorkflow.App;

public sealed class AppConfig
{
    public string AgentBaseUrl { get; set; } = "http://localhost:11434/v1";

    public string AgentApiKey { get; set; } = "ollama";

    public string AgentModelId { get; set; } = "qwen3:8b";

    public int AgentTimeoutSeconds { get; set; } = 60;

    public string DataDirectory { get; set; } = "data/home-repair-runtime";

    public string DispatchProviderName { get; set; } = "North Home Response";

    public int ActionLeadTimeMinutes { get; set; } = 20;

    public decimal AutonomousApprovalCapUsd { get; set; } = 250m;

    public static AppConfig Load(IConfiguration configuration)
    {
        return configuration.GetSection("App").Get<AppConfig>() ?? new AppConfig();
    }

    public void Validate()
    {
        if (!Uri.TryCreate(AgentBaseUrl, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException("App:AgentBaseUrl must be a valid absolute URI.");
        }

        if (string.IsNullOrWhiteSpace(AgentApiKey))
        {
            throw new InvalidOperationException("App:AgentApiKey is required.");
        }

        if (string.IsNullOrWhiteSpace(AgentModelId))
        {
            throw new InvalidOperationException("App:AgentModelId is required.");
        }

        if (AgentTimeoutSeconds <= 0)
        {
            throw new InvalidOperationException("App:AgentTimeoutSeconds must be greater than zero.");
        }

        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            throw new InvalidOperationException("App:DataDirectory is required.");
        }

        if (string.IsNullOrWhiteSpace(DispatchProviderName))
        {
            throw new InvalidOperationException("App:DispatchProviderName is required.");
        }

        if (ActionLeadTimeMinutes <= 0)
        {
            throw new InvalidOperationException("App:ActionLeadTimeMinutes must be greater than zero.");
        }

        if (AutonomousApprovalCapUsd < 0)
        {
            throw new InvalidOperationException("App:AutonomousApprovalCapUsd must be zero or greater.");
        }
    }

    public string ResolveDataDirectory(string workingDirectory)
    {
        return Path.IsPathRooted(DataDirectory)
            ? DataDirectory
            : Path.GetFullPath(Path.Combine(workingDirectory, DataDirectory));
    }
}
