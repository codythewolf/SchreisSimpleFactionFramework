using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalRuntimeOptions(bool AllowFreshInitialization = false, int CheckpointAfterPages = 64,
    int TickMilliseconds = 100, bool AutomaticArchives = true, int HistoryRetentionDays = 30, int ArchiveBatchTransactions = 256, bool InventoryAdapters = false,
    bool CofferAdapters = false, bool ParcelAdapters = false, bool CatalogueAdapters = false,
    JournalBillingPublication BillingPublication = JournalBillingPublication.SaveImage, bool RecoverUnpublishedInventory = false)
{
    internal void Validate(JournalWriterLimits limits)
    {
        limits.Validate();
        Require(CheckpointAfterPages > 0 && CheckpointAfterPages < limits.MaxJournalPages && TickMilliseconds is >= 10 and <= 60000, "Invalid journal runtime pacing.");
        new JournalArchiveLimits(HistoryRetentionDays, ArchiveBatchTransactions).Validate();
        Require(!InventoryAdapters || limits.MaxJournalPages >= 5, "Inventory payment staging requires at least five journal pages.");
        Require(!CofferAdapters || InventoryAdapters, "Coffers require the inventory/recovery adapter.");
        Require(!ParcelAdapters || InventoryAdapters && limits.MaxJournalPages >= 7, "Parcel payments require native recovery and seven staging pages.");
        Require(!RecoverUnpublishedInventory || InventoryAdapters && BillingPublication == JournalBillingPublication.RequestNativeSave,
            "Unpublished inventory recovery needs native save acknowledgement.");
    }
}

