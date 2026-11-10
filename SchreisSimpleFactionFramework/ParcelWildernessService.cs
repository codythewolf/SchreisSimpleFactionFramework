using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class ParcelWildernessService : IDisposable
{
    public const string ConfigName = "factionframework-wilderness.json";
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly CurrencyService currency;
    private readonly ParcelPurchaseService purchases;
    private readonly ParcelTransferService transfers;
    private readonly Func<DateTimeOffset> now;
    private readonly ParcelFeePolicyService fees;
    private sealed class Temporary
    {
        public string Id = Guid.NewGuid().ToString("N");
        public BlockPos Start = null!;
        public BlockPos? End;
        public ParcelSubplot Bounds()
        {
            if (End == null) throw new InvalidOperationException("Set the end corner with /parcel claim end.");
            if (Start.dimension != End.dimension) throw new InvalidOperationException("Both corners must use the same dimension.");
            var bounds = ParcelSubplot.Between(Start.X, Start.Z, End.X, End.Z); bounds.Id = Id; return bounds;
        }
    }
    private sealed record Quote(string Token, string Selection, string Config, string Catalogue, string Policy, string LeaderUid, DateTimeOffset Expires, string? Source, string? AuthorityStamp = null, string? AuthorizationId = null);
    private sealed class Selection
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "";
        public int Dimension;
        public string Kind = "player", OwnerId = "";
        public List<ParcelSubplot> Plots = new();
        public Temporary? Temporary;
        public Quote? Quote;
        public TerritoryChoice AuthorityChoice = new();
        public long Area => Plots.Aggregate(0L, (sum, p) => checked(sum + p.Area));
    }
    private readonly Dictionary<string, Selection> selections = new();
    public ParcelWildernessService(ICoreServerAPI api, ParcelService parcels, CurrencyService currency, ParcelPurchaseService purchases, Func<DateTimeOffset>? now = null, string configFileName = ConfigName, string featureLabel = "Wilderness acquisition", string settingsCommand = "wilderness")
    { this.api = api; this.parcels = parcels; this.currency = currency; this.purchases = purchases; transfers = new(parcels); this.now = now ?? (() => DateTimeOffset.UtcNow); fees = new(api, parcels, currency, configFileName, featureLabel, settingsCommand); }
    public string Fingerprint => fees.Fingerprint;
    public bool IsLoaded => fees.IsLoaded;
    public string? LoadError => fees.LoadError;
    public ParcelWildernessConfig Snapshot() => fees.Snapshot();
    public FactionOperationResult Load() => fees.Load();
    public bool IsCurrencyReferenced(string tag) => fees.IsCurrencyReferenced(tag);
    internal string Description() => fees.Description();
    public FactionOperationResult Configure(Caller caller, string[] p) => fees.Configure(caller, p);
    private static string Basis(Selection s) => JsonSerializer.Serialize(new { s.Id, s.Name, s.Dimension, s.Kind, s.OwnerId, s.Plots });
    private string Position(BlockPos pos) { var local = pos.ToLocalPosition(api); return $"[X: {local.X}, Z: {local.Z}]"; }
    private string Bounds(ParcelSubplot s) => $"Start: {Position(new BlockPos(s.MinX, 0, s.MinZ, 0))} End: {Position(new BlockPos(s.MaxX, 0, s.MaxZ, 0))}";
    private void Validate(Selection s, IReadOnlyList<ParcelSubplot> plots) => parcels.ValidateSelection(s.Dimension, plots);
    private (CurrencyInventoryPlan Plan, CurrencyCost? Cost, CurrencySelection? Payment) Prepare(IPlayer player, Selection s, bool ledger = false)
    {
        fees.Available(); if (s.Temporary != null) throw new InvalidOperationException("Add or discard the temporary subplot before previewing or confirming.");
        Validate(s, s.Plots); parcels.WildernessName(s.Name);
        return fees.PrepareFees(player, s.Area, ledger);
    }
    private static TerritoryLandSelection Territory(Selection s) => new() { Id = s.Id, Dimension = s.Dimension, OwnerKind = s.Kind, OwnerId = s.OwnerId, Plots = s.Plots.Select(p => new ParcelSubplot { Id = p.Id, MinX = p.MinX, MinZ = p.MinZ, MaxX = p.MaxX, MaxZ = p.MaxZ }).ToList(), Choice = s.AuthorityChoice };
    internal TerritoryLandSelection? ReadTerritorySelection(Caller caller, string reference)
    {
        Selection? s = reference == "@selection" ? selections.GetValueOrDefault(caller.Player?.PlayerUID ?? "") : reference.StartsWith("selection:", StringComparison.Ordinal) ? selections.Values.FirstOrDefault(v => v.Id == reference[10..]) : null;
        if (s == null) return null;
        if (s.Temporary != null || s.Plots.Count == 0) throw new InvalidOperationException("Complete and add selected corners before referencing this proposal.");
        return Territory(s);
    }
    public FactionOperationResult Claim(Caller caller, string[] p)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Land selection and acquisition require a player.");
            if (p.Length == 1 && p[0] == "cancel") { selections.Remove(player.PlayerUID); return FactionOperationResult.Success("Temporary wilderness selection cancelled. No parcel was registered."); }
            fees.Available();
            if (p.Length > 0 && p[0] == "new")
            {
                string? name = null; string kind = "player", ownerId = player.PlayerUID;
                if (p.Length == 2) name = p[1];
                else if (p.Length == 3 && p[1] == "faction") { kind = "faction"; ownerId = p[2]; }
                else if (p.Length == 4 && p[2] == "faction") { name = p[1]; kind = "faction"; ownerId = p[3]; }
                else if (p.Length != 1) throw new InvalidOperationException("Use /parcel claim new [name] [faction <factionNameOrId>].");
                var recipient = purchases.Recipient(caller, kind, ownerId);
                var position = player.Entity.Pos.AsBlockPos;
                if (position.dimension != 0) throw new InvalidOperationException("Wilderness acquisition currently supports the main world only.");
                var selected = new Selection { Name = parcels.WildernessName(name), Dimension = position.dimension, Kind = recipient.Kind, OwnerId = recipient.Id };
                selections[player.PlayerUID] = selected;
                return FactionOperationResult.Success($"Temporary parcel '{selected.Name}' (ID={selected.Id}) prepared. Nothing is registered or reserved. Use /parcel claim start at the first corner.");
            }
            if (!selections.TryGetValue(player.PlayerUID, out var s)) throw new InvalidOperationException("Begin with /parcel claim new [name] [faction <faction>].");
            switch (p.Length > 0 ? p[0] : "")
            {
                case "start" when p.Length == 1:
                    s.Quote = null; var start = player.Entity.Pos.AsBlockPos;
                    if (start.dimension != s.Dimension || start.X < 0 || start.Z < 0 || start.X >= api.WorldManager.MapSizeX || start.Z >= api.WorldManager.MapSizeZ) throw new InvalidOperationException("Start must be inside the selected world and map bounds.");
                    s.Temporary = new() { Start = start.Copy() };
                    return FactionOperationResult.Success($"Temporary subplot {s.Temporary.Id}: Start {Position(start)} (relative to world spawn). Use /parcel claim end at the opposite corner.");
                case "end" when p.Length == 1:
                    s.Quote = null; if (s.Temporary == null) throw new InvalidOperationException("Use /parcel claim start first.");
                    s.Temporary.End = player.Entity.Pos.AsBlockPos.Copy(); var bounds = s.Temporary.Bounds(); Validate(s, s.Plots.Append(bounds).ToList());
                    return FactionOperationResult.Success($"Valid temporary boundary: {Bounds(bounds)}; {bounds.Area} square blocks. Use /parcel claim add to include it in the acquisition selection.");
                case "add" when p.Length == 1:
                    s.Quote = null; var addition = s.Temporary?.Bounds() ?? throw new InvalidOperationException("Set start and end corners first.");
                    Validate(s, s.Plots.Append(addition).ToList()); s.Plots.Add(addition); s.Temporary = null;
                    return FactionOperationResult.Success($"Added subplot {addition.Id} to the temporary selection; total {s.Area} square blocks. No land is registered. Add another rectangle or use /parcel claim preview.");
                case "discard" when p.Length == 1: s.Quote = null; s.Temporary = null; return FactionOperationResult.Success("Temporary corner selection discarded; added rectangles retained.");
                case "remove" when p.Length == 2:
                    s.Quote = null; if (s.Plots.RemoveAll(plot => plot.Id == p[1]) == 0) throw new InvalidOperationException("Unknown selected subplot ID.");
                    return FactionOperationResult.Success("Subplot removed from the temporary acquisition selection.");
                case "info" when p.Length == 1:
                    string info = $"{s.Name} (ID={s.Id}) | Temporary acquisition only | Area: {s.Area} square blocks\nCoordinates relative to world spawn:\n"
                        + string.Join("\n", s.Plots.Select(plot => $"{plot.Id}: {Bounds(plot)} - {plot.Area} square blocks"));
                    if (s.Temporary != null) info += $"\nTemporary subplot {s.Temporary.Id}: Start {Position(s.Temporary.Start)} End {(s.Temporary.End == null ? "unset" : Position(s.Temporary.End))}";
                    if (s.Plots.Count > 0) try { Validate(s, s.Plots); var fee = fees.Snapshot().Cost(s.Area); info += "\nTotal currency fee: " + (fee == null ? "none" : currency.FormatAmount(fee.CurrencyId, fee.BaseUnits)); }
                        catch (Exception ex) { info += "\nNot currently acquirable: " + ex.Message; }
                    return FactionOperationResult.Success(info + "\nFixed item requirements: " + fees.Requirements());
                case "authority" when p.Length is 1 or 2:
                    if (s.Temporary != null) throw new InvalidOperationException("Add or discard pending corners first.");
                    purchases.Recipient(caller, s.Kind, s.OwnerId);
                    if (p.Length == 2) { s.AuthorityChoice = parcels.Authority!.ChooseSelection(caller, Territory(s), p[1]); s.Quote = null; }
                    return FactionOperationResult.Success(parcels.Authority!.Describe(parcels.Authority.Prepare(caller, Territory(s), requireEligibility: false)));
                case "preview" when p.Length == 1 || p.Length == 2 && p[1] == "inventory" || p.Length == 3 && p[1] == "ledger":
                    var recipient = purchases.Recipient(caller, s.Kind, s.OwnerId);
                    var authority = parcels.Authority?.Prepare(caller, Territory(s));
                    var source = purchases.Payments.Source(caller, p.Length == 3 ? p[2] : null, fees.Snapshot().Cost(s.Area)); var prepared = Prepare(player, s, source != null);
                    string token = Guid.NewGuid().ToString("N"); s.Quote = new(token, Basis(s), Fingerprint, currency.Fingerprint,
                        parcels.DefaultPolicyFingerprint(s.Kind, s.OwnerId), recipient.Access, now().AddSeconds(60), source, authority?.Stamp(), authority?.AuthorizationId);
                    string cost = prepared.Cost == null ? "no currency fee" : currency.FormatAmount(prepared.Cost.CurrencyId, prepared.Cost.BaseUnits)
                        + " (equivalent: " + currency.FormatEquivalent(prepared.Cost.CurrencyId, prepared.Cost.BaseUnits) + ")";
                    string payment = prepared.Payment == null ? "" : $"\nDeduct value: {fees.Money(prepared.Payment.Paid)}; return change value: {fees.Money(prepared.Payment.Change)}.";
                    var policy = parcels.DefaultPolicy(s.Kind, s.OwnerId);
                    return FactionOperationResult.Success($"Acquire '{s.Name}' (ID={s.Id}) | Area: {s.Area} square blocks\nRecipient: "
                        + parcels.OwnerDescription(new() { OwnerKind = s.Kind, OwnerId = s.OwnerId }) + "\n" + Description()
                        + "\nPayment source: " + purchases.Payments.Describe(caller, source) + "\nTotal currency fee: " + cost + payment + "\nAccess: " + (policy == null ? "owner only" : policy.Name + " (ID=" + policy.Id + ")")
                        + ". Consumed fees go to the server, not a treasury." + (authority == null ? "" : "\n" + parcels.Authority!.Describe(authority)) + "\nConfirm within 60 seconds:\n/parcel claim confirm " + token);
                case "confirm" when p.Length == 2:
                {
                    var quote = s.Quote ?? throw new InvalidOperationException("No acquisition preview. Run /parcel claim preview.");
                    s.Quote = null;
                    if (quote.Token != p[1] || quote.Expires <= now()) throw new InvalidOperationException("Acquisition preview missing or expired.");
                    var destination = purchases.Recipient(caller, s.Kind, s.OwnerId);
                    if (quote.Selection != Basis(s) || quote.Config != Fingerprint || quote.Catalogue != currency.Fingerprint
                        || quote.LeaderUid != destination.Access || quote.Policy != parcels.DefaultPolicyFingerprint(s.Kind, s.OwnerId))
                        throw new InvalidOperationException("Selection, fees, currency or recipient changed. Request a fresh preview.");
                    var admission = parcels.Authority?.Prepare(caller, Territory(s), quote.AuthorizationId, lockAuthorization: true);
                    if (admission?.Stamp() != quote.AuthorityStamp) throw new InvalidOperationException("Authority/authorization eligibility changed; request a fresh acquisition preview.");
                    using var territoryAdmission = admission == null ? null : parcels.Authority!.BeginAdmission(caller, quote.Token, admission);
                    purchases.Payments.Source(caller, quote.Source, fees.Snapshot().Cost(s.Area));
                    var current = Prepare(player, s, quote.Source != null);
                    var result = purchases.Payments.Execute(caller, quote.Source, quote.Token, "wilderness", s.Id, current.Cost, current.Plan,
                        () => transfers.Found(s.Id, s.Name, s.Dimension, s.Plots, s.Kind, s.OwnerId, destination.Access, player.PlayerUID, quote.Token), recipientOwner: s.Kind+":"+s.OwnerId);
                    if (result.Succeeded)
                    {
                        selections.Remove(player.PlayerUID);
                        string paid = current.Cost == null ? "no currency charge" : currency.FormatAmount(current.Cost.CurrencyId, current.Cost.BaseUnits);
                        return FactionOperationResult.Success(result.Message + "\nServer acquisition fee: " + paid + ". Fixed items consumed/kept as previewed.\nTransaction: " + quote.Token);
                    }
                    return result;
                }
                default: throw new InvalidOperationException("Use /parcel claim new/start/end/add/info/remove/discard/preview/confirm/cancel. Claim selection does not reserve land.");
            }
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Wilderness acquisition rejected: " + ex.Message) : FactionOperationResult.Error("Wilderness acquisition rejected: " + ex.Message); }
    }
    public void RegisterCommands()
    {
        var root = api.ChatCommands.First(c => c.Key == "parcel").Value;
        foreach (string operation in new[] { "wilderness", "claim" })
        {
            string command = operation;
            root.BeginSubCommand(command).WithDescription(command == "claim" ? "Select and acquire wilderness." : "Inspect/configure server wilderness acquisition.")
                .WithArgs(new FactionQuotedOptionsParser("operation"))
                .HandleWith(args => { var result = command == "claim" ? Claim(args.Caller, (string[])args[0]) : Configure(args.Caller, (string[])args[0]);
                    return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message)); }).EndSubCommand();
        }
        api.Event.PlayerDisconnect += OnDisconnect;
    }
    private void OnDisconnect(IServerPlayer player) => selections.Remove(player.PlayerUID);
    public void Dispose() { api.Event.PlayerDisconnect -= OnDisconnect; selections.Clear(); }
}
