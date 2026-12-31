using Microsoft.Build.Framework;

/// <summary>Candidate: an additional MSBuild logger, loaded through Directory.Build.rsp, that repeats Notaro's messages at the end.</summary>
public sealed class BuildLogger : ILogger
{
    private readonly List<string> _lines = [];
    public LoggerVerbosity Verbosity { get; set; }
    public string? Parameters { get; set; }

    public void Initialize(IEventSource source) => source.MessageRaised += (_, e) =>
    {
        if (e.Message?.StartsWith("Notaro: ") == true) lock (_lines) _lines.Add(e.Message);
    };

    public void Shutdown() { foreach (string line in _lines.Order()) Console.WriteLine("[logger] " + line); }
}
