using System;
using System.Collections.Generic;

namespace FactionFramework;

public sealed class ParcelWildernessConfig
{
    public int SchemaVersion { get; set; } = 1;
    public bool Enabled { get; set; }
    public bool PriceConfigured { get; set; }
    public string? CurrencyTag { get; set; }
    public long FixedCurrencyFee { get; set; }
    public long CurrencyPerSquareBlock { get; set; }
    public long MinimumArea { get; set; } = 1;
    public long MaximumArea { get; set; } = 10000;
    public List<ParcelItemRequirement> Requirements { get; set; } = new();
    public void Validate()
    {
        if (SchemaVersion != 1 || MinimumArea < 1 || MaximumArea < MinimumArea || MaximumArea > int.MaxValue
            || FixedCurrencyFee < 0 || FixedCurrencyFee > CurrencyMath.MaxValue || CurrencyPerSquareBlock < 0 || CurrencyPerSquareBlock > CurrencyMath.MaxValue
            || (Enabled && !PriceConfigured) || (!PriceConfigured && (CurrencyTag != null || FixedCurrencyFee != 0 || CurrencyPerSquareBlock != 0))
            || (CurrencyTag == null ? FixedCurrencyFee != 0 || CurrencyPerSquareBlock != 0 : !CurrencyCatalogue.IsId(CurrencyTag)))
            throw new InvalidOperationException("Invalid land-operation configuration, area limits or fees. Choose fees or free explicitly before enabling.");
        new ParcelPurchaseOffer { PriceConfigured = true, Requirements = Requirements }.Validate();
    }
    public CurrencyCost? Cost(long area)
    {
        Validate();
        if (area < MinimumArea || area > MaximumArea) throw new InvalidOperationException($"Selected new area must be {MinimumArea}-{MaximumArea} square blocks.");
        long total = checked(FixedCurrencyFee + checked(area * CurrencyPerSquareBlock));
        if (total > CurrencyMath.MaxValue) throw new InvalidOperationException("Total land-operation fee exceeds the supported currency limit.");
        return total == 0 ? null : new CurrencyCost { CurrencyId = CurrencyTag!, BaseUnits = total };
    }
}
