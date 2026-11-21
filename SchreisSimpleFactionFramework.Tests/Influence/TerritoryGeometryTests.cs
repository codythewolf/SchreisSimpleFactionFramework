using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed class TerritoryGeometryTests
{
    private static HashSet<(int,int)> Cells(IEnumerable<TerritoryRectangle> rs)=>rs.SelectMany(r=>Enumerable.Range(r.MinX,r.MaxX-r.MinX+1).SelectMany(x=>Enumerable.Range(r.MinZ,r.MaxZ-r.MinZ+1).Select(z=>(x,z)))).ToHashSet();
    [Fact]
    public void UnionIsCanonicalAndPreservesHolesWithoutCountingOverlapsTwice()
    {
        TerritoryRectangle[] ring=[new(0,0,9,1),new(0,8,9,9),new(0,2,1,7),new(8,2,9,7)];Assert.Equal(64,TerritoryGeometry.Area(ring));Assert.Equal(TerritoryGeometry.Fingerprint(ring),TerritoryGeometry.Fingerprint(ring.Reverse().Concat(ring)));Assert.Empty(TerritoryGeometry.Intersect(ring,[new(2,2,7,7)]));
        Assert.Equal(TerritoryGeometry.Fingerprint([new(0,0,9,9)]),TerritoryGeometry.Fingerprint([new(0,0,4,9),new(5,0,9,9),new(1,1,8,8)]));
    }
    [Fact]
    public void RandomizedOperationsMatchIndependentSmallWorldEnumeration()
    {
        var random=new Random(1729);for(int n=0;n<100;n++){TerritoryRectangle[] Make()=>Enumerable.Range(0,random.Next(1,15)).Select(_=>{int x=random.Next(12),z=random.Next(12);return new TerritoryRectangle(x,z,random.Next(x,12),random.Next(z,12));}).ToArray();var a=Make();var b=Make();var ac=Cells(a);var bc=Cells(b);var union=TerritoryGeometry.Union(a.Concat(b));var intersect=TerritoryGeometry.Intersect(a,b);var subtract=TerritoryGeometry.Subtract(a,b);Assert.True(Cells(union).SetEquals(ac.Union(bc)));Assert.True(Cells(intersect).SetEquals(ac.Intersect(bc)));Assert.True(Cells(subtract).SetEquals(ac.Except(bc)));Assert.Equal(Cells(union).Count,union.Sum(r=>r.Area));Assert.Equal(Cells(intersect).Count,intersect.Sum(r=>r.Area));Assert.Equal(Cells(subtract).Count,subtract.Sum(r=>r.Area));Assert.Equal(TerritoryGeometry.Fingerprint(union),TerritoryGeometry.Fingerprint(a.Concat(b).Reverse()));}
    }
    [Fact]
    public void LargeWorldEdgesUseLongAreaAndDoNotEnumerateBlocks()
    {var r=new TerritoryRectangle(0,0,int.MaxValue,int.MaxValue);Assert.Equal(4611686018427387904L,TerritoryGeometry.Area([r]));Assert.Equal(r,TerritoryGeometry.Union([r]).Single());Assert.Throws<InvalidOperationException>(()=>TerritoryGeometry.Union([new(-1,0,2,2)]));}
}
