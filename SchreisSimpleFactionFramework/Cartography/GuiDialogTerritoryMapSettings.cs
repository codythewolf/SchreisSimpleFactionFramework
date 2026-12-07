using System.Globalization;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace FactionFramework;

internal sealed class GuiDialogTerritoryMapSettings(ICoreClientAPI api, TerritoryMapSettings settings) : GuiDialog(api)
{
    internal const string Hotkey = "ssff-map-boundary-settings";
    private const int Padding = 20, ColumnWidth = 220, ColumnGap = 24;
    private const int ContentWidth = 2 * ColumnWidth + ColumnGap, ContentHeight = 413;
    private static readonly string[] widths = Enumerable.Range(TerritoryMapStyle.MinLineWidth,
            TerritoryMapStyle.MaxLineWidth - TerritoryMapStyle.MinLineWidth + 1)
        .Select(width => width.ToString(CultureInfo.InvariantCulture)).ToArray();
    private static readonly string[] widthNames = widths.Select(width =>
        (int.Parse(width, CultureInfo.InvariantCulture) / 2.0).ToString("0.#", CultureInfo.CurrentCulture) + " px").ToArray();

    private TerritoryMapPreferences draft = new();

    // The registered hotkey handler opens this dialog when it is closed as well.
    public override string? ToggleKeyCombinationCode => null;

    internal static string Text(string key) => Lang.Get("schreissimplefactionframework:map-settings-" + key);

    internal bool ToggleMenu()
    {
        if (IsOpened()) return TryClose();
        draft = settings.Current.Copy();
        if (SingleComposer == null) Compose();
        SetControls();
        SingleComposer.GetDynamicText("status").SetNewText("");
        return TryOpen();
    }

    private void Compose()
    {
        double titleHeight = GuiStyle.TitleBarHeight;
        var frame = ElementBounds.Fixed(0, 0, ContentWidth + 2 * Padding, titleHeight + ContentHeight + 2 * Padding)
            .WithAlignment(EnumDialogArea.CenterMiddle);
        var content = ElementBounds.Fixed(Padding, titleHeight + Padding, ContentWidth, ContentHeight);
        var composer = capi.Gui.CreateCompo(Hotkey, frame)
            .AddShadedDialogBG(ElementBounds.Fill)
            .AddDialogTitleBar(Text("title"), () => TryClose(), bounds: ElementStdBounds.TitleBar())
            .BeginChildElements(content);

        AddColumn(composer, "parcels", 0, TerritoryMapKind.Parcels);
        AddColumn(composer, "influence", ColumnWidth + ColumnGap, TerritoryMapKind.Influence);

        SingleComposer = composer
            .AddStaticText(Text("tabs-hint"), CairoFont.WhiteSmallText(), ElementBounds.Fixed(0, 325, ContentWidth, 34))
            .AddDynamicText("", CairoFont.WhiteSmallText(), ElementBounds.Fixed(0, 359, ContentWidth, 25), "status")
            .AddSmallButton(Text("reset"), Reset, ElementBounds.Fixed(0, 387, 145, 26))
            .AddSmallButton(Text("save"), Save, ElementBounds.Fixed(ContentWidth - 100, 387, 100, 26))
            .EndChildElements().Compose();
    }

    private void AddColumn(GuiComposer composer, string key, int x, TerritoryMapKind kind)
    {
        void AddToggle(string field, int y, System.Action<bool> change)
        {
            composer.AddSwitch(change, ElementBounds.Fixed(x, y, 24, 24), key + field, 20);
            composer.AddStaticText(Text(field), CairoFont.WhiteSmallText(), ElementBounds.Fixed(x + 30, y + 2, ColumnWidth - 30, 22));
        }

        void AddLabel(string field, int y)
            => composer.AddStaticText(Text(field), CairoFont.WhiteSmallText(), ElementBounds.Fixed(x, y, ColumnWidth, 22));

        void AddOpacity(string field, int y, System.Action<int> change)
        {
            AddLabel(field, y);
            composer.AddSlider(value => { change(value); return true; }, ElementBounds.Fixed(x, y + 20, ColumnWidth, 24), key + field);
        }

        composer.AddStaticText(Text(key), CairoFont.WhiteSmallText(), ElementBounds.Fixed(x, 0, ColumnWidth, 23));
        AddToggle("show", 27, value => draft.For(kind).ShowBoundaries = value);
        AddToggle("map-names", 55, value => draft.For(kind).ShowMapNames = value);
        AddToggle("minimap-names", 83, value => draft.For(kind).ShowMinimapNames = value);
        AddLabel("colour", 112);
        composer.AddTextInput(ElementBounds.Fixed(x, 132, ColumnWidth, 25), value => draft.For(kind).Colour = value,
            CairoFont.WhiteSmallText(), key + "colour");
        AddLabel("thickness", 166);
        composer.AddDropDown(widths, widthNames, 0,
            (value, selected) =>
            {
                if (selected && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int width))
                    draft.For(kind).LineWidthInHalfPixels = width;
            }, ElementBounds.Fixed(x, 186, ColumnWidth, 25), key + "thickness");
        AddOpacity("outline-opacity", 224, value => draft.For(kind).LineOpacity = value);
        if (kind == TerritoryMapKind.Influence)
            AddOpacity("fill-opacity", 269, value => draft.For(kind).FillOpacity = value);
    }

    private void SetControls()
    {
        void SetColumn(string key, TerritoryMapStyle style)
        {
            SingleComposer.GetSwitch(key + "show").SetValue(style.ShowBoundaries);
            SingleComposer.GetSwitch(key + "map-names").SetValue(style.ShowMapNames);
            SingleComposer.GetSwitch(key + "minimap-names").SetValue(style.ShowMinimapNames);
            SingleComposer.GetTextInput(key + "colour").SetValue(style.Colour);
            SingleComposer.GetDropDown(key + "thickness").SetSelectedIndex(style.LineWidthInHalfPixels - TerritoryMapStyle.MinLineWidth);
            SingleComposer.GetSlider(key + "outline-opacity").SetValues(style.LineOpacity, 0, 100, 1, "%");
        }

        SetColumn("parcels", draft.Parcels);
        SetColumn("influence", draft.Influence);
        SingleComposer.GetSlider("influencefill-opacity").SetValues(draft.Influence.FillOpacity, 0, 100, 1, "%");
    }

    private bool Reset()
    {
        draft = new();
        SetControls();
        ShowStatus("reset-pending");
        return true;
    }

    private bool Save()
    {
        if (TerritoryMapStyle.NormalizeColour(draft.Parcels.Colour) == null)
            ShowStatus("invalid-parcels");
        else if (TerritoryMapStyle.NormalizeColour(draft.Influence.Colour) == null)
            ShowStatus("invalid-influence");
        else if (settings.TrySave(draft))
            TryClose();
        else
            ShowStatus("save-error");
        return true;
    }

    private void ShowStatus(string key) => SingleComposer.GetDynamicText("status").SetNewText(Text(key));
}
