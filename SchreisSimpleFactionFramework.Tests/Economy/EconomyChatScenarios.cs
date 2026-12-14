using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task LedgerHelpInvalidCommandsAndCofferRejectionsRemainSafeNativeChatText()
    {
        Coins();var p=await Ordinary("CofferChat");var admin=await World.JoinPlayer("LedgerHelpAdmin");
        async Task<string> Reply(Atlas.Api.ITestPlayer player,string command)
        {
            int start=player.Client.ChatLines().Count();await player.Say(command);string reply=string.Join("\n",player.Client.ChatLines().Skip(start));
            Assert.NotEmpty(reply);VtmlParser.Tokenize(World.Api.Logger,"<font color=\"#CCe0cfbb\">"+reply+"</font>");return reply;
        }
        string help=await Reply(p,"/ledger help");Assert.Contains("Ledger references:",help);Assert.DoesNotContain("<nameOrId>",help);Assert.DoesNotContain("Administrator tools:",help);
        Assert.Contains("/ledger info me",await Reply(p,"/ledger balance coins"));
        await Reply(p,"/ledger info");await Reply(p,"/help ledger");await Reply(p,"/ledger");await Reply(p,"/ledger help");
        string adminHelp=await Reply(admin,"/ledger help");Assert.Contains("Administrator tools:",adminHelp);Assert.DoesNotContain("<catalogueId|groupId>",adminHelp);
        Good(Currency.Edit(c=>c.Currencies["coins"].DisplayName="Owner's \"coins\" {1:sample} <font> & ledger"));
        string info=await Reply(p,"/currency info coins");Assert.Contains("Owner's \"coins\" {1:sample}",info);Assert.DoesNotContain("&apos;",info);Assert.DoesNotContain("&quot;",info);Assert.DoesNotContain("<font> & ledger",info);
        Hold(p,"game:gear-rusty",10);Good(Eco.Deposit(As(p),"me","coins"));var be=Place(p);Good(Eco.BindCoffer(As(p),"me","coins",be.Pos));using var capture=new ViewCapture(this);Packet(be,p,new(){Action="open"});
        var mouse=p.Player.InventoryManager.MouseItemSlot;mouse.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-tin")),1);mouse.MarkDirty();
        int chatStart=p.Client.ChatLines().Count();Packet(be,p,Click(capture.Get(p)));string rejected=string.Join("\n",p.Client.ChatLines().Skip(chatStart));
        Assert.Contains("Only this Coffer's enabled currency items may be deposited.",rejected);Assert.DoesNotContain("&apos;",rejected);Assert.Equal(10,Value(p));Assert.Equal(1,mouse.StackSize);VtmlParser.Tokenize(World.Api.Logger,"<font>"+rejected+"</font>");
        await Reply(p,"/ledger info me");NoEngineErrors();
    }
}
public sealed class NativeChatTextTests
{
    [Theory]
    [InlineData("Coffer's \"coins\" <ledger> & balance")]
    [InlineData("&apos; &quot; &amp; &lt; &gt; &nbsp;")]
    [InlineData("Use <font> as plain text & leave the tag closed")]
    public void PlainTextRoundTripsThroughNativeMarkupParser(string text)
    {
        var tokens = VtmlParser.Tokenize(null, NativeChatText.Escape(text));
        Assert.Equal(text, string.Concat(tokens.OfType<VtmlTextToken>().Select(token => token.Text)));
    }
}
