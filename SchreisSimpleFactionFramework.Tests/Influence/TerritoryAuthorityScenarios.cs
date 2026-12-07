using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed partial class InfluenceScenarios
{
    private ParcelAuthorityService Authority=>Mod.Authority!;
    private static string Confirmation(FactionOperationResult r,string prefix){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal)).Split(' ')[^1];}
    private void Policy(ITestPlayer governor,string faction,params string[] args)=>Good(Authority.HandleEstablishment(As(governor),faction,["confirm",Confirmation(Authority.HandleEstablishment(As(governor),faction,args),"/faction establishment ")]));
    private void LandFees(){Good(Mod.Wilderness!.Configure(Admin,["free"]));Good(Mod.Wilderness.Configure(Admin,["enable","true"]));Good(Mod.Boundaries!.Configure(Admin,["free"]));Good(Mod.Boundaries.Configure(Admin,["enable","true"]));}
    private void Position(ITestPlayer p,int x,int z){p.Player.Entity.Pos.X=(int)World.Api.World.DefaultSpawnPosition.X+x;p.Player.Entity.Pos.Z=(int)World.Api.World.DefaultSpawnPosition.Z+z;p.Player.Entity.Pos.Y=12;}
    private string ClaimSelection(ITestPlayer p,string name,string? faction,int x=2,int z=2)
    {
        Position(p,x,z);var made=Mod.Wilderness!.Claim(As(p),faction==null?["new",name]:["new",name,"faction",faction]);Good(made);string id=made.Message.Split("(ID=")[1].Split(')')[0];Good(Mod.Wilderness.Claim(As(p),["start"]));Position(p,x+1,z+1);Good(Mod.Wilderness.Claim(As(p),["end"]));Good(Mod.Wilderness.Claim(As(p),["add"]));return id;
    }
    private string ClaimPreview(ITestPlayer p)=>Confirmation(Mod.Wilderness!.Claim(As(p),["preview"]),"/parcel claim confirm ");
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityDirectGrantQualifiesForeignOwnerAndCommitsConsumptionWithParcel()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("RuleGovLead");var foreign=await Ordinary("RuleForeign");await Found(gov,"town","Governing Test");await Found(foreign,"town","Foreign Test");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Governing Test",Preview(gov,"Governing Test","found"));LandFees();string id=ClaimSelection(foreign,"Authorized Land","Foreign Test");Assert.False(Mod.Wilderness!.Claim(As(foreign),["preview"]).Succeeded);Assert.False(Authority.HandleEstablishment(As(foreign),"Governing Test",["grant","faction","Foreign Test","acquire","selection:"+id]).Succeeded);
        Policy(gov,"Governing Test","grant","faction","Foreign Test","acquire","selection:"+id,"2h");var grant=Assert.Single(Authority.Inspect(Admin).Authorizations);Assert.Equal("unused",grant.State);string token=ClaimPreview(foreign);Good(Mod.Wilderness.Claim(As(foreign),["confirm",token]));Assert.Equal(Find("Foreign Test")!.Id,Mod.Parcels!.Find(id).OwnerId);var data=Authority.Inspect(Admin);Assert.Equal("consumed",data.Authorizations.Single().State);Assert.Equal(token,data.Authorizations.Single().OutcomeId);Assert.Equal(Find("Governing Test")!.Id,ParcelAuthorityResolver.Resolve(data.Parcels[id],data.Source).GovernorId);Good(Mod.Wilderness.Claim(As(foreign),["confirm",token]));Assert.Single(Authority.Inspect(Admin).Events,e=>e.Action=="authorization-consumed");Assert.Single(Mod.Economy!.Data().Transactions,t=>t.Id==token);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityNeutralPolicyIsExplicitAndRevokedGrantIsNotSilentlySubstituted()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("NeutralGov");var foreign=await Ordinary("NeutralOwner");await Found(gov,"town","Neutral Governor");await Found(foreign,"town","Neutral Foreign");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Neutral Governor",Preview(gov,"Neutral Governor","found"));LandFees();string id=ClaimSelection(foreign,"Neutral Land","Neutral Foreign");Policy(gov,"Neutral Governor","grant","faction","Neutral Foreign","acquire","selection:"+id);string old=Authority.Inspect(Admin).Authorizations.Single().Id;string token=ClaimPreview(foreign);Policy(gov,"Neutral Governor","revoke",old);Policy(gov,"Neutral Governor","grant","faction","Neutral Foreign","acquire","selection:"+id);Assert.False(Mod.Wilderness!.Claim(As(foreign),["confirm",token]).Succeeded);Assert.All(Authority.Inspect(Admin).Authorizations,g=>Assert.NotEqual("consumed",g.State));Policy(gov,"Neutral Governor","neutral","true");token=ClaimPreview(foreign);Good(Mod.Wilderness.Claim(As(foreign),["confirm",token]));Assert.Equal("unused",Authority.Inspect(Admin).Authorizations.Single(g=>g.Id!=old).State);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityExpansionUsesWholeResultAndBoundedDirectApproval()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("ExpandGov");var foreign=await Ordinary("ExpandForeign");await Found(gov,"town","Expansion Governor");await Found(foreign,"town","Expansion Foreign");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Expansion Governor",Preview(gov,"Expansion Governor","found"));LandFees();Policy(gov,"Expansion Governor","neutral","true");string id=ClaimSelection(foreign,"Expansion Land","Expansion Foreign");Good(Mod.Wilderness!.Claim(As(foreign),["confirm",ClaimPreview(foreign)]));Policy(gov,"Expansion Governor","neutral","false");Good(Mod.Boundaries!.Expand(As(foreign),["select",id]));Position(foreign,4,2);Good(Mod.Boundaries.Expand(As(foreign),["start"]));Position(foreign,5,3);Good(Mod.Boundaries.Expand(As(foreign),["end"]));Good(Mod.Boundaries.Expand(As(foreign),["add"]));Assert.False(Mod.Boundaries.Expand(As(foreign),["preview"]).Succeeded);string info=Mod.Boundaries.Expand(As(foreign),["info"]).Message;string reference=info.Split("Selection: ")[1].Split(' ')[0];Policy(gov,"Expansion Governor","grant","faction","Expansion Foreign","expand",id,reference);string token=Confirmation(Mod.Boundaries.Expand(As(foreign),["preview"]),"/parcel expand confirm ");Good(Mod.Boundaries.Expand(As(foreign),["confirm",token]));Assert.Equal(8,Mod.Parcels!.Find(id).Area);Assert.Equal("consumed",Authority.Inspect(Admin).Authorizations.Single().State);NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityTieRequiresOwnerChoiceAndLosingCoverageCannotRestoreOldPriority()
    {
        using var selection=new SelectedMarker();var a=await Ordinary("TieRuleA");var b=await Ordinary("TieRuleB");var owner=await Ordinary("TieRuleOwner");await Found(a,"town","Rule Alpha");await Found(b,"town","Rule Beta");Configure(new(){Reach=16,Founding=[]});Place(a);Commit(a,"Rule Alpha",Preview(a,"Rule Alpha","found"));Place(b,105);Commit(b,"Rule Beta",Preview(b,"Rule Beta","found"));LandFees();string id=ClaimSelection(owner,"Tie Land",null);Assert.False(Mod.Wilderness!.Claim(As(owner),["preview"]).Succeeded);Good(Mod.Wilderness.Claim(As(owner),["authority","Rule Alpha"]));Good(Mod.Wilderness.Claim(As(owner),["confirm",ClaimPreview(owner)]));Assert.Equal(Find("Rule Alpha")!.Id,ParcelAuthorityResolver.Resolve(Authority.Inspect(Admin).Parcels[id],Authority.Inspect(Admin).Source).GovernorId);
        Assert.False(Authority.HandleAuthority(As(a), [id, "choose", "Rule Beta"]).Succeeded);
        string old = Confirmation(Authority.HandleAuthority(As(owner), [id, "choose", "Rule Beta"]), "/parcel authority confirm ");
        Good(Authority.HandleAuthority(Admin, [id, "choose", "Rule Beta"]));
        Assert.False(Authority.HandleAuthority(Admin, ["confirm", "Tie Land", "Rule Alpha"]).Succeeded);
        Good(Authority.HandleAuthority(Admin, ["confirm", "Tie Land", "Rule Beta"]));
        Assert.False(Authority.HandleAuthority(As(owner), ["confirm", old]).Succeeded);
        string soi=Data.Records.Single(r=>r.FactionId==Find("Rule Alpha")!.Id).Id;Commit(a,"Rule Alpha",Preview(a,"Rule Alpha","disable",soi));Commit(a,"Rule Alpha",Preview(a,"Rule Alpha","activate",soi));var data=Authority.Inspect(Admin);Assert.Equal(Find("Rule Beta")!.Id,ParcelAuthorityResolver.Resolve(data.Parcels[id],data.Source).GovernorId);Assert.Null(data.Parcels[id].ChosenFactionId);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityPlayerMembershipPolicyAndRelatedFactionEligibilityStayIndependent()
    {
        using var selection=new SelectedMarker();var leader=await Ordinary("RuleParent");var player=await Ordinary("RuleCitizen");await Found(leader,"province","Rule Province");await Found(leader,"town","Rule Child","Rule Province");Configure(new(){Reach=16,Founding=[]},"province");Place(leader);Commit(leader,"Rule Province",Preview(leader,"Rule Province","found"));LandFees();Policy(leader,"Rule Province","player","fullmember");ClaimSelection(player,"Citizen Land",null);Assert.False(Mod.Wilderness!.Claim(As(player),["preview"]).Succeeded);await Join(leader,player,"Rule Child");Good(Mod.Wilderness.Claim(As(player),["confirm",ClaimPreview(player)]));string child=ClaimSelection(leader,"Child Land","Rule Child",4,2);Good(Mod.Wilderness.Claim(As(leader),["confirm",ClaimPreview(leader)]));Assert.Equal(Find("Rule Child")!.Id,Mod.Parcels!.Find(child).OwnerId);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityAssemblyPreflightRejectsGovernedAndWildernessMixWithoutNativeChanges()
    {
        using var selection=new SelectedMarker();var leader=await Ordinary("RuleAssembler");await Found(leader,"town","Assembly Rule");Configure(new(){Reach=4,Founding=[]});Place(leader);Commit(leader,"Assembly Rule",Preview(leader,"Assembly Rule","found"));LandFees();string a=ClaimSelection(leader,"Governed",null,2,0);Good(Mod.Wilderness!.Claim(As(leader),["confirm",ClaimPreview(leader)]));string b=ClaimSelection(leader,"Wilderness",null,4,0);Good(Mod.Wilderness.Claim(As(leader),["confirm",ClaimPreview(leader)]));string before=JsonSerializer.Serialize(Mod.Parcels!.Snapshot());Assert.False(Mod.Boundaries!.Assemble(As(leader),[a,b]).Succeeded);Assert.Equal(before,JsonSerializer.Serialize(Mod.Parcels.Snapshot()));Assert.Equal(2,World.Api.World.Claims.All.Count);NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityConfiguredCategoriesAndDirectAssociationAffiliationUseNativeCommands()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("AssocRuleGov");var guild=await Ordinary("AssocRuleGuild");var cfg=World.Api.LoadModConfig<FactionConfig>("factionframework.json");var type=cfg.Types["town"].Copy();type.Category=FactionCategory.Association;type.DisplayName="Server Guild";type.AllowedParentTypeIds=[];type.Influence=new(){Reach=16,Founding=[]};cfg.Types["userguild"]=type;cfg.Types["province"].Influence=new(){Reach=16,Founding=[]};World.Api.StoreModConfig(cfg,"factionframework.json");Assert.True(Mod.FactionTypes!.Load());await Found(gov,"province","Custom Governor");await Found(guild,"userguild","Custom Guild");Place(gov);Commit(gov,"Custom Governor",Preview(gov,"Custom Governor","found"));Place(guild,105);Commit(guild,"Custom Guild",Preview(guild,"Custom Guild","found"));LandFees();string id=ClaimSelection(guild,"Guild Land","Custom Guild");var check=Mod.Wilderness!.Claim(As(guild),["authority"]);Good(check);Assert.Contains("Custom Governor",check.Message);Assert.False(Mod.Wilderness.Claim(As(guild),["authority","Custom Guild"]).Succeeded);Assert.False(Mod.Wilderness.Claim(As(guild),["preview"]).Succeeded);await gov.Say("/faction approveaffiliation \"Custom Guild\" \"Custom Governor\"");await guild.Say("/faction affiliate \"Custom Guild\" \"Custom Governor\"");Assert.Contains(Find("Custom Governor")!.Id,Find("Custom Guild")!.AffiliatedResidenceIds);Good(Mod.Wilderness.Claim(As(guild),["confirm",ClaimPreview(guild)]));int start=guild.Client.ChatLines().Count();await guild.Say("/parcel authority \"Guild Land\"");Assert.Contains(guild.Client.ChatLines().Skip(start),line=>line.Contains("Governor: Custom Governor"));Assert.Equal(Find("Custom Guild")!.Id,Mod.Parcels!.Find(id).OwnerId);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityNativeGrantCommandsRecheckSeparatelyDelegatedDirectRankRights()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("GrantRuleGov");var officer=await Ordinary("GrantRuleClerk");var owner=await Ordinary("GrantRuleOwner");await Found(gov,"town","Grant Government");await Found(owner,"town","Grant Foreign");await Join(gov,officer,"Grant Government");await gov.Say("/faction setrank \"Grant Government\" GrantRuleClerk officer");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Grant Government",Preview(gov,"Grant Government","found"));LandFees();string id=ClaimSelection(owner,"Delegated Approval","Grant Foreign");Assert.False(Authority.HandleEstablishment(As(officer),"Grant Government",["grant","faction","Grant Foreign","acquire","selection:"+id]).Succeeded);await gov.Say("/faction rank \"Grant Government\" permission officer IssueEstablishmentAuthorization true");Assert.False(Authority.HandleEstablishment(As(officer),"Grant Government",["neutral","true"]).Succeeded);
        async Task<string> PreviewGrant()
        {
            const string prefix = "Confirm within 60 seconds by typing: ";
            int start = officer.Client.ChatLines().Count();
            await officer.Say("/faction establishment \"Grant Government\" grant faction \"Grant Foreign\" acquire selection:" + id);
            return officer.Client.ChatLines().Skip(start).SelectMany(line => line.Split('\n'))
                .Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
        }
        string first=await PreviewGrant();await gov.Say("/faction rank \"Grant Government\" permission officer IssueEstablishmentAuthorization false");await officer.Say(first);Assert.Empty(Authority.Inspect(Admin).Authorizations);await gov.Say("/faction rank \"Grant Government\" permission officer IssueEstablishmentAuthorization true");await officer.Say(await PreviewGrant());Assert.Single(Authority.Inspect(Admin).Authorizations);Assert.False(Authority.HandleEstablishment(As(owner),"Grant Government",["grants"]).Succeeded);Assert.False(Authority.HandleEstablishment(As(officer),"Grant Government",["revoke",Authority.Inspect(Admin).Authorizations.Single().Id]).Succeeded);NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityLedgerFundedEstablishmentDoesNotInvalidateItsOwnSourceFrontier()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("LedgerRuleGov");var owner=await Ordinary("LedgerRuleOwner");await Found(gov,"town","Ledger Governor");await Found(owner,"town","Ledger Foreign");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Ledger Governor",Preview(gov,"Ledger Governor","found"));LandFees();Currencies();Good(Mod.Wilderness!.Configure(Admin,["fees","coins","3","0"]));Deposit(owner,"Ledger Foreign","game:gear-rusty","coins",10);Hold(owner,"game:gear-rusty",0);string id=ClaimSelection(owner,"Financed Land","Ledger Foreign");Policy(gov,"Ledger Governor","grant","faction","Ledger Foreign","acquire","selection:"+id);long sequence=Authority.Inspect(Admin).SourceSequence;string token=Confirmation(Mod.Wilderness.Claim(As(owner),["preview","ledger","faction:Ledger Foreign"]),"/parcel claim confirm ");Good(Mod.Wilderness.Claim(As(owner),["confirm",token]));Assert.Equal(7,Ledger("Ledger Foreign","coins"));Assert.Equal(sequence,Authority.Inspect(Admin).SourceSequence);Assert.Equal("consumed",Authority.Inspect(Admin).Authorizations.Single().State);Assert.Equal("committed",Mod.Currencies!.Journal.Transactions.Single(t=>t.Id==token).State);NoEngineErrors();
    }
}