// Explicit host, intentionally not constructed by FactionFrameworkModSystem.
// Inventory, Coffer and parcel-sale adapters require explicit internal opt-ins.
// Wider domain/billing activation remains a separate, all-path cutover.
internal sealed class JournalRuntime : IDisposable
{
    private readonly ICoreServerAPI api;
    private readonly System.Func<string, FactionRecord?> factions;
    private readonly System.Func<CurrencyCatalogue> configured;
    private readonly JournalRuntimeOptions options;
    private readonly JournalWriterLimits limits;
    private WorldSaveJournalStore? store;
    private JournalLedgerPolicy? policy;
    private JournalCoordinator? bank;
    private JournalInventoryProvider? inventoryProvider;
    private readonly IJournalInventoryFiles? inventoryFiles;
    private readonly IJournalCofferWorld? cofferWorld;
    private readonly ParcelService? parcelService;
    private readonly System.Func<JournalLandKind, ParcelWildernessConfig>? landPolicy;
    private readonly System.Func<string, bool>? catalogueReferences;
    private readonly JournalDissolutionEnvironment? dissolution;
    private readonly JournalBillingEnvironment? billing;
    private readonly JournalBillingDomain? billingDomain;
    private readonly FactionService? feeFactions;
    private readonly ServerCommandScope? commandScope;
    private ParcelTaxScheduler? billingScheduler;
    internal JournalBillingNativeSave? BillingNativeSave { get; private set; }
    private JournalTaxCommands? billingCommands;
    private JournalEconomyCommands? economyCommands;
    private JournalParcelCommands? parcelCommands;
    private JournalCofferCommands? cofferCommands;
    private EconomyConfig? economySettings;
    private ParcelCurrencyAccess parcelCurrency = null!;
    private bool ledgerCommandsRegistered;
    private bool billingCommandsRegistered;
    private JournalCatalogueAdapter? catalogueAdapter;
    private JournalCatalogueFile? catalogueFile;
    private JournalBillingNativeSave? domainNativeSave;
    private long? cataloguePublication;
    private long? fileBasedCatalogueSequence;
    private DateTimeOffset retryCatalogue;
    internal JournalParcelAdapter? Parcels { get; private set; }
    internal JournalDissolutionAdapter? Dissolution { get; private set; }
    internal JournalRecurringCharges? Billing { get; private set; }
    internal JournalBillingInventory? BillingInventory { get; private set; }
    internal JournalBillingResolution? BillingResolution { get; private set; }
    internal JournalBillingBatch? BillingBatches { get; private set; }
    internal JournalBillingCalendar? BillingCalendar { get; private set; }
    internal JournalCofferBackend? Coffers { get; private set; }
    internal JournalInventoryAdapter? Inventory { get; private set; }
    internal JournalGameplayFees? GameplayFees { get; private set; }
    private long tick, cofferTick;
    private int ownerThread;
    private bool disposed, cleanupDue;
    private int auditDepth;
    private DateTimeOffset nextArchive, nextCleanup, retryMaintenance;
    internal JournalLedgerAdapter Ledgers { get; private set; } = null!;
    internal Exception? LoadError { get; private set; }
    internal Exception? MaintenanceError { get; private set; }
    internal bool IsReady => bank != null && LoadError == null && !disposed;
    internal bool IsCheckpointing => bank?.IsCheckpointing == true;
    internal event Action? Changed;
    internal JournalRuntime(ICoreServerAPI api, System.Func<CurrencyCatalogue> configured, System.Func<string, FactionRecord?> factions,
        JournalRuntimeOptions? options = null, JournalWriterLimits? limits = null, IJournalInventoryFiles? inventoryFiles = null, IJournalCofferWorld? cofferWorld = null,
        ParcelService? parcelService = null, System.Func<JournalLandKind, ParcelWildernessConfig>? landPolicy = null,
        System.Func<string, bool>? catalogueReferences = null, JournalDissolutionEnvironment? dissolution = null, JournalBillingEnvironment? billing = null,
        JournalBillingDomain? billingDomain = null, FactionService? feeFactions = null, ServerCommandScope? commandScope = null)
    {
        this.api = api; this.configured = configured; this.factions = factions; this.options = options ?? new(); this.limits = limits ?? new(); this.options.Validate(this.limits); this.inventoryFiles = inventoryFiles; this.cofferWorld = cofferWorld; this.parcelService = parcelService; this.landPolicy = landPolicy;
        this.catalogueReferences = catalogueReferences;
        this.dissolution = dissolution;
        Require(billing == null || billingDomain == null, "Use one source for recurring bills.");
        Require(this.options.BillingPublication == JournalBillingPublication.SaveImage || billingDomain != null, "Native billing publication requires its calendar adapter.");
        this.billingDomain = billingDomain;
        Require(dissolution?.TaxParcels == null || ReferenceEquals(dissolution.TaxParcels, billingDomain?.Parcels)
            && ReferenceEquals(dissolution.Lifecycle, billingDomain!.Factions), "Receivable dissolution requires the same faction and parcel billing registers.");
        this.billing = billingDomain?.Environment ?? billing;
        this.feeFactions = feeFactions;
        this.commandScope = commandScope;
        Require(feeFactions == null || this.options.InventoryAdapters && this.limits.MaxJournalPages >= 8,
            "Gameplay fees require native inventory recovery and eight staging pages.");
        api.Event.SaveGameLoaded += Load;
        // Registered before the buffer's save hook: prepare cleanup immediately
        // before publication, rather than leave a plan exposed to intervening writes.
        api.Event.GameWorldSave += BeforeSave;
    }
    private bool LegacyActive => api.ModLoader.GetModSystem<FactionFrameworkModSystem>()?.Economy != null;
    internal void Load()
    {
        if (disposed) throw new ObjectDisposedException(nameof(JournalRuntime));
        if (bank != null) return;
        ownerThread = Environment.CurrentManagedThreadId; LoadError = null;
        try
        {
            Require(!LegacyActive, "The legacy economy writer is active; journal activation is refused.");
            string world = api.WorldManager.SaveGame.SavegameIdentifier; Text(world);
            Require(options.InventoryAdapters || !Directory.EnumerateFileSystemEntries(api.GetOrCreateDataPath("FactionFrameworkJournalInventory/" + JournalPersistence.Hash(world))).Any(),
                "Inventory provider evidence requires its host/recovery adapter before this ledger-only host can start.");
            var catalogue = configured();
            if (options.CatalogueAdapters)
                CurrencyService.ValidateCatalogue(api.World, catalogue, CatalogueFactions == null ? null : HasCurrencyFactionType);
            else catalogue.Validate();
            string json = JsonSerializer.Serialize(catalogue);
            var planner = new JournalCurrencyPlanner(api.World);
            parcelCurrency = new(() => { Read(); }, tag => planner.RequireCurrency(Read(), tag), (tag, amount) => planner.FormatAmount(Read(), tag, amount),
                (tag, amount) => CurrencyAmountFormatter.Breakdown(tag, planner.Catalogue(Read()).Currencies[tag], amount));
            store = new WorldSaveJournalStore(api); policy = new(api, factions, planner, EnsureWritable);
            var files = JournalArchiveFiles.ForWorld(api);
            if (store.Read(JournalPersistence.RootKey) != null) bank = JournalCoordinator.Open(store, policy, world, limits, files);
            else
            {
                Require(options.AllowFreshInitialization, "No journal exists; fresh initialization was not explicitly enabled.");
                Require(!EconomyStartupSelection.HasJournalEvidence(api, world) && !EconomyStartupSelection.HasLegacyEvidence(api, world),
                    "Prior framework/recovery/archive data exists; restore it or use a fresh development world. No migration or reset was performed.");
                bank = JournalCoordinator.Create(store, policy, new(world, 0, json, [], [], [], [], []), false, limits, files);
            }
            Require(options.CatalogueAdapters || bank.Read().CatalogueHash == JournalPersistence.CatalogueHash(json),
                "Configured catalogue differs from accepted journal state; catalogue recovery adapter is required.");
            var snapshot = bank.Snapshot();
            Require(feeFactions != null || snapshot.Transactions.All(t => t.Terms.Origin.Service != JournalGameplayFees.Origin),
                "Saved gameplay fees require their domain and recovery adapter.");
            Require(billingDomain != null || bank.Manifest.BillingCalendar == null, "The saved billing calendar requires its domain adapter.");
            Require(options.ParcelAdapters || snapshot.Transactions.All(t => t.Terms.Origin.Service is not ("parcelsale" or "parcelrefund" or "parcel-ledger" or "parcelpurchase")), "Parcel history requires its domain/recovery adapter.");
            Require(options.CofferAdapters || snapshot.Coffers == null || snapshot.Coffers.Count == 0, "Coffer reservations require their host adapter.");
            Require(options.InventoryAdapters || snapshot.Transactions.All(t => t.Evidence.All(e => e.Kind is not (EvidenceKind.InventoryFunding or EvidenceKind.InventoryDelivery))),
                "Inventory provider receipts require their host/recovery adapter even when their transactions are finalized.");
            Require(billing != null || snapshot.Transactions.All(t => t.Terms.Origin.Service is not ("billing" or "billing-refund") || t.InventoryPlans == null),
                "Carried bill payment evidence requires its billing adapter.");
            Require(snapshot.Transactions.All(t => t.FinalizedUtc != null || t.Terms.Origin.Service == "ledger" && t.Operation == null && t.Evidence.IsEmpty
                && t.Terms.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Adjustment or JournalTransactionKind.LedgerAdministration
                || billing != null && t.Terms.Origin.Service == "billing" && t.Terms.Kind == JournalTransactionKind.Charge && t.Terms.ContextJson != null
                || billing != null && options.InventoryAdapters && t.Terms.Origin.Service == "billing-refund" && t.Terms.Kind == JournalTransactionKind.Refund && t.Terms.Payee.Kind == PartyKind.Player
                || options.InventoryAdapters && t.Terms.Origin.Service == "inventory" && t.Terms.ContextJson != null && t.Terms.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Withdrawal or JournalTransactionKind.Deposit
                || feeFactions != null && t.Terms.Origin.Service == JournalGameplayFees.Origin && t.Terms.Kind == JournalTransactionKind.ConditionalPayment
                || options.ParcelAdapters && t.Terms.ContextJson != null && (t.Terms.Origin.Service is "parcelsale" or "parcelpurchase" && t.Terms.Kind == JournalTransactionKind.ConditionalPayment || t.Terms.Origin.Service == "parcelrefund" && t.Terms.Kind == JournalTransactionKind.Refund)),
                "Unresolved feature/provider work requires its recovery adapter before this ledger-only host can start.");
            planner.ValidateOpening(snapshot);
            Ledgers = new(bank, policy, planner, Notify, Capacity);
            if (billing != null)
            {
                Billing = new(bank, policy, planner, Ledgers, billing, Capacity, Notify);
                policy.Billing = Billing;
                BillingResolution = new(bank, policy, planner, Billing, Capacity, Notify);
                policy.BillingResolution = BillingResolution;
                BillingBatches = new(Billing, Read);
                if (billingDomain != null)
                {
                    if (options.BillingPublication != JournalBillingPublication.SaveImage)
                        BillingNativeSave = new(api, world, options.BillingPublication == JournalBillingPublication.RequestNativeSave);
                    BillingCalendar = new(bank, Billing, BillingBatches, billingDomain,
                        sequence => BillingNativeSave?.Published(sequence) ?? store.PublishedThrough(world, sequence), EnsureWritable);
                    billingDomain.Attach(BillingCalendar, bank);
                    policy.BillingCalendar = BillingCalendar;
                    Ledgers.Unfrozen = creditor => QueueBillingDelivery(creditor);
                }
            }
            Require(dissolution != null || snapshot.Ledgers.All(l => l.Closed || l.DissolutionApproval == null && l.DisposalSettings == null),
                "Open dissolution approvals require their faction lifecycle adapter.");
            Require(dissolution?.TaxParcels != null || !bank.Read().TaxReceivableResolutions.Any(),
                "Saved dissolution receivables require their tax and faction lifecycle adapter.");
            if (dissolution != null)
            {
                if (dissolution.Lifecycle != null && BillingNativeSave == null)
                    domainNativeSave = new(api, world, requestEnabled: true);
                var environment = dissolution with { DisposalAllowed = choice => economySettings?.AllowedDisposalPolicies.Contains(choice) ?? dissolution.DisposalAllowed(choice) };
                Dissolution = new(api, bank, policy, planner, factions, environment,
                    sequence => (BillingNativeSave ?? domainNativeSave)?.Published(sequence) ?? store.PublishedThrough(world, sequence), Capacity, Notify);
                policy.Dissolution = Dissolution;
                if (dissolution.Lifecycle is { } lifecycle) Dissolution.Attach(lifecycle);
            }
            if (options.InventoryAdapters)
            {
                inventoryProvider = new(api, bank.Read, EnsureWritable, inventoryFiles,
                    options.RecoverUnpublishedInventory ? BillingNativeSave!.SavedRoot : null,
                    options.RecoverUnpublishedInventory ? BillingNativeSave!.ReadPersistedPlayer : null);
                var rules = new JournalInventoryPaymentPolicy(api, planner, () => inventoryProvider, policy.RequireLedgerRight);
                policy.Inventory = rules; policy.InventoryProvider = inventoryProvider;
                Inventory = new(bank, policy, planner, inventoryProvider, rules, Capacity, Notify);
                if (Billing != null)
                {
                    BillingInventory = new(bank, policy, Billing, planner, inventoryProvider, rules, Capacity, Notify);
                    policy.BillingInventory = BillingInventory;
                }
                if (options.CofferAdapters)
                {
                    Coffers = new(api, bank, policy, planner, Inventory, cofferWorld ?? new JournalCofferWorld(api), Capacity, Notify);
                    policy.Coffers = Coffers; rules.CofferAccess = Coffers.RequireTransfer; Coffers.ValidateOpening();
                }
                Inventory.Load();
                BillingInventory?.Load();
                if (feeFactions != null)
                {
                    Require(feeFactions.IsLoaded, "Load the faction and SoI register before gameplay fees.");
                    GameplayFees = new(api, feeFactions, bank, policy, planner, inventoryProvider, Capacity, Notify);
                    policy.GameplayFees = GameplayFees;
                    GameplayFees.Load(snapshot.Transactions);
                }
                if (options.ParcelAdapters)
                {
                    Require(parcelService?.IsLoaded == true, "The parcel register must be loaded before its journal adapter.");
                    var domain = new JournalParcelDomain(api, parcelService, bank.Read, factions,
                        landPolicy ?? (kind => parcelCommands?.LandPolicy(kind) ?? throw new InvalidOperationException("Land acquisition policy is unavailable.")));
                    var salePolicy = new JournalParcelPolicy(planner, domain, inventoryProvider, policy.RequireLedgerRight, rules.Online);
                    policy.Parcels = salePolicy;
                    Parcels = new(api, parcelService, bank, policy, salePolicy, domain, planner, inventoryProvider, Capacity, Notify); Parcels.Load();
                }
                api.Event.PlayerNowPlaying += OnPlayerNowPlaying;
                foreach (var player in api.Server.Players.Where(p => p.ConnectionState == EnumClientState.Playing))
                    if (RecoverUnpublishedInventory(player)) RecoverPlayer(player);
            }
            if (options.CatalogueAdapters)
            {
                catalogueFile = new(api, world);
                if (catalogueFile.Complete(bank.Read())) json = bank.Read().CatalogueJson;
                if (BillingNativeSave == null) domainNativeSave ??= new(api, world, requestEnabled: true);
                catalogueAdapter = new(bank, policy, planner, json, ReferencedCurrency, Capacity);
                policy.Catalogue = catalogueAdapter;
                ApplyStartupCatalogue(DateTimeOffset.UtcNow);
            }
            nextArchive = nextCleanup = DateTimeOffset.UtcNow.AddMinutes(1);
            tick = api.Event.RegisterGameTickListener(_ => Pulse(DateTimeOffset.UtcNow), options.TickMilliseconds);
            if (Coffers != null)
            {
                CofferBackends.Attach(api.World, Coffers); Changed += Coffers.Refresh;
                // Access revocation/view refresh must not wait for checkpoint,
                // archive or financial-recovery backoff in Pulse.
                cofferTick = api.Event.RegisterGameTickListener(_ => Coffers?.Refresh(), 250);
            }
        }
        catch (Exception error)
        {
            LoadError = error;
            if (Coffers != null) { CofferBackends.Detach(api.World, Coffers); Changed -= Coffers.Refresh; Coffers.Dispose(); Coffers = null; }
            if (tick != 0) { api.Event.UnregisterGameTickListener(tick); tick = 0; }
            if (cofferTick != 0) { api.Event.UnregisterGameTickListener(cofferTick); cofferTick = 0; }
            api.Event.PlayerNowPlaying -= OnPlayerNowPlaying;
            Dissolution?.Dispose();
            BillingNativeSave?.Dispose(); BillingNativeSave = null;
            domainNativeSave?.Dispose(); domainNativeSave = null;
            billingDomain?.Dispose(); BillingCalendar = null; BillingInventory = null; BillingResolution = null;
            inventoryProvider?.Dispose(); inventoryProvider = null; Inventory = null; GameplayFees = null; Parcels = null; Dissolution = null; Billing = null; BillingBatches = null; catalogueAdapter = null; bank = null; policy = null; store?.Dispose(); store = null;
            api.Logger.Error("[FactionFramework] Inactive journal host requires review: " + error.Message);
        }
    }
    private bool ReferencedCurrency(string tag) => catalogueReferences?.Invoke(tag) == true
        || CatalogueFactions?.InfluenceReferencesCurrency(tag) == true
        || billingDomain?.ReferencesCurrency(tag) == true
        || !ReferenceEquals(parcelService, billingDomain?.Parcels) && parcelService?.IsCurrencyReferenced(tag) == true
        || (parcelCommands?.ReferencesCurrency(tag) ?? options.ParcelAdapters && landPolicy == null
            && (api.LoadModConfig<ParcelWildernessConfig>(ParcelWildernessService.ConfigName)?.CurrencyTag == tag
                || api.LoadModConfig<ParcelWildernessConfig>(ParcelBoundaryService.ConfigName)?.CurrencyTag == tag))
        || options.CofferAdapters && feeFactions != null && api.LoadModConfig<EconomyConfig>(EconomyService.ConfigName)?.CofferCost?.CurrencyId == tag
        || bank?.Read().HasOpenRecurringCharge(tag) == true;

