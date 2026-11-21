using FactionFramework;
using Xunit;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class FactionAuthorizationTests
{
    public static TheoryData<string, FactionPermission[]> Bundles => new()
    {
        { "manageMembers", [FactionPermission.Invite, FactionPermission.RevokeInvitations, FactionPermission.Kick] },
        { "manageRankAssignments", [FactionPermission.Promote, FactionPermission.Demote] },
        { "manageFactionDetails", [FactionPermission.RenameFaction, FactionPermission.EditDescription, FactionPermission.EditCharter, FactionPermission.ConfigureInvitationLifetime] },
        { "manageLedger", [FactionPermission.LedgerView, FactionPermission.LedgerDeposit, FactionPermission.LedgerWithdraw, FactionPermission.LedgerPay, FactionPermission.ManageCoffers] },
        { "manageSOI", [FactionPermission.FoundSoI, FactionPermission.RelocateSoI, FactionPermission.DeleteSoI, FactionPermission.DisableSoI, FactionPermission.ReactivateSoI] },
        { "manageEstablishment", [FactionPermission.ConfigureEstablishmentPolicy, FactionPermission.IssueEstablishmentAuthorization, FactionPermission.RevokeEstablishmentAuthorization] },
        { "manageTaxes", [FactionPermission.ConfigureParcelTaxes, FactionPermission.ViewParcelTaxBills, FactionPermission.PayParcelTaxes, FactionPermission.ViewParcelTaxReceivables, FactionPermission.IssueParcelTaxNotebooks, FactionPermission.ForgiveParcelTaxes] }
    };

    [Theory, MemberData(nameof(Bundles))]
    public void AliasesExpandExactlyAndReturnIndependentArrays(string alias, FactionPermission[] expected)
    {
        Assert.Equal(expected, FactionPermissionAliases.Resolve(alias.ToUpperInvariant()));
        var result = FactionPermissionAliases.Resolve(alias);
        Assert.DoesNotContain(FactionPermission.ReadAudit, result);
        result[0] = FactionPermission.ReadAudit;
        Assert.Equal(expected, FactionPermissionAliases.Resolve(alias));
        Assert.Equal(expected, InfluencePermissions.Resolve(alias));
    }

    [Fact]
    public void IndividualPermissionNamesAndTaxShortcutsRemainSupported()
    {
        foreach (var permission in Enum.GetValues<FactionPermission>())
            Assert.Equal([permission], FactionPermissionAliases.Resolve(permission.ToString()));
        Assert.Equal([FactionPermission.ConfigureParcelTaxes], FactionPermissionAliases.Resolve("configureTaxes"));
        Assert.Equal([FactionPermission.ViewParcelTaxReceivables], FactionPermissionAliases.Resolve("viewTaxReceivables"));
        Assert.Equal([FactionPermission.IssueParcelTaxNotebooks], FactionPermissionAliases.Resolve("issueTaxNotebooks"));
        Assert.Equal([FactionPermission.ForgiveParcelTaxes], FactionPermissionAliases.Resolve("forgiveTaxes"));
        Assert.Throws<InvalidOperationException>(() => FactionPermissionAliases.Resolve("manageEverything"));
        Assert.Throws<InvalidOperationException>(() => FactionPermissionAliases.Resolve("999"));
    }

    [Theory]
    [InlineData("removal")]
    [InlineData("ownership")]
    [InlineData("membership")]
    public void RecoveryBlocksOrdinaryWritesWithoutRemovingInspectionRights(string state)
    {
        var faction = new FactionRecord { LeaderUid = "leader", MemberUids = ["leader", "officer"] };
        faction.RankData = FactionRankData.Create(faction, true);
        faction.RankData.MemberRankIds["officer"] = "officer";
        if (state == "removal") faction.RemovalPending = true;
        if (state == "ownership") faction.OwnershipTransition = new();
        if (state == "membership") faction.MembershipRecovery = new();
        Assert.Throws<InvalidOperationException>(() => FactionAuthorization.RequireAvailable(faction));
        var admin = new Caller { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
        FactionAuthorization.RequirePermission(faction, admin, FactionPermission.ReadAudit, changing: false);
        Assert.Throws<InvalidOperationException>(() => FactionAuthorization.RequirePermission(faction, admin, FactionPermission.EditDescription));
        Assert.True(FactionAuthorization.Has(faction, "officer", false, FactionPermission.Invite));
        Assert.True(FactionAuthorization.Has(faction, "admin", true, FactionPermission.ReadAudit));
        Assert.False(FactionAuthorization.Has(faction, "outsider", false, FactionPermission.Invite));
    }
}
