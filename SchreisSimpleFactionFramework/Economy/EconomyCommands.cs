using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class EconomyService
{
    internal string HistoryReason(EconomyTransaction transaction, EconomyLedger ledger)
    {
        if (transaction.Operation != "faction-dissolved" || ledger.OwnerKind != "player") return transaction.Reason;
        // A recipient may inspect their own credit, not other recipients' shares or the former treasury's coin templates.
        using var record = JsonDocument.Parse(transaction.Reason);
        var catalogue = currency.Snapshot();
        var own = record.RootElement.GetProperty("Allocations").EnumerateArray()
            .Where(a => a.GetProperty("PlayerUid").GetString() == ledger.OwnerId)
            .Select(a =>
            {
                long amount = a.GetProperty("Amount").GetInt64(); string tag = a.GetProperty("Currency").GetString()!;
                return catalogue.Currencies.ContainsKey(tag) ? currency.FormatAmount(tag, amount) : amount + " " + tag + " base units";
            });
        return "Faction dissolution credit: " + string.Join(", ", own) + ". Full distribution details are available to server administrators.";
    }
    internal void StartCommands()
    {
        api.Event.PlayerDisconnect += Disconnected;
    }

    private void Disconnected(IServerPlayer player)
    {
        dissolutionPreviews.Remove(player.PlayerUID);
        taxResolutionPreviews.Remove(player.PlayerUID);
        ForgetCofferPreviews(player.PlayerUID);
        if (cofferSessions.TryGetValue(player.PlayerUID, out var session)) Close(session);
    }
    internal EconomyLedger InspectLedger(Caller caller, string reference)
    {
        var archived = Read().LedgerSnapshot(reference);
        if (archived != null && caller.HasPrivilege(Privilege.controlserver)) return archived;
        return Resolve(caller, reference, EconomyRight.View, false);
    }
    public FactionOperationResult Freeze(Caller caller, string reference, bool value, string reason)
    {
        return Attempt(() =>
        {
            if (!caller.HasPrivilege(Privilege.controlserver) || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw new InvalidOperationException("Administrator privilege and a reason of 1-1000 characters are required.");
            var l = InspectLedger(caller, reference); var next = Data(); var target = next.Ledgers.Single(x => x.Id == l.Id); target.Frozen = value; target.FreezeReason = reason;
            Require(Commit(next, value ? "ledger-frozen" : "ledger-unfrozen", Actor(caller), new[] { l.Id }, reason));
            if (!value && l.OwnerKind is "faction" or "server")
                try { RetryHeldTaxPayments(l.OwnerId); }
                catch (Exception ex) { api.Logger.Warning("[FactionFramework] Held tax payment delivery will retry: " + ex.Message); }
        });
    }
    public FactionOperationResult Adjust(Caller caller, string reference, string tag, string operation, string groupOrEntry, long quantity, string reason)
    {
        return Attempt(() =>
        {
            if (!caller.HasPrivilege(Privilege.controlserver) || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw new InvalidOperationException("Administrator privilege and a reason of 1-1000 characters are required.");
            var l = InspectLedger(caller, reference); if (!l.Frozen || l.Closed || l.Dissolution != null) throw new InvalidOperationException("Freeze an open ledger before applying an explicit correction.");
            var next = Data();
            if (next.ParcelPayments.Any(p => p.LedgerId == l.Id && p.State == "pending")) throw new RecoveryRequiredException("Resolve the reserved parcel payment before adjusting this ledger.");
            TransactionService.RequireSettledInventory(next, l.Id);
            if (quantity < 1 || quantity > CurrencyMath.MaxValue) throw new InvalidOperationException("Invalid adjustment quantity.");
            var target = next.Ledgers.Single(x => x.Id == l.Id);
            if (operation == "add")
            {
                var definition = currency.Snapshot().Currencies.GetValueOrDefault(tag) ?? throw new InvalidOperationException("Unknown currency.");
                var entry = definition.Items.SingleOrDefault(e => e.Id == groupOrEntry && e.BaseUnits > 0) ?? throw new InvalidOperationException("Unknown valued entry."); Add(target, tag, entry, currency.CreateStack(entry), quantity);
            }
            else if (operation == "remove")
            {
                var h = Holdings(target, tag);
                string id = RecordAlias.Resolve(RecordAlias.CoinGroup, groupOrEntry, h.Coins.Select(g => g.Id));
                var coin = h.Coins.SingleOrDefault(g => g.Id == id) ?? throw new InvalidOperationException("Unknown coin-group ID or alias.");
                if (quantity > coin.Quantity) throw new InvalidOperationException("An adjustment cannot create a negative quantity."); coin.Quantity -= quantity; h.Coins.RemoveAll(g => g.Quantity == 0);
            }
            else throw new InvalidOperationException("Use add or remove.");
            Require(Commit(next, "administrator-adjustment", Actor(caller), new[] { l.Id }, reason));
        });
    }
    private void ForgetCofferPreviews(string uid) { cofferPreviews.Remove(uid); }
}
