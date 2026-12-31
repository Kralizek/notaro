namespace Notaro.Native;

/// <summary>Collects what a standalone run tells the user at its end. Several processes contribute, and one that owns the console prints.</summary>
internal class NoteWriter(string session)
{
    protected const string Reused = "reused", Warning = "warning";

    protected string Folder { get; } = Path.Combine(session, "notes");

    /// <summary>False when no process has promised to print.</summary>
    public bool WillBePrinted => Directory.Exists(Folder);

    public void AddReused(string name) => Add(Reused, name);

    public void AddWarning(string text) => Add(Warning, text);

    private void Add(string kind, string text)
    {
        if (WillBePrinted)
        {
            File.WriteAllText(Path.Combine(Folder, $"{kind}-{Guid.NewGuid():N}"), text);
        }
    }
}