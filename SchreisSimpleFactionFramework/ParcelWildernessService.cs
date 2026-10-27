using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    private readonly string configFileName, featureLabel, settingsCommand;
    private ParcelWildernessConfig config = new();
    public bool IsLoaded { get; private set; }
    public string? LoadError { get; private set; }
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
    private sealed record Quote(string Token, string Selection, string Config, string Catalogue, string Policy, string LeaderUid, DateTimeOffset Expires);
    private sealed class Selection
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "";
        public int Dimension;
        public string Kind = "player", OwnerId = "";
        public List<ParcelSubplot> Plots = new();
        public Temporary? Temporary;
        public Quote? Quote;
        public long Area => Plots.Aggregate(0L, (sum, p) => checked(sum + p.Area));
    }
    private readonly Dictionary<string, Selection> selections = new();
    public ParcelWildernessService(ICoreServerAPI api, ParcelService parcels, CurrencyService currency, ParcelPurchaseService purchases, Func<DateTimeOffset>? now = null, string configFileName = ConfigName, string featureLabel = "Wilderness acquisition", string settingsCommand = "wilderness")
    { this.api = api; this.parcels = parcels; this.currency = currency; this.purchases = purchases; transfers = new(parcels); this.now = now ?? (() => DateTimeOffset.UtcNow); this.configFileName = configFileName; this.featureLabel = featureLabel; this.settingsCommand = settingsCommand; }
    public string Fingerprint => JsonSerializer.Serialize(config);
    public ParcelWildernessConfig Snapshot() => JsonSerializer.Deserialize<ParcelWildernessConfig>(Fingerprint)!;
    public FactionOperationResult Load()
    {
        try
        {
            var candidate = api.LoadModConfig<ParcelWildernessConfig>(configFileName);
            if (candidate == null)
            {
                if (IsLoaded || File.Exists(Path.Combine(api.GetOrCreateDataPath("ModConfig"), configFileName)))
                    throw new InvalidOperationException("Missing or unreadable configuration; previous settings retained.");
                candidate = new(); api.StoreModConfig(candidate, configFileName);
            }
            ValidateConfig(candidate); config = candidate; IsLoaded = true; LoadError = null;
            return FactionOperationResult.Success(featureLabel + " configuration loaded.");
        }
        catch (Exception ex) { LoadError = ex.Message; return FactionOperationResult.Error(featureLabel + " reload rejected: " + ex.Message); }
    }
    private void ValidateConfig(ParcelWildernessConfig candidate)
    {
        candidate.Validate();
        if (!candidate.Enabled) return;
        if (!currency.IsLoaded) throw new InvalidOperationException("Currency catalogue unavailable.");
        if (candidate.CurrencyTag != null) currency.Resolve(candidate.CurrencyTag);
        foreach (var item in candidate.Requirements)
            if (api.World.GetItem(new AssetLocation(item.ItemCode)) == null) throw new InvalidOperationException("Unknown requirement item: " + item.ItemCode);
    }
    public bool IsCurrencyReferenced(string tag)
    {
        if (!IsLoaded) throw new InvalidOperationException(featureLabel + " configuration unavailable; cannot validate currency references.");
        return config.CurrencyTag == tag;
    }
    private void Available()
    {
        if (!IsLoaded || !config.Enabled) throw new InvalidOperationException(featureLabel + " is disabled or unavailable. " + LoadError);
        ValidateConfig(config); parcels.EnsurePurchaseReady();
    }
    private static long Number(string value, long maximum = CurrencyMath.MaxValue) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number)
        && number >= 0 && number <= maximum ? number : throw new InvalidOperationException("Use a nonnegative whole-number value within the supported limit.");
    private string Money(long value)
    {
        if (config.CurrencyTag == null) return "no currency fee";
        try { return currency.FormatAmount(config.CurrencyTag, value); }
        catch { return $"{value} {config.CurrencyTag} base units (catalogue unavailable)"; }
    }
    private string Requirements() => config.Requirements.Count == 0 ? "none" : string.Join(", ", config.Requirements.Select(r => $"{r.Quantity} x {r.ItemCode} ({(r.Consume ? "consumed" : "kept")})"));
    internal string Description() => $"{featureLabel}: {(config.Enabled ? "enabled" : "disabled")} | Pricing: {(config.PriceConfigured ? "configured" : "unset")} | Area: {config.MinimumArea}-{config.MaximumArea} square blocks\n"
        + $"Fixed currency fee: {Money(config.FixedCurrencyFee)} | Per square block: {Money(config.CurrencyPerSquareBlock)}\nFixed item requirements (once per confirmed batch): {Requirements()}";
    public FactionOperationResult Configure(Caller caller, string[] p)
    {
        try
        {
            if (!IsLoaded) { if (p.Length == 1 && p[0] == "reload" && caller.HasPrivilege(Privilege.controlserver)) return Load(); throw new InvalidOperationException(featureLabel + " configuration unavailable. " + LoadError); }
            if (p.Length == 0 || (p.Length == 1 && p[0] == "info")) return FactionOperationResult.Success(Description());
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators may change these server-level settings.");
            if (p.Length == 1 && p[0] == "reload") return Load();
            var candidate = Snapshot();
            switch (p[0])
            {
                case "fees" when p.Length == 4:
                    currency.Resolve(p[1]); candidate.CurrencyTag = p[1]; candidate.FixedCurrencyFee = Number(p[2]); candidate.CurrencyPerSquareBlock = Number(p[3]); candidate.PriceConfigured = true; break;
                case "free" when p.Length == 1:
                    candidate.CurrencyTag = null; candidate.FixedCurrencyFee = candidate.CurrencyPerSquareBlock = 0; candidate.PriceConfigured = true; break;
                case "limits" when p.Length == 3:
                    candidate.MinimumArea = Number(p[1], int.MaxValue); candidate.MaximumArea = Number(p[2], int.MaxValue); break;
                case "enable" when p.Length == 2: candidate.Enabled = bool.Parse(p[1]); break;
                case "requirement" when p.Length == 4:
                    if (p[3] is not ("consume" or "keep")) throw new InvalidOperationException("Use consume or keep.");
                    if (api.World.GetItem(new AssetLocation(p[1])) == null) throw new InvalidOperationException("Unknown requirement item.");
                    int quantity = checked((int)Number(p[2], int.MaxValue));
                    candidate.Requirements.RemoveAll(r => r.ItemCode == p[1]); candidate.Requirements.Add(new() { ItemCode = p[1], Quantity = quantity, Consume = p[3] == "consume" }); break;
                case "removerequirement" when p.Length == 2:
                    if (candidate.Requirements.RemoveAll(r => r.ItemCode == p[1]) == 0) throw new InvalidOperationException("Unknown requirement item."); break;
                default: throw new InvalidOperationException($"Use /parcel {settingsCommand} info; fees <currencyTag> <fixed> <perSquareBlock>; free; requirement <itemCode> <quantity> consume|keep; removerequirement <itemCode>; limits <minimumArea> <maximumArea>; enable true|false; reload.");
            }
            ValidateConfig(candidate); api.StoreModConfig(candidate, configFileName); config = candidate;
            api.Logger.Notification($"[FactionFramework] {featureLabel} configuration changed; actor={caller.Player?.PlayerUID ?? "server"}; operation={string.Join(" ", p)}.");
            return FactionOperationResult.Success(Description() + "\nExisting previews must be requested again if settings changed.");
        }
        catch (Exception ex) { return FactionOperationResult.Error(featureLabel + " configuration unchanged: " + ex.Message); }
    }
    private static string Basis(Selection s) => JsonSerializer.Serialize(new { s.Id, s.Name, s.Dimension, s.Kind, s.OwnerId, s.Plots });
    private string Position(BlockPos pos) { var local = pos.ToLocalPosition(api); return $"[X: {local.X}, Z: {local.Z}]"; }
    private string Bounds(ParcelSubplot s) => $"Start: {Position(new BlockPos(s.MinX, 0, s.MinZ, 0))} End: {Position(new BlockPos(s.MaxX, 0, s.MaxZ, 0))}";
    private void Validate(Selection s, IReadOnlyList<ParcelSubplot> plots) => parcels.ValidateSelection(s.Dimension, plots);
    private (CurrencyInventoryPlan Plan, CurrencyCost? Cost, CurrencySelection? Payment) Prepare(IPlayer player, Selection s)
    {
        Available(); if (s.Temporary != null) throw new InvalidOperationException("Add or discard the temporary subplot before previewing or confirming.");
        Validate(s, s.Plots); parcels.WildernessName(s.Name);
        return PrepareFees(player, s.Area);
    }
    internal (CurrencyInventoryPlan Plan, CurrencyCost? Cost, CurrencySelection? Payment) PrepareFees(IPlayer player, long area)
    {
        Available(); var cost = config.Cost(area); currency.Journal.EnsureReady(player);
        var plan = new CurrencyInventoryPlan(api.World); plan.Include(player);
        foreach (var r in config.Requirements)
        {
            bool Matches(ItemStack stack) => stack.Item?.Code.ToString() == r.ItemCode;
            if (r.Consume) plan.Deduct(player, Matches, r.Quantity); else plan.Reserve(player, Matches, r.Quantity);
        }
        var payment = cost == null ? null : currency.Prepare(plan, player, cost);
        return (plan, cost, payment);
    }
    public FactionOperationResult Claim(Caller caller, string[] p)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Land selection and acquisition require a player.");
            if (p.Length == 1 && p[0] == "cancel") { selections.Remove(player.PlayerUID); return FactionOperationResult.Success("Temporary wilderness selection cancelled. No parcel was registered."); }
            Available();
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
                    if (s.Plots.Count > 0) try { Validate(s, s.Plots); var fee = config.Cost(s.Area); info += "\nTotal currency fee: " + (fee == null ? "none" : currency.FormatAmount(fee.CurrencyId, fee.BaseUnits)); }
                        catch (Exception ex) { info += "\nNot currently acquirable: " + ex.Message; }
                    return FactionOperationResult.Success(info + "\nFixed item requirements: " + Requirements());
                case "preview" when p.Length == 1:
                    var recipient = purchases.Recipient(caller, s.Kind, s.OwnerId); var prepared = Prepare(player, s);
                    string token = Guid.NewGuid().ToString("N"); s.Quote = new(token, Basis(s), Fingerprint, currency.Fingerprint,
                        parcels.DefaultPolicyFingerprint(s.Kind, s.OwnerId), recipient.Access, now().AddSeconds(60));
                    string cost = prepared.Cost == null ? "no currency fee" : currency.FormatAmount(prepared.Cost.CurrencyId, prepared.Cost.BaseUnits)
                        + " (equivalent: " + currency.FormatEquivalent(prepared.Cost.CurrencyId, prepared.Cost.BaseUnits) + ")";
                    string payment = prepared.Payment == null ? "" : $"\nDeduct value: {Money(prepared.Payment.Paid)}; return change value: {Money(prepared.Payment.Change)}.";
                    var policy = parcels.DefaultPolicy(s.Kind, s.OwnerId);
                    return FactionOperationResult.Success($"Acquire '{s.Name}' (ID={s.Id}) | Area: {s.Area} square blocks\nRecipient: "
                        + parcels.OwnerDescription(new() { OwnerKind = s.Kind, OwnerId = s.OwnerId }) + "\n" + Description()
                        + "\nTotal currency fee: " + cost + payment + "\nAccess: " + (policy == null ? "owner only" : policy.Name + " (ID=" + policy.Id + ")")
                        + ". Consumed fees go to the server, not a treasury.\nConfirm within 60 seconds:\n/parcel claim confirm " + token);
                case "confirm" when p.Length == 2:
                    var quote = s.Quote ?? throw new InvalidOperationException("No acquisition preview. Run /parcel claim preview.");
                    s.Quote = null;
                    if (quote.Token != p[1] || quote.Expires <= now()) throw new InvalidOperationException("Acquisition preview missing or expired.");
                    var destination = purchases.Recipient(caller, s.Kind, s.OwnerId);
                    if (quote.Selection != Basis(s) || quote.Config != Fingerprint || quote.Catalogue != currency.Fingerprint
                        || quote.LeaderUid != destination.Access || quote.Policy != parcels.DefaultPolicyFingerprint(s.Kind, s.OwnerId))
                        throw new InvalidOperationException("Selection, fees, currency or recipient changed. Request a fresh preview.");
                    var current = Prepare(player, s);
                    var result = currency.Journal.Execute(quote.Token, "wilderness", quote.Token, player, null, current.Cost, current.Plan,
                        () => transfers.Found(s.Id, s.Name, s.Dimension, s.Plots, s.Kind, s.OwnerId, destination.Access, player.PlayerUID, quote.Token));
                    if (result.Succeeded)
                    {
                        selections.Remove(player.PlayerUID);
                        string paid = current.Cost == null ? "no currency charge" : currency.FormatAmount(current.Cost.CurrencyId, current.Cost.BaseUnits);
                        return FactionOperationResult.Success(result.Message + "\nServer acquisition fee: " + paid + ". Fixed items consumed/kept as previewed.\nTransaction: " + quote.Token);
                    }
                    return result;
                default: throw new InvalidOperationException("Use /parcel claim new/start/end/add/info/remove/discard/preview/confirm/cancel. Claim selection does not reserve land.");
            }
        }
        catch (Exception ex) { return FactionOperationResult.Error("Wilderness acquisition rejected: " + ex.Message); }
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
                    return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message); }).EndSubCommand();
        }
        api.Event.PlayerDisconnect += OnDisconnect;
    }
    private void OnDisconnect(IServerPlayer player) => selections.Remove(player.PlayerUID);
    public void Dispose() { api.Event.PlayerDisconnect -= OnDisconnect; selections.Clear(); }
}
