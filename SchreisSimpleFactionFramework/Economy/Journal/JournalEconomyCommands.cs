using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed class JournalEconomyCommands(ICoreServerAPI api, System.Func<string, FactionRecord?> findFaction, JournalRuntime runtime, JournalLedgerPolicy policy)
{
    internal JournalAdministrationCommands Administration { get; } = new(api, runtime, policy, findFaction);
    internal JournalHistoryCommands History { get; } = new(api, findFaction, runtime, policy);
    internal bool HasCatalogueCommands => runtime.HasCatalogueCommands;
    internal bool HasDissolution => runtime.Dissolution != null;
    internal bool StartsFactionRemoval => runtime.Dissolution?.StartsFactionRemoval == true;
    internal FactionOperationResult ReloadCatalogue(Caller caller, DateTimeOffset utc) => runtime.ReloadCurrencyCatalogue(caller, utc);

    internal FactionOperationResult RecentCurrencyTransactions(Caller caller)
    {
        JournalRuntime.RequireAdministrator(caller);
        var lines = runtime.Read().RecentCurrencyTransactions.Select(t =>
            $"{t.Id} | {t.Terms.Origin.Service} | {(t.Cancelled ? "cancelled" : t.FinalizedUtc != null ? "settled" : "pending")} | "
            + string.Join(", ", t.Terms.Amounts.Select(p => $"{p.Value} {p.Key}")) + RecordAlias.TransactionHint(t.Id));
        var text = string.Join("\n", lines);
        return FactionOperationResult.Success(text.Length == 0 ? "No currency records." : text);
    }
    private sealed record WalletQuote(string Payer, string Recipient, string Currency, long Amount, string Catalogue, DateTimeOffset Expires);
    private readonly PreviewStore<WalletQuote> quotes = new(q => q.Expires, owner: q => q.Payer);
    private const string MissingPreview = "Payment preview is missing or expired. Request a new preview.";

    internal void Disconnect(IServerPlayer player) => quotes.RemoveWhere(q => q.Payer == player.PlayerUID);

    private LedgerDefinition Resolve(Caller caller, string reference, EconomyRight right, DateTimeOffset now, LedgerDefinition? payer = null)
        => JournalLedgerReference.Resolve(api, findFaction, runtime, policy, caller, reference, right, now, payer);

    internal FactionOperationResult Dissolution(Caller caller, string reference, string[] options, bool settings, DateTimeOffset utc)
    {
        var dissolution = runtime.Dissolution ?? throw new InvalidOperationException("Faction dissolution is unavailable.");
        var disposition = settings ? null : options switch
        {
            [] => (TaxReceivableDisposition?)null,
            ["forgive"] => TaxReceivableDisposition.Forgive,
            ["treasury"] => TaxReceivableDisposition.Treasury,
            _ => throw new InvalidOperationException("Use /ledger dissolve <faction-ledger> [forgive|treasury] or /ledger dissolve <faction-ledger> confirm <quoteCodeOrToken>.")
        };
        var read = runtime.Read();
        var owner = read.Ledger(reference)?.Owner ?? JournalLedgerReference.Owner(api, caller, findFaction, reference);
        Require(owner.Kind == PartyKind.Faction, "Only a faction ledger can be dissolved.");
        _ = dissolution.AuthorizedFaction(caller, owner.Id);
        var ledger = Resolve(caller, reference, EconomyRight.View, utc);
        if (settings)
        {
            dissolution.Configure(caller, owner.Id, options, utc);
            return FactionOperationResult.Success("Faction disposal settings saved.");
        }
        runtime.RequireBillingReady("dissolving a faction");
        return dissolution.PreviewCommand(caller, runtime.Read().Ledger(ledger.Id)!, disposition, utc);
    }

    internal (string Faction, string Token) ConfirmDissolution(Caller caller, string reference, string token, DateTimeOffset utc)
    {
        var dissolution = runtime.Dissolution ?? throw new InvalidOperationException("Faction dissolution is unavailable.");
        Require(!StartsFactionRemoval || caller.Player is IServerPlayer, "Use this command from a player account to remove the faction.");
        var read = runtime.Read();
        var ledger = JournalLedgerReference.Find(read, api, caller, findFaction, reference)
            ?? throw new InvalidOperationException("No matching dissolution approval. Request a preview.");
        Require(ledger.Owner.Kind == PartyKind.Faction, "Only a faction ledger can be dissolved.");
        token = dissolution.ResolveConfirmation(caller, ledger.Id, token, utc);
        if (read.Request(token) == null)
        {
            _ = dissolution.AuthorizedFaction(caller, ledger.Owner.Id);
            runtime.RequireBillingReady("dissolving a faction");
        }
        else Require(ledger.DissolutionApproval == token, "The recorded approval was replaced or released. Request a new preview.");
        dissolution.Approve(caller, token, utc, ledger.Id);
        return (ledger.Owner.Id, token);
    }

    internal void StartFactionRemoval(TextCommandCallingArgs args, string faction, string token, Action<FactionOperationResult> complete)
        => runtime.Dissolution!.StartFactionRemoval(args, faction, token, complete);

    private static void RequireMovable(LedgerDefinition ledger)
    {
        Require(!ledger.Frozen, "Ledger is frozen.");
        Require(ledger.DissolutionApproval == null, "Ledger is reserved for dissolution.");
    }

    internal FactionOperationResult Deposit(Caller caller, string reference, string tag, long? quantity, DateTimeOffset now)
    {
        runtime.Read();
        string id = PreviewConfirmation.NewToken();
        runtime.Inventory!.ValidateDeposit(caller, id, tag, quantity);
        var ledger = Resolve(caller, reference, EconomyRight.Deposit, now);
        RequireMovable(ledger);
        return InventoryResult(runtime.Inventory.Deposit(caller, id, ledger.Id, tag, quantity, now), "Deposit completed.");
    }

    internal string Describe(Caller caller, string reference, int page, DateTimeOffset now)
        => runtime.Ledgers.Describe(Resolve(caller, reference, EconomyRight.View, now), api, page);

    internal FactionOperationResult Pay(Caller caller, string source, string target, string tag, long amount, DateTimeOffset now)
    {
        Require(CurrencyCatalogue.IsId(tag), "Use a valid currency tag.");
        Require(target != "me", "Specify the recipient explicitly as player:<name>, faction:<name>, or ledger ID.");
        var payer = Resolve(caller, source, EconomyRight.Pay, now);
        RequireMovable(payer);
        var payee = Resolve(caller, target, EconomyRight.Deposit, now, payer);
        RequireMovable(payee);
        string id = PreviewConfirmation.NewToken();
        var result = runtime.Ledgers.Pay(caller, id, id, payer.Id, payee.Id, tag, amount, now);
        return result.Paid
            ? FactionOperationResult.Success($"Paid {runtime.Ledgers.FormatAmount(tag, amount)} from ledger {payer.Id}.\nAlias: {RecordAlias.Format(RecordAlias.Transaction, id)}. Transaction: {id}.")
            : FactionOperationResult.Error($"Payment failed. {result.Detail ?? "No funds were transferred."}\nAlias: {RecordAlias.Format(RecordAlias.Transaction, id)}. Transaction: {id}.");
    }

    internal FactionOperationResult Withdraw(Caller caller, string reference, string tag, string group, long quantity, DateTimeOffset now)
    {
        Require(caller.Player != null, "Withdrawal requires a player inventory.");
        var ledger = Resolve(caller, reference, EconomyRight.Withdraw, now);
        RequireMovable(ledger);
        group = runtime.Ledgers.ResolveCoinGroup(ledger.Id, tag, group);
        return InventoryResult(runtime.Inventory!.Withdraw(caller, PreviewConfirmation.NewToken(), ledger.Id, tag, group, quantity, now),
            "Withdrawal completed.");
    }

    internal FactionOperationResult PreviewWallet(Caller caller, string recipient, string tag, long amount, DateTimeOffset now)
    {
        string payer = caller.Player?.PlayerUID ?? throw new InvalidOperationException("This command requires a player.");
        var target = api.World.AllOnlinePlayers.SingleOrDefault(p => p.PlayerName.Equals(recipient, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Recipient must be online; use their exact player name.");
        runtime.Read();
        var preview = runtime.Inventory!.PreviewPay(caller, target.PlayerUID, tag, amount);
        quotes.Prune(now);
        quotes.RemoveWhere(q => q.Payer == payer);
        string id = PreviewConfirmation.NewToken();
        quotes[id] = new(payer, target.PlayerUID, tag, amount, preview.Catalogue, now.AddSeconds(60));
        string Value(long value) => runtime.Ledgers.FormatAmount(tag, value);
        return FactionOperationResult.Success($"Pay {Value(amount)} to {target.PlayerName}. Deduct value {Value(preview.Selection.Paid)}; "
            + $"change value {Value(preview.Selection.Change)}. Expires in 60 seconds."
            + PreviewConfirmation.Prompt("/currency confirm ", id, FactionCommandArguments.Quote(target.PlayerName)));
    }

    internal FactionOperationResult ConfirmWalletCommand(Caller caller, string[] args, DateTimeOffset now)
    {
        string payer = caller.Player?.PlayerUID ?? throw new InvalidOperationException("This command requires a player.");
        return ConfirmWallet(caller, WalletConfirmation.Resolve(api, quotes, args, payer, now, q => q.Payer, q => q.Recipient), now);
    }

    internal FactionOperationResult ConfirmWallet(Caller caller, string id, DateTimeOffset now)
    {
        string payer = caller.Player?.PlayerUID ?? throw new InvalidOperationException("This command requires a player.");
        var read = runtime.Read();
        if (runtime.Inventory!.RecordedWalletPayment(caller, id) is { } recorded)
            return InventoryResult(recorded, "Payment already completed.");

        quotes.Prune(now);
        Require(quotes.TryMatch(id, id, payer, now, out var quote), MissingPreview);
        quotes.Remove(id);
        Require(read.CatalogueHash == quote!.Catalogue, "The currency catalogue changed. Request a new payment preview.");
        var result = runtime.Inventory.Pay(caller, id, quote.Recipient, quote.Currency, quote.Amount, now);
        return InventoryResult(result, $"Paid {runtime.Ledgers.FormatAmount(quote.Currency, quote.Amount)}.");
    }

    private static FactionOperationResult InventoryResult(JournalInventoryPaymentResult result, string completed)
    {
        string transaction = $"\nAlias: {RecordAlias.Format(RecordAlias.Transaction, result.Id)}. Transaction: {result.Id}.";
        return result.Status switch
        {
            JournalInventoryPaymentStatus.Completed => FactionOperationResult.Success(completed + transaction),
            JournalInventoryPaymentStatus.Held => FactionOperationResult.RecoveryRequired("Funds are held pending delivery." + transaction),
            JournalInventoryPaymentStatus.Cancelled => FactionOperationResult.Error((result.Detail ?? "Transaction cancelled.") + transaction),
            _ => FactionOperationResult.RecoveryRequired("Transaction awaits recovery or administrator review." + transaction)
        };
    }
}
