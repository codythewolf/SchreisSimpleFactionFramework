using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record DissolutionApproved(string Ledger) : JournalPayload;
internal sealed record DissolutionApprovalReleased(string Ledger, string Approval, string Reason) : JournalPayload;
internal sealed record JournalDisposalSettings(EconomyDisposal Policy, ImmutableSortedDictionary<int, int> Shares)
{
    internal static JournalDisposalSettings Default { get; } = new(EconomyDisposal.Server, ImmutableSortedDictionary<int, int>.Empty);
    internal void Validate() => Require(Enum.IsDefined(Policy) && Shares != null && Shares.Keys.All(p => p >= 0)
        && Shares.Values.All(p => p is >= 1 and <= 10000) && Shares.Values.Sum(p => (long)p) <= 10000,
        "Disposal shares must be positive and total at most 100%.");
}
internal sealed record DissolutionSettingsChanged(string Ledger, long ExpectedRevision, JournalDisposalSettings Settings) : JournalPayload;
internal sealed record DissolutionPosted(string Ledger, string? Approval, ImmutableArray<LedgerDefinition> NewLedgers, MoneyMovement? Movement) : JournalPayload;
internal sealed record DissolutionAllocation(Party Recipient, string Currency, long Amount);
internal sealed record DissolutionOrder(string Faction, string Ledger, string Basis, EconomyDisposal Disposal,
    ImmutableSortedDictionary<int, int> Shares, DateTimeOffset Expires)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TaxReceivableDisposition? TaxDisposition { get; init; }
}
internal sealed record DissolutionQuote(string Id, string Actor, DissolutionOrder Order);
internal sealed record DissolutionRequest(string Faction, string? Approval)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TaxReceivableResolution? TaxResolution { get; init; }
}
internal sealed record JournalDissolutionEnvironment(
    System.Func<string, IEnumerable<string>> Beneficiaries, System.Func<EconomyDisposal, bool> DisposalAllowed,
    System.Func<string, string> FinanceBasis, System.Func<string, bool> NativeCleanupComplete,
    FactionService? Lifecycle = null, ParcelService? TaxParcels = null, System.Func<string, string>? InfluenceSummary = null,
    Action<TextCommandCallingArgs, string, Action<FactionOperationResult>>? RemoveFaction = null)
{
    internal static JournalDissolutionEnvironment ForWorld(ICoreServerAPI api, FactionService factions, ParcelService parcels,
        System.Func<EconomyDisposal, bool> disposalAllowed, FactionRemovalService removal, System.Func<InfluenceService?>? influence = null)
        => new(factions.EconomyBeneficiaries, disposalAllowed, faction => influence?.Invoke()?.DissolutionState(faction) ?? "", id =>
        {
            var faction = factions.ParcelOwnerRecord(id);
            return faction is { RemovalPending: true } && (faction.NativeGroupId is not { } group || !api.Groups.PlayerGroupsById.ContainsKey(group));
        }, factions, parcels, faction => influence?.Invoke()?.DissolutionSummary(faction) ?? "", (args, name, complete) =>
        {
            if (influence?.Invoke() is { } territory)
                territory.WithDissolutionConsent(args.Caller, name, () => removal.Remove(args, name, complete));
            else removal.Remove(args, name, complete);
        });
}

