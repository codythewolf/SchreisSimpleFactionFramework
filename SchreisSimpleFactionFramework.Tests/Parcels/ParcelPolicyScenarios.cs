using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath="ModConfig")]
public sealed class ParcelPolicyScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;
    private string Register()
    {
        string id=Guid.NewGuid().ToString("N");
        var result=Parcels.Register(id,"Policy Parcel",0,[ParcelSubplot.Between(100,100,102,102)],"test-admin"); Assert.True(result.Succeeded,result.Message); return id;
    }
    private async Task<string> Preview(ITestPlayer admin,string id,string target)
    {
        int start=admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {id} {target}");
        return admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal));
    }
    private async Task Assign(ITestPlayer admin,string id,string target)=>await admin.Say(await Preview(admin,id,target));
    private FactionParcelPolicy Policy(string faction,string name)=>Assert.Single(Find(faction)!.ParcelPolicies,p=>p.Name==name);
    private LandClaim Native(string id)=>Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));
    private void Scope(ITestPlayer player,string id,ParcelInteractionScope scope)
    {
        player.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        var claim=Native(id); var pos=new BlockPos(101,60,101,0);
        Assert.Equal(scope>=ParcelInteractionScope.Build?EnumWorldAccessResponse.Granted:EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(player.Player,pos,EnumBlockAccessFlags.BuildOrBreak));
        Assert.Equal(scope>=ParcelInteractionScope.Use?EnumWorldAccessResponse.Granted:EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(player.Player,pos,EnumBlockAccessFlags.Use));
        Assert.Equal(scope>=ParcelInteractionScope.Traverse,claim.TestPlayerAccess(player.Player,EnumBlockAccessFlags.Traverse)!=EnumPlayerAccessResult.Denied);
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DefaultsApplyOnAcquisitionCopiesAreIndependentAndRefreshIsExplicit()
    {
        var admin=await World.JoinPlayer("PolicyAdmin"); var owner=await Ordinary("PolicyOwner"); var member=await Ordinary("PolicyMember");
        await Found(owner,"town","Policy Town"); await Join(owner,member,"Policy Town"); string id=Register();
        await owner.Say("/faction parcelpolicy \"Policy Town\" create Citizens");
        await owner.Say("/faction parcelpolicy \"Policy Town\" set Citizens citizens exactrank member use");
        await owner.Say("/faction parcelpolicy \"Policy Town\" default Citizens"); string policyId=Policy("Policy Town","Citizens").Id;
        await Assign(admin,id,"faction \"Policy Town\"");
        Assert.Equal(policyId,Parcels.Find(id).LastAppliedPolicyId); Scope(member,id,ParcelInteractionScope.Use); Scope(owner,id,ParcelInteractionScope.Build);
        await owner.Say("/faction parcelpolicy \"Policy Town\" set Citizens citizens exactrank member build");
        Assert.Equal(ParcelInteractionScope.Use,Assert.Single(Parcels.Find(id).PrivilegeRules).Interaction); Scope(member,id,ParcelInteractionScope.Use);
        await owner.Say($"/parcel policy {id} refresh"); Scope(member,id,ParcelInteractionScope.Build);
        await owner.Say($"/parcel rules {id} set citizens exactrank member traverse"); Scope(member,id,ParcelInteractionScope.Traverse);
        Assert.Equal(ParcelInteractionScope.Build,Assert.Single(Policy("Policy Town","Citizens").Rules).Interaction);
        await owner.Say($"/parcel policy {id} refresh"); Scope(member,id,ParcelInteractionScope.Build);
        await Assign(admin,id,"player PolicyOwner"); Assert.Empty(Parcels.Find(id).PrivilegeRules); Assert.Null(Parcels.Find(id).LastAppliedPolicyId); Assert.Empty(Parcels.Find(id).NativeInteractionAccess);
        Scope(member,id,ParcelInteractionScope.None); Scope(owner,id,ParcelInteractionScope.Build); NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DefaultChangesInvalidateTransferPreviewAndDeletingTemplatesPreservesAppliedCopies()
    {
        var admin=await World.JoinPlayer("DefaultAdmin"); var owner=await Ordinary("DefaultOwner");
        await Found(owner,"town","Default Town"); string id=Register(); string confirm=await Preview(admin,id,"faction \"Default Town\"");
        await owner.Say("/faction parcelpolicy \"Default Town\" create Default");
        await owner.Say("/faction parcelpolicy \"Default Town\" set Default members minrank 100 traverse");
        await owner.Say("/faction parcelpolicy \"Default Town\" default Default"); await admin.Say(confirm); Assert.Equal("unowned",Parcels.Find(id).OwnerKind);
        await Assign(admin,id,"faction \"Default Town\""); string policyId=Parcels.Find(id).LastAppliedPolicyId!;
        await owner.Say("/faction parcelpolicy \"Default Town\" delete Default"); Assert.Single(Find("Default Town")!.ParcelPolicies);
        await owner.Say("/faction parcelpolicy \"Default Town\" default none"); await owner.Say("/faction parcelpolicy \"Default Town\" delete Default");
        Assert.Empty(Find("Default Town")!.ParcelPolicies); Assert.Single(Parcels.Find(id).PrivilegeRules); Assert.Equal(policyId,Parcels.Find(id).LastAppliedPolicyId);
        string before=JsonSerializer.Serialize(Parcels.Find(id)); await owner.Say($"/parcel policy {id} refresh"); Assert.Equal(before,JsonSerializer.Serialize(Parcels.Find(id)));
        await owner.Say($"/parcel policy {id} clear"); Assert.Empty(Parcels.Find(id).PrivilegeRules); Assert.Null(Parcels.Find(id).LastAppliedPolicyId); NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DelegatedManagementRequiresDirectMembershipAndCannotGrantManagementRights()
    {
        var admin=await World.JoinPlayer("DelegateAdmin"); var owner=await Ordinary("DelegateOwner"); var member=await Ordinary("DelegateMember");
        await Found(owner,"province","Policy Province"); await Found(owner,"town","Policy Child","Policy Province"); await Join(owner,member,"Policy Child");
        await owner.Say("/faction parcelpolicy \"Policy Province\" create Managers");
        await owner.Say("/faction parcelpolicy \"Policy Province\" set Managers managers exactrank member unset ApplyPolicy,EditInteraction,RenameParcel");
        await owner.Say("/faction parcelpolicy \"Policy Province\" default Managers"); string id=Register(); await Assign(admin,id,"faction \"Policy Province\"");
        await member.Say($"/parcel rename {id} Unauthorized"); Assert.Equal("Policy Parcel",Parcels.Find(id).Name);
        await member.Say("/faction parcelpolicy \"Policy Province\" create Unauthorized"); Assert.Single(Find("Policy Province")!.ParcelPolicies);
        await Join(owner,member,"Policy Province");
        await member.Say($"/parcel rename {id} Delegated"); Assert.Equal("Delegated",Parcels.Find(id).Name);
        await member.Say($"/parcel rules {id} set citizens exactrank member use"); Scope(member,id,ParcelInteractionScope.Use);
        await member.Say($"/parcel rules {id} set escalation exactrank member build RenameParcel"); Assert.DoesNotContain(Parcels.Find(id).PrivilegeRules,r=>r.Id=="escalation");
        await member.Say($"/parcel rules {id} set managers minrank 0 use");
        var managementRule=Assert.Single(Parcels.Find(id).PrivilegeRules,r=>r.Id=="managers");
        Assert.Equal(ParcelRuleCondition.ExactRank,managementRule.Condition); Assert.Null(managementRule.MinimumPrecedence); Assert.Equal("member",Assert.Single(managementRule.RankIds));
        await member.Say($"/parcel rules {id} remove managers"); Assert.Contains(Parcels.Find(id).PrivilegeRules,r=>r.Id=="managers");
        await member.Say($"/parcel policy {id} refresh"); Assert.Single(Parcels.Find(id).PrivilegeRules); Scope(member,id,ParcelInteractionScope.None);
        await member.Say("/faction leave \"Policy Province\""); await member.Say($"/parcel rename {id} LostAuthority"); Assert.Equal("Delegated",Parcels.Find(id).Name);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RankAndMembershipChangesRefreshAccessAndExactRankOverridesMinimumRank()
    {
        var admin=await World.JoinPlayer("RankPolicyAdmin"); var owner=await Ordinary("RankPolicyOwner"); var member=await Ordinary("RankPolicyUser");
        await Found(owner,"town","Rank Town"); await Join(owner,member,"Rank Town"); string id=Register();
        await owner.Say("/faction rank \"Rank Town\" create Treasurer 500");
        await owner.Say("/faction parcelpolicy \"Rank Town\" create Rules");
        await owner.Say("/faction parcelpolicy \"Rank Town\" set Rules ordinary minrank 100 build");
        await owner.Say("/faction parcelpolicy \"Rank Town\" set Rules exception exactrank member none");
        await owner.Say("/faction parcelpolicy \"Rank Town\" set Rules treasurer exactrank allranks=500 use");
        await owner.Say("/faction parcelpolicy \"Rank Town\" default Rules"); await Assign(admin,id,"faction \"Rank Town\""); Scope(member,id,ParcelInteractionScope.None);
        await owner.Say("/faction setrank \"Rank Town\" RankPolicyUser Treasurer"); Scope(member,id,ParcelInteractionScope.Use);
        await owner.Say("/faction rank \"Rank Town\" precedence Treasurer 600"); Scope(member,id,ParcelInteractionScope.Build);
        await owner.Say($"/parcel rules {id} set fixed exactrank Treasurer traverse"); Scope(member,id,ParcelInteractionScope.Traverse);
        await owner.Say("/faction rank \"Rank Town\" rename Treasurer Accountant"); Scope(member,id,ParcelInteractionScope.Traverse);
        await owner.Say("/faction rank \"Rank Town\" previewdelete Accountant member"); Assert.Contains(Find("Rank Town")!.RankData!.Ranks,r=>r.Name=="Accountant");
        Assert.Contains(owner.Client.ChatLines(),s=>s.Contains("missing rank"));
        await member.Say("/faction leave \"Rank Town\""); Scope(member,id,ParcelInteractionScope.None); Assert.DoesNotContain(member.Player.PlayerUID,Native(id).PermittedPlayerUids.Keys);
        NoEngineErrors();
    }
}