    private FactionService? CatalogueFactions => feeFactions ?? billingDomain?.Factions;
    internal bool HasCatalogueCommands => catalogueAdapter != null;
    internal bool HasCurrencyFactionType(string id) => CatalogueFactions?.HasCurrencyFactionType(id) == true;
    internal CurrencyCatalogue CurrencySnapshot() => JsonSerializer.Deserialize<CurrencyCatalogue>(Read().CatalogueJson)!;
    private JournalBillingNativeSave CatalogueSave => BillingNativeSave ?? domainNativeSave!;
    private bool CatalogueSettlementBusy => Dissolution?.HasPendingApproval == true
        || BillingCalendar?.PendingBilling != null || BillingCalendar?.PendingCutoff != null;

    internal FactionOperationResult EditCurrencyCatalogue(Caller caller, string operation, Action<CurrencyCatalogue> edit, DateTimeOffset utc)
    {
        RequireAdministrator(caller);
        EnsureWritable();
        var adapter = catalogueAdapter ?? throw new InvalidOperationException("Journal catalogue commands are unavailable.");
        Require(!adapter.Pending, "An earlier currency configuration is pending. Resolve it before editing.");
        Require(fileBasedCatalogueSequence == null || CatalogueSave.Published(fileBasedCatalogueSequence.Value),
            "Wait for the reloaded currency catalogue to reach the native save, then edit it.");
        var file = catalogueFile!;
        var (source, hash) = file.Read();
        var read = Read();
        if (!file.Owns(hash) && JournalPersistence.CatalogueHash(JsonSerializer.Serialize(source)) != read.CatalogueHash)
        {
            CurrencyCatalogueMigration.AdvanceCounters(source);
            Require(JournalPersistence.CatalogueHash(JsonSerializer.Serialize(source)) == read.CatalogueHash,
                "Currency configuration changed on disk. Run /currency reload.");
        }
        var draft = CurrencySnapshot();
        edit(draft);
        CurrencyService.ValidateCatalogue(api.World, draft, CatalogueFactions == null ? null : HasCurrencyFactionType);
        CurrencyCatalogueMigration.AdvanceCounters(draft);
        Require(!CatalogueSettlementBusy, "Finish billing or faction dissolution before changing the currency catalogue.");
        var json = JsonSerializer.Serialize(draft);
        var receipt = adapter.Apply(caller, json, "catalogue.edit", "Currency command: " + operation, utc, () => file.Stage(hash));
        if (receipt == null) return FactionOperationResult.Success("Currency catalogue already matches.");
        cataloguePublication = receipt.LastSequence;
        Notify();
        return FactionOperationResult.Success($"Currency catalogue applied. Transaction: {receipt.TransactionId}. Configuration follows the native save.");
    }

