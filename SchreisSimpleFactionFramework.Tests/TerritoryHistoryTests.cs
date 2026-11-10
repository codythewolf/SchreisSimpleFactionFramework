using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed class TerritoryHistoryTests
{
    private static string Id()=>Guid.NewGuid().ToString("N");
    private static TerritoryFaction F(string id,FactionCategory category=FactionCategory.Residence,string? parent=null)=>new(id,"server-defined-type",category,parent,[],new());
    private static TerritorySourceState Source(params TerritoryFaction[] fs)=>new(){Factions=fs.ToDictionary(f=>f.Id)};
    [Fact]
    public void EastSubdivisionKeepsDayTwentyWhileUnsplitContinuityKeepsDayTen()
    {
        string faction=Id(),parcel=Id();var source=Source(F(faction));string west=Id(),east=Id();source.SoIs[west]=new(west,faction,0,new(0,0,4,9),true);var state=ParcelInfluenceHistory.Update(parcel,[new(0,0,9,9)],source,[],10,10);source.SoIs[east]=new(east,faction,0,new(5,0,9,9),true);state=ParcelInfluenceHistory.Update(parcel,state.Shape,source,[state],20,20);source.SoIs[west]=source.SoIs[west] with {Active=false};state=ParcelInfluenceHistory.Update(parcel,state.Shape,source,[state],30,30);Assert.Equal(10,state.Continuity.Single().Since);var split=ParcelInfluenceHistory.Update(Id(),[new(5,0,9,9)],source,[state],40,40,"subdivision");Assert.Equal(20,split.Continuity.Single().Since);var noCoverage=ParcelInfluenceHistory.Update(parcel,[new(0,0,4,9)],source,[state],40,40,"subdivision");Assert.Equal("ungoverned",ParcelAuthorityResolver.Resolve(noCoverage,source).Status);
    }
    [Fact]
    public void ResolverFiltersInOrderAndDoesNotInventInheritedCoverage()
    {
        string a=Id(),b=Id(),c=Id();var source=Source(F(a,FactionCategory.Association),F(b),F(c,FactionCategory.Residence,b));foreach(var f in source.Factions.Values){string id=Id();source.SoIs[id]=new(id,f.Id,0,new(0,0,9,9),true);}var state=ParcelInfluenceHistory.Update(Id(),[new(0,0,9,9)],source,[],1,1);Assert.Equal(b,ParcelAuthorityResolver.Resolve(state,source).GovernorId);state.Continuity.Single(s=>s.FactionId==a).Since=0;Assert.Equal(a,ParcelAuthorityResolver.Resolve(state,source).GovernorId);state.Continuity.RemoveAll(s=>s.FactionId!=c);state.Pieces.RemoveAll(p=>p.FactionId!=c);Assert.Equal(c,ParcelAuthorityResolver.Resolve(state,source).GovernorId);
    }
    [Fact]
    public void CoverageCountsOnceAndChangedFinalTieCannotResurrectOldChoice()
    {
        string a=Id(),b=Id(),parcelId=Id();var source=Source(F(a),F(b));foreach(string f in new[]{a,b}){string id=Id();source.SoIs[id]=new(id,f,0,new(0,0,9,9),true);}var outbox=new TerritoryOutboxData();outbox.Capture(new(),source,1);var parcel=new ParcelRecord{Id=parcelId,Name="Tie",Subplots=[ParcelSubplot.Between(0,0,9,9)]};var data=new ParcelAuthorityWorldData();Assert.True(ParcelAuthorityEngine.Reconcile(data,[parcel],outbox,1));var state=data.Parcels[parcelId];var tie=ParcelAuthorityResolver.Resolve(state,data.Source);Assert.Equal("awaiting-choice",tie.Status);state.ChosenFactionId=a;state.ChosenTie=tie.Candidates;Assert.Equal(a,ParcelAuthorityResolver.Resolve(state,data.Source).GovernorId);var parent=source.Copy();parent.Factions[a]=parent.Factions[a] with {ParentId=b};outbox.Capture(source,parent,2);outbox.Capture(parent,source,3);Assert.True(ParcelAuthorityEngine.Reconcile(data,[parcel],outbox,3));Assert.Equal("awaiting-choice",ParcelAuthorityResolver.Resolve(data.Parcels[parcelId],data.Source).Status);Assert.Null(data.Parcels[parcelId].ChosenFactionId);
    }
    [Fact]
    public void SourceOutboxProvesOrderedDeltasAndRejectsChangedOrMissingEvidence()
    {
        string a=Id();var initial=Source(F(a));var outbox=new TerritoryOutboxData();outbox.Capture(new(),initial,1);var after=initial.Copy();after.Factions[a].Policy.AllowForeignNeutralFactions=true;after.Factions[a].Policy.ChangeSequence++;outbox.Capture(initial,after,2);Assert.Equal(after.Fingerprint(),outbox.Replay().Fingerprint());var corrupt=outbox.Copy();corrupt.Events[0].GameDays=99;Assert.Throws<InvalidOperationException>(()=>corrupt.Replay());corrupt=outbox.Copy();corrupt.Events.RemoveAt(0);Assert.Throws<InvalidOperationException>(()=>corrupt.Replay());
    }

    [Fact]
    public void FullLossAndReturnResetContinuityButOverlappingSquaresCountOnlyOnce()
    {
        string faction=Id(),a=Id(),b=Id();var source=Source(F(faction));source.SoIs[a]=new(a,faction,0,new(0,0,5,9),true);source.SoIs[b]=new(b,faction,0,new(4,0,9,9),true);
        var state=ParcelInfluenceHistory.Update(Id(),[new(0,0,9,9)],source,[],1,10);Assert.Equal(100,state.Pieces.Sum(p=>p.Bounds.Area));source.SoIs[a]=source.SoIs[a] with{Active=false};state=ParcelInfluenceHistory.Update(state.ParcelId,state.Shape,source,[state],2,20);Assert.Equal(1,state.Continuity.Single().Since);
        source.SoIs[b]=source.SoIs[b] with{Active=false};state=ParcelInfluenceHistory.Update(state.ParcelId,state.Shape,source,[state],3,30);Assert.Empty(state.Continuity);source.SoIs[a]=source.SoIs[a] with{Active=true};state=ParcelInfluenceHistory.Update(state.ParcelId,state.Shape,source,[state],4,5);Assert.Equal(4,state.Continuity.Single().Since);Assert.Equal(5,state.Continuity.Single().GameDays);
    }
    [Fact]
    public void AssemblyCannotMixGovernorsOrResolvedAndUnresolvedJurisdictions()
    {
        string a=Id(),b=Id();var source=Source(F(a),F(b));string sa=Id(),sb=Id();source.SoIs[sa]=new(sa,a,0,new(0,0,1,1),true);source.SoIs[sb]=new(sb,b,0,new(2,0,3,1),true);
        var left=ParcelInfluenceHistory.Update(Id(),[new(0,0,1,1)],source,[],1,1);var right=ParcelInfluenceHistory.Update(Id(),[new(2,0,3,1)],source,[],1,1);var merged=ParcelInfluenceHistory.Update(left.ParcelId,left.Shape.Concat(right.Shape),source,[left,right],2,2);
        Assert.Throws<InvalidOperationException>(()=>ParcelAuthorityEngine.RequireAssemblyJurisdiction([left,right],merged,source));
        source.SoIs[sb]=source.SoIs[sb] with{FactionId=a};right=ParcelInfluenceHistory.Update(right.ParcelId,right.Shape,source,[],1,1);merged=ParcelInfluenceHistory.Update(left.ParcelId,left.Shape.Concat(right.Shape),source,[left,right],2,2);ParcelAuthorityEngine.RequireAssemblyJurisdiction([left,right],merged,source);Assert.Equal(8,merged.Pieces.Sum(p=>p.Bounds.Area));
    }
    [Fact]
    public void BothSubdivisionResultsRetainOnlyStillValidOwnerChoice()
    {
        string a=Id(),b=Id();var source=Source(F(a),F(b));foreach(string f in new[]{a,b}){string id=Id();source.SoIs[id]=new(id,f,0,new(0,0,3,1),true);}var state=ParcelInfluenceHistory.Update(Id(),[new(0,0,3,1)],source,[],1,1);state.ChosenTie=ParcelAuthorityResolver.Resolve(state,source).Candidates;state.ChosenFactionId=a;
        foreach(string id in new[]{state.ParcelId,Id()}){var split=ParcelInfluenceHistory.Update(id,[new(0,0,1,1)],source,[state],2,2,"subdivision");Assert.Equal(a,ParcelAuthorityResolver.Resolve(split,source).GovernorId);}
    }
    [Fact]
    public void SourceCursorMismatchIsUnavailableAndRetainedReplayIsIdempotent()
    {
        string a=Id();var source=Source(F(a));var outbox=new TerritoryOutboxData();outbox.Capture(new(),source,1);var state=new ParcelAuthorityWorldData();Assert.True(ParcelAuthorityEngine.Reconcile(state,[],outbox,1));Assert.False(ParcelAuthorityEngine.Reconcile(state,[],outbox,2));var changed=source.Copy();changed.Factions[a].Policy.AllowForeignNeutralFactions=true;outbox.Capture(source,changed,3);Assert.True(ParcelAuthorityEngine.Reconcile(state,[],outbox,3));Assert.False(ParcelAuthorityEngine.Reconcile(state,[],outbox,4));var shorter=new TerritoryOutboxData();shorter.Capture(new(),source,1);Assert.Throws<RecoveryRequiredException>(()=>ParcelAuthorityEngine.Reconcile(state,[],shorter,4));
    }

    [Fact]
    public void AuthorityCommitSealDetectsMissingOrChangedRetainedAuditHistory()
    {
        var state=new ParcelAuthorityWorldData();var outbox=new TerritoryOutboxData();Assert.True(ParcelAuthorityEngine.Reconcile(state,[],outbox,1));state.Seal(1);state.Validate([],[]);ParcelAuthorityEngine.Audit(state,"review-example","server",null,2,new{Reason="retained"});state.Revision++;state.Seal(2);state.Validate([],[]);var missing=state.Copy();missing.Events.RemoveAt(0);Assert.Throws<InvalidOperationException>(()=>missing.Validate([],[]));var changed=state.Copy();changed.Events[0].GameDays=99;Assert.Throws<InvalidOperationException>(()=>changed.Validate([],[]));
    }
}
