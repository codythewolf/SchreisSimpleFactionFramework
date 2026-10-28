using System;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

// Reference metadata, never evidence of the holder's ownership or authority.
public sealed class ParcelDocumentReference
{
    [JsonRequired] public int Version { get; set; } = 1;
    [JsonRequired] public string DocumentId { get; set; } = "";
    [JsonRequired] public string WorldId { get; set; } = "";
    [JsonRequired] public string ParcelId { get; set; } = "";
    [JsonRequired] public string Snapshot { get; set; } = "";
    [JsonRequired] public string ParcelName { get; set; } = "";
    [JsonRequired] public string OwnerKind { get; set; } = "";
    public string? OwnerId { get; set; }
    [JsonRequired] public string IssuerUid { get; set; } = "";
    [JsonRequired] public double IssuedGameDay { get; set; }

    public void Validate()
    {
        if (Version != 1 || !Guid.TryParseExact(DocumentId, "N", out _) || !Guid.TryParseExact(ParcelId, "N", out _)
            || !Digest(WorldId) || !Digest(Snapshot) || ParcelName == null || ParcelWorldData.ValidateName(ParcelName) != ParcelName
            || string.IsNullOrWhiteSpace(IssuerUid) || !double.IsFinite(IssuedGameDay) || IssuedGameDay < 0)
            throw new InvalidOperationException("Invalid or unsupported parcel document reference.");
        ParcelWorldData.ValidateOwner(OwnerKind, OwnerId);
    }
    private static bool Digest(string value) => value != null && value.Length == 64 && value.All(Uri.IsHexDigit);
}

