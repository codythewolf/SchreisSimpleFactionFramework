namespace FactionFramework;

internal interface IParcelBillingBackend
{
    BillingProgress? PendingBilling { get; }
    TaxCutoffProgress? PendingCutoff { get; }
    bool BillingMayAdvance { get; }
    bool HasQueuedDelivery { get; }
    long FinancialRevision { get; }
    void SaveTaxCutoff(TaxCutoffProgress? cutoff);
    bool ProcessTaxCollections(ParcelService parcels, long day, bool forceFactionTax, double effectiveDay);
    bool SynchronizeTaxCharges(ParcelService parcels, long day);
    bool FinishBilling(ParcelService parcels, double effectiveDay);
}

public sealed partial class EconomyService : IParcelBillingBackend
{
    BillingProgress? IParcelBillingBackend.PendingBilling => PendingBilling;
    TaxCutoffProgress? IParcelBillingBackend.PendingCutoff => PendingCutoff;
    bool IParcelBillingBackend.BillingMayAdvance => BillingMayAdvance;
    bool IParcelBillingBackend.HasQueuedDelivery => false;
    long IParcelBillingBackend.FinancialRevision => 0;
    void IParcelBillingBackend.SaveTaxCutoff(TaxCutoffProgress? cutoff) => SaveTaxCutoff(cutoff);
    bool IParcelBillingBackend.ProcessTaxCollections(ParcelService parcels, long day, bool forceFactionTax, double effectiveDay)
        => ProcessTaxCollections(parcels, day, forceFactionTax, effectiveDay, deferFinancialState: true);
    bool IParcelBillingBackend.SynchronizeTaxCharges(ParcelService parcels, long day)
    {
        SynchronizeTaxCharges(parcels, day);
        return true;
    }
    bool IParcelBillingBackend.FinishBilling(ParcelService parcels, double effectiveDay)
    {
        FinishBilling(parcels, effectiveDay);
        return true;
    }
}
