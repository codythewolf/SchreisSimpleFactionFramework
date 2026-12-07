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
    public string? ReferenceId { get; set; }
    public CurrencyCredit? CreditPlan { get; set; }
    public string PayerUid { get; set; } = "";
    public string? RecipientUid { get; set; }
    public string? PaymentLedgerId { get; set; }
    public CurrencyCost? Cost { get; set; }
    public List<CurrencyCost>? Costs { get; set; }
    public string CatalogueSnapshot { get; set; } = "";
    public string State { get; set; } = "prepared";
    public string CreatedUtc { get; set; } = "";
    public bool EvidenceOnly { get; set; }
    public string Message { get; set; } = "";
    public Dictionary<string, long> PreviousReceipts { get; set; } = new();
    public List<CurrencySlotRecord> Slots { get; set; } = new();
}

// A write-ahead sidecar is scoped to the savegame identifier, not shared between worlds.
// Receipts live in the player's persistent entity attributes alongside inventory state.
// Recovery only patches an exact known snapshot; ambiguous state is never overwritten.
public sealed class CurrencyJournal
{
    private static readonly JsonSerializerOptions ReadableJson = new() { WriteIndented = true };
    public const string ReceiptKey = "factionframeworkCurrencySequence";
    internal System.Func<CurrencyTransaction, bool>? InfluenceActionCommitted { get; set; }
    internal System.Func<string, bool>? ParcelActionCommitted { get; set; }
    internal System.Func<string, bool>? EconomyActionCommitted { get; set; }
    internal System.Func<CurrencyTransaction, bool>? WalletActionCommitted { get; set; }
    internal System.Action<string>? RequireWalletReceipts { get; set; }
    internal System.Func<CurrencyTransaction, bool>? TaxInventoryActionCommitted { get; set; }
    internal System.Func<string, string?, bool>? SaleActionCommitted { get; set; }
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
    public bool IsAvailable => directory != null && loadError == null;

