using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

// Shared fee configuration and inventory planning; workflows retain their own selections and confirmations.
internal sealed class ParcelFeePolicyService
{
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly CurrencyService currency;
    private readonly string configFileName, featureLabel, settingsCommand;
    private ParcelWildernessConfig config = new();
    public bool IsLoaded { get; private set; }
    public string? LoadError { get; private set; }
    public ParcelFeePolicyService(ICoreServerAPI api, ParcelService parcels, CurrencyService currency,
        string configFileName, string featureLabel, string settingsCommand)
    { this.api = api; this.parcels = parcels; this.currency = currency; this.configFileName = configFileName; this.featureLabel = featureLabel; this.settingsCommand = settingsCommand; }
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
    internal void Available()
    {
        if (!IsLoaded || !config.Enabled) throw new InvalidOperationException(featureLabel + " is disabled or unavailable. " + LoadError);
        ValidateConfig(config); parcels.EnsurePurchaseReady();
    }
    private static long Number(string value, long maximum = CurrencyMath.MaxValue) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number)
        && number >= 0 && number <= maximum ? number : throw new InvalidOperationException("Use a nonnegative whole-number value within the supported limit.");
    internal string Money(long value)
    {
        if (config.CurrencyTag == null) return "no currency fee";
        try { return currency.FormatAmount(config.CurrencyTag, value); }
        catch { return $"{value} {config.CurrencyTag} base units (catalogue unavailable)"; }
    }
    internal string Requirements() => config.Requirements.Count == 0 ? "none" : string.Join(", ", config.Requirements.Select(r => $"{r.Quantity} x {r.ItemCode} ({(r.Consume ? "consumed" : "kept")})"));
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
    internal (CurrencyInventoryPlan Plan, CurrencyCost? Cost, CurrencySelection? Payment) PrepareFees(IPlayer player, long area, bool ledger = false)
    {
        Available(); var cost = config.Cost(area); currency.Journal.EnsureReady(player);
        var plan = new CurrencyInventoryPlan(api.World); plan.Include(player);
        foreach (var r in config.Requirements)
        {
            bool Matches(ItemStack stack) => stack.Item?.Code.ToString() == r.ItemCode;
            if (r.Consume) plan.Deduct(player, Matches, r.Quantity); else plan.Reserve(player, Matches, r.Quantity);
        }
        var payment = ledger || cost == null ? null : currency.Prepare(plan, player, cost);
        return (plan, cost, payment);
    }
}