    internal FactionOperationResult ReloadCurrencyCatalogue(Caller caller, DateTimeOffset utc)
    {
        RequireAdministrator(caller);
        EnsureWritable();
        var adapter = catalogueAdapter ?? throw new InvalidOperationException("Journal catalogue commands are unavailable.");
        var file = catalogueFile!;
        var (source, hash) = file.Read();
        if (cataloguePublication != null && file.Owns(hash))
            return FactionOperationResult.Success("The accepted currency catalogue is queued for configuration publication after the native save.");
        long prior = Math.Max(cataloguePublication ?? 0, fileBasedCatalogueSequence ?? 0);
        Require(prior == 0 || CatalogueSave.Published(prior),
            "Wait for the previous currency catalogue edit to reach the native save, then reload.");
        CurrencyService.ValidateCatalogue(api.World, source, CatalogueFactions == null ? null : HasCurrencyFactionType);
        Require(!CatalogueSettlementBusy, "Finish billing or faction dissolution before changing the currency catalogue.");
        string original = JsonSerializer.Serialize(source);
        CurrencyCatalogueMigration.AdvanceCounters(source);
        string updated = JsonSerializer.Serialize(source);
        bool normalizeFile = original != updated;
        var receipt = adapter.Apply(caller, updated, "catalogue.reload", "Validated currency configuration reloaded by an administrator.", utc,
            normalizeFile ? () => file.Stage(hash) : () => file.VerifySource(hash));
        if (normalizeFile && receipt != null) cataloguePublication = receipt.LastSequence;
        if (receipt == null) return FactionOperationResult.Success("Currency catalogue already matches the configuration.");
        fileBasedCatalogueSequence = receipt.LastSequence;
        Notify();
        return FactionOperationResult.Success($"Currency catalogue reloaded. Transaction: {receipt.TransactionId}.");
    }

