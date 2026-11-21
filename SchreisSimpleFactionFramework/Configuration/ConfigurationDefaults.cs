using System;
using System.IO;
using Newtonsoft.Json;

namespace FactionFramework;

/// <summary>Example server configuration only. Runtime rules never depend on these example names.</summary>
internal static class ConfigurationDefaults
{
    internal const string Factions = "factionframework.json";
    internal const string Separation = "factionframework-separation.json";
    internal const string Audit = "factionframework-audit.json";
    internal static readonly string[] Files = [Factions, CurrencyService.ConfigName, EconomyService.ConfigName,
        ParcelWildernessService.ConfigName, ParcelBoundaryService.ConfigName, Separation, Audit];

    private static Type ModelType(string name) => name switch
    {
        Factions => typeof(FactionConfig),
        CurrencyService.ConfigName => typeof(CurrencyCatalogue),
        EconomyService.ConfigName => typeof(EconomyConfig),
        ParcelWildernessService.ConfigName or ParcelBoundaryService.ConfigName => typeof(ParcelWildernessConfig),
        Separation => typeof(FactionSeparationSettings),
        Audit => typeof(FactionAuditSettings),
        _ => throw new InvalidOperationException("No bundled configuration defaults for " + name + ".")
    };

    internal static string ReadJson(string name)
    {
        _ = ModelType(name);
        using var stream = typeof(ConfigurationDefaults).Assembly.GetManifestResourceStream("FactionFramework.Defaults." + name)
            ?? throw new InvalidOperationException("Bundled configuration resource is missing: " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    internal static object Create(string name) => JsonConvert.DeserializeObject(ReadJson(name), ModelType(name))
        ?? throw new InvalidOperationException("Bundled configuration is empty: " + name);

    internal static void Validate(object value)
    {
        switch (value)
        {
            case FactionConfig factions: FactionTypeService.ValidateConfiguration(factions); break;
            case CurrencyCatalogue currencies: currencies.Validate(); break;
            case EconomyConfig economy: economy.Validate(); break;
            case ParcelWildernessConfig land: land.Validate(); break;
            case FactionSeparationSettings separation: separation.Validate(); break;
            case FactionAuditSettings audit: audit.Validate(); break;
            default: throw new InvalidOperationException("Unsupported configuration model.");
        }
    }
}
