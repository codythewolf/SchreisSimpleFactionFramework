using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    // Composition root: creates services, registers commands and manages events.
    public class FactionFrameworkModSystem : ModSystem
    {
        private ICoreServerAPI? serverApi;
        private FactionService? factions;
        private FactionSynchronizationService? synchronization;
        private FactionInvitationService? invitations;
        private FactionPromotionListener? promotionListener;
        private FactionNativeGroupCommandGuard? nativeGroupCommandGuard;
        private CurrencyService? currency;
        public CurrencyService? Currencies => currency;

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

            
            api.Event.SaveGameLoaded += factions.Load;
            api.Event.SaveGameLoaded += currency.Journal.Load;
            api.Event.PlayerNowPlaying += currency.Journal.OnPlayerNowPlaying;
            new CurrencyCommands(api, currency, types).Register();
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