    private void ApplyStartupCatalogue(DateTimeOffset utc)
    {
        if (catalogueAdapter?.Pending != true || utc < retryCatalogue) return;
        if (!catalogueAdapter.CanApply || CatalogueSettlementBusy)
        {
            retryCatalogue = utc.AddMinutes(1);
            return;
        }
        try
        {
            if (catalogueAdapter.ApplyConfigured(utc))
            {
                fileBasedCatalogueSequence = Read().Sequence;
                Notify();
            }
        }
        catch (InvalidOperationException) when (bank!.IsCheckpointing) { retryCatalogue = utc.AddMinutes(1); }
    }
    private void Thread()
    { if (disposed) throw new ObjectDisposedException(nameof(JournalRuntime)); Require(ownerThread == Environment.CurrentManagedThreadId, "Journal host must run on its owning server thread."); }
    private void EnsureWritable()
    {
        Thread(); Require(IsReady && !LegacyActive, "Journal host is unavailable or a legacy writer is active."); store!.EnsureReady();
    }
    private void Capacity(int pages)
    {
        EnsureWritable();
        if (pages > 0 && bank!.Manifest.JournalPages.Length + pages > limits.MaxJournalPages)
        {
            if (!bank.IsCheckpointing) bank.BeginCheckpoint();
            throw new InvalidOperationException("Checkpoint is catching up; retry this unchanged request after it finishes. No payment stage was added.");
        }
    }
    internal JournalReadView Read() { Thread(); Require(IsReady, "Journal host is unavailable."); return bank!.Read(); }
    internal bool PrepareCheckpoint()
    {
        EnsureWritable();
        return !bank!.IsCheckpointing && bank.BeginCheckpoint();
    }
    internal ParcelCurrencyAccess ParcelCurrency => parcelCurrency;
    internal JournalParcelCommands? ParcelCommands => parcelCommands;

