using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Optional capability. ISaveGame has no public removal method; the installed
// 1.22.7 concrete SaveGame adapter supplies namespace-scoped dictionary removal.
internal interface IJournalNativeRetirement : IJournalNativeData
{
    IEnumerable<string> PageKeys();
    void RemovePage(string key);
}
internal sealed record JournalRetirementResult(int Pages, long Bytes);
internal sealed record RetiredJournalPage(string Key, string Hash, int Bytes);
internal sealed record JournalRetirementPlan(string World, ImmutableArray<byte> Root, ImmutableArray<byte> PreviousRoot,
    ImmutableArray<RetiredJournalPage> Pages, ImmutableArray<StoredPage> ArchiveProofs, JournalArchives? Archives)
{
    internal bool Matches(byte[]? root, byte[]? previous) => root != null && Root.AsSpan().SequenceEqual(root)
        && (PreviousRoot.IsDefault ? previous == null : previous != null && PreviousRoot.AsSpan().SequenceEqual(previous));
}

internal static class JournalRetirement
{
    internal static JournalRetirementPlan Prepare(string world, byte[] root, byte[]? previous, IJournalStorage storage,
        IJournalNativeRetirement native, JournalArchives? archives, int maxPages, int maxBytes)
    {
        Require(maxPages is > 0 and <= 1024 && maxBytes is >= 1024 and <= JournalPersistence.MaxBlockBytes, "Invalid retirement bounds.");
        var keep = new HashSet<string>(StringComparer.Ordinal); var external = new Dictionary<string, StoredPage>(StringComparer.Ordinal);
        Protect(world, root, storage, keep, external);
        if (previous != null && !WorldSaveJournalStore.Same(root, previous)) Protect(world, previous, storage, keep, external);
        var selected = ImmutableArray.CreateBuilder<RetiredJournalPage>(); var proofs = ImmutableArray.CreateBuilder<StoredPage>(); long bytes = 0;
        foreach (string key in native.PageKeys().Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
        {
            if (selected.Count == maxPages) break;
            if (keep.Contains(key) || !IsPageKey(key)) continue;
            byte[]? data = native.Read(key); if (data == null || data.Length > maxBytes - bytes) continue;
            string hash = JournalPersistence.HashBytes(data);
            Require(key == JournalPersistence.Prefix + "page:" + hash, "Unreachable native page changed; cleanup stopped.");
            selected.Add(new(key, hash, data.Length)); bytes += data.Length;
            if (external.TryGetValue(key, out var proof)) proofs.Add(proof);
        }
        // Verify replacement archive copies before even queueing a deletion.
        new JournalHistory(world, storage, archives).VerifyReferences(proofs);
        return new(world, root.ToImmutableArray(), previous == null ? default : previous.ToImmutableArray(), selected.ToImmutable(), proofs.ToImmutable(), archives);
    }
    private static void Protect(string world, byte[] root, IJournalStorage storage, ISet<string> keep, IDictionary<string, StoredPage> external)
    {
        var manifest = JournalPersistence.DecodeManifest(world, root); var reader = new JournalHistory(world, storage, null);
        if (manifest.BillingCalendar is { } billing)
        {
            _ = JournalPersistence.ReadBillingCalendar(world, billing, storage.Read(billing.Key));
            keep.Add(billing.Key);
        }
        foreach (var page in manifest.CheckpointPages.Concat(manifest.JournalPages).Concat(reader.References(manifest.HistoryHead, keep)))
        {
            if (page.Archive != null) { external[page.Key] = page; continue; }
            keep.Add(page.Key); byte[]? data = storage.Read(page.Key);
            Require(data != null && data.Length == page.Bytes && JournalPersistence.HashBytes(data) == page.Hash,
                "Required native page is unavailable; cleanup stopped without deleting anything.");
        }
    }
    internal static bool IsPageKey(string key)
    {
        string prefix = JournalPersistence.Prefix + "page:";
        return key.StartsWith(prefix, StringComparison.Ordinal) && key.Length == prefix.Length + 64
            && key.AsSpan(prefix.Length).ToArray().All(char.IsAsciiHexDigit);
    }
}
