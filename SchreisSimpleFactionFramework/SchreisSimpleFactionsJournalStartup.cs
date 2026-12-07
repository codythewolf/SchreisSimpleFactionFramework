using System;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public partial class FactionFrameworkModSystem
{
    internal const string BackendVariable = "SSFF_ECONOMY_BACKEND";
    internal JournalRuntime? StartupJournal { get; private set; }
    internal string? JournalStartupError { get; private set; }
    private ServerCommandScope? journalCommands;

    private void SaveJournalWorld()
    {
        if (StartupJournal == null) return;
        parcels!.Save();
        SaveWithReconciliation();
        StartupJournal.FlushForShutdown();
    }

    private void StartJournalWorld()
    {
        var api = serverApi!;
        JournalRuntime? runtime = null;
        try
        {
            var save = api.WorldManager.SaveGame;
            journalCommands = new(api.ChatCommands);

            EconomyService.Require(ConfigurationInitialization.Initialize(api));
            var requirements = new FactionRequirementService(api);
            var types = new FactionTypeService(api, requirements);
            if (!types.Load()) throw new InvalidOperationException("Faction type configuration could not be loaded.");
            FactionTypes = types;
            factions = new FactionService(api, types);
            factions.Load();
            if (!factions.IsLoaded) throw new RecoveryRequiredException(factions.LoadError ?? "Faction register unavailable.");
            currency = new CurrencyService(api, types, factions);
            var configured = ConfigurationInitialization.Read<CurrencyCatalogue>(api, CurrencyService.ConfigName);
            CurrencyService.ValidateCatalogue(api.World, configured, id => types.TryGetType(id, out _));
            CurrencyCatalogueMigration.AdvanceCounters(configured);
            parcels = new ParcelService(api, factions: factions);
            parcels.Load();
            if (!parcels.IsLoaded) throw new RecoveryRequiredException(parcels.LoadError ?? "Parcel register unavailable.");

            var settings = ConfigurationInitialization.Read<EconomyConfig>(api, EconomyService.ConfigName);
            settings.Validate();
            var membership = new FactionMembershipService(api, factions);
            var groupGuard = new FactionNativeGroupCommandGuard(api, factions);
            nativeGroupCommandGuard = groupGuard;
            var groups = new FactionGroupService(api, factions, groupGuard);
            var removal = new FactionRemovalService(api, factions, groups);
            var billing = new JournalBillingDomain(factions, parcels, settings);
            var dissolution = JournalDissolutionEnvironment.ForWorld(api, factions, parcels, settings.AllowedDisposalPolicies.Contains, removal, () => Influence);
            Authority = new ParcelAuthorityService(api, factions, types, parcels);
            runtime = new JournalRuntime(api, () => configured, factions.ParcelOwnerRecord,
                new(AllowFreshInitialization: true, CheckpointAfterPages: 512, InventoryAdapters: true, CofferAdapters: true,
                    ParcelAdapters: true, CatalogueAdapters: true, BillingPublication: JournalBillingPublication.RequestNativeSave,
                    RecoverUnpublishedInventory: true),
                limits: new(MaxJournalPages: 1536), parcelService: parcels, dissolution: dissolution, billingDomain: billing,
                feeFactions: factions, commandScope: journalCommands);
            runtime.Load();
            if (!runtime.IsReady) throw new RecoveryRequiredException(runtime.LoadError?.Message ?? "Journal unavailable.");
            runtime.ReloadEconomySettings(new Caller { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] });
            var feeCommands = runtime.GameplayFees!;
            var amounts = runtime.ParcelCurrency;
            parcels.FormatTaxReminderAmount = amounts.FormatAmount;
            Influence = new InfluenceService(api, types, factions, parcels, currency, feeCommands, runtime.TaxCommands()) { Removal = removal };
            removal.InfluencePreview = Influence.PreviewRemoval;
            var creation = new FactionCreationService(api, types, factions, requirements, new FactionCharterService(api, types), groups, currency)
                { GameplayFees = feeCommands };
            Documents = new ParcelDocumentService(api, parcels, feeCommands.RequireInventory);
            gifts = new ParcelGiftService(api, parcels, factions);
            invitations = new FactionInvitationService(api, types, factions);
            synchronization = new FactionSynchronizationService(api, factions, loadOnSaveGameLoaded: false);
            synchronization.Initialize();
            promotionListener = new FactionPromotionListener(api, factions);
            factions.CheckExternalRemoval = parcels.CheckFactionRemoval;
            factions.CheckExternalChanges = parcels.CheckFactionChanges;

            Authority.Start(registerRunGame: false);
            // A fresh world writes its empty authority baseline on first use or save.
            // A rejected startup must not leave parcel data that looks like a legacy world.
            if (save.GetData(JournalPersistence.RootKey) != null)
                EconomyService.Require(Authority.Reconcile());
            parcelTaxClock = new ParcelTaxClockCommands(api, parcels);
            parcelTaxClock.Install();
            runtime.StartBillingCalendar(parcelTaxClock);
            parcelClaimGuard = new ParcelNativeClaimCommandGuard(api);
            parcelClaimGuard.Register();
            groupGuard.Register();
            commandHandlers = new ModCommandHandlers(api, types, factions, requirements, creation, removal, invitations, membership,
                synchronization, groups, currency, parcels, new ParcelAdministratorTransferService(api, parcels, factions), null, null,
                parcel => ParcelSaleService.Describe(parcel, amounts.FormatAmount, parcels!));
            new ModCommandRegistration(api, commandHandlers, factions, journalCommands).RegisterCommon(Authority, Documents, gifts,
                new ParcelTaxCommands(api, factions, parcels, amounts), new MembershipTaxCommands(api, factions, parcels, amounts));
            FactionRecord? FindFaction(string reference) => factions.ReadEconomy().FactionSnapshot(reference);
            runtime.RegisterEconomyCommands(FindFaction);
            runtime.RegisterParcelCommands(FindFaction, structuralCommands: true);
            runtime.RegisterCofferCommands(FindFaction);
            runtime.RegisterBillingCommands(Influence);
            boundaries = runtime.ParcelCommands!.Boundaries;
            wilderness = runtime.ParcelCommands.Wilderness;
            commandHandlers.StartSessions();
            Influence.StartCommandSessions();
            gifts.StartCommandSessions();

            factions.Changed += parcels.ReconcileAtStartup;
            api.Event.OnTestBlockAccessClaim += parcels.CheckOwnerAccess;
            api.Event.PlayerNowPlaying += invitations.OnPlayerNowPlaying;
            api.Event.PlayerNowPlaying += parcels.DeliverTaxTransferNotices;
            api.Event.PlayerNowPlaying += parcels.DeliverTaxRemindersOnLogin;
            api.Event.GameWorldSave += parcels.Save;
            api.Event.GameWorldSave += SaveWithReconciliation;
            parcels.ReconcileAtStartup();
            parcelRetryListener = api.Event.RegisterGameTickListener(_ => parcels.ReconcileProtection(), 15000);
            InfluenceMaintenance = new InfluenceMaintenanceService(api, factions, types);
            InfluenceMaintenance.Start(registerRunGame: false);
            if (save.GetData(EconomyStartupSelection.JournalOwnerKey) == null)
                save.StoreData(EconomyStartupSelection.JournalOwnerKey, new byte[] { 1 });
            api.Event.ServerRunPhase(EnumServerRunPhase.Shutdown, SaveJournalWorld);
            StartupJournal = runtime;
            factionCreation = creation;
            integrationApi?.Open();
        }
        catch (Exception error)
        {
            JournalStartupError = error.Message;
            StopWorld(runtime);
            api.Logger.Error("[FactionFramework] Journal startup refused: " + error.Message);
            return;
        }

        try { api.Logger.Notification("[FactionFramework] Started the economy journal as the world's sole economy writer."); }
        catch { /* Logging cannot revoke a successful activation. */ }
    }
}
