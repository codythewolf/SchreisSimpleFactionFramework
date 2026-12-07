using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class InfluenceService : IDisposable
{
    private sealed record Quote(string Id, string Actor, string FactionId, string Kind, string InfluenceId, string Name, int Reach,
        string Basis, string Catalogue, InfluenceMarker? Marker, string? Ledger, string? Grant, DateTimeOffset Expires, TextCommandCallingArgs? RemovalRequest = null, Action<FactionOperationResult>? RemovalCallback = null);
    private sealed class Requirements
    {
        public Dictionary<string, long> Items = new(StringComparer.Ordinal);
        public Dictionary<string, long> Money = new(StringComparer.Ordinal);
        public bool Authorization;
        public List<string> Conditions = new();
        public List<CurrencyCost> Costs => Money.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new CurrencyCost { CurrencyId = p.Key, BaseUnits = p.Value }).ToList();
    }
    private readonly ICoreServerAPI api;
    private readonly FactionTypeService types;
    private readonly FactionService factions;
    private readonly ParcelService parcels;
    private readonly CurrencyService currency;
    private readonly EconomyService? economy;
    private readonly JournalGameplayFees? fees;
    private readonly JournalTaxCommands? journalTaxes;
    private readonly Func<DateTimeOffset> now;
    private readonly HashSet<string> removalConsent = new(StringComparer.Ordinal);
    internal FactionRemovalService? Removal { get; set; }
    private readonly PreviewStore<Quote> quotes = new(q => q.Expires, q => q.Id, q => q.Actor);
    public InfluenceService(ICoreServerAPI api, FactionTypeService types, FactionService factions, ParcelService parcels, CurrencyService currency, EconomyService economy, Func<DateTimeOffset>? now = null)
        : this(api, types, factions, parcels, currency, economy, null, null, now) { }
    internal InfluenceService(ICoreServerAPI api, FactionTypeService types, FactionService factions, ParcelService parcels, CurrencyService currency,
        JournalGameplayFees fees, JournalTaxCommands? journalTaxes = null, Func<DateTimeOffset>? now = null)
        : this(api, types, factions, parcels, currency, null, fees, journalTaxes, now) { }
    private InfluenceService(ICoreServerAPI api, FactionTypeService types, FactionService factions, ParcelService parcels, CurrencyService currency,
        EconomyService? economy, JournalGameplayFees? fees, JournalTaxCommands? journalTaxes, Func<DateTimeOffset>? now)
    {
        this.api = api; this.types = types; this.factions = factions; this.parcels = parcels; this.currency = currency;
        this.economy = economy; this.fees = fees; this.journalTaxes = journalTaxes; this.now = now ?? (() => DateTimeOffset.UtcNow);
    }
    private string CatalogueFingerprint => fees?.CatalogueFingerprint ?? currency.Fingerprint;
    private CurrencyDefinition ResolveCurrency(string tag) => fees == null ? currency.Resolve(tag) : fees.ResolveCurrency(tag);
    private string FormatCurrency(string tag, long amount) => fees == null ? currency.FormatAmount(tag, amount) : fees.FormatAmount(tag, amount);

    private static T Copy<T>(T v) => EconomyService.Copy(v);
    private static string Actor(Caller c) => c.Player?.PlayerUID ?? (c.HasPrivilege(Privilege.controlserver) ? "server" : throw new InvalidOperationException("An identified player is required."));
    private FactionWorldData World() => factions.InfluenceSnapshot();
    private FactionRecord Faction(string value) => World().Factions.FirstOrDefault(f => f.Id == value || f.Name.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("Unknown faction.");
    private InfluenceSettings Settings(FactionRecord f)
    {
        if (!types.TryGetType(f.TypeId, out var type) || !type.Enabled) throw new InvalidOperationException("Faction type is unavailable.");
        var settings = type.Influence?.Copy() ?? InfluenceSettings.Defaults(f.TypeId); settings.Validate(); return settings;
    }
    private static InfluenceRecord Find(FactionWorldData world, string faction, string value) => world.Influence.Records.FirstOrDefault(r => r.FactionId == faction && (r.Id == value || r.Name.Equals(value, StringComparison.OrdinalIgnoreCase)))
        ?? throw new InvalidOperationException("Unknown SoI name or ID for this faction.");
    private void Authority(Caller c, FactionRecord f, string kind)
    {
        if (kind == "grants")
        {
            if (!c.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Server administrator privilege required.");
            return;
        }
        FactionAuthorization.RequireAvailable(f);
        if (kind == "dissolve")
        { if (!c.HasPrivilege(Privilege.controlserver) && f.LeaderUid != Actor(c)) throw new InvalidOperationException("Only Leader or administrator may dissolve this faction."); return; }
        if (fees?.IsDissolving(f.Id) ?? World().Economy.Ledgers.Any(l => l.OwnerKind == "faction" && l.OwnerId == f.Id && l.Dissolution != null))
            throw new InvalidOperationException("Faction treasury is reserved for dissolution.");
        bool admin = c.HasPrivilege(Privilege.controlserver);
        if (kind is "grant" or "revokegrant" or "correctage" or "updatereach")
        { if (!admin) throw new InvalidOperationException("Server administrator privilege required."); return; }
        var permission = kind switch { "found" => FactionPermission.FoundSoI, "relocate" => FactionPermission.RelocateSoI, "delete" => FactionPermission.DeleteSoI,
            "disable" => FactionPermission.DisableSoI, "activate" => FactionPermission.ReactivateSoI, _ => throw new InvalidOperationException("Unknown influence operation.") };
        FactionAuthorization.RequirePermission(f, c, permission);
    }
    private string Basis(FactionRecord f, InfluenceSettings settings) => JsonSerializer.Serialize(new { Faction = f, Settings = settings,
        Records = World().Influence.Records.Where(r => r.FactionId == f.Id).ToArray(), Shortages = World().Influence.Shortages.Where(s => s.FactionId == f.Id).ToArray(), FullMembers = factions.MembershipModel().Beneficiaries(f.Id).Count });
    private static long Whole(decimal value) => checked((long)decimal.Ceiling(value));
    private ParcelTaxCollectionBill[] OutstandingTaxes(string faction)
    {
        long day = (long)Math.Floor(api.World.Calendar.TotalDays);
        return economy?.OutstandingFactionTaxes(parcels, day, faction) ?? parcels.PayableJournalTaxes(day, includePendingCreditors: true)
            .Where(bill => bill.PayerKind == "faction" && bill.PayerId == faction).ToArray();
    }
    private Requirements Evaluate(FactionRecord f, InfluenceSettings settings, string kind)
    {
        var world = World(); var own = world.Influence.Records.Where(r => r.FactionId == f.Id).ToArray();
        if (kind == "found" && own.Length >= settings.MaximumOwned) throw new InvalidOperationException("Maximum owned SoIs reached, including disabled records.");
        int full = factions.MembershipModel().Beneficiaries(f.Id).Count;
        if (kind is "found" or "activate")
        {
            if (OutstandingTaxes(f.Id).Length > 0)
                throw new InvalidOperationException("Settle the faction's unpaid taxes before founding or reactivating SoIs.");
            long needed = InfluenceMaintenanceRules.RequiredMembers(settings, own.Count(r => r.Active) + 1);
            if (full < needed) throw new InvalidOperationException($"Resulting active count needs {needed} effective full members; currently {full}.");
        }
        var result = new Requirements();
        foreach (var rule in kind == "found" ? settings.Founding : kind == "relocate" ? settings.Relocation : new List<InfluenceRule>())
        {
            var value = rule.Evaluate(own.Length); if (value == null) continue;
            long quantity = Whole(value.Value); string reference = rule.Type.Reference ?? "";
            switch (rule.Type.Kind)
            {
                case InfluenceRuleKind.EffectiveMembers:
                    if (full < quantity) throw new InvalidOperationException($"Founding requires {quantity} effective full members; currently {full}.");
                    result.Conditions.Add("Effective full membership condition met: " + quantity); break;
                case InfluenceRuleKind.FactionAgeDays:
                    double age = api.World.Calendar.TotalDays - f.Age!.SinceGameDays;
                    if (!double.IsFinite(age) || age < 0) throw new RecoveryRequiredException("Game calendar precedes the recorded faction age; review calendar/age evidence.");
                    if ((decimal)age < value.Value) throw new InvalidOperationException($"Faction requires {value.Value} in-game days of tracked age; currently {age:0.###}.");
                    result.Conditions.Add("Faction age condition met: " + value.Value + " in-game days"); break;
                case InfluenceRuleKind.LedgerBalance:
                    ResolveCurrency(reference);
                    long balance = fees?.FactionBalance(f.Id, reference)
                        ?? world.Economy.Ledgers.FirstOrDefault(l => l.OwnerKind == "faction" && l.OwnerId == f.Id)?.Currencies.FirstOrDefault(h => h.Tag == reference)?.Value ?? 0;
                    if (balance < quantity) throw new InvalidOperationException("Faction ledger does not meet the pre-payment minimum balance condition for " + reference + ".");
                    result.Conditions.Add("Pre-payment ledger balance condition met: " + FormatCurrency(reference, quantity)); break;
                case InfluenceRuleKind.AdminAuthorization: result.Authorization = true; break;
                case InfluenceRuleKind.ItemCost:
                    if (api.World.GetItem(new AssetLocation(reference)) == null) throw new InvalidOperationException("Unknown SoI item cost: " + reference);
                    if (quantity > 0) result.Items[reference] = checked(result.Items.GetValueOrDefault(reference) + quantity); break;
                case InfluenceRuleKind.CurrencyCost:
                    ResolveCurrency(reference);
                    if (quantity > 0) result.Money[reference] = checked(result.Money.GetValueOrDefault(reference) + quantity); break;
            }
        }
        if (result.Costs.Count > 64 || result.Costs.Any(c => c.BaseUnits > CurrencyMath.MaxValue) || result.Items.Values.Any(n => n > CurrencyMath.MaxValue)) throw new InvalidOperationException("Combined SoI cost exceeds the technical value/currency-count limit.");
        return result;
    }
    private InfluenceGrant? Grant(string faction, bool required)
    {
        if (!required) return null;
        return World().Influence.Grants.Where(g => g.FactionId == faction && g.State == "unused" && (g.ExpiresUtc == null || g.ExpiresUtc > now()))
            .OrderBy(g => g.ExpiresUtc ?? DateTimeOffset.MaxValue).ThenBy(g => g.IssuedUtc).ThenBy(g => g.Id, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new InvalidOperationException("This foundation requires a valid unused administrator grant.");
    }
    private InfluenceMarker Marker(Caller caller, FactionRecord f, InfluenceSettings settings, int reach, string? except)
    {
        var marker = InfluenceMarker.Resolve(api, caller.Player ?? throw new InvalidOperationException("Target a sign/plaque as a player."), settings);
        var record = new InfluenceRecord { Dimension = marker.Dimension, X = marker.X, Y = marker.Y, Z = marker.Z, Reach = reach };
        record.ValidateBounds(api.WorldManager.MapSizeX, api.WorldManager.MapSizeY, api.WorldManager.MapSizeZ);
        if (World().Influence.Records.Any(r => r.FactionId == f.Id && r.Id != except && r.Dimension == marker.Dimension && r.X == marker.X && r.Z == marker.Z))
            throw new InvalidOperationException("This faction already owns an SoI at that horizontal origin, including disabled records.");
        var parcel = parcels.At(marker.Dimension, marker.X, marker.Z);
        if (parcel != null && (parcel.OwnerKind != "faction" || parcel.OwnerId != f.Id)) throw new InvalidOperationException("The supporting origin block must be on faction-owned land or wilderness; registered unowned parcels are not wilderness.");
        if (parcel != null && parcels.ProtectionStatus(parcel.Id).StartsWith("blocked:", StringComparison.Ordinal)) throw new InvalidOperationException("Origin parcel protection needs review.");
        return marker;
    }
    private CurrencyInventoryPlan Inventory(IPlayer player, Requirements requirements, string? ledger)
    {
        if (fees == null) currency.Journal.EnsureReady(player);
        else fees.RequireInventory(player);
        var plan = new CurrencyInventoryPlan(api.World); plan.Include(player);
        foreach (var item in requirements.Items) plan.Deduct(player, s => s.Item?.Code.ToString() == item.Key, item.Value);
        if (ledger == null)
        {
            var costs = requirements.Costs;
            if (costs.Count > 1)
            {
                var definitions = costs.Select(c => ResolveCurrency(c.CurrencyId)).ToArray();
                bool Ambiguous(ItemStack stack) => definitions.Count(d => d.Items.Any(i => CurrencyService.Matches(i, stack))) > 1;
                if (plan.Count(player, Ambiguous) > 0 || definitions.SelectMany(d => d.Items).Any(i => Ambiguous(currency.CreateStack(i))))
                    throw new InvalidOperationException("Selected currencies have ambiguous physical coin definitions; configure distinct currency identities or use their tagged ledger holdings.");
            }
            foreach (var cost in costs)
            {
                if (fees == null) currency.Prepare(plan, player, cost);
                else fees.PrepareWallet(plan, player, cost);
            }
        }
        return plan;
    }
    private string Describe(InfluenceRecord r)
    {
        var a = new BlockPos(r.X, r.Y, r.Z, r.Dimension).ToLocalPosition(api);
        return $"{r.Name} (ID={r.Id}) | {(r.Active ? "active" : "disabled")} | Reach: {r.Reach} | Area: {r.Area} blocks\n"
            + $"Origin support: [X: {a.X}, Y: {a.Y}, Z: {a.Z}] | Bounds: X {a.X - r.Reach}..{a.X + r.Reach - 1}, Z {a.Z - r.Reach}..{a.Z + r.Reach - 1} | Dimension: {r.Dimension}";
    }
    public FactionOperationResult Handle(Caller caller, string factionReference, string[] arguments)
    {
        try
        {
            string actor = Actor(caller);
            if (arguments.FirstOrDefault() == "history") return History(caller, factionReference, arguments);
            var f = Faction(factionReference);
            quotes.Prune(now());
            string kind = arguments.FirstOrDefault() ?? "";
            if (arguments is ["confirm", var replay]
                && (fees?.Replay(caller, replay, f.Id, now()) ?? economy?.RecordedFee(replay, actor, "influence", factionId: f.Id)) is { } recorded)
                return recorded;
            if (kind is "found" or "activate" or "disable" or "delete" or "relocate" or "confirm")
            {
                if (factions.BillingRestrictions is { } billing && billing.FactionIds.Contains(f.Id))
                    throw new InvalidOperationException(TransactionService.BillingMessage(billing));
                if (factions.PendingBilling == null && parcels.TaxScheduler?.Synchronize() == false && (factions.TracksInfluenceUpkeep || parcels.HasActiveTaxPolicies))
                    throw new RecoveryRequiredException("Wait for scheduled SoI billing to finish before changing influence.");
            }
            if (kind == "cancel" && arguments.Length == 1) { quotes.Remove(actor); return FactionOperationResult.Success("SoI preview cancelled."); }
            if (kind == "confirm" && arguments.Length == 2)
            {
                if (!quotes.TryMatchShort(actor, arguments[1], actor, now(), out var quote) || quote.FactionId != f.Id) throw new InvalidOperationException("Preview missing, expired or belongs to another caller/faction.");
                quotes.Remove(actor); return Confirm(caller, quote);
            }
            if (kind == "list" && arguments.Length == 1)
                return FactionOperationResult.Success("SoIs for " + f.Name + ":\n" + (string.Join("\n", World().Influence.Records.Where(r => r.FactionId == f.Id).Select(Describe)) is string list && list.Length > 0 ? list : "none"));
            if (kind == "upkeep") return fees == null ? HandleUpkeep(caller, f, arguments[1..])
                : journalTaxes?.Upkeep(caller, f.Id, arguments) ?? FactionOperationResult.Error("Journal upkeep commands are unavailable.");
            if (kind == "info" && arguments.Length == 2)
            {
                var r = Find(World(), f.Id, arguments[1]); string message = "Faction: " + f.Name + "\n" + Describe(r);
                if (caller.HasPrivilege(Privilege.controlserver) || InfluencePermissions.All.Any(p => FactionRanks.Has(f, actor, p)))
                    message += $"\nOwned: {World().Influence.Records.Count(s => s.FactionId == f.Id)} | Active: {World().Influence.Records.Count(s => s.FactionId == f.Id && s.Active)} | Founded day: {r.FoundedGameDays:0.###}\nState reason: {r.StateReason}\nFaction age {f.Age!.Source} since game day {f.Age.SinceGameDays:0.###}.\n" + MaintenanceSummary(f);
                if ((caller.HasPrivilege(Privilege.controlserver) || FactionRanks.Has(f, actor, FactionPermission.LedgerView))
                    && r.StateReason is FactionService.TaxSuspension or FactionService.UpkeepSuspension)
                {
                    var debt = OutstandingTaxes(f.Id).Select(b => b.CycleId)
                        .Concat(factions.OutstandingUpkeep(f.Id).Where(b => b.InfluenceId == r.Id).Select(b => b.Id)).ToArray();
                    message += debt.Length == 0 ? "\nPaid. Waiting for membership capacity." : "\nBlocking bills: " + string.Join(", ", debt.Select(BillReference.Alias));
                }
                return FactionOperationResult.Success(message);
            }
            if (kind == "maintenance" && arguments.Length == 1)
            {
                if (!caller.HasPrivilege(Privilege.controlserver) && !InfluencePermissions.All.Any(p => FactionRanks.Has(f, actor, p)))
                    throw new InvalidOperationException("A direct SoI management permission is required to inspect maintenance.");
                return FactionOperationResult.Success(MaintenanceSummary(f));
            }
            if (kind == "config" && arguments.Length == 1)
            {
                if (!caller.HasPrivilege(Privilege.controlserver) && !InfluencePermissions.All.Any(p => FactionRanks.Has(f, actor, p)))
                    throw new InvalidOperationException("A direct SoI management permission is required to inspect configuration.");
                var configuration = Settings(f);
                var lines = new List<string> { $"SoI configuration: {f.Name} | Reach: {configuration.Reach} | Maximum owned: {configuration.MaximumOwned}",
                    "Marker families: " + string.Join(", ", configuration.MarkerFamilies),
                    $"Membership grace: {configuration.MembershipGraceDaysRealTime} real days for future shortages; existing deadlines remain unchanged." };
                foreach (var group in new[] { ("Founding", configuration.Founding), ("Relocation", configuration.Relocation), ("Maintenance", configuration.Maintenance) })
                {
                    lines.Add(group.Item1 + " rules:");
                    if (group.Item2.Count == 0) lines.Add("none");
                    foreach (var rule in group.Item2)
                    {
                        bool maintenance = group.Item1 == "Maintenance";
                        string reference = rule.Type.Reference == null ? "" : " " + rule.Type.Reference;
                        lines.Add($"{rule.Type.Kind}{reference} | Base: {rule.BaseValue} | Increment: {rule.Increment ?? "none"} | "
                            + (maintenance ? "Active floor: " + rule.MinimumActiveCount : "Owned bounds: " + (rule.WhenTotalSoiIs ?? "[0:]")));
                        lines.Add(string.Join("; ", Enumerable.Range(maintenance ? 1 : 0, 3).Select(n =>
                        {
                            decimal? value = rule.Evaluate(n, maintenance);
                            return (maintenance ? "A=" : "O=") + n + ": " + (value == null ? "not applicable" : rule.Type.Kind == InfluenceRuleKind.AdminAuthorization ? "grant required"
                                : rule.Type.Kind == InfluenceRuleKind.FactionAgeDays ? value.Value.ToString(CultureInfo.InvariantCulture) : Whole(value.Value).ToString(CultureInfo.InvariantCulture));
                        })));
                    }
                }
                return FactionOperationResult.Success(string.Join("\n", lines));
            }
            if (kind is "grants" or "grant" or "revokegrant" or "age") return Administration(caller, f, arguments);
            var settings = Settings(f); string? source = null; var p = arguments;
            if (kind is "found" or "relocate")
            {
                var options = ParcelPaymentService.Options(arguments); p = options.Arguments; source = options.Source;
            }
            string operation = kind == "reach" ? "updatereach" : kind;
            Authority(caller, f, operation); quotes.Remove(actor);
            InfluenceRecord? existing = null;
            if (kind != "found") existing = Find(World(), f.Id, p.Length > 1 ? p[1] : "");
            if (kind == "found" ? p.Length is < 1 or > 2 : kind == "reach" ? p.Length != 3 : p.Length != 2) throw new InvalidOperationException("Invalid SoI arguments. Use list/info/found/relocate/delete/disable/activate/confirm/cancel.");
            if (kind == "disable" && !existing!.Active && existing.StateReason is not (FactionService.TaxSuspension or FactionService.UpkeepSuspension)
                || kind == "activate" && existing!.Active) throw new InvalidOperationException("The SoI already has that activation state.");
            if (kind == "activate" && factions.OutstandingUpkeep(f.Id).Any(c => c.InfluenceId == existing!.Id))
                throw new InvalidOperationException("Settle this SoI's unpaid upkeep before reactivating it.");
            int reach = kind == "found" ? settings.Reach : kind == "reach" ? int.Parse(p[2], NumberStyles.None, CultureInfo.InvariantCulture) : existing!.Reach;
            string name = existing?.Name ?? (p.Length == 2 ? ParcelWorldData.ValidateName(p[1]) : GeneratedName(f.Id));
            if (kind == "found" && World().Influence.Records.Any(r => r.FactionId == f.Id && (r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || r.Id.Equals(name, StringComparison.OrdinalIgnoreCase)))) throw new InvalidOperationException("Choose an unused name that does not shadow another SoI ID.");
            var requirements = Evaluate(f, settings, kind); var grant = Grant(f.Id, requirements.Authorization);
            var marker = kind is "found" or "relocate" ? Marker(caller, f, settings, reach, existing?.Id) : null;
            if (kind == "reach") { var resized = Copy(existing!); resized.Reach = reach; resized.ValidateBounds(api.WorldManager.MapSizeX, api.WorldManager.MapSizeY, api.WorldManager.MapSizeZ); }
            string token = PreviewConfirmation.NewToken();
            string? ledger = source == null ? null : FundingLedger(caller, source, requirements, token);
            if (kind is "found" or "relocate") Inventory(caller.Player ?? throw new InvalidOperationException("Founding and relocation require a player."), requirements, ledger);
            quotes[actor] = new(token, actor, f.Id, operation, existing?.Id ?? Guid.NewGuid().ToString("N"), name, reach, Basis(f, settings), CatalogueFingerprint, marker, ledger, grant?.Id, now().AddSeconds(60));
            string details = marker == null ? Describe(existing!) : Describe(new() { Id = quotes[actor].InfluenceId, Name = name, Dimension = marker.Dimension, X = marker.X, Y = marker.Y, Z = marker.Z, Reach = reach, Active = existing?.Active ?? true });
            string payment = ledger == null ? "carried inventory" : economy?.ParcelSourceDescription(caller, ledger) ?? "ledger " + ledger;
            return FactionOperationResult.Success($"SoI {kind} preview | Faction: {f.Name}\n{details}\nPayment source: {payment}\n"
                + "Item costs: " + (requirements.Items.Count == 0 ? "none" : string.Join(", ", requirements.Items.Select(i => i.Value + " x " + i.Key)))
                + "\nCurrency costs: " + (requirements.Costs.Count == 0 ? "none" : string.Join(", ", requirements.Costs.Select(c => FormatCurrency(c.CurrencyId, c.BaseUnits))))
                + "\n" + string.Join("\n", requirements.Conditions) + (grant == null ? "" : $"\nGrant: {RecordAlias.Format(RecordAlias.SoIGrant, grant.Id)} (ID={grant.Id}) | Expiry UTC: {grant.ExpiresUtc?.ToString("O") ?? "none"}")
                + (kind == "delete" ? "\nDeleting this SoI waives its unpaid upkeep bills. Paid history is retained." : "")
                + PreviewConfirmation.Prompt($"/faction soi {FactionCommandArguments.Quote(f.Name)} confirm ", token));
        }
        catch (Exception ex) { return Failure(ex); }
    }
    private string GeneratedName(string faction)
    { for (int i = 1; ; i++) { string name = "Influence " + i; if (!World().Influence.Records.Any(r => r.FactionId == faction && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return name; } }
    private static FactionOperationResult Failure(Exception e) => RecoveryRequiredException.Contains(e) ? FactionOperationResult.RecoveryRequired("SoI outcome requires review: " + e.Message) : FactionOperationResult.Error("SoI operation rejected: " + e.Message);

    private string MaintenanceSummary(FactionRecord faction)
    {
        var data = World().Influence; var settings = Settings(faction);
        int full = factions.MembershipModel().Beneficiaries(faction.Id).Count;
        int active = data.Records.Count(r => r.FactionId == faction.Id && r.Active);
        long required = InfluenceMaintenanceRules.RequiredMembers(settings, active);
        var shortage = data.Shortages.SingleOrDefault(s => s.FactionId == faction.Id);
        return $"SoI maintenance: {faction.Name}\nEffective full members: {full} | Active SoIs: {active} | Required: {required}\n"
            + (shortage == null ? full >= required ? "Shortage: none." : "Shortage: awaiting maintenance evaluation."
                : $"Shortage: {shortage.Id} | Reason: {shortage.Reason}\nStarted UTC: {shortage.StartedUtc:O} | Deadline UTC: {shortage.DeadlineUtc:O} | Original grace: {shortage.GraceDays} real days.")
            + "\nExpired membership shortages disable the newest-founded active SoIs. A manager can reactivate them when membership supports the resulting count.";
    }

    private FactionOperationResult History(Caller caller, string reference, string[] arguments)
    {
        var world = World();
        var faction = world.Factions.FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase));
        bool admin = caller.HasPrivilege(Privilege.controlserver);
        if (faction == null && !(admin && Guid.TryParseExact(reference, "N", out _))) throw new InvalidOperationException("Unknown faction; administrators may inspect a deleted faction by its stable ID.");
        if (!admin && !FactionRanks.Has(faction!, Actor(caller), FactionPermission.ReadAudit)) throw new InvalidOperationException("Your direct faction rank cannot read SoI audit history.");
        int page = 1;
        if (arguments.Length > 2 || arguments.Length == 2 && (!int.TryParse(arguments[1], NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1))
            throw new InvalidOperationException("Use history [positivePage].");
        string id = faction?.Id ?? reference;
        var operations = world.Influence.Operations.Where(o => o.FactionId == id).Reverse().ToArray();
        var lines = new List<string> { $"SoI audit: {faction?.Name ?? id} | Page: {page} | Events: {operations.Length}" };
        lines.AddRange(operations.Skip(checked((page - 1) * 10)).Take(10).Select(o => $"{o.Utc:O} | {o.Kind} | Actor: {PlayerDisplayName.Actor(api, o.Actor)} | SoI: {o.InfluenceId ?? "none"} | Game day: {o.GameDays:0.###} | Operation: {o.Id}"));
        if (lines.Count == 1) lines.Add("No events on this page.");
        return FactionOperationResult.Success(string.Join("\n", lines));
    }

    private string FundingLedger(Caller caller, string reference, Requirements requirements, string operation)
        => fees?.ResolveLedger(caller, reference, requirements.Costs, operation).Id
            ?? economy!.InfluenceSource(caller, reference, requirements.Costs).Id;

    private Requirements Recheck(Caller caller, Quote quote, bool checkLedger = true)
    {
        var f = Faction(quote.FactionId); var settings = Settings(f); Authority(caller, f, quote.Kind);
        if (PreviewConfirmation.IsExpired(quote.Expires, now()) || (quote.Kind == "dissolve" ? RemovalBasis(f, settings) : Basis(f, settings)) != quote.Basis || CatalogueFingerprint != quote.Catalogue) throw new InvalidOperationException("SoI/faction/configuration/currency changed or preview expired. Request a new preview.");
        if (quote.Marker != null && Marker(caller, f, settings, quote.Reach, quote.Kind == "relocate" ? quote.InfluenceId : null) != quote.Marker)
            throw new InvalidOperationException("Selected marker or supporting block changed after preview.");
        var requirements = Evaluate(f, settings, quote.Kind);
        if (requirements.Authorization)
        {
            var grant = World().Influence.Grants.FirstOrDefault(g => g.Id == quote.Grant && g.FactionId == f.Id && g.State == "unused" && (g.ExpiresUtc == null || g.ExpiresUtc > now()));
            if (grant == null) throw new InvalidOperationException("Selected founding grant expired, was revoked or was already used. Request a new preview.");
        }
        if (checkLedger && quote.Ledger != null) _ = FundingLedger(caller, quote.Ledger, requirements, quote.Id);
        return requirements;
    }
    private FactionOperationResult Confirm(Caller caller, Quote quote)
    {
        var requirements = Recheck(caller, quote);
        if (quote.Kind == "dissolve")
        {
            WithDissolutionConsent(caller, quote.FactionId, () => (Removal ?? throw new InvalidOperationException("Faction removal service unavailable.")).Remove(quote.RemovalRequest!, Faction(quote.FactionId).Name, quote.RemovalCallback!));
            return FactionOperationResult.Success("Confirmed faction dissolution requested; its removal callback will report the final outcome.");
        }
        if (quote.Kind is not ("found" or "relocate")) return Commit(caller, quote, requirements);
        var player = caller.Player ?? throw new InvalidOperationException("This transaction needs its player inventory.");
        var inventory = Inventory(player, requirements, quote.Ledger);
        if (fees != null)
            return fees.Execute(caller, quote.Id, quote.Kind == "found" ? GameplayFeeKind.FoundInfluence : GameplayFeeKind.RelocateInfluence,
                quote.InfluenceId, quote.FactionId, quote.Ledger, requirements.Costs, inventory,
                () => Commit(caller, quote, requirements, fees.ReceiptHash(quote.Id)), now());
        var fee = new ConditionalFee("influence", quote.InfluenceId, requirements.Costs.ToList(), quote.Ledger, quote.FactionId);
        return economy!.ExecuteFee(player, quote.Id, fee, $"SoI {quote.Kind}; faction {quote.FactionId}; area {quote.InfluenceId}.",
            inventory, () => Commit(caller, quote, requirements));
    }
    private FactionOperationResult Commit(Caller caller, Quote quote, Requirements requirements, string? journalOrder = null)
    {
        try
        {
            Recheck(caller, quote, checkLedger: journalOrder == null); var next = World(); var data = next.Influence;
            if (data.Operations.Any(o => o.Id == quote.Id)) throw new InvalidOperationException("This SoI operation already completed.");
            var before = quote.Kind == "found" ? null : Copy(Find(next, quote.FactionId, quote.InfluenceId));
            InfluenceRecord record;
            if (quote.Kind == "found")
            {
                var marker = quote.Marker!;
                record = new() { Id = quote.InfluenceId, FactionId = quote.FactionId, Name = quote.Name, Dimension = marker.Dimension, X = marker.X, Y = marker.Y, Z = marker.Z,
                    Reach = quote.Reach, FoundedGameDays = api.World.Calendar.TotalDays, FoundedSequence = checked(++data.Sequence), Active = true, StateReason = "founded" };
                data.Records.Add(record);
            }
            else
            {
                record = Find(next, quote.FactionId, quote.InfluenceId);
                if (quote.Kind == "activate" && factions.OutstandingUpkeep(quote.FactionId).Any(c => c.InfluenceId == record.Id))
                    throw new InvalidOperationException("Settle this SoI's unpaid upkeep before reactivating it.");
                switch (quote.Kind)
                {
                    case "relocate": record.X = quote.Marker!.X; record.Y = quote.Marker.Y; record.Z = quote.Marker.Z; record.Dimension = quote.Marker.Dimension; break;
                    case "updatereach": record.Reach = quote.Reach; break;
                    case "delete": data.Records.Remove(record); break;
                    case "disable": record.Active = false; record.StateReason = "manually disabled"; break;
                    case "activate": record.Active = true; record.StateReason = "manually reactivated"; break;
                }
            }
            if (quote.Grant != null) { var grant = data.Grants.Single(g => g.Id == quote.Grant); grant.State = "consumed"; grant.OperationId = quote.Id; }
            if (quote.Ledger != null && journalOrder == null) economy!.DebitInfluence(next, caller, quote.Ledger, requirements.Costs, quote.Id, quote.InfluenceId);
            string payment = journalOrder == null
                ? JsonSerializer.Serialize(new { Costs = requirements.Costs, Ledger = quote.Ledger })
                : JsonSerializer.Serialize(new InfluencePaymentEvidence { Costs = requirements.Costs, Ledger = quote.Ledger, JournalOrder = journalOrder });
            AddOperation(next, quote.Id, quote.Kind, quote.FactionId, quote.InfluenceId, Actor(caller), JsonSerializer.Serialize(new { Name = record.Name,
                Before = before, After = quote.Kind == "delete" ? null : record,
                Payment = payment, Grant = quote.Grant }));
            return Save(next, $"SoI {quote.Kind} completed: '{record.Name}' (ID={record.Id}). Operation: {quote.Id}");
        }
        catch (Exception ex) { return Failure(ex); }
    }
    private void AddOperation(FactionWorldData next, string id, string kind, string faction, string? influence, string actor, string details)
    {
        next.Influence.Operations.Add(new() { Id = id, Kind = kind, FactionId = faction, InfluenceId = influence, Actor = actor, Utc = now(), GameDays = api.World.Calendar.TotalDays, Details = details });
        next.Influence.Revision = checked(next.Influence.Revision + 1);
    }
    private FactionOperationResult Save(FactionWorldData next, string message)
    {
        var result = factions.CommitInfluence(next); if (!result.Succeeded) return result;
        try { api.Logger.Notification("{0}", "[FactionFramework] " + message); } catch { /* World evidence already committed. */ }
        return FactionOperationResult.Success(message);
    }
    private FactionOperationResult Administration(Caller caller, FactionRecord f, string[] p)
    {
        string kind = p[0] == "age" ? "correctage" : p[0]; Authority(caller, f, kind);
        var utc = now();
        if (kind == "grants" && p.Length == 1) return FactionOperationResult.Success(string.Join("\n",
            World().Influence.Grants.Where(g => g.FactionId == f.Id)
                .Select(g => $"{g.Id}: {(g.State == "unused" && g.ExpiresUtc <= utc ? "expired" : g.State)} | Alias: {RecordAlias.Format(RecordAlias.SoIGrant, g.Id)} | Issued UTC: {g.IssuedUtc:O} | Expires UTC: {g.ExpiresUtc?.ToString("O") ?? "none"} | Operation: {g.OperationId ?? "none"}")));
        var next = World(); string id = Guid.NewGuid().ToString("N"); string details;
        if (kind == "grant" && p.Length is 1 or 2)
        {
            DateTimeOffset? expiry = p.Length == 1 ? null : utc.Add(ParseDuration(p[1]));
            var grant = new InfluenceGrant { Id = Guid.NewGuid().ToString("N"), FactionId = f.Id, Issuer = Actor(caller), IssuedUtc = utc, ExpiresUtc = expiry };
            next.Influence.Grants.Add(grant); details = $"Grant {grant.Id}; expires UTC {expiry?.ToString("O") ?? "none"} | Alias: {RecordAlias.Format(RecordAlias.SoIGrant, grant.Id)}";
        }
        else if (kind == "revokegrant" && p.Length == 2)
        {
            string grantId = RecordAlias.Resolve(RecordAlias.SoIGrant, p[1], next.Influence.Grants.Select(g => g.Id));
            var grant = next.Influence.Grants.SingleOrDefault(g => g.Id == grantId && g.FactionId == f.Id && g.State == "unused"
                && (g.ExpiresUtc == null || g.ExpiresUtc > utc)) ?? throw new InvalidOperationException("Choose an unused, unexpired grant of this faction.");
            grant.State = "revoked"; grant.OperationId = id; details = "Revoked grant " + grant.Id;
        }
        else if (kind == "correctage" && p.Length == 3)
        {
            if (!double.TryParse(p[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double day) || !double.IsFinite(day) || day < 0 || day > api.World.Calendar.TotalDays || string.IsNullOrWhiteSpace(p[2]) || p[2].Length > 1000)
                throw new InvalidOperationException("Use age <verifiedFoundingGameDay> <reason>, with a nonfuture game day.");
            next.Factions.Single(r => r.Id == f.Id).Age = new() { SinceGameDays = day, Source = "corrected" }; details = $"Age corrected to game day {day}; reason={p[2]}";
        }
        else throw new InvalidOperationException("Use grants; grant [30m|2h|7d]; revokegrant <aliasOrId>; or age <gameDay> <reason>.");
        AddOperation(next, id, kind, f.Id, null, Actor(caller), details); return Save(next, details);
    }
    public static TimeSpan ParseDuration(string text)
    {
        if (text.Length < 2 || !long.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n < 1) throw new InvalidOperationException("Use a positive duration such as 30m, 2h or 7d.");
        decimal seconds = n * (text[^1] switch { 'm' => 60m, 'h' => 3600m, 'd' => 86400m, _ => throw new InvalidOperationException("Duration units are m, h or d.") });
        if (seconds > (decimal)TimeSpan.MaxValue.TotalSeconds) throw new InvalidOperationException("Grant duration is too large.");
        return TimeSpan.FromSeconds((double)seconds);
    }
    public string DissolutionState(string faction)
    {
        var state = World().Influence;
        var records = state.Records.Where(r => r.FactionId == faction).OrderBy(r => r.Id).ToArray();
        var grants = state.Grants.Where(g => g.FactionId == faction && g.State == "unused").Select(g => g.Id).OrderBy(id => id).ToArray();
        var shortages = state.Shortages.Where(s => s.FactionId == faction).ToArray();
        return records.Length == 0 && grants.Length == 0 && shortages.Length == 0 ? "" : shortages.Length == 0
            ? JsonSerializer.Serialize(new { Records = records, Grants = grants }) : JsonSerializer.Serialize(new { Records = records, Grants = grants, Shortages = shortages });
    }
    public string DissolutionSummary(string faction)
    {
        var state = World().Influence;
        return "\nOwned SoIs removed on completion:\n" + (string.Join("\n", state.Records.Where(r => r.FactionId == faction).Select(Describe)) is string rows && rows.Length > 0 ? rows : "none")
            + "\nUnused founding grants revoked: " + state.Grants.Count(g => g.FactionId == faction && g.State == "unused")
            + "\nOutstanding shortage deadlines cleared: " + state.Shortages.Count(s => s.FactionId == faction)
            + "\nPhysical marker and support blocks remain. Unpaid SoI upkeep is waived on removal.";
    }
    private string RemovalBasis(FactionRecord f, InfluenceSettings settings) => Basis(f, settings) + JsonSerializer.Serialize(World().Economy.Ledgers.FirstOrDefault(l => l.OwnerKind == "faction" && l.OwnerId == f.Id));
    internal bool PreviewRemoval(TextCommandCallingArgs request, FactionRecord f, Action<FactionOperationResult> callback)
    {
        if (f.RemovalPending || DissolutionState(f.Id).Length == 0 || removalConsent.Contains(Actor(request.Caller) + ":" + f.Id)) return false;
        Authority(request.Caller, f, "dissolve"); string token = PreviewConfirmation.NewToken(); string actor = Actor(request.Caller);var settings = Settings(f);
        quotes[actor] = new(token, actor, f.Id, "dissolve", f.Id, f.Name, 0, RemovalBasis(f, settings), CatalogueFingerprint, null, null, null, now().AddSeconds(60), request, callback);
        callback(FactionOperationResult.Success("Faction dissolution preview: " + f.Name + DissolutionSummary(f.Id) + PreviewConfirmation.Prompt($"/faction soi {FactionCommandArguments.Quote(f.Name)} confirm ", token)));
        return true;
    }
    internal void WithDissolutionConsent(Caller caller, string factionReference, Action action)
    { string key = Actor(caller) + ":" + Faction(factionReference).Id;removalConsent.Add(key);try { action(); } finally { removalConsent.Remove(key); } }
    private sealed record UpkeepPaymentQuote(InfluenceUpkeepCycle Bill, BillPaymentConfirmation Confirmation, string Ledger, string Catalogue, DateTimeOffset Expires);
    private readonly PreviewStore<UpkeepPaymentQuote> upkeepQuotes = new(q => q.Expires);

    private FactionOperationResult HandleUpkeep(Caller caller, FactionRecord faction, string[] args)
    {
        string actor = Actor(caller);
        bool admin = caller.HasPrivilege(Privilege.controlserver);
        if (args is [] or ["info"])
        {
            if (!admin && !FactionRanks.Has(faction, actor, FactionPermission.LedgerView))
                throw new InvalidOperationException("LedgerView is required to inspect SoI upkeep bills.");
            var rows = factions.OutstandingUpkeep(faction.Id).Select(b => $"{b.Id} | {b.Name} | {b.Amount} {b.Currency} base units | Due day {b.DueDay} | Alias: {BillReference.Alias(b.Id)}");
            return FactionOperationResult.Success("Unpaid SoI upkeep\n" + (string.Join("\n", rows) is { Length: > 0 } list ? list : "None."));
        }
        if (!admin && !FactionRanks.Has(faction, actor, FactionPermission.LedgerPay))
            throw new InvalidOperationException("LedgerPay is required to pay SoI upkeep.");
        FactionAuthorization.RequireAvailable(faction);
        void RequireTaxesSettled()
        {
            if (OutstandingTaxes(faction.Id).Length != 0)
                throw new InvalidOperationException("Settle the faction's unpaid taxes before paying SoI upkeep.");
        }
        var utc = now();
        upkeepQuotes.Prune(utc);
        if (args is ["confirm", _] or ["confirm", _, _])
        {
            if (!upkeepQuotes.TryGetValue(actor, out var quote) || quote.Bill.FactionId != faction.Id)
                throw new InvalidOperationException("Upkeep payment preview is missing or expired. Request a new preview.");
            if (!quote.Confirmation.Matches(args))
                throw new InvalidOperationException("The bill and quote code or full token must match your current upkeep payment preview.");
            upkeepQuotes.Remove(actor);
            void Revalidate()
            {
                factions.RequireQuotedUpkeep(quote.Bill);
                if (CatalogueFingerprint != quote.Catalogue)
                    throw new InvalidOperationException("Upkeep terms changed. Request a new preview.");
                RequireTaxesSettled();
            }
            Revalidate();
            return economy!.PayTaxFromLedger(caller, quote.Ledger, EconomyService.UpkeepBill(quote.Bill), Revalidate);
        }
        if (args is not ["pay", _, ..] || args.Length is not (2 or 4) || args.Length == 4 && args[2] != "ledger")
            throw new InvalidOperationException("Use /faction soi <faction> upkeep pay <billIdOrAlias> [ledger <source>], then follow the printed confirmation.");
        RequireTaxesSettled();
        string billId = BillReference.Resolve(args[1], factions, parcels);
        var fee = factions.OutstandingUpkeep(faction.Id).SingleOrDefault(b => b.Id == billId)
            ?? throw new InvalidOperationException("Choose an unpaid upkeep bill for this faction.");
        var ledger = economy!.Resolve(caller, args.Length == 4 ? args[3] : "faction:" + faction.Id, EconomyRight.Pay);
        if ((ledger.Currencies.SingleOrDefault(c => c.Tag == fee.Currency)?.Value ?? 0) < fee.Amount)
            throw new InvalidOperationException("The ledger cannot pay the entire upkeep bill.");
        var confirmation = new BillPaymentConfirmation(parcels, fee.Id, PreviewConfirmation.NewToken());
        upkeepQuotes[actor] = new(fee, confirmation, ledger.Id, CatalogueFingerprint, now().AddSeconds(60));
        return FactionOperationResult.Success($"Pay SoI upkeep for '{fee.Name}' | Faction: {faction.Name} | Bill: {BillReference.Alias(fee.Id)}\n"
            + $"Amount: {FormatCurrency(fee.Currency, fee.Amount)} | Source: {economy.ParcelSourceDescription(caller, ledger.Id)}"
            + confirmation.Prompt($"/faction soi {FactionCommandArguments.Quote(faction.Name)} upkeep"));
    }

    public bool IsCurrencyReferenced(string tag) => factions.InfluenceReferencesCurrency(tag);
    public InfluenceWorldData Inspect(Caller caller) { if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Server administrator privilege required."); return World().Influence; }
    internal void StartCommandSessions()
    {
        api.Event.PlayerDisconnect += Disconnect;
    }

    private void Disconnect(IServerPlayer player) { quotes.Remove(player.PlayerUID); upkeepQuotes.Remove(player.PlayerUID); }
    public void Dispose() { api.Event.PlayerDisconnect -= Disconnect; quotes.Clear(); upkeepQuotes.Clear(); }
}
