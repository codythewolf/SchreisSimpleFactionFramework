using System;
using System.Collections.Generic;
using System.Linq;
using FactionFramework.EconomyJournal;
using FactionFramework.Api;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace FactionFramework
{
    // Composition root: creates services, registers commands and manages events.
    public partial class FactionFrameworkModSystem : ModSystem
    {
        private ICoreServerAPI? serverApi;
        private FactionFrameworkServerApi? integrationApi;
        private FactionCustomDataApi? factionDataApi;
        /// <summary>The server integration API. Check its readiness before making queries.</summary>
        public IFactionFrameworkServerApi? ServerApi => integrationApi;
        public IFactionCustomDataApi? FactionDataApi => factionDataApi;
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
        internal ParcelMarkerInspectionClient? ParcelMarkerClient { get; private set; }
        private ParcelMarkerInspectionServer? parcelMarkerServer;
        internal TerritoryMapClient? TerritoryMap { get; private set; }
        internal BlankCharterClient? BlankCharterClient { get; private set; }
        internal BlankCharterServer? BlankCharterServer { get; private set; }
        private FactionCreationService? factionCreation;
        private TerritoryMapService? territoryMapService;
        internal TerritoryMapService? MapService => territoryMapService;

        public override void Start(ICoreAPI api)
        {
            base.Start(api);
            api.RegisterBlockClass("EconomyCoffer", typeof(BlockEconomyCoffer));
            api.RegisterBlockClass("ParcelMarker", typeof(BlockParcelMarker));
            api.RegisterBlockEntityClass("EconomyCoffer", typeof(BlockEntityEconomyCoffer));
            api.RegisterItemClass("ParcelTaxNotebook", typeof(ItemTaxNotebook));
            api.RegisterItemClass("BlankFactionCharter", typeof(ItemBlankFactionCharter));
        }

        public override void StartClientSide(Vintagestory.API.Client.ICoreClientAPI api)
        {
            base.StartClientSide(api);
            TaxNotebookReader = new TaxNotebookReader(api);
            ParcelMarkerClient = new(api);
            TerritoryMap = new(api);
            BlankCharterClient = new(api);
            if (api.ModLoader.GetModSystem<WorldMapManager>() is { } maps)
            {
                maps.RegisterMapLayer<InfluenceMapLayer>(InfluenceMapLayer.Code, 1.1);
                maps.RegisterMapLayer<ParcelMapLayer>(ParcelMapLayer.Code, 1.2);
            }
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            // Loads services into mod engine
            base.StartServerSide(api);

            serverApi = api;
            parcelMarkerServer = new(api, () => parcels);
            territoryMapService = new(api, this);
            BlankCharterServer = new(api, () => factionCreation);
            integrationApi = new(this);
            factionDataApi = new(api, integrationApi, () => factions);
            api.Event.SaveGameLoaded += SelectEconomyBackend;
            api.Event.ServerRunPhase(EnumServerRunPhase.Shutdown, integrationApi.Close);
        }

        private void SelectEconomyBackend()
        {
            var api = serverApi!;
            EconomyBackend backend;
            try { backend = EconomyStartupSelection.Read(api, System.Environment.GetEnvironmentVariable(BackendVariable)); }
            catch (System.Exception error)
            {
                JournalStartupError = error.Message;
                api.Logger.Error("[FactionFramework] Economy startup refused: " + error.Message);
                return;
            }
            if (backend == EconomyBackend.Journal)
            {
                api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, StartJournalWorld);
                return;
            }
            StartLegacyWorld(api);
        }

        private void StartLegacyWorld(ICoreServerAPI api)
        {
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
            synchronization = new FactionSynchronizationService(api, factions, loadOnSaveGameLoaded: false);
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
            LoadConfiguration();
            parcels.Load();
            factions.Load();
            currency.Journal.Load();
            api.Event.PlayerNowPlaying += currency.Journal.OnPlayerNowPlaying;
            Economy.Initialize();
            synchronization.Initialize();
            factionCreation = creation;
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () => integrationApi?.Open());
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
            StopWorld(StartupJournal);
            integrationApi = null;
            factionDataApi = null;
            TaxNotebookReader?.Dispose();
            TaxNotebookReader = null;
            parcelMarkerServer?.Dispose(); parcelMarkerServer = null;
            ParcelMarkerClient?.Dispose(); ParcelMarkerClient = null;
            territoryMapService?.Dispose(); territoryMapService = null;
            TerritoryMap?.Dispose(); TerritoryMap = null;
            BlankCharterClient?.Dispose(); BlankCharterClient = null;
            BlankCharterServer?.Dispose(); BlankCharterServer = null;
            base.Dispose();
        }

        private void StopWorld(JournalRuntime? journal)
        {
            integrationApi?.Close();
            factionDataApi?.Close();
            StartupJournal = null;
            factionCreation = null;
            if (serverApi is { } api)
            {
                api.Event.SaveGameLoaded -= SelectEconomyBackend;
                api.Event.GameWorldSave -= SaveWithReconciliation;
                if (parcelRetryListener != 0) api.Event.UnregisterGameTickListener(parcelRetryListener);
                if (invitations != null) api.Event.PlayerNowPlaying -= invitations.OnPlayerNowPlaying;
                if (currency != null) api.Event.PlayerNowPlaying -= currency.Journal.OnPlayerNowPlaying;
                if (Economy != null) api.Event.PlayerNowPlaying -= Economy.ReconcileTransactionReceipts;
                if (parcels != null)
                {
                    api.Event.GameWorldSave -= parcels.Save;
                    api.Event.OnTestBlockAccessClaim -= parcels.CheckOwnerAccess;
                    api.Event.PlayerNowPlaying -= parcels.DeliverTaxTransferNotices;
                    api.Event.PlayerNowPlaying -= parcels.DeliverTaxRemindersOnLogin;
                }
            }
            if (factions != null)
            {
                if (Economy != null) factions.Changed -= Economy.Notify;
                if (parcels != null) factions.Changed -= parcels.ReconcileAtStartup;
                factions.CheckExternalRemoval = null;
                factions.CheckExternalChanges = null;
            }

            List<Exception>? errors = null;
            Stop(journalCommands); journalCommands = null;
            Stop(journal);
            Stop(commandHandlers); commandHandlers = null;
            Stop(Authority); Authority = null;
            Stop(InfluenceMaintenance); InfluenceMaintenance = null;
            Stop(Influence); Influence = null;
            Stop(Economy); Economy = null;
            Stop(sales); sales = null;
            Stop(gifts); gifts = null;
            if (journal == null)
            {
                Stop(boundaries);
                Stop(wilderness);
            }
            Stop(parcelClaimGuard); parcelClaimGuard = null;
            Stop(parcelTaxScheduler); parcelTaxScheduler = null;
            Stop(parcelTaxClock); parcelTaxClock = null;
            Stop(synchronization); synchronization = null;
            Stop(promotionListener); promotionListener = null;
            Stop(nativeGroupCommandGuard); nativeGroupCommandGuard = null;
            ledger = null;
            ParcelPayments = null;
            Documents = null;
            boundaries = null;
            wilderness = null;
            parcelRetryListener = 0;
            invitations = null;
            FactionTypes = null;
            currency = null;
            parcels = null;
            factions = null;

            if (errors != null)
                serverApi?.Logger.Error("[FactionFramework] World cleanup requires review: " + new AggregateException(errors));

            void Stop(IDisposable? service)
            {
                try { service?.Dispose(); }
                catch (Exception error) { (errors ??= new()).Add(error); }
            }
        }
    }
}
