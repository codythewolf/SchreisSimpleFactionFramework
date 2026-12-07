using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public static class CurrencyCatalogueMigration
{
    internal static bool Equal(string a, string b) => a == b || JsonSerializer.Serialize(JsonSerializer.Deserialize<CurrencyCatalogue>(a))
        == JsonSerializer.Serialize(JsonSerializer.Deserialize<CurrencyCatalogue>(b));

    internal static void AdvanceCounters(CurrencyCatalogue value)
    {
        foreach (var currency in value.Currencies.Values)
            foreach (string id in currency.Items.Select(i => i.Id))
                if (CurrencyCatalogue.IsNumericItemId(id)) currency.NextItemIndex = Math.Max(currency.NextItemIndex, checked(long.Parse(id, CultureInfo.InvariantCulture) + 1));
    }

    internal static void ValidateTransition(CurrencyCatalogue previous, CurrencyCatalogue next)
    {
        foreach (var pair in previous.Currencies)
        {
            if (!next.Currencies.TryGetValue(pair.Key, out var after)) continue;
            var before = pair.Value;
            if (after.NextItemIndex < before.NextItemIndex)
                throw new InvalidOperationException("NextItemIndex cannot decrease; deleted catalogue IDs remain reserved.");
            if (after.Items.Any(i => !before.Items.Any(old => old.Id == i.Id) && long.Parse(i.Id, CultureInfo.InvariantCulture) < before.NextItemIndex))
                throw new InvalidOperationException("A retired catalogue ID cannot be reused.");
        }
    }
}
