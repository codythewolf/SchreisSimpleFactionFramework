using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Server;

namespace FactionFramework;

public static class InfluencePermissions
{
    public static readonly FactionPermission[] All = FactionPermissionAliases.Resolve("manageSOI");
    public static FactionPermission[] Resolve(string value) => FactionPermissionAliases.Resolve(value);
}

public sealed partial class FactionService
{
    internal IReadOnlyList<InfluenceRecord>? MapInfluence => IsLoaded ? factionData.Influence.Records : null;

    internal FactionWorldData InfluenceSnapshot()
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/SoI register unavailable. " + LoadError);
        return factionData.Copy();
    }
    internal TerritoryOutboxData TerritorySnapshot()
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/SoI register unavailable. " + LoadError);
        return factionData.Territory.Copy();
    }
    internal FactionOperationResult CommitInfluence(FactionWorldData candidate, double? effectiveDay = null)
        => SaveAndActivate(candidate, economyWrite: true, influenceWrite: true, effectiveDay: effectiveDay);

    internal bool HasInfluenceOperation(string id)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/SoI register unavailable. " + LoadError);
        return factionData.Influence.Operations.Any(o => o.Id == id);
    }

    private static void ValidateInfluenceFinance(FactionWorldData world)
    {
        (world.Influence.Upkeep ?? throw new InvalidOperationException("Missing SoI upkeep register.")).Validate(world.Influence, world.Economy);
        var transactions = world.Economy.TransactionEvidence.ToDictionary(t => t.Id, StringComparer.Ordinal);
        foreach (var operation in world.Influence.Operations.Where(o => o.Kind is "found" or "relocate"))
        {
            var payment = InfluencePaymentEvidence.Read(operation);
            transactions.TryGetValue(operation.Id, out var audit);
            if (payment.JournalOrder != null)
            {
                if (audit != null) throw new InvalidOperationException("An SoI fee has both legacy and replacement journal evidence.");
                continue;
            }
            if (audit?.Fee is { } fee && (fee.Kind != "influence" || fee.FactionId != operation.FactionId
                || fee.ReferenceId != operation.InfluenceId || fee.LedgerId != payment.Ledger || audit.Actor != operation.Actor
                || !TransactionService.SameCosts(fee.Costs, payment.Costs)
                || audit.State != TransactionState.Posted && (payment.Ledger != null || audit.State != TransactionState.Pending)))
                throw new InvalidOperationException("SoI completion disagrees with its fee transaction.");
            if (payment.Ledger == null)
            {
                if (audit?.Operation == "influence-payment") throw new InvalidOperationException("Unexpected ledger debit for inventory-funded influence.");
                continue;
            }
            if (audit == null || audit.Operation != "influence-payment" || audit.Actor != operation.Actor || audit.LedgerIds.Count != 1 || audit.LedgerIds[0] != payment.Ledger
                || audit.Changes.Any(c => !payment.Costs.Any(cost => cost.CurrencyId == c.Currency))
                || audit.ArchivedDeltas?.Any(c => c.LedgerId != payment.Ledger || !payment.Costs.Any(cost => cost.CurrencyId == c.Currency)) == true)
                throw new InvalidOperationException("SoI completion lacks matching ledger debit evidence.");
            foreach (var cost in payment.Costs)
                if ((audit.ArchivedDeltas == null
                    ? audit.Changes.Where(c => c.Currency == cost.CurrencyId).Aggregate(0L, (sum, c) => checked(sum + checked(c.Before * c.BeforeUnitValue) - checked(c.After * c.UnitValue)))
                    : -audit.ArchivedDeltas.Where(c => c.Currency == cost.CurrencyId).Sum(c => c.Amount)) != cost.BaseUnits)
                    throw new InvalidOperationException("SoI ledger debit does not match the recorded currency bundle.");
        }
    }

    internal bool HasInfluenceOutcome(CurrencyTransaction transaction)
    {
        var world = InfluenceSnapshot();
        var operation = world.Influence.Operations.SingleOrDefault(o => o.Id == transaction.ActionId);
        if (operation == null) return false;
        string expected = JsonSerializer.Serialize(new { Costs = transaction.Costs, Ledger = transaction.PaymentLedgerId });
        using var details = JsonDocument.Parse(operation.Details);
        if (operation.Kind is not ("found" or "relocate") || operation.InfluenceId != transaction.ReferenceId || operation.Actor != transaction.PayerUid
            || details.RootElement.GetProperty("Payment").GetString() != expected)
            throw new RecoveryRequiredException("SoI completion and payment journal disagree.");
        return true;
    }
    internal bool HasJournalInfluenceOutcome(string id, string kind, string faction, string influence, string actor,
        string? ledger, IReadOnlyDictionary<string, long> costs, string orderHash)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/SoI evidence is unavailable. " + LoadError);
        var operation = factionData.Influence.Operations.SingleOrDefault(row => row.Id == id);
        if (operation == null) return false;
        var payment = InfluencePaymentEvidence.Read(operation);
        if (operation.Kind != kind || operation.FactionId != faction || operation.InfluenceId != influence
            || operation.Actor != actor || payment.JournalOrder != orderHash || payment.Ledger != ledger
            || payment.Costs.Count != costs.Count || payment.Costs.Any(cost => costs.GetValueOrDefault(cost.CurrencyId) != cost.BaseUnits))
            throw new RecoveryRequiredException("SoI action and its journal fee disagree.");
        return true;
    }

    internal IEnumerable<string> JournalInfluenceOutcomes()
        => factionData.Influence.Operations.Where(operation => operation.Kind is "found" or "relocate")
            .Where(operation => InfluencePaymentEvidence.Read(operation).JournalOrder != null).Select(operation => operation.Id);
    private void RemoveInfluenceForDissolution(FactionWorldData candidate, FactionRecord target)
    {
        var influence = candidate.Influence;
        var removed = influence.Records.Where(r => r.FactionId == target.Id).ToArray();
        var grants = influence.Grants.Where(g => g.FactionId == target.Id && g.State == "unused").ToArray();
        var shortages = influence.Shortages.Where(s => s.FactionId == target.Id).ToArray();
        if (removed.Length == 0 && grants.Length == 0 && shortages.Length == 0) return;
        foreach (var grant in grants)
        {
            string id = Guid.NewGuid().ToString("N"); grant.State = "revoked"; grant.OperationId = id;
            influence.Operations.Add(new() { Id = id, Kind = "revokegrant", FactionId = target.Id, Actor = "server", Utc = DateTimeOffset.UtcNow, GameDays = api.World.Calendar.TotalDays, Details = "Faction dissolution: " + grant.Id });
        }
        influence.Records.RemoveAll(r => r.FactionId == target.Id);
        influence.Shortages.RemoveAll(s => s.FactionId == target.Id);
        influence.Operations.Add(new() { Id = Guid.NewGuid().ToString("N"), Kind = "dissolve", FactionId = target.Id, Actor = "server", Utc = DateTimeOffset.UtcNow, GameDays = api.World.Calendar.TotalDays,
            Details = JsonSerializer.Serialize(new { RemovedInfluenceIds = removed.Select(r => r.Id).ToArray(), ClearedShortages = shortages }) });
        influence.Revision = checked(influence.Revision + 1);
    }
}
