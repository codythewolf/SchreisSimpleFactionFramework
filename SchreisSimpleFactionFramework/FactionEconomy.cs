using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public sealed partial class FactionService
{
    internal System.Func<string, FactionOperationResult>? CheckEconomyRemoval { get; set; }
    internal Action<FactionWorldData, FactionRecord>? ApplyEconomyRemoval { get; set; }
    internal EconomyWorldData EconomySnapshot()
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        return factionData.Economy.Copy();
    }
    internal EconomyTaxPayment[] TaxPaymentsSnapshot()
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        return factionData.Economy.TaxPayments.ToArray();
    }

    internal IReadOnlyList<string> PostedWalletPaymentIds(string player)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        return factionData.Economy.Transactions.Where(t => t.State == TransactionState.Posted
            && t.WalletPayment != null && (t.Actor == player || t.WalletPayment.RecipientUid == player))
            .Select(t => t.Id).ToArray();
    }

    internal EconomyTransaction? TransactionSnapshot(string id)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        var entry = factionData.Economy.Transactions.FirstOrDefault(t => t.Id == id);
        return entry == null ? null : EconomyService.Copy(entry);
    }

    internal IReadOnlyDictionary<string, TaxReceivableDisposition> TaxReceivableDispositionSnapshot()
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        return ParcelTaxData.DissolvedBillIndex(factionData.Economy.TaxReceivableResolutions.Values);
    }
    internal FactionOperationResult CommitEconomy(EconomyWorldData value)
    {
        if (!IsLoaded) return FactionOperationResult.RecoveryRequired("Faction/economy register unavailable. " + LoadError);
        value.Validate();
        if (JsonSerializer.SerializeToUtf8Bytes(value).Length > 64 * 1024 * 1024)
            return FactionOperationResult.Error("Economy register exceeds the 64 MiB technical safeguard. No funds changed.");
        var candidate = factionData.Copy(); candidate.Economy = value.Copy();
        return SaveAndActivate(candidate, economyWrite: true);
    }
    private static void ValidateEconomyOwners(FactionWorldData value)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(value.Economy).Length > 64 * 1024 * 1024)
            throw new InvalidOperationException("Economy register exceeds the 64 MiB technical safeguard.");
        if (value.Economy.Ledgers.Any(l => l.OwnerKind == "faction" && !l.Closed && !value.Factions.Any(f => f.Id == l.OwnerId)))
            throw new InvalidOperationException("A live faction ledger cannot outlive its faction; apply fund disposal in the deletion transaction.");
        if (value.Factions.Any(f => value.Economy.TaxReceivableResolutions.ContainsKey(f.Id)))
            throw new InvalidOperationException("Tax receivable resolution requires completed faction dissolution.");
    }
    internal string[] EconomyBeneficiaries(string id) => new FactionMembershipModel(factionData.Factions, types.GetTypes()).Beneficiaries(id).Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
}
