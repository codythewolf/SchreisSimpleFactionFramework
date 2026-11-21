using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class EconomyTests
{
    [Fact]
    public void ConfiguredRanksAreExcludedFromGeneralAndLeaderReceivesRemainders()
    {
        var result = EconomyDistribution.Split(100, new Dictionary<int,int>{{20000,2500},{10000,2500}},
            new Dictionary<int,string[]>{{20000,["leader"]},{10000,["a","b"]}}, ["leader","a","b","member","member"], "leader");
        Assert.Equal(26, result["leader"]); Assert.Equal(12, result["a"]); Assert.Equal(12, result["b"]); Assert.Equal(50, result["member"]);
    }
    [Fact]
    public void EmptyRankReturnsItsPortionToGeneralAndEmptyGeneralGoesToLeader()
    {
        var result = EconomyDistribution.Split(101, new Dictionary<int,int>{{10000,5000}}, new Dictionary<int,string[]>(), ["m"], "leader");
        Assert.Equal(100, result["m"]); Assert.Equal(1,result["leader"]);
        result = EconomyDistribution.Split(101, new Dictionary<int,int>{{20000,5000},{10000,5000}}, new Dictionary<int,string[]>{{20000,["leader"]},{10000,["a","b"]}}, ["leader","a","b"], "leader");
        Assert.Equal(51,result["leader"]); Assert.Equal(25,result["a"]); Assert.Equal(25,result["b"]);
    }
    [Fact]
    public void SeededDistributionsConserveAllWholeBaseUnits()
    {
        var random = new Random(82719);
        for(int n=0;n<1000;n++)
        {
            long value=random.NextInt64(0,CurrencyMath.MaxValue);int first=random.Next(1,10000),second=random.Next(1,10001-first);
            var allocation=EconomyDistribution.Split(value,new Dictionary<int,int>{{1,first},{2,second}},new Dictionary<int,string[]>{{1,["a","b"]},{2,["leader"]}},["a","b","leader","c","d","d"],"leader");
            Assert.Equal(value,allocation.Values.Sum());Assert.All(allocation.Values,v=>Assert.True(v>0));
        }
    }
    [Fact]
    public void InvalidPercentagesAndDuplicateRankRecipientsReject()
    {
        Assert.Throws<InvalidOperationException>(()=>EconomyDistribution.Split(10,new Dictionary<int,int>{{1,9000},{2,2000}},new Dictionary<int,string[]>(),[],"leader"));
        Assert.Throws<InvalidOperationException>(()=>EconomyDistribution.Split(10,new Dictionary<int,int>{{1,5000},{2,5000}},new Dictionary<int,string[]>{{1,["a"]},{2,["a"]}},[],"leader"));
    }
    [Fact]
    public void RegisterRejectsNegativeFundsDuplicateOwnersAndCofferReservations()
    {
        var l=new EconomyLedger{OwnerKind="player",OwnerId="uid"};var data=new EconomyWorldData{Ledgers=[l]};data.Validate();
        l.Currencies.Add(new(){Tag="coins",Coins=[new(){EntryId="1",Template="snapshot",Quantity=-1,UnitValue=1}]});Assert.Throws<InvalidOperationException>(data.Validate);
        l.Currencies.Clear();data.Ledgers.Add(new(){OwnerKind="player",OwnerId="uid"});Assert.Throws<InvalidOperationException>(data.Validate);data.Ledgers.RemoveAt(1);
        data.Coffers.Add(new(){LedgerId=l.Id,Currency="coins"});data.Coffers.Add(new(){LedgerId=l.Id,Currency="coins"});Assert.Throws<InvalidOperationException>(data.Validate);
    }
}
