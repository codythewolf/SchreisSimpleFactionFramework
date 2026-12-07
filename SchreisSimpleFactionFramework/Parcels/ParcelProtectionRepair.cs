using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class ParcelProtectionRepairEvent
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string ParcelId { get; set; } = "";
    [JsonRequired] public string ActorUid { get; set; } = "";
    [JsonRequired] public string CompletedUtc { get; set; } = "";
    [JsonRequired] public double GameTotalDays { get; set; }
    [JsonRequired] public string ParcelFingerprint { get; set; } = "";

    internal static void ValidateHistory(List<ParcelProtectionRepairEvent> events)
    {
        if (events == null) throw new InvalidOperationException("Missing parcel protection repair audit.");
        var ids = new HashSet<string>();
        foreach (var entry in events)
        {
            if (entry == null || !Guid.TryParseExact(entry.Id, "N", out _) || !ids.Add(entry.Id) || !Guid.TryParseExact(entry.ParcelId, "N", out _)
                || string.IsNullOrWhiteSpace(entry.ActorUid) || !DateTimeOffset.TryParse(entry.CompletedUtc, out _)
                || !double.IsFinite(entry.GameTotalDays) || entry.GameTotalDays < 0 || entry.ParcelFingerprint == null
                || entry.ParcelFingerprint.Length != 64 || entry.ParcelFingerprint.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidOperationException("Invalid parcel protection repair audit.");
        }
    }
}

public sealed partial class ParcelService
{
    internal sealed record ProtectionRepairTarget(ParcelRecord Stored, ParcelRecord Projected, string Basis);

    internal ProtectionRepairTarget PrepareProtectionRepair(Caller caller, string reference)
    {
        if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators may repair parcel protection.");
        RequireLoaded();
        reference = ResolveReference(caller, reference);
        var parcel = Copy(data.Parcels.FirstOrDefault(p => p.Id == reference)
            ?? data.Parcels.FirstOrDefault(p => p.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Unknown parcel name or ID."));
        if (parcel.IsDraft) throw new InvalidOperationException("An empty draft has no protection to repair.");
        if (rollbackFaults.ContainsKey(parcel.Id)) throw new RecoveryRequiredException("Resolve the parcel's previous uncertain rollback before requesting repair.");
        if (protection.Linked(parcel.Id).Count != 0) throw new InvalidOperationException("Native protection already exists. This command restores missing claims only; use /parcel sync to inspect existing claims.");
        if (parcel.OwnerKind == "faction" && OwningFaction(parcel).OwnershipTransition != null)
            throw new InvalidOperationException("Resolve the owning faction's leadership recovery before repair.");
        var projected = Copy(parcel);
        projected.NativeOwnerAccessUid = ResolveOwnerAccess(projected.OwnerKind, projected.OwnerId);
        projected.NativeInteractionAccess = ResolveInteractionAccess(projected);
        projected.NativeProtectionLinked = true;
        var trial = Copy(data); trial.Parcels[trial.Parcels.FindIndex(p => p.Id == parcel.Id)] = projected; Validate(trial);
        protection.CheckFree(protection.Project(projected));
        string basis = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        { Stored = parcel, Projected = projected, Height = api.WorldManager.MapSizeY }))));
        return new(parcel, projected, basis);
    }

    internal FactionOperationResult RestoreProtection(Caller caller, string parcelId, string basis, string repairId)
    {
        try
        {
            var target = PrepareProtectionRepair(caller, parcelId);
            if (target.Basis != basis) throw new InvalidOperationException("Parcel or effective access changed after preview. Request a new repair preview.");
            if (!Guid.TryParseExact(repairId, "N", out _) || data.ProtectionRepairs.Any(e => e.Id == repairId)) throw new InvalidOperationException("Invalid or already completed repair ID.");
            string registerBefore = JsonSerializer.Serialize(data);
            var candidate = Copy(data); candidate.Parcels[candidate.Parcels.FindIndex(p => p.Id == parcelId)] = target.Projected;
            var audit = new ParcelProtectionRepairEvent { Id = repairId, ParcelId = parcelId, ActorUid = caller.Player?.PlayerUID ?? "server",
                CompletedUtc = DateTimeOffset.UtcNow.ToString("O"), GameTotalDays = api.World.Calendar.TotalDays,
                // Audit identity without archiving parcel geometry after a later release to wilderness.
                ParcelFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(target.Projected)))) };
            candidate.ProtectionRepairs.Add(audit); Validate(candidate);
            protection.RestoreMissing(target.Projected, () =>
            {
                if (JsonSerializer.Serialize(data) != registerBefore) throw new InvalidOperationException("Parcel register changed while native protection was being restored. Request a new preview.");
                Store(candidate); data = candidate;
            });
            LogCommittedChange($"Restored missing parcel protection: repair={repairId}; parcel={parcelId}; name={target.Stored.Name}; actor={audit.ActorUid}; area={target.Stored.Area}; gameDay={audit.GameTotalDays}.");
            return FactionOperationResult.Success($"Restored native protection for '{target.Stored.Name}' (ID={parcelId}). Repair audit ID: {repairId}. No ownership transfer, boundary change or charge. Save and restart, then verify /parcel info {parcelId}.");
        }
        catch (Exception error)
        {
            if (RecoveryRequiredException.Contains(error)) rollbackFaults[parcelId] = error.Message;
            return MutationFailure("Parcel protection repair rejected", error);
        }
    }

    public IReadOnlyList<ParcelProtectionRepairEvent> ProtectionRepairHistory(Caller caller, string reference)
    {
        if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators may inspect protection repair history.");
        RequireLoaded(); reference = ResolveReference(caller, reference);
        string id = Guid.TryParseExact(reference, "N", out _) ? reference : data.Parcels.FirstOrDefault(p => p.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))?.Id
            ?? throw new InvalidOperationException("Unknown parcel. Use its stable ID to inspect a released parcel's repair audit.");
        return Copy(data.ProtectionRepairs.Where(e => e.ParcelId == id).ToList());
    }
}

