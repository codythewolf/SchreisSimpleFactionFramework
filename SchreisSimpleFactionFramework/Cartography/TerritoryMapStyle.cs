using System;
using System.Globalization;
using Vintagestory.API.Common;

namespace FactionFramework;

internal sealed class TerritoryMapStyle
{
    private static readonly System.Buffers.SearchValues<char> HexDigits =
        System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");
    public const string AutomaticColour = "auto";
    public const int MinLineWidth = 2, MaxLineWidth = 16;
    private const int DefaultLineWidth = 3, DefaultLineOpacity = 94, DefaultFillOpacity = 12;

    public bool ShowBoundaries { get; set; } = true;
    public bool ShowMapNames { get; set; } = true;
    public bool ShowMinimapNames { get; set; }
    public string Colour { get; set; } = AutomaticColour;
    public int LineWidthInHalfPixels { get; set; } = DefaultLineWidth;
    public int LineOpacity { get; set; } = DefaultLineOpacity;
    public int FillOpacity { get; set; } = DefaultFillOpacity;

    internal bool ShowNames(bool fullMap) => fullMap ? ShowMapNames : ShowMinimapNames;

    internal float LineWeight(float guiScale) => Math.Max(1, LineWidthInHalfPixels / 2f * guiScale);

    internal TerritoryMapStyle Copy() => (TerritoryMapStyle)MemberwiseClone();

    internal TerritoryMapStyle Normalize()
    {
        Colour = NormalizeColour(Colour) ?? AutomaticColour;
        LineWidthInHalfPixels = Math.Clamp(LineWidthInHalfPixels, MinLineWidth, MaxLineWidth);
        LineOpacity = Math.Clamp(LineOpacity, 0, 100);
        FillOpacity = Math.Clamp(FillOpacity, 0, 100);
        return this;
    }

    internal static string? NormalizeColour(string? value)
    {
        value = value?.Trim();
        if (string.Equals(value, AutomaticColour, StringComparison.OrdinalIgnoreCase)) return AutomaticColour;
        if (value is not { Length: 7 } || value[0] != '#'
            || value.AsSpan(1).ContainsAnyExcept(HexDigits)
            || !int.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb)) return null;
        return $"#{rgb:X6}";
    }

    internal int? CustomRgb => Colour == AutomaticColour
        ? null
        : int.Parse(Colour.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}

internal sealed class TerritoryMapPreferences
{
    public TerritoryMapStyle Parcels { get; set; } = new();
    public TerritoryMapStyle Influence { get; set; } = new();

    internal TerritoryMapStyle For(TerritoryMapKind kind) => kind == TerritoryMapKind.Parcels ? Parcels : Influence;

    internal TerritoryMapPreferences Copy() => new() { Parcels = Parcels.Copy(), Influence = Influence.Copy() };

    internal TerritoryMapPreferences Normalize()
    {
        Parcels = (Parcels ?? new()).Normalize();
        Influence = (Influence ?? new()).Normalize();
        return this;
    }
}

internal sealed class TerritoryMapSettings
{
    internal const string ConfigFile = "factionframework-map-style.json";
    private readonly ICoreAPI api;

    internal TerritoryMapPreferences Current { get; private set; }

    internal TerritoryMapSettings(ICoreAPI api)
    {
        this.api = api;
        try
        {
            Current = (api.LoadModConfig<TerritoryMapPreferences>(ConfigFile) ?? new()).Normalize();
        }
        catch (Exception error)
        {
            api.Logger.Warning($"[FactionFramework] Could not load local map boundary settings. Using defaults. {error.Message}");
            Current = new();
        }
    }

    internal bool TrySave(TerritoryMapPreferences draft)
    {
        var updated = draft.Copy().Normalize();
        try
        {
            ConfigurationInitialization.Store(api, updated, ConfigFile);
            Current = updated;
            return true;
        }
        catch (Exception error)
        {
            api.Logger.Warning($"[FactionFramework] Could not save local map boundary settings. {error.Message}");
            return false;
        }
    }
}
