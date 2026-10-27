using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig",TargetPath="ModConfig")]
public sealed class ParcelRelationshipScenarios : StabilityScenarioBase
{
    private ParcelService Parcels=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private string Register(string name="Relationship Parcel",int x=100)
    {
        string id=Guid.NewGuid().ToString("N"); var result=Parcels.Register(id,name,0,[ParcelSubplot.Between(x,100,x+2,102)],"test-admin"); Assert.True(result.Succeeded,result.Message);return id;
    }
    private async Task Assign(ITestPlayer admin,string id,string target)
    {
        int start=admin.Client.ChatLines().Count(); await admin.Say($"/parcel owner {id} {target}");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
    }
    private void Scope(ITestPlayer player,string id,ParcelInteractionScope scope)
    {
        player.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        var s=Parcels.Find(id).Subplots[0]; var pos=new BlockPos(s.MinX+1,60,s.MinZ+1,0);
        var native=Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));
        Assert.Equal(scope>=ParcelInteractionScope.Build?EnumWorldAccessResponse.Granted:EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(player.Player,pos,EnumBlockAccessFlags.BuildOrBreak));
        Assert.Equal(scope>=ParcelInteractionScope.Use?EnumWorldAccessResponse.Granted:EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(player.Player,pos,EnumBlockAccessFlags.Use));
        Assert.Equal(scope>=ParcelInteractionScope.Traverse,native.TestPlayerAccess(player.Player,EnumBlockAccessFlags.Traverse)!=EnumPlayerAccessResult.Denied);
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task HierarchySourcesOverridePlayerRulesAndLossOfFullMembershipRevokesTheirBenefits()
    {
        var admin=await World.JoinPlayer("RelAdmin"); var owner=await Ordinary("RelOwner"); var member=await Ordinary("RelMember");
        await Found(owner,"province","Rel Province"); await Found(owner,"town","Rel Town","Rel Province"); await Join(owner,member,"Rel Town");
        string id=Register(); await Assign(admin,id,"faction \"Rel Province\"");
        await owner.Say($"/parcel rules {id} set person player RelMember build"); Scope(member,id,ParcelInteractionScope.Build);
        await owner.Say($"/parcel rules {id} set children descendant direct use"); Scope(member,id,ParcelInteractionScope.Use);
        await member.Say($"/parcel rename {id} Unauthorized"); Assert.Equal("Relationship Parcel",Parcels.Find(id).Name);
        await owner.Say($"/parcel rules {id} set forbidden descendant direct unset RenameParcel"); Assert.DoesNotContain(Parcels.Find(id).PrivilegeRules,r=>r.Id=="forbidden");
        await owner.Say("/faction setrank \"Rel Town\" RelMember initiate"); Scope(member,id,ParcelInteractionScope.Build); // Independent player rule remains.
        await owner.Say($"/parcel rules {id} remove person"); Scope(member,id,ParcelInteractionScope.None);
        await owner.Say("/faction setrank \"Rel Town\" RelMember member"); Scope(member,id,ParcelInteractionScope.Use);
        await member.Say("/faction leave \"Rel Town\""); Scope(member,id,ParcelInteractionScope.None);
        await owner.Say($"/parcel policy {id} info"); Assert.Contains(owner.Client.ChatLines(),s=>s.Contains("descendant direct")); NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PersonalParcelsResolvePlayerReferencesKeepFactionRulesDormantAndClearRulesOnTransfer()
    {
        var admin=await World.JoinPlayer("PersonalAdmin"); var owner=await Ordinary("PersonalOwner"); var guest=await Ordinary("PersonalGuest");
        string id=Register(); await Assign(admin,id,"player PersonalOwner");
        await owner.Say($"/parcel rules {id} set guest player PersonalGuest use"); Scope(guest,id,ParcelInteractionScope.Use);
        await owner.Say($"/parcel rules {id} set dormant minrank 0 build"); Scope(guest,id,ParcelInteractionScope.Use);
        await owner.Say($"/parcel rules {id} set self player PersonalOwner none"); Scope(owner,id,ParcelInteractionScope.Build);
        string before=JsonSerializer.Serialize(Parcels.Find(id)); await owner.Say($"/parcel rules {id} set unknown player UnknownPlayer build"); Assert.Equal(before,JsonSerializer.Serialize(Parcels.Find(id)));
        await guest.Say($"/parcel rules {id} remove self"); Assert.Equal(before,JsonSerializer.Serialize(Parcels.Find(id)));
        await owner.Say($"/parcel policy {id} info"); Assert.Contains(owner.Client.ChatLines(),s=>s.Contains("Faction conditions: inactive"));
        string uid=guest.Player.PlayerUID; await Disconnect(guest); await owner.Say($"/parcel rules {id} set guest player {uid} traverse");
        Assert.Equal(uid,Parcels.Find(id).PrivilegeRules.Single(r=>r.Id=="guest").PlayerUid);
        await Assign(admin,id,"player "+uid); Assert.Empty(Parcels.Find(id).PrivilegeRules); Assert.Empty(Parcels.Find(id).NativeInteractionAccess); Scope(owner,id,ParcelInteractionScope.None); NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AffiliationGrantsOnlyDirectFullMembersAndUnlinkingRevokesBothDirections()
    {
        var admin=await World.JoinPlayer("AssocAdmin");
        await admin.Say("/factiontype create guild"); await admin.Say("/factiontype set guild Category Association"); await admin.Say("/factiontype requirement set guild game:gear-rusty 1 consume");
        var owner=await Ordinary("AssocOwner"); var guildOwner=await Ordinary("AssocGuildOwner"); var guildMember=await Ordinary("AssocGuildUser"); var childMember=await Ordinary("AssocChildUser");
        await Found(owner,"province","Assoc Province"); await Found(owner,"town","Assoc Town","Assoc Province"); await Found(guildOwner,"guild","Assoc Guild");
        await Join(guildOwner,guildMember,"Assoc Guild"); await Join(owner,childMember,"Assoc Town");
        string residence=Register("Residence",100),association=Register("Association",110);
        await Assign(admin,residence,"faction \"Assoc Province\""); await Assign(admin,association,"faction \"Assoc Guild\"");
        await owner.Say($"/parcel rules {residence} set affiliates association affiliated use"); await guildOwner.Say($"/parcel rules {association} set affiliates association affiliated use");
        Scope(guildMember,residence,ParcelInteractionScope.None);
        await owner.Say("/faction approveaffiliation \"Assoc Guild\" \"Assoc Province\""); await guildOwner.Say("/faction affiliate \"Assoc Guild\" \"Assoc Province\"");
        Scope(guildMember,residence,ParcelInteractionScope.Use); Scope(owner,association,ParcelInteractionScope.Use); Scope(childMember,association,ParcelInteractionScope.None);
        await Join(owner,childMember,"Assoc Province"); Scope(childMember,association,ParcelInteractionScope.Use);
        await owner.Say("/faction unaffiliate \"Assoc Guild\" \"Assoc Province\""); Scope(guildMember,residence,ParcelInteractionScope.None); Scope(childMember,association,ParcelInteractionScope.None); Scope(owner,association,ParcelInteractionScope.None);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task IndirectDescendantsDoNotBecomeDirectThroughInheritedStanding()
    {
        var admin=await World.JoinPlayer("DepthAdmin"); await admin.Say("/factiontype create county");
        await admin.Say("/factiontype set county AllowedParentTypeIds province"); await admin.Say("/factiontype requirement set county game:gear-rusty 1 consume");
        await admin.Say("/factiontype set town AllowedParentTypeIds province,county");
        var owner=await Ordinary("DepthOwner"); var member=await Ordinary("DepthMember");
        await Found(owner,"province","Depth Province"); await Found(owner,"county","Depth County","Depth Province"); await Found(owner,"town","Depth Town","Depth County"); await Join(owner,member,"Depth Town");
        string id=Register(); await Assign(admin,id,"faction \"Depth Province\"");
        await owner.Say($"/parcel rules {id} set distant descendant indirect use"); await owner.Say($"/parcel rules {id} set immediate descendant direct none"); Scope(member,id,ParcelInteractionScope.Use);
        await Join(owner,member,"Depth County"); Scope(member,id,ParcelInteractionScope.None);
        await member.Say("/faction leave \"Depth County\""); Scope(member,id,ParcelInteractionScope.Use); NoEngineErrors();
    }
}
