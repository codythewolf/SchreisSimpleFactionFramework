using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class CurrencyTransaction
{
    public string Id { get; set; } = "";
    public long Sequence { get; set; }
    public string Kind { get; set; } = "";
    public string ActionId { get; set; } = "";
    public string PayerUid { get; set; } = "";
    public string? RecipientUid { get; set; }
    public CurrencyCost? Cost { get; set; }
    public string CatalogueSnapshot { get; set; } = "";
    public string State { get; set; } = "prepared";
    public string CreatedUtc { get; set; } = "";
    public string Message { get; set; } = "";
    public Dictionary<string, long> PreviousReceipts { get; set; } = new();
    public List<CurrencySlotRecord> Slots { get; set; } = new();
}

// A write-ahead sidecar is scoped to the savegame identifier, not shared between worlds.
// Receipts live in the player's persistent entity attributes alongside inventory state.
// Recovery only patches an exact known snapshot; ambiguous state is never overwritten.
public sealed class CurrencyJournal
{
    public const string ReceiptKey = "factionframeworkCurrencySequence";
    private readonly ICoreServerAPI api;
    private readonly FactionService factions;
    private readonly System.Func<string> catalogueSnapshot;
    private readonly List<CurrencyTransaction> transactions = new();
    private readonly HashSet<string> readyPlayers = new();
    private readonly HashSet<string> busyPlayers = new();
    private string? directory;
    private string? loadError;
    public CurrencyJournal(ICoreServerAPI api, FactionService factions, System.Func<string> catalogueSnapshot)
    { this.api = api; this.factions = factions; this.catalogueSnapshot = catalogueSnapshot; }
    public IReadOnlyList<CurrencyTransaction> Transactions => transactions.AsReadOnly();

