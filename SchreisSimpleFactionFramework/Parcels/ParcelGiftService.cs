using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class ParcelGiftEvidence
{
    [JsonRequired] public string OfferId { get; set; } = "";
    [JsonRequired] public string GiverUid { get; set; } = "";
    public void Validate()
    {
        if (!Guid.TryParseExact(OfferId, "N", out _) || string.IsNullOrWhiteSpace(GiverUid)) throw new InvalidOperationException("Invalid parcel gift evidence.");
    }
}

public sealed class ParcelGiftService : IDisposable
{
    public static readonly TimeSpan OfferLifetime = TimeSpan.FromMinutes(10);
    private sealed record Offer(string Id, string GiverUid, string ParcelId, string SourceSnapshot, string RecipientKind, string RecipientId,
        string RecipientAccessUid, string PolicySnapshot, ParcelTaxTransferDisclosure Taxes, DateTimeOffset Expires)
    {
        public string? TaxReviewedBy { get; set; }
        public string Alias => RecordAlias.Format(RecordAlias.Gift, Id);
    }
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly FactionService factions;
    private readonly ParcelTransferService transfers;
    private readonly Func<DateTimeOffset> now;
    private readonly Dictionary<string, Offer> offers = new();
    private readonly HashSet<string> issuedAliases = new(StringComparer.Ordinal);
    public ParcelGiftService(ICoreServerAPI api, ParcelService parcels, FactionService factions, Func<DateTimeOffset>? now = null)
    { this.api = api; this.parcels = parcels; this.factions = factions; transfers = new(parcels); this.now = now ?? (() => DateTimeOffset.UtcNow); }
    private static string Actor(Caller caller) => caller.Player?.PlayerUID ?? "server";
    private FactionRecord Faction(string reference)
    {
        var faction = factions.GetFactions().FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Unknown faction name or ID.");
        FactionAuthorization.RequireAvailable(faction);
        return faction;
    }
    private ParcelRecord Source(string reference)
    {
        var parcel = parcels.Find(reference);
        if (parcel.IsDraft || parcel.OwnerKind == "unowned") throw new InvalidOperationException("Gift offers require a registered owned parcel.");
        if (parcel.OwnerKind == "faction") Faction(parcel.OwnerId!);
        string status = parcels.ProtectionStatus(parcel.Id);
        if (status.StartsWith("blocked:", StringComparison.Ordinal)) throw new InvalidOperationException(status);
        return parcel;
    }
    private (string Kind, string Id, string Access) Recipient(string kind, string reference)
    {
        if (kind == "player")
        {
            var player = api.PlayerData.GetPlayerDataByUid(reference) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference)
                ?? throw new InvalidOperationException("Unknown player. The recipient must have joined this server before.");
            return (kind, player.PlayerUID, player.PlayerUID);
        }
        if (kind == "faction") { var faction = Faction(reference); return (kind, faction.Id, faction.LeaderUid); }
        throw new InvalidOperationException("Recipient type must be player or faction.");
    }
    private bool IsRecipient(Caller caller, Offer offer)
    {
        if (caller.Player == null) return false;
        if (offer.RecipientKind == "player") return caller.Player.PlayerUID == offer.RecipientId;
        return factions.GetFactions().Any(f => f.Id == offer.RecipientId && f.LeaderUid == caller.Player.PlayerUID);
    }
    private bool CanCancel(Caller caller, Offer offer)
    {
        if (caller.HasPrivilege(Privilege.controlserver) || Actor(caller) == offer.GiverUid) return true;
        try { var p = parcels.Find(offer.ParcelId); return caller.Player != null && parcels.ResolveOwnerAccess(p.OwnerKind, p.OwnerId) == caller.Player.PlayerUID; }
        catch { return false; }
    }
    private bool CanView(Caller caller, Offer offer) => CanCancel(caller, offer) || IsRecipient(caller, offer);
    private void Audit(string operation, Offer offer, string actor) => api.Logger.Notification($"[FactionFramework] Parcel gift {operation}: offer={offer.Id}; parcel={offer.ParcelId}; giver={offer.GiverUid}; recipient={offer.RecipientKind}/{offer.RecipientId}; actor={actor}.");
    private void Expire(DateTimeOffset utc)
    {
        foreach (var offer in offers.Values.Where(o => o.Expires <= utc).ToArray()) { offers.Remove(offer.Id); Audit("expired", offer, "server"); }
    }

    private string NewOfferId()
    {
        string id;
        // A later offer in this server session must never inherit a closed offer's alias.
        do { id = Guid.NewGuid().ToString("N"); }
        while (!issuedAliases.Add(RecordAlias.Format(RecordAlias.Gift, id)));
        return id;
    }

    private Offer Find(string reference)
    {
        string id = RecordAlias.Resolve(RecordAlias.Gift, reference, offers.Keys);
        return offers.TryGetValue(id, out var offer) ? offer : throw new InvalidOperationException("Gift offer missing, expired, cancelled or already used.");
    }
    private void Notify(string uid, string message)
    {
        try
        {
            api.Server.Players.FirstOrDefault(p => p.PlayerUID == uid && p.ConnectionState == EnumClientState.Playing)
                ?.SendMessage(GlobalConstants.GeneralChatGroup, message, EnumChatType.Notification);
        }
        catch (Exception ex) { api.Logger.Warning("[FactionFramework] Parcel gift notification unavailable: " + ex.Message); }
    }
    private bool CanReadRecipientPolicy(Caller caller, Offer offer)
    {
        if (caller.HasPrivilege(Privilege.controlserver)) return true;
        var faction = factions.GetFactions().FirstOrDefault(f => f.Id == offer.RecipientId);
        return caller.Player != null && faction != null && (faction.LeaderUid == caller.Player.PlayerUID || FactionRanks.Full(faction, caller.Player.PlayerUID));
    }
    private string Describe(Offer offer, Caller caller)
    {
        var parcel = JsonSerializer.Deserialize<ParcelRecord>(offer.SourceSnapshot)!;
        var policy = JsonSerializer.Deserialize<FactionParcelPolicy>(offer.PolicySnapshot);
        string access = offer.RecipientKind == "faction" && !CanReadRecipientPolicy(caller, offer)
            ? "recipient faction's captured default parcel policy, or owner-only fallback. Private template details are available to authorized faction members and administrators."
            : policy == null ? "owner only" : "independent copy of faction default policy '" + policy.Name + "' (ID=" + policy.Id + ")\n" + ParcelPolicies.Describe(policy.Rules, api);
        string Position(int x, int z) { var p = new BlockPos(x, 0, z, parcel.DimensionId).ToLocalPosition(api); return $"[X: {p.X}, Z: {p.Z}]"; }
        return $"Gift offer ID: {offer.Id}\nGift offer alias: {offer.Alias}\nParcel: '{parcel.Name}' (ID={parcel.Id}) | {parcel.Area} square blocks | Dimension: {parcel.DimensionId}\n"
            + $"From: {parcels.OwnerDescription(parcel)} | Offered by: {PlayerDisplayName.Resolve(api, offer.GiverUid)}\nTo: {parcels.OwnerDescription(new() { OwnerKind = offer.RecipientKind, OwnerId = offer.RecipientId })}\n"
            + string.Join("\n", parcel.Subplots.Select(s => $"{s.Id}: Start: {Position(s.MinX, s.MinZ)} End: {Position(s.MaxX, s.MaxZ)}"))
            + "\nCoordinates relative to world spawn. All existing interaction and management rules will be cleared.\nNew access: "
            + access + "\n" + parcels.DescribeTaxTransfer(offer.Taxes)
            + $"\nNo payment or refund. Acceptance revalidates these terms. Expires: {offer.Expires.UtcDateTime:u}\n"
            + "/parcel gift accept " + offer.Alias + "\n/parcel gift decline " + offer.Alias;
    }
    public FactionOperationResult Handle(Caller caller, string[] p)
    {
        string? accepted = null;
        try
        {
            Expire(now());
            if (p.Length == 0 || (p.Length == 1 && p[0] == "list"))
            {
                var visible = offers.Values.Where(o => CanView(caller, o)).OrderBy(o => o.Expires).ToArray();
                return FactionOperationResult.Success(visible.Length == 0 ? "No pending parcel gift offers." : "Pending parcel gifts:\n" + string.Join("\n", visible.Select(o =>
                    $"{o.Alias} (ID={o.Id}): '{JsonSerializer.Deserialize<ParcelRecord>(o.SourceSnapshot)!.Name}' (ID={o.ParcelId}); giver={PlayerDisplayName.Resolve(api, o.GiverUid)}; recipient={parcels.OwnerDescription(new() { OwnerKind = o.RecipientKind, OwnerId = o.RecipientId })}; expires={o.Expires.UtcDateTime:u}")) + "\nUse /parcel gift info <offerIdOrAlias> to review all terms.");
            }
            if (p.Length == 2 && p[0] is "info" or "cancel" or "decline" or "accept")
            {
                var offer = Find(p[1]);
                if (p[0] == "info")
                {
                    if (!CanView(caller, offer)) throw new InvalidOperationException("This gift offer is not available to you.");
                    if (IsRecipient(caller, offer)) offer.TaxReviewedBy = Actor(caller);
                    return FactionOperationResult.Success(Describe(offer, caller));
                }
                if (p[0] == "cancel")
                {
                    if (!CanCancel(caller, offer)) throw new InvalidOperationException("Only the giver, current owner/Leader or a server administrator can cancel this gift.");
                    offers.Remove(offer.Id); Audit("cancelled", offer, Actor(caller)); Notify(offer.RecipientAccessUid, "Parcel gift offer " + offer.Id + " was cancelled.");
                    return FactionOperationResult.Success("Parcel gift cancelled; ownership unchanged.");
                }
                if (!IsRecipient(caller, offer)) throw new InvalidOperationException("Only the named recipient player or recipient faction's current Leader can accept or decline this gift. Administrators use /parcel owner for overrides.");
                if (p[0] == "accept" && (offer.Taxes.Bills.Count > 0 || offer.Taxes.Cycles.Count > 0)
                    && offer.TaxReviewedBy != Actor(caller))
                    throw new InvalidOperationException("Review the parcel tax terms first with /parcel gift info " + offer.Alias + ".");
                offers.Remove(offer.Id); // Only authorized recipients consume an offer, including stale/failed acceptances.
                if (p[0] == "decline")
                {
                    Audit("declined", offer, Actor(caller)); Notify(offer.GiverUid, "Parcel gift offer " + offer.Id + " was declined.");
                    return FactionOperationResult.Success("Parcel gift declined; ownership unchanged.");
                }
                var source = Source(offer.ParcelId);
                if (parcels.ResolveOwnerAccess(source.OwnerKind, source.OwnerId) != offer.GiverUid || ParcelService.Fingerprint(source) != offer.SourceSnapshot)
                    throw new InvalidOperationException("Parcel or giver authority changed. Request a new gift offer.");
                var recipient = Recipient(offer.RecipientKind, offer.RecipientId);
                if (recipient.Access != offer.RecipientAccessUid || parcels.DefaultPolicyFingerprint(recipient.Kind, recipient.Id) != offer.PolicySnapshot)
                    throw new InvalidOperationException("Recipient leadership or default policy changed. Request a new gift offer.");
                var result = transfers.Execute(source.Id, offer.SourceSnapshot, recipient.Kind, recipient.Id, recipient.Access, Actor(caller), offer.Taxes.Stamp,
                    gift: new() { OfferId = offer.Id, GiverUid = offer.GiverUid });
                if (result.Succeeded)
                {
                    accepted = offer.Id;
                    Audit("accepted", offer, Actor(caller));
                    Notify(offer.GiverUid, $"Parcel gift {offer.Id} accepted. Ownership of '{source.Name}' (ID={source.Id}) transferred to {parcels.OwnerDescription(new() { OwnerKind = recipient.Kind, OwnerId = recipient.Id })}.");
                    return FactionOperationResult.Success(result.Message + "\nGift accepted: " + offer.Id + ". No payment or refund.");
                }
                Audit("failed", offer, Actor(caller)); return result;
            }
            if (p.Length != 3) throw new InvalidOperationException("Use /parcel gift <parcel> player|faction <recipient>; list; info/accept/decline/cancel <offerIdOrAlias>. Quote names containing spaces.");
            var giving = Source(parcels.ResolveReference(caller, p[0]));
            if (caller.Player == null || parcels.ResolveOwnerAccess(giving.OwnerKind, giving.OwnerId) != caller.Player.PlayerUID)
                throw new InvalidOperationException("Only the player owner or owning faction's current Leader can offer this parcel. Administrators use /parcel owner for overrides.");
            var target = Recipient(p[1], p[2]);
            if (giving.OwnerKind == target.Kind && giving.OwnerId == target.Id) throw new InvalidOperationException("The recipient already owns this parcel.");
            string policySnapshot = parcels.DefaultPolicyFingerprint(target.Kind, target.Id);
            var taxes = parcels.PreviewTaxTransfer(giving.Id, target.Kind, target.Id);
            foreach (var previous in offers.Values.Where(o => o.ParcelId == giving.Id).ToArray()) { offers.Remove(previous.Id); Audit("replaced", previous, Actor(caller)); }
            var created = new Offer(NewOfferId(), caller.Player.PlayerUID, giving.Id, ParcelService.Fingerprint(giving), target.Kind, target.Id, target.Access, policySnapshot, taxes, now().Add(OfferLifetime));
            offers.Add(created.Id, created); Audit("offered", created, Actor(caller));
            Notify(target.Access, $"Parcel gift offered: '{giving.Name}' (ID={giving.Id}), {giving.Area} square blocks. Gift offer {created.Alias} (ID={created.Id}). Use /parcel gift info {created.Alias} to review, /parcel gift accept {created.Alias} to accept, or /parcel gift decline {created.Alias} to decline. Expires in 10 minutes.");
            return FactionOperationResult.Success(Describe(created, caller) + "\nAwaiting recipient acceptance. To cancel: /parcel gift cancel " + created.Alias);
        }
        catch (Exception ex) { return accepted != null ? FactionOperationResult.Success("Gift accepted: " + accepted + ". Ownership committed; inspect diagnostics for follow-up.") : FactionOperationResult.Error("Parcel gift rejected: " + ex.Message); }
    }
    private void OnPlayerNowPlaying(IServerPlayer player)
    {
        Expire(now()); var caller = new Caller { Player = player, Type = EnumCallerType.Player };
        int count = offers.Values.Count(o => IsRecipient(caller, o));
        // PlayerNowPlaying can precede the connection state's Playing flag; address this player directly.
        if (count > 0)
            try { player.SendMessage(GlobalConstants.GeneralChatGroup, $"You have {count} pending parcel gift offer(s). Use /parcel gift list to review them.", EnumChatType.Notification); }
            catch (Exception ex) { api.Logger.Warning("[FactionFramework] Parcel gift reminder unavailable: " + ex.Message); }
    }
    internal void StartCommandSessions()
    {
        api.Event.PlayerNowPlaying += OnPlayerNowPlaying;
    }

    public void Dispose() { api.Event.PlayerNowPlaying -= OnPlayerNowPlaying; offers.Clear(); issuedAliases.Clear(); }
}
