using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Server;

namespace FactionFramework;

internal enum EconomyBackend { Legacy, Journal }

internal static class EconomyStartupSelection
{
    internal const string JournalOwnerKey = JournalPersistence.Prefix + "owner";
    private const EconomyBackend FreshWorldDefault = EconomyBackend.Journal;

    internal static EconomyBackend Read(ICoreServerAPI api, string? setting)
    {
        var save = api.WorldManager.SaveGame;
        var root = save.GetData(JournalPersistence.RootKey);
        var owner = save.GetData(JournalOwnerKey);
        if (owner != null && (owner.Length != 1 || owner[0] != 1))
            throw new RecoveryRequiredException("The economy journal ownership marker is invalid. Restore a matching backup.");

        string world = save.SavegameIdentifier;
        var backend = Select(setting, root != null, root == null && HasJournalEvidence(api, world),
            root == null && HasLegacyEvidence(api, world));
        // Reject a malformed root before opening either backend's domain services.
        if (root != null)
        {
            try { JournalPersistence.DecodeManifest(world, root); }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            { throw new RecoveryRequiredException("The saved economy journal root is damaged. Restore a matching backup. " + error.Message, error); }
        }
        return backend;
    }

    internal static EconomyBackend Select(string? setting, bool journalRoot, bool journalEvidence, bool legacyEvidence)
    {
        EconomyBackend? requested = setting switch
        {
            null or "" => null,
            "legacy" => EconomyBackend.Legacy,
            "journal" => EconomyBackend.Journal,
            _ => throw new InvalidOperationException("Unknown economy backend. Set " + FactionFrameworkModSystem.BackendVariable + " to journal or legacy, or leave it unset.")
        };
        if (journalRoot)
        {
            if (requested == EconomyBackend.Legacy)
                throw new RecoveryRequiredException("This world uses the economy journal. Unset the legacy override or set it to journal.");
            return EconomyBackend.Journal;
        }
        if (journalEvidence)
            throw new RecoveryRequiredException("Economy journal evidence exists but its saved root is missing. Restore the matching world and recovery files.");
        if (legacyEvidence)
        {
            if (requested == EconomyBackend.Journal)
                throw new RecoveryRequiredException("This world has prior legacy data. Use the legacy backend or start a fresh world for the journal.");
            return EconomyBackend.Legacy;
        }
        return requested ?? FreshWorldDefault;
    }

    internal static bool HasJournalEvidence(ICoreServerAPI api, string world)
    {
        var save = api.WorldManager.SaveGame;
        if (save.GetData(JournalOwnerKey) != null || save is SaveGame native
            && native.ModData?.Keys.Any(key => key.StartsWith(JournalPersistence.Prefix, StringComparison.Ordinal)) == true)
            return true;
        string hash = JournalPersistence.Hash(world);
        return HasFiles(api, "FactionFrameworkJournalInventory", hash)
            || HasFiles(api, "FactionFrameworkJournalArchives", hash)
            || Directory.EnumerateFiles(api.GetOrCreateDataPath("FactionFrameworkJournalCatalogue"), "*" + hash + ".*").Any();
    }

    internal static bool HasLegacyEvidence(ICoreServerAPI api, string world)
    {
        var save = api.WorldManager.SaveGame;
        return save.GetData(FactionService.FactionDataKey) != null || save.GetData(ParcelService.DataKey) != null
            || HasFiles(api, "FactionFrameworkCurrency", EconomyArchiveHash.Bytes(Encoding.UTF8.GetBytes(world)))
            || HasFiles(api, "FactionFrameworkEconomyArchives", EconomyArchiveHash.Of(world));
    }

    private static bool HasFiles(ICoreServerAPI api, string directory, string world)
    {
        string path = Path.Combine(api.GetOrCreateDataPath(directory), world);
        return Directory.Exists(path) && Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any();
    }
}
