using System;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class FactionService
{
    internal FactionOperationResult SetEstablishmentPolicy(Caller caller, string id, FactionEstablishmentPolicy policy, long expected)
    {
        try
        {
            var candidate = InfluenceSnapshot(); var faction = candidate.Factions.Single(f => f.Id == id);
            FactionAuthorization.RequirePermission(faction, caller, FactionPermission.ConfigureEstablishmentPolicy);
            if (faction.EstablishmentPolicy.ChangeSequence != expected) throw new InvalidOperationException("Establishment policy changed; request a fresh preview.");
            policy.Validate(); faction.EstablishmentPolicy = policy.Copy(); faction.EstablishmentPolicy.ChangeSequence = checked(expected + 1);
            var oldActor = auditActor; string oldAction = auditAction;
            try
            {
                auditActor = caller.Player; auditAction = "establishment policy";
                return SaveAndActivate(candidate);
            }
            finally { auditActor = oldActor; auditAction = oldAction; }
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message); }
    }
}
