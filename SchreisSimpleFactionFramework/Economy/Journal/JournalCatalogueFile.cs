using System;
using System.IO;
using System.Text.Json;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// The world owns the accepted catalogue. This marker remembers which exact operator
// file may be updated once that world image is durable.
internal sealed class JournalCatalogueFile(ICoreServerAPI api, string world)
{
    private sealed record Publication(string World, string Source);
    private string FilePath => ConfigurationInitialization.ConfigPath(api, CurrencyService.ConfigName);
    private string MarkerPath => Path.Combine(api.GetOrCreateDataPath("FactionFrameworkJournalCatalogue"), JournalPersistence.Hash(world) + ".json");
    private Publication? Marker()
    {
        var path = MarkerPath;
        if (!File.Exists(path)) return null;
        var marker = JsonSerializer.Deserialize<Publication>(File.ReadAllBytes(path));
        Require(marker != null && marker.World == world, "Invalid catalogue publication marker.");
        Hash(marker.Source);
        return marker;
    }

    internal (CurrencyCatalogue Catalogue, string Hash) Read()
    {
        string path = FilePath;
        var bytes = File.ReadAllBytes(path);
        using var text = new StreamReader(new MemoryStream(bytes));
        var catalogue = Newtonsoft.Json.JsonConvert.DeserializeObject<CurrencyCatalogue>(text.ReadToEnd())
            ?? throw new InvalidOperationException("Currency configuration is empty.");
        return (catalogue, JournalPersistence.HashBytes(bytes));
    }

    internal void VerifySource(string hash)
        => Require(JournalPersistence.HashBytes(File.ReadAllBytes(FilePath)) == hash, "Currency configuration changed on disk. Run /currency reload.");

    internal bool Owns(string hash) => Marker()?.Source == hash;

    internal void Stage(string hash)
    {
        VerifySource(hash);
        if (Owns(hash)) return;
        ConfigurationInitialization.Replace(MarkerPath, JsonSerializer.SerializeToUtf8Bytes(new Publication(world, hash)));
    }

    internal bool Complete(JournalReadView saved)
    {
        var marker = Marker();
        if (marker == null) return false;
        if (!File.Exists(FilePath)) return false;
        if (JournalPersistence.HashBytes(File.ReadAllBytes(FilePath)) != marker.Source)
        {
            File.Delete(MarkerPath); // An external edit takes precedence.
            return false;
        }
        var source = Read();
        var accepted = JsonSerializer.Deserialize<CurrencyCatalogue>(saved.CatalogueJson)!;
        VerifySource(marker.Source);
        if (JournalPersistence.CatalogueHash(JsonSerializer.Serialize(source.Catalogue)) != saved.CatalogueHash)
            ConfigurationInitialization.Store(api, accepted, CurrencyService.ConfigName);
        File.Delete(MarkerPath);
        return true;
    }
}
