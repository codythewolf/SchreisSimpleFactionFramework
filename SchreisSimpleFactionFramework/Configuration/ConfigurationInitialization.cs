using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Vintagestory.API.Server;

namespace FactionFramework;

/// <summary>Creates missing defaults conservatively and publishes explicit configuration edits as complete files.</summary>
internal static class ConfigurationInitialization
{
    internal static FactionOperationResult Initialize(ICoreServerAPI api)
    {
        var errors = new List<string>();
        foreach (string name in ConfigurationDefaults.Files)
            try { EnsureFile(api, name); }
            catch (Exception ex) { errors.Add(name + ": " + ex.Message); }
        return errors.Count == 0 ? FactionOperationResult.Success("Server configuration initialization completed.")
            : FactionOperationResult.Error("Some configuration requires restoration; existing files and world data were preserved.\n" + string.Join("\n", errors));
    }

    internal static T Read<T>(ICoreServerAPI api, string name, bool allowInitialize = false) where T : class
    {
        string path = ConfigPath(api, name);
        if (!File.Exists(path))
        {
            if (!allowInitialize) throw new InvalidOperationException("Missing " + name + "; active settings were retained. Restore the configuration file.");
            EnsureFile(api, name);
        }
        return api.LoadModConfig<T>(name) ?? throw new InvalidOperationException("Existing " + name + " does not contain a configuration object. It was preserved; correct or restore the file.");
    }

    internal static string ConfigPath(ICoreServerAPI api, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name)
            throw new InvalidOperationException("Configuration name must be a filename within ModConfig.");
        return Path.Combine(api.GetOrCreateDataPath("ModConfig"), name);
    }

    internal static void EnsureFile(ICoreServerAPI api, string name)
    {
        string path = ConfigPath(api, name);
        if (File.Exists(path)) return;
        // Bytes count as evidence even if corrupt. Never interpret a failed parse as a new world.
        if (api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey) != null || api.WorldManager.SaveGame.GetData(ParcelService.DataKey) != null
            || api.WorldManager.SaveGame.GetData(EconomyJournal.JournalPersistence.RootKey) != null
            || RetainedEvidence(api))
            throw new InvalidOperationException("Missing " + name + " while mod world/recovery data exists. Restore a matching configuration backup; defaults were not generated.");
        var value = ConfigurationDefaults.Create(name); ConfigurationDefaults.Validate(value);
        string json = ConfigurationDefaults.ReadJson(name);
        if (WriteNew(path, Encoding.UTF8.GetBytes(json)))
            api.Logger.Notification("[FactionFramework] Initialized missing configuration: " + name);
    }

    private static bool RetainedEvidence(ICoreServerAPI api)
    {
        // These files may belong to an unloaded world using the same server-wide configuration.
        foreach (var entry in new[] { (Directory: "FactionFrameworkCurrency", Pattern: "*.json"), (Directory: "FactionFrameworkAudit", Pattern: "audit-*.jsonl"),
            (Directory: "FactionFrameworkEconomyArchives", Pattern: "*.json"),
            (Directory: "FactionFrameworkJournalArchives", Pattern: "*.json"),
            (Directory: "FactionFrameworkJournalInventory", Pattern: "*.json"),
            (Directory: "FactionFrameworkJournalCatalogue", Pattern: "*.json") })
            if (Directory.EnumerateFiles(api.GetOrCreateDataPath(entry.Directory), entry.Pattern, SearchOption.AllDirectories).Any()) return true;
        return false;
    }

    internal static void Store<T>(ICoreServerAPI api, T value, string name)
    {
        // Serialize before opening anything. Publish from the same directory so readers cannot see a partial JSON file.
        string path = ConfigPath(api, name);
        byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, Formatting.Indented));
        WriteFile(path, bytes, overwrite: true);
    }

    internal static bool WriteNew(string path, byte[] bytes) => WriteFile(path, bytes, overwrite: false);
    internal static void Replace(string path, byte[] bytes) => WriteFile(path, bytes, overwrite: true);

    private static bool WriteFile(string path, byte[] bytes, bool overwrite)
    {
        string target = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(bytes); output.Flush(true); }
            try { File.Move(temporary, target, overwrite); return true; }
            catch (IOException) when (!overwrite && File.Exists(target)) { return false; /* A concurrently created operator file wins. */ }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