    internal JournalTaxCommands TaxCommands()
    {
        EnsureWritable();
        Require(billingDomain != null && BillingCalendar != null && BillingResolution != null, "The journal billing adapter is unavailable.");
        return billingCommands ??= new JournalTaxCommands(api, billingDomain.Factions, billingDomain.Parcels, this);
    }

    internal void RegisterBillingCommands(InfluenceService? influence = null)
    {
        EnsureWritable();
        Require(!billingCommandsRegistered, "Journal billing commands already have an owner.");
        RequireAvailableLedgerCommand();
        var commands = TaxCommands();
        var payments = new ParcelTaxPaymentCommands(api, billingDomain!.Parcels, billingDomain.Factions, commands);
        var log = new ParcelTaxCreditorLog(api, billingDomain.Parcels, billingDomain.Factions, this);
        var notebooks = inventoryProvider == null ? null : new ParcelTaxNotebookService(api, billingDomain.Parcels, billingDomain.Factions, log, inventoryProvider);
        ModCommandRegistration.RegisterJournalBilling(api, payments, commands, log, notebooks, influence);
        notebooks?.RegisterNetwork(() => IsReady);
        billingCommandsRegistered = true;
        RegisterLedgerCommand();
    }

    internal void RegisterEconomyCommands(System.Func<string, FactionRecord?> findFaction)
    {
        EnsureWritable();
        Require(Inventory != null && economyCommands == null && !api.ChatCommands.Any(entry => entry.Key == "currency"),
            "Journal economy commands require the inventory adapter and an unused currency command.");
        RequireAvailableLedgerCommand();
        var commands = new JournalEconomyCommands(api, findFaction, this, policy!);
        ModCommandRegistration.RegisterJournalCurrency(api, commands, this, commandScope);
        economyCommands = commands;
        api.Event.PlayerDisconnect += commands.Disconnect;
        RegisterLedgerCommand();
    }

    internal void RegisterCofferCommands(System.Func<string, FactionRecord?> findFaction)
    {
        EnsureWritable();
        Require(Coffers != null && GameplayFees != null && cofferCommands == null && !api.ChatCommands.Any(entry => entry.Key == "coffer"),
            "Journal Coffer commands require the Coffer and gameplay fee adapters and an unused Coffer command.");
        var config = economySettings ?? ReadEconomySettings(allowInitialize: true);
        var commands = new JournalCofferCommands(api, this, policy!, findFaction, config);
        ModCommandRegistration.RegisterJournalCoffer(api, commands, commandScope);
        cofferCommands = commands;
        api.Event.PlayerDisconnect += commands.Disconnect;
    }

    internal void RegisterParcelCommands(System.Func<string, FactionRecord?> findFaction, bool structuralCommands = false)
    {
        EnsureWritable();
        Require(Parcels != null && parcelService != null && parcelCommands == null && landPolicy == null,
            "Journal parcel payment commands require the parcel adapter and its file-backed land policies.");
        var commands = new JournalParcelCommands(api, parcelService, this, findFaction, parcelCurrency);
        ModCommandRegistration.RegisterJournalParcel(api, commands, structuralCommands, commandScope);
        parcelCommands = commands;
        commands.Start();
    }

    private void RequireAvailableLedgerCommand()
        => Require(ledgerCommandsRegistered || !api.ChatCommands.Any(entry => entry.Key == "ledger"),
            "Journal commands require an unused ledger command.");

    private void RegisterLedgerCommand()
    {
        if (ledgerCommandsRegistered) return;
        ModCommandRegistration.RegisterLedger(api, args => ModCommandHandlers.OnJournalLedger(args, economyCommands, billingCommands), commandScope);
        ledgerCommandsRegistered = true;
    }
    internal ParcelTaxScheduler StartBillingCalendar(ParcelTaxClockCommands clockCommands)
    {
        EnsureWritable();
        Require(BillingCalendar != null && billingDomain != null && clockCommands.Installed && billingScheduler == null
            && billingDomain.Parcels.TaxScheduler == null && billingDomain.Factions.SynchronizeMembershipTaxes == null,
            "Journal billing requires an installed clock hook and exclusive ownership of the calendar scheduler.");
        var scheduler = new ParcelTaxScheduler(api, billingDomain.Parcels, clockCommands, BillingCalendar, billingDomain.Factions);
        billingScheduler = scheduler;
        billingDomain.Factions.SynchronizeMembershipTaxes = () => scheduler.Synchronize();
        QueueBillingDelivery(null);
        scheduler.Start();
        if (!scheduler.Ready)
        {
            scheduler.Dispose();
            billingScheduler = null;
            billingDomain.Factions.SynchronizeMembershipTaxes = null;
            throw new InvalidOperationException("Could not start the journal calendar; inspect the server log.");
        }
        return scheduler;
    }
    private void QueueBillingDelivery(Party? creditor)
    {
        try { BillingCalendar?.QueueHeldCredits(creditor, api.World.Calendar.TotalDays); }
        catch (Exception error) { api.Logger.Warning("[FactionFramework] Held bill credit remains pending after ledger status change: " + error.Message); }
    }
    internal bool IsBillingBatchPublished(JournalBillingBatchResult batch)
    {
        EnsureWritable();
        return batch.ThroughSequence == 0 || store!.PublishedThrough(bank!.Read().WorldId, batch.ThroughSequence);
    }

