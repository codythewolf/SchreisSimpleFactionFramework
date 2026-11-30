using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Vintagestory.API.Server;

namespace EconomyJournalPrototype;

// Experimental types are compiled only into the prototype test assembly.
internal sealed record Coin(string Entry, string Attributes, long UnitValue, long Quantity)
{
    internal string Identity => Encoding.Hash(new { Entry, Attributes, UnitValue });
}

internal sealed record Account(string Id, long Version, ImmutableSortedDictionary<string, Coin> Coins)
{
    internal long Value => Coins.Values.Aggregate(0L, (sum, coin) => checked(sum + checked(coin.UnitValue * coin.Quantity)));
    internal static Account Create(string id, params Coin[] coins)
        => new(id, 0, coins.ToImmutableSortedDictionary(c => c.Identity, c => c, StringComparer.Ordinal));
}

internal sealed record Payment(string Id, string Actor, string From, string To, string Currency, long Amount);
internal sealed record Receipt(string Id, string RequestHash, long Sequence);
internal sealed record Change(string Id, long BeforeVersion, string BeforeHash, Account After);
internal sealed record Movement(long Sequence, Payment Request, Change[] Changes);
internal sealed record Page(string Key, string Hash, int Count);
internal sealed record Segment(Page Page, long First, long Last);
internal sealed record Control(int Schema, string World, string Currency, long CheckpointSequence,
    int AccountCount, int ReceiptCount, Page[] Accounts, Page[] Receipts, Segment[] Segments,
    Movement[] Tail, long Sequence);

internal sealed record State(ImmutableDictionary<string, Account> Accounts,
    ImmutableDictionary<string, Receipt> Receipts, long Sequence);

internal sealed record Limits(int TailEntries = 128, int TailBytes = 256 * 1024,
    int PageBytes = 256 * 1024, int RootBytes = 512 * 1024, int Segments = 128)
{
    internal void Validate()
    {
        if (TailEntries < 1 || TailBytes < 512 || PageBytes < 512 || RootBytes < TailBytes || Segments < 1)
            throw new ArgumentException("Invalid prototype storage bounds.");
    }
}

internal static class Encoding
{
    internal static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value);
    internal static T Read<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes)
        ?? throw new InvalidDataException("Missing serialized value.");
    internal static string Hash<T>(T value) => HashBytes(Bytes(value));
    internal static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }
}

internal interface IStore
{
    byte[]? Read(string key);
    void Write(string key, byte[] bytes);
}

// Own every byte array: neither native ModData nor callers can mutate our before-image.
internal sealed class NativeStore(ISaveGame save) : IStore
{
    public byte[]? Read(string key) => save.GetData(key)?.ToArray();
    public void Write(string key, byte[] bytes) => save.StoreData(key, bytes.ToArray());
}

// Native 1.22.7 autosave serializes live ModData off-thread. Do not publish new
// page/root keys while that serializer is enumerating it. Logical commits remain
// private until the ordinary GameWorldSave callback, before serialization starts.
// Standard native saves guard against overlapping save passes. This is not fsync.
internal sealed class SaveBufferedStore : IStore, IDisposable
{
    private readonly object gate = new();
    private readonly IStore native;
    private readonly ICoreServerAPI? api;
    private readonly Dictionary<string, byte[]> pending = new(StringComparer.Ordinal);
    private bool uncertain;
    internal SaveBufferedStore(IStore native) { this.native = native; }
    internal SaveBufferedStore(ICoreServerAPI api, IStore? backing = null) : this(backing ?? new NativeStore(api.WorldManager.SaveGame))
    { this.api = api; api.Event.GameWorldSave += Flush; }
    public byte[]? Read(string key)
    {
        lock (gate) { Ready(); return pending.TryGetValue(key, out var bytes) ? bytes.ToArray() : native.Read(key); }
    }
    public void Write(string key, byte[] bytes)
    {
        lock (gate)
        {
            Ready();
            if (!key.StartsWith("ssff:journal-prototype:", StringComparison.Ordinal))
                throw new ArgumentException("Only isolated prototype keys may be buffered.");
            pending[key] = bytes.ToArray();
        }
    }
    internal void Flush()
    {
        lock (gate)
        {
            Ready();
            var roots = pending.Where(p => p.Key.EndsWith(":root", StringComparison.Ordinal)).ToArray();
            var previous = roots.ToDictionary(p => p.Key, p => native.Read(p.Key), StringComparer.Ordinal);
            try
            {
                foreach (var pair in pending.Where(p => !p.Key.EndsWith(":root", StringComparison.Ordinal)))
                    native.Write(pair.Key, pair.Value);
                foreach (var pair in roots) native.Write(pair.Key, pair.Value);
            }
            catch (Exception failure)
            {
                // Keep the accepted logical journal buffered for diagnosis. An uncertain
                // world-save publication blocks the prototype until explicitly reopened.
                uncertain = true;
                try
                {
                    foreach (var pair in previous)
                        if (pair.Value != null)
                        {
                            native.Write(pair.Key, pair.Value);
                            Encoding.Require(native.Read(pair.Key)?.AsSpan().SequenceEqual(pair.Value) == true,
                                "Native save root restoration did not verify.");
                        }
                }
                catch (Exception restoration)
                { throw new RecoveryException("Native save publication and restoration require review.", new AggregateException(failure, restoration)); }
                throw new RecoveryException("Native save publication failed; buffered economy requires review.", failure);
            }
            pending.Clear();
        }
    }
    private void Ready() { if (uncertain) throw new RecoveryException("Native save buffer is blocked after a publication failure."); }
    public void Dispose() { if (api != null) api.Event.GameWorldSave -= Flush; }
}

internal sealed class RecoveryException(string message, Exception? cause = null) : IOException(message, cause);
