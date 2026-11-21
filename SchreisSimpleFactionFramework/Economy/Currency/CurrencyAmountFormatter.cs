using System;
using System.Globalization;
using System.Linq;

namespace FactionFramework;

public static class CurrencyAmountFormatter
{
    private static void Check(long amount)
    { if (amount < 0) throw new InvalidOperationException("Amount cannot be negative."); }
    public static string BaseUnits(string tag, CurrencyDefinition currency, long amount)
    {
        Check(amount);
        string name = amount == 1 ? currency.BaseUnitName ?? tag + " base unit" : currency.BaseUnitPluralName ?? tag + " base units";
        return amount.ToString(CultureInfo.InvariantCulture) + " " + name;
    }
    private static string Items(CurrencyItemDefinition item, long count)
    {
        string name = item.DisplayName ?? item.Id;
        return count.ToString(CultureInfo.InvariantCulture) + (count == 1 ? " " + name : item.PluralDisplayName != null ? " " + item.PluralDisplayName : " x " + name);
    }
    public static string Breakdown(string tag, CurrencyDefinition currency, long amount)
    {
        Check(amount);
        var items = currency.OrderedItems().Where(i => i.Enabled && i.BaseUnits > 0).ToArray();
        if (amount == 0 || !items.Any(i => i.BaseUnits == 1)) return BaseUnits(tag, currency, amount);
        var counts = new long[items.Length];
        long remainder = amount;
        for (int i = 0; i < items.Length; i++) { counts[i] = remainder / items[i].BaseUnits!.Value; remainder %= items[i].BaseUnits!.Value; }
        return string.Join(" and ", items.Select((item, index) => (Item: item, Count: counts[index])).Where(p => p.Count > 0).Select(p => Items(p.Item, p.Count)));
    }
    public static string InDenomination(string tag, CurrencyDefinition currency, long amount, string itemId)
    {
        Check(amount);
        var item = currency.Items.SingleOrDefault(i => i.Id == itemId && i.Enabled && i.BaseUnits > 0)
            ?? throw new InvalidOperationException("Choose an enabled denomination with a configured value.");
        long count = amount / item.BaseUnits!.Value, remainder = amount % item.BaseUnits.Value;
        if (count == 0) return BaseUnits(tag, currency, amount);
        return Items(item, count) + (remainder == 0 ? "" : " and " + BaseUnits(tag, currency, remainder));
    }
}
