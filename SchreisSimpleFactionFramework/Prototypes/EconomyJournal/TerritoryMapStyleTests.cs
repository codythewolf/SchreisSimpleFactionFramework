using System.Text.Json;
using FactionFramework;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class TerritoryMapStyleTests
{
    [Fact]
    public void DefaultsPreserveExistingMapAndMinimapAppearance()
    {
        var defaults = new TerritoryMapPreferences();
        foreach (var kind in new[] { TerritoryMapKind.Parcels, TerritoryMapKind.Influence })
        {
            var style = defaults.For(kind);
            Assert.True(style.ShowBoundaries);
            Assert.True(style.ShowNames(fullMap: true));
            Assert.False(style.ShowNames(fullMap: false));
            Assert.Null(style.CustomRgb);
            Assert.Equal(1.5f, style.LineWeight(1));
            Assert.Equal(94, style.LineOpacity);
        }
        Assert.Equal(12, defaults.Influence.FillOpacity);
    }

    [Fact]
    public void MissingAndOutOfRangeValuesDoNotDisableLoading()
    {
        const string json = """
            {
              "Parcels": { "Colour": "#jjjjjj", "LineWidthInHalfPixels": 180, "LineOpacity": -1, "FillOpacity": 108 },
              "Influence": null
            }
            """;
        var preferences = JsonSerializer.Deserialize<TerritoryMapPreferences>(json)!.Normalize();
        Assert.Null(preferences.Parcels.CustomRgb);
        Assert.Equal(8f, preferences.Parcels.LineWeight(1));
        Assert.Equal(0, preferences.Parcels.LineOpacity);
        Assert.Equal(100, preferences.Parcels.FillOpacity);
        Assert.True(preferences.Parcels.ShowBoundaries);
        Assert.Equal(1.5f, preferences.Influence.LineWeight(1));
    }

    [Theory]
    [InlineData(" Auto ", "auto")]
    [InlineData(" #03aA9f ", "#03AA9F")]
    [InlineData("#000000", "#000000")]
    [InlineData("#FFFFFF", "#FFFFFF")]
    [InlineData("#12345", null)]
    [InlineData("#12345678", null)]
    [InlineData("#12x456", null)]
    [InlineData("#FFFFF\0", null)]
    [InlineData("", null)]
    public void ValidatesAndNormalizesColour(string input, string? expected)
        => Assert.Equal(expected, TerritoryMapStyle.NormalizeColour(input));
}
