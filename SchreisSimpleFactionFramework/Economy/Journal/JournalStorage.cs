using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed class JournalRootConflictException(string message) : InvalidOperationException(message);
internal sealed class JournalRecoveryException(string message, Exception? cause = null) : IOException(message, cause);

internal interface IJournalStorage
{
    void EnsureReady();
    byte[]? Read(string key);
    void WriteImmutable(string key, byte[] value);
    // Atomic comparison/publication within this storage owner. Null value is only
    // permitted to undo an unpublished first initialization, not erase saved funds.
    void CompareExchangeRoot(byte[]? expected, byte[]? value);
    void Fault(Exception error);
}
internal interface IJournalNativeData
{
    byte[]? Read(string key);
    void Write(string key, byte[] value);
}
internal sealed class NativeJournalData(ISaveGame save) : IJournalNativeRetirement
{
    public byte[]? Read(string key) => save.GetData(key)?.ToArray();
    public void Write(string key, byte[] value) => save.StoreData(key, value.ToArray());
    public IEnumerable<string> PageKeys()
    {
        Require(save is SaveGame, "Native page retirement is supported only by the verified concrete save implementation.");
        return ((SaveGame)save).ModData.Keys.Where(JournalRetirement.IsPageKey).ToArray();
    }
    public void RemovePage(string key)
    {
        Require(JournalRetirement.IsPageKey(key) && save is SaveGame, "Foreign or unsupported native page removal.");
        ((SaveGame)save).ModData.TryRemove(key, out _);
    }
}

