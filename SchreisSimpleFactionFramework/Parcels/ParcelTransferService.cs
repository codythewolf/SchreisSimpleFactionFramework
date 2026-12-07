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
    private const string ConfirmationCommand = "/parcel owner confirm ";
    private sealed record Preview(string Token, string ParcelId, string ParcelName, string Snapshot, string Kind,
        string? OwnerId, string? OwnerName, string? AccessUid, string DefaultPolicySnapshot, string TaxStamp, DateTimeOffset Expires);
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly ParcelTransferService transfers;
    private readonly PreviewStore<Preview> previews = new(q => q.Expires);
    private readonly Func<DateTimeOffset> now;
    public ParcelAdministratorTransferService(ICoreServerAPI api, ParcelService parcels, FactionService factions,
        Func<DateTimeOffset>? now = null)
    {
        this.api = api; this.parcels = parcels; this.factions = factions;
        transfers = new ParcelTransferService(parcels); this.now = now ?? (() => DateTimeOffset.UtcNow);
    }
    private (string Id, string Name)? FindRecipient(string kind, string reference)
    {
        if (kind == "player")
        {
            var player = api.PlayerData.GetPlayerDataByUid(reference) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference);
            return player == null ? null : (player.PlayerUID,
                string.IsNullOrWhiteSpace(player.LastKnownPlayername) ? player.PlayerUID : player.LastKnownPlayername);
        }

        var records = factions.GetFactions();
        var faction = records.FirstOrDefault(f => f.Id == reference)
            ?? records.FirstOrDefault(f => f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase));
        if (faction == null) return null;
        FactionAuthorization.RequireAvailable(faction);
        return (faction.Id, faction.Name);
    }

    private FactionOperationResult Confirm(string actor, string[] values)
    {
        if (!previews.TryGetValue(actor, out var preview))
            throw new InvalidOperationException("Confirmation is missing or expired. Request a new preview.");
        bool matches = values.Length == 2
            ? string.Equals(values[1], preview.Token, StringComparison.Ordinal)
            : string.Equals(values[1], preview.ParcelName, StringComparison.OrdinalIgnoreCase) && values[2] == preview.Kind
                && (values.Length == 3 || string.Equals(values[3], preview.OwnerName, StringComparison.OrdinalIgnoreCase));
        if (!matches) throw new InvalidOperationException("The parcel and destination or full token must match your current preview.");

        previews.Remove(actor);
        var parcel = parcels.ReadParcel(preview.ParcelName);
        if (parcel == null || parcel.Id != preview.ParcelId || parcel.Name != preview.ParcelName)
            throw new InvalidOperationException("Parcel identity changed. Request a new preview.");
        if (preview.OwnerName != null)
        {
            var recipient = FindRecipient(preview.Kind, preview.OwnerName);
            if (recipient?.Id != preview.OwnerId || recipient?.Name != preview.OwnerName)
                throw new InvalidOperationException("Recipient identity changed. Request a new preview.");
        }
        if (parcels.DefaultPolicyFingerprint(preview.Kind, preview.OwnerId) != preview.DefaultPolicySnapshot)
            throw new InvalidOperationException("Recipient default policy changed. Request a new preview.");
        return transfers.Execute(preview.ParcelId, preview.Snapshot, preview.Kind, preview.OwnerId, preview.AccessUid, actor,
            preview.TaxStamp, administratorToken: preview.Token);
    }

    public FactionOperationResult Handle(Caller caller, string[] values)
    {
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
            string actor = caller.Player?.PlayerUID ?? "server";
            var utc = now();
            previews.Prune(utc);
            if (values is ["confirm", _] or ["confirm", _, "unowned"] or ["confirm", _, "player" or "faction", _])
                return Confirm(actor, values);
            if (values is not ([_, "unowned"] or [_, "player" or "faction", _]))
                throw new InvalidOperationException("Use /parcel owner <parcel> player <playerNameOrUid>, faction <factionNameOrId>, or unowned, then follow the printed confirmation. Quote names containing spaces.");
            var parcel = parcels.Find(caller, values[0]);
            if (parcel.IsDraft) throw new InvalidOperationException("Confirm parcel boundaries before assigning ownership.");
            if (parcels.ProtectionStatus(parcel.Id).StartsWith("blocked:", StringComparison.Ordinal))
                throw new InvalidOperationException("Resolve blocked native protection before assignment.");
            string kind = values[1];
            (string Id, string Name)? recipient = kind == "unowned" ? null : FindRecipient(kind, values[2])
                ?? throw new InvalidOperationException(kind == "player" ? "Unknown player name or UID." : "Unknown faction name or ID.");
            string? ownerId = recipient?.Id;
            string? ownerName = recipient?.Name;
            ParcelWorldData.ValidateOwner(kind, ownerId);
            if (parcel.OwnerKind == kind && parcel.OwnerId == ownerId) throw new InvalidOperationException("The parcel already has this owner.");
            var taxes = parcels.PreviewTaxTransfer(parcel.Id, kind, ownerId);
            string token = PreviewConfirmation.NewToken();
            previews[actor] = new(token, parcel.Id, parcel.Name, ParcelService.Fingerprint(parcel), kind, ownerId, ownerName,
                parcels.ResolveOwnerAccess(kind, ownerId), parcels.DefaultPolicyFingerprint(kind, ownerId), taxes.Stamp, utc.AddSeconds(60));
            string destination = ownerName == null ? kind : $"{kind} {FactionCommandArguments.Quote(ownerName)}";
            string target = ownerName == null ? kind : $"{kind}: {ownerName} (ID={ownerId})";
            return FactionOperationResult.Success($"Ownership preview for '{parcel.Name}' (ID={parcel.Id})\n"
                + $"From: {parcels.OwnerDescription(parcel)}\nTo: {target}\n"
                + "All existing interaction and management assignments will be cleared. "
                + (kind == "unowned" ? "Public traversal only." : "New access: " + (parcels.DefaultPolicy(kind, ownerId)?.Name is string policyName ? "copied faction default policy \"" + policyName + "\"." : "owner only, including traversal-enabled doors."))
                + "\n" + parcels.DescribeTaxTransfer(taxes, clear: kind == "unowned")
                + $"\nConfirm within 60 seconds by typing: {ConfirmationCommand}{FactionCommandArguments.Quote(parcel.Name)} {destination}"
                + "\nFull-token confirmation:\n" + ConfirmationCommand + token);
        }
        catch (Exception ex) { return FactionOperationResult.Error("Parcel ownership assignment rejected: " + ex.Message); }
    }
    public void Forget(string actorUid)
    {
        previews.Remove(actorUid);
    }
}
