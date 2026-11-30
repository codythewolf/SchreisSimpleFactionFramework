using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed class JournalBillingDomain(FactionService factions, ParcelService parcels, EconomyConfig pacing) : IDisposable
{
    private long parcelVersion = -1;
    private object? membershipVersion, upkeepVersion, dispositionVersion;
    private Dictionary<string, JournalRecurringBill> terms = new(StringComparer.Ordinal);
    private JournalBillingCalendar? calendar;

    internal FactionService Factions => factions;
    internal ParcelService Parcels => parcels;
    internal EconomyConfig Pacing { get; set; } = pacing;
    internal JournalBillingEnvironment Environment => new(Bill, CreditorAvailable, AuthorizeLedgerPayment,
        (caller, id, terms) => AuthorizePayment(caller, id, terms, null), AuthorizeForgiveness, () => parcels.CurrentTaxGameDay);

    internal void Attach(JournalBillingCalendar owner, JournalCoordinator bank)
    {
        Pacing.Validate();
        Require(calendar == null && factions.IsLoaded && parcels.IsLoaded, "Load both world registers before starting journal billing.");
        Require(factions.JournalBillFunded == null && factions.JournalBillForgiveness == null && factions.JournalPendingBills == null
            && factions.JournalBillingProgress == null && factions.JournalTaxCutoff == null
            && factions.JournalTaxReceivableDispositions == null
            && factions.PendingTaxCutoff == null && factions.PendingBilling == null && !factions.HasLegacyFinancialRecords,
            "Another billing owner or legacy settlements are present.");
        parcels.CheckDissolvedTaxEvidence(bank.Read().TaxReceivableResolutions);
        calendar = owner;
        factions.JournalBillFunded = id => bank.Read().RecurringChargeFunded(id);
        factions.JournalBillForgiveness = id => bank.Read().Transaction(id)?.Forgiveness;
        factions.JournalPendingBills = () => bank.Read().PendingBillDebits;
        factions.JournalBillingProgress = () => owner.PendingBilling;
        factions.JournalTaxCutoff = () => owner.PendingCutoff;
        factions.JournalTaxReceivableDispositions = () => bank.Read().TaxReceivableDispositions;
    }

    internal IEnumerable<string> IssuedBills(long day) => Terms().Where(p => p.Value.Issued.DueDay <= day)
        .OrderBy(p => p.Value.Issued.DueDay).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key);

    private JournalRecurringBill? Bill(string id) => Terms().GetValueOrDefault(id);

    private Dictionary<string, JournalRecurringBill> Terms()
    {
        long parcelsRevision = parcels.TaxRevision;
        object? membership = factions.MembershipChargeVersion, upkeep = factions.UpkeepChargeVersion;
        var dispositions = factions.JournalTaxReceivableDispositions?.Invoke();
        if (parcelVersion == parcelsRevision && ReferenceEquals(membershipVersion, membership) && ReferenceEquals(upkeepVersion, upkeep)
            && ReferenceEquals(dispositionVersion, dispositions))
            return terms;
        terms = parcels.ReadTaxChargeTerms(long.MaxValue).Concat(factions.ReadFactionChargeTerms(long.MaxValue))
            .ToDictionary(b => b.Id, b => new JournalRecurringBill(b.Issued, b.Current,
                "The authoritative billing register revised or cleared this charge."), StringComparer.Ordinal);
        parcelVersion = parcelsRevision; membershipVersion = membership; upkeepVersion = upkeep; dispositionVersion = dispositions;
        return terms;
    }

    private bool CreditorAvailable(Party creditor) => creditor.Kind == PartyKind.Server
        || creditor.Kind == PartyKind.Faction && factions.ParcelOwnerRecord(creditor.Id) is { RemovalPending: false };

    private ParcelTaxCollectionBill AuthorizeForgiveness(Caller caller, string id)
    {
        Require(calendar is { PendingBilling: null, PendingCutoff: null }, "Finish the pending tax cutoff before forgiving a bill.");
        var bill = factions.CurrentMembershipTaxBill(id, (long)Math.Floor(parcels.CurrentTaxGameDay)) ?? parcels.ReadBillForForgiveness(id);
        factions.RequireForgivenessPermission(caller, bill.CreditorId);
        return bill;
    }

    private void AuthorizeLedgerPayment(Caller caller, string id, RecurringChargeTerms terms, LedgerDefinition ledger)
        => AuthorizePayment(caller, id, terms, ledger);

    private void AuthorizePayment(Caller caller, string id, RecurringChargeTerms terms, LedgerDefinition? ledger)
    {
        string? player = caller.Player?.PlayerUID;
        long day = (long)Math.Floor(parcels.CurrentTaxGameDay);
        if (terms.Kind == "membership")
        {
            var bill = factions.CurrentMembershipTaxBill(id, day);
            Require(player != null && bill?.PayerId == player, "This membership bill is not payable by you.");
            calendar!.RequireManualPriority(bill!, ledger?.Owner);
            return;
        }
        if (terms.Kind == "upkeep")
        {
            Require(ledger != null, "SoI upkeep requires ledger payment.");
            var owner = factions.ParcelOwnerRecord(terms.PayerId) ?? throw new InvalidOperationException("This upkeep faction is unavailable.");
            FactionAuthorization.RequirePermission(owner, caller, FactionPermission.LedgerPay, changing: true);
            Require(!FactionTaxes(day).Any(b => b.PayerId == owner.Id), "Settle the faction's unpaid taxes before paying SoI upkeep.");
            var fee = PayableUpkeep(day).SingleOrDefault(b => b.CycleId == id) ?? throw new InvalidOperationException("This upkeep bill is not payable.");
            calendar!.RequireManualPriority(fee, ledger.Owner);
            return;
        }
        Require(terms.Kind is "parcel" or "maintenance", "This bill requires ledger payment.");
        var (parcel, payable) = parcels.ReadJournalPaymentTarget(id, day);
        if (parcel.OwnerKind == "faction" && factions.ParcelOwnerRecord(parcel.OwnerId) is { } faction)
            FactionAuthorization.RequirePermission(faction, caller, FactionPermission.PayParcelTaxes, changing: true);
        else if (!caller.HasPrivilege(Privilege.controlserver) && (player == null || parcel.OwnerKind != "player" || parcel.OwnerId != player))
            throw new UnauthorizedAccessException("You do not have permission to pay this parcel bill.");
        calendar!.RequireManualPriority(payable, ledger?.Owner);
    }

    internal List<ParcelTaxCollectionBill> PayableUpkeep(long day) => factions.OutstandingUpkeep()
        .Where(b => b.DueDay <= day && factions.ParcelOwnerRecord(b.FactionId) is { RemovalPending: false }).Select(EconomyService.UpkeepBill).ToList();

    internal bool ReferencesCurrency(string tag) => parcels.IsCurrencyReferenced(tag) || factions.MembershipTaxUsesCurrency(tag)
        || factions.UpkeepUsesCurrency(tag);

    internal IReadOnlyList<string> UnpaidFactionDebtors(long day) => FactionTaxes(day).Select(t => t.PayerId).Distinct().ToArray();

    internal bool HasOutstandingCharge(string ownerKind, string owner, string currency, long day)
        => Terms().Any(b => b.Value.Current.DueDay <= day && b.Value.Current.PayerKind == ownerKind && b.Value.Current.PayerId == owner
            && b.Value.Current.Currency == currency && b.Value.Current.Amount > 0 && !factions.JournalBillSettled(b.Key));

    internal void ApplyFinancialState(long day, double effectiveDay) => factions.ApplyInfluenceFinancialState(FactionTaxes(day), effectiveDay);

    private ParcelTaxCollectionBill[] FactionTaxes(long day) => parcels.PayableJournalTaxes(day, includePendingCreditors: true)
        .Where(t => t.PayerKind == "faction").ToArray();

    public void Dispose()
    {
        if (calendar == null) return;
        factions.JournalBillFunded = null;
        factions.JournalBillForgiveness = null;
        factions.JournalPendingBills = null;
        factions.JournalBillingProgress = null;
        factions.JournalTaxCutoff = null;
        factions.JournalTaxReceivableDispositions = null;
        calendar = null;
        parcelVersion = -1;
        membershipVersion = upkeepVersion = dispositionVersion = null;
        terms.Clear();
    }
}
