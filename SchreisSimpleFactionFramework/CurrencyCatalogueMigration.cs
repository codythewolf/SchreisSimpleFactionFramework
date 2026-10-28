using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public static class CurrencyCatalogueMigration
{
    public static CurrencyCatalogue NumericIds(CurrencyCatalogue original)
    {
        original.Validate();
        var next = JsonSerializer.Deserialize<CurrencyCatalogue>(JsonSerializer.Serialize(original))!;
        if (next.SchemaVersion == 2) return next;
        foreach (var currency in next.Currencies.Values)
        {
            if (currency.LegacyItemIds.Count != 0) throw new InvalidOperationException("Schema 1 cannot already contain numeric-ID migration mappings.");
            var assigned = new Dictionary<string, string>(); var used = new HashSet<long>();
            foreach (var item in currency.Items.OrderByDescending(i => CurrencyCatalogue.IsNumericItemId(i.Id)))
            {
                string? preferred = CurrencyCatalogue.IsNumericItemId(item.Id) ? item.Id
                    : CurrencyCatalogue.IsReadableItemId(item.Id) ? item.Id[(item.Id.LastIndexOf('_') + 1)..] : null;
                if (preferred != null && CurrencyCatalogue.IsNumericItemId(preferred) && used.Add(long.Parse(preferred, CultureInfo.InvariantCulture)))
                    assigned.Add(item.Id, preferred);
            }
            long counter = Math.Max(currency.NextItemIndex, used.Count == 0 ? 1 : checked(used.Max() + 1));
            foreach (var item in currency.Items)
            {
                string old = item.Id;
                if (!assigned.TryGetValue(old, out string? id))
                {
                    while (used.Contains(counter)) counter = checked(counter + 1);
                    used.Add(counter); id = counter.ToString(CultureInfo.InvariantCulture); counter = checked(counter + 1);
                }
                item.Id = id;
                if (old != id) currency.LegacyItemIds.Add(old, id);
            }
            currency.NextItemIndex = counter;
        }
        next.SchemaVersion = 2; next.Validate(); return next;
    }

    internal static bool Equal(string a, string b) => a == b || JsonSerializer.Serialize(JsonSerializer.Deserialize<CurrencyCatalogue>(a))
        == JsonSerializer.Serialize(JsonSerializer.Deserialize<CurrencyCatalogue>(b));

    internal static void AdvanceCounters(CurrencyCatalogue value)
    {
        if (value.SchemaVersion != 2) return;
        foreach (var currency in value.Currencies.Values)
            foreach (string id in currency.Items.Select(i => i.Id).Concat(currency.LegacyItemIds.Values))
                if (CurrencyCatalogue.IsNumericItemId(id)) currency.NextItemIndex = Math.Max(currency.NextItemIndex, checked(long.Parse(id, CultureInfo.InvariantCulture) + 1));
    }

    internal static void ValidateTransition(CurrencyCatalogue previous, CurrencyCatalogue next)
    {
        if (previous.SchemaVersion == 2 && next.SchemaVersion != 2) throw new InvalidOperationException("A migrated currency catalogue cannot revert to legacy IDs.");
        foreach (var pair in previous.Currencies)
        {
            if (!next.Currencies.TryGetValue(pair.Key, out var after)) continue;
            var before = pair.Value;
            if (next.SchemaVersion == 2 && after.NextItemIndex < before.NextItemIndex)
                throw new InvalidOperationException("NextItemIndex cannot decrease; deleted catalogue IDs remain reserved.");
            if (previous.SchemaVersion == 2)
            {
                if (before.LegacyItemIds.Count != after.LegacyItemIds.Count || before.LegacyItemIds.Any(p => !after.LegacyItemIds.TryGetValue(p.Key, out var id) || id != p.Value))
                    throw new InvalidOperationException("Retain the original catalogue-ID migration mapping.");
                if (after.Items.Any(i => !before.Items.Any(old => old.Id == i.Id) && long.Parse(i.Id, CultureInfo.InvariantCulture) < before.NextItemIndex))
                    throw new InvalidOperationException("A retired catalogue ID cannot be reused.");
            }
            else if (next.SchemaVersion == 2 && before.Items.Any(i => !CurrencyCatalogue.IsNumericItemId(i.Id) && !after.LegacyItemIds.ContainsKey(i.Id)))
                throw new InvalidOperationException("Legacy entries require an explicit old-to-new catalogue-ID mapping.");
        }
    }
}