    public void Load()
    {
        transactions.Clear(); readyPlayers.Clear(); loadError = null;
        try
        {
            string worldId = api.WorldManager.SaveGame.SavegameIdentifier;
            if (string.IsNullOrWhiteSpace(worldId)) throw new InvalidOperationException("Savegame identity is unavailable.");
            string safeId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(worldId)));
            directory = api.GetOrCreateDataPath("FactionFrameworkCurrency/" + safeId);
            foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
            {
                var record = JsonSerializer.Deserialize<CurrencyTransaction>(File.ReadAllText(file))
                    ?? throw new InvalidOperationException("Empty currency transaction journal.");
                if (!Guid.TryParseExact(record.Id, "N", out _) || record.Sequence < 1
                    || record.State is not ("prepared" or "committed" or "rolledback" or "review")
                    || record.PreviousReceipts == null || record.Slots == null
                    || record.Slots.Any(s => !record.PreviousReceipts.ContainsKey(s.PlayerUid)))
                    throw new InvalidOperationException("Invalid currency transaction journal.");
                transactions.Add(record);
            }
            if (transactions.Select(t => t.Id).Distinct().Count() != transactions.Count
                || transactions.Select(t => t.Sequence).Distinct().Count() != transactions.Count)
                throw new InvalidOperationException("Duplicate currency journal IDs or sequences.");
            transactions.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
        }
        catch (Exception ex) { loadError = ex.Message; api.Logger.Error("[FactionFramework] Currency journal blocked: " + ex); }
    }

    private void Save(CurrencyTransaction transaction)
    {
        if (directory == null || loadError != null) throw new InvalidOperationException(loadError ?? "Currency journal is not loaded.");
        string path = Path.Combine(directory, transaction.Id + ".json");
        string temporary = path + ".tmp";
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(transaction, new JsonSerializerOptions { WriteIndented = true });
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        { stream.Write(bytes); stream.Flush(true); }
        File.Move(temporary, path, true);
    }

    public void OnPlayerNowPlaying(IServerPlayer player)
    {
        readyPlayers.Remove(player.PlayerUID);
        try { EnsureReady(player); }
        catch (Exception ex)
        {
            player.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup,
                "Currency recovery requires administrator review: " + ex.Message, EnumChatType.CommandError);
            api.Logger.Error("[FactionFramework] Currency recovery for " + player.PlayerUID + ": " + ex);
        }
    }

    public void EnsureReady(IPlayer player)
    {
        if (directory == null || loadError != null) throw new InvalidOperationException(loadError ?? "Currency journal is not loaded.");
        if (busyPlayers.Contains(player.PlayerUID)) throw new InvalidOperationException("A payment for this player is already running.");
        if (transactions.Any(t => t.State == "review" && t.PreviousReceipts.ContainsKey(player.PlayerUID)))
            throw new InvalidOperationException("A currency transaction for this player requires administrator review.");
        if (readyPlayers.Contains(player.PlayerUID)) return;
        foreach (var transaction in transactions.Where(t => t.PreviousReceipts.ContainsKey(player.PlayerUID)))
        {
            if (transaction.State == "review") throw new InvalidOperationException("Transaction " + transaction.Id + " needs review.");
            if (transaction.State == "prepared")
            {
                if (transaction.Kind == "founding")
                {
                    if (!factions.IsLoaded) throw new InvalidOperationException("Faction records are unavailable for recovery.");
                    transaction.State = factions.HasCompletedFoundingTransaction(transaction.ActionId) ? "committed" : "rolledback";
                }
                else transaction.State = "rolledback";
                // For a two-party payment, journal the commit decision BEFORE either inventory changes.
                Save(transaction);
            }
            if (transaction.Kind == "founding" && transaction.State == "committed"
                && !factions.HasCompletedFoundingTransaction(transaction.ActionId))
            {
                transaction.State = "review";
                transaction.Message = "Founding journal and saved faction action disagree. Review world and player backups together.";
                Save(transaction);
                throw new InvalidOperationException(transaction.Message + " Transaction: " + transaction.Id);
            }
            long receipt = player.Entity.Attributes.GetLong(ReceiptKey);
            bool commit = transaction.State == "committed";
            if (receipt >= transaction.Sequence) continue;
            var slots = transaction.Slots.Where(s => s.PlayerUid == player.PlayerUID).ToArray();
            var resolved = slots.Select(s => (Record: s, Slot: FindSlot(player, s))).ToArray();
            // A receipt absent from a saved entity can only be replayed over its exact pre-image.
            if (resolved.Any(s => CurrencyInventoryPlan.Encode(s.Slot.Itemstack) != s.Record.Before
                && CurrencyInventoryPlan.Encode(s.Slot.Itemstack) != s.Record.After))
            {
                transaction.State = "review"; transaction.Message = "Inventory differs from recovery snapshot for " + player.PlayerUID;
                Save(transaction);
                throw new InvalidOperationException(transaction.Message + ". Transaction: " + transaction.Id);
            }
            // Resolve every stack first, so a missing item cannot cause partial recovery.
            var targets = resolved.Select(s => CurrencyInventoryPlan.Decode(commit ? s.Record.After : s.Record.Before, api.World)).ToArray();
            for (int i = 0; i < resolved.Length; i++) resolved[i].Slot.Itemstack = targets[i];
            player.Entity.Attributes.SetLong(ReceiptKey, transaction.Sequence);
            foreach (var slot in resolved) slot.Slot.MarkDirty();
        }
        readyPlayers.Add(player.PlayerUID);
    }
    private static ItemSlot FindSlot(IPlayer player, CurrencySlotRecord record)
    {
        var inventory = player.InventoryManager.GetOwnInventory(record.Inventory);
        if (inventory == null || record.Index < 0 || record.Index >= inventory.Count || inventory[record.Index] is ItemSlotBackpack)
            throw new InvalidOperationException("Recovery inventory layout changed.");
        return inventory[record.Index] ?? throw new InvalidOperationException("Recovery slot is unavailable.");
    }

    public FactionOperationResult Execute(string id, string kind, string actionId, IPlayer payer, IPlayer? recipient,
        CurrencyCost? cost, CurrencyInventoryPlan inventory, Func<FactionOperationResult> action)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return FactionOperationResult.Error("Invalid transaction ID.");
        var existing = transactions.Find(t => t.Id == id);
        if (existing != null) return FactionOperationResult.Error($"Transaction {id} already exists ({existing.State}); it was not repeated.");
        var participants = recipient == null ? new[] { payer } : new[] { payer, recipient };
        CurrencyTransaction? record = null;
        bool applied = false;
        bool actionSucceeded = false;
        try
        {
            foreach (var p in participants) EnsureReady(p);
            inventory.ValidateUnchanged();
            record = new CurrencyTransaction { Id = id, Kind = kind, ActionId = actionId, PayerUid = payer.PlayerUID,
                RecipientUid = recipient?.PlayerUID, Cost = cost, CatalogueSnapshot = catalogueSnapshot(), Sequence = checked(Math.Max(transactions.Count == 0 ? 0 : transactions.Max(t => t.Sequence),
                    participants.Max(p => p.Entity.Attributes.GetLong(ReceiptKey))) + 1),
                CreatedUtc = DateTimeOffset.UtcNow.ToString("O"), Slots = inventory.Records(),
                PreviousReceipts = participants.ToDictionary(p => p.PlayerUID, p => p.Entity.Attributes.GetLong(ReceiptKey)) };
            transactions.Add(record); Save(record);
            foreach (var p in participants) busyPlayers.Add(p.PlayerUID);
            // Payment has no external action: its durable commit decision precedes inventory writes.
            if (kind == "payment") { record.State = "committed"; Save(record); }
            applied = true; inventory.Apply();
            var result = action();
            if (!result.Succeeded) throw new InvalidOperationException(result.Message);
            actionSucceeded = true;
            record.State = "committed"; record.Message = result.Message; Save(record);
            foreach (var p in participants) p.Entity.Attributes.SetLong(ReceiptKey, record.Sequence);
            inventory.Notify(api);
            return result;
        }
        catch (Exception ex)
        {
            if (actionSucceeded)
            {
                // The action may already be stored. Never refund independently of it.
                if (record != null) record.State = "review";
                loadError = "A completed action could not be finalized in the currency journal. Restart and inspect transaction " + id;
                api.Logger.Error("[FactionFramework] " + loadError + ": " + ex);
                foreach (var p in participants) p.Entity.Attributes.SetLong(ReceiptKey, record!.Sequence);
                inventory.Notify(api);
                return FactionOperationResult.Success("Action completed. " + loadError);
            }
            if (applied) { inventory.Restore(); inventory.Notify(api); }
            if (record != null)
            {
                record.State = "rolledback"; record.Message = ex.Message;
                try { Save(record); foreach (var p in participants) p.Entity.Attributes.SetLong(ReceiptKey, record.Sequence); }
                catch (Exception failure) { loadError = "Currency rollback journal failed; payments blocked."; api.Logger.Error("[FactionFramework] " + failure); }
            }
            return FactionOperationResult.Error("Payment/action cancelled: " + ex.Message);
        }
        finally { foreach (var p in participants) busyPlayers.Remove(p.PlayerUID); }
    }
}
