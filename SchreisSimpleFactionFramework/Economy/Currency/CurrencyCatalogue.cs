using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace FactionFramework;

public sealed class CurrencyCost
{
    // Catalogue tag, not a generated UID. Keep the serialized name for existing configurations and journals.
    public string CurrencyId { get; set; } = "";
    public long BaseUnits { get; set; }
}

public sealed class CurrencyItemDefinition
{
    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? PluralDisplayName { get; set; }
    // Existing complete entries stay enabled when their older JSON omits this field.
    public bool Enabled { get; set; } = true;
    public string ItemCode { get; set; } = "";
    public long? BaseUnits { get; set; }
    public Dictionary<string, string> CapturedAttributes { get; set; } = new();
    public string? CapturePreset { get; set; }
    // Each value is a base64-encoded, typed native TreeAttribute containing one key.
    // Matching and output attributes are deliberately separate.
    public Dictionary<string, string> IdentityAttributes { get; set; } = new();
    public Dictionary<string, string> OutputAttributes { get; set; } = new();
}

public sealed class CurrencyDefinition
{
    public string? BaseUnitName { get; set; }
    public string? BaseUnitPluralName { get; set; }
    public string DisplayName { get; set; } = "";
    // A draft may be captured incrementally. Payments require an enabled currency.
    public bool Enabled { get; set; }
    public List<CurrencyItemDefinition> Items { get; set; } = new();
    // Persistent sequence, independent of list positions and retained after entry deletion.
    public long NextItemIndex { get; set; } = 1;
    public string AllocateItemId()
    {
        long index = NextItemIndex;
        foreach (string id in Items.Select(i => i.Id))
            if (CurrencyCatalogue.IsNumericItemId(id)) index = Math.Max(index, checked(long.Parse(id, CultureInfo.InvariantCulture) + 1));
        NextItemIndex = checked(index + 1);
        return index.ToString(CultureInfo.InvariantCulture);
    }
    public IEnumerable<CurrencyItemDefinition> OrderedItems() => Items.OrderByDescending(i => i.BaseUnits);
}

public sealed class CurrencyCapturePreset
{
    public List<string> RequiredAttributes { get; set; } = new();
}

