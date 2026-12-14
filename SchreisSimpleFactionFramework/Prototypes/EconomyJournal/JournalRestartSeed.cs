namespace EconomyJournalPrototype;

// Atlas can change AppContext.BaseDirectory to the game installation during a scenario.
// Resolve seeds beside the test assembly, just as AtlasDataFiles does before host startup.
public abstract class JournalRestartSeed : IDisposable
{
    private readonly string root;

    private protected JournalRestartSeed(string directory)
    {
        root = directory;
        Directory.CreateDirectory(root);
        Clear();
    }

    private protected static string SeedPath(string name)
    {
        if (Path.GetFileName(name) != name || !name.EndsWith("Seeds", StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid restart fixture name.");
        return Path.Combine(Path.GetDirectoryName(typeof(JournalRestartSeed).Assembly.Location)!, name);
    }

    private void Clear()
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("A restart seed must be a local test directory.");
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        };
        foreach (string file in Directory.EnumerateFiles(root, "*", options)) File.Delete(file);
    }

    public void Dispose() => Clear();
}
