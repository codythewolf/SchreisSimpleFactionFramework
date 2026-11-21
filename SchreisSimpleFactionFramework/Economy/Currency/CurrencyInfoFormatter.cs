using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public static class CurrencyInfoFormatter
{
    public static string Format(string tag, CurrencyCatalogue catalogue)
    {
        if (!catalogue.Currencies.TryGetValue(tag, out var definition)) throw new InvalidOperationException("Unknown currency tag.");
        var costs = catalogue.FoundingCosts.Where(c => c.Value.CurrencyId == tag).OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => c.Key + ": " + CurrencyAmountFormatter.BaseUnits(tag, definition, c.Value.BaseUnits)).ToArray();
        var lines = new List<string>
        {
            tag + ":",
            $"Display Name: '{definition.DisplayName}' | Enabled: {definition.Enabled} | Base-unit Name (sing./plur.): {definition.BaseUnitName ?? "(legacy default)"}/{definition.BaseUnitPluralName ?? "(legacy default)"}",
            "Founding Costs: " + (costs.Length == 0 ? "None" : string.Join(", ", costs)),
            "", "Registered Items (catalogue order)"
        };
        foreach (var item in definition.Items)
        {
            lines.Add($"Catalogue ID: {item.Id} | Display Name: {(string.IsNullOrWhiteSpace(item.DisplayName) ? "(name unset)" : "'" + item.DisplayName + "'")} | Item Code: '{item.ItemCode}' | Value: {(item.BaseUnits.HasValue ? CurrencyAmountFormatter.BaseUnits(tag, definition, item.BaseUnits.Value) : "(value unset)")} | Enabled: {item.Enabled}");
            lines.Add($"Attribute Preset Used: {item.CapturePreset ?? "None"} | Captured Item Attributes: {Attributes(item.CapturedAttributes)}");
            bool identityDiffers = !CurrencyCatalogue.SameAttributes(item.CapturedAttributes, item.IdentityAttributes);
            bool outputDiffers = !CurrencyCatalogue.SameAttributes(item.CapturedAttributes, item.OutputAttributes);
            if (identityDiffers && outputDiffers && CurrencyCatalogue.SameAttributes(item.IdentityAttributes, item.OutputAttributes))
                lines.Add("Identity/Output Attributes: " + Attributes(item.IdentityAttributes));
            else
            {
                if (identityDiffers) lines.Add("Identity Attributes: " + Attributes(item.IdentityAttributes));
                if (outputDiffers) lines.Add("Output Attributes: " + Attributes(item.OutputAttributes));
            }
            lines.Add("");
        }
        if (definition.Items.Count == 0) lines.Add("None");
        return string.Join("\n", lines).TrimEnd();
    }

    private static string Attributes(Dictionary<string, string> attributes) => attributes.Count == 0 ? "None" : "{" + CurrencyService.DescribeAttributes(attributes) + "}";
}
