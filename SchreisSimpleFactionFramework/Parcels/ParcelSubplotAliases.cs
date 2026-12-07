using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace FactionFramework;

internal sealed class ParcelSubplotAliases
{
    [JsonRequired] public int LastIssued { get; set; }
    [JsonRequired] public Dictionary<string, int> Active { get; set; } = new(StringComparer.Ordinal);

    internal void Assign(string id)
    {
        int number = checked(LastIssued + 1);
        Active.Add(id, number);
        LastIssued = number;
    }

    internal void Retire(string id)
    {
        // Keep the high-water mark when land leaves the parcel.
        if (!Active.Remove(id)) throw new InvalidOperationException("Missing subplot alias for this parcel.");
    }

    internal void Validate(IReadOnlyList<ParcelSubplot> plots)
    {
        if (LastIssued < 0 || Active == null || Active.Count != plots.Count
            || !plots.All(plot => Active.ContainsKey(plot.Id))
            || Active.Values.Any(number => number < 1 || number > LastIssued)
            || Active.Values.Distinct().Count() != plots.Count)
            throw new InvalidOperationException("Invalid subplot aliases for this parcel.");
    }

    internal static string Format(int number) => "s" + number.ToString(CultureInfo.InvariantCulture);
}
