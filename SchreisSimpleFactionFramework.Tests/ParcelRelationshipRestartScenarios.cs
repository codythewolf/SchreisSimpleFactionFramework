using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig",TargetPath="ModConfig")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelRelationshipRestartScenarios : StabilityScenarioBase
{
    private ParcelService Parcels=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private const string Family="4123456789abcdef0123456789abcdef",Personal="5123456789abcdef0123456789abcdef";
    private static string memberUid="",guestUid="",policyId="",history="";
    private async Task Assign(ITestPlayer admin,string id,string target)
    {
        int start=admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {id} {target}");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task S01_SaveRelationshipTemplateAndPersonalPlayerRules()
    {
        var admin=await World.JoinPlayer("RelSaveAdmin"); var owner=await Ordinary("RelSaveOwner"); var member=await Ordinary("RelSaveMember"); var guest=await Ordinary("RelSaveGuest");
        memberUid=member.Player.PlayerUID; guestUid=guest.Player.PlayerUID;
        await Found(owner,"province","Saved Parent"); await Found(owner,"town","Saved Child","Saved Parent"); await Join(owner,member,"Saved Child");
        await owner.Say("/faction parcelpolicy \"Saved Parent\" create Family");
        await owner.Say("/faction parcelpolicy \"Saved Parent\" set Family children descendant direct use");
        await owner.Say("/faction parcelpolicy \"Saved Parent\" set Family guest player RelSaveGuest traverse");
        await owner.Say("/faction parcelpolicy \"Saved Parent\" default Family"); policyId=Find("Saved Parent")!.DefaultParcelPolicyId!;
        Assert.True(Parcels.Register(Family,"Family Parcel",0,[ParcelSubplot.Between(100,100,102,102)],"test-admin").Succeeded);
        Assert.True(Parcels.Register(Personal,"Personal Parcel",0,[ParcelSubplot.Between(110,100,112,102)],"test-admin").Succeeded);
        await Assign(admin,Family,"faction \"Saved Parent\""); await Assign(admin,Personal,"player RelSaveOwner");
        await owner.Say($"/parcel rules {Personal} set guest player RelSaveMember use"); await owner.Say($"/parcel rules {Personal} set dormant ancestor direct build");
        history=JsonSerializer.Serialize(Parcels.Find(Family).OwnershipHistory);
        await Disconnect(admin,owner,member,guest); await FlushNativeFiles(); NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=120000)]
    public async Task S02_RestartPreservesRulesAndMembershipRemovalKeepsIndependentPlayerGrants()
    {
        var family=Parcels.Find(Family); Assert.Equal(policyId,family.LastAppliedPolicyId); Assert.Equal(history,JsonSerializer.Serialize(family.OwnershipHistory));
        Assert.Contains(family.PrivilegeRules,r=>r.Condition==ParcelRuleCondition.DirectDescendant); Assert.Contains(family.PrivilegeRules,r=>r.PlayerUid==guestUid);
        Assert.Equal(ParcelInteractionScope.Use,family.NativeInteractionAccess[memberUid]); Assert.Equal(ParcelInteractionScope.Traverse,family.NativeInteractionAccess[guestUid]);
        Assert.Equal(ParcelInteractionScope.Use,Parcels.Find(Personal).NativeInteractionAccess[memberUid]);
        Assert.Equal("active (parcel rules)",Parcels.ProtectionStatus(Family)); Assert.Equal("active (parcel rules)",Parcels.ProtectionStatus(Personal));
        var member=await Ordinary("RelSaveMember"); Assert.Equal(memberUid,member.Player.PlayerUID); await member.Say("/faction leave \"Saved Child\"");
        Assert.False(Parcels.Find(Family).NativeInteractionAccess.ContainsKey(memberUid)); Assert.Equal(ParcelInteractionScope.Use,Parcels.Find(Personal).NativeInteractionAccess[memberUid]);
        Assert.Equal(history,JsonSerializer.Serialize(Parcels.Find(Family).OwnershipHistory));
        var native=Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(Family)); Assert.False(native.PermittedPlayerUids.ContainsKey(memberUid));
        NoEngineErrors();
    }
}