internal sealed class JournalDissolutionAdapter(ICoreServerAPI api, JournalCoordinator bank, JournalLedgerPolicy policy, JournalCurrencyPlanner planner,
    System.Func<string, FactionRecord?> factions, JournalDissolutionEnvironment domain, System.Func<long, bool> publishedThrough, Action<int> capacity, Action changed) : IDisposable
{
    private readonly PreviewStore<DissolutionQuote> quotes = new(q => q.Order.Expires, q => q.Id, q => q.Actor);
    private FactionService? lifecycle;
    internal long? PendingPublication { get; private set; }

    internal void Attach(FactionService service)
    {
        Require(lifecycle == null && service.CheckEconomyRemoval == null && service.ApplyEconomyRemoval == null,
            "Faction removal already has an economy owner.");
        lifecycle = service;
        service.CheckEconomyRemoval = CheckRemoval;
        service.ApplyEconomyRemoval = FinishRemoval;
    }

    public void Dispose()
    {
        if (lifecycle == null) return;
        if (lifecycle.CheckEconomyRemoval == CheckRemoval) lifecycle.CheckEconomyRemoval = null;
        if (lifecycle.ApplyEconomyRemoval == FinishRemoval) lifecycle.ApplyEconomyRemoval = null;
        lifecycle = null;
    }

    private FactionOperationResult CheckRemoval(string factionId)
    {
        try
        {
            var read = bank.Read();
            var owner = new Party(PartyKind.Faction, factionId);
            var ledger = read.Ledger(owner);
            if (ledger is { Closed: false })
            {
                var faction = Faction(factionId);
                if (ledger.DissolutionApproval == null) CheckEmpty(read, ledger);
                else
                {
                    var approval = Approved(read, ledger);
                    Check(read, faction, ledger, approval);
                    _ = Plan(read, PostingId(factionId), approval, faction, ledger, ledger.DissolutionApproval);
                }
            }
            else RequireFinalRemoval(factionId);
            return FactionOperationResult.Success("Faction funds are ready for removal.");
        }
        catch (Exception error) { return FactionOperationResult.RecoveryRequired(error.Message); }
    }

    private void FinishRemoval(FactionWorldData _, FactionRecord faction)
    {
        var ledger = bank.Read().Ledger(new Party(PartyKind.Faction, faction.Id));
        if (ledger is { Closed: false })
            Distribute(new Caller { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] }, faction.Id, DateTimeOffset.UtcNow);
        RequireFinalRemoval(faction.Id);
    }

    internal DissolutionQuote Preview(Caller caller, string factionId, EconomyDisposal disposal,
        IReadOnlyDictionary<int, int> shares, DateTimeOffset utc, TaxReceivableDisposition? taxDisposition = null)
        => policy.Run(caller, () =>
        {
            string actor = EconomyService.Actor(caller);
            var faction = Faction(factionId);
            Authority(caller, faction);
            RequireRecoverableFaction(faction);
            var read = bank.Read();
            var ledger = Ledger(read, factionId);
            var bills = ReadReceivables(read, factionId, taxDisposition);
            var order = new DissolutionOrder(factionId, ledger.Id, Basis(read, faction, ledger, bills), disposal, shares.ToImmutableSortedDictionary(), utc.AddSeconds(60))
                { TaxDisposition = taxDisposition };
            Check(read, faction, ledger, order, bills);
            string id = Guid.NewGuid().ToString("N");
            _ = Plan(read, id, order, faction, ledger, id);
            quotes.Prune(utc); quotes.RemoveWhere(q => q.Actor == actor);
            var quote = new DissolutionQuote(id, actor, order);
            quotes[id] = quote;
            return quote;
        });

    internal string ResolveConfirmation(Caller caller, string ledger, string reference, DateTimeOffset utc)
    {
        if (!RecordAlias.IsAlias(RecordAlias.Confirmation, reference)) return reference;
        return quotes.ResolveCode(reference, utc, quote => quote.Actor == EconomyService.Actor(caller) && quote.Order.Ledger == ledger)
            ?? throw new InvalidOperationException("Dissolution approval is expired or belongs to another caller or ledger.");
    }

    internal RequestReceipt Approve(Caller caller, string token, DateTimeOffset utc, string? expectedLedger = null)
        => Run(caller, () =>
        {
            string actor = EconomyService.Actor(caller);
            if (bank.Read().Request(token) is { } previous)
            {
                var origin = bank.Read().Transaction(token)?.Terms.Origin;
                Require(previous.Actor == actor && origin?.Service == "dissolution-approval" && (expectedLedger == null || origin.RecordId == expectedLedger),
                    "This approval token belongs to another request.");
                return previous;
            }
            Require(quotes.TryMatch(token, token, actor, utc, out var quote), "Dissolution approval is expired or belongs to another caller.");
            Require(expectedLedger == null || expectedLedger == quote.Order.Ledger, "This dissolution approval belongs to another ledger.");
            capacity(1);
            var request = new JournalRequest(token, token, actor, "dissolution.approve", JournalLedgerAdapter.Json(quote.Order));
            var receipt = bank.Submit(request, 0, [new TransactionOpened(ApprovalTerms(quote.Order)), new DissolutionApproved(quote.Order.Ledger)], utc);
            quotes.Remove(token);
            return receipt;
        });

    internal bool StartsFactionRemoval => domain.RemoveFaction != null;

    internal void StartFactionRemoval(TextCommandCallingArgs args, string factionId, string token, Action<FactionOperationResult> complete)
    {
        if (factions(factionId) is not { } faction)
        {
            RequireFinalRemoval(factionId);
            complete(FactionOperationResult.Success("Faction dissolution already completed."));
            return;
        }
        var remove = domain.RemoveFaction ?? throw new InvalidOperationException("Faction removal service unavailable.");
        remove(args, faction.Name, result =>
        {
            if (!result.Succeeded && !result.RequiresRecovery && factions(factionId) is { RemovalPending: false })
            {
                try { ReleaseApproval(args.Caller, factionId, token, result.Message, DateTimeOffset.UtcNow); }
                catch (Exception error) { result = FactionOperationResult.RecoveryRequired(result.Message + " Approval release requires review. " + error.Message); }
            }
            complete(result);
        });
    }

    private void ReleaseApproval(Caller caller, string factionId, string token, string reason, DateTimeOffset utc)
        => Run(caller, () =>
        {
            var ledger = Ledger(bank.Read(), factionId);
            if (ledger.DissolutionApproval != token) return false;
            capacity(1);
            string id = PreviewConfirmation.NewToken();
            var released = new DissolutionApprovalReleased(ledger.Id, token, reason);
            var request = new JournalRequest(id, id, EconomyService.Actor(caller), "dissolution.release", JournalLedgerAdapter.Json(released));
            bank.Submit(request, 0, [new TransactionOpened(ReleaseTerms(ledger)), released], utc);
            return true;
        });

    private static TransactionTerms ReleaseTerms(LedgerDefinition ledger) => SettingsTerms(ledger) with { Origin = new("dissolution-release", ledger.Id) };

    internal FactionOperationResult PreviewCommand(Caller caller, LedgerDefinition ledger, TaxReceivableDisposition? disposition, DateTimeOffset utc)
    {
        var settings = ledger.DisposalSettings ?? JournalDisposalSettings.Default;
        var shares = settings.Policy == EconomyDisposal.Split ? settings.Shares : JournalDisposalSettings.Default.Shares;
        var quote = Preview(caller, ledger.Owner.Id, settings.Policy, shares, utc, disposition);
        var read = bank.Read();
        var faction = Faction(ledger.Owner.Id);
        var balances = Balances(read, ledger.Id);
        var lines = new List<string> { $"Dissolve '{faction.Name}' | Policy: {settings.Policy}" };
        lines.AddRange(balances.Select(p => planner.FormatAmount(read, p.Key, p.Value)));
        if (settings.Policy == EconomyDisposal.Split)
            lines.AddRange(Allocate(quote.Order, faction, balances).Select(a =>
                $"Player {PlayerDisplayName.Resolve(api, a.Recipient.Id)}: {planner.FormatAmount(read, a.Currency, a.Amount)}"));
        var bills = ReadReceivables(read, faction.Id, disposition);
        if (bills.Length != 0)
        {
            lines.Add($"{bills.Length} unpaid parcel tax bill(s) to {(disposition == TaxReceivableDisposition.Forgive ? "forgive" : "reassign to the server treasury")}");
            lines.AddRange(bills.Take(12).Select(b => $"{b.CycleId} | Parcel {b.ParcelId} | {planner.FormatAmount(read, b.Currency, b.Amount)} | Due day {b.DueDay}"));
            if (bills.Length > 12) lines.Add("See /faction taxlog for more bills.");
        }
        return FactionOperationResult.Success(string.Join("\n", lines) + (domain.InfluenceSummary?.Invoke(faction.Id) ?? "")
            + (domain.Lifecycle?.DescribeMembershipTaxDissolution(faction.Id) ?? "")
            + $"\nConfirm within 60 seconds by typing: /ledger dissolve {FactionCommandArguments.Quote("faction:" + faction.Name)} confirm {PreviewConfirmation.Code(quote.Id)}"
            + $"\nFull-token confirmation:\n/ledger dissolve {ledger.Id} confirm {quote.Id}");
    }

    internal JournalDisposalSettings Configure(Caller caller, string factionId, string[] operation, DateTimeOffset utc)
        => Run(caller, () =>
        {
            var faction = AuthorizedFaction(caller, factionId);
            var ledger = Ledger(bank.Read(), factionId);
            var current = ledger.DisposalSettings ?? JournalDisposalSettings.Default;
            var shares = current.Shares.ToDictionary();
            var choice = EconomyDistribution.EditSettings(faction, current.Policy, shares, operation, domain.DisposalAllowed);
            var settings = new JournalDisposalSettings(choice, shares.ToImmutableSortedDictionary());
            CheckSettings(caller, ledger, faction, settings);
            if (settings.Policy == current.Policy && settings.Shares.SequenceEqual(current.Shares)) return current;
            capacity(1);
            string id = PreviewConfirmation.NewToken();
            var change = new DissolutionSettingsChanged(ledger.Id, ledger.Revision, settings);
            var request = new JournalRequest(id, id, EconomyService.Actor(caller), "dissolution.settings", JournalLedgerAdapter.Json(change));
            bank.Submit(request, 0, [new TransactionOpened(SettingsTerms(ledger)), change], utc);
            return settings;
        });

    private void CheckSettings(Caller caller, LedgerDefinition ledger, FactionRecord faction, JournalDisposalSettings settings)
    {
        Authority(caller, faction);
        FactionAuthorization.RequireAvailable(faction);
        Require(!ledger.Frozen && !ledger.Closed && ledger.DissolutionApproval == null, "Ledger is unavailable or reserved for dissolution.");
        settings.Validate();
        Require(domain.DisposalAllowed(settings.Policy) && settings.Shares.Keys.All(p => faction.RankData!.Ranks.Any(r => r.Precedence == p)),
            "Disposal policy is disabled or a configured rank precedence no longer exists.");
    }

    private static TransactionTerms SettingsTerms(LedgerDefinition ledger)
        => JournalLedgerAdapter.Terms(JournalTransactionKind.LedgerAdministration, ledger.Id, ledger.Owner, ledger.Owner) with
            { Origin = new("dissolution-settings", ledger.Id) };

    // The faction removal coordinator calls this after native cleanup has left a
    // durable pending faction. Actual deletion must call RequireFinalRemoval.
    internal RequestReceipt Distribute(Caller caller, string factionId, DateTimeOffset utc)
        => Run(caller, () =>
        {
            var read = bank.Read();
            string id = PostingId(factionId);
            var ledger = Ledger(read, factionId);
            var faction = Faction(factionId);
            Authority(caller, faction);
            Require(faction.RemovalPending && domain.NativeCleanupComplete(factionId), "Native faction cleanup must complete before distribution.");
            if (read.Request(id) is { } existing) return existing;
            capacity(1);
            var request = new JournalRequest(id, id, EconomyService.Actor(caller), "dissolution.post", JournalLedgerAdapter.Json(new DissolutionRequest(factionId, ledger.DissolutionApproval)));
            var expected = Posting(read, ledger, faction, id);
            var receipt = bank.Submit(request, 0, [new TransactionOpened(expected.Terms), expected.Payload], utc);
            PendingPublication = Math.Max(PendingPublication ?? 0, receipt.LastSequence);
            return receipt;
        });

    internal void RequireFinalRemoval(string factionId)
    {
        var read = bank.Read();
        var owner = new Party(PartyKind.Faction, factionId);
        Require(!read.HasUnsettledFor(owner), "Faction remains pending until held or unsettled payments are resolved.");
        if (read.Ledger(owner) is not { } ledger)
        {
            _ = ReadReceivables(read, factionId, null);
            return;
        }
        var receipt = read.Transaction(PostingId(factionId));
        if (!ledger.Closed || receipt is not { AdministrativeEffectCommitted: true, FinalizedUtc: not null }
            || receipt.Terms.Origin != new FeatureReference("dissolution", factionId))
            throw new RecoveryRequiredException("Faction remains pending until its distribution and ledger closure commit.");
        if (!publishedThrough(receipt.LastSequence))
            throw new RecoveryRequiredException("Faction remains pending until a world save publishes the distribution. Then run /faction remove again.");
    }
    internal void ObservePublication()
    {
        if (PendingPublication is { } sequence && publishedThrough(sequence)) PendingPublication = null;
    }
    internal bool HasPendingApproval => bank.Read().Ledgers.Any(l => l is { Closed: false, DissolutionApproval: not null }
        && factions(l.Owner.Id)?.RemovalPending == true);

    private T Run<T>(Caller caller, System.Func<T> action)
    {
        long sequence = bank.Read().Sequence;
        try { return policy.Run(caller, action); }
        finally { if (bank.Read().Sequence != sequence) changed(); }
    }

    private static string PostingId(string factionId) => JournalInventoryPayments.IdFor(factionId, "faction-dissolution");
    private FactionRecord Faction(string id) => factions(id) ?? throw new InvalidOperationException("Unknown faction.");
    private static LedgerDefinition Ledger(JournalReadView read, string faction)
        => read.Ledger(new Party(PartyKind.Faction, faction)) ?? throw new InvalidOperationException("Faction has no ledger.");
    private static void Authority(Caller caller, FactionRecord faction)
        => Require(caller.HasPrivilege(Privilege.controlserver) || caller.Player?.PlayerUID == faction.LeaderUid,
            "Only the faction Leader or a server administrator may authorize dissolution.");

    internal FactionRecord AuthorizedFaction(Caller caller, string factionId)
    {
        var faction = Faction(factionId);
        Authority(caller, faction);
        return faction;
    }

    private static void RequireRecoverableFaction(FactionRecord faction)
        => Require(faction.OwnershipTransition == null && faction.MembershipRecovery == null,
            "Resolve native ownership or membership recovery before approving dissolution.");

    private TaxDissolutionBill[] ReadReceivables(JournalReadView read, string factionId, TaxReceivableDisposition? disposition)
    {
        Require(disposition == null || Enum.IsDefined(disposition.Value), "Unknown tax receivable disposition.");
        Require(domain.Lifecycle?.JournalTaxCutoff?.Invoke() == null && domain.Lifecycle?.JournalBillingProgress?.Invoke() == null,
            "Finish the pending tax cutoff before dissolving a faction.");
        Require(!read.HasUnsettledFor(new(PartyKind.Faction, factionId)), "Resolve held or unsettled payments before dissolution.");
        var bills = domain.TaxParcels?.DissolutionTaxBills(factionId).OrderBy(b => b.IssuanceOrder).ToArray() ?? [];
        if (bills.Length > 0 && disposition == null)
            throw new InvalidOperationException("Choose what happens to unpaid taxes with /ledger dissolve <faction-ledger> forgive|treasury.");
        Require(!bills.Select(b => b.CycleId).Concat(domain.Lifecycle?.UnpaidMembershipTaxIds(factionId) ?? []).Any(read.PendingBillDebits.Contains),
            "Resolve pending carried tax payments before dissolution.");
        return bills;
    }

    internal static TaxReceivableResolution? PostedTaxResolution(TransactionSummary transaction)
    {
        if (transaction is not { AdministrativeEffectCommitted: true, Terms.Kind: JournalTransactionKind.Distribution,
            Terms.Origin.Service: "dissolution", Terms.ContextJson: { } json }) return null;
        var input = JsonSerializer.Deserialize<DissolutionRequest>(json, JournalLedgerAdapter.InputOptions);
        if (input?.TaxResolution is not { } resolution) return null;
        Require(input.Approval != null && input.Faction == transaction.Terms.Origin.RecordId
            && EconomyWorldData.ValidTaxReceivableResolution(input.Faction, resolution, new(StringComparer.Ordinal)),
            "Invalid journal creditor dissolution evidence.");
        return resolution;
    }

    private string Basis(JournalReadView read, FactionRecord faction, LedgerDefinition ledger, TaxDissolutionBill[] bills)
        => JournalPersistence.Hash(new
        {
            Ledger = ledger.Id, Leader = faction.LeaderUid, faction.Name,
            Accounts = read.Accounts.Where(a => a.LedgerId == ledger.Id).OrderBy(a => a.Currency, StringComparer.Ordinal),
            Coffers = read.Coffers.Where(c => c.Ledger == ledger.Id && !c.Invalidated),
            DirectRanks = faction.MemberUids.Order(StringComparer.Ordinal).Select(uid => new { Uid = uid, FactionRanks.Rank(faction, uid).Precedence }),
            Effective = domain.Beneficiaries(faction.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            Finance = domain.FinanceBasis(faction.Id), Catalogue = read.CatalogueHash, Bills = bills,
            Settings = ledger.DisposalSettings
        });

    private void Check(JournalReadView read, FactionRecord faction, LedgerDefinition ledger, DissolutionOrder order, TaxDissolutionBill[]? bills = null)
    {
        Require(!ledger.Frozen && !ledger.Closed && !read.HasReservations(ledger.Id) && !read.HasUnsettledFor(ledger.Owner),
            "Resolve reserved, held or unsettled payments before dissolution.");
        bills ??= ReadReceivables(read, faction.Id, order.TaxDisposition);
        Require(order.Faction == faction.Id && order.Ledger == ledger.Id && order.Basis == Basis(read, faction, ledger, bills)
            && Enum.IsDefined(order.Disposal) && domain.DisposalAllowed(order.Disposal), "Dissolution terms changed. Request a fresh /ledger dissolve preview.");
        Require(order.Disposal == EconomyDisposal.Split || order.Shares.Count == 0, "Rank allocations require Split disposal.");
        if (domain.TaxParcels != null)
        {
            var settings = ledger.DisposalSettings ?? JournalDisposalSettings.Default;
            Require(order.Disposal == settings.Policy && (order.Disposal != EconomyDisposal.Split || order.Shares.SequenceEqual(settings.Shares)),
                "The approved disposal must use the ledger's current policy and rank shares.");
        }
        Require(order.Shares.Keys.All(p => faction.RankData!.Ranks.Any(r => r.Precedence == p)), "Unknown rank precedence in the distribution.");
        _ = EconomyDistribution.Split(0, order.Shares, new Dictionary<int, string[]>(), [], faction.LeaderUid);
    }

    private static DissolutionOrder Approved(JournalReadView read, LedgerDefinition ledger)
    {
        var approval = ledger.DissolutionApproval == null ? null : read.Transaction(ledger.DissolutionApproval);
        Require(approval is { AdministrativeEffectCommitted: true } && approval.Terms.Origin == new FeatureReference("dissolution-approval", ledger.Id)
            && approval.Terms.ContextJson != null, "Ledger requires an accepted dissolution preview.");
        return JsonSerializer.Deserialize<DissolutionOrder>(approval.Terms.ContextJson, JournalLedgerAdapter.InputOptions)!;
    }

    private void CheckEmpty(JournalReadView read, LedgerDefinition ledger)
    {
        _ = ReadReceivables(read, ledger.Owner.Id, null);
        Require(!ledger.Closed && !ledger.Frozen && !read.HasReservations(ledger.Id) && !read.HasUnsettledFor(ledger.Owner)
            && !read.Coffers.Any(c => c.Ledger == ledger.Id && !c.Invalidated) && Balances(read, ledger.Id).IsEmpty
            && (ledger.DisposalSettings == null || ledger.DisposalSettings.Policy == EconomyDisposal.Server && ledger.DisposalSettings.Shares.IsEmpty),
            "Review fund disposal before removal: /ledger dissolve " + ledger.Id);
    }

    private (TransactionTerms Terms, DissolutionPosted Payload) Posting(JournalReadView read, LedgerDefinition ledger, FactionRecord faction, string request)
    {
        if (ledger.DissolutionApproval is { } token)
        {
            var approved = Approved(read, ledger);
            var bills = ReadReceivables(read, faction.Id, approved.TaxDisposition);
            var resolution = bills.Length == 0 ? null : new TaxReceivableResolution(faction.Id, read.Request(token)!.Actor,
                approved.TaxDisposition!.Value, bills, domain.TaxParcels!.CurrentTaxGameDay);
            return (PostingTerms(read, approved, token, resolution), Plan(read, request, approved, faction, ledger, token));
        }
        CheckEmpty(read, ledger);
        var terms = new TransactionTerms(JournalTransactionKind.Distribution, new("dissolution", faction.Id), ledger.Owner,
            new(PartyKind.System, "distribution"), Balances(read, ledger.Id), null, null)
            { ContextJson = JournalLedgerAdapter.Json(new DissolutionRequest(faction.Id, null)) };
        return (terms, new(ledger.Id, null, [], null));
    }

    private static TransactionTerms ApprovalTerms(DissolutionOrder order)
    {
        var owner = new Party(PartyKind.Faction, order.Faction);
        return JournalLedgerAdapter.Terms(JournalTransactionKind.LedgerAdministration, order.Ledger, owner, owner) with
        { Origin = new("dissolution-approval", order.Ledger), ContextJson = JournalLedgerAdapter.Json(order) };
    }

    private static TransactionTerms PostingTerms(JournalReadView read, DissolutionOrder order, string approval, TaxReceivableResolution? resolution)
        => new(JournalTransactionKind.Distribution, new("dissolution", order.Faction), new(PartyKind.Faction, order.Faction),
            order.Disposal switch
            {
                EconomyDisposal.Server => new(PartyKind.Server, "server"),
                EconomyDisposal.Destroy => new(PartyKind.System, "destroyed"),
                _ => new(PartyKind.System, "distribution")
            }, Balances(read, order.Ledger), null, null)
        { ContextJson = JournalLedgerAdapter.Json(new DissolutionRequest(order.Faction, approval) { TaxResolution = resolution }) };

    private static ImmutableSortedDictionary<string, long> Balances(JournalReadView read, string ledger)
        => read.Accounts.Where(a => a.LedgerId == ledger && !a.Coins.IsEmpty)
            .ToImmutableSortedDictionary(a => a.Currency, JournalState.Value, StringComparer.Ordinal);

    private DissolutionPosted Plan(JournalReadView read, string id, DissolutionOrder order, FactionRecord faction, LedgerDefinition ledger, string approval)
        => planner.Dissolve(read, id, ledger.Id, approval, order.Disposal, Allocate(order, faction, Balances(read, ledger.Id)).ToArray());

    private IEnumerable<DissolutionAllocation> Allocate(DissolutionOrder order, FactionRecord faction, ImmutableSortedDictionary<string, long> accounts)
    {
        var ranks = faction.MemberUids.GroupBy(uid => FactionRanks.Rank(faction, uid).Precedence).ToDictionary(group => group.Key, group => group.ToArray());
        return order.Disposal switch
        {
            EconomyDisposal.Server => accounts.Select(p => new DissolutionAllocation(new(PartyKind.Server, "server"), p.Key, p.Value)),
            EconomyDisposal.Destroy => accounts.Select(p => new DissolutionAllocation(new(PartyKind.System, "destroyed"), p.Key, p.Value)),
            _ => accounts.SelectMany(p => EconomyDistribution.Split(p.Value, order.Shares, ranks, domain.Beneficiaries(faction.Id), faction.LeaderUid)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new DissolutionAllocation(new(PartyKind.Player, pair.Key), p.Key, pair.Value)))
        };
    }

    internal void Authorize(Caller caller, JournalReadView read, JournalRequest request)
    {
        if (request.Action == "dissolution.release")
        {
            var released = JournalLedgerAdapter.Input<DissolutionApprovalReleased>(request);
            var target = read.Ledger(released.Ledger) ?? throw new InvalidOperationException("Unknown faction ledger.");
            var faction = AuthorizedFaction(caller, target.Owner.Id);
            Require(request.Id == request.TransactionId && !faction.RemovalPending && !target.Closed
                && target.DissolutionApproval == released.Approval && read.Request(released.Approval)?.Actor == request.Actor,
                "Only the caller who approved an unstarted dissolution can release it.");
            return;
        }
        if (request.Action == "dissolution.settings")
        {
            var settings = JournalLedgerAdapter.Input<DissolutionSettingsChanged>(request);
            var target = read.Ledger(settings.Ledger) ?? throw new InvalidOperationException("Unknown faction ledger.");
            Require(target.Owner.Kind == PartyKind.Faction && target.Revision == settings.ExpectedRevision && request.Id == request.TransactionId,
                "Dissolution settings require the current faction ledger.");
            CheckSettings(caller, target, Faction(target.Owner.Id), settings.Settings);
            return;
        }
        if (request.Action == "dissolution.approve")
        {
            var order = JournalLedgerAdapter.Input<DissolutionOrder>(request);
            var faction = Faction(order.Faction); Authority(caller, faction); RequireRecoverableFaction(faction);
            Require(order.Expires >= DateTimeOffset.UtcNow && request.Id == request.TransactionId, "Dissolution approval expired.");
            Check(read, faction, Ledger(read, faction.Id), order);
            return;
        }
        Require(request.Action == "dissolution.post", "Unknown dissolution request.");
        var input = JournalLedgerAdapter.Input<DissolutionRequest>(request);
        var pending = Faction(input.Faction); Authority(caller, pending);
        var ledger = Ledger(read, input.Faction);
        Require(pending.RemovalPending && domain.NativeCleanupComplete(input.Faction) && request.Id == request.TransactionId && request.Id == PostingId(input.Faction)
            && input.TaxResolution == null && ledger.DissolutionApproval == input.Approval, "Dissolution requires the approved pending faction.");
        if (ledger.DissolutionApproval == null) CheckEmpty(read, ledger);
        else Check(read, pending, ledger, Approved(read, ledger));
    }

    internal void VerifyCommit(JournalReadView read, JournalCommit commit)
    {
        Require(commit.Events.Length == 2 && commit.Events[0].Payload is TransactionOpened, "Dissolution requires one atomic effect.");
        var terms = ((TransactionOpened)commit.Events[0].Payload).Terms;
        if (commit.Request.Action == "dissolution.release")
        {
            var release = JournalLedgerAdapter.Input<DissolutionApprovalReleased>(commit.Request);
            Require(JournalPersistence.Hash(terms) == JournalPersistence.Hash(ReleaseTerms(read.Ledger(release.Ledger)!))
                && commit.Events[1].Payload is DissolutionApprovalReleased applied && applied == release,
                "Dissolution release differs from the authorized approval.");
            return;
        }
        if (commit.Request.Action == "dissolution.settings")
        {
            var settings = JournalLedgerAdapter.Input<DissolutionSettingsChanged>(commit.Request);
            Require(JournalPersistence.Hash(terms) == JournalPersistence.Hash(SettingsTerms(read.Ledger(settings.Ledger)!))
                && commit.Events[1].Payload is DissolutionSettingsChanged applied
                && JournalPersistence.Hash(applied) == JournalPersistence.Hash(settings), "Dissolution settings differ from the approved change.");
            return;
        }
        if (commit.Request.Action == "dissolution.approve")
        {
            var order = JournalLedgerAdapter.Input<DissolutionOrder>(commit.Request);
            Require(JournalPersistence.Hash(terms) == JournalPersistence.Hash(ApprovalTerms(order))
                && commit.Events[1].Payload is DissolutionApproved approval && approval.Ledger == order.Ledger, "Invalid dissolution approval payload.");
            _ = Plan(read, commit.Request.Id, order, Faction(order.Faction), Ledger(read, order.Faction), commit.Request.Id);
            return;
        }
        var input = JournalLedgerAdapter.Input<DissolutionRequest>(commit.Request);
        var ledger = Ledger(read, input.Faction);
        var expected = Posting(read, ledger, Faction(input.Faction), commit.Request.Id);
        Require(JournalPersistence.Hash(terms) == JournalPersistence.Hash(expected.Terms)
            && commit.Events[1].Payload is DissolutionPosted posted
            && JournalPersistence.Hash(posted) == JournalPersistence.Hash(expected.Payload),
            "Dissolution postings differ from approved distribution.");
    }

    internal void VerifyMovement(JournalReadView read, JournalRequest request, MoneyMovement movement)
    {
        var input = JournalLedgerAdapter.Input<DissolutionRequest>(request);
        var ledger = Ledger(read, input.Faction);
        var expected = Posting(read, ledger, Faction(input.Faction), request.Id).Payload.Movement;
        Require(expected != null && JournalPersistence.Hash(expected) == JournalPersistence.Hash(movement), "Unexpected distribution movement.");
    }
}
