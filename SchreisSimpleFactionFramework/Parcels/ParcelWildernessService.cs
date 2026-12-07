using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class ParcelWildernessService : IDisposable
{
    public const string ConfigName = "factionframework-wilderness.json";
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly ParcelCurrencyAccess currency;
    private readonly CurrencyService? legacyCurrency;
    private readonly JournalParcelCommands? journal;
    private readonly ParcelPurchaseService purchases;
    private readonly ParcelTransferService transfers;
    private readonly Func<DateTimeOffset> now;
    private readonly ParcelFeePolicyService fees;
    private sealed record Quote(string Token, string Selection, string Config, string Catalogue, string Policy, string LeaderUid, DateTimeOffset Expires, string? Source, string? AuthorityStamp = null, string? AuthorizationId = null);
    private sealed class Selection(ParcelService parcels) : ParcelBoundarySelection(parcels.NewAliasedId,
        "Use /parcel claim start first.", "Set the end corner with /parcel claim end.",
        "Set start and end corners first.", "Both corners must use the same dimension.")
    {
        public string Name = "";
        public int Dimension;
        public string Kind = "player", OwnerId = "";
        public Quote? Quote;
        public string? JournalPreview;
        public TerritoryChoice AuthorityChoice = new();
    }
    private readonly Dictionary<string, Selection> selections = new();
    public ParcelWildernessService(ICoreServerAPI api, ParcelService parcels, CurrencyService currency, ParcelPurchaseService purchases, Func<DateTimeOffset>? now = null, string configFileName = ConfigName, string featureLabel = "Wilderness acquisition", string settingsCommand = "wilderness")
        : this(api, parcels, ParcelCurrencyAccess.From(currency), purchases, null, now, configFileName, featureLabel, settingsCommand)
    { legacyCurrency = currency; }

    internal ParcelWildernessService(ICoreServerAPI api, ParcelService parcels, ParcelCurrencyAccess currency, ParcelPurchaseService purchases,
        JournalParcelCommands? journal, Func<DateTimeOffset>? now = null, string configFileName = ConfigName,
        string featureLabel = "Wilderness acquisition", string settingsCommand = "wilderness")
    {
        this.api = api; this.parcels = parcels; this.currency = currency; this.purchases = purchases; this.journal = journal;
        transfers = new(parcels); this.now = now ?? (() => DateTimeOffset.UtcNow);
        fees = new(api, parcels, currency, configFileName, featureLabel, settingsCommand);
    }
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
    private void Validate(Selection s, IReadOnlyList<ParcelSubplot> plots) => parcels.ValidateWildernessSelection(s.Dimension, plots);
    private (CurrencyInventoryPlan Plan, CurrencyCost? Cost, CurrencySelection? Payment) Prepare(IPlayer player, Selection s, bool ledger = false)
    {
        fees.Available(); if (s.Temporary != null) throw new InvalidOperationException("Add or discard the temporary subplot before previewing or confirming.");
        Validate(s, s.Plots); parcels.WildernessName(s.Name);
        return fees.PrepareFees(legacyCurrency!, player, s.Area, ledger);
    }
    private void ClearPreview(Selection s)
    {
        journal?.ForgetPreview(s.JournalPreview);
        s.JournalPreview = null;
        s.Quote = null;
    }
    private static TerritoryLandSelection Territory(Selection s) => new() { Id = s.Id, Dimension = s.Dimension, OwnerKind = s.Kind, OwnerId = s.OwnerId, Plots = s.Plots.Select(plot => plot.CopySelection()).ToList(), Choice = s.AuthorityChoice };
    internal TerritoryLandSelection? ReadTerritorySelection(Caller caller, string reference)
    {
        var s = ParcelBoundarySelection.Find(selections, caller.Player?.PlayerUID ?? "", reference);
        if (s == null) return null;
        if (s.Temporary != null || s.Plots.Count == 0) throw new InvalidOperationException("Complete and add selected corners before referencing this proposal.");
        return Territory(s);
    }
    public FactionOperationResult Claim(Caller caller, string[] p) => Claim(caller, p, null);

    private FactionOperationResult Claim(Caller caller, string[] p, ParcelFenceCorner? placement)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Land selection and acquisition require a player.");
            if (p is ["confirm", var replay] && (journal == null ? purchases.Payments.RecordedFee(replay, player.PlayerUID, "wilderness")
                : journal.RecordedLand(caller, JournalLandKind.Wilderness, replay)) is { } recorded)
                return recorded;
            if (p is ["cancel"])
            {
                parcels.FenceSurvey.Disarm(player, this);
                parcels.BoundaryHighlight.Clear(player, this);
                if (selections.Remove(player.PlayerUID, out var cancelled)) ClearPreview(cancelled);
                return FactionOperationResult.Success("Temporary wilderness selection cancelled. No parcel was registered.");
            }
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
                var selected = new Selection(parcels) { Name = parcels.WildernessName(name), Dimension = position.dimension, Kind = recipient.Kind, OwnerId = recipient.Id };
                if (selections.TryGetValue(player.PlayerUID, out var replaced)) ClearPreview(replaced);
                selections[player.PlayerUID] = selected;
                parcels.FenceSurvey.Disarm(player);
                parcels.BoundaryHighlight.Clear(player);
                return FactionOperationResult.Success($"Temporary parcel '{selected.Name}' (ID={selected.Id}) prepared. Selection alias: {selected.Alias}. Nothing is registered or reserved. Use /parcel claim start at the first corner or /parcel claim mark to survey with fences.");
            }
            if (!selections.TryGetValue(player.PlayerUID, out var s)) throw new InvalidOperationException("Begin with /parcel claim new [name] [faction <faction>].");
            switch (p.Length > 0 ? p[0] : "")
            {
                case "mark" when p.Length == 1:
                    var survey = parcels.FenceSurvey.Toggle(player, this, "claim", s.Temporary, Claim);
                    if (survey.Succeeded) ClearPreview(s);
                    return survey;
                case "start" when p.Length == 1:
                    if (placement == null) parcels.FenceSurvey.Disarm(player);
                    ClearPreview(s); var start = placement?.Position ?? player.Entity.Pos.AsBlockPos;
                    var pending = s.Start(start, s.Dimension, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ,
                        "Start must be inside the selected world and map bounds.", placement?.IsParcelMarker == true);
                    parcels.BoundaryHighlight.Clear(player);
                    string nextCorner = placement == null ? "Use /parcel claim end at the opposite corner."
                        : "Place a Parcel Marker or wooden fence at the opposite corner, or use /parcel claim end.";
                    return FactionOperationResult.Success($"Temporary subplot {pending.Id} (alias {pending.Alias}): Start {Position(start)} (relative to world spawn). {nextCorner}");
                case "end" when p.Length == 1:
                    if (placement == null) parcels.FenceSurvey.Disarm(player, this);
                    ClearPreview(s);
                    parcels.BoundaryHighlight.Clear(player, this);
                    var bounds = s.SetEnd(placement?.Position ?? player.Entity.Pos.AsBlockPos, placement?.IsParcelMarker == true, plots => Validate(s, plots));
                    parcels.BoundaryHighlight.Show(player, this, s.Temporary!, bounds);
                    return FactionOperationResult.Success($"Valid temporary boundary: {Bounds(bounds)}; {bounds.Area} square blocks. Use /parcel claim add to include it in the acquisition selection.");
                case "add" when p.Length == 1:
                    ClearPreview(s);
                    var addition = s.AddPending(plots => Validate(s, plots));
                    parcels.FenceSurvey.Disarm(player, this);
                    parcels.BoundaryHighlight.Clear(player, this);
                    return FactionOperationResult.Success($"Added subplot {addition.Id} to the temporary selection (alias {ParcelCornerSelection.SubplotAlias(addition.Id)}); total {s.Area} square blocks. No land is registered. Add another rectangle or use /parcel claim preview.");
                case "discard" when p.Length == 1:
                    parcels.FenceSurvey.Disarm(player, this);
                    ClearPreview(s);
                    s.DiscardPending();
                    parcels.BoundaryHighlight.Clear(player, this);
                    return FactionOperationResult.Success("Temporary corner selection discarded; added rectangles retained.");
                case "remove" when p.Length == 2:
                    s.Remove(p[1]); ClearPreview(s);
                    return FactionOperationResult.Success("Subplot removed from the temporary acquisition selection.");
                case "info" when p.Length == 1:
                    string info = $"{s.Name} (ID={s.Id}) | Selection: {s.Alias} (selection:{s.Id}) | Temporary acquisition only | Area: {s.Area} square blocks\nCoordinates relative to world spawn:\n"
                        + string.Join("\n", s.Plots.Select(plot => $"{plot.Id} (alias {ParcelCornerSelection.SubplotAlias(plot.Id)}): {Bounds(plot)} - {plot.Area} square blocks"));
                    if (s.Temporary != null) info += $"\nTemporary subplot {s.Temporary.Id} (alias {s.Temporary.Alias}): Start {Position(s.Temporary.Start)} End {(s.Temporary.End == null ? "unset" : Position(s.Temporary.End))}";
                    if (s.Plots.Count > 0) try { Validate(s, s.Plots); var fee = fees.Snapshot().Cost(s.Area); info += "\nTotal currency fee: " + (fee == null ? "none" : currency.FormatAmount(fee.CurrencyId, fee.BaseUnits)); }
                        catch (Exception ex) { info += "\nNot currently acquirable: " + ex.Message; }
                    return FactionOperationResult.Success(info + "\nFixed item requirements: " + fees.Requirements());
                case "authority" when p.Length is 1 or 2:
                    if (s.Temporary != null) throw new InvalidOperationException("Add or discard pending corners first.");
                    purchases.Recipient(caller, s.Kind, s.OwnerId);
                    if (p.Length == 2) { s.AuthorityChoice = parcels.Authority!.ChooseSelection(caller, Territory(s), p[1]); ClearPreview(s); }
                    return FactionOperationResult.Success(parcels.Authority!.Describe(parcels.Authority.Prepare(caller, Territory(s), requireEligibility: false)));
                case "preview" when p.Length == 1 || p.Length == 2 && p[1] == "inventory" || p.Length == 3 && p[1] == "ledger":
                    ClearPreview(s);
                    var recipient = purchases.Recipient(caller, s.Kind, s.OwnerId);
                    if (s.Temporary != null) throw new InvalidOperationException("Add or discard the temporary subplot before previewing or confirming.");
                    parcels.FenceSurvey.Disarm(player, this);
                    var authority = parcels.Authority?.Prepare(caller, Territory(s));
                    if (journal != null)
                    {
                        var preview = journal.PreviewLand(caller, JournalLandKind.Wilderness, Territory(s), s.Name,
                            p.Length == 3 ? p[2] : null, fees.Snapshot().Cost(s.Area),
                            authority == null ? null : parcels.Authority!.Describe(authority), now());
                        s.JournalPreview = preview.Id;
                        return preview.Result;
                    }
                    var source = purchases.Payments.Source(caller, p.Length == 3 ? p[2] : null, fees.Snapshot().Cost(s.Area)); var prepared = Prepare(player, s, source != null);
                    string token = PreviewConfirmation.NewToken(); s.Quote = new(token, Basis(s), Fingerprint, legacyCurrency!.Fingerprint,
                        parcels.DefaultPolicyFingerprint(s.Kind, s.OwnerId), recipient.Access, now().AddSeconds(60), source, authority?.Stamp(), authority?.AuthorizationId);
                    string cost = prepared.Cost == null ? "no currency fee" : currency.FormatAmount(prepared.Cost.CurrencyId, prepared.Cost.BaseUnits)
                        + " (equivalent: " + currency.FormatEquivalent(prepared.Cost.CurrencyId, prepared.Cost.BaseUnits) + ")";
                    string payment = prepared.Payment == null ? "" : $"\nDeduct value: {fees.Money(prepared.Payment.Paid)}; return change value: {fees.Money(prepared.Payment.Change)}.";
                    var policy = parcels.DefaultPolicy(s.Kind, s.OwnerId);
                    return FactionOperationResult.Success($"Acquire '{s.Name}' (ID={s.Id}) | Area: {s.Area} square blocks\nRecipient: "
                        + parcels.OwnerDescription(new() { OwnerKind = s.Kind, OwnerId = s.OwnerId }) + "\n" + Description()
                        + "\nPayment source: " + purchases.Payments.Describe(caller, source) + "\nTotal currency fee: " + cost + payment + "\nAccess: " + (policy == null ? "owner only" : policy.Name + " (ID=" + policy.Id + ")")
                        + ". Consumed fees go to the server, not a treasury." + (authority == null ? "" : "\n" + parcels.Authority!.Describe(authority)) + ParcelBoundarySelection.ConfirmationPrompt("claim", token));
                case "confirm" when p.Length is 1 or 2:
                {
                    string? pendingToken = journal == null ? s.Quote?.Token : s.JournalPreview;
                    if (pendingToken == null || p.Length == 2 && p[1] != pendingToken)
                        throw new InvalidOperationException("Acquisition preview missing or expired. Run /parcel claim preview.");
                    if (journal != null)
                    {
                        try
                        {
                            var outcome = journal.ConfirmLand(caller, JournalLandKind.Wilderness, s.Id, pendingToken, now());
                            if (outcome.Succeeded) selections.Remove(player.PlayerUID);
                            return outcome;
                        }
                        finally { ClearPreview(s); }
                    }
                    var quote = s.Quote!;
                    s.Quote = null;
                    if (PreviewConfirmation.IsExpired(quote.Expires, now()))
                        throw new InvalidOperationException("Acquisition preview missing or expired. Run /parcel claim preview.");
                    var destination = purchases.Recipient(caller, s.Kind, s.OwnerId);
                    if (quote.Selection != Basis(s) || quote.Config != Fingerprint || quote.Catalogue != legacyCurrency!.Fingerprint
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
                default: throw new InvalidOperationException("Use /parcel claim new/start/end/mark/add/info/remove/discard/preview/confirm/cancel. Claim selection does not reserve land.");
            }
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Wilderness acquisition rejected: " + ex.Message) : FactionOperationResult.Error("Wilderness acquisition rejected: " + ex.Message); }
    }
    internal void StartCommandSessions()
    {
        api.Event.PlayerDisconnect += OnDisconnect;
    }

    private void OnDisconnect(IServerPlayer player)
    {
        parcels.BoundaryHighlight.Forget(player);
        selections.Remove(player.PlayerUID);
    }

    public void Dispose()
    {
        api.Event.PlayerDisconnect -= OnDisconnect;
        parcels.BoundaryHighlight.ClearWorkflow(this);
        selections.Clear();
    }
}
