using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FactionFramework;

[JsonConverter(typeof(JsonStringEnumConverter))]
[Newtonsoft.Json.JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
public enum InfluenceRuleKind { EffectiveMembers, FactionAgeDays, LedgerBalance, ItemCost, CurrencyCost, AdminAuthorization }

public sealed class InfluenceRuleType
{
    [JsonRequired, Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)]
    public InfluenceRuleKind Kind { get; set; }
    public string? Reference { get; set; }
}

public sealed class InfluenceIncrementConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.String ? reader.GetString()!
        : reader.TokenType == JsonTokenType.Number ? reader.GetDecimal().ToString(CultureInfo.InvariantCulture)
        : throw new JsonException("An increment must be a number or percentage string.");
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public sealed class InfluenceRule
{
    [JsonRequired, Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)]
    public InfluenceRuleType Type { get; set; } = new();
    public decimal BaseValue { get; set; }
    [JsonConverter(typeof(InfluenceIncrementConverter))] public string? Increment { get; set; }
    public string? WhenTotalSoiIs { get; set; }
    public int MinimumActiveCount { get; set; } = 1;

    public (int Minimum, int? Maximum) Bounds()
    {
        if (WhenTotalSoiIs == null) return (0, null);
        var m = Regex.Match(WhenTotalSoiIs.Trim(), @"\A\[(\d*):(\d*)\]\z");
        if (!m.Success) throw new InvalidOperationException("Use SoI bounds such as [:4], [2:] or [2:4].");
        int min = m.Groups[1].Length == 0 ? 0 : int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int? max = m.Groups[2].Length == 0 ? null : int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (min > 100000 || max > 100000 || max < min) throw new InvalidOperationException("Invalid SoI applicability bounds.");
        return (min, max);
    }
    private (decimal Value, bool Percentage) Step()
    {
        if (Increment == null) return (0, false);
        string text = Increment.Trim(); bool percent = text.EndsWith("%", StringComparison.Ordinal);
        if (percent) text = text[..^1];
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value) || value < 0 || value > CurrencyMath.MaxValue)
            throw new InvalidOperationException("Use a nonnegative increment or percentage.");
        return (percent ? value / 100 : value, percent);
    }
    public decimal? Evaluate(int count, bool maintenance = false)
    {
        if (count < 0 || count > 100000) throw new InvalidOperationException("SoI count exceeds the technical limit.");
        var bounds = maintenance ? (Minimum: MinimumActiveCount, Maximum: (int?)null) : Bounds();
        if (maintenance && count == 0 || count < bounds.Minimum || count > bounds.Maximum) return null;
        var step = Step(); int k = count - bounds.Minimum;
        decimal value = BaseValue;
        if (step.Percentage)
        {
            // Decimal arithmetic, exponentiation by squaring, and one final rounding only.
            if (value != 0)
            {
                decimal factor = 1 + step.Value;
                while (k > 0) { if ((k & 1) != 0) value = checked(value * factor); k >>= 1; if (k > 0) factor = checked(factor * factor); }
            }
        }
        else value = checked(value + k * step.Value);
        if (value < 0 || value > CurrencyMath.MaxValue) throw new InvalidOperationException("SoI requirement exceeds the technical value safeguard.");
        return value;
    }
    public void Validate(bool maintenance)
    {
        if (Type == null || !Enum.IsDefined(Type.Kind) || BaseValue < 0 || BaseValue > CurrencyMath.MaxValue)
            throw new InvalidOperationException("Invalid SoI rule type/base value.");
        Bounds(); Step();
        bool reference = Type.Kind is InfluenceRuleKind.ItemCost or InfluenceRuleKind.CurrencyCost or InfluenceRuleKind.LedgerBalance;
        if (reference ? string.IsNullOrWhiteSpace(Type.Reference) : Type.Reference != null)
            throw new InvalidOperationException("Only item/currency/balance rules require a reference.");
        if (Type.Kind is InfluenceRuleKind.CurrencyCost or InfluenceRuleKind.LedgerBalance && !CurrencyCatalogue.IsId(Type.Reference!))
            throw new InvalidOperationException("Invalid SoI currency tag.");
        if (Type.Kind == InfluenceRuleKind.ItemCost && !Regex.IsMatch(Type.Reference!, @"\A[a-z0-9_-]+:[a-z0-9_./-]+\z"))
            throw new InvalidOperationException("Use a full item code in an SoI item rule.");
        if (Type.Kind == InfluenceRuleKind.AdminAuthorization && (BaseValue != 0 || Increment != null))
            throw new InvalidOperationException("Administrator authorization is a gate, not a numeric increment.");
        if (maintenance && (Type.Kind != InfluenceRuleKind.EffectiveMembers || WhenTotalSoiIs != null || MinimumActiveCount < 0 || MinimumActiveCount > 100000))
            throw new InvalidOperationException("Maintenance supports membership floors only, without owned-count bounds or ceilings.");
    }
}

public sealed class InfluenceSettings
{
    public int Reach { get; set; } = 32;
    public int MaximumOwned { get; set; } = 4;
    public InfluenceUpkeepPolicy? Upkeep { get; set; }
    public int MembershipGraceDaysRealTime { get; set; } = 7;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<string> MarkerFamilies { get; set; } = new() { "game:sign", "game:plaque" };
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<InfluenceRule> Founding { get; set; } = new() { new() { Type = new() { Kind = InfluenceRuleKind.ItemCost, Reference = "game:gear-rusty" }, BaseValue = 1, Increment = "1" } };
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<InfluenceRule> Relocation { get; set; } = new();
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<InfluenceRule> Maintenance { get; set; } = new() { new() { Type = new() { Kind = InfluenceRuleKind.EffectiveMembers }, BaseValue = 1, MinimumActiveCount = 1 } };
    public static InfluenceSettings Defaults(string typeId) => new() { Reach = typeId == "province" ? 64 : 32 };
    public InfluenceSettings Copy() => JsonSerializer.Deserialize<InfluenceSettings>(JsonSerializer.Serialize(this))!;
    public void Validate()
    {
        Upkeep?.Validate();
        if (Reach < 1 || Reach > 100000 || MaximumOwned < 1 || MaximumOwned > 10000 || MembershipGraceDaysRealTime < 0 || MembershipGraceDaysRealTime > 3650
            || MarkerFamilies == null || MarkerFamilies.Count == 0 || MarkerFamilies.Count > 256 || MarkerFamilies.Distinct().Count() != MarkerFamilies.Count
            || MarkerFamilies.Any(f => !Regex.IsMatch(f, @"\A[a-z0-9_-]+:[a-z0-9_-]+\z"))
            || Founding == null || Relocation == null || Maintenance == null || Founding.Count + Relocation.Count + Maintenance.Count > 256)
            throw new InvalidOperationException("Invalid SoI settings or technical limits exceeded.");
        foreach (var r in Founding.Concat(Relocation)) { if (r == null) throw new InvalidOperationException("Null SoI rule."); r.Validate(false); }
        if (Relocation.Any(r => r.Type.Kind == InfluenceRuleKind.AdminAuthorization))
            throw new InvalidOperationException("Administrator grants authorize founding only; they cannot be relocation requirements.");
        foreach (var r in Maintenance) { if (r == null) throw new InvalidOperationException("Null maintenance rule."); r.Validate(true); }
    }
}
