using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelService
{
    internal ParcelRecord DraftDiscardTarget(Caller caller, string reference)
    {
        if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators may discard parcel drafts.");
        var parcel = Find(caller, reference);
        if (!parcel.IsDraft || parcel.OwnerKind != "unowned" || parcel.NativeProtectionLinked)
            throw new InvalidOperationException("Only an empty unowned draft without native protection may be discarded. Use the release commands for registered land.");
        RequireEditable(parcel.Id); // Unexpected native markers are an ambiguity, not permission to erase evidence.
        return parcel;
    }

    internal FactionOperationResult DiscardDraft(Caller caller, string id, string expected)
    {
        try
        {
            var previous = DraftDiscardTarget(caller, id);
            if (Fingerprint(previous) != expected) throw new InvalidOperationException("Draft changed after preview. Request a new preview.");
            var candidate = Copy(data);
            candidate.Parcels.RemoveAll(p => p.Id == id);
            // Financial completion markers and credits belong to the server register and are retained.
            Store(candidate); data = candidate;
            api.Logger.Notification($"[FactionFramework] Discarded empty unowned draft '{previous.Name}' ({id}); actor={caller.Player?.PlayerUID ?? "server"}; no refund.");
            return FactionOperationResult.Success($"Discarded empty draft '{previous.Name}' (ID={id}). No archived parcel or refund was created.");
        }
        catch (Exception error) { return MutationFailure("Draft discard rejected", error); }
    }
}

public sealed partial class ParcelCommands
{
    private sealed record DiscardQuote(string Token, string ParcelId, string Snapshot, DateTimeOffset Expires);
    private readonly Dictionary<string, DiscardQuote> discards = new();
    internal FactionOperationResult Discard(Caller caller, string[] p)
    {
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators may discard parcel drafts.");
            string actor = caller.Player?.PlayerUID ?? "server";
            foreach (string old in discards.Where(q => q.Value.Expires <= DateTimeOffset.UtcNow).Select(q => q.Key).ToArray()) discards.Remove(old);
            if (p.Length == 2 && p[0] == "confirm")
            {
                if (!discards.TryGetValue(actor, out var quote) || quote.Token != p[1]) throw new InvalidOperationException("Draft discard preview missing, expired or belongs to another administrator.");
                discards.Remove(actor);
                var result = parcels.DiscardDraft(caller, quote.ParcelId, quote.Snapshot);
                if (result.Succeeded)
                {
                    foreach (string key in workspaces.Where(w => w.Value.ParcelId == quote.ParcelId).Select(w => w.Key).ToArray()) workspaces.Remove(key);
                    foreach (string key in discards.Where(q => q.Value.ParcelId == quote.ParcelId).Select(q => q.Key).ToArray()) discards.Remove(key);
                }
                return result;
            }
            if (p.Length != 1) throw new InvalidOperationException("Use /parcel discard <draftNameOrId>, then /parcel discard confirm <token>. Quote names containing spaces.");
            var target = parcels.DraftDiscardTarget(caller, p[0]);
            string token = Guid.NewGuid().ToString("N");
            discards[actor] = new(token, target.Id, ParcelService.Fingerprint(target), DateTimeOffset.UtcNow.AddSeconds(60));
            return FactionOperationResult.Success($"Discard EMPTY DRAFT '{target.Name}' (ID={target.Id}). This deletes the record without an archive or refund. No land will be released.\nConfirm within 60 seconds:\n/parcel discard confirm {token}");
        }
        catch (Exception error) { return FactionOperationResult.Error("Draft discard rejected: " + error.Message); }
    }
}
