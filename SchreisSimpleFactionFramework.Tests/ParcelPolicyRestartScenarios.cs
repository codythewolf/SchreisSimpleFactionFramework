using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig",TargetPath="ModConfig")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelPolicyRestartScenarios : StabilityScenarioBase
{
    private ParcelService Parcels=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private const string Id="3123456789abcdef0123456789abcdef";
    private static string uid="",policyId="",applied="";
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task S01_SavePolicyTemplateAndDifferentAppliedCopy()
    {
        var admin=await World.JoinPlayer("PolicySaveAdmin"); var owner=await Ordinary("PolicySaveOwner"); var member=await Ordinary("PolicySaveUser"); uid=member.Player.PlayerUID;
        await Found(owner,"town","Saved Policy Town"); await Join(owner,member,"Saved Policy Town");
        await owner.Say("/faction parcelpolicy \"Saved Policy Town\" create Citizens");
        await owner.Say("/faction parcelpolicy \"Saved Policy Town\" set Citizens access exactrank member use");
        await owner.Say("/faction parcelpolicy \"Saved Policy Town\" default Citizens"); policyId=Find("Saved Policy Town")!.DefaultParcelPolicyId!;
        Assert.True(Parcels.Register(Id,"Saved Policy Parcel",0,[ParcelSubplot.Between(100,100,102,102)],"test-admin").Succeeded);
        int start=admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {Id} faction \"Saved Policy Town\"");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
        await owner.Say("/faction parcelpolicy \"Saved Policy Town\" set Citizens access exactrank member build");
        applied=JsonSerializer.Serialize(Parcels.Find(Id).PrivilegeRules);
        await Disconnect(admin,owner,member); await FlushNativeFiles(); NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=120000)]
    public void S02_RestartPreservesTemplateDefaultAndIndependentAppliedPrivileges()
    {
        var faction=Find("Saved Policy Town")!; Assert.Equal(policyId,faction.DefaultParcelPolicyId);
        Assert.Equal(ParcelInteractionScope.Build,Assert.Single(Assert.Single(faction.ParcelPolicies).Rules).Interaction);
        var parcel=Parcels.Find(Id); Assert.Equal(policyId,parcel.LastAppliedPolicyId); Assert.Equal(applied,JsonSerializer.Serialize(parcel.PrivilegeRules));
        Assert.Equal(ParcelInteractionScope.Use,parcel.NativeInteractionAccess[uid]); Assert.Equal("active (parcel rules)",Parcels.ProtectionStatus(Id));
        var native=Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(Id));
        Assert.Equal(EnumBlockAccessFlags.Use|EnumBlockAccessFlags.Traverse,native.PermittedPlayerUids[uid]);
        NoEngineErrors();
    }
}
