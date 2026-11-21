using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelWildernessCostTests
{
    [Fact]
    public void FixedAndAreaFeesCombineAndZeroComponentsRemainIndependent()
    {
        var c=new ParcelWildernessConfig {PriceConfigured=true,CurrencyTag="coins",FixedCurrencyFee=20,CurrencyPerSquareBlock=2};
        Assert.Equal(28,c.Cost(4)!.BaseUnits);c.FixedCurrencyFee=0;Assert.Equal(8,c.Cost(4)!.BaseUnits);
        c.CurrencyPerSquareBlock=0;Assert.Null(c.Cost(4));c.FixedCurrencyFee=20;Assert.Equal(20,c.Cost(4)!.BaseUnits);
    }
    [Fact]
    public void AreaLimitsTotalCapAndOverflowRejectBeforeAnyPayment()
    {
        var c=new ParcelWildernessConfig {PriceConfigured=true,CurrencyTag="coins",MinimumArea=2,MaximumArea=int.MaxValue,CurrencyPerSquareBlock=CurrencyMath.MaxValue};
        Assert.Throws<InvalidOperationException>(()=>c.Cost(1));Assert.Throws<InvalidOperationException>(()=>c.Cost(2));
        Assert.Throws<OverflowException>(()=>c.Cost(int.MaxValue));
        c.Enabled=true;c.PriceConfigured=false;Assert.Throws<InvalidOperationException>(c.Validate);
    }
    [Fact]
    public void HolesAreNotChargedAndFixedItemsAreNotMultipliedByArea()
    {
        var ring=new[]{ParcelSubplot.Between(0,0,4,0),ParcelSubplot.Between(0,4,4,4),ParcelSubplot.Between(0,1,0,3),ParcelSubplot.Between(4,1,4,3)};
        ParcelWorldData.ValidateGeometry(ring,100,100);
        var c=new ParcelWildernessConfig {PriceConfigured=true,CurrencyTag="coins",FixedCurrencyFee=5,CurrencyPerSquareBlock=2,Requirements=[new(){ItemCode="game:ingot-copper",Quantity=1}]};
        Assert.Equal(37,c.Cost(ring.Sum(p=>p.Area))!.BaseUnits);Assert.Equal(1,c.Requirements[0].Quantity);
    }
}
