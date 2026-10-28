using FactionFramework;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CofferDialogLayoutTests
{
    [Theory]
    [InlineData(0.75f)] [InlineData(1f)] [InlineData(1.5f)] [InlineData(2f)]
    public void NativeBoundsKeepTitleBackgroundAndPaddedControlsInsideOneFrame(float scale)
    {
        float previousScale=RuntimeEnv.GUIScale;RuntimeEnv.GUIScale=scale;
        try
        {
        var layout=new CofferDialogLayout();var screen=ElementBounds.Fixed(0,0,1920,1080);
        ElementBounds.Empty.WithChild(screen);screen.WithChild(layout.Frame);layout.Frame.WithChildren(layout.Background,layout.TitleBar,layout.Content);
        layout.Content.WithChildren(layout.Summary,layout.Grid,layout.Previous,layout.Pages,layout.Next);
        screen.CalcWorldBounds();layout.Frame.CalcWorldBounds();
        foreach(var bounds in new[]{layout.Background,layout.TitleBar,layout.Content,layout.Summary,layout.Grid,layout.Previous,layout.Pages,layout.Next})bounds.CalcWorldBounds();
        Assert.Equal(layout.Frame.OuterWidth,layout.Background.OuterWidth,5);Assert.Equal(layout.Frame.OuterWidth,layout.TitleBar.OuterWidth,5);
        Assert.Equal(layout.Background.absX,layout.TitleBar.absX,5);Assert.Equal(layout.Background.absY,layout.TitleBar.absY,5);
        Assert.True(layout.Content.absX>layout.Background.absX);Assert.True(layout.Content.absY>=layout.TitleBar.absY+layout.TitleBar.OuterHeight);
        foreach(var control in new[]{layout.Summary,layout.Grid,layout.Previous,layout.Pages,layout.Next})
        {
            Assert.True(control.absX>=layout.Content.absX);Assert.True(control.absX+control.OuterWidth<=layout.Content.absX+layout.Content.OuterWidth+.001);
            Assert.True(control.absY>=layout.Content.absY);Assert.True(control.absY+control.OuterHeight<=layout.Content.absY+layout.Content.OuterHeight+.001);
        }
        Assert.True(layout.Content.absX+layout.Content.OuterWidth<layout.Background.absX+layout.Background.OuterWidth);
        Assert.True(layout.Content.absY+layout.Content.OuterHeight<layout.Background.absY+layout.Background.OuterHeight);
        Assert.Equal(layout.Grid.absX+layout.Grid.OuterWidth/2,layout.Pages.absX+layout.Pages.OuterWidth/2,5);
        Assert.True(layout.Previous.absX+layout.Previous.OuterWidth<=layout.Pages.absX);Assert.True(layout.Pages.absX+layout.Pages.OuterWidth<=layout.Next.absX);
        Assert.Equal(EconomyService.CofferSlots,CofferDialogLayout.Columns*CofferDialogLayout.Rows);
        }
        finally{RuntimeEnv.GUIScale=previousScale;}
    }
}
