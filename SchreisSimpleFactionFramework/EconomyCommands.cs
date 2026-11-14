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
    private string HistoryReason(EconomyTransaction transaction, EconomyLedger ledger)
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
    public void RegisterCommands()
    {
        api.ChatCommands.Create("ledger").WithDescription("Stored currencies, payments, history and faction fund disposal. Quote values containing spaces.")
            .RequiresPrivilege(Privilege.chat).WithArgs(new FactionQuotedOptionsParser("operation"))
            .HandleWith(HandleCommand);
        api.Event.PlayerDisconnect += Disconnected;
    }
    private void Disconnected(IServerPlayer player) { dissolutionPreviews.Remove(player.PlayerUID); taxResolutionPreviews.Remove(player.PlayerUID); ForgetCofferPreviews(player.PlayerUID); cofferSessions.Remove(player.PlayerUID); }
    private TextCommandResult HandleCommand(TextCommandCallingArgs args)
    {
        try
        {
            var p = (string[])args[0]; var caller = args.Caller;
            long Number(int i) => long.TryParse(p[i], NumberStyles.None, CultureInfo.InvariantCulture, out long n) && n > 0 && n <= CurrencyMath.MaxValue ? n : throw new InvalidOperationException("Use a positive whole number within the technical limit.");
            FactionOperationResult result;
            if (p.Length == 0 || p[0] == "help")
            {
                string help = "Use /ledger info <ledger>; deposit <ledger> <currency> [quantity]; withdraw <ledger> <currency> <groupId> <quantity>; pay <sourceLedger> <recipientLedger> <currency> <baseUnits>; history <ledger> [page]; disposal <factionLedger> policy|share|removeshare ...; dissolve <factionLedger> [confirm token].\nLedger references: me, player:<nameOrUid>, faction:<nameOrId>, server, or ledger ID. Quote references containing spaces.";
                if (caller.HasPrivilege(Privilege.controlserver)) help += "\nAdministrator tools: freeze <ledger> true|false <reason>; adjust <ledger> <currency> add|remove <catalogueId|groupId> <quantity> <reason>; transaction <id>; export <id>; recover <id> <reason>; reload; reconcilecatalogue; reconcilepayments.";
                help += "\nInventory tax refunds: /ledger taxrefund [billId].";
                help += "\nFor unpaid taxes owed to a dissolving faction: /ledger dissolve <faction-ledger> forgive|treasury.";
                if (caller.HasPrivilege(Privilege.controlserver)) help += "\nHeld tax payments: /ledger taxresolve list|info|confirm or /ledger taxresolve <billId> treasury|refund <reason>.";
                return TextCommandResult.Success(NativeChatText.Escape(help));
            }
            switch (p[0])
            {
                case "taxresolve": result = ResolveHeldTax(caller, p[1..]); break;
                case "taxrefund": result = CollectTaxRefund(caller, p[1..]); break;
                case "reconcilepayments" when p.Length == 1:
                    if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
                    result = ReconcileParcelPayments?.Invoke() ?? FactionOperationResult.Error("Parcel payment reconciliation unavailable."); break;
                case "info" when p.Length is 2 or 3: result = FactionOperationResult.Success(Describe(caller, p[1], p.Length == 3 ? checked((int)Number(2)) : 1)); break;
                case "deposit" when p.Length is 3 or 4: result = Deposit(caller, p[1], p[2], p.Length == 4 ? Number(3) : null); break;
                case "withdraw" when p.Length == 5: result = Withdraw(caller, p[1], p[2], p[3], Number(4)); break;
                case "pay" when p.Length == 5: result = Pay(caller, p[1], p[2], p[3], Number(4)); break;
                case "history" when p.Length is 2 or 3:
                    var l = InspectLedger(caller, p[1]); int page = p.Length == 3 ? checked((int)Number(2)) : 1;
                    var rows = Data().Transactions.Where(t => t.LedgerIds.Contains(l.Id)).Reverse().Skip(checked((page - 1) * 20)).Take(20);
                    result = FactionOperationResult.Success("Ledger history, page " + page + ":\n" + string.Join("\n", rows.Select(t =>
                    {
                        string reason = HistoryReason(t, l);
                        return $"{t.Id} | {t.Utc} | {t.Operation} | Actor: {t.Actor} | {(reason.Length <= 600 ? reason : reason[..600] + "...")}\n" + string.Join("\n", t.Changes.Where(c => c.LedgerId == l.Id).Take(10).Select(c => $"{c.Currency}/{c.GroupId}: {c.Before} -> {c.After}; entry={c.EntryId}; unit value={c.UnitValue}"));
                    }))); break;
                case "disposal" when p.Length >= 4: result = ConfigureDisposal(caller, p[1], p.Skip(2).ToArray()); break;
                case "dissolve" when p.Length == 2 || p.Length == 3 && p[2] is "forgive" or "treasury":
                    result = PreviewDissolution(caller, p[1], p.Length == 2 ? null
                        : p[2] == "forgive" ? TaxReceivableDisposition.Forgive : TaxReceivableDisposition.Treasury); break;
                case "dissolve" when p.Length == 4 && p[2] == "confirm":
                    result = AcceptDissolution(caller, p[1], p[3]);
                    if (result.Succeeded)
                    {
                        var closing = Resolve(caller, p[1], EconomyRight.View, false);
                        string factionName = Faction(closing.OwnerId).Name;
                        if (RemoveFaction == null) throw new InvalidOperationException("Faction removal service unavailable.");
                        RemoveFaction(args, factionName, r =>
                        {
                            if (!r.Succeeded && !r.RequiresRecovery && factions.GetFactions().Any(f => f.Id == closing.OwnerId && !f.RemovalPending))
                            {
                                var rollback = Data(); rollback.Ledgers.Single(l => l.Id == closing.Id).Dissolution = null;
                                var released = Commit(rollback, "dissolution-cancelled", Actor(caller), new[] { closing.Id }, "Removal prerequisites rejected; approval released.");
                                if (!released.Succeeded) r = released;
                            }
                            if (caller.Player is IServerPlayer player) player.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup, NativeChatText.Escape(r.Message), r.Succeeded ? EnumChatType.Notification : EnumChatType.CommandError);
                        });
                        return TextCommandResult.Deferred;
                    }
                    break;
                case "freeze" when p.Length == 4: result = Freeze(caller, p[1], bool.Parse(p[2]), p[3]); break;
                case "adjust" when p.Length == 7: result = Adjust(caller, p[1], p[2], p[3], p[4], Number(5), p[6]); break;
                case "transaction" when p.Length == 2:
                    if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
                    string text = JsonSerializer.Serialize(Data().Transactions.Single(t => t.Id == p[1]), new JsonSerializerOptions { WriteIndented = true });
                    result = FactionOperationResult.Success(text.Length <= 16000 ? text : text[..15000] + "\nRecord truncated for chat; use /ledger export " + p[1]); break;
                case "export" when p.Length == 2:
                    if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
                    var export = Data().Transactions.Single(t => t.Id == p[1]);
                    string path = System.IO.Path.Combine(api.GetOrCreateDataPath("FactionFrameworkEconomyAudit"), export.Id + ".json");
                    System.IO.File.WriteAllText(path, JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true }));
                    result = FactionOperationResult.Success("Audit record exported to " + path); break;
                case "recover" when p.Length == 3:
                    if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
                    if (string.IsNullOrWhiteSpace(p[2]) || p[2].Length > 1000) throw new InvalidOperationException("A recovery reason of 1-1000 characters is required.");
                    result = currency.Journal.RecoverEconomy(p[1]);
                    if (result.Succeeded) Require(Commit(Data(), "transaction-recovery", Actor(caller), Array.Empty<string>(), p[1] + ": " + p[2]));
                    break;
                case "reload" when p.Length == 1: result = ReloadConfig(caller); break;
                case "reconcilecatalogue" when p.Length == 1:
                    if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
                    if (!initialized) { Initialize(); Ready(); }
                    result = currency.Load(); if (result.Succeeded) { Initialize(); Ready(); } break;
                default: return TextCommandResult.Error("Unknown ledger operation or argument count. Use /ledger help. To inspect stored funds, use /ledger info me.");
            }
            return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
        }
        catch (Exception ex) { return TextCommandResult.Error(NativeChatText.Escape(ex.Message)); }
    }
    private EconomyLedger InspectLedger(Caller caller, string reference)
    {
        Ready(); var archived = Data().Ledgers.FirstOrDefault(l => l.Id == reference);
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
            if (Data().ParcelPayments.Any(p => p.LedgerId == l.Id && p.State == "pending")) throw new RecoveryRequiredException("Resolve the reserved parcel payment before adjusting this ledger.");
            if (quantity < 1 || quantity > CurrencyMath.MaxValue) throw new InvalidOperationException("Invalid adjustment quantity.");
            var next = Data(); var target = next.Ledgers.Single(x => x.Id == l.Id);
            if (operation == "add")
            {
                var definition = currency.Snapshot().Currencies.GetValueOrDefault(tag) ?? throw new InvalidOperationException("Unknown currency.");
                var entry = definition.Items.SingleOrDefault(e => e.Id == groupOrEntry && e.BaseUnits > 0) ?? throw new InvalidOperationException("Unknown valued entry."); Add(target, tag, entry, currency.CreateStack(entry), quantity);
            }
            else if (operation == "remove")
            {
                var h = Holdings(target, tag); var coin = h.Coins.SingleOrDefault(g => g.Id == groupOrEntry) ?? throw new InvalidOperationException("Unknown group.");
                if (quantity > coin.Quantity) throw new InvalidOperationException("An adjustment cannot create a negative quantity."); coin.Quantity -= quantity; h.Coins.RemoveAll(g => g.Quantity == 0);
            }
            else throw new InvalidOperationException("Use add or remove.");
            Require(Commit(next, "administrator-adjustment", Actor(caller), new[] { l.Id }, reason));
        });
    }
    private void ForgetCofferPreviews(string uid) { cofferPreviews.Remove(uid); }
}
