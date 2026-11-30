using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    // Composition root: creates services, registers commands and manages events.
    public partial class FactionFrameworkModSystem : ModSystem
    {
        private ICoreServerAPI? serverApi;
        private FactionService? factions;
        public FactionService? Factions => factions;
        private FactionSynchronizationService? synchronization;
        private FactionInvitationService? invitations;
        private FactionPromotionListener? promotionListener;
        private FactionNativeGroupCommandGuard? nativeGroupCommandGuard;
        private CurrencyService? currency;
        private ModCommandHandlers? commandHandlers;
        public CurrencyService? Currencies => currency;
        public EconomyService? Economy { get; private set; }
        public InfluenceService? Influence { get; private set; }
        public ParcelAuthorityService? Authority { get; private set; }
        public InfluenceMaintenanceService? InfluenceMaintenance { get; private set; }
        public FactionTypeService? FactionTypes { get; private set; }
        public ParcelPaymentService? ParcelPayments { get; private set; }
        private ParcelService? parcels;
        private CurrencyLedgerService? ledger;
        public CurrencyLedgerService? Ledger => ledger;
        private ParcelSaleService? sales;
        public ParcelSaleService? Sales => sales;
        public ParcelDocumentService? Documents { get; private set; }
        private ParcelGiftService? gifts;
        public ParcelGiftService? Gifts => gifts;
        private ParcelBoundaryService? boundaries;
        public ParcelBoundaryService? Boundaries => boundaries;
        private ParcelWildernessService? wilderness;
        public ParcelWildernessService? Wilderness => wilderness;
        private ParcelNativeClaimCommandGuard? parcelClaimGuard;
        private ParcelTaxClockCommands? parcelTaxClock;
        private ParcelTaxScheduler? parcelTaxScheduler;
        private long parcelRetryListener;
        public ParcelService? Parcels => parcels;
        internal TaxNotebookReader? TaxNotebookReader { get; private set; }

        public override void Start(ICoreAPI api)
        {
            base.Start(api);
            api.RegisterBlockClass("EconomyCoffer", typeof(BlockEconomyCoffer));
            api.RegisterBlockEntityClass("EconomyCoffer", typeof(BlockEntityEconomyCoffer));
            api.RegisterItemClass("ParcelTaxNotebook", typeof(ItemTaxNotebook));
        }

        public override void StartClientSide(Vintagestory.API.Client.ICoreClientAPI api)
        {
            base.StartClientSide(api);
            TaxNotebookReader = new TaxNotebookReader(api);
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            // Loads services into mod engine
            base.StartServerSide(api);

            serverApi = api;
            string? backend = System.Environment.GetEnvironmentVariable(BackendVariable);
            if (backend == "journal")
            {
                api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, StartJournalWorld);
                api.Event.ServerRunPhase(EnumServerRunPhase.Shutdown, SaveJournalWorld);
                return;
            }
            if (!string.IsNullOrEmpty(backend) && backend != "legacy")
            {
                api.Logger.Error("[FactionFramework] Unknown economy backend. Set " + BackendVariable + " to journal or legacy.");
                return;
            }

            var requirements = new FactionRequirementService(api);

            var types = new FactionTypeService(api, requirements);
            FactionTypes = types;

            factions = new FactionService(api, types);
            currency = new CurrencyService(api, types, factions);
            Economy = new EconomyService(api, factions, currency);
            currency.CommitCatalogue = Economy.ChangeCatalogue;
            currency.Journal.EconomyActionCommitted = Economy.HasCommitted;
            currency.Journal.WalletActionCommitted = Economy.HasWalletPosting;
            currency.Journal.RequireWalletReceipts = Economy.RequireWalletReceipts;
            currency.Journal.TaxInventoryActionCommitted = Economy.HasTaxInventoryFunding;
            factions.CheckEconomyRemoval = Economy.CheckRemoval;
            factions.ApplyEconomyRemoval = Economy.ApplyRemoval;
            factions.Changed += Economy.Notify;
            factions.InventoryJournal = currency.Journal;
            requirements.Currency = currency;
            parcels = new ParcelService(api, factions: factions);
            Economy.TaxParcels = parcels;
            parcels.FormatTaxReminderAmount = currency.FormatAmount;
            Authority = new ParcelAuthorityService(api, factions, types, parcels);
            Authority.Start();
            currency.Journal.ParcelActionCommitted = parcels.HasCompletedPurchaseTransaction;
            currency.Journal.InfluenceActionCommitted = factions.HasInfluenceOutcome;
            Influence = new InfluenceService(api, types, factions, parcels, currency, Economy);
            currency.Journal.SaleActionCommitted = parcels.HasCompletedSale;
            ParcelPayments = new ParcelPaymentService(currency, parcels, Economy);
            ledger = new CurrencyLedgerService(parcels, currency, Economy);
            sales = new ParcelSaleService(api, parcels, factions, currency, ledger, payments: ParcelPayments);
            Documents = new ParcelDocumentService(api, parcels, currency.Journal);
            var purchaseService = new ParcelPurchaseService(api, parcels, factions, currency, payments: ParcelPayments);
            wilderness = new ParcelWildernessService(api, parcels, currency, purchaseService);
            boundaries = new ParcelBoundaryService(api, parcels, currency, purchaseService);
            Authority.AcquisitionSelection = wilderness.ReadTerritorySelection;
            Authority.ExpansionSelection = boundaries.ReadTerritorySelection;
            currency.IsExternallyReferenced = tag => parcels.IsCurrencyReferenced(tag) || factions.MembershipTaxUsesCurrency(tag) || ledger.IsCurrencyReferenced(tag) || wilderness.IsCurrencyReferenced(tag) || boundaries.IsCurrencyReferenced(tag) || Economy.IsCurrencyReferenced(tag) || Influence.IsCurrencyReferenced(tag);
            factions.CheckExternalRemoval = parcels.CheckFactionRemoval;
            factions.CheckExternalChanges = parcels.CheckFactionChanges;
            factions.Changed += parcels.ReconcileAtStartup;
            api.Event.OnTestBlockAccessClaim += parcels.CheckOwnerAccess;
            api.Event.SaveGameLoaded += LoadLegacyWorld;
            api.Event.GameWorldSave += parcels.Save;
            api.Event.PlayerNowPlaying += parcels.DeliverTaxTransferNotices;
            api.Event.PlayerNowPlaying += parcels.DeliverTaxRemindersOnLogin;
            api.Event.ServerRunPhase(EnumServerRunPhase.Shutdown, parcels.Save);
            gifts = new ParcelGiftService(api, parcels, factions);
            parcelClaimGuard = new ParcelNativeClaimCommandGuard(api);
            parcelClaimGuard.Register();
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, parcels.ReconcileAtStartup);
            parcelRetryListener = api.Event.RegisterGameTickListener(_ => { if (parcels.IsLoaded) { parcels.ReconcileProtection(); ParcelPayments?.Recover(); ledger?.ReconcileLedgerCredits(); } }, 15000);

            var membership = new FactionMembershipService(api, factions);

            invitations = new FactionInvitationService(
                api,
                types,
                factions);

            api.Event.PlayerNowPlaying += invitations.OnPlayerNowPlaying;

            var charters = new FactionCharterService(api, types);

            nativeGroupCommandGuard =
                new FactionNativeGroupCommandGuard(api, factions);

            var groups = new FactionGroupService(
                api,
                factions,
                nativeGroupCommandGuard);

            var creation = new FactionCreationService(
                api,
                types,
                factions,
                requirements,
                charters,
                groups,
                currency);

            var removal = new FactionRemovalService(
                api,
                factions,
                groups);
            Influence.Removal = removal;
            removal.InfluencePreview = Influence.PreviewRemoval;
            Economy.InfluenceDissolutionState = Influence.DissolutionState;
            Economy.InfluenceDissolutionSummary = Influence.DissolutionSummary;
            Economy.RemoveFaction = (request, name, callback) => Influence.WithDissolutionConsent(request.Caller, name, () => removal.Remove(request, name, callback));
            Economy.ReconcileParcelPayments = () => { var result = ParcelPayments.Recover(); ledger.ReconcileLedgerCredits(); return result.Succeeded
                ? FactionOperationResult.Success(result.Message + "\nSeller ledger credits still pending: " + parcels.Credits().Count(c => c.Delivery == "ledger" && c.PayoutState == "pending")) : result; };

            api.Event.PlayerNowPlaying += Economy.ReconcileTransactionReceipts;
            synchronization = new FactionSynchronizationService(api, factions);
            promotionListener = new FactionPromotionListener(api, factions);
            api.Event.GameWorldSave += SaveWithReconciliation;

            // Prepare faction data before the server's final shutdown save.
            api.Event.ServerRunPhase(
                EnumServerRunPhase.Shutdown,
                SaveWithReconciliation
            );

            commandHandlers = new ModCommandHandlers(api, types, factions, requirements, creation, removal, invitations,
                membership, synchronization, groups, currency, parcels, new ParcelAdministratorTransferService(api, parcels, factions),
                purchaseService, sales);
            var commands = new ModCommandRegistration(api, commandHandlers, factions);
            var taxLog = new ParcelTaxCreditorLog(api, parcels, factions, currency);
            var notebooks = new ParcelTaxNotebookService(api, parcels, factions, taxLog, currency.Journal);
            commands.RegisterCommon(Authority, Documents, gifts, new ParcelTaxCommands(api, factions, parcels, currency),
                new MembershipTaxCommands(api, factions, parcels, currency));
            commands.RegisterLegacyEconomy(Economy, ledger, Influence, boundaries, wilderness, sales, taxLog, notebooks,
                new ParcelTaxPaymentCommands(api, parcels, factions, Economy, currency));
            commandHandlers.StartSessions();
            Economy.StartCommands();
            Economy.StartCoffers();
            Influence.StartCommandSessions();
            boundaries.StartCommandSessions();
            wilderness.StartCommandSessions();
            gifts.StartCommandSessions();
            sales.StartCommandSessions();
            notebooks.RegisterNetwork();
            parcelTaxClock = new ParcelTaxClockCommands(api, parcels);
            try { parcelTaxClock.Install(); }
            catch (System.Exception ex)
            {
                api.Logger.Warning("[FactionFramework] Tax calendar tracking is unavailable: {0}", ex.Message);
            }
            parcelTaxScheduler = new ParcelTaxScheduler(api, parcels, parcelTaxClock, Economy, factions);
            factions.SynchronizeMembershipTaxes = () => parcelTaxScheduler.Synchronize();
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
            {
                if (parcels.IsLoaded && factions.IsLoaded) parcelTaxScheduler.Start();
            });
            InfluenceMaintenance = new InfluenceMaintenanceService(api, factions, types);
            InfluenceMaintenance.Start();

            //Loads guard service to prevent native "group" commands to be run on faction-associated groups.
            nativeGroupCommandGuard.Register();
        }

        private void LoadLegacyWorld()
        {
            var api = serverApi!;
            if (api.WorldManager.SaveGame.GetData(EconomyJournal.JournalPersistence.RootKey) != null)
            {
                api.Logger.Error("[FactionFramework] This world uses the economy journal. Set " + BackendVariable + " to journal and restart to load its records.");
                return;
            }
            LoadConfiguration();
            parcels!.Load();
            factions!.Load();
            currency!.Journal.Load();
            api.Event.PlayerNowPlaying += currency.Journal.OnPlayerNowPlaying;
            Economy!.Initialize();
        }

        private void LoadConfiguration()
        {
            if (serverApi == null || FactionTypes == null || currency == null || boundaries == null || wilderness == null) return;
            // Save data is now available; configuration creation must never guess that an existing world is new.
            var initialization = ConfigurationInitialization.Initialize(serverApi);
            if (!initialization.Succeeded) serverApi.Logger.Error("[FactionFramework] " + initialization.Message);
            FactionTypes.Load();
            foreach (var loaded in new[] { currency.Load(), boundaries.Load(), wilderness.Load() })
                if (!loaded.Succeeded) serverApi.Logger.Error("[FactionFramework] " + loaded.Message);
        }

        private void SaveWithReconciliation()
        {
            if (factions?.IsLoaded != true)
            {
                return;
            }

            if (synchronization != null)
            {
                FactionOperationResult syncResult = synchronization.Reconcile();
                if (!syncResult.Succeeded)
                {
                    serverApi?.Logger.Warning(
                        "[FactionFramework] World save continuing while native "
                        + "synchronization is pending: "
                        + syncResult.Message);
                }
            }

            // Native synchronization failure must never block authoritative
            // faction data from being saved.
            factions.Save();
        }

        public override void Dispose()
        {
            TaxNotebookReader?.Dispose();
            TaxNotebookReader = null;
            if (serverApi != null) serverApi.Event.SaveGameLoaded -= LoadLegacyWorld;
            if (serverApi != null && factions != null)
            {
                serverApi.Event.GameWorldSave -= SaveWithReconciliation;
            }

            if (serverApi != null && invitations != null)
            {
                serverApi.Event.PlayerNowPlaying -=
                    invitations.OnPlayerNowPlaying;
            }

            if (serverApi != null && currency != null)
            {
                serverApi.Event.PlayerNowPlaying -= currency.Journal.OnPlayerNowPlaying;
            }
            commandHandlers?.Dispose(); commandHandlers = null;
            if (serverApi != null && Economy != null) serverApi.Event.PlayerNowPlaying -= Economy.ReconcileTransactionReceipts;
            if (factions != null && Economy != null) factions.Changed -= Economy.Notify;
            Authority?.Dispose(); Authority = null;
            InfluenceMaintenance?.Dispose(); InfluenceMaintenance = null;
            Influence?.Dispose(); Influence = null;
            if (StartupJournal != null)
            {
                StartupJournal.Dispose(); StartupJournal = null;
                boundaries = null; wilderness = null; // Their command sessions belong to this host.
            }
            Economy?.Dispose(); Economy = null;
            ledger = null;
            sales?.Dispose(); sales = null;
            gifts?.Dispose();
            gifts = null;
            boundaries?.Dispose();
            boundaries = null;
            wilderness?.Dispose();
            wilderness = null;
            parcelClaimGuard?.Dispose();
            parcelClaimGuard = null;
            parcelTaxScheduler?.Dispose();
            parcelTaxScheduler = null;
            parcelTaxClock?.Dispose();
            parcelTaxClock = null;
            if (serverApi != null && parcels != null)
            {
                if (parcelRetryListener != 0) serverApi.Event.UnregisterGameTickListener(parcelRetryListener);
                serverApi.Event.OnTestBlockAccessClaim -= parcels.CheckOwnerAccess;
                if (factions != null) { factions.Changed -= parcels.ReconcileAtStartup; factions.CheckExternalRemoval = null; factions.CheckExternalChanges = null; }
                serverApi.Event.GameWorldSave -= parcels.Save;
                serverApi.Event.PlayerNowPlaying -= parcels.DeliverTaxTransferNotices;
                serverApi.Event.PlayerNowPlaying -= parcels.DeliverTaxRemindersOnLogin;
            }
            synchronization?.Dispose();
            promotionListener?.Dispose();
            promotionListener = null;
            synchronization = null;
            nativeGroupCommandGuard?.Dispose();
            nativeGroupCommandGuard = null;
            base.Dispose();
        }
    }
}
