using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public enum BillingPhase { HeldCredits, Players, Factions, Upkeep, FinancialState }
public sealed record BillingScope(string Kind, string Owner, string Currency);
public sealed record BillingRetry(string Cycle, string Creditor, TaxRetryOutcome Outcome);

// Cursor and money changes are published together. Lists contain detached immutable terms,
// never references to mutable feature registers or live ledger objects.
public sealed class BillingProgress
{
    [System.Text.Json.Serialization.JsonRequired] public long Day { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public double EffectiveDay { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public string StartedUtc { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    [System.Text.Json.Serialization.JsonRequired] public bool Paused { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public bool DeliveryOnly { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public BillingPhase Phase { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public int Cursor { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public long Attempts { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public bool PassProgressed { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public long ParcelIssuance { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public long MembershipIssuance { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public List<string> Held { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<ParcelTaxCollectionBill> Players { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<ParcelTaxCollectionBill> Factions { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<ParcelTaxCollectionBill> Upkeep { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<BillingScope> Scopes { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<BillingScope> Blocked { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<string> UpkeepBlocked { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<BillingRetry> Retries { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<string> ParcelIds { get; set; } = [];
    [System.Text.Json.Serialization.JsonRequired] public List<string> FactionIds { get; set; } = [];

    internal BillingProgress Copy() => EconomyCopies.Billing(this);

    internal List<ParcelTaxCollectionBill> CurrentBills => Phase switch
    {
        BillingPhase.Players => Players,
        BillingPhase.Factions => Factions,
        BillingPhase.Upkeep => Upkeep,
        _ => throw new InvalidOperationException("This billing phase has no assessment list.")
    };

    internal bool AdvancePhase(Func<string, bool> funded, Func<List<string>> factionTaxDebtors)
    {
        int count = Phase switch
        {
            BillingPhase.HeldCredits => Held.Count,
            BillingPhase.FinancialState => 0,
            _ => CurrentBills.Count
        };
        if (Cursor < count || Phase == BillingPhase.FinancialState) return false;
        if (Phase == BillingPhase.Factions)
        {
            Factions.RemoveAll(b => funded(b.CycleId));
            if (PassProgressed && Factions.Count > 0)
            {
                PassProgressed = false; Cursor = 0; Blocked.Clear();
                return true;
            }
            UpkeepBlocked = factionTaxDebtors();
        }
        Phase++;
        Cursor = 0; PassProgressed = false; Blocked.Clear();
        return true;
    }

    internal void Validate()
    {
        if (Day < 0 || !double.IsFinite(EffectiveDay) || EffectiveDay < Day || !DateTimeOffset.TryParse(StartedUtc, out _)
            || !Enum.IsDefined(Phase) || Cursor < 0 || Attempts < 0 || ParcelIssuance < 0 || MembershipIssuance < 0
            || Held == null || Players == null || Factions == null || Upkeep == null || Scopes == null || Blocked == null
            || UpkeepBlocked == null || Retries == null || ParcelIds == null || FactionIds == null || Held.Any(string.IsNullOrWhiteSpace)
            || ParcelIds.Concat(FactionIds).Any(string.IsNullOrWhiteSpace)
            || Players.Concat(Factions).Concat(Upkeep).Any(b => b == null || string.IsNullOrWhiteSpace(b.CycleId)
                || b.PayerKind is not ("player" or "faction") || string.IsNullOrWhiteSpace(b.PayerId)
                || string.IsNullOrWhiteSpace(b.CreditorId) || !CurrencyCatalogue.IsId(b.Currency) || b.IssuanceOrder < 0 || b.Amount <= 0 || b.Amount > CurrencyMath.MaxValue)
            || Scopes.Concat(Blocked).Any(s => s == null || s.Kind is not ("player" or "faction")
                || string.IsNullOrWhiteSpace(s.Owner) || !CurrencyCatalogue.IsId(s.Currency))
            || Retries.Any(r => r == null || !Enum.IsDefined(r.Outcome) || string.IsNullOrWhiteSpace(r.Cycle) || string.IsNullOrWhiteSpace(r.Creditor)))
            throw new InvalidOperationException("Invalid saved billing continuation.");
        int count = Phase switch
        {
            BillingPhase.HeldCredits => Held.Count, BillingPhase.Players => Players.Count,
            BillingPhase.Factions => Factions.Count, BillingPhase.Upkeep => Upkeep.Count, _ => 0
        };
        if (Cursor > count || Scopes.Distinct().Count() != Scopes.Count || Held.Distinct().Count() != Held.Count)
            throw new InvalidOperationException("Invalid saved billing cursor or duplicate scope.");
        var bills = Players.Concat(Factions).Concat(Upkeep).ToArray();
        if (bills.Select(b => b.CycleId).Distinct().Count() != bills.Length
            || Players.Any(b => b.PayerKind != "player" || b.Upkeep)
            || Factions.Any(b => b.PayerKind != "faction" || b.Membership || b.Upkeep)
            || Upkeep.Any(b => b.PayerKind != "faction" || !b.Upkeep || b.Membership || b.CreditorId != "server")
            || DeliveryOnly && bills.Length != 0 || Blocked.Any(s => !Scopes.Contains(s)))
            throw new InvalidOperationException("Invalid saved billing cohort or priority partition.");
    }
}

public sealed partial class EconomyWorldData
{
    public BillingProgress? Billing { get; set; }
}

public sealed partial class FactionService
{
    internal BillingProgress? PendingBilling => IsLoaded ? JournalBillingProgress?.Invoke() ?? factionData.Economy.Billing : null;
}
