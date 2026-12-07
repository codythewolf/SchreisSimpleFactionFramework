using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class EconomyConfig
{
    public int SchemaVersion { get; set; } = 1;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<EconomyDisposal> AllowedDisposalPolicies { get; set; } = new() { EconomyDisposal.Server, EconomyDisposal.Destroy, EconomyDisposal.Split };
    public List<FactionItemRequirement> CofferRequirements { get; set; } = new();
    public CurrencyCost? CofferCost { get; set; }
    public bool HistoryArchiveEnabled { get; set; } = true;
    public int HistoryRetentionDays { get; set; } = 30;
    public int HistoryArchiveBatchSize { get; set; } = 256;
    public int BillingBatchAttempts { get; set; } = 32;
    public int BillingBatchIntervalMilliseconds { get; set; } = 1000;
    public void Validate()
    {
        if (BillingBatchAttempts is < 1 or > 1024 || BillingBatchIntervalMilliseconds is < 0 or > 60000)
            throw new InvalidOperationException("Billing batches require 1–1024 attempts and an interval of 0–60000 milliseconds.");
        if (HistoryRetentionDays is < 1 or > 36500 || HistoryArchiveBatchSize is < 1 or > 1024)
            throw new InvalidOperationException("History retention must be 1–36500 real days; archive batches must contain 1–1024 records.");
        if (SchemaVersion != 1 || AllowedDisposalPolicies == null || AllowedDisposalPolicies.Count == 0
            || AllowedDisposalPolicies.Any(p => !Enum.IsDefined(p)) || AllowedDisposalPolicies.Distinct().Count() != AllowedDisposalPolicies.Count
            || CofferRequirements == null || CofferRequirements.Any(r => r == null || r.Quantity < 1 || string.IsNullOrWhiteSpace(r.ItemCode)))
            throw new InvalidOperationException("Invalid economy settings or Coffer item requirements.");
        if (CofferCost != null && (!CurrencyCatalogue.IsId(CofferCost.CurrencyId) || CofferCost.BaseUnits < 1 || CofferCost.BaseUnits > CurrencyMath.MaxValue))
            throw new InvalidOperationException("Invalid Coffer currency cost.");
    }
}

