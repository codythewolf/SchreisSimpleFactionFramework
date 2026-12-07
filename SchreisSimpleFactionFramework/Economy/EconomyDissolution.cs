using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public static class EconomyDistribution
{
    internal static EconomyDisposal EditSettings(FactionRecord faction, EconomyDisposal current, IDictionary<int, int> shares,
        string[] operation, System.Func<EconomyDisposal, bool> allowed)
    {
        if (operation is ["policy", var name] && Enum.TryParse<EconomyDisposal>(name, true, out var policy)
            && Enum.IsDefined(policy) && allowed(policy)) return policy;
        if (operation is ["share", var rankReference, var amount])
        {
            var rank = FactionRanks.Resolve(faction, rankReference) ?? throw new InvalidOperationException("Unknown rank name or ID.");
            if (!decimal.TryParse(amount, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out decimal percent)
                || percent <= 0 || percent > 100 || percent * 100 != decimal.Truncate(percent * 100))
                throw new InvalidOperationException("Use a positive percentage with at most two decimal places.");
            shares[rank.Precedence] = (int)(percent * 100);
        }
        else if (operation is ["removeshare", var removeRank])
        {
            var rank = FactionRanks.Resolve(faction, removeRank) ?? throw new InvalidOperationException("Unknown rank name or ID.");
            shares.Remove(rank.Precedence);
        }
        else throw new InvalidOperationException("Use policy Server|Destroy|Split; share <rank> <percent>; removeshare <rank>.");
        return current;
    }

    public static Dictionary<string, long> Split(long amount, IReadOnlyDictionary<int, int> shares,
        IReadOnlyDictionary<int, string[]> ranks, IEnumerable<string> effective, string leader)
    {
        if (amount < 0 || amount > CurrencyMath.MaxValue || shares.Values.Any(p => p < 1 || p > 10000) || shares.Values.Sum(p => (long)p) > 10000)
            throw new InvalidOperationException("Positive rank percentages must total at most 100%.");
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        void Add(string uid, long value) { if (value > 0) result[uid] = checked(result.GetValueOrDefault(uid) + value); }
        void Divide(long value, string[] recipients)
        {
            if (recipients.Length == 0) { Add(leader, value); return; }
            long quotient = Math.DivRem(value, recipients.Length, out long remainder);
            foreach (string uid in recipients) Add(uid, quotient);
            Add(leader, remainder);
        }
        long general = checked(amount * (10000 - shares.Values.Sum())) / 10000;
        long allotted = general;
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var share in shares.OrderBy(p => p.Key))
        {
            long portion = checked(amount * share.Value) / 10000; allotted += portion;
            var members = ranks.GetValueOrDefault(share.Key, Array.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            foreach (string uid in members) if (!assigned.Add(uid)) throw new InvalidOperationException("A player may belong to only one configured rank group.");
            if (members.Length == 0) general += portion; else Divide(portion, members);
        }
        Divide(general, effective.Where(uid => !assigned.Contains(uid)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Add(leader, amount - allotted);
        if (result.Values.Sum() != amount) throw new InvalidOperationException("Distribution failed conservation validation.");
        return result;
    }
}

public sealed partial class EconomyService
{
    private sealed record DissolutionPreview(string Token, string LedgerId, string Basis, TaxReceivableDisposition? TaxDisposition, DateTimeOffset Expires);
    internal System.Func<string,string>? InfluenceDissolutionState { get; set; }
    internal System.Func<string,string>? InfluenceDissolutionSummary { get; set; }
    private readonly PreviewStore<DissolutionPreview> dissolutionPreviews = new(q => q.Expires, q => q.Token);
    internal Action<TextCommandCallingArgs, string, Action<FactionOperationResult>>? RemoveFaction { get; set; }
    private void Owner(Caller caller, EconomyLedger ledger)
    {
        if (ledger.OwnerKind != "faction") throw new InvalidOperationException("Choose a faction ledger.");
        if (!caller.HasPrivilege(Privilege.controlserver) && caller.Player?.PlayerUID != Faction(ledger.OwnerId).LeaderUid)
            throw new InvalidOperationException("Only the faction Leader or a server administrator may configure dissolution.");
    }
    private string DissolutionBasis(EconomyLedger ledger, string? catalogueFingerprint = null)
    {
        var f = Faction(ledger.OwnerId);
        string basis = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
            ledger.Id, ledger.Currencies, ledger.Disposal, ledger.Shares, f.Name, f.LeaderUid,
            Ranks = f.RankData!.Ranks.Select(r => new { r.Id, r.Kind, r.Precedence }), f.RankData.MemberRankIds,
            Beneficiaries = factions.EconomyBeneficiaries(f.Id), config.AllowedDisposalPolicies, Catalogue = catalogueFingerprint ?? currency.Fingerprint
        }))));
        string influence = InfluenceDissolutionState?.Invoke(f.Id) ?? "";
        return basis + (influence.Length == 0 ? "" : "/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(influence))));
    }
    private EconomyDissolution PlanDissolution(EconomyLedger ledger)
    {
        Ready();
        if (!config.AllowedDisposalPolicies.Contains(ledger.Disposal)) throw new InvalidOperationException("The selected dissolution policy is disabled by server configuration.");
        var f = Faction(ledger.OwnerId);
        if (ledger.Frozen) throw new InvalidOperationException("Resolve the frozen ledger before dissolution.");
        var plan = new EconomyDissolution { Basis = DissolutionBasis(ledger), LeaderUid = f.LeaderUid, AcceptedUtc = DateTimeOffset.UtcNow.ToString("O") };
        if (ledger.Disposal == EconomyDisposal.Split)
        {
            var ranks = f.MemberUids.GroupBy(uid => FactionRanks.Rank(f, uid).Precedence).ToDictionary(g => g.Key, g => g.ToArray());
            foreach (var h in ledger.Currencies.Where(c => c.Value > 0))
            {
                currency.Resolve(h.Tag);
                foreach (var allocation in EconomyDistribution.Split(h.Value, ledger.Shares, ranks, factions.EconomyBeneficiaries(f.Id), f.LeaderUid))
                    plan.Allocations.Add(new() { PlayerUid = allocation.Key, Currency = h.Tag, Amount = allocation.Value });
            }
        }
        return plan;
    }
    public FactionOperationResult ConfigureDisposal(Caller caller, string reference, string[] p)
    {
        return Attempt(() =>
        {
            var l = Resolve(caller, reference, EconomyRight.View, false); RequireFactionAvailable(l, EconomyRight.Pay, true); Owner(caller, l); Movable(l);
            var next = Data(); var target = next.Ledgers.Single(x => x.Id == l.Id);
            target.Disposal = EconomyDistribution.EditSettings(Faction(l.OwnerId), target.Disposal, target.Shares, p, config.AllowedDisposalPolicies.Contains);
            Require(Commit(next, "dissolution-settings", Actor(caller), new[] { l.Id }, JsonSerializer.Serialize(new { target.Disposal, target.Shares })));
        });
    }
    public FactionOperationResult PreviewDissolution(Caller caller, string reference, TaxReceivableDisposition? disposition = null)
    {
        try
        {
            var l = Resolve(caller, reference, EconomyRight.View, false); RequireFactionAvailable(l, EconomyRight.Pay, true); Owner(caller, l);
            if (TaxParcels?.TaxScheduler?.Synchronize() == false)
                throw new RecoveryRequiredException("Tax cutoffs are awaiting processing before dissolution.");
            RetryHeldTaxPayments(l.OwnerId);
            l = Data().Ledgers.Single(x => x.Id == l.Id);
            var bills = ReadDissolutionBills(l.OwnerId, disposition);
            if (l.Dissolution == null) Movable(l);
            var plan = PlanDissolution(l);
            plan.Basis = TaxDissolutionBasis(plan.Basis, disposition, bills);
            // Preflight recipient capacity, denomination availability and register invariants now as well as at commit.
            var trial = Data(); Distribute(trial, trial.Ledgers.Single(x => x.Id == l.Id), plan); trial.Validate();
            string token = PreviewConfirmation.NewToken(); dissolutionPreviews[Actor(caller)] = new(token, l.Id, plan.Basis, disposition, DateTimeOffset.UtcNow.AddSeconds(60));
            return FactionOperationResult.Success($"Dissolve '{Faction(l.OwnerId).Name}' | Policy: {l.Disposal}\n"
                + string.Join("\n", l.Currencies.Select(c => currency.FormatAmount(c.Tag, c.Value)))
                + "\n" + string.Join("\n", plan.Allocations.Select(a => $"Player {PlayerDisplayName.Resolve(api, a.PlayerUid)}: {currency.FormatAmount(a.Currency, a.Amount)}"))
                + (InfluenceDissolutionSummary?.Invoke(l.OwnerId) ?? "")
                + factions.DescribeMembershipTaxDissolution(l.OwnerId)
                + (bills.Length == 0 ? "" : $"\n{bills.Length} unpaid parcel tax bill(s) to {(disposition == TaxReceivableDisposition.Forgive ? "forgive" : "reassign to the server treasury")}\n"
                    + string.Join("\n", bills.Take(12).Select(b => $"{b.CycleId} | Parcel {b.ParcelId} | {b.Amount} {b.Currency} base units | Due day {b.DueDay}"))
                    + (bills.Length > 12 ? "\nSee /faction taxlog for more bills." : ""))
                + "\nSettings, holdings, leadership and eligible membership must remain unchanged."
                + $"\nConfirm within 60 seconds by typing: /ledger dissolve {FactionCommandArguments.Quote("faction:" + Faction(l.OwnerId).Name)} confirm {PreviewConfirmation.Code(token)}"
                + $"\nFull-token confirmation:\n/ledger dissolve {l.Id} confirm {token}");
        }
        catch (Exception ex) { return FactionOperationResult.Error(ex.Message); }
    }
    internal FactionOperationResult AcceptDissolution(Caller caller, string reference, string token)
    {
        return Attempt(() =>
        {
            var l = Resolve(caller, reference, EconomyRight.View, false); RequireFactionAvailable(l, EconomyRight.Pay, true); Owner(caller, l);
            if (!dissolutionPreviews.TryMatchShort(Actor(caller), token, Actor(caller), DateTimeOffset.UtcNow, out var quote) || quote.LedgerId != l.Id) throw new InvalidOperationException("Dissolution preview missing or expired.");
            dissolutionPreviews.Remove(Actor(caller));
            if (TaxParcels?.TaxScheduler?.Synchronize() == false)
                throw new RecoveryRequiredException("Tax cutoffs are awaiting processing before dissolution.");
            l = Data().Ledgers.Single(x => x.Id == l.Id);
            var plan = PlanDissolution(l);
            plan.TaxDisposition = quote.TaxDisposition;
            plan.Basis = TaxDissolutionBasis(plan.Basis, plan.TaxDisposition, ReadDissolutionBills(l.OwnerId, plan.TaxDisposition));
            if (plan.Basis != quote.Basis) throw new InvalidOperationException("Dissolution terms changed; request a new preview.");
            plan.ApprovedBy = Actor(caller);
            var next = Data(); var target = next.Ledgers.Single(x => x.Id == l.Id); target.Dissolution = plan;
            Require(Commit(next, "dissolution-approved", Actor(caller), new[] { l.Id }, JsonSerializer.Serialize(plan)));
        });
    }
    internal FactionOperationResult CheckRemoval(string factionId)
    {
        try
        {
            var data = Data();
            if (data.TaxPayments.Any(p => p.Held && p.CreditorId == factionId))
                return FactionOperationResult.RecoveryRequired("Deliver the faction's held tax payments before dissolution.");
            var l = data.Ledgers.FirstOrDefault(l => l.OwnerKind == "faction" && l.OwnerId == factionId && !l.Closed);
            if (l != null && data.ParcelPayments.Any(p => p.State == "pending" && p.LedgerId == l.Id))
                return FactionOperationResult.RecoveryRequired("Resolve the faction's reserved parcel payment before dissolution.");
            if (!initialized) throw new InvalidOperationException("Economy must load before faction dissolution.");
            var bills = ReadDissolutionBills(factionId, l?.Dissolution?.TaxDisposition);
            if (l == null) return FactionOperationResult.Success("No stored faction funds.");
            Ready();
            Movable(l, completingDissolution: true);
            bool hasLinks = data.Coffers.Any(c => !c.Invalidated && c.LedgerId == l.Id);
            if (l.Dissolution == null)
            {
                if (!l.Currencies.Any(c => c.Coins.Count > 0) && !hasLinks && l.Disposal == EconomyDisposal.Server && l.Shares.Count == 0) return FactionOperationResult.Success("Empty default ledger may close.");
                return FactionOperationResult.Error("Review fund disposal before removal: /ledger dissolve " + l.Id);
            }
            if (TaxDissolutionBasis(DissolutionBasis(l), l.Dissolution.TaxDisposition, bills) != l.Dissolution.Basis
                || !config.AllowedDisposalPolicies.Contains(l.Disposal)) throw new InvalidOperationException("Approved dissolution terms changed. Request a fresh /ledger dissolve preview.");
            var currentPlan = PlanDissolution(l);
            if (currentPlan.LeaderUid != l.Dissolution.LeaderUid || JsonSerializer.Serialize(currentPlan.Allocations) != JsonSerializer.Serialize(l.Dissolution.Allocations))
                throw new RecoveryRequiredException("Saved fund disposal allocations differ from the verified calculation; nothing was distributed.");
            return FactionOperationResult.Success("Fund disposal approved.");
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message); }
    }
    private void Distribute(EconomyWorldData data, EconomyLedger l, EconomyDissolution plan)
    {
        if (l.Disposal == EconomyDisposal.Server)
        {
            var server = data.Ledgers.FirstOrDefault(x => x.OwnerKind == "server");
            if (server == null) { server = new() { OwnerKind = "server", OwnerId = "server" }; data.Ledgers.Add(server); }
            Movable(server);
            foreach (var h in l.Currencies) foreach (var g in h.Coins)
                Add(server, h.Tag, new() { Id = g.EntryId, BaseUnits = g.UnitValue }, Template(g), g.Quantity);
        }
        else if (l.Disposal == EconomyDisposal.Split)
            foreach (var a in plan.Allocations) GiveValue(Personal(data, a.PlayerUid), a.Currency, a.Amount);
        l.Currencies.Clear(); l.Dissolution = null; l.Closed = true;
        foreach (var c in data.Coffers.Where(c => c.LedgerId == l.Id)) { c.Invalidated = true; c.X = c.Y = c.Z = null; }
    }
    internal void ApplyRemoval(FactionWorldData candidate, FactionRecord target)
    {
        var l = candidate.Economy.Ledgers.FirstOrDefault(l => l.OwnerKind == "faction" && l.OwnerId == target.Id && !l.Closed);
        if (l == null) return;
        Require(CheckRemoval(target.Id)); var plan = l.Dissolution ?? PlanDissolution(l);
        ApplyTaxDissolution(candidate.Economy, target.Id, plan);
        transactions.PrepareDissolution(candidate.Economy, target, l, plan, Distribute);
    }
}
