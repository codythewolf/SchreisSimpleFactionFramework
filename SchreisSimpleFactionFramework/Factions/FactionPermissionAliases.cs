using System;
using System.Collections.Generic;

namespace FactionFramework;

/// <summary>Command shortcuts expanded to explicit permissions when a rank is edited.</summary>
public static class FactionPermissionAliases
{
    private static readonly Dictionary<string, FactionPermission[]> Bundles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["manageApplications"] = [FactionPermission.ViewApplications, FactionPermission.ApproveApplications, FactionPermission.RejectApplications],
        ["manageAdmissionBlocks"] = [FactionPermission.BlockAdmissions, FactionPermission.UnblockAdmissions],
        ["manageMembers"] = [FactionPermission.Invite, FactionPermission.RevokeInvitations, FactionPermission.Kick],
        ["manageRankAssignments"] = [FactionPermission.Promote, FactionPermission.Demote],
        ["manageFactionDetails"] = [FactionPermission.RenameFaction, FactionPermission.EditDescription, FactionPermission.EditCharter, FactionPermission.ConfigureInvitationLifetime],
        ["manageLedger"] = [FactionPermission.LedgerView, FactionPermission.LedgerDeposit, FactionPermission.LedgerWithdraw, FactionPermission.LedgerPay, FactionPermission.ManageCoffers],
        ["manageSOI"] = [FactionPermission.FoundSoI, FactionPermission.RelocateSoI, FactionPermission.DeleteSoI, FactionPermission.DisableSoI, FactionPermission.ReactivateSoI],
        ["manageEstablishment"] = [FactionPermission.ConfigureEstablishmentPolicy, FactionPermission.IssueEstablishmentAuthorization, FactionPermission.RevokeEstablishmentAuthorization],
        ["manageTaxes"] = [FactionPermission.ConfigureParcelTaxes, FactionPermission.ViewParcelTaxBills, FactionPermission.PayParcelTaxes, FactionPermission.ViewParcelTaxReceivables, FactionPermission.IssueParcelTaxNotebooks, FactionPermission.ForgiveParcelTaxes]
    };

    public static IEnumerable<string> Names => Bundles.Keys;

    public static FactionPermission[] Resolve(string value)
    {
        if (Bundles.TryGetValue(value, out var permissions)) return (FactionPermission[])permissions.Clone();
        value = value.ToLowerInvariant() switch
        {
            "configuretaxes" => nameof(FactionPermission.ConfigureParcelTaxes),
            "viewtaxreceivables" => nameof(FactionPermission.ViewParcelTaxReceivables),
            "issuetaxnotebooks" => nameof(FactionPermission.IssueParcelTaxNotebooks),
            "forgivetaxes" => nameof(FactionPermission.ForgiveParcelTaxes),
            _ => value
        };
        if (!Enum.TryParse<FactionPermission>(value, true, out var permission) || !Enum.IsDefined(permission))
            throw new InvalidOperationException("Unknown faction permission or alias.");
        return [permission];
    }
}
