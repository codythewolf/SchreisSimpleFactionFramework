using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal enum JournalInventoryStage { Prepared, Applied, Restored, Review }
internal enum JournalInventoryDecision { Unresolved, Completed, Cancelled }
internal sealed record JournalInventoryInput(string Player, string Currency, long Amount, EvidenceKind Kind, string SlotsHash)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DebitId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? BillingBasis { get; init; }
}
internal sealed record JournalInventorySlot(string Inventory, int Index, string? Before, string? After);
internal sealed record JournalInventoryOperation(int Schema, string World, JournalRequest Request, JournalInventoryInput Input,
    string CatalogueHash, ImmutableArray<JournalInventorySlot> Slots)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JournalCrashInventoryFence? CrashFence { get; init; }
}
internal sealed record JournalCrashInventoryFence(string SavedRootHash, long AcceptedSequence);
internal sealed record JournalSavedRoot(string Hash, long Sequence);
internal sealed record JournalInventoryRecord(JournalInventoryOperation Operation, string Hash, JournalInventoryStage Stage, string? Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool UnpublishedRollback { get; init; }
}

// Evidence storage only. The transaction journal decides whether an operation is
// committed/cancelled; these files cannot create a charge or credit a ledger.
internal interface IJournalInventoryFiles
{
    IEnumerable<string> Ids();
    byte[] Read(string id);
    void Write(string id, byte[]? expected, byte[] bytes);
}
internal sealed class JournalInventoryFiles : IJournalInventoryFiles
{
    private readonly string directory;
    internal JournalInventoryFiles(string directory) { this.directory = Path.GetFullPath(directory); }
    internal static JournalInventoryFiles ForWorld(ICoreServerAPI api) => new(api.GetOrCreateDataPath(
        "FactionFrameworkJournalInventory/" + JournalPersistence.Hash(api.WorldManager.SaveGame.SavegameIdentifier)));
    internal static JournalInventoryFiles ForWallets(ICoreServerAPI api) => new(api.GetOrCreateDataPath(
        "FactionFrameworkJournalInventory/" + JournalPersistence.Hash(api.WorldManager.SaveGame.SavegameIdentifier) + "/wallets"));
    private string PathFor(string id) { Id(id); return Path.Combine(directory, id + ".json"); }
    public IEnumerable<string> Ids()
    {
        Directory.CreateDirectory(directory);
        // A leftover temporary file is retained as evidence, never silently deleted.
        Require(!Directory.EnumerateFiles(directory, "*.tmp").Any(), "Unfinished inventory evidence publication requires review.");
        return Directory.EnumerateFiles(directory, "*.json").Select(p => Path.GetFileNameWithoutExtension(p)!).ToArray();
    }
    public byte[] Read(string id)
    {
        using var stream = new FileStream(PathFor(id), FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(stream.Length is > 0 and <= JournalInventoryCodec.MaxBytes, "Invalid inventory evidence size.");
        var result = new byte[(int)stream.Length]; stream.ReadExactly(result); Require(stream.ReadByte() == -1, "Inventory evidence changed during read."); return result;
    }
    public void Write(string id, byte[]? expected, byte[] bytes)
    {
        Require(bytes.Length is > 0 and <= JournalInventoryCodec.MaxBytes, "Inventory evidence exceeds its safeguard.");
        Directory.CreateDirectory(directory); string path = PathFor(id), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Require(expected == null ? !File.Exists(path) : File.Exists(path) && Read(id).AsSpan().SequenceEqual(expected), "Inventory evidence changed before publication.");
        // No finally-delete: uncertain writes leave their evidence for inspection.
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { stream.Write(bytes); stream.Flush(true); }
        File.Move(temporary, path, overwrite: expected != null);
        Require(Read(id).AsSpan().SequenceEqual(bytes), "Inventory evidence publication could not be verified.");
    }
}
internal static class JournalInventoryCodec
{
    internal const int MaxBytes = 8 * 1024 * 1024;
    internal const int MaxSlots = 512;
    internal static readonly JsonSerializerOptions Options = new() { RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal static string Input(JournalInventoryInput value) => JsonSerializer.Serialize(value, Options);
    internal static byte[] Encode(JournalInventoryRecord value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    internal static JournalInventoryRecord Decode(byte[] bytes)
    {
        Require(bytes.Length is > 0 and <= MaxBytes, "Invalid inventory evidence size.");
        var record = JsonSerializer.Deserialize<JournalInventoryRecord>(bytes, Options) ?? throw new InvalidDataException("Missing inventory evidence.");
        Validate(record); return record;
    }
    internal static void Validate(JournalInventoryRecord record)
    {
        Require(record != null && record.Operation != null && Enum.IsDefined(record.Stage), "Invalid inventory evidence record.");
        var op = record.Operation; Require(op.Schema == 1, "Unsupported inventory evidence schema."); Text(op.World);
        _ = JournalRequests.Fingerprint(op.Request); Hash(op.CatalogueHash); Hash(record.Hash);
        Require(record.Hash == JournalPersistence.Hash(op), "Inventory evidence checksum mismatch.");
        var input = JsonSerializer.Deserialize<JournalInventoryInput>(op.Request.PayloadJson, Options);
        Require(input == op.Input && op.Request.Action == "inventory.prepare", "Inventory intent differs from its accepted request.");
        Text(op.Input.Player); JournalConditionalDebits.InventoryInput(op.Input);
        Hash(op.Input.SlotsHash); Require(op.Input.SlotsHash == JournalPersistence.Hash(op.Slots), "Inventory slot plan differs from the journal's accepted fingerprint.");
        Require(op.Input.Kind is EvidenceKind.InventoryFunding or EvidenceKind.InventoryDelivery, "Unsupported inventory evidence kind.");
        if (op.CrashFence is { } fence)
        {
            Hash(fence.SavedRootHash);
            Require(fence.AcceptedSequence > 0 && op.Input.DebitId == null && op.Input.BillingBasis == null
                && op.Request.Actor == op.Input.Player, "Invalid unpublished inventory recovery evidence.");
        }
        Require(!record.UnpublishedRollback || op.CrashFence != null, "Unpublished rollback is missing its original save boundary.");
        Require(!op.Slots.IsDefaultOrEmpty && op.Slots.Length <= MaxSlots, "Empty or oversized inventory plan.");
        var keys = new HashSet<(string, int)>();
        foreach (var slot in op.Slots)
            Require(slot != null && slot.Inventory is "hotbar" or "backpack" or "mouse" && slot.Index >= 0 && slot.Before != slot.After
                && (slot.Before?.Length ?? 0) <= 1024 * 1024 && (slot.After?.Length ?? 0) <= 1024 * 1024 && keys.Add((slot.Inventory, slot.Index)), "Invalid inventory slot change.");
        if (record.Reason != null) Text(record.Reason);
    }
}