public sealed class ParcelDocumentService
{
    public const string AttributeKey = "schreissimplefactions:parceldocument";
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly CurrencyJournal recovery;
    public ParcelDocumentService(ICoreServerAPI api, ParcelService parcels, CurrencyJournal recovery)
    { this.api = api; this.parcels = parcels; this.recovery = recovery; parcels.HeldParcelReference = caller => Resolve(caller, "@held"); }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private string WorldId()
    {
        string id = api.WorldManager.SaveGame.SavegameIdentifier;
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("World identity is unavailable.");
        return Hash(id);
    }
    public static string Snapshot(ParcelRecord parcel) => Hash(JsonSerializer.Serialize(new
    {
        parcel.Id, parcel.Name, parcel.DimensionId, parcel.CreatedGameTotalDays, parcel.OwnerKind, parcel.OwnerId,
        parcel.OwnershipHistory, Subplots = parcel.Subplots.OrderBy(s => s.Id),
        parcel.BoundaryHistory, parcel.SubdivisionHistory, parcel.AssemblyHistory
    }));
    private ParcelDocumentReference Read(IPlayer player)
    {
        var stack = player.InventoryManager.ActiveHotbarSlot?.Itemstack;
        if (stack?.Item?.Code.ToString() != "game:paper-parchment") throw new InvalidOperationException("Select a parcel document in your hotbar.");
        string? json = stack.Attributes.GetString(AttributeKey);
        if (string.IsNullOrEmpty(json) || json.Length > 4096) throw new InvalidOperationException("The held parchment has no valid parcel reference.");
        var reference = JsonSerializer.Deserialize<ParcelDocumentReference>(json) ?? throw new InvalidOperationException("Missing parcel reference.");
        reference.Validate();
        if (reference.WorldId != WorldId()) throw new InvalidOperationException("This parcel document belongs to another world.");
        return reference;
    }
    public string Resolve(Caller caller, string reference)
    {
        if (reference != "@held") return reference;
        var document = Read(caller.Player ?? throw new InvalidOperationException("Held-document lookup requires a player."));
        // An outdated reference can still identify a surviving parcel. Current authorization always applies.
        return parcels.Find(document.ParcelId).Id;
    }
    public FactionOperationResult Inspect(Caller caller)
    {
        try
        {
            var reference = Read(caller.Player ?? throw new InvalidOperationException("Document inspection requires a player."));
            var current = parcels.Snapshot().Parcels.SingleOrDefault(p => p.Id == reference.ParcelId);
            string state = current == null ? "parcel no longer registered" : Snapshot(current) == reference.Snapshot ? "current reference" : "outdated reference";
            string live = current == null ? "No current parcel exists for this ID." : $"Current parcel: {current.Name} | Owner: {parcels.OwnerDescription(current)} | Area: {current.Area} square blocks\nInspect the live record with /parcel info @held.";
            return FactionOperationResult.Success($"Parcel document {reference.DocumentId}\nStatus: {state}\nParcel ID: {reference.ParcelId}\nIssued for: {reference.ParcelName} | Recorded owner: {reference.OwnerKind}/{reference.OwnerId ?? "none"}\nIssued: in-game day {reference.IssuedGameDay:0.###} | Issuer: {reference.IssuerUid}\n{live}\nPossession grants no ownership or permissions.");
        }
        catch (Exception ex) { return FactionOperationResult.Error("Document inspection unavailable: " + ex.Message); }
    }
    public FactionOperationResult Issue(Caller caller, string reference)
    {
        CurrencyInventoryPlan? plan = null;
        bool applied = false;
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Issuing a physical copy requires a player inventory.");
            recovery.EnsureReady(player);
            var parcel = parcels.DocumentParcel(caller, Resolve(caller, reference));
            var item = api.World.GetItem(new AssetLocation("game:paper-parchment")) ?? throw new InvalidOperationException("The parchment item is unavailable.");
            var document = new ParcelDocumentReference { DocumentId = Guid.NewGuid().ToString("N"), WorldId = WorldId(), ParcelId = parcel.Id,
                Snapshot = Snapshot(parcel), ParcelName = parcel.Name, OwnerKind = parcel.OwnerKind, OwnerId = parcel.OwnerId,
                IssuerUid = player.PlayerUID, IssuedGameDay = api.World.Calendar.TotalDays };
            document.Validate();
            string Safe(string text) => SecurityElement.Escape(text) ?? "";
            string title = "Parcel record: " + parcel.Name;
            string text = $"Parcel: {parcel.Name}\nParcel ID: {parcel.Id}\nDocument ID: {document.DocumentId}\nOwner at issue: {parcels.OwnerDescription(parcel)}\nDimension: {parcel.DimensionId}\nArea: {parcel.Area} square blocks | Subplots: {parcel.Subplots.Count}\nCreated: in-game day {parcel.CreatedGameTotalDays:0.###}\nIssued: in-game day {document.IssuedGameDay:0.###}\nCoordinates relative to world spawn at issue:\n";
            foreach (var subplot in parcel.Subplots)
            {
                var start = new BlockPos(subplot.MinX, 0, subplot.MinZ, parcel.DimensionId).ToLocalPosition(api);
                var end = new BlockPos(subplot.MaxX, 0, subplot.MaxZ, parcel.DimensionId).ToLocalPosition(api);
                text += $"{subplot.Id}: Start [X: {start.X}, Z: {start.Z}] End [X: {end.X}, Z: {end.Z}] | {subplot.Area} square blocks\n";
            }
            text += "This is a reference copy. Possession grants no ownership or permissions.\nSelect this document and run /parcel document inspect for its current status.";
            text = Safe(text);
            if (text.Length > 80000) throw new InvalidOperationException("Document exceeds the parchment writing limit.");
            var stack = new ItemStack(item, 1);
            string safeTitle = Safe(title);
            stack.Attributes.SetString("title", safeTitle.Length <= 80 ? safeTitle : "Parcel record");
            stack.Attributes.SetString("text", text);
            stack.Attributes.SetString("signedby", player.PlayerName);
            stack.Attributes.SetString("signedbyuid", player.PlayerUID);
            stack.Attributes.SetString(AttributeKey, JsonSerializer.Serialize(document));
            plan = new CurrencyInventoryPlan(api.World); plan.Include(player);
            try { plan.Insert(player, stack, 1); }
            catch (InvalidOperationException) { throw new InvalidOperationException("Make room in your carried inventory for the parcel document, then retry."); }
            plan.ValidateUnchanged(); applied = true; plan.Apply(); plan.Notify(api);
            api.Logger.Notification($"[FactionFramework] Parcel document issued: document={document.DocumentId}; parcel={parcel.Id}; actor={player.PlayerUID}; game day={document.IssuedGameDay}.");
            return FactionOperationResult.Success($"Parcel document issued for '{parcel.Name}' (ID={parcel.Id}). Copy ID: {document.DocumentId}. Select the parchment and use /parcel document inspect. Possession grants no permissions.");
        }
        catch (Exception ex)
        {
            if (applied)
            {
                try { plan!.Restore(); plan.Notify(api); }
                catch (Exception rollback)
                {
                    plan!.Notify(api);
                    return recovery.RecordInventoryReview(caller.Player!, plan,
                        new OperationRollbackException("Document inventory restoration requires administrator review.", ex, rollback).ToString());
                }
            }
            return FactionOperationResult.Error("Document issuance rejected: " + ex.Message);
        }
    }
    public void RegisterCommands()
    {
        var root = api.ChatCommands.First(c => c.Key == "parcel").Value;
        root.BeginSubCommand("document").WithDescription("Issue a parcel reference copy or inspect a held copy.")
            .WithArgs(new FactionQuotedOptionsParser("issue parcel / inspect"))
            .HandleWith(a =>
            {
                var p = (string[])a[0];
                var result = p.Length == 1 && p[0] == "inspect" ? Inspect(a.Caller)
                    : p.Length == 2 && p[0] == "issue" ? Issue(a.Caller, p[1])
                    : FactionOperationResult.Error("Use /parcel document issue <parcelNameOrId|@held> or /parcel document inspect.");
                return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
            }).EndSubCommand();
    }
}

public sealed partial class ParcelService
{
    internal ParcelRecord DocumentParcel(Caller caller, string reference)
    {
        var parcel = Find(caller, reference);
        if (parcel.IsDraft) throw new InvalidOperationException("Confirm parcel boundaries before issuing a document.");
        RequireManagement(caller, parcel, ParcelManagementPermission.IssueDocuments);
        return parcel;
    }
}
