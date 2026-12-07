using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CurrencyMathTests
{
    [Fact]
    public void PresetsUseExactThenLongestPrefixAndDoNotCrossDomains()
    {
        var catalogue = new CurrencyCatalogue { CapturePresets = new()
        {
            ["coinage"] = new()
            {
                ["coin-*"] = new() { RequiredAttributes = ["broad"] },
                ["coin-copper-*"] = new() { RequiredAttributes = ["narrow"] },
                ["coin-copper-small"] = new() { RequiredAttributes = ["exact"] }
            }
        } };
        catalogue.Validate();
        Assert.Equal("exact", Assert.Single(catalogue.FindCapturePreset("coinage:coin-copper-small")!.Value.Preset.RequiredAttributes));
        Assert.Equal("narrow", Assert.Single(catalogue.FindCapturePreset("coinage:coin-copper-large")!.Value.Preset.RequiredAttributes));
        Assert.Equal("broad", Assert.Single(catalogue.FindCapturePreset("coinage:coin-silver")!.Value.Preset.RequiredAttributes));
        Assert.Null(catalogue.FindCapturePreset("game:coin-copper-small"));
        Assert.Null(catalogue.FindCapturePreset("coinage:coin"));
        catalogue.CapturePresets["coinage"]["*-coin"] = new();
        Assert.Throws<InvalidOperationException>(catalogue.Validate);
    }

    [Fact]
    public void CompleteEntriesDefaultToEnabledAndDraftsRoundTripNullFields()
    {
        var legacy = System.Text.Json.JsonSerializer.Deserialize<CurrencyItemDefinition>(
            """{"Id":"1","DisplayName":"Copper","ItemCode":"game:gear-rusty","BaseUnits":1}""")!;
        Assert.True(legacy.Enabled);
        var catalogue = new CurrencyCatalogue();
        catalogue.Currencies["coins"] = new() { DisplayName = "Coins", Enabled = true,
            Items = [legacy, new() { Id = "2", ItemCode = "game:gear-temporal", Enabled = false }] };
        catalogue.Validate();
        var restored = System.Text.Json.JsonSerializer.Deserialize<CurrencyCatalogue>(System.Text.Json.JsonSerializer.Serialize(catalogue))!;
        restored.Validate();
        var draft = restored.Currencies["coins"].Items[1];
        Assert.False(draft.Enabled); Assert.Null(draft.DisplayName); Assert.Null(draft.BaseUnits);
        draft.Enabled = true;
        Assert.Throws<InvalidOperationException>(restored.Validate);
        draft.Enabled = false; restored.Currencies["coins"].Items[0].Enabled = false;
        Assert.Throws<InvalidOperationException>(restored.Validate);
    }

    [Fact]
    public void ReleaseCatalogueRequiresNumericEntriesWithoutRelaxingCurrencyTags()
    {
        const string uid = "0123456789abcdef0123456789abcdef";
        Assert.True(CurrencyCatalogue.IsItemId(uid));
        Assert.True(CurrencyCatalogue.IsItemId("coinage:coin-copper-lg_1"));
        Assert.False(CurrencyCatalogue.IsItemId("coinage:coin-copper-lg_0"));
        Assert.False(CurrencyCatalogue.IsItemId("coinage:coin-copper-lg"));
        Assert.False(CurrencyCatalogue.IsId("coinage:coin-copper-lg_1"));
        Assert.True(CurrencyCatalogue.IsItemId("legacy_copper"));
        Assert.False(CurrencyCatalogue.IsId(uid));
        Assert.False(CurrencyCatalogue.IsItemId("invalid entry name"));
        var catalogue = new CurrencyCatalogue();
        catalogue.Currencies["coins"] = new CurrencyDefinition { DisplayName = "Coins", Enabled = true,
            Items = [new() { Id = uid, DisplayName = "Unit", ItemCode = "game:gear-rusty", BaseUnits = 1 }] };
        Assert.Throws<InvalidOperationException>(catalogue.Validate);
        catalogue.Currencies["coins"].Items[0].Id = "legacy_copper";
        Assert.Throws<InvalidOperationException>(catalogue.Validate);
        catalogue.Currencies["coins"].Items[0].Id = "game:gear-rusty_1";
        Assert.Throws<InvalidOperationException>(catalogue.Validate);
        catalogue.Currencies["coins"].Items[0].Id = "1";
        catalogue.Validate();
    }

    [Fact]
    public void NumericEntrySequenceSurvivesSerializationAndDeletion()
    {
        var currency = new CurrencyDefinition();
        Assert.Equal("1", currency.AllocateItemId());
        Assert.Equal("2", currency.AllocateItemId());
        var restored = System.Text.Json.JsonSerializer.Deserialize<CurrencyDefinition>(System.Text.Json.JsonSerializer.Serialize(currency))!;
        Assert.Equal("3", restored.AllocateItemId());
        var imported = new CurrencyDefinition { Items = [new() { Id = "12" }] };
        Assert.Equal("13", imported.AllocateItemId());
    }

    [Fact]
    public void SmallerExactPaymentAvoidsBreakingLargeCoin()
    {
        var result = CurrencyMath.Select([100, 10, 1], [1, 3, 7], 37);
        Assert.Equal(new long[] { 0, 3, 7 }, result.Counts);
        Assert.Equal(37, result.Paid); Assert.Equal(0, result.Change);
    }
    [Fact]
    public void OverpaymentAndChangePreserveValue()
    {
        var result = CurrencyMath.Select([100, 10, 1], [1, 0, 0], 37);
        Assert.Equal(new long[] { 1, 0, 0 }, result.Counts);
        Assert.Equal(100, result.Paid); Assert.Equal(63, result.Change);
        Assert.Equal(new long[] { 0, 6, 3 }, CurrencyMath.MakeChange([100, 10, 1], result.Change));
    }
    [Fact]
    public void ExactSearchHandlesNonCanonicalDenominations()
    {
        Assert.Equal(new long[] { 0, 2, 0 }, CurrencyMath.Select([4, 3, 1], [1, 2, 0], 6).Counts);
    }
    [Fact]
    public void CatalogueOrderBreaksEqualValueTies()
    {
        Assert.Equal(new long[] { 1, 1, 0 }, CurrencyMath.Select([10, 10, 1], [1, 2, 5], 20).Counts);
        Assert.Equal(new long[] { 2, 0, 3 }, CurrencyMath.MakeChange([10, 10, 1], 23));
    }
    [Fact]
    public void InsufficientFundsAndArithmeticOverflowFail()
    {
        Assert.Throws<InvalidOperationException>(() => CurrencyMath.Select([10, 1], [2, 5], 26));
        Assert.Throws<OverflowException>(() => CurrencyMath.Select([CurrencyMath.MaxValue, 1], [long.MaxValue, 1], 10));
    }
    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(1000000000001L)]
    public void InvalidCostFails(long cost) => Assert.Throws<InvalidOperationException>(() => CurrencyMath.Select([1], [10], cost));
    [Fact]
    public void SeededRandomPaymentsConserveValueAndNeverExceedInventory()
    {
        var random = new Random(107);
        for (int test = 0; test < 1000; test++)
        {
            long[] values = [random.Next(11, 40), random.Next(2, 11), 1];
            long[] counts = [random.Next(6), random.Next(10), random.Next(20)];
            long total = values.Zip(counts, (v, n) => v * n).Sum();
            if (total == 0) continue;
            long cost = random.NextInt64(1, total + 1);
            var selected = CurrencyMath.Select(values, counts, cost);
            Assert.Equal(selected.Paid, values.Zip(selected.Counts, (v, n) => v * n).Sum());
            Assert.Equal(cost, selected.Paid - selected.Change);
            Assert.True(selected.Paid >= cost);
            Assert.All(Enumerable.Range(0, counts.Length), i => Assert.InRange(selected.Counts[i], 0, counts[i]));
            Assert.Equal(selected.Change, values.Zip(CurrencyMath.MakeChange(values, selected.Change), (v, n) => v * n).Sum());
        }
    }
    [Fact]
    public void EnabledCurrencyRequiresUnitItemAndReferencesPreventDeletion()
    {
        var catalogue = new CurrencyCatalogue();
        catalogue.Currencies["coins"] = new CurrencyDefinition { DisplayName = "Coins", Enabled = true,
            Items = [new() { Id = "1", DisplayName = "Silver", ItemCode = "game:gear-rusty", BaseUnits = 10 }] };
        Assert.Throws<InvalidOperationException>(catalogue.Validate);
        catalogue.Currencies["coins"].Items[0].BaseUnits = 1;
        catalogue.FoundingCosts["town"] = new() { CurrencyId = "coins", BaseUnits = 37 };
        catalogue.Validate();
        catalogue.Currencies.Clear();
        Assert.Throws<InvalidOperationException>(catalogue.Validate);
    }
    [Fact]
    public void OverlappingAttributePredicatesAreRejectedAcrossCurrencies()
    {
        var a = new CurrencyItemDefinition { ItemCode = "coinage:coin-copper-sm", IdentityAttributes = new() { ["coinType"] = "design1" } };
        var b = new CurrencyItemDefinition { ItemCode = a.ItemCode, IdentityAttributes = new() { ["coinShape"] = "shape2" } };
        Assert.True(CurrencyCatalogue.Overlaps(a, b));
        b.IdentityAttributes["coinType"] = "design2";
        Assert.False(CurrencyCatalogue.Overlaps(a, b));
    }
}