public sealed class CurrencyCatalogue
{
    [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always), System.Text.Json.Serialization.JsonRequired]
    public string Format { get; init; } = ReleaseDataFormat.Identifier;
    [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always), System.Text.Json.Serialization.JsonRequired]
    public int SchemaVersion { get; set; } = ReleaseDataFormat.InitialSchemaVersion;
    public Dictionary<string, Dictionary<string, CurrencyCapturePreset>> CapturePresets { get; set; } = new();
    public Dictionary<string, CurrencyDefinition> Currencies { get; set; } = new();
    public Dictionary<string, CurrencyCost> FoundingCosts { get; set; } = new();

    public static bool IsId(string value) => value != null && Regex.IsMatch(value, @"\A[a-z][a-z0-9_-]{0,31}\z");

    public static bool IsReadableItemId(string value) => value != null
        && Regex.IsMatch(value, @"\A[a-z0-9_-]+:[a-z0-9_./-]+_[1-9][0-9]*\z");
    public static bool IsNumericItemId(string value) => value != null && Regex.IsMatch(value, @"\A[1-9][0-9]*\z")
        && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number < long.MaxValue;
    public static bool IsItemId(string value) => IsNumericItemId(value) || IsId(value) || Guid.TryParseExact(value, "N", out _) || IsReadableItemId(value);
    public static bool SameAttributes(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var value) && value == p.Value);

    public void Validate()
    {
        if (Format != ReleaseDataFormat.Identifier || SchemaVersion != ReleaseDataFormat.InitialSchemaVersion)
            throw new InvalidOperationException("Unsupported currency catalogue. Use the v0.1.0 schema 1 configuration. The original file was preserved.");
        if (Currencies == null || FoundingCosts == null || CapturePresets == null)
            throw new InvalidOperationException("Invalid currency catalogue schema or collections.");
        foreach (var domain in CapturePresets)
        {
            if (!Regex.IsMatch(domain.Key, @"\A[a-z0-9_-]+\z") || domain.Value == null)
                throw new InvalidOperationException("Invalid capture preset domain.");
            foreach (var preset in domain.Value)
                if (!Regex.IsMatch(preset.Key, @"\A[a-z0-9_./-]+(?:-\*)?\z") || preset.Value?.RequiredAttributes == null
                    || preset.Value.RequiredAttributes.Any(string.IsNullOrWhiteSpace)
                    || preset.Value.RequiredAttributes.Distinct().Count() != preset.Value.RequiredAttributes.Count)
                    throw new InvalidOperationException("Invalid capture preset pattern or required attributes.");
        }
        var all = new List<CurrencyItemDefinition>();
        foreach (var pair in Currencies)
        {
            var currency = pair.Value;
            if (!IsId(pair.Key) || currency == null || string.IsNullOrWhiteSpace(currency.DisplayName) || currency.Items == null || currency.NextItemIndex < 1)
                throw new InvalidOperationException("Currencies need a valid currency tag, display name and items list.");
            if ((currency.BaseUnitName == null) != (currency.BaseUnitPluralName == null))
                throw new InvalidOperationException("Configure both singular and plural base-unit names together.");
            foreach (string? name in new[] { currency.BaseUnitName, currency.BaseUnitPluralName }.Concat(currency.Items.Select(i => i?.PluralDisplayName)))
                if (name != null && (name.Trim() != name || name.Length is < 1 or > 80 || name.Any(char.IsControl)))
                    throw new InvalidOperationException("Currency unit/plural names require 1-80 characters without control characters.");
            var ids = new HashSet<string>();
            foreach (var item in currency.Items)
            {
                if (item == null || !IsNumericItemId(item.Id) || !ids.Add(item.Id) || (item.Enabled && (string.IsNullOrWhiteSpace(item.DisplayName) || item.BaseUnits == null))
                    || item.BaseUnits < 1 || item.BaseUnits > CurrencyMath.MaxValue
                    || !Regex.IsMatch(item.ItemCode ?? "", @"\A[a-z0-9_-]+:[a-z0-9_./-]+\z")
                    || item.IdentityAttributes == null || item.OutputAttributes == null || item.CapturedAttributes == null)
                    throw new InvalidOperationException("Invalid or duplicate currency item definition.");
                foreach (var attr in item.IdentityAttributes)
                    if (!item.OutputAttributes.TryGetValue(attr.Key, out var output) || output != attr.Value)
                        throw new InvalidOperationException("Output attributes must include every identity attribute with the same value.");
                foreach (var other in all)
                    if (Overlaps(item, other))
                        throw new InvalidOperationException($"Currency item '{item.Id}' overlaps '{other.Id}'. Select distinguishing identity attributes.");
                all.Add(item);
            }
            if (currency.Enabled && !currency.Items.Any(i => i.Enabled && i.BaseUnits == 1))
                throw new InvalidOperationException("An enabled currency needs a one-unit item.");
        }
        foreach (var cost in FoundingCosts)
            if (!IsId(cost.Key) || cost.Value == null || cost.Value.BaseUnits < 1 || cost.Value.BaseUnits > CurrencyMath.MaxValue
                || !Currencies.ContainsKey(cost.Value.CurrencyId))
                throw new InvalidOperationException("Founding costs need a known currency and positive base-unit amount.");
    }

    public (string Pattern, CurrencyCapturePreset Preset)? FindCapturePreset(string code)
    {
        int separator = code.IndexOf(':');
        if (separator < 1 || !CapturePresets.TryGetValue(code[..separator], out var patterns)) return null;
        string path = code[(separator + 1)..];
        if (patterns.TryGetValue(path, out var exact)) return (code, exact);
        foreach (var pair in patterns.Where(p => p.Key.EndsWith("-*", StringComparison.Ordinal)
            && path.StartsWith(p.Key[..^1], StringComparison.Ordinal)).OrderByDescending(p => p.Key.Length))
            return (code[..(separator + 1)] + pair.Key, pair.Value);
        return null;
    }

    public static bool Overlaps(CurrencyItemDefinition a, CurrencyItemDefinition b) =>
        a.ItemCode == b.ItemCode && !a.IdentityAttributes.Any(p => b.IdentityAttributes.TryGetValue(p.Key, out var v) && v != p.Value);
}

