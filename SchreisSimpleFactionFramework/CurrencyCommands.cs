using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class CurrencyCommands
{
    private sealed record Quote(string Payer, string Recipient, CurrencyCost Cost, string Fingerprint, DateTimeOffset Expires);
    private readonly Dictionary<string, Quote> quotes = new();
    private readonly ICoreServerAPI api;
    private readonly CurrencyService currency;
    private readonly FactionTypeService types;
    public CurrencyCommands(ICoreServerAPI api, CurrencyService currency, FactionTypeService types)
    { this.api = api; this.currency = currency; this.types = types; }

    public void Register()
    {
        var root = api.ChatCommands.Create("currency").WithDescription("Currency catalogue and payments. Quote values containing spaces.")
            .RequiresPrivilege(Privilege.chat);
        Add("list", "List currencies.", false);
        Add("presets", "List loaded capture preset patterns and their required attributes.", false);
        Add("info", "Inspect a currency and denomination order.", false, "currency tag");
        Add("balance", "Count your removable carried currency.", false, "currency tag");
        Add("pay", "Preview a payment to an online player.", false, "player", "currency tag", "base units");
        Add("confirm", "Confirm a payment preview within 60 seconds.", false, "transaction ID");
        Add("held", "Inspect held item code and available attribute names.", true);
        Add("create", "Create a disabled draft currency. Tags use 1-32 lowercase letters, digits, underscores or hyphens, starting with a letter.", true, "currency tag", "display name");
        Add("capture", "Capture the held item as a disabled draft using an optional server preset.", true, "currency tag");
        Add("name", "Set an item's display name.", true, "currency tag", "item ID", "display name");
        Add("units", "Set singular and plural base-unit names.", true, "currency tag", "singular name", "plural name");
        Add("plural", "Set a denomination's plural display name.", true, "currency tag", "item ID", "plural name");
        Add("amount", "Show base-unit value and equivalent denomination breakdown.", false, "currency tag", "base units");
        Add("equivalent", "Show a specified denomination plus a base-unit remainder.", false, "currency tag", "base units", "item ID");
        Add("enableitem", "Enable or disable a configured denomination.", true, "currency tag", "item ID", "enabled");
        Add("attributes", "Select captured matching/output keys; comma-separated or none. Disable the item first.", true,
            "currency tag", "item ID", "identity attributes", "output attributes");
        Add("enable", "Enable or disable a currency (true/false). Enabling requires a one-unit item.", true, "currency tag", "enabled");
        Add("value", "Change denomination value. Changes purchasing power of existing coins; final argument must be confirm.", true,
            "currency tag", "item ID", "base units", "confirm");
        Add("move", "Move an item to a one-based catalogue position; affects equal-value ties.", true, "currency tag", "item ID", "position");
        Add("removeitem", "Remove a denomination; cannot remove the last enabled one-unit item.", true, "currency tag", "item ID");
        Add("remove", "Remove an unreferenced currency.", true, "currency tag");
        Add("reload", "Validate and reload the currency catalogue.", true);
        Add("cost", "Set a faction type's additional consumed currency founding cost.", true, "faction type", "currency tag", "base units");
        Add("clearcost", "Remove a faction type's currency founding cost.", true, "faction type");
        Add("transactions", "List the latest 20 currency, founding and parcel transaction outcomes.", true);
        Add("transaction", "Inspect one transaction and its item changes.", true, "transaction ID");

        void Add(string operation, string description, bool admin, params string[] names)
        {
            var command = root.BeginSubCommand(operation).WithDescription(description);
            if (admin) command.RequiresPrivilege(Privilege.controlserver);
            if (names.Length > 0) command.WithArgs(names.Select((name, i) =>
                (ICommandArgumentParser)new FactionQuotedArgumentParser(name, last: i == names.Length - 1)).ToArray());
            command.HandleWith(args => Handle(operation, args)); command.EndSubCommand();
        }
    }

    private static string DescribeItemAttributes(CurrencyItemDefinition item)
    {
        var groups = new List<(Dictionary<string, string> Attributes, List<string> Labels)>();
        void Add(string label, Dictionary<string, string> attributes)
        {
            var existing = groups.FirstOrDefault(g => CurrencyCatalogue.SameAttributes(g.Attributes, attributes));
            if (existing.Labels != null) existing.Labels.Add(label);
            else groups.Add((attributes, new List<string> { label }));
        }
        // Empty legacy captures mean no snapshot is available; keep their configured lists visible.
        if (item.CapturedAttributes.Count > 0) Add("captured", item.CapturedAttributes);
        Add("identity", item.IdentityAttributes);
        Add("output", item.OutputAttributes);
        return string.Join("; ", groups.Select(g => string.Join("/", g.Labels) + ": " + CurrencyService.DescribeAttributes(g.Attributes)));
    }

    private TextCommandResult Handle(string operation, TextCommandCallingArgs args)
    {
        try
        {
            var p = Enumerable.Range(0, args.Parsers.Count).Select(i => (string)args[i]).ToArray();
            var player = args.Caller.Player;
            IPlayer Player() => player ?? throw new InvalidOperationException("This command requires a player.");
            long Number(int index) => long.TryParse(p[index], NumberStyles.None, CultureInfo.InvariantCulture, out long value)
                && value >= 1 && value <= CurrencyMath.MaxValue ? value : throw new InvalidOperationException("Use a positive whole-number base-unit amount.");
            long DisplayNumber(int index) => long.TryParse(p[index], NumberStyles.None, CultureInfo.InvariantCulture, out long value)
                && value >= 0 ? value : throw new InvalidOperationException("Use a nonnegative whole-number amount.");
            CurrencyDefinition Find(CurrencyCatalogue c) => c.Currencies.TryGetValue(p[0], out var value)
                ? value : throw new InvalidOperationException("Unknown currency tag.");
            CurrencyItemDefinition Item(CurrencyDefinition c) => c.Items.Find(i => i.Id == p[1])
                ?? throw new InvalidOperationException("Unknown currency-item ID.");
            FactionOperationResult result;
            switch (operation)
            {
                case "presets":
                    if (!currency.IsLoaded) throw new InvalidOperationException("No currency catalogue is loaded. Fix the file and run /currency reload.");
                    var presets = currency.Snapshot().CapturePresets.OrderBy(d => d.Key, StringComparer.Ordinal)
                        .SelectMany(d => d.Value.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v =>
                            $"{d.Key}:{v.Key} ({(v.Key.EndsWith("-*") ? "prefix" : "exact")}); required attributes: "
                            + (v.Value.RequiredAttributes.Count == 0 ? "none (item code only)" : string.Join(", ", v.Value.RequiredAttributes))))
                        .ToArray();
                    result = FactionOperationResult.Success(presets.Length == 0 ? "No capture presets are configured."
                        : "Loaded capture presets:\n" + string.Join("\n", presets)); break;
                case "list":
                    result = FactionOperationResult.Success(string.Join("\n", currency.Snapshot().Currencies.Select(c =>
                        $"{c.Key}: {c.Value.DisplayName} ({(c.Value.Enabled ? "enabled" : "draft/disabled")}), {c.Value.Items.Count} items."))); break;
                case "info":
                    var snapshot = currency.Snapshot(); var definition = Find(snapshot);
                    result = FactionOperationResult.Success($"{p[0]}: {definition.DisplayName}; enabled: {definition.Enabled}; base-unit names: {definition.BaseUnitName ?? "(legacy default)"}/{definition.BaseUnitPluralName ?? "(legacy default)"}\n" +
                        string.Join("\n", definition.OrderedItems().Select(i => $"{i.Id}: {i.DisplayName ?? "(name unset)"}, {(i.BaseUnits.HasValue ? CurrencyAmountFormatter.BaseUnits(p[0], definition, i.BaseUnits.Value) : "(value unset)")}; enabled: {i.Enabled}; preset: {i.CapturePreset ?? "none"}; catalogue position {definition.Items.IndexOf(i) + 1}; {i.ItemCode}; {DescribeItemAttributes(i)}")) +
                        "\nFounding costs: " + string.Join(", ", snapshot.FoundingCosts.Where(c => c.Value.CurrencyId == p[0]).Select(c => $"{c.Key}={c.Value.BaseUnits}"))); break;
                case "held":
                    var stack = Player().InventoryManager.ActiveHotbarSlot?.Itemstack;
                    if (stack?.Item == null) throw new InvalidOperationException("Hold an item first.");
                    result = FactionOperationResult.Success(stack.Item.Code + "\nAttributes: " + stack.Attributes.ToJsonToken()); break;
                case "create": result = currency.Edit(c =>
                    { if (!c.Currencies.TryAdd(p[0], new CurrencyDefinition { DisplayName = p[1] })) throw new InvalidOperationException("Currency already exists."); }); break;
                case "capture": result = currency.Capture(Player(), p[0]); break;
                case "name": result = currency.Edit(c => Item(Find(c)).DisplayName = p[2]); break;
                case "units": result = currency.Edit(c => { Find(c).BaseUnitName = p[1]; Find(c).BaseUnitPluralName = p[2]; }); break;
                case "plural": result = currency.Edit(c => Item(Find(c)).PluralDisplayName = p[2]); break;
                case "amount": result = FactionOperationResult.Success(currency.FormatAmount(p[0], DisplayNumber(1)) + " (equivalent: " + currency.FormatEquivalent(p[0], DisplayNumber(1)) + ")."); break;
                case "equivalent": result = FactionOperationResult.Success(currency.FormatEquivalent(p[0], DisplayNumber(1), p[2])); break;
                case "enableitem": result = currency.Edit(c => Item(Find(c)).Enabled = bool.Parse(p[2])); break;
                case "attributes": result = currency.SetAttributes(p[0], p[1], p[2], p[3]); break;
                case "enable": result = currency.Edit(c => Find(c).Enabled = bool.Parse(p[1])); break;
                case "value":
                    if (p[3] != "confirm") throw new InvalidOperationException("Changing value changes existing coins' purchasing power. Append confirm to proceed.");
                    result = currency.Edit(c => Item(Find(c)).BaseUnits = Number(2)); break;
                case "move": result = currency.Edit(c =>
                    {
                        var list = Find(c).Items; var item = Item(Find(c)); long position = Number(2);
                        if (position > list.Count) throw new InvalidOperationException("Position exceeds catalogue size.");
                        list.Remove(item); list.Insert((int)position - 1, item);
                    }); break;
                case "removeitem": result = currency.Edit(c => { var d = Find(c); d.Items.Remove(Item(d)); }); break;
                case "remove": result = currency.Edit(c =>
                    {
                        if (c.FoundingCosts.Values.Any(cost => cost.CurrencyId == p[0])) throw new InvalidOperationException("Currency is referenced by a founding cost.");
                        if (!c.Currencies.Remove(p[0])) throw new InvalidOperationException("Unknown currency tag.");
                    }); break;
                case "reload": result = currency.Load(); break;
                case "cost": result = currency.Edit(c =>
                    {
                        if (!types.TryGetType(p[0], out _)) throw new InvalidOperationException("Unknown faction type.");
                        c.FoundingCosts[p[0]] = new CurrencyCost { CurrencyId = p[1], BaseUnits = Number(2) };
                    }); break;
                case "clearcost": result = currency.Edit(c =>
                    { if (!c.FoundingCosts.Remove(p[0])) throw new InvalidOperationException("No currency founding cost exists for that type."); }); break;
                case "balance":
                    var inventory = new CurrencyInventoryPlan(api.World); inventory.Include(Player());
                    var items = currency.Resolve(p[0]).OrderedItems().ToArray();
                    long total = 0;
                    foreach (var item in items) total = checked(total + checked(inventory.Count(Player(), s => CurrencyService.Matches(item, s)) * item.BaseUnits!.Value));
                    result = FactionOperationResult.Success($"Carried balance: {currency.FormatAmount(p[0], total)} (hotbar and bag-provided slots)."); break;
                case "pay":
                    var recipient = api.World.AllOnlinePlayers.SingleOrDefault(pl => pl.PlayerName.Equals(p[0], StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException("Recipient must be online; use their exact player name.");
                    var cost = new CurrencyCost { CurrencyId = p[1], BaseUnits = Number(2) };
                    var preview = new CurrencyInventoryPlan(api.World);
                    var selection = currency.Prepare(preview, Player(), cost, recipient);
                    foreach (string key in quotes.Where(q => q.Value.Expires <= DateTimeOffset.UtcNow || q.Value.Payer == Player().PlayerUID).Select(q => q.Key).ToArray()) quotes.Remove(key);
                    string id = Guid.NewGuid().ToString("N");
                    quotes[id] = new Quote(Player().PlayerUID, recipient.PlayerUID, cost, currency.Fingerprint, DateTimeOffset.UtcNow.AddSeconds(60));
                    result = FactionOperationResult.Success($"Pay {currency.FormatAmount(cost.CurrencyId, cost.BaseUnits)} to {recipient.PlayerName}. Deduct value {currency.FormatAmount(cost.CurrencyId, selection.Paid)}; change value {currency.FormatAmount(cost.CurrencyId, selection.Change)}. Expires in 60 seconds.\n/currency confirm {id}"); break;
                case "confirm":
                    if (!quotes.TryGetValue(p[0], out var quote) || quote.Payer != Player().PlayerUID || quote.Expires <= DateTimeOffset.UtcNow)
                        throw new InvalidOperationException("Payment preview is missing or expired. Request a new preview.");
                    quotes.Remove(p[0]);
                    var target = api.World.AllOnlinePlayers.SingleOrDefault(pl => pl.PlayerUID == quote.Recipient)
                        ?? throw new InvalidOperationException("Recipient is no longer online.");
                    result = currency.Pay(Player(), target, quote.Cost, p[0], quote.Fingerprint); break;
                case "transactions": result = FactionOperationResult.Success(string.Join("\n", currency.Journal.Transactions.TakeLast(20).Select(t =>
                    $"{t.Id}: {t.State}; {t.Kind}; payer={t.PayerUid}; destination={t.RecipientUid ?? "consumed server fee"}; {t.Cost?.BaseUnits ?? 0} {t.Cost?.CurrencyId}; {t.CreatedUtc}"))); break;
                case "transaction":
                    var transaction = currency.Journal.Transactions.SingleOrDefault(t => t.Id == p[0]) ?? throw new InvalidOperationException("Unknown transaction ID.");
                    result = FactionOperationResult.Success(System.Text.Json.JsonSerializer.Serialize(transaction, new System.Text.Json.JsonSerializerOptions { WriteIndented = true })); break;
                default: throw new InvalidOperationException("Unknown currency command.");
            }
            if (result.Succeeded && args.Caller.HasPrivilege(Privilege.controlserver))
                api.Logger.Notification($"[FactionFramework] Currency command: {args.Caller.Player?.PlayerUID ?? "server"} {operation} {string.Join(" ", p)}");
            return result.Succeeded ? TextCommandResult.Success(string.IsNullOrEmpty(result.Message) ? "No currency records." : result.Message) : TextCommandResult.Error(result.Message);
        }
        catch (Exception ex) { return TextCommandResult.Error(ex.Message); }
    }
}

