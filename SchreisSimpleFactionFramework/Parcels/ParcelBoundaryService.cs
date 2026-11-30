using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelBoundaryService : IDisposable
{
    public const string ConfigName = "factionframework-expansion.json";
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly ParcelCurrencyAccess currency;
    private readonly CurrencyService? legacyCurrency;
    private readonly ParcelPaymentService? legacyPayments;
    private ParcelPaymentService Payments => legacyPayments ?? throw new InvalidOperationException("Legacy parcel payments are unavailable.");
    private readonly JournalParcelCommands? journal;
    private readonly ParcelFeePolicyService fees;
    private readonly Func<DateTimeOffset> now;
    private sealed record ExpansionQuote(string Token, string Parcel, string Selection, string Config, string Currency, DateTimeOffset Expires, string? Source, string? AuthorityStamp = null, string? AuthorizationId = null);
    private sealed class Selection() : ParcelBoundarySelection(
        "Use /parcel expand start first.", "Set the end corner first.",
        "Set both corners first.", "Both corners must be in the same dimension.")
    {
        public string ParcelId = "";
        public TerritoryChoice AuthorityChoice = new();
        public ExpansionQuote? Quote;
        public string? JournalPreview;
    }
    private sealed record ReleaseQuote(string Token, string ParcelId, string Parcel, string SubplotId, string Taxes, DateTimeOffset Expires);
    private readonly Dictionary<string, Selection> selections = new();
    private readonly PreviewStore<ReleaseQuote> releases = new(q => q.Expires, q => q.Token);
    private sealed record WholeReleaseQuote(string Token, string ParcelId, string Parcel, string Taxes, DateTimeOffset Expires);
    private readonly PreviewStore<WholeReleaseQuote> wholeReleases = new(q => q.Expires, q => q.Token);
    public ParcelBoundaryService(ICoreServerAPI api, ParcelService parcels, CurrencyService currency, ParcelPurchaseService purchases, Func<DateTimeOffset>? now = null)
        : this(api, parcels, ParcelCurrencyAccess.From(currency), null, now)
    { legacyCurrency = currency; legacyPayments = purchases.Payments; }

    internal ParcelBoundaryService(ICoreServerAPI api, ParcelService parcels, ParcelCurrencyAccess currency, JournalParcelCommands? journal, Func<DateTimeOffset>? now = null)
    {
        this.api = api; this.parcels = parcels; this.currency = currency; this.journal = journal; this.now = now ?? (() => DateTimeOffset.UtcNow);
        fees = new(api, parcels, currency, ConfigName, "Parcel expansion", "expansion");
    }
    public FactionOperationResult Load() => fees.Load();
    public ParcelWildernessConfig Snapshot() => fees.Snapshot();
    public bool IsCurrencyReferenced(string tag) => fees.IsCurrencyReferenced(tag);
    private string Position(int x, int z, int dimension) { var p = new BlockPos(x, 0, z, dimension).ToLocalPosition(api); return $"[X: {p.X}, Z: {p.Z}]"; }
    private string Bounds(ParcelSubplot plot, int dimension) => $"Start: {Position(plot.MinX, plot.MinZ, dimension)} End: {Position(plot.MaxX, plot.MaxZ, dimension)}";
    private static string Basis(Selection s) => JsonSerializer.Serialize(s.Plots);
    private void ClearPreview(Selection s)
    {
        journal?.ForgetPreview(s.JournalPreview);
        s.JournalPreview = null;
        s.Quote = null;
    }
    public FactionOperationResult Configure(Caller caller, string[] p) => fees.Configure(caller, p);
    private TerritoryLandSelection Territory(Selection s)
    {
        var p = parcels.Find(s.ParcelId);
        return new() { Id = s.Id, ParcelId = s.ParcelId, Dimension = p.DimensionId, OwnerKind = p.OwnerKind, OwnerId = p.OwnerId!, Plots = s.Plots.Select(p => new ParcelSubplot { Id = p.Id, MinX = p.MinX, MinZ = p.MinZ, MaxX = p.MaxX, MaxZ = p.MaxZ }).ToList(), Choice = s.AuthorityChoice };
    }
    internal TerritoryLandSelection? ReadTerritorySelection(Caller caller, string reference)
    {
        Selection? s = reference == "@selection" ? selections.GetValueOrDefault(caller.Player?.PlayerUID ?? "") : reference.StartsWith("selection:", StringComparison.Ordinal) ? selections.Values.FirstOrDefault(v => v.Id == reference[10..]) : null;
        if (s == null) return null;
        if (s.Temporary != null || s.Plots.Count == 0) throw new InvalidOperationException("Complete and add selected expansion corners first.");
        return Territory(s);
    }
    public FactionOperationResult Expand(Caller caller, string[] p)
    {
        try
        {
            var player = caller.Player ?? throw new InvalidOperationException("Expansion requires a player inventory and selection.");
            if (p is ["confirm", var replay] && (journal == null ? Payments.RecordedFee(replay, player.PlayerUID, "expansion")
                : journal.RecordedLand(caller, JournalLandKind.Expansion, replay)) is { } recorded)
                return recorded;
            if (p is ["cancel"])
            {
                if (selections.Remove(player.PlayerUID, out var cancelled)) ClearPreview(cancelled);
                return FactionOperationResult.Success("Expansion selection cancelled; existing parcel unchanged.");
            }
            if (p.Length == 2 && p[0] == "select")
            {
                var selected = parcels.BoundaryTarget(caller, p[1], ParcelManagementPermission.ExpandParcel);
                if (selections.TryGetValue(player.PlayerUID, out var replaced)) ClearPreview(replaced);
                selections[player.PlayerUID] = new() { ParcelId = selected.Id };
                return FactionOperationResult.Success($"Selected '{selected.Name}' (ID={selected.Id}) for expansion. Use /parcel expand start at the first new corner.");
            }
            if (!selections.TryGetValue(player.PlayerUID, out var s)) throw new InvalidOperationException("Select an owned parcel with /parcel expand select <parcel>.");
            var parcel = parcels.BoundaryTarget(caller, s.ParcelId, ParcelManagementPermission.ExpandParcel);
            switch (p.Length > 0 ? p[0] : "")
            {
                case "start" when p.Length == 1:
                    ClearPreview(s); var start = player.Entity.Pos.AsBlockPos;
                    var pending = s.Start(start, parcel.DimensionId, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ,
                        "Start must be inside the parcel's dimension and map bounds.");
                    return FactionOperationResult.Success($"Temporary subplot {pending.Id}: Start {Position(start.X, start.Z, start.dimension)}. Use /parcel expand end at the opposite corner.");
                case "end" when p.Length == 1:
                    ClearPreview(s);
                    var bounds = s.SetEnd(player.Entity.Pos.AsBlockPos, plots =>
                    {
                        if (s.Temporary!.End!.dimension != parcel.DimensionId) throw new InvalidOperationException("Wrong parcel dimension.");
                        parcels.ValidateExpansion(caller, s.ParcelId, plots);
                    });
                    return FactionOperationResult.Success($"Valid expansion rectangle: {Bounds(bounds, parcel.DimensionId)}; {bounds.Area} new square blocks. Use /parcel expand add.");
                case "add" when p.Length == 1:
                    ClearPreview(s);
                    var addition = s.AddPending(plots => parcels.ValidateExpansion(caller, s.ParcelId, plots));
                    return FactionOperationResult.Success($"Added temporary subplot {addition.Id}; {s.Area} new square blocks selected. Nothing has changed in the parcel. Add more rectangles or use /parcel expand preview.");
                case "discard" when p.Length == 1: ClearPreview(s); s.DiscardPending(); return FactionOperationResult.Success("Temporary corners discarded; added expansion rectangles retained.");
                case "remove" when p.Length == 2:
                    ClearPreview(s); s.Remove(p[1]);
                    return FactionOperationResult.Success("Rectangle removed from the temporary expansion selection.");
                case "info" when p.Length == 1:
                    string info = $"'{parcel.Name}' (ID={parcel.Id}) | Selection: selection:{s.Id} | Current area: {parcel.Area} | Selected new area: {s.Area} square blocks\nCoordinates relative to world spawn:\n"
                        + string.Join("\n", s.Plots.Select(plot => $"{plot.Id}: {Bounds(plot, parcel.DimensionId)} - {plot.Area} square blocks"));
                    if (s.Temporary != null) info += $"\nPending corners: {Position(s.Temporary.Start.X, s.Temporary.Start.Z, s.Temporary.Start.dimension)} -> "
                        + (s.Temporary.End == null ? "unset" : Position(s.Temporary.End.X, s.Temporary.End.Z, s.Temporary.End.dimension));
                    if (s.Plots.Count > 0) try { parcels.ValidateExpansion(caller, s.ParcelId, s.Plots); var c = fees.Snapshot().Cost(s.Area); info += "\nCurrency fee: " + (c == null ? "none" : currency.FormatAmount(c.CurrencyId, c.BaseUnits)); }
                        catch (Exception ex) { info += "\nNot currently expandable: " + ex.Message; }
                    return FactionOperationResult.Success(info);
                case "authority" when p.Length is 1 or 2:
                    if (s.Temporary != null) throw new InvalidOperationException("Add or discard pending corners first.");
                    if (p.Length == 2) { s.AuthorityChoice = parcels.Authority!.ChooseSelection(caller, Territory(s), p[1]); ClearPreview(s); }
                    return FactionOperationResult.Success(parcels.Authority!.Describe(parcels.Authority.Prepare(caller, Territory(s), requireEligibility: false)));
                case "preview" when p.Length == 1 || p.Length == 2 && p[1] == "inventory" || p.Length == 3 && p[1] == "ledger":
                    ClearPreview(s);
                    if (s.Temporary != null) throw new InvalidOperationException("Add or discard pending corners first.");
                    parcel = parcels.ValidateExpansion(caller, s.ParcelId, s.Plots);
                    var authority = parcels.Authority?.Prepare(caller, Territory(s));
                    if (journal != null)
                    {
                        fees.Available();
                        var preview = journal.PreviewLand(caller, JournalLandKind.Expansion, Territory(s), parcel.Name,
                            p.Length == 3 ? p[2] : null, fees.Snapshot().Cost(s.Area),
                            authority == null ? null : parcels.Authority!.Describe(authority), now());
                        s.JournalPreview = preview.Id;
                        return preview.Result;
                    }
                    var source = Payments.Source(caller, p.Length == 3 ? p[2] : null, fees.Snapshot().Cost(s.Area)); var prepared = fees.PrepareFees(legacyCurrency!, player, s.Area, source != null);
                    string token = PreviewConfirmation.NewToken(); s.Quote = new(token, ParcelService.Fingerprint(parcel), Basis(s), fees.Fingerprint, legacyCurrency!.Fingerprint, now().AddSeconds(60), source, authority?.Stamp(), authority?.AuthorizationId);
                    string amount = prepared.Cost == null ? "no currency charge" : currency.FormatAmount(prepared.Cost.CurrencyId, prepared.Cost.BaseUnits);
                    string payment = prepared.Payment == null ? "" : $"\nDeduct value: {currency.FormatAmount(prepared.Cost!.CurrencyId, prepared.Payment.Paid)}; change value: {currency.FormatAmount(prepared.Cost.CurrencyId, prepared.Payment.Change)}.";
                    return FactionOperationResult.Success($"Expansion preview: '{parcel.Name}' (ID={parcel.Id})\nCurrent area: {parcel.Area} | New blocks: {s.Area} | Resulting area: {checked(parcel.Area + s.Area)} square blocks\n"
                        + string.Join("\n", s.Plots.Select(plot => $"{plot.Id}: {Bounds(plot, parcel.DimensionId)} - {plot.Area} square blocks"))
                        + "\nPayment source: " + Payments.Describe(caller, source) + "\n" + fees.Description() + "\nTotal currency fee: " + amount + payment
                        + (authority == null ? "" : "\n" + parcels.Authority!.Describe(authority)) + "\nFixed items come from carried inventory; the currency fee uses the selected source. Charged once for this batch. Ownership and applied rules stay unchanged."
                        + ParcelBoundarySelection.ConfirmationPrompt("expand", token));
                case "confirm" when p.Length is 1 or 2:
                {
                    string? pendingToken = journal == null ? s.Quote?.Token : s.JournalPreview;
                    if (pendingToken == null || p.Length == 2 && p[1] != pendingToken)
                        throw new InvalidOperationException("Expansion preview missing or expired. Run /parcel expand preview.");
                    if (journal != null)
                    {
                        try
                        {
                            var outcome = journal.ConfirmLand(caller, JournalLandKind.Expansion, s.Id, pendingToken, now());
                            if (outcome.Succeeded) selections.Remove(player.PlayerUID);
                            return outcome;
                        }
                        finally { ClearPreview(s); }
                    }
                    var quote = s.Quote!;
                    s.Quote = null;
                    if (PreviewConfirmation.IsExpired(quote.Expires, now()) || quote.Parcel != ParcelService.Fingerprint(parcel)
                        || quote.Selection != Basis(s) || quote.Config != fees.Fingerprint || quote.Currency != legacyCurrency!.Fingerprint || s.Temporary != null)
                        throw new InvalidOperationException("Expansion preview expired or parcel, selection, fees or currency changed.");
                    parcels.ValidateExpansion(caller, s.ParcelId, s.Plots); Payments.Source(caller, quote.Source, fees.Snapshot().Cost(s.Area)); var current = fees.PrepareFees(legacyCurrency!, player, s.Area, quote.Source != null);
                    var admission = parcels.Authority?.Prepare(caller, Territory(s), quote.AuthorizationId, lockAuthorization: true);
                    if (admission?.Stamp() != quote.AuthorityStamp) throw new InvalidOperationException("Authority/authorization eligibility changed; request a fresh expansion preview.");
                    using var territoryAdmission = admission == null ? null : parcels.Authority!.BeginAdmission(caller, quote.Token, admission);
                    var result = Payments.Execute(caller, quote.Source, quote.Token, "expansion", s.ParcelId, current.Cost, current.Plan,
                        () => parcels.CommitBoundaries(caller, s.ParcelId, quote.Parcel, s.Plots, null, quote.Token), recipientOwner: parcel.OwnerKind + ":" + parcel.OwnerId);
                    if (!result.Succeeded) return result;
                    selections.Remove(player.PlayerUID);
                    return FactionOperationResult.Success(result.Message + "\nServer expansion fee: " + (current.Cost == null ? "no currency charge" : currency.FormatAmount(current.Cost.CurrencyId, current.Cost.BaseUnits))
                        + ". Items consumed/kept as previewed.\nTransaction: " + quote.Token);
                }
                default: throw new InvalidOperationException("Use /parcel expand select <parcel>; start/end/add/info/remove/discard/preview/confirm/cancel.");
            }
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Expansion rejected: " + ex.Message) : FactionOperationResult.Error("Expansion rejected: " + ex.Message); }
    }
    public FactionOperationResult Release(Caller caller, string[] p)
    {
        try
        {
            string actor = caller.Player?.PlayerUID ?? "server";
            if (p.Length == 2 && p[0] == "confirm")
            {
                if (!releases.TryGetValue(actor, out var quote)) throw new InvalidOperationException("Request a release preview first.");
                releases.Remove(actor);
                if (!PreviewConfirmation.Matches(quote.Token, p[1], quote.Expires, now())) throw new InvalidOperationException("Release preview missing or expired.");
                return parcels.CommitBoundaries(caller, quote.ParcelId, quote.Parcel, Array.Empty<ParcelSubplot>(), quote.SubplotId, quote.Token, quote.Taxes);
            }
            if (p.Length != 2) throw new InvalidOperationException("Use /parcel release <parcel> <subplotId>, then /parcel release confirm <token>.");
            var parcel = parcels.ValidateRelease(caller, p[0], p[1]); var plot = parcel.Subplots.Single(s => s.Id == p[1]);
            var tax = parcels.PreviewTaxRelease(parcel.Id, plot);
            string token = PreviewConfirmation.NewToken(); releases[actor] = new(token, parcel.Id, ParcelService.Fingerprint(parcel), plot.Id, tax.Stamp, now().AddSeconds(60));
            return FactionOperationResult.Success($"Release preview: '{parcel.Name}' (ID={parcel.Id})\nWhole subplot: {plot.Id} | {Bounds(plot, parcel.DimensionId)} (relative to world spawn)\n"
                + $"Released area: {plot.Area} | Remaining area: {parcel.Area - plot.Area} square blocks | Remaining subplots: {parcel.Subplots.Count - 1}\n"
                + "No refund. Released blocks become wilderness; no archived subplot entry is created. Remaining IDs, ownership and applied rules stay unchanged."
                + "\n" + tax.Description
                + "\nConfirm within 60 seconds:\n/parcel release confirm " + token);
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Land release rejected: " + ex.Message) : FactionOperationResult.Error("Land release rejected: " + ex.Message); }
    }
    public FactionOperationResult ReleaseAll(Caller caller, string[] p)
    {
        try
        {
            string actor = caller.Player?.PlayerUID ?? "server";
            if (p.Length == 2 && p[0] == "confirm")
            {
                if (!wholeReleases.TryGetValue(actor, out var quote)) throw new InvalidOperationException("Request a whole-parcel release preview first.");
                wholeReleases.Remove(actor);
                if (!PreviewConfirmation.Matches(quote.Token, p[1], quote.Expires, now())) throw new InvalidOperationException("Whole-parcel release preview missing or expired.");
                var result = parcels.ReleaseParcel(caller, quote.ParcelId, quote.Parcel, quote.Token, quote.Taxes);
                if (result.Succeeded)
                {
                    ForgetBoundarySelections(quote.ParcelId);
                }
                return result;
            }
            if (p.Length != 1) throw new InvalidOperationException("Use /parcel releaseall <parcel>, then /parcel releaseall confirm <token>.");
            var parcel = parcels.WholeReleaseTarget(caller, p[0]);
            var tax = parcels.PreviewTaxRelease(parcel.Id, null);
            string token = PreviewConfirmation.NewToken();
            wholeReleases[actor] = new(token, parcel.Id, ParcelService.Fingerprint(parcel), tax.Stamp, now().AddSeconds(60));
            return FactionOperationResult.Success($"WHOLE PARCEL RELEASE: '{parcel.Name}' (ID={parcel.Id})\nOwner: {parcels.OwnerDescription(parcel)} | Dimension: {parcel.DimensionId}\n"
                + $"All {parcel.Subplots.Count} subplot(s), {parcel.Area} square blocks, will return to wilderness.\nCoordinates relative to world spawn:\n"
                + string.Join("\n", parcel.Subplots.Select(plot => $"{plot.Id}: {Bounds(plot, parcel.DimensionId)} - {plot.Area} square blocks"))
                + "\nThis deletes the entire parcel record, its applied rules and native protection. No archived parcel geometry and no refund. Server audit logs and payment evidence are retained."
                + "\n" + tax.Description
                + "\nConfirm within 60 seconds:\n/parcel releaseall confirm " + token);
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired("Whole parcel release rejected: " + ex.Message) : FactionOperationResult.Error("Whole parcel release rejected: " + ex.Message); }
    }
    internal void StartCommandSessions()
    {
        api.Event.PlayerDisconnect += OnDisconnect;
    }

    private void OnDisconnect(IServerPlayer player) { selections.Remove(player.PlayerUID); releases.Remove(player.PlayerUID); wholeReleases.Remove(player.PlayerUID); subdivisions.Remove(player.PlayerUID); assemblies.Remove(player.PlayerUID); }
    public void Dispose() { api.Event.PlayerDisconnect -= OnDisconnect; selections.Clear(); releases.Clear(); wholeReleases.Clear(); subdivisions.Clear(); assemblies.Clear(); }
}
