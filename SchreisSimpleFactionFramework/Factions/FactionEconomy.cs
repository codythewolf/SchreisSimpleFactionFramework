using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed partial class FactionService
{
    internal bool HasCurrencyFactionType(string id) => types.TryGetType(id, out _);
    internal bool InfluenceReferencesCurrency(string tag) => UpkeepUsesCurrency(tag) || types.GetTypes().Any(t =>
        t.Value.Influence?.Upkeep?.Currency == tag || (t.Value.Influence ?? InfluenceSettings.Defaults(t.Key)).Founding
        .Concat((t.Value.Influence ?? InfluenceSettings.Defaults(t.Key)).Relocation).Any(r => r.Type.Reference == tag && r.Type.Kind is InfluenceRuleKind.CurrencyCost or InfluenceRuleKind.LedgerBalance));
    private FactionWorldData? economyReadSource;
    private EconomyReadState? economyReads;
    private void InvalidateEconomyReads()
    {
        economyReadSource = null;
        economyReads = null;
    }
    internal EconomyReadState ReadEconomy()
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        if (!ReferenceEquals(economyReadSource, factionData))
        {
            economyReads = new EconomyReadState(factionData);
            economyReadSource = factionData;
        }
        return economyReads!;
    }
    internal bool IsCurrentEconomyRead(EconomyReadState read)
        => IsLoaded && ReferenceEquals(economyReadSource, factionData) && ReferenceEquals(economyReads, read);
    internal System.Func<string, FactionOperationResult>? CheckEconomyRemoval { get; set; }
    internal Action<FactionWorldData, FactionRecord>? ApplyEconomyRemoval { get; set; }
    internal System.Func<IReadOnlyDictionary<string, TaxReceivableDisposition>>? JournalTaxReceivableDispositions { get; set; }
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
        return factionData.Economy.TransactionEvidence.Where(t => t.State == TransactionState.Posted
            && t.WalletPayment != null && (t.Actor == player || t.WalletPayment.RecipientUid == player))
            .Select(t => t.Id).ToArray();
    }

    internal EconomyTransaction? TransactionSnapshot(string id)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        return new TransactionArchiveStore(api).Resolve(factionData.Economy, new[] { id }).SingleOrDefault();
    }

    internal EconomyTransaction? TransactionEvidenceSnapshot(string id)
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        var record = factionData.Economy.TransactionEvidence.SingleOrDefault(t => t.Id == id);
        return record == null ? null : EconomyService.Copy(record);
    }

    internal IReadOnlyDictionary<string, TaxReceivableDisposition> TaxReceivableDispositionSnapshot()
    {
        if (!IsLoaded) throw new RecoveryRequiredException("Faction/economy world data unavailable. " + LoadError);
        return JournalTaxReceivableDispositions?.Invoke() ?? ParcelTaxData.DissolvedBillIndex(factionData.Economy.TaxReceivableResolutions.Values);
    }
    internal FactionOperationResult CommitEconomy(EconomyWorldData value)
    {
        if (!IsLoaded) return FactionOperationResult.RecoveryRequired("Faction/economy register unavailable. " + LoadError);
        value.Validate();
        if (JsonSize.Bytes(value) > 64 * 1024 * 1024)
            return FactionOperationResult.Error("Economy register exceeds the 64 MiB technical safeguard. No funds changed.");
        var candidate = factionData.CopyWithEconomy(value);
        return SaveAndActivate(candidate, economyWrite: true);
    }
    private static void ValidateEconomyOwners(FactionWorldData value)
    {
        if (JsonSize.Bytes(value.Economy) > 64 * 1024 * 1024)
            throw new InvalidOperationException("Economy register exceeds the 64 MiB technical safeguard.");
        if (value.Economy.Ledgers.Any(l => l.OwnerKind == "faction" && !l.Closed && !value.Factions.Any(f => f.Id == l.OwnerId)))
            throw new InvalidOperationException("A live faction ledger cannot outlive its faction; apply fund disposal in the deletion transaction.");
        if (value.Factions.Any(f => value.Economy.TaxReceivableResolutions.ContainsKey(f.Id)))
            throw new InvalidOperationException("Tax receivable resolution requires completed faction dissolution.");
    }
    internal string[] EconomyBeneficiaries(string id) => new FactionMembershipModel(factionData.Factions, types.GetTypes()).Beneficiaries(id).Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
    internal (bool Effective, bool Benefits) ReadMemberStanding(string factionId, string playerUid)
        => new FactionMembershipModel(factionData.Factions, types.GetTypes()).MemberStanding(factionId, playerUid);
}
