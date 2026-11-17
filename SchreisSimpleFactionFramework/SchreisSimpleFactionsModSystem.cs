using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    // Composition root: creates services, registers commands and manages events.
    public class FactionFrameworkModSystem : ModSystem
    {
        private ICoreServerAPI? serverApi;
        private FactionService? factions;
        public FactionService? Factions => factions;
        private FactionSynchronizationService? synchronization;
        private FactionInvitationService? invitations;
        private FactionPromotionListener? promotionListener;
        private FactionNativeGroupCommandGuard? nativeGroupCommandGuard;
        private CurrencyService? currency;
        private CurrencyCommands? currencyCommands;
        public CurrencyService? Currencies => currency;
        public EconomyService? Economy { get; private set; }
        public InfluenceService? Influence { get; private set; }
        public ParcelAuthorityService? Authority { get; private set; }
        public InfluenceMaintenanceService? InfluenceMaintenance { get; private set; }
        public FactionTypeService? FactionTypes { get; private set; }
        public ParcelPaymentService? ParcelPayments { get; private set; }
        private ParcelService? parcels;
        private ParcelCommands? parcelCommands;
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
            
            var requirements = new FactionRequirementService(api);

            var types = new FactionTypeService(api, requirements);
            FactionTypes = types;

            factions = new FactionService(api, types);
            currency = new CurrencyService(api, types, factions);
            Economy = new EconomyService(api, factions, currency);
            currency.CommitCatalogue = Economy.ChangeCatalogue;
            currency.Journal.EconomyActionCommitted = Economy.HasCommitted;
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
            currency.Journal.LedgerActionCommitted = parcels.HasCompletedLedgerAction;
            ParcelPayments = new ParcelPaymentService(currency, parcels, Economy);
            ledger = new CurrencyLedgerService(api, parcels, currency, Economy);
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
            parcelCommands = new ParcelCommands(api, parcels, new ParcelAdministratorTransferService(api, parcels, factions), purchaseService, sales, Documents);
            api.Event.SaveGameLoaded += parcels.Load;
            api.Event.GameWorldSave += parcels.Save;
            api.Event.PlayerNowPlaying += parcels.DeliverTaxTransferNotices;
            api.Event.PlayerNowPlaying += parcels.DeliverTaxRemindersOnLogin;
            api.Event.ServerRunPhase(EnumServerRunPhase.Shutdown, parcels.Save);
            parcelCommands.Register();
            Documents.RegisterCommands();
            sales.RegisterCommands();
            gifts = new ParcelGiftService(api, parcels, factions);
            gifts.RegisterCommands();
            wilderness.RegisterCommands();
            boundaries.RegisterCommands();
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
            Economy.RegisterCommands();
            Economy.ReconcileParcelPayments = () => { var result = ParcelPayments.Recover(); ledger.ReconcileLedgerCredits(); return result.Succeeded
                ? FactionOperationResult.Success(result.Message + "\nSeller ledger credits still pending: " + parcels.Credits().Count(c => c.Delivery == "ledger" && c.PayoutState == "pending")) : result; };
            Economy.RegisterCofferCommands();

            types.Load();
            var currencyLoad = currency.Load();
            if (!currencyLoad.Succeeded) api.Logger.Error("[FactionFramework] " + currencyLoad.Message);
            var boundaryLoad = boundaries.Load();
            if (!boundaryLoad.Succeeded) api.Logger.Error("[FactionFramework] " + boundaryLoad.Message);
            var wildernessLoad = wilderness.Load();
            if (!wildernessLoad.Succeeded) api.Logger.Error("[FactionFramework] " + wildernessLoad.Message);

            
            api.Event.SaveGameLoaded += factions.Load;
            api.Event.SaveGameLoaded += currency.Journal.Load;
            api.Event.SaveGameLoaded += Economy.Initialize;
            api.Event.PlayerNowPlaying += currency.Journal.OnPlayerNowPlaying;
            currencyCommands = new CurrencyCommands(api, currency, types);
            currencyCommands.Register();
            ledger.RegisterCommands();
            synchronization = new FactionSynchronizationService(api, factions);
            promotionListener = new FactionPromotionListener(api, factions);
            api.ChatCommands.Create("factionsync")
                .WithDescription("Reconcile faction native groups with current effective membership.")
                .RequiresPrivilege(Privilege.controlserver)
                .HandleWith(_ =>
                {
                    var result = synchronization.Reconcile();
                    return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
                });
            api.Event.GameWorldSave += SaveWithReconciliation;

            // Prepare faction data before the server's final shutdown save.
            api.Event.ServerRunPhase(
                EnumServerRunPhase.Shutdown,
                SaveWithReconciliation
            );

            // Loads /factiontype command and subcommands
            new FactionTypeCommands(api, types, requirements).Register();

            // Loads /factiontag command and subcommands
            new FactionTagCommands(api, types).Register();

            // Loads /faction command and subcommands
            new FactionCommands(
                api,
                types,
                factions,
                requirements,
                creation,
                removal,
                invitations,
                membership,
                synchronization).Register();

            api.ChatCommands.First(c => c.Key == "faction").Value.BeginSubCommand("parcelpolicy")
                .WithDescription("Manage reusable faction parcel policies. Names containing spaces require quotes.")
                .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("policy operation"))
                .HandleWith(factions.AuditedHandler(args =>
                {
                    var result = factions.ConfigureParcelPolicy(args.Caller, (string)args[0], (string[])args[1]);
                    return result.Succeeded ? TextCommandResult.Success(result.Message) : TextCommandResult.Error(result.Message);
                }, "faction parcelpolicy")).EndSubCommand();

            Influence.RegisterCommands();
            Authority.RegisterCommands();
            new ParcelTaxCommands(api, factions, parcels, currency).Register();
            new MembershipTaxCommands(api, factions, parcels, currency).Register();
            new ParcelTaxPaymentCommands(api, parcels, factions, Economy, currency).Register();
            var taxLog = new ParcelTaxCreditorLog(api, parcels, factions, currency);
            taxLog.Register(Economy);
            new ParcelTaxNotebookService(api, parcels, factions, taxLog, currency.Journal).Register();
            parcelTaxClock = new ParcelTaxClockCommands(api, parcels);
            try { parcelTaxClock.Install(); }
            catch (System.Exception ex)
            {
                api.Logger.Warning("[FactionFramework] Tax calendar tracking is unavailable: {0}", ex.Message);
            }
            parcelTaxScheduler = new ParcelTaxScheduler(api, parcels, parcelTaxClock, Economy, factions);
            factions.SynchronizeMembershipTaxes = () => parcelTaxScheduler.Synchronize();
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, parcelTaxScheduler.Start);
            InfluenceMaintenance = new InfluenceMaintenanceService(api, factions, types);
            InfluenceMaintenance.Start();

            //Loads group debugs commands
            new FactionGroupDebugCommands(
                api,
                groups,
                factions,
                invitations,
                membership).Register();

            //Loads guard service to prevent native "group" commands to be run on faction-associated groups.
            nativeGroupCommandGuard.Register();
        }


        private void SaveWithReconciliation()
        {
            if (factions == null)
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
            if (serverApi != null && factions != null)
            {
                serverApi.Event.SaveGameLoaded -= factions.Load;
                serverApi.Event.GameWorldSave -= SaveWithReconciliation;
            }

            if (serverApi != null && invitations != null)
            {
                serverApi.Event.PlayerNowPlaying -=
                    invitations.OnPlayerNowPlaying;
            }

            if (serverApi != null && currency != null)
            {
                serverApi.Event.SaveGameLoaded -= currency.Journal.Load;
                serverApi.Event.PlayerNowPlaying -= currency.Journal.OnPlayerNowPlaying;
            }
            currencyCommands?.Dispose(); currencyCommands = null;
            if (serverApi != null && Economy != null) serverApi.Event.SaveGameLoaded -= Economy.Initialize;
            if (factions != null && Economy != null) factions.Changed -= Economy.Notify;
            Authority?.Dispose(); Authority = null;
            InfluenceMaintenance?.Dispose(); InfluenceMaintenance = null;
            Influence?.Dispose(); Influence = null;
            Economy?.Dispose(); Economy = null;
            ledger?.Dispose(); ledger = null;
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
            parcelCommands?.Dispose();
            parcelCommands = null;
            if (serverApi != null && parcels != null)
            {
                serverApi.Event.UnregisterGameTickListener(parcelRetryListener);
                serverApi.Event.OnTestBlockAccessClaim -= parcels.CheckOwnerAccess;
                if (factions != null) { factions.Changed -= parcels.ReconcileAtStartup; factions.CheckExternalRemoval = null; factions.CheckExternalChanges = null; }
                serverApi.Event.SaveGameLoaded -= parcels.Load;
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