public sealed class CurrencySelection
{
    public long[] Counts { get; init; } = Array.Empty<long>();
    public long Paid { get; init; }
    public long Change { get; init; }
}

public static class CurrencyMath
{
    // Checked arithmetic plus an explicit bound keeps malicious config from overflowing.
    public const long MaxValue = 1_000_000_000_000;
    private const int SearchBudget = 100000;

    private static bool ValidDenominations(ReadOnlySpan<long> values)
    {
        long previous = MaxValue;
        foreach (long value in values)
        {
            if (value < 1 || value > previous) return false;
            previous = value;
        }
        return !values.IsEmpty;
    }

    public static CurrencySelection Select(long[] values, long[] available, long cost)
    {
        if (cost < 1 || cost > MaxValue || values.Length != available.Length
            || !ValidDenominations(values) || available.Any(n => n < 0))
            throw new InvalidOperationException("Invalid payment amount or denomination order.");
        // Limit stack use to 512 bytes even for an arbitrarily large modded catalogue.
        Span<long> suffix = values.Length < 64 ? stackalloc long[values.Length + 1] : new long[values.Length + 1];
        suffix[^1] = 0;
        for (int i = values.Length - 1; i >= 0; i--)
            suffix[i] = checked(suffix[i + 1] + values[i] * available[i]);
        if (suffix[0] < cost) throw new InvalidOperationException($"Insufficient currency: need {cost}, carrying {suffix[0]} base units.");
        var counts = new long[values.Length];
        if (TryExact(values, available, suffix, counts, cost)) return new CurrencySelection { Counts = counts, Paid = cost };
        // No exact combination found within the budget: highest-first deduction, including the coin that crosses the price.
        Array.Clear(counts);
        long paid = 0;
        for (int i = 0; i < values.Length && paid < cost; i++)
        {
            long need = cost - paid;
            long take = Math.Min(available[i], 1 + (need - 1) / values[i]);
            counts[i] = take; paid = checked(paid + take * values[i]);
        }
        return new CurrencySelection { Counts = counts, Paid = paid, Change = paid - cost };
    }

    // Depth-first, highest first. The counts double as the search stack so a large
    // catalogue cannot exhaust the server thread's call stack. Spend one budget
    // step per non-terminal choice, including zero, as in the original search.
    private static bool TryExact(long[] values, long[] available, ReadOnlySpan<long> suffix, long[] counts, long remaining)
    {
        int index = 0, budget = SearchBudget;
        while (true)
        {
            if (remaining == 0) return true;
            if (remaining <= suffix[index])
            {
                if (index < values.Length - 1)
                {
                    if (--budget < 0) return false;
                    counts[index] = Math.Min(available[index], remaining / values[index]);
                    remaining -= counts[index] * values[index];
                    index++;
                    continue;
                }
                if (remaining % values[index] == 0)
                {
                    counts[index] = remaining / values[index];
                    return true;
                }
            }

            // No solution below this choice. Return one coin at the nearest
            // earlier nonzero choice and retry all smaller denominations.
            do { index--; } while (index >= 0 && counts[index] == 0);
            if (index < 0 || --budget < 0) return false;
            counts[index]--;
            remaining += values[index];
            index++;
        }
    }

    public static long[] MakeChange(long[] values, long amount)
    {
        if (amount < 0 || amount > MaxValue || !ValidDenominations(values) || values[^1] != 1)
            throw new InvalidOperationException("Invalid change denominations or amount.");
        var result = new long[values.Length];
        for (int i = 0; i < values.Length; i++) { result[i] = amount / values[i]; amount %= values[i]; }
        return result;
    }
}
