using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public sealed partial class EconomyService
{
    public bool IsCurrencyReferenced(string tag)
    {
        if (config.CofferCost?.CurrencyId == tag) return true;
        if (!initialized) return false;
        // A snapshot includes the retained transaction history. Reuse it for this read-only query.
        var data = Data();
        return data.Ledgers.Any(l => l.Currencies.Any(c => c.Tag == tag && c.Coins.Count > 0))
            || data.Coffers.Any(c => !c.Invalidated && c.Currency == tag)
            || data.Transactions.Any(t => t.ParcelSale?.CurrencyTag == tag && t.State is TransactionState.Pending or TransactionState.Held)
            || data.Transactions.Any(t => t.State == TransactionState.Pending && t.Fee?.Costs.Any(c => c.CurrencyId == tag) == true)
            || data.TaxPayments.Any(p => p.HasUndisbursedFunds && p.Currency == tag);
    }
    internal FactionOperationResult ChangeCatalogue(CurrencyCatalogue previous, CurrencyCatalogue next, Action persist)
    {
        if (!initialized) return !initializationAttempted
            ? FactionOperationResult.Success("Catalogue will be reconciled when world data loads.")
            : FactionOperationResult.RecoveryRequired("Economy initialization failed. Restore its configuration/evidence, then use /ledger reconcilecatalogue or restart before changing currency definitions.");
        try
        {
            TransactionService.RequireBillingComplete(factions.BillingRestrictions);
            var data = Data();
            if (data.CatalogueIntent != null)
            { CompleteCatalogueIntent(data, next); return FactionOperationResult.Success("Pending catalogue migration reconciled."); }
            Ready();
            string after = JsonSerializer.Serialize(next);
            if (data.Catalogue == after) { persist(); return FactionOperationResult.Success("Catalogue saved."); }
            // Validate all holdings before writing either the intent or the configuration.
            MigrateCatalogue(data, previous, next);
            data.CatalogueIntent = new() { Before = JsonSerializer.Serialize(previous), After = after };
            Require(transactions.PrepareCatalogue(data));
            Exception? writeError = null;
            try { persist(); } catch (Exception ex) { writeError = ex; }
            var actual = api.LoadModConfig<CurrencyCatalogue>(CurrencyService.ConfigName) ?? throw new RecoveryRequiredException("Cannot verify catalogue write. Migration intent retained.");
            string observed = JsonSerializer.Serialize(actual);
            if (!CurrencyCatalogueMigration.Equal(observed, after) && !CurrencyCatalogueMigration.Equal(observed, data.CatalogueIntent.Before)) throw new RecoveryRequiredException("Catalogue write has an unknown outcome. Migration intent retained.");
            CompleteCatalogueIntent(Data(), actual);
            if (!CurrencyCatalogueMigration.Equal(observed, after)) return FactionOperationResult.Error("Catalogue write rejected; previous configuration and holdings retained. " + writeError?.Message);
            return FactionOperationResult.Success("Catalogue and all affected holdings migrated.");
        }
        catch (Exception ex)
        {
            bool uncertain;
            try { uncertain = Data().CatalogueIntent != null; } catch { uncertain = true; }
            return uncertain || RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Catalogue migration requires administrator review: " + ex.Message) : FactionOperationResult.Error("Catalogue migration rejected: " + ex.Message);
        }
    }
    private void CompleteCatalogueIntent(EconomyWorldData data, CurrencyCatalogue actual)
    {
        var intent = data.CatalogueIntent ?? throw new InvalidOperationException("Missing catalogue intent.");
        string observed = JsonSerializer.Serialize(actual);
        if (CurrencyCatalogueMigration.Equal(observed, intent.After))
        {
            var migrated = MigrateCatalogue(data, JsonSerializer.Deserialize<CurrencyCatalogue>(intent.Before)!, actual);
            migrated.CatalogueIntent = null;
            Require(transactions.FinishCatalogue(migrated, intent, accepted: true));
        }
        else if (CurrencyCatalogueMigration.Equal(observed, intent.Before))
        {
            data.CatalogueIntent = null;
            Require(transactions.FinishCatalogue(data, intent, accepted: false));
        }
        else throw new RecoveryRequiredException("Current catalogue matches neither side of the pending migration; inspect world/configuration backups together.");
    }
    private EconomyWorldData MigrateCatalogue(EconomyWorldData original, CurrencyCatalogue previous, CurrencyCatalogue nextCatalogue)
    {
        if (original.ParcelPayments.Any(p => p.State == "pending")) throw new RecoveryRequiredException("Resolve reserved parcel payments before changing the currency catalogue.");
        if (original.TaxPayments.Any(p => p.HasUndisbursedFunds && !nextCatalogue.Currencies.ContainsKey(p.Currency)))
            throw new InvalidOperationException("Cannot remove a currency while a held tax payment references it.");
        previous.Validate(); nextCatalogue.Validate();
        CurrencyCatalogueMigration.ValidateTransition(previous, nextCatalogue);
        bool idsOnly = previous.SchemaVersion == 1 && nextCatalogue.SchemaVersion == 2
            && CurrencyCatalogueMigration.Equal(JsonSerializer.Serialize(CurrencyCatalogueMigration.NumericIds(previous)), JsonSerializer.Serialize(nextCatalogue));
        var next = original.Copy();
        foreach (var ledger in next.Ledgers)
        foreach (var h in ledger.Currencies.ToArray())
        {
            if (!nextCatalogue.Currencies.TryGetValue(h.Tag, out var definition))
            {
                if (h.Coins.Count != 0 || next.Coffers.Any(c => !c.Invalidated && c.Currency == h.Tag)) throw new InvalidOperationException("Cannot remove a currency type while holdings or Coffer reservations reference it.");
                ledger.Currencies.Remove(h); continue;
            }
            if (h.Coins.Count == 0) continue;
            if (!idsOnly)
            {
                if (ledger.Frozen || ledger.Dissolution != null) throw new InvalidOperationException("Resolve frozen/dissolving ledgers before catalogue migration.");
                Movable(ledger);
            }
            var oldGroups = h.Coins.ToArray(); h.Coins.Clear(); long convert = 0;
            foreach (var group in oldGroups)
            {
                var oldEntry = previous.Currencies.GetValueOrDefault(h.Tag)?.Items.SingleOrDefault(e => e.Id == group.EntryId)
                    ?? throw new InvalidOperationException("Stored coin group references an unknown previous catalogue entry; holdings were not converted.");
                if (oldEntry.BaseUnits != group.UnitValue) throw new InvalidOperationException("Stored coin value differs from its previous catalogue entry; holdings require review before migration.");
                string entryId = previous.SchemaVersion == 1 && nextCatalogue.SchemaVersion == 2
                    ? definition.LegacyItemIds.GetValueOrDefault(group.EntryId, group.EntryId) : group.EntryId;
                var entry = definition.Items.SingleOrDefault(e => e.Id == entryId);
                if (entry == null) { convert = checked(convert + checked(group.Quantity * group.UnitValue)); continue; }
                if (entry.BaseUnits is not > 0) throw new InvalidOperationException("An entry holding funds requires a positive value, even when disabled.");
                group.EntryId = entry.Id;
                bool identityChanged = oldEntry.ItemCode != entry.ItemCode
                    || !CurrencyCatalogue.SameAttributes(oldEntry.IdentityAttributes, entry.IdentityAttributes)
                    || !CurrencyCatalogue.SameAttributes(oldEntry.OutputAttributes, entry.OutputAttributes);
                if (identityChanged) Add(ledger, h.Tag, entry, currency.CreateStack(entry), group.Quantity);
                else { group.UnitValue = entry.BaseUnits.Value; h.Coins.Add(group); }
            }
            if (convert > 0)
            {
                var usable = Copy(definition); usable.Items.RemoveAll(e => !e.Enabled);
                GiveValue(ledger, h.Tag, convert, usable);
            }
        }
        if (idsOnly)
            foreach (var ledger in next.Ledgers.Where(l => l.Dissolution != null))
            {
                var before = original.Ledgers.Single(l => l.Id == ledger.Id);
                var disposition = before.Dissolution!.TaxDisposition;
                var bills = ReadDissolutionBills(ledger.OwnerId, disposition);
                if (before.Dissolution.Basis == TaxDissolutionBasis(DissolutionBasis(before, original.Catalogue), disposition, bills))
                    ledger.Dissolution!.Basis = TaxDissolutionBasis(DissolutionBasis(ledger, JsonSerializer.Serialize(nextCatalogue)), disposition, bills);
            }
        next.Catalogue = JsonSerializer.Serialize(nextCatalogue); next.Validate(); return next;
    }
}