    private static bool IsParcelAction(string kind) => kind is "parcelpurchase" or "wilderness" or "expansion" or "parcelsale";
    private static bool HasWorldOutcome(string kind) => kind is "founding" or "economy" or "influence" || IsParcelAction(kind);
    private bool Completed(string kind,string id,string? reference) => kind == "economy" ? (EconomyActionCommitted ?? throw new InvalidOperationException("Economy recovery unavailable."))(id) : kind == "founding" ? factions.HasCompletedFoundingTransaction(id) : kind == "parcelsale"
        ? (SaleActionCommitted ?? throw new InvalidOperationException("Parcel sale recovery unavailable."))(id,reference)
        : (ParcelActionCommitted??throw new InvalidOperationException("Parcel recovery unavailable."))(id);
    private bool Completed(CurrencyTransaction transaction)
    {
        try
        {
            if (transaction.Kind == "influence")
                return (InfluenceActionCommitted ?? throw new InvalidOperationException("SoI recovery unavailable."))(transaction);
            if (transaction.EvidenceOnly && transaction.Kind == "economy" && transaction.RecipientUid != null)
                return (WalletActionCommitted ?? throw new InvalidOperationException("Carried payment recovery unavailable."))(transaction);
            if (transaction.EvidenceOnly && transaction.Kind == "economy" && transaction.ActionId != transaction.Id)
                return (TaxInventoryActionCommitted ?? throw new InvalidOperationException("Tax inventory recovery unavailable."))(transaction);
            return Completed(transaction.Kind, transaction.ActionId, transaction.ReferenceId);
        }
        catch(Exception ex) when(HasWorldOutcome(transaction.Kind))
        {
            transaction.State="review";transaction.Message="Financial world evidence unavailable or inconsistent: "+ex.Message;
            try { Save(transaction); }
            catch (Exception journalError) { loadError = "Recovery decision could not be journaled; payments blocked. " + journalError.Message; }
            throw new RecoveryRequiredException(transaction.Message,ex);
        }
    }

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
                    || record.EvidenceOnly && (!HasWorldOutcome(record.Kind)
                        || record.ActionId != record.Id && !(record.Kind == "economy" && record.ActionId == record.ReferenceId
                            && Guid.TryParseExact(record.ActionId, "N", out _) && record.Cost != null))
                    || record.PreviousReceipts == null || record.Slots == null
                    || record.PaymentLedgerId != null && (!Guid.TryParseExact(record.PaymentLedgerId,"N",out _) || !(IsParcelAction(record.Kind) || record.Kind == "influence") || record.Kind != "influence" && record.Cost == null)
                    || record.Slots.Any(s => !record.PreviousReceipts.ContainsKey(s.PlayerUid))
                    || record.Kind == "creditpayout")
                    throw new InvalidOperationException("Invalid currency transaction journal.");
                if(record.Kind == "influence" && (record.ActionId != record.Id || !Guid.TryParseExact(record.ReferenceId,"N",out _) || record.Cost != null || record.Costs == null
                    || record.Costs.Count > 64 || record.Costs.Any(c => c == null || !CurrencyCatalogue.IsId(c.CurrencyId) || c.BaseUnits < 1 || c.BaseUnits > CurrencyMath.MaxValue)
                    || record.Costs.Select(c => c.CurrencyId).Distinct().Count() != record.Costs.Count)) throw new InvalidOperationException("Invalid SoI payment bundle.");
                if(record.Kind != "influence" && record.Costs != null) throw new InvalidOperationException("Unexpected multi-currency payment bundle.");
                if (record.Kind == "economy" && record.RecipientUid != null
                    && (!record.EvidenceOnly || record.Id != record.ActionId || record.ReferenceId != null
                        || record.PayerUid == record.RecipientUid || record.Cost == null || !CurrencyCatalogue.IsId(record.Cost.CurrencyId)
                        || record.Cost.BaseUnits is < 1 or > CurrencyMath.MaxValue || record.PreviousReceipts.Count != 2
                        || !record.PreviousReceipts.ContainsKey(record.PayerUid) || !record.PreviousReceipts.ContainsKey(record.RecipientUid)
                        || !record.Slots.Any(s => s.PlayerUid == record.PayerUid) || !record.Slots.Any(s => s.PlayerUid == record.RecipientUid)))
                    throw new InvalidOperationException("Invalid carried payment inventory receipt.");
                ValidateSaleReceipt(record);
                transactions.Add(record);
            }
            if (transactions.Select(t => t.Id).Distinct().Count() != transactions.Count
                || transactions.Select(t => t.Sequence).Distinct().Count() != transactions.Count)
                throw new InvalidOperationException("Duplicate currency journal IDs or sequences.");
            transactions.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
        }
        catch (Exception ex) { loadError = ex.Message; api.Logger.Error("[FactionFramework] Currency journal blocked: " + ex); }
    }

    private static void ValidateSaleReceipt(CurrencyTransaction receipt)
    {
        if (receipt.Kind != "parcelsale" && receipt.CreditPlan == null) return;
        var sale = receipt.CreditPlan;
        if (receipt.Kind != "parcelsale" || !receipt.EvidenceOnly || sale == null || receipt.ActionId != receipt.Id
            || receipt.RecipientUid != null || sale.Id != receipt.Id || sale.ParcelId != receipt.ReferenceId
            || sale.BuyerUid != receipt.PayerUid || receipt.Cost?.CurrencyId != sale.CurrencyTag
            || receipt.Cost.BaseUnits != sale.BaseUnits)
            throw new InvalidOperationException("Invalid parcel sale inventory receipt.");
        sale.Validate();
    }

    public void ConfirmWorldCommit(string id)
    {
        if (directory == null || loadError != null) throw new InvalidOperationException(loadError ?? "Currency journal unavailable.");
        var record = transactions.SingleOrDefault(t => t.Id == id) ?? throw new InvalidOperationException("Missing funding journal; administrator review required.");
        if (!HasWorldOutcome(record.Kind) || record.State is "review" or "rolledback" || !Completed(record))
            throw new InvalidOperationException("Funding outcome requires administrator review.");
        if (record.State == "prepared") { record.State = "committed"; Save(record); }
    }

    internal bool HasWorldEvidence(CurrencyTransaction receipt) => Completed(receipt);

    private void Save(CurrencyTransaction transaction)
    {
        if (directory == null || loadError != null) throw new InvalidOperationException(loadError ?? "Currency journal is not loaded.");
        string path = Path.Combine(directory, transaction.Id + ".json");
        string temporary = path + ".tmp";
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(transaction, ReadableJson);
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

    internal FactionOperationResult RecoverEconomy(string id)
    {
        try
        {
            if (!IsAvailable) throw new RecoveryRequiredException("Journal unavailable; inspect storage first.");
            var t = transactions.SingleOrDefault(t => t.Id == id
                && (t.Kind is "economy" or "influence" || t.EvidenceOnly && HasWorldOutcome(t.Kind)))
                ?? throw new InvalidOperationException("Choose a recoverable economy or gameplay transaction.");
            if (t.State != "review") throw new InvalidOperationException("Only review transactions need explicit recovery.");
            bool committed = Completed(t);
            var players = t.PreviousReceipts.Keys.Select(uid => api.Server.Players.FirstOrDefault(p => p.PlayerUID == uid && p.ConnectionState == EnumClientState.Playing)
                ?? throw new InvalidOperationException("All inventory participants must be online for evidence-based recovery.")).ToArray();
            foreach (var p in players)
            {
                long receipt = p.Entity.Attributes.GetLong(ReceiptKey);
                var slots = t.Slots.Where(s => s.PlayerUid == p.PlayerUID).Select(s => (Record: s, Current: CurrencyInventoryPlan.Encode(FindSlot(p, s).Itemstack))).ToArray();
                if (committed && receipt >= t.Sequence) continue;
                if (receipt >= t.Sequence)
                {
                    if (slots.Any(s => s.Current != s.Record.Before)) throw new RecoveryRequiredException("Receipt and inventory cannot establish a safe refund. No snapshot was overwritten.");
                }
                else if (slots.Any(s => s.Current != s.Record.Before && s.Current != s.Record.After)) throw new RecoveryRequiredException("Unknown inventory images; explicit investigation is required.");
            }
            t.State = committed ? "committed" : "rolledback"; t.Message = "Administrator recovery decision established from world marker and known player evidence."; Save(t);
            foreach (var p in players) { readyPlayers.Remove(p.PlayerUID); EnsureReady(p); }
            return FactionOperationResult.Success("Known economy outcome recovered. Transaction: " + t.Id);
        }
        catch (Exception ex) { return FactionOperationResult.RecoveryRequired(ex.Message); }
    }

    public void EnsureReady(IPlayer player)
    {
        if (directory == null || loadError != null) throw new InvalidOperationException(loadError ?? "Currency journal is not loaded.");
        if (busyPlayers.Contains(player.PlayerUID)) throw new InvalidOperationException("A payment for this player is already running.");
        if (transactions.Any(t => t.State == "review" && t.PreviousReceipts.ContainsKey(player.PlayerUID)))
            throw new InvalidOperationException("A currency transaction for this player requires administrator review.");
        if (readyPlayers.Contains(player.PlayerUID)) return;
        RequireWalletReceipts?.Invoke(player.PlayerUID);
        foreach (var transaction in transactions.Where(t => t.PreviousReceipts.ContainsKey(player.PlayerUID)))
        {
            if (transaction.State == "review") throw new InvalidOperationException("Transaction " + transaction.Id + " needs review.");
            if (transaction.State == "prepared")
            {
                if (HasWorldOutcome(transaction.Kind))
                {
                    bool completed = Completed(transaction);
                    if (!completed && player.Entity.Attributes.GetLong(ReceiptKey) >= transaction.Sequence)
                    {
                        transaction.State = "review";
                        transaction.Message = "Player receipt indicates completion but world action evidence is absent. Review world and player backups together.";
                        Save(transaction); throw new InvalidOperationException(transaction.Message + " Transaction: " + transaction.Id);
                    }
                    transaction.State = completed ? "committed" : "rolledback";
                }
                else transaction.State = "rolledback";
                Save(transaction);
            }
            if (HasWorldOutcome(transaction.Kind) && transaction.State == "committed"
                && !Completed(transaction))
            {
                transaction.State = "review"; transaction.Message = "Financial journal and saved world action disagree. Review world and player backups together.";
                Save(transaction); throw new InvalidOperationException(transaction.Message + " Transaction: " + transaction.Id);
            }
            if (transaction.Kind is "founding" or "economy" or "parcelsale" or "influence" && transaction.State == "rolledback" && Completed(transaction))
            {
                transaction.State="review"; transaction.Message="Rolled-back financial journal has committed world evidence. Review backups together."; Save(transaction);
                throw new InvalidOperationException(transaction.Message);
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

    private FactionOperationResult RequireReview(CurrencyTransaction? record, string message)
    {
        if (record != null)
        {
            record.State = "review"; record.Message = message;
            try { Save(record); }
            catch (Exception error) { loadError = "Recovery record could not be saved; payments blocked. " + error.Message; }
        }
        else loadError = message;
        return FactionOperationResult.RecoveryRequired(message + (record == null ? "" : " Transaction: " + record.Id));
    }

    // Promotion/document operations have no monetary journal, but an uncertain inventory must still block replay/spending.
    internal FactionOperationResult RecordInventoryReview(IPlayer player, CurrencyInventoryPlan plan, string message)
    {
        try
        {
            var record = new CurrencyTransaction { Id = Guid.NewGuid().ToString("N"), Kind = "inventoryreview", PayerUid = player.PlayerUID,
                Sequence = checked(Math.Max(transactions.Count == 0 ? 0 : transactions.Max(t => t.Sequence), player.Entity.Attributes.GetLong(ReceiptKey)) + 1),
                CatalogueSnapshot = catalogueSnapshot(), CreatedUtc = DateTimeOffset.UtcNow.ToString("O"), Slots = plan.Records(),
                PreviousReceipts = new() { [player.PlayerUID] = player.Entity.Attributes.GetLong(ReceiptKey) } };
            transactions.Add(record);
            RequireReview(record, message);
            api.Logger.Error("[FactionFramework] Inventory review " + record.Id + ": " + message);
            return FactionOperationResult.RecoveryRequired("Inventory outcome requires administrator review. Transaction: " + record.Id);
        }
        catch (Exception error)
        {
            loadError = "Inventory recovery evidence could not be recorded; payments blocked. " + error.Message;
            return FactionOperationResult.RecoveryRequired(message + " " + loadError);
        }
    }

    public FactionOperationResult Execute(string id, string kind, string actionId, IPlayer payer, IPlayer? recipient,
        CurrencyCost? cost, CurrencyInventoryPlan inventory, Func<FactionOperationResult> action, string? referenceId = null, CurrencyCredit? creditPlan = null, string? paymentLedgerId = null, IReadOnlyList<CurrencyCost>? costs = null, bool evidenceOnly = false)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return FactionOperationResult.Error("Invalid transaction ID.");
        if (kind == "payment") return FactionOperationResult.Error("Carried payments require the transaction register.");
        if (kind == "creditpayout") return FactionOperationResult.Error("Parcel sale proceeds require the transaction register.");
        if (kind == "influence" ? cost != null || costs == null || costs.Count > 64 || actionId != id || !Guid.TryParseExact(referenceId,"N",out _)
            || costs.Any(c => c == null || !CurrencyCatalogue.IsId(c.CurrencyId) || c.BaseUnits < 1 || c.BaseUnits > CurrencyMath.MaxValue)
            || costs.Select(c => c.CurrencyId).Distinct().Count() != costs.Count || paymentLedgerId != null && (!Guid.TryParseExact(paymentLedgerId,"N",out _) || costs.Count == 0)
            : costs != null)
            return FactionOperationResult.Error("Invalid multi-currency operation bundle.");
        var existing = transactions.Find(t => t.Id == id);
        if (existing != null) return FactionOperationResult.Error($"Transaction {id} already exists ({existing.State}); it was not repeated.");
        var participants = recipient == null ? new[] { payer } : new[] { payer, recipient };
        CurrencyTransaction? record = null;
        bool applied = false;
        bool actionSucceeded = false;
        bool actionStarted = false;
        try
        {
            foreach (var p in participants) EnsureReady(p);
            inventory.ValidateUnchanged();
            var prepared = new CurrencyTransaction { Id = id, Kind = kind, ActionId = actionId, ReferenceId = referenceId, PayerUid = payer.PlayerUID,
                EvidenceOnly = evidenceOnly,
                CreditPlan = creditPlan == null ? null : JsonSerializer.Deserialize<CurrencyCredit>(JsonSerializer.Serialize(creditPlan)),
                Costs = costs == null ? null : JsonSerializer.Deserialize<List<CurrencyCost>>(JsonSerializer.Serialize(costs)),
                RecipientUid = recipient?.PlayerUID, PaymentLedgerId = paymentLedgerId, Cost = cost, CatalogueSnapshot = catalogueSnapshot(), Sequence = checked(Math.Max(transactions.Count == 0 ? 0 : transactions.Max(t => t.Sequence),
                    participants.Max(p => p.Entity.Attributes.GetLong(ReceiptKey))) + 1),
                CreatedUtc = DateTimeOffset.UtcNow.ToString("O"), Slots = inventory.Records(),
                PreviousReceipts = participants.ToDictionary(p => p.PlayerUID, p => p.Entity.Attributes.GetLong(ReceiptKey)) };
            ValidateSaleReceipt(prepared);
            record = prepared;
            transactions.Add(record); Save(record);
            foreach (var p in participants) busyPlayers.Add(p.PlayerUID);
            applied = true; inventory.Apply();
            actionStarted = true;
            var result = action();
            if (!result.Succeeded)
            {
                if (result.RequiresRecovery) throw new RecoveryRequiredException(result.Message);
                throw new InvalidOperationException(result.Message);
            }
            actionSucceeded = true;
            record.State = "committed"; record.Message = result.Message; Save(record);
            foreach (var p in participants) p.Entity.Attributes.SetLong(ReceiptKey, record.Sequence);
            inventory.Notify(api);
            return result;
        }
        catch (Exception ex)
        {
            if (HasWorldOutcome(kind) && actionStarted && !actionSucceeded)
            {
                try { actionSucceeded = Completed(record!); }
                catch (Exception uncertain)
                {
                    inventory.Notify(api);
                    return RequireReview(record, "World action outcome requires administrator review. Payment was not independently refunded. " + uncertain.Message);
                }
            }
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
            if (RecoveryRequiredException.Contains(ex))
            { inventory.Notify(api); return RequireReview(record, "Operation outcome requires administrator review; payment was not independently refunded. " + ex.Message); }
            if (applied)
            {
                try { inventory.Restore(); inventory.Notify(api); }
                catch (Exception rollback)
                {
                    inventory.Notify(api);
                    var failure = new OperationRollbackException("Inventory restoration requires administrator review.", ex, rollback);
                    api.Logger.Error("[FactionFramework] " + failure);
                    return RequireReview(record, failure.Message);
                }
            }
            if (record != null)
            {
                record.State = "rolledback"; record.Message = ex.Message;
                try { Save(record); foreach (var p in participants) p.Entity.Attributes.SetLong(ReceiptKey, record.Sequence); }
                catch (Exception failure)
                {
                    loadError = "Currency rollback journal failed; payments blocked."; api.Logger.Error("[FactionFramework] " + failure);
                    return FactionOperationResult.RecoveryRequired(loadError + " Transaction: " + id);
                }
            }
            return FactionOperationResult.Error("Payment/action cancelled: " + ex.Message);
        }
        finally { foreach (var p in participants) busyPlayers.Remove(p.PlayerUID); }
    }
}