public sealed partial class EconomyService : IDisposable
{
    public const string ConfigName = "factionframework-economy.json";
    private readonly ICoreServerAPI api;
    private readonly FactionService factions;
    private readonly CurrencyService currency;
    private readonly TransactionService transactions;
    private EconomyConfig config = new();
    private string? error;
    private bool initialized;
    internal bool IsInitialized => initialized;
    private bool initializationAttempted;
    public event Action? Changed;
    internal Func<FactionOperationResult>? ReconcileParcelPayments { get; set; }
    public EconomyService(ICoreServerAPI api, FactionService factions, CurrencyService currency)
    {
        this.api = api;
        this.factions = factions;
        this.currency = currency;
        transactions = new TransactionService(api, factions, currency.Journal);
        currency.TransactionEconomy = this;
    }
    internal static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    internal static string Actor(Caller caller) => caller.Player?.PlayerUID ?? (caller.HasPrivilege(Privilege.controlserver) ? "server" : throw new InvalidOperationException("An identified player or administrator is required."));
    internal string DisplayActor(string? actor) => PlayerDisplayName.Actor(api, actor);
    internal EconomyWorldData Data() => factions.EconomySnapshot();
    public EconomyWorldData InspectRegister(Caller caller)
    { if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required."); return Data(); }
    internal void Ready()
        => Ready(factions.ReadEconomy());
    internal EconomyReadState Read()
    {
        var read = factions.ReadEconomy(); Ready(read); return read;
    }
    private string? checkedWorldCatalogue, checkedConfiguredCatalogue;
    private bool catalogueMatches;
    private void Ready(EconomyReadState read)
    {
        if (!initialized || error != null || !currency.IsLoaded || !factions.IsLoaded) throw new RecoveryRequiredException("Economy unavailable: " + (error ?? factions.LoadError));
        if (!factions.IsCurrentEconomyRead(read)) throw new RecoveryRequiredException("Economy changed during inspection; retry against current state.");
        if (read.HasCatalogueIntent || string.IsNullOrEmpty(read.Catalogue)) throw new RecoveryRequiredException("Catalogue migration needs reconciliation before economy operations.");
        string configured = currency.Fingerprint;
        if (checkedWorldCatalogue != read.Catalogue || checkedConfiguredCatalogue != configured)
        {
            catalogueMatches = CurrencyCatalogueMigration.Equal(read.Catalogue, configured);
            checkedWorldCatalogue = read.Catalogue; checkedConfiguredCatalogue = configured;
        }
        if (!catalogueMatches) throw new RecoveryRequiredException("Catalogue migration needs reconciliation before economy operations.");
    }
    public FactionOperationResult ReloadConfig(Caller caller)
    {
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Administrator privilege required.");
            var next = api.LoadModConfig<EconomyConfig>(ConfigName) ?? throw new InvalidOperationException("Missing economy configuration.");
            ValidateConfig(next); config = next; Notify(); return FactionOperationResult.Success("Economy configuration reloaded; existing previews require revalidation.");
        }
        catch (Exception ex) { return FactionOperationResult.Error(ex.Message); }
    }
    private void ValidateConfig(EconomyConfig value)
    {
        value.Validate();
        if (value.CofferRequirements.Any(r => api.World.GetItem(new AssetLocation(r.ItemCode)) == null))
            throw new InvalidOperationException("Invalid economy settings or Coffer item requirements.");
    }
    public void Initialize()
    {
        initializationAttempted = true;
        initialized = false; error = null;
        try
        {
            if (api.WorldManager.SaveGame.GetData(EconomyJournal.JournalPersistence.RootKey) != null)
                throw new RecoveryRequiredException("This world uses the replacement economy journal. Start it with that host to preserve its balances and receipts.");
            var loaded = ConfigurationInitialization.Read<EconomyConfig>(api, ConfigName, allowInitialize: true);
            ValidateConfig(loaded); config = loaded;
            var data = Data();
            new TransactionArchiveStore(api).CheckWorld(data);
            if (data.CatalogueIntent != null) CompleteCatalogueIntent(data, currency.Snapshot());
            else if (string.IsNullOrEmpty(data.Catalogue) || !CurrencyCatalogueMigration.Equal(data.Catalogue, currency.Fingerprint))
            {
                var previous = string.IsNullOrEmpty(data.Catalogue) ? currency.Snapshot() : JsonSerializer.Deserialize<CurrencyCatalogue>(data.Catalogue)!;
                var next = MigrateCatalogue(data, previous, currency.Snapshot());
                Require(Commit(next, "catalogue-startup", "server", next.Ledgers.Select(l => l.Id), "Validated world catalogue/holdings reconciliation."));
            }
            ValidateLoadedHoldings(Data()); initialized = true;
            transactions.ReconcileInterrupted();
            RecoverFees();
            StartHistoryMaintenance();
        }
        catch (Exception ex) { error = ex.Message; api.Logger.Error("{0}", "[FactionFramework] Economy requires review: " + ex); }
    }
    internal void Notify()
    {
        if (Changed != null) foreach (Action handler in Changed.GetInvocationList())
            try { handler(); } catch (Exception ex) { api.Logger.Warning("{0}", "[FactionFramework] Economy view refresh pending: " + ex.Message); }
    }
    internal static void Require(FactionOperationResult result)
    { if (!result.Succeeded) { if (result.RequiresRecovery) throw new RecoveryRequiredException(result.Message); throw new InvalidOperationException(result.Message); } }
    internal FactionOperationResult Attempt(Action action)
    {
        try { action(); return FactionOperationResult.Success("Economy operation completed."); }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message); }
    }
    internal FactionOperationResult Commit(EconomyWorldData next, string operation, string actor, IEnumerable<string> ledgerIds, string reason = "", string? id = null)
        => transactions.Post(next, operation, actor, ledgerIds, reason, id);

    public bool HasCommitted(string id) => transactions.HasPosted(id);

    internal void ReconcileTransactionReceipts(IServerPlayer player)
        => ReconcileTransactionReceipts(player.PlayerUID);

    internal void ReconcileTransactionReceipts(string? player = null)
    {
        if (!factions.IsLoaded) return;
        try
        {
            transactions.ReconcileInterrupted(player);
            if (initialized && error == null) RecoverFees();
        }
        catch (Exception ex) { api.Logger.Warning("[FactionFramework] Transaction reconciliation pending: " + ex.Message); }
    }

    internal EconomyLedger Resolve(Caller caller, string reference, EconomyRight right, bool movement = true)
    {
        var read = Read();
        var ledger = read.LedgerSnapshot(reference);
        if (ledger == null)
        {
            string kind, owner;
            if (reference == "me") { kind = "player"; owner = caller.Player?.PlayerUID ?? throw new InvalidOperationException("Personal ledger requires a player."); }
            else if (reference == "server") { kind = "server"; owner = "server"; }
            else if (reference.StartsWith("player:", StringComparison.Ordinal))
            {
                kind = "player"; string name = reference[7..]; owner = (api.PlayerData.GetPlayerDataByUid(name) ?? api.PlayerData.GetPlayerDataByLastKnownName(name))?.PlayerUID ?? throw new InvalidOperationException("Unknown player. They must have joined this server before.");
            }
            else if (reference.StartsWith("faction:", StringComparison.Ordinal))
            {
                kind = "faction"; string name = reference[8..]; owner = Faction(name).Id;
            }
            else throw new InvalidOperationException("Use me, player:<nameOrUid>, faction:<nameOrId>, server, or a ledger ID. Quote references containing spaces.");
            string? id = read.LedgerId(kind, owner);
            ledger = id == null ? null : read.LedgerSnapshot(id);
            if (ledger == null)
            {
                var provisional = new EconomyLedger { OwnerKind = kind, OwnerId = owner };
                RequireFactionAvailable(provisional, right, movement);
                Authorize(caller, provisional, right); var data = Data(); data.Ledgers.Add(provisional);
                Require(Commit(data, "ledger-created", Actor(caller), new[] { provisional.Id })); ledger = provisional;
            }
        }
        RequireFactionAvailable(ledger, right, movement);
        Authorize(caller, ledger, right);
        if (ledger.Closed) throw new InvalidOperationException("This ledger is closed. Administrators can inspect its retained history.");
        if (movement) Movable(ledger);
        return ledger;
    }
    internal FactionRecord Faction(string reference) => factions.ReadEconomy().FactionSnapshot(reference) ?? throw new InvalidOperationException("Unknown faction.");
    private void RequireFactionAvailable(EconomyLedger ledger, EconomyRight right, bool movement)
    {
        if (ledger.OwnerKind == "faction" && (movement || right != EconomyRight.View))
            FactionAuthorization.RequireAvailable(Faction(ledger.OwnerId));
    }
    internal void Authorize(Caller caller, EconomyLedger ledger, EconomyRight right)
        => Authorize(caller, ledger.OwnerKind, ledger.OwnerId, right, factions.ReadEconomy());
    private void Authorize(Caller caller, string ownerKind, string ownerId, EconomyRight right, EconomyReadState read)
        => EconomyAuthorization.Require(caller, ownerKind, ownerId, right, read.FactionSnapshot);
    internal void Movable(EconomyLedger ledger, bool completingDissolution = false)
    {
        var read = factions.ReadEconomy();
        var reservations = read.ParcelReservations(ledger.Id);
        if (reservations.Count > 0)
            throw new RecoveryRequiredException("Ledger has a reserved parcel payment awaiting completion or recovery: " + string.Join(", ", reservations));
        if (ledger.Closed || ledger.Frozen || ledger.Dissolution != null && !completingDissolution)
            throw new InvalidOperationException("Ledger is closed, frozen or reserved for dissolution.");
        read.RequireSettledInventory(ledger.Id);
        foreach (var t in currency.Journal.Transactions.Where(t => t.Kind == "economy" && t.ReferenceId == ledger.Id && t.State is "review" or "prepared"))
        {
            if (t.State == "prepared" && HasCommitted(t.ActionId)) currency.Journal.ConfirmWorldCommit(t.Id);
            else throw new RecoveryRequiredException("Ledger has an unresolved inventory transaction: " + t.Id);
        }
    }
    internal EconomyLedger Personal(EconomyWorldData data, string uid)
    {
        var l = data.Ledgers.FirstOrDefault(l => l.OwnerKind == "player" && l.OwnerId == uid);
        if (l == null) { l = new() { OwnerKind = "player", OwnerId = uid }; data.Ledgers.Add(l); }
        Movable(l); return l;
    }
    internal static EconomyCurrency Holdings(EconomyLedger ledger, string tag)
    { var value = ledger.Currencies.FirstOrDefault(c => c.Tag == tag); if (value == null) { value = new() { Tag = tag }; ledger.Currencies.Add(value); } return value; }
    internal ItemStack Template(EconomyCoin coin) => CurrencyInventoryPlan.Decode(coin.Template, api.World) ?? throw new InvalidOperationException("Stored coin template is unavailable.");
    internal void Add(EconomyLedger ledger, string tag, CurrencyItemDefinition entry, ItemStack stack, long quantity)
    {
        if (quantity < 1) throw new InvalidOperationException("Quantity must be positive.");
        var h = Holdings(ledger, tag); var template = stack.Clone(); template.StackSize = 1;
        var group = h.Coins.FirstOrDefault(c => c.EntryId == entry.Id && Template(c).Equals(api.World, template, Array.Empty<string>()));
        if (group == null) { group = new() { EntryId = entry.Id, Template = CurrencyInventoryPlan.Encode(template)!, UnitValue = entry.BaseUnits ?? throw new InvalidOperationException("Entry value is unset.") }; h.Coins.Add(group); }
        group.Quantity = checked(group.Quantity + quantity); group.UnitValue = entry.BaseUnits!.Value;
        if (h.Value > CurrencyMath.MaxValue) throw new InvalidOperationException("Currency value exceeds the technical safeguard. No funds changed.");
    }
    internal void GiveValue(EconomyLedger ledger, string tag, long amount, CurrencyDefinition? definition = null)
    {
        if (amount == 0) return;
        var entries = (definition ?? currency.Resolve(tag)).OrderedItems().Where(i => i.Enabled).ToArray();
        var counts = CurrencyMath.MakeChange(entries.Select(e => e.BaseUnits!.Value).ToArray(), amount);
        for (int i = 0; i < counts.Length; i++) if (counts[i] > 0) Add(ledger, tag, entries[i], currency.CreateStack(entries[i]), counts[i]);
    }
    internal void TakeValue(EconomyLedger ledger, string tag, long amount)
    {
        var definition = currency.Resolve(tag); var entries = definition.OrderedItems().ToArray(); var holdings = Holdings(ledger, tag);
        var available = entries.Select(e => holdings.Coins.Where(c => c.EntryId == e.Id).Sum(c => c.Quantity)).ToArray();
        var selection = CurrencyMath.Select(entries.Select(e => e.BaseUnits!.Value).ToArray(), available, amount);
        for (int i = 0; i < entries.Length; i++)
        {
            long remaining = selection.Counts[i];
            foreach (var g in holdings.Coins.Where(c => c.EntryId == entries[i].Id)) { long take = Math.Min(remaining, g.Quantity); g.Quantity -= take; remaining -= take; }
        }
        holdings.Coins.RemoveAll(c => c.Quantity == 0); GiveValue(ledger, tag, selection.Change);
    }
    public string Describe(Caller caller, string reference, int page = 1)
    {
        var ledger = InspectLedger(caller, reference);
        if (page < 1) throw new InvalidOperationException("Page must be positive.");
        var rows = ledger.Currencies.SelectMany(c => c.Coins.Select(g => (Currency: c, Coin: g))).Skip(checked((page - 1) * 20)).Take(20).ToArray();
        long count = ledger.Currencies.Sum(c => (long)c.Coins.Count);
        string Clip(string s) => s.Length <= 240 ? s : s[..240] + "...";
        return $"Ledger {ledger.Id} | Owner: {PlayerDisplayName.OwnerLabel(api, ledger.OwnerKind, ledger.OwnerId)} | Frozen: {ledger.Frozen} | Closed: {ledger.Closed}\nPage {page}/{Math.Max(1, (count + 19) / 20)} | Coin groups: {count}\n"
            + "Reserved parcel payments: " + (string.Join(", ", Read().ParcelReservations(ledger.Id)) is string pending && pending.Length > 0 ? pending : "none") + "\n"
            + (count == 0 ? "No stored coins." : string.Join("\n", rows.Select(r => r.Currency).Distinct().Select(c => c.Tag + ": " + currency.FormatAmount(c.Tag, c.Value))))
            + "\n" + string.Join("\n", rows.Select(r => $"Group {r.Coin.Id} | Alias: {RecordAlias.Format(RecordAlias.CoinGroup, r.Coin.Id)} | Currency: {r.Currency.Tag} | Entry: {r.Coin.EntryId} | Quantity: {r.Coin.Quantity} | Item: {Template(r.Coin).GetName()} | Attributes: {Clip(Template(r.Coin).Attributes.ToJsonToken())}"));
    }
    public FactionOperationResult Deposit(Caller caller, string reference, string tag, long? quantity = null)
    {
        return Attempt(() =>
        {
            var player = caller.Player ?? throw new InvalidOperationException("Deposit requires a player inventory."); var source = player.InventoryManager.ActiveHotbarSlot;
            if (source?.Itemstack == null) throw new InvalidOperationException("Select the currency stack in your hotbar.");
            long count = quantity ?? source.StackSize; if (count < 1 || count > source.StackSize) throw new InvalidOperationException("Quantity exceeds the selected stack.");
            var entry = currency.Resolve(tag).Items.SingleOrDefault(e => CurrencyService.Matches(e, source.Itemstack)) ?? throw new InvalidOperationException("Selected item is not enabled currency of this type.");
            var l = Resolve(caller, reference, EconomyRight.Deposit); var next = Data(); var target = next.Ledgers.Single(x => x.Id == l.Id);
            Add(target, tag, entry, source.Itemstack, count);
            var plan = new CurrencyInventoryPlan(api.World); plan.Include(player); plan.DeductSlot(player, source, count);
            Require(transactions.ExecuteInventory(next, "deposit", Actor(caller), [l.Id], "", player, plan, l.Id));
        });
    }
    public FactionOperationResult Withdraw(Caller caller, string reference, string tag, string groupId, long quantity)
    {
        return Attempt(() =>
        {
            if (quantity < 1 || quantity > CurrencyMath.MaxValue) throw new InvalidOperationException("Use a positive whole-number quantity within the technical limit.");
            var player = caller.Player ?? throw new InvalidOperationException("Withdrawal requires a player inventory."); var l = Resolve(caller, reference, EconomyRight.Withdraw);
            var next = Data(); var h = Holdings(next.Ledgers.Single(x => x.Id == l.Id), tag);
            string id = RecordAlias.Resolve(RecordAlias.CoinGroup, groupId, h.Coins.Select(c => c.Id));
            var group = h.Coins.SingleOrDefault(c => c.Id == id) ?? throw new InvalidOperationException("Unknown coin-group ID or alias.");
            if (group.Quantity < quantity) throw new InvalidOperationException("Insufficient stored coins.");
            var plan = new CurrencyInventoryPlan(api.World); plan.Include(player); plan.Insert(player, Template(group), quantity);
            group.Quantity -= quantity; h.Coins.RemoveAll(g => g.Quantity == 0);
            Require(transactions.ExecuteInventory(next, "withdraw", Actor(caller), [l.Id], "", player, plan, l.Id));
        });
    }
    public FactionOperationResult Pay(Caller caller, string source, string recipient, string tag, long amount, string? transactionId = null)
    {
        return Attempt(() =>
        {
            if (!CurrencyCatalogue.IsId(tag) || amount < 1 || amount > CurrencyMath.MaxValue)
                throw new InvalidOperationException("Use a currency tag and a positive amount within the technical limit.");
            var from = Resolve(caller, source, EconomyRight.Pay, false);
            var to = Recipient(recipient);
            if (from.Id == to.Id) throw new InvalidOperationException("Source and recipient must differ.");
            string request = JsonSerializer.Serialize(new { Source = from.Id, Recipient = to.Id, Currency = tag, Amount = amount });
            Require(transactions.ExecuteLedgerPayment(transactionId ?? Guid.NewGuid().ToString("N"), Actor(caller),
                [from.Id, to.Id], request, $"{amount} {tag}; exact generated recipient denominations.", next =>
                {
                    Movable(from);
                    Movable(to);
                    TakeValue(next.Ledgers.Single(l => l.Id == from.Id), tag, amount);
                    GiveValue(next.Ledgers.Single(l => l.Id == to.Id), tag, amount);
                }));
        });
    }
    private EconomyLedger Recipient(string reference)
    {
        // Sender permission never grants inspection of the recipient; server resolution checks existence only.
        var console = new Caller { Type = EnumCallerType.Console, CallerPrivileges = new[] { Privilege.controlserver } };
        if (reference == "me") throw new InvalidOperationException("Specify the recipient explicitly as player:<name>, faction:<name>, or ledger ID.");
        var ledger = Resolve(console, reference, EconomyRight.Deposit, false);
        if (ledger.OwnerKind == "player" && api.PlayerData.GetPlayerDataByUid(ledger.OwnerId) == null) throw new InvalidOperationException("Recipient player no longer exists.");
        if (ledger.OwnerKind == "faction" && Faction(ledger.OwnerId).RemovalPending) throw new InvalidOperationException("Recipient faction is dissolving.");
        return ledger;
    }
    private void ValidateLoadedHoldings(EconomyWorldData data)
    {
        var catalogue = currency.Snapshot();
        foreach (var l in data.Ledgers)
            foreach (var h in l.Currencies)
                foreach (var g in h.Coins)
                {
                    var item = catalogue.Currencies.GetValueOrDefault(h.Tag)?.Items.SingleOrDefault(e => e.Id == g.EntryId) ?? throw new InvalidOperationException("Stored holdings reference a missing denomination.");
                    var stack = Template(g);
                    if (stack.StackSize != 1 || !CurrencyService.Matches(item, stack) || g.UnitValue != item.BaseUnits) throw new InvalidOperationException("Stored coin template/value differs from its current denomination; review catalogue migration evidence.");
                }
    }
    public FactionOperationResult Charge(Caller caller, string source, CurrencyCost cost, string reason, string? transactionId = null)
    {
        return Attempt(() => { if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("A charge reason is required."); var l = Resolve(caller, source, EconomyRight.Pay); var next = Data(); TakeValue(next.Ledgers.Single(x => x.Id == l.Id), cost.CurrencyId, cost.BaseUnits); Require(Commit(next, "server-fee", Actor(caller), new[] { l.Id }, reason, transactionId)); });
    }
    public void Dispose()
    {
        if (historyArchiveTick != 0) api.Event.UnregisterGameTickListener(historyArchiveTick);
        if (ReferenceEquals(currency.TransactionEconomy, this)) currency.TransactionEconomy = null;
        api.Event.PlayerDisconnect -= Disconnected;
        if (cofferTick != 0) api.Event.UnregisterGameTickListener(cofferTick);
        foreach (var session in cofferSessions.Values.ToArray()) Close(session);
        cofferSessions.Clear(); cofferPreviews.Clear(); dissolutionPreviews.Clear(); initialized = false; Changed = null;
    }
}
