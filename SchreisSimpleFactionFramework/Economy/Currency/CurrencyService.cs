using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class CurrencyService
{
    public const string ConfigName = "factionframework-currencies.json";
    private readonly ICoreServerAPI api;
    private readonly FactionTypeService types;
    internal System.Func<string, bool>? IsExternallyReferenced { get; set; }
    internal System.Func<CurrencyCatalogue, CurrencyCatalogue, Action, FactionOperationResult>? CommitCatalogue { get; set; }
    internal EconomyService? TransactionEconomy { get; set; }
    private CurrencyCatalogue catalogue = new();
    public bool IsLoaded { get; private set; }
    public CurrencyJournal Journal { get; }
    public CurrencyService(ICoreServerAPI api, FactionTypeService types, FactionService factions)
    { this.api = api; this.types = types; Journal = new CurrencyJournal(api, factions, () => Fingerprint); }
    private CurrencyCatalogue? fingerprintSource;
    private string? fingerprint;
    public string Fingerprint
    {
        get
        {
            if (!ReferenceEquals(fingerprintSource, catalogue))
            {
                fingerprint = JsonSerializer.Serialize(catalogue);
                fingerprintSource = catalogue;
            }
            return fingerprint!;
        }
    }
    public CurrencyCatalogue Snapshot() => JsonSerializer.Deserialize<CurrencyCatalogue>(Fingerprint)!;
    public CurrencyCost? FoundingCost(string typeId) => catalogue.FoundingCosts.TryGetValue(typeId, out var cost)
        ? new CurrencyCost { CurrencyId = cost.CurrencyId, BaseUnits = cost.BaseUnits } : null;

    public FactionOperationResult Load()
    {
        try
        {
            var candidate = ConfigurationInitialization.Read<CurrencyCatalogue>(api, ConfigName, allowInitialize: !IsLoaded);
            Validate(candidate);
            bool upgraded = candidate.SchemaVersion == 1 && (IsLoaded || CommitCatalogue == null);
            if (upgraded) { BackupLegacyCatalogue(); candidate = CurrencyCatalogueMigration.NumericIds(candidate); }
            CurrencyCatalogueMigration.AdvanceCounters(candidate);
            if (IsLoaded) CurrencyCatalogueMigration.ValidateTransition(Snapshot(), candidate);
            bool persisted = false;
            if (CommitCatalogue != null)
            {
                var migration = CommitCatalogue(Snapshot(), candidate, () => { ConfigurationInitialization.Store(api, candidate, ConfigName); persisted = true; });
                if (!migration.Succeeded) return migration;
            }
            if (upgraded && !persisted) ConfigurationInitialization.Store(api, candidate, ConfigName);
            PublishCatalogue(candidate); IsLoaded = true;
            return FactionOperationResult.Success("Currency catalogue loaded.");
        }
        catch (Exception ex) { return FactionOperationResult.Error("Currency catalogue unavailable or reload rejected: " + ex.Message); }
    }

    public FactionOperationResult Edit(Action<CurrencyCatalogue> edit)
    {
        try
        {
            RequireLoaded(); var candidate = Snapshot(); edit(candidate); Validate(candidate);
            CurrencyCatalogueMigration.AdvanceCounters(candidate);
            CurrencyCatalogueMigration.ValidateTransition(Snapshot(), candidate);
            if (CommitCatalogue != null)
            {
                var migration = CommitCatalogue(Snapshot(), candidate, () => ConfigurationInitialization.Store(api, candidate, ConfigName));
                if (!migration.Succeeded) return migration;
            }
            else ConfigurationInitialization.Store(api, candidate, ConfigName);
            PublishCatalogue(candidate);
            return FactionOperationResult.Success("Currency catalogue saved.");
        }
        catch (Exception ex) { return FactionOperationResult.Error("Currency change rejected: " + ex.Message); }
    }
    private void RequireLoaded()
    { if (!IsLoaded) throw new InvalidOperationException("No currency catalogue is loaded. Fix the file and run /currency reload."); }

    private void PublishCatalogue(CurrencyCatalogue candidate)
    {
        // Edit callbacks can retain their draft. Publishing a detached value makes cached fingerprints safe.
        catalogue = JsonSerializer.Deserialize<CurrencyCatalogue>(JsonSerializer.Serialize(candidate))!;
    }

    private void BackupLegacyCatalogue()
    {
        string root = api.GetOrCreateDataPath("ModConfig");
        string source = Path.Combine(root, ConfigName), backup = Path.Combine(root, "factionframework-currencies.v1-backup.json");
        if (File.Exists(source) && !File.Exists(backup)) File.Copy(source, backup);
    }
    internal FactionOperationResult UpgradeCatalogueIds()
    {
        if (catalogue.SchemaVersion == 2) return FactionOperationResult.Success("Catalogue IDs are numeric.");
        try
        {
            var migrated = CurrencyCatalogueMigration.NumericIds(Snapshot()); BackupLegacyCatalogue();
            return Edit(candidate => { candidate.SchemaVersion = migrated.SchemaVersion; candidate.Currencies = migrated.Currencies; });
        }
        catch (Exception ex) { return FactionOperationResult.Error("Catalogue-ID migration rejected: " + ex.Message); }
    }

    private void Validate(CurrencyCatalogue candidate)
    {
        ValidateCatalogue(api.World, candidate, types.IsLoaded ? id => types.TryGetType(id, out _) : null);
        foreach (string removed in catalogue.Currencies.Keys.Except(candidate.Currencies!.Keys))
            if (IsExternallyReferenced?.Invoke(removed) == true) throw new InvalidOperationException("Currency is referenced by an active offer or unsettled credit; clear offers or settle credits first.");
    }

    internal static void ValidateCatalogue(IWorldAccessor world, CurrencyCatalogue candidate, System.Func<string, bool>? knownType)
    {
        var captured = new List<CurrencyItemDefinition>();
        foreach (var currency in candidate.Currencies?.Values ?? Enumerable.Empty<CurrencyDefinition>())
            foreach (var item in currency?.Items ?? Enumerable.Empty<CurrencyItemDefinition>())
            {
                if (item?.CapturedAttributes == null) continue;
                // Legacy entries have no full snapshot; their configured output is the available capture.
                var attributes = item.CapturedAttributes.Count == 0 ? item.OutputAttributes : item.CapturedAttributes;
                var duplicate = captured.FirstOrDefault(other => other.ItemCode == item.ItemCode
                    && EqualCapturedAttributes(world, attributes, other.CapturedAttributes.Count == 0 ? other.OutputAttributes : other.CapturedAttributes));
                if (duplicate != null)
                    throw new InvalidOperationException($"Duplicate currency entry: '{item.ItemCode}' has the same captured attributes and values as '{duplicate.Id}'.");
                captured.Add(item);
            }
        candidate.Validate();
        foreach (var currency in candidate.Currencies!.Values)
            foreach (var item in currency.Items)
            {
                var stack = CreateStack(world, item);
                if (!Matches(item, stack)) throw new InvalidOperationException("Output does not match its denomination.");
                foreach (var attr in item.IdentityAttributes.Concat(item.OutputAttributes).Concat(item.CapturedAttributes)) ReadAttribute(attr.Key, attr.Value);
            }
        if (knownType != null)
            foreach (string type in candidate.FoundingCosts.Keys)
                if (!knownType(type)) throw new InvalidOperationException($"Unknown founding-cost faction type '{type}'.");
    }

    private static bool EqualCapturedAttributes(IWorldAccessor world, Dictionary<string, string>? a, Dictionary<string, string>? b) =>
        a != null && b != null && a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var value)
            && ReadAttribute(p.Key, p.Value).Equals(world, ReadAttribute(p.Key, value)));

    private static TreeAttribute ReadAttribute(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Attribute names must not be empty.");
        var tree = TreeAttribute.CreateFromBytes(Convert.FromBase64String(value));
        if (tree.Count != 1 || !tree.HasAttribute(key)) throw new InvalidOperationException("Malformed typed attribute capture.");
        return tree;
    }
    private static string CaptureAttribute(ItemStack stack, string key)
    {
        var attribute = stack.Attributes[key] ?? throw new InvalidOperationException($"Held item has no '{key}' attribute.");
        var tree = new TreeAttribute(); tree[key] = attribute.Clone();
        return Convert.ToBase64String(tree.ToBytes());
    }
    public static string DescribeAttributes(Dictionary<string, string> attributes) => attributes.Count == 0 ? "none"
        : string.Join(", ", attributes.Select(p => p.Key + "=" + ReadAttribute(p.Key, p.Value)[p.Key].ToJsonToken()));
    public static bool Matches(CurrencyItemDefinition definition, ItemStack stack) => stack.Item != null
        && stack.Item.Code.ToString() == definition.ItemCode
        && definition.IdentityAttributes.All(p => stack.Attributes.HasAttribute(p.Key) && CaptureAttribute(stack, p.Key) == p.Value);

    public ItemStack CreateStack(CurrencyItemDefinition item)
        => CreateStack(api.World, item);
    internal static ItemStack CreateStack(IWorldAccessor world, CurrencyItemDefinition item)
    {
        var collectible = world.GetItem(new AssetLocation(item.ItemCode))
            ?? throw new InvalidOperationException($"Currency item '{item.ItemCode}' is not installed.");
        if (collectible.MaxStackSize < 1) throw new InvalidOperationException("Currency item has invalid stack capacity.");
        var stack = new ItemStack(collectible, 1);
        foreach (var attr in item.OutputAttributes) stack.Attributes[attr.Key] = ReadAttribute(attr.Key, attr.Value)[attr.Key].Clone();
        return stack;
    }

    public FactionOperationResult Capture(IPlayer player, string currencyId) => Capture(player, currencyId, Edit, api.Logger);

    internal static FactionOperationResult Capture(IPlayer player, string currencyId,
        System.Func<Action<CurrencyCatalogue>, FactionOperationResult> edit, ILogger logger)
    {
        string itemId = "", code = "";
        string? presetName = null;
        var result = edit(candidate =>
        {
            if (!candidate.Currencies.TryGetValue(currencyId, out var currency)) throw new InvalidOperationException("Unknown currency tag.");
            var stack = player.InventoryManager.ActiveHotbarSlot?.Itemstack;
            if (stack?.Item == null) throw new InvalidOperationException("Hold the currency item in your active hotbar slot.");
            code = stack.Item.Code.ToString();
            itemId = currency.AllocateItemId();
            var definition = new CurrencyItemDefinition { Id = itemId, Enabled = false, ItemCode = code };
            foreach (var attr in stack.Attributes) definition.CapturedAttributes.Add(attr.Key, CaptureAttribute(stack, attr.Key));
            var preset = candidate.FindCapturePreset(code);
            presetName = preset?.Pattern;
            definition.CapturePreset = presetName;
            foreach (string key in preset?.Preset.RequiredAttributes ?? definition.CapturedAttributes.Keys.ToList())
            {
                if (!definition.CapturedAttributes.TryGetValue(key, out var value))
                    throw new InvalidOperationException($"Capture preset '{presetName}' requires missing attribute '{key}'.");
                definition.IdentityAttributes.Add(key, value);
                definition.OutputAttributes.Add(key, value);
            }
            currency.Items.Add(definition);
        });
        if (!result.Succeeded) return result;
        string message = $"Captured {code} with item ID '{itemId}' (disabled). "
            + (presetName == null ? "No capture preset matched; all attributes selected. " : $"Capture preset '{presetName}' used. ")
            + $"Review /currency info {currencyId}; set its name and value before enabling the item.";
        logger.Notification($"[FactionFramework] Currency capture by {player.PlayerUID}: {currencyId}; {message}");
        return FactionOperationResult.Success(message);
    }

    public FactionOperationResult SetAttributes(string currencyId, string itemId, string identityKeys, string outputKeys)
        => Edit(candidate => SetAttributes(candidate, currencyId, itemId, identityKeys, outputKeys));

    internal static void SetAttributes(CurrencyCatalogue candidate, string currencyId, string itemId, string identityKeys, string outputKeys)
    {
        if (!candidate.Currencies.TryGetValue(currencyId, out var currency)) throw new InvalidOperationException("Unknown currency tag.");
        var item = currency.Items.SingleOrDefault(i => i.Id == itemId) ?? throw new InvalidOperationException("Unknown currency-item ID.");
        if (item.Enabled) throw new InvalidOperationException("Disable the item before editing attribute selections.");
        string[] Keys(string text) => text == "none" ? Array.Empty<string>() : text.Split(',');
        // Older entries have no complete snapshot; their previously captured fields remain available.
        var source = new Dictionary<string, string>(item.OutputAttributes);
        foreach (var attr in item.CapturedAttributes) source[attr.Key] = attr.Value;
        Dictionary<string, string> Select(IEnumerable<string> keys) => keys.Distinct().ToDictionary(k => k,
            k => source.TryGetValue(k, out var value) ? value : throw new InvalidOperationException($"No captured attribute '{k}'."));
        item.IdentityAttributes = Select(Keys(identityKeys));
        item.OutputAttributes = Select(Keys(outputKeys).Concat(Keys(identityKeys)));
    }

    public CurrencyDefinition Resolve(string currencyId)
    {
        RequireLoaded();
        return Resolve(api.World, catalogue, currencyId);
    }

    internal static CurrencyDefinition Resolve(IWorldAccessor world, CurrencyCatalogue catalogue, string currencyId)
    {
        if (!catalogue.Currencies.TryGetValue(currencyId, out var definition) || !definition.Enabled)
            throw new InvalidOperationException($"Currency '{currencyId}' is unknown or disabled.");
        // Check *every* output before any mutation; a removed item mod must fail closed.
        foreach (var item in definition.Items.Where(i => i.Enabled)) CreateStack(world, item);
        var resolved = JsonSerializer.Deserialize<CurrencyDefinition>(JsonSerializer.Serialize(definition))!;
        resolved.Items.RemoveAll(i => !i.Enabled);
        return resolved;
    }

    public string FormatAmount(string tag, long amount)
    {
        RequireLoaded();
        return CurrencyAmountFormatter.BaseUnits(tag, catalogue.Currencies.TryGetValue(tag, out var definition) ? definition : throw new InvalidOperationException("Unknown currency tag."), amount);
    }
    public string FormatEquivalent(string tag, long amount, string? itemId = null)
    {
        RequireLoaded();
        var definition = catalogue.Currencies.TryGetValue(tag, out var found) ? found : throw new InvalidOperationException("Unknown currency tag.");
        return itemId == null ? CurrencyAmountFormatter.Breakdown(tag, definition, amount) : CurrencyAmountFormatter.InDenomination(tag, definition, amount, itemId);
    }
    public CurrencySelection Prepare(CurrencyInventoryPlan inventory, IPlayer payer, CurrencyCost cost, IPlayer? recipient = null)
    {
        Journal.EnsureReady(payer);
        if (recipient != null)
        {
            if (recipient.PlayerUID == payer.PlayerUID) throw new InvalidOperationException("Payer and recipient must differ.");
            Journal.EnsureReady(recipient); inventory.Include(recipient);
        }
        var items = Resolve(cost.CurrencyId).OrderedItems().ToArray();
        inventory.Include(payer);
        var values = items.Select(i => i.BaseUnits!.Value).ToArray();
        var available = items.Select(i => inventory.Count(payer, s => Matches(i, s))).ToArray();
        long carried = 0;
        for (int i = 0; i < values.Length; i++) carried = checked(carried + checked(values[i] * available[i]));
        if (carried < cost.BaseUnits) throw new InvalidOperationException($"Insufficient currency: need {FormatAmount(cost.CurrencyId, cost.BaseUnits)}, carrying {FormatAmount(cost.CurrencyId, carried)}.");
        var selection = CurrencyMath.Select(values, available, cost.BaseUnits);
        for (int i = 0; i < items.Length; i++) inventory.Deduct(payer, s => Matches(items[i], s), selection.Counts[i]);
        GiveValue(payer, selection.Change);
        if (recipient != null) GiveValue(recipient, cost.BaseUnits);
        return selection;

        void GiveValue(IPlayer player, long value)
        {
            var counts = CurrencyMath.MakeChange(values, value);
            for (int i = 0; i < items.Length; i++)
                if (counts[i] != 0) inventory.Insert(player, CreateStack(items[i]), counts[i]);
        }
    }

    public void PrepareCredit(CurrencyInventoryPlan inventory, IPlayer recipient, CurrencyCost cost)
    {
        Journal.EnsureReady(recipient); inventory.Include(recipient);
        var items = Resolve(cost.CurrencyId).OrderedItems().ToArray();
        var counts = CurrencyMath.MakeChange(items.Select(i => i.BaseUnits!.Value).ToArray(), cost.BaseUnits);
        for (int i = 0; i < items.Length; i++) if (counts[i] != 0) inventory.Insert(recipient, CreateStack(items[i]), counts[i]);
    }

    public FactionOperationResult Pay(IPlayer payer, IPlayer recipient, CurrencyCost cost, string transactionId, string catalogueFingerprint)
    {
        try
        {
            var economy = TransactionEconomy ?? throw new RecoveryRequiredException("Transaction register unavailable.");
            var prior = economy.RecordedWalletPayment(transactionId, payer.PlayerUID,
                new WalletPaymentTerms(recipient.PlayerUID, cost.CurrencyId, cost.BaseUnits));
            if (prior != null) return prior;
            if (Fingerprint != catalogueFingerprint) throw new InvalidOperationException("Catalogue changed. Request a new payment preview.");
            var inventory = new CurrencyInventoryPlan(api.World);
            Prepare(inventory, payer, cost, recipient);
            return economy.PayFromInventory(transactionId, payer, recipient, cost, inventory,
                $"Paid {FormatAmount(cost.CurrencyId, cost.BaseUnits)} to {recipient.PlayerName}. Transaction: {transactionId}");
        }
        catch (Exception ex) when (RecoveryRequiredException.Contains(ex)) { return FactionOperationResult.RecoveryRequired(ex.Message); }
        catch (Exception ex) { return FactionOperationResult.Error(ex.Message); }
    }
}

