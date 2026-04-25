namespace DurableHomeRepairWorkflow.Services;

public interface IWorkflowRuntimeLogger
{
    void Write(string source, string message);
}

public sealed class NullWorkflowRuntimeLogger : IWorkflowRuntimeLogger
{
    public static readonly NullWorkflowRuntimeLogger Instance = new();

    private NullWorkflowRuntimeLogger()
    {
    }

    public void Write(string source, string message)
    {
        _ = source;
        _ = message;
    }
}

public sealed class ConsoleWorkflowRuntimeLogger : IWorkflowRuntimeLogger
{
    private readonly object _gate = new();

    public void Write(string source, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var prefix = $"[{DateTimeOffset.Now:HH:mm:ss}] [{source}] ";
        var normalized = message.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n', StringSplitOptions.None);

        lock (_gate)
        {
            foreach (var line in lines)
            {
                Console.WriteLine(prefix + line);
            }
        }
    }
}
