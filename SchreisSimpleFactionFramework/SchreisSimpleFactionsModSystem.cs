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
        public CurrencyService? Currencies => currency;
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
        private long parcelRetryListener;
        public ParcelService? Parcels => parcels;

        public override void StartServerSide(ICoreServerAPI api)
        {
            // Loads services into mod engine
            base.StartServerSide(api);

            serverApi = api;
            
            var requirements = new FactionRequirementService(api);

            var types = new FactionTypeService(api, requirements);

            factions = new FactionService(api, types);
            currency = new CurrencyService(api, types, factions);
            requirements.Currency = currency;
            parcels = new ParcelService(api, factions: factions);
            currency.Journal.ParcelActionCommitted = parcels.HasCompletedPurchaseTransaction;
            currency.Journal.LedgerActionCommitted = parcels.HasCompletedLedgerAction;
            ledger = new CurrencyLedgerService(api, parcels, currency);
            sales = new ParcelSaleService(api, parcels, factions, currency, ledger);
            Documents = new ParcelDocumentService(api, parcels);
            var purchaseService = new ParcelPurchaseService(api, parcels, factions, currency);
            wilderness = new ParcelWildernessService(api, parcels, currency, purchaseService);
            boundaries = new ParcelBoundaryService(api, parcels, currency, purchaseService);
            currency.IsExternallyReferenced = tag => parcels.IsCurrencyReferenced(tag) || ledger.IsCurrencyReferenced(tag) || wilderness.IsCurrencyReferenced(tag) || boundaries.IsCurrencyReferenced(tag);
            factions.CheckExternalRemoval = parcels.CheckFactionRemoval;
            factions.CheckExternalChanges = parcels.CheckFactionChanges;
            factions.Changed += parcels.ReconcileAtStartup;
            api.Event.OnTestBlockAccessClaim += parcels.CheckOwnerAccess;
            parcelCommands = new ParcelCommands(api, parcels, new ParcelAdministratorTransferService(api, parcels, factions), purchaseService, sales, Documents);
            api.Event.SaveGameLoaded += parcels.Load;
            api.Event.GameWorldSave += parcels.Save;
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
            parcelRetryListener = api.Event.RegisterGameTickListener(_ => { if (parcels.IsLoaded) parcels.ReconcileProtection(); }, 15000);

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

            types.Load();
            var currencyLoad = currency.Load();
            if (!currencyLoad.Succeeded) api.Logger.Error("[FactionFramework] " + currencyLoad.Message);
            var boundaryLoad = boundaries.Load();
            if (!boundaryLoad.Succeeded) api.Logger.Error("[FactionFramework] " + boundaryLoad.Message);
            var wildernessLoad = wilderness.Load();
            if (!wildernessLoad.Succeeded) api.Logger.Error("[FactionFramework] " + wildernessLoad.Message);

            
            api.Event.SaveGameLoaded += factions.Load;
            api.Event.SaveGameLoaded += currency.Journal.Load;
            api.Event.PlayerNowPlaying += currency.Journal.OnPlayerNowPlaying;
            new CurrencyCommands(api, currency, types).Register();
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
            parcelCommands?.Dispose();
            parcelCommands = null;
            if (serverApi != null && parcels != null)
            {
                serverApi.Event.UnregisterGameTickListener(parcelRetryListener);
                serverApi.Event.OnTestBlockAccessClaim -= parcels.CheckOwnerAccess;
                if (factions != null) { factions.Changed -= parcels.ReconcileAtStartup; factions.CheckExternalRemoval = null; factions.CheckExternalChanges = null; }
                serverApi.Event.SaveGameLoaded -= parcels.Load;
                serverApi.Event.GameWorldSave -= parcels.Save;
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
