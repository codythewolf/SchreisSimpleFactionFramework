namespace SchreisSimpleFactionFramework.Tests;

// Every restart starts with the explicit fixture profile, then preserves live settings between stages.
internal static class FixtureConfiguration
{
    internal static void CopyDefaults(string source, string destination, bool overwrite = false)
    {
        string assembly = Path.GetFullPath(Path.GetDirectoryName(typeof(FixtureConfiguration).Assembly.Location)!) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(destination);
        string fixture = Path.GetFullPath(Path.Combine(assembly, "Fixtures", "ModConfig")) + Path.DirectorySeparatorChar;
        if (!target.StartsWith(assembly, StringComparison.OrdinalIgnoreCase) || !Path.GetFullPath(source).StartsWith(fixture, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Configuration fixture paths must remain inside the test output.");
        File.Copy(source, target, overwrite);
        foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(source)!, "*.json"))
            if (!Path.GetFileName(file).Equals(Path.GetFileName(source), StringComparison.OrdinalIgnoreCase))
                File.Copy(file, Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileName(file)), true);
    }
}