public sealed class ParcelProtectionRepairService
{
    private sealed record Preview(string Token, string ParcelId, string Basis, DateTimeOffset Expires);
    private readonly PreviewStore<Preview> previews = new(q => q.Expires, q => q.Token);
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly Func<DateTimeOffset> now;
    public ParcelProtectionRepairService(ICoreServerAPI api, ParcelService parcels, Func<DateTimeOffset>? now = null)
    { this.api = api; this.parcels = parcels; this.now = now ?? (() => DateTimeOffset.UtcNow); }

    public FactionOperationResult Handle(Caller caller, string[] arguments)
    {
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators may repair parcel protection.");
            string actor = caller.Player?.PlayerUID ?? "server";
            previews.Prune(now());
            if (arguments.Length == 2 && arguments[0] == "confirm")
            {
                if (!previews.TryGetValue(actor, out var preview)) throw new InvalidOperationException("Repair preview missing or expired.");
                if (arguments[1] != preview.Token && parcels.PrepareProtectionRepair(caller, arguments[1]).Projected.Id != preview.ParcelId)
                    throw new InvalidOperationException("Confirmation must match the parcel in your repair preview.");
                previews.Remove(actor);
                return parcels.RestoreProtection(caller, preview.ParcelId, preview.Basis, preview.Token);
            }
            if (arguments.Length != 1) throw new InvalidOperationException("Use /parcel repair <parcel>, then /parcel repair confirm <parcelNameOrToken>. Quote names containing spaces.");
            previews.Remove(actor);
            var target = parcels.PrepareProtectionRepair(caller, arguments[0]); var parcel = target.Projected;
            string token = PreviewConfirmation.NewToken(); previews[actor] = new(token, parcel.Id, target.Basis, now().AddSeconds(60));
            string bounds = string.Join("\n", parcel.Subplots.Select(s =>
            {
                var start = new BlockPos(s.MinX, 0, s.MinZ, parcel.DimensionId).ToLocalPosition(api);
                var end = new BlockPos(s.MaxX, 0, s.MaxZ, parcel.DimensionId).ToLocalPosition(api);
                return $"Subplot {parcel.SubplotLabel(s)}: Start [X: {start.X}, Z: {start.Z}] End [X: {end.X}, Z: {end.Z}]";
            }));
            return FactionOperationResult.Success($"Restore MISSING native protection for '{parcel.Name}' (ID={parcel.Id})\nOwner: {parcels.OwnerDescription(parcel)} | Area: {parcel.Area} square blocks | Subplots: {parcel.Subplots.Count}\n"
                + $"Full world height: Y 0 through {api.WorldManager.MapSizeY - 1}. Coordinates relative to world spawn.\n{bounds}\n"
                + (parcel.OwnerKind == "unowned" ? "Access: public traversal only." : $"Access: current owner and {parcel.NativeInteractionAccess.Count} resolved rule grants.")
                + "\nExisting overlapping claims will not be replaced. Parcel identity, boundaries, ownership history and copied policies are retained. No charge or refund."
                + $"\nConfirm within 60 seconds by typing: /parcel repair confirm {FactionCommandArguments.Quote(parcel.Name)}"
                + "\nFull-token confirmation:\n/parcel repair confirm " + token);
        }
        catch (Exception error) { return RecoveryRequiredException.Contains(error) ? FactionOperationResult.RecoveryRequired(error.Message) : FactionOperationResult.Error("Parcel protection repair rejected: " + error.Message); }
    }
    public void Forget(string actor) => previews.Remove(actor);
    public void Clear() => previews.Clear();
}
