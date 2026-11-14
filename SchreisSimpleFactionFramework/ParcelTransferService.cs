using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

// Shared transfer executor. Individual transfer cases supply their own authorization and recipient validation.
public sealed class ParcelTransferService
{
    private readonly ParcelService parcels;
    public ParcelTransferService(ParcelService parcels) => this.parcels = parcels;
    internal FactionOperationResult Execute(string id, string snapshot, string kind, string? ownerId, string? accessUid, string actorUid,
        string taxStamp, string? purchaseTransactionId = null, ParcelGiftEvidence? gift = null, CurrencyCredit? saleCredit = null,
        string? administratorToken = null)
        => parcels.TransferOwnership(id, snapshot, kind, ownerId, accessUid, actorUid, taxStamp, purchaseTransactionId, gift, saleCredit, administratorToken);
    internal FactionOperationResult Found(string id, string name, int dimension, System.Collections.Generic.IReadOnlyList<ParcelSubplot> plots,
        string kind, string ownerId, string accessUid, string actorUid, string transactionId)
        => parcels.RegisterWilderness(id, name, dimension, plots, kind, ownerId, accessUid, actorUid, transactionId);
}

public sealed class ParcelAdministratorTransferService
{
    private sealed record Preview(string ActorUid, string ParcelId, string Snapshot, string Kind, string? OwnerId,
        string? AccessUid, string DefaultPolicySnapshot, string TaxStamp, DateTimeOffset Expires);
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly ParcelTransferService transfers;
    private readonly Dictionary<string, Preview> previews = new();
    private readonly Func<DateTimeOffset> now;
    public ParcelAdministratorTransferService(ICoreServerAPI api, ParcelService parcels, FactionService factions,
        Func<DateTimeOffset>? now = null)
    {
        this.api = api; this.parcels = parcels; this.factions = factions;
        transfers = new ParcelTransferService(parcels); this.now = now ?? (() => DateTimeOffset.UtcNow);
    }
    private void ValidateRecipient(string kind, string? id)
    {
        ParcelWorldData.ValidateOwner(kind, id);
        if (kind == "player" && api.PlayerData.GetPlayerDataByUid(id!) == null)
            throw new InvalidOperationException("Unknown player. The recipient must have joined this server before.");
        if (kind == "faction")
        {
            var faction = factions.GetFactions().SingleOrDefault(f => f.Id == id)
                ?? throw new InvalidOperationException("Unknown faction.");
            if (faction.RemovalPending || faction.OwnershipTransition != null)
                throw new InvalidOperationException("Resolve faction dissolution or leadership recovery before assignment.");
        }
    }
    public FactionOperationResult Handle(Caller caller, string[] values)
    {
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
            string actor = caller.Player?.PlayerUID ?? "server";
            foreach (string expired in previews.Where(p => p.Value.Expires <= now()).Select(p => p.Key).ToArray()) previews.Remove(expired);
            if (values.Length == 2 && values[0] == "confirm")
            {
                if (!previews.TryGetValue(values[1], out var preview) || preview.ActorUid != actor)
                    throw new InvalidOperationException("Confirmation is missing, expired or belongs to another administrator. Request a new preview.");
                previews.Remove(values[1]); // Single use, including rejected or failed commits.
                ValidateRecipient(preview.Kind, preview.OwnerId);
                if (parcels.DefaultPolicyFingerprint(preview.Kind, preview.OwnerId) != preview.DefaultPolicySnapshot)
                    throw new InvalidOperationException("Recipient default policy changed. Request a new preview.");
                return transfers.Execute(preview.ParcelId, preview.Snapshot, preview.Kind, preview.OwnerId, preview.AccessUid, actor,
                    preview.TaxStamp, administratorToken: values[1]);
            }
            if (values.Length is < 2 or > 3 || (values[1] == "unowned" ? values.Length != 2 : values.Length != 3))
                throw new InvalidOperationException("Use /parcel owner <parcel> player <playerNameOrUid>, faction <factionNameOrId>, or unowned. Quote names containing spaces.");
            var parcel = parcels.Find(caller, values[0]);
            if (parcel.IsDraft) throw new InvalidOperationException("Confirm parcel boundaries before assigning ownership.");
            if (parcels.ProtectionStatus(parcel.Id).StartsWith("blocked:", StringComparison.Ordinal))
                throw new InvalidOperationException("Resolve blocked native protection before assignment.");
            string kind = values[1]; string? ownerId = null;
            if (kind == "player")
            {
                var player = api.PlayerData.GetPlayerDataByUid(values[2]) ?? api.PlayerData.GetPlayerDataByLastKnownName(values[2]);
                ownerId = player?.PlayerUID ?? throw new InvalidOperationException("Unknown player name or UID.");
            }
            else if (kind == "faction")
                ownerId = factions.GetFactions().FirstOrDefault(f => f.Id == values[2])?.Id
                    ?? factions.GetFactions().FirstOrDefault(f => f.Name.Equals(values[2], StringComparison.OrdinalIgnoreCase))?.Id
                    ?? throw new InvalidOperationException("Unknown faction name or ID.");
            ValidateRecipient(kind, ownerId);
            if (parcel.OwnerKind == kind && parcel.OwnerId == ownerId) throw new InvalidOperationException("The parcel already has this owner.");
            var taxes = parcels.PreviewTaxTransfer(parcel.Id, kind, ownerId);
            string token = Guid.NewGuid().ToString("N");
            // One outstanding preview per administrator, bounded by expiry and replaced on every new preview.
            foreach (string old in previews.Where(p => p.Value.ActorUid == actor).Select(p => p.Key).ToArray()) previews.Remove(old);
            previews[token] = new(actor, parcel.Id, ParcelService.Fingerprint(parcel), kind, ownerId,
                parcels.ResolveOwnerAccess(kind, ownerId), parcels.DefaultPolicyFingerprint(kind, ownerId), taxes.Stamp, now().AddSeconds(60));
            var target = new ParcelRecord { OwnerKind = kind, OwnerId = ownerId };
            return FactionOperationResult.Success($"Ownership preview for '{parcel.Name}' (ID={parcel.Id})\n"
                + $"From: {parcels.OwnerDescription(parcel)}\nTo: {parcels.OwnerDescription(target)}\n"
                + "All existing interaction and management assignments will be cleared. "
                + (kind == "unowned" ? "Public traversal only." : "New access: " + (parcels.DefaultPolicy(kind, ownerId)?.Name is string policyName ? "copied faction default policy \"" + policyName + "\"." : "owner only, including traversal-enabled doors."))
                + "\n" + parcels.DescribeTaxTransfer(taxes, clear: kind == "unowned")
                + "\nConfirm within 60 seconds:\n/parcel owner confirm " + token);
        }
        catch (Exception ex) { return FactionOperationResult.Error("Parcel ownership assignment rejected: " + ex.Message); }
    }
    public void Forget(string actorUid)
    {
        foreach (string key in previews.Where(p => p.Value.ActorUid == actorUid).Select(p => p.Key).ToArray()) previews.Remove(key);
    }
}
