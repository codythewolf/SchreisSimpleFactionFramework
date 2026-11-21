using Vintagestory.API.Client;

namespace FactionFramework;

// Presentation only. The server still defines the inventory and validates all transfers.
public sealed class CofferDialogLayout
{
    public const int Columns = 9, Rows = 6;
    public const double Padding = 20, SummaryHeight = 25, SectionGap = 12;
    public const double ButtonWidth = 100, ButtonHeight = 25, PageLabelWidth = 140;

    public ElementBounds Frame { get; }
    public ElementBounds Background { get; } = ElementBounds.Fill;
    public ElementBounds TitleBar { get; } = ElementStdBounds.TitleBar();
    public ElementBounds Content { get; }
    public ElementBounds Summary { get; }
    public ElementBounds Grid { get; }
    public ElementBounds Previous { get; }
    public ElementBounds Pages { get; }
    public ElementBounds Next { get; }

    public CofferDialogLayout()
    {
        Grid = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, SummaryHeight + SectionGap, Columns, Rows);
        double width = Grid.fixedWidth, footerY = Grid.fixedY + Grid.fixedHeight + SectionGap;
        double contentHeight = footerY + ButtonHeight;
        Frame = ElementBounds.Fixed(0, 0, width + 2 * Padding, GuiStyle.TitleBarHeight + 2 * Padding + contentHeight)
            .WithAlignment(EnumDialogArea.CenterMiddle);
        Content = ElementBounds.Fixed(Padding, GuiStyle.TitleBarHeight + Padding, width, contentHeight);
        Summary = ElementBounds.Fixed(0, 0, width, SummaryHeight);
        Previous = ElementBounds.Fixed(0, footerY, ButtonWidth, ButtonHeight);
        Pages = ElementBounds.Fixed((width - PageLabelWidth) / 2, footerY, PageLabelWidth, ButtonHeight);
        Next = ElementBounds.Fixed(width - ButtonWidth, footerY, ButtonWidth, ButtonHeight);
    }
}