// Compiled but not created by the mod's startup. The normal save callback is the
// only point that changes native ModData, keeping our image frozen off-thread.
internal sealed class WorldSaveJournalStore : IJournalStorage, IDisposable
{
    private static readonly ConditionalWeakTable<object, WeakReference<WorldSaveJournalStore>> Owners = new();
    private static readonly object OwnershipGate = new();
    private readonly object gate = new();
    private readonly ICoreServerAPI api;
    private readonly IJournalNativeData native;
    private readonly object ownerKey;
    private readonly Dictionary<string, byte[]> pending = new(StringComparer.Ordinal);
    private byte[]? root;
    private byte[]? publishedRoot;
    private Exception? failure;
    private bool disposed;
    private JournalRetirementPlan? retirement;
    internal Exception? LastRetirementError { get; private set; }
    internal Exception? Failure { get { lock (gate) return failure; } }
    internal bool HasUnpublishedData { get { lock (gate) return pending.Count > 0 || !Same(root, publishedRoot); } }
    internal bool PublishedThrough(string world, long sequence)
    {
        lock (gate)
        {
            EnsureReady();
            return publishedRoot != null && JournalPersistence.DecodeManifest(world, publishedRoot).LastSequence >= sequence;
        }
    }
    internal WorldSaveJournalStore(ICoreServerAPI api, IJournalNativeData? native = null)
    {
        this.api = api; this.native = native ?? new NativeJournalData(api.WorldManager.SaveGame); ownerKey = api.WorldManager.SaveGame;
        lock (OwnershipGate)
        {
            if (Owners.TryGetValue(ownerKey, out var weak) && weak.TryGetTarget(out var owner) && !owner.disposed)
                throw new InvalidOperationException("A journal store already owns this native world.");
            Owners.Remove(ownerKey); Owners.Add(ownerKey, new(this));
        }
        try
        {
            root = this.native.Read(JournalPersistence.RootKey)?.ToArray(); publishedRoot = root?.ToArray();
            api.Event.GameWorldSave += Flush;
        }
        catch { lock (OwnershipGate) Owners.Remove(ownerKey); throw; }
    }
    public void EnsureReady()
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(WorldSaveJournalStore));
            if (failure != null) throw new JournalRecoveryException("Economy journal persistence requires review; new commits are blocked.", failure);
        }
    }
    public byte[]? Read(string key)
    {
        lock (gate)
        {
            EnsureReady();
            if (key == JournalPersistence.RootKey) return root?.ToArray();
            Require(key.StartsWith(JournalPersistence.Prefix + "page:", StringComparison.Ordinal), "Foreign journal storage key.");
            return pending.TryGetValue(key, out var bytes) ? bytes.ToArray() : native.Read(key);
        }
    }
    public void WriteImmutable(string key, byte[] value)
    {
        lock (gate)
        {
            EnsureReady(); retirement = null; Require(key == JournalPersistence.Prefix + "page:" + JournalPersistence.HashBytes(value), "Invalid content-addressed page.");
            byte[]? existing = Read(key);
            if (existing != null) Require(existing.AsSpan().SequenceEqual(value), "Immutable journal page changed.");
            else pending.Add(key, value.ToArray());
        }
    }
    public void CompareExchangeRoot(byte[]? expected, byte[]? value)
    {
        lock (gate)
        {
            EnsureReady();
            if (!Same(root, expected)) throw new JournalRootConflictException("Journal root changed; reload the stale writer.");
            if (value == null) Require(publishedRoot == null, "A persisted economy cannot be erased.");
            retirement = null;
            root = value?.ToArray();
        }
    }
    public void Fault(Exception error) { lock (gate) failure ??= error; }
    internal void CancelRetirement() { lock (gate) retirement = null; }
    internal JournalRetirementResult PrepareRetirement(string world, JournalArchives? archives, int maxPages = 128, int maxBytes = 8 * 1024 * 1024)
    {
        lock (gate)
        {
            EnsureReady(); Require(root != null && native is IJournalNativeRetirement, "Native retirement capability/root is unavailable.");
            retirement = null; LastRetirementError = null;
            retirement = JournalRetirement.Prepare(world, root, publishedRoot, this, (IJournalNativeRetirement)native, archives, maxPages, maxBytes);
            return new(retirement.Pages.Length, retirement.Pages.Sum(p => (long)p.Bytes));
        }
    }
    internal IReadOnlyDictionary<string, byte[]> CopyPendingForReview()
    {
        lock (gate)
        {
            var copy = pending.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
            if (root != null) copy[JournalPersistence.RootKey] = root.ToArray(); return copy;
        }
    }
    internal void DiscardSupersededBillingCalendar(StoredPage page)
    {
        lock (gate)
        {
            EnsureReady();
            Require(page.Kind == JournalBlockKind.BillingCalendar, "Only superseded billing continuations can be discarded from the buffer.");
            pending.Remove(page.Key);
        }
    }
    internal void Flush()
    {
        lock (gate)
        {
            EnsureReady();
            var cleanup = retirement; retirement = null;
            if (cleanup != null && !cleanup.Matches(root, publishedRoot)) cleanup = null;
            bool attemptedRoot = false;
            try
            {
                Require(Same(native.Read(JournalPersistence.RootKey), publishedRoot), "Native journal root changed outside its owner.");
                foreach (var pair in pending)
                {
                    byte[]? existing = native.Read(pair.Key);
                    if (existing == null) native.Write(pair.Key, pair.Value);
                    else Require(existing.AsSpan().SequenceEqual(pair.Value), "Native immutable page changed.");
                }
                if (!Same(root, publishedRoot) && root != null) { attemptedRoot = true; native.Write(JournalPersistence.RootKey, root); }
                Require(Same(native.Read(JournalPersistence.RootKey), root), "Published native root did not verify.");
            }
            catch (Exception error)
            {
                failure = error;
                try
                {
                    if (attemptedRoot && publishedRoot != null)
                    {
                        byte[]? observed = native.Read(JournalPersistence.RootKey);
                        Require(Same(observed, publishedRoot) || Same(observed, root), "Native root has an unknown outcome; no overwrite was attempted.");
                        if (!Same(observed, publishedRoot)) native.Write(JournalPersistence.RootKey, publishedRoot);
                        Require(Same(native.Read(JournalPersistence.RootKey), publishedRoot), "Native root restoration did not verify.");
                    }
                }
                catch (Exception restoration) { failure = new AggregateException(error, restoration); }
                api.Logger.Error("[FactionFramework] Journal save requires review. Buffered evidence retained: " + failure);
                throw new JournalRecoveryException("Native journal publication requires review.", failure);
            }
            publishedRoot = root?.ToArray(); pending.Clear();
            // Only unreachable pages are removed, after financial publication succeeds.
            // Cleanup failure cannot make either protected root incomplete, and is not a
            // reason to block payments because an audit file temporarily disappeared.
            if (cleanup != null)
            {
                try
                {
                    new JournalHistory(cleanup.World, this, cleanup.Archives).VerifyReferences(cleanup.ArchiveProofs);
                    foreach (var page in cleanup.Pages)
                    {
                        byte[]? data = native.Read(page.Key); if (data == null) continue;
                        Require(data.Length == page.Bytes && JournalPersistence.HashBytes(data) == page.Hash, "Retirement candidate changed; cleanup stopped.");
                        ((IJournalNativeRetirement)native).RemovePage(page.Key);
                        Require(native.Read(page.Key) == null, "Native page removal did not verify.");
                    }
                }
                catch (Exception error)
                {
                    LastRetirementError = error;
                    api.Logger.Warning("[FactionFramework] Journal cleanup deferred; current funds/roots retained: " + error.Message);
                }
            }
        }
    }
    internal static bool Same(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return; api.Event.GameWorldSave -= Flush; disposed = true;
            lock (OwnershipGate) if (Owners.TryGetValue(ownerKey, out var weak) && weak.TryGetTarget(out var owner) && ReferenceEquals(owner, this)) Owners.Remove(ownerKey);
        }
    }
}
