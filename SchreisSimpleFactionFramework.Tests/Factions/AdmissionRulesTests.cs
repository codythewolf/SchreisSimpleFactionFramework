using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class AdmissionRulesTests
{
    [Fact]
    public void DefaultsAndZeroKickDurationAreValidButInvalidPoliciesReject()
    {
        var policy = new FactionAdmissionPolicy(); policy.Validate();
        Assert.Equal(FactionAdmissionMode.InvitationOnly, policy.Mode);
        Assert.Equal(10080, policy.ApplicationLifetimeMinutes);
        Assert.Equal(1440, policy.KickBlockMinutes);
        policy.KickBlockMinutes = 0; policy.Validate();
        policy.ApplicationLifetimeMinutes = 0;
        Assert.Throws<InvalidOperationException>(policy.Validate);
        policy.ApplicationLifetimeMinutes = 1; policy.KickBlockMinutes = -1;
        Assert.Throws<InvalidOperationException>(policy.Validate);
        policy.KickBlockMinutes = 1; policy.Mode = (FactionAdmissionMode)99;
        Assert.Throws<InvalidOperationException>(policy.Validate);
    }
    [Fact]
    public void KickExpiryUsesUtcAndCannotShortenAnExistingRestrictionOrClearManualBlock()
    {
        var f = new FactionRecord();
        f.Admission.KickBlockMinutes = 10;
        FactionAdmissions.AddKickBlock(f, "player", "leader", 1000);
        Assert.True(FactionAdmissions.Blocked(f, "player", 1599));
        Assert.False(FactionAdmissions.Blocked(f, "player", 1600));
        f.Admission.KickBlockMinutes = 1;
        FactionAdmissions.AddKickBlock(f, "player", "leader", 1050);
        Assert.Equal(1600, Assert.Single(f.AdmissionBlocks).ExpiresAtUnixSeconds);
        f.AdmissionBlocks.Add(new() { PlayerUid = "player", Kind = "manual" });
        Assert.True(FactionAdmissions.Blocked(f, "player", 999999));
        f.Admission.KickBlockMinutes = 0;
        FactionAdmissions.AddKickBlock(f, "other", "leader", 1100);
        Assert.False(FactionAdmissions.Blocked(f, "other", 1100));
    }
    [Fact]
    public void ExpiryIsInclusiveAndPolicyChangesDoNotRewriteAnApplication()
    {
        var request = new FactionApplication { PlayerUid = "player", SubmittedAtUnixSeconds = 1000, ExpiresAtUnixSeconds = 1600 };
        Assert.True(request.Pending(1599)); Assert.False(request.Pending(1600));
        Assert.Equal("expired", request.Status(1600));
        var f = new FactionRecord { Applications = [request] };
        f.Admission.ApplicationLifetimeMinutes = 500;
        Assert.Equal(1600, request.ExpiresAtUnixSeconds);
        request.Resolve("cancelled", "leader", "Mode changed", 1500);
        Assert.Equal("cancelled", request.Status(2000));
        FactionAdmissions.Validate(f);
    }
    [Fact]
    public void CopyKeepsIndependentPoliciesApplicationsAndBlocksAndJsonRoundTrips()
    {
        var f = new FactionRecord { Applications = [new() { PlayerUid = "player", SubmittedAtUnixSeconds = 1000, ExpiresAtUnixSeconds = 1600 }],
            AdmissionBlocks = [new() { PlayerUid = "other", ActorUid = "leader", Reason = "Restricted", CreatedAtUnixSeconds = 1000 }] };
        var copy = f.Copy(); copy.Admission.Mode = FactionAdmissionMode.Open;
        copy.Applications[0].Resolve("withdrawn", "player", "Withdrawn", 1100); copy.AdmissionBlocks[0].Reason = "Changed";
        Assert.Equal(FactionAdmissionMode.InvitationOnly, f.Admission.Mode);
        Assert.Equal("pending", f.Applications[0].State); Assert.Equal("Restricted", f.AdmissionBlocks[0].Reason);
        var loaded = JsonSerializer.Deserialize<FactionRecord>(JsonSerializer.Serialize(f))!;
        FactionAdmissions.Validate(loaded);
        Assert.Equal(1600, loaded.Applications[0].ExpiresAtUnixSeconds);
        Assert.True(FactionAdmissions.Blocked(loaded, "other", 999999));
        var legacy = JsonSerializer.SerializeToNode(f)!;
        legacy.AsObject().Remove("Admission");
        Assert.Equal(1440, JsonSerializer.Deserialize<FactionRecord>(legacy.ToJsonString())!.Admission.KickBlockMinutes);
    }
    [Fact]
    public void MalformedAndDuplicateEvidenceRejects()
    {
        var f = new FactionRecord { Applications = [new() { PlayerUid = "player", SubmittedAtUnixSeconds = 1000, ExpiresAtUnixSeconds = 900 }] };
        Assert.Throws<InvalidOperationException>(() => FactionAdmissions.Validate(f));
        f.Applications[0].ExpiresAtUnixSeconds = 1600;
        f.Applications.Add(f.Applications[0].Copy());
        Assert.Throws<InvalidOperationException>(() => FactionAdmissions.Validate(f));
        f.Applications.Clear();
        f.AdmissionBlocks.Add(new() { PlayerUid = "player", Kind = "kick", ActorUid = "leader", Reason = "kick", CreatedAtUnixSeconds = 1000 });
        Assert.Throws<InvalidOperationException>(() => FactionAdmissions.Validate(f));
    }
    [Fact]
    public void NewPermissionBundlesAreExplicitAndExistingBundlesKeepTheirMembers()
    {
        Assert.Equal([FactionPermission.ViewApplications, FactionPermission.ApproveApplications, FactionPermission.RejectApplications], FactionPermissionAliases.Resolve("manageApplications"));
        Assert.Equal([FactionPermission.BlockAdmissions, FactionPermission.UnblockAdmissions], FactionPermissionAliases.Resolve("manageAdmissionBlocks"));
        Assert.Equal([FactionPermission.Invite, FactionPermission.RevokeInvitations, FactionPermission.Kick], FactionPermissionAliases.Resolve("manageMembers"));
    }
}