    internal static void RequireAdministrator(Caller caller)
        => Require(caller.HasPrivilege(Privilege.controlserver), "Administrator privilege required.");

    internal void RequireBillingReady(string action)
    {
        EnsureWritable();
        Require(billingScheduler?.Synchronize() != false && BillingCalendar?.PendingBilling == null && BillingCalendar?.PendingCutoff == null,
            "Finish the pending tax cutoff before " + action + ".");
    }

    private EconomyConfig ReadEconomySettings(bool allowInitialize = false)
    {
        var config = ConfigurationInitialization.Read<EconomyConfig>(api, EconomyService.ConfigName, allowInitialize);
        config.Validate();
        Require(config.CofferRequirements.All(r => api.World.GetItem(new AssetLocation(r.ItemCode)) != null), "Unknown Coffer requirement item.");
        if (config.CofferCost != null) Coffers?.RequireCurrency(config.CofferCost.CurrencyId);
        return config;
    }

    internal void ReloadEconomySettings(Caller caller)
    {
        RequireAdministrator(caller);
        EnsureWritable();
        var candidate = ReadEconomySettings();
        economySettings = candidate;
        cofferCommands?.ApplyConfig(candidate);
        if (billingDomain != null) billingDomain.Pacing = candidate;
        nextArchive = DateTimeOffset.UtcNow;
    }

    internal JournalArchiveLimits ArchiveLimits => new(economySettings?.HistoryRetentionDays ?? options.HistoryRetentionDays,
        economySettings?.HistoryArchiveBatchSize ?? options.ArchiveBatchTransactions);
    internal bool AutomaticArchives => economySettings?.HistoryArchiveEnabled ?? options.AutomaticArchives;

    internal (JournalArchiveResult Result, bool CheckpointStarted) Archive(Caller caller, DateTimeOffset utc, bool preview)
    {
        RequireAdministrator(caller);
        EnsureWritable();
        if (!preview && bank!.IsCheckpointing) return (new(0, 0, 0, null), true);
        var result = policy!.Run(caller, () => bank!.CompactHistory(EconomyService.Actor(caller), utc, ArchiveLimits, preview));
        if (result.File != null) cleanupDue = true;
        // Archive only checkpointed history. The existing tick loop advances this work in bounded steps.
        return (result, !preview && result.File == null && bank!.BeginCheckpoint());
    }

    internal TransactionSummary RecoveryTarget(string id)
    {
        Id(id);
        var read = Read();
        var transaction = read.Transaction(id);
        if (transaction == null && inventoryProvider?.Find(id) is { } native)
            transaction = read.Transaction(native.Operation.Request.TransactionId);
        if (transaction == null) throw new InvalidOperationException("Unknown transaction or inventory receipt ID.");
        if (transaction.Terms.Origin.Service == "parcelrefund" || transaction.Terms is { Origin.Service: "inventory", Kind: JournalTransactionKind.Refund })
            return read.Transaction(transaction.Terms.OriginalTransactionId!) ?? throw new RecoveryRequiredException("The original transaction is unavailable.");
        return transaction;
    }

    internal T ReadAudit<T>(System.Func<System.Collections.Generic.IEnumerable<JournalCommit>, T> read, string? transaction = null,
        System.Collections.Generic.IReadOnlySet<string>? transactions = null)
    {
        EnsureWritable();
        Require(!typeof(System.Threading.Tasks.Task).IsAssignableFrom(typeof(T)) && typeof(T) != typeof(System.Threading.Tasks.ValueTask)
            && !(typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(System.Threading.Tasks.ValueTask<>)), "Audit callback must finish synchronously.");
        auditDepth++; store!.CancelRetirement();
        try
        {
            var result = read(bank!.AuditHistory(transaction, transactions));
            Require(result is not System.Collections.Generic.IEnumerable<JournalCommit>
                || result is System.Collections.Generic.IReadOnlyCollection<JournalCommit> or System.Collections.Generic.ICollection<JournalCommit>, "Materialize audit results inside the callback.");
            return result;
        }
        finally { auditDepth--; }
    }
    internal void Pulse(DateTimeOffset utc)
    {
        if (!IsReady || auditDepth != 0) return;
        if ((BillingNativeSave ?? domainNativeSave) is { } nativeSave)
        {
            try
            {
                EnsureWritable();
                long? cutoff = BillingCalendar?.PendingCutoff is { Paused: false } && BillingCalendar.PendingBilling?.Paused != true
                    ? BillingCalendar.CutoffPublicationSequence : null;
                long required = Math.Max(Math.Max(cutoff ?? 0, Dissolution?.PendingPublication ?? 0),
                    Math.Max(fileBasedCatalogueSequence ?? 0, cataloguePublication ?? 0));
                nativeSave.Poll(required != 0 || options.RecoverUnpublishedInventory && nativeSave.LastWrite == null ? required : null);
                nativeSave.PollInventoryRecovery(inventoryProvider?.WalletRollbackNeedsSave == true);
                Dissolution?.ObservePublication();
                if (fileBasedCatalogueSequence is { } loaded && nativeSave.Published(loaded)) fileBasedCatalogueSequence = null;
                if (cataloguePublication is { } sequence && nativeSave.Published(sequence))
                {
                    catalogueFile!.Complete(Read());
                    cataloguePublication = null;
                }
            }
            catch (Exception error) { api.Logger.Warning("[FactionFramework] Native journal save or catalogue file publication deferred: " + error.Message); }
        }
        if (utc < retryMaintenance) return;
        try
        {
            EnsureWritable(); Require(utc.Offset == TimeSpan.Zero, "Maintenance timestamps must be UTC.");
            if (bank!.IsCheckpointing) { bank.StepCheckpoint(); return; }
            if (bank.Manifest.JournalPages.Length >= options.CheckpointAfterPages || AutomaticArchives && utc >= nextArchive && bank.Manifest.LastSequence > bank.Manifest.CheckpointSequence)
            { bank.BeginCheckpoint(); bank.StepCheckpoint(); return; }
            if (AutomaticArchives && utc >= nextArchive)
            {
                var result = AsServer(() => bank.CompactHistory("server", utc, ArchiveLimits));
                nextArchive = result.Commits > 0 ? utc.AddMinutes(1) : utc.AddDays(1); cleanupDue |= result.Commits > 0;
            }
            if (utc >= nextCleanup) cleanupDue = true;
            Inventory?.Pulse(utc);
            Parcels?.Pulse(utc);
            GameplayFees?.Pulse(utc);
            ApplyStartupCatalogue(utc);
            MaintenanceError = null;
        }
        catch (Exception error)
        {
            MaintenanceError = error; nextArchive = utc.AddDays(1); nextCleanup = utc.AddMinutes(1); retryMaintenance = utc.ToUniversalTime().AddMinutes(1);
            api.Logger.Warning("[FactionFramework] Journal maintenance deferred: " + error.Message);
        }
    }
    internal void FlushForShutdown()
    {
        // Vintage Story 1.22.7 disposes server mods before writing the final
        // save, so the ordinary GameWorldSave subscription cannot publish it.
        if (!IsReady || !store!.HasUnpublishedData) return;
        try { store.Flush(); }
        catch (JournalRecoveryException error)
        { api.Logger.Error("[FactionFramework] Final journal publication requires review: " + error.Message); }
    }

    private void BeforeSave()
    {
        if (!IsReady || !cleanupDue || auditDepth != 0 || bank!.IsCheckpointing) return;
        try
        {
            EnsureWritable();
            var plan = AsServer(() => bank.PrepareRetirement("server"));
            cleanupDue = plan.Pages > 0 || store!.HasUnpublishedData; nextCleanup = DateTimeOffset.UtcNow.AddDays(1);
        }
        catch (Exception error)
        { MaintenanceError = error; cleanupDue = false; nextCleanup = DateTimeOffset.UtcNow.AddMinutes(1); api.Logger.Warning("[FactionFramework] Journal cleanup preparation deferred: " + error.Message); }
    }
    private T AsServer<T>(System.Func<T> action) => policy!.Run(new Caller { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] }, action);
    private void OnPlayerNowPlaying(IServerPlayer player)
    {
        if (!RecoverUnpublishedInventory(player)) return;
        // Accepted operations still use the normal next-tick login recovery.
        api.Event.RegisterCallback(_ => {
            if (!IsReady || player.ConnectionState != EnumClientState.Playing) return;
            try { RecoverPlayer(player); }
            catch (Exception error) { api.Logger.Warning("[FactionFramework] Inventory recovery pending: " + error.Message); }
        }, 1);
    }

    private bool RecoverUnpublishedInventory(IServerPlayer player)
    {
        try { inventoryProvider?.RollbackUnpublished(player); }
        catch (Exception error)
        {
            api.Logger.Error($"[FactionFramework] Forced-stop inventory recovery for {player.PlayerUID} requires review: {error.Message}");
            player.Disconnect("Your inventory needs administrator review after an interrupted economy operation.");
            return false;
        }
        return true;
    }

    private void RecoverPlayer(IServerPlayer player)
    {
        var now = DateTimeOffset.UtcNow;
        Inventory?.RecoverPlayer(player, now);
        Parcels?.RecoverPlayer(player, now);
        BillingInventory?.RecoverPlayer(player, now);
        GameplayFees?.RecoverPlayer(player, now);
    }
    private void Notify()
    {
        if (Changed == null) return;
        foreach (Action listener in Changed.GetInvocationList())
            try { listener(); } catch (Exception error) { api.Logger.Warning("[FactionFramework] Journal view refresh pending: " + error.Message); }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        api.Event.SaveGameLoaded -= Load; api.Event.GameWorldSave -= BeforeSave;
        store?.Dispose();
        api.Event.PlayerNowPlaying -= OnPlayerNowPlaying;
        if (economyCommands != null) api.Event.PlayerDisconnect -= economyCommands.Disconnect;
        if (cofferCommands != null) api.Event.PlayerDisconnect -= cofferCommands.Disconnect;
        parcelCommands?.Dispose();
        if (tick != 0) api.Event.UnregisterGameTickListener(tick);
        if (cofferTick != 0) api.Event.UnregisterGameTickListener(cofferTick);
        if (Coffers != null) { CofferBackends.Detach(api.World, Coffers); Changed -= Coffers.Refresh; Coffers.Dispose(); }
        if (billingScheduler != null)
        {
            billingScheduler.Dispose();
            billingDomain!.Factions.SynchronizeMembershipTaxes = null;
        }
        billingDomain?.Dispose();
        BillingNativeSave?.Dispose();
        domainNativeSave?.Dispose();
        Dissolution?.Dispose(); inventoryProvider?.Dispose(); Changed = null;
    }
}
