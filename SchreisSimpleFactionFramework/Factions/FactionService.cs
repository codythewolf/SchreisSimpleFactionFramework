using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        internal const string FactionDataKey = "schreissimplefactions:factiondata";
        private readonly ICoreServerAPI api;
        private FactionWorldData factionData = new FactionWorldData();
        private WorldRegisterSnapshot? publishedWorld;
        private bool factionDataLoaded;
        private readonly HashSet<string> pendingCreationFailureTests =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> pendingRemovalCompletionFailures =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly FactionTypeService types;

        private string? persistenceFault;
        private bool registerWriteInProgress;
        public bool IsLoaded => factionDataLoaded && types.IsLoaded && persistenceFault == null;
        internal CurrencyJournal? InventoryJournal { get; set; }
        public string? LoadError { get; private set; }
        internal System.Func<FactionWorldData, FactionOperationResult>? CheckExternalChanges { get; set; }
        internal event Action? Changed;
        internal System.Func<string, FactionOperationResult>? CheckExternalRemoval { get; set; }
        internal Func<FactionOperationResult>? Synchronize { get; set; }

        internal FactionOperationResult Reconcile() => Synchronize?.Invoke()
            ?? FactionOperationResult.Error("Synchronization is not ready.");

        internal FactionOperationResult WithSynchronization(string message)
        {
            FactionOperationResult result;
            try { result = Reconcile(); }
            catch (Exception ex)
            {
                api.Logger.Error("[FactionFramework] Saved membership awaits synchronization: " + ex);
                result = FactionOperationResult.Error(ex.Message);
            }
            return FactionOperationResult.Success(message + (result.Succeeded
                ? " Native groups synchronized."
                : " Membership saved; native synchronization pending: " + result.Message));
        }

        public FactionMembershipModel MembershipModel() => new(GetFactions(), types.GetTypes());

        //Contructor
        public TerritoryMutationGate TerritoryGate { get; } = new();

        public FactionService(
            ICoreServerAPI api,
            FactionTypeService types)
        {
            this.api = api;
            this.types = types;
            types.ValidateWorldConfiguration = candidate =>
            {
                TransactionService.RequireBillingComplete(BillingRestrictions);
                if (factionDataLoaded)
                {
                    foreach (var faction in factionData.Factions)
                        if (!candidate.Types.TryGetValue(faction.TypeId, out var next)
                            || (types.TryGetType(faction.TypeId, out var previous) && previous.Category != next.Category))
                            throw new InvalidOperationException("Cannot remove or recategorize an in-use faction type.");
                    new FactionMembershipModel(factionData.Factions, candidate.Types).Validate();
                }
            };
        }

        // METHODS


        //Core Services
        public void Load()
        {
            InvalidateEconomyReads();
            publishedWorld = null;
            factionDataLoaded = false;
            persistenceFault = null;
            LoadError = null;

            try
            {
                if (!types.IsLoaded) throw new Exception("Faction configuration is unavailable. World data was preserved.");
                LoadSeparationSettings();
                byte[] stored =
                    api.WorldManager.SaveGame.GetData(FactionDataKey);

                api.Logger.Notification(
                    $"[FactionFramework] Loading world: "
                    + $"{api.WorldManager.SaveGame.SavegameIdentifier}; "
                    + $"stored bytes: {(stored == null ? "missing" : stored.Length.ToString())}"
                );

                FactionWorldData loaded;
                bool influenceMigrated = false;

                if (stored == null)
                {
                    loaded = new FactionWorldData { SchemaVersion = 9 };
                }
                else
                {
                    string json = Encoding.UTF8.GetString(stored);
                    using (var diplomacyDocument = JsonDocument.Parse(json))
                        if (diplomacyDocument.RootElement.TryGetProperty("DiplomacyVersion", out var diplomacyVersion)
                            && (diplomacyVersion.GetInt32() != 1 || !diplomacyDocument.RootElement.TryGetProperty("Diplomacy", out _)))
                            throw new InvalidOperationException("Diplomacy register is missing or unsupported; saved bytes preserved.");
                    using (var document = JsonDocument.Parse(json))
                    {
                        if (document.RootElement.TryGetProperty("SchemaVersion", out var version) && version.GetInt32() >= 7
                            && !document.RootElement.TryGetProperty("Economy", out _))
                            throw new InvalidOperationException("Economy register is missing from version 7 data; saved bytes preserved.");
                    }

                    using (var document = JsonDocument.Parse(json))
                        if (document.RootElement.GetProperty("SchemaVersion").GetInt32() >= 8
                            && !document.RootElement.TryGetProperty("Influence", out _))
                            throw new InvalidOperationException("SoI register is missing from version 8 data; saved bytes preserved.");

                    json = InfluenceWorldData.UpgradeLegacyJson(json, out influenceMigrated);
                    json = TerritoryOutboxData.UpgradeWorldJson(json);
                    loaded = JsonSerializer.Deserialize<FactionWorldData>(json)
                        ?? throw new Exception("Saved faction data was null.");
                }

                int originalVersion = loaded.SchemaVersion;
                bool migrated = originalVersion is 2 or 3 or 4 or 5 or 6 or 7 or 8;
                FactionWorldData? legacy = migrated ? loaded.Copy() : null;
                if (originalVersion == 2)
                {
                    // Version 2 had no ranks; preserve every existing member's access.
                    foreach (var faction in loaded.Factions)
                    {
                        if (faction.RankData != null) throw new Exception("Unexpected rank data in version 2; saved data preserved.");
                        faction.RankData = FactionRankData.Create(faction, true);
                    }
                }
                if (originalVersion is 2 or 3)
                {
                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    foreach (var faction in loaded.Factions)
                    {
                        faction.MemberSinceUnixSeconds = faction.MemberUids.ToDictionary(uid => uid, _ => now);
                        faction.PromotionPolicy = new();
                    }
                }
                if (originalVersion is 2 or 3 or 4)
                {
                    foreach (var parent in loaded.Factions)
                    {
                        parent.ChildLeaderMinimumRankId = FactionRanks.Required(parent, FactionRankKind.Member).Id;
                        parent.ChildFoundingApprovals.Clear();
                        parent.ParentAdmissionApproval = null;
                        parent.ChildLeaderApproval = null;
                    }
                    foreach (var child in loaded.Factions.Where(f => f.ParentResidenceId != null))
                        GrantChildLeaderStanding(loaded.Factions.Single(f => f.Id == child.ParentResidenceId), child.LeaderUid);
                }
                if (originalVersion is 2 or 3 or 4 or 5 or 6 or 7)
                {
                    if (loaded.Influence == null || loaded.Influence.HasState) throw new InvalidOperationException("Legacy data contains unexpected SoI state; preserved for review.");
                    foreach (var faction in loaded.Factions) faction.Age ??= new FactionAge { SinceGameDays = api.World.Calendar.TotalDays, Source = "tracked" };
                    loaded.SchemaVersion = 9;
                }
                if (migrated)
                {
                    loaded.SchemaVersion = 9;
                    loaded.Territory.Capture(new TerritorySourceState(), TerritorySourceState.Capture(loaded, types), api.World.Calendar.TotalDays);
                }
                ValidateFactionData(loaded);
                WorldRegisterSnapshot? loadedSnapshot = stored == null ? null : new(stored);
                if (migrated || influenceMigrated)
                {
                    string backupKey = FactionDataKey + (migrated ? ":backup-v" + originalVersion : ":backup-influence-v1");
                    if (api.WorldManager.SaveGame.GetData(backupKey) == null)
                        api.WorldManager.SaveGame.StoreData(backupKey, stored);
                    byte[] migratedBytes = JsonSerializer.SerializeToUtf8Bytes(loaded);
                    loadedSnapshot = new(migratedBytes);
                    WorldRegisterCommit.Store(api, FactionDataKey, migratedBytes, stored!);
                    string oldAction = auditAction;
                    auditAction = "faction schema migration from v" + originalVersion;
                    try { if (legacy != null) WriteAudit(legacy, loaded); if (influenceMigrated) api.Logger.Notification("[FactionFramework] Migrated SoI maintenance register to version 2; original bytes backed up."); }
                    finally { auditAction = oldAction; }
                }

                factionData = loaded;
                publishedWorld = loadedSnapshot;
                factionDataLoaded = true;

                string action = stored == null
                    ? "Initialized new"
                    : "Loaded saved";

                api.Logger.Notification(
                    $"[FactionFramework] {action} faction data: "
                    + $"{factionData.Factions.Count} faction(s)."
                );
            }
            catch (Exception exception)
            {
                LoadError = exception.Message;
                api.Logger.Error(
                    "[FactionFramework] Faction functionality disabled; saved data preserved. Could not load faction data: "
                    + exception.Message
                );
            }
        }

        public void Save()
        {
            api.Logger.Notification(
                "[FactionFramework] Save callback reached.");

            if (!IsLoaded)
            {
                api.Logger.Warning(
                    "[FactionFramework] Save skipped: "
                    + "faction data is not loaded.");

                return;
            }

            FactionOperationResult result =
                SaveAndActivate(factionData.Copy());

            if (!result.Succeeded)
            {
                // SaveAndActivate has already logged the failure.
                return;
            }

            api.Logger.Notification(
                $"[FactionFramework] Stored faction data: "
                + $"{factionData.Factions.Count} faction(s). "
                + $"World: {api.WorldManager.SaveGame.SavegameIdentifier}");
        }

        private FactionOperationResult SaveAndActivate(
            FactionWorldData candidate, bool economyWrite = false, bool influenceWrite = false, double? effectiveDay = null, string? recoveryFactionId = null, IReadOnlySet<string>? mutinyAdmissions = null)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            if (recoveryFactionId == null && BillingFactionChanges(candidate))
                return FactionOperationResult.Error(TransactionService.BillingMessage(BillingRestrictions!));

            try { PrepareDiplomaticChanges(candidate); }
            catch (InvalidOperationException ex) { return FactionOperationResult.Error("Diplomacy unchanged: " + ex.Message); }
            var admissionCheck = CheckAdmissionChanges(candidate, mutinyAdmissions);
            if (!admissionCheck.Succeeded) return admissionCheck;
            var recoveryCheck = CheckRecoveryChanges(candidate, recoveryFactionId);
            if (!recoveryCheck.Succeeded) return recoveryCheck;

            if (candidate.Territory.Sequence != factionData.Territory.Sequence || candidate.Territory.Events.LastOrDefault()?.Hash != factionData.Territory.Events.LastOrDefault()?.Hash)
                return FactionOperationResult.Error("Territorial source changed; retry against the current world.");
            if (registerWriteInProgress) return FactionOperationResult.Error("A faction/economy register write is already in progress.");
            long expectedInfluence = factionData.Influence.Revision;
            if (candidate.Influence.Revision != expectedInfluence && !(influenceWrite && candidate.Influence.Revision == checked(expectedInfluence + 1)))
                return FactionOperationResult.Error("Influence changed while this world operation was prepared; retry without overwriting territory.");
            long expectedEconomy = factionData.Economy.Revision;
            if ((!economyWrite && candidate.Economy.Revision != expectedEconomy)
                || (economyWrite && candidate.Economy.Revision != expectedEconomy && candidate.Economy.Revision != checked(expectedEconomy + 1)))
                return FactionOperationResult.Error("Economy changed while this faction operation was prepared; retry without overwriting current funds.");

            if (!economyWrite && MembershipTaxCutoffNeeded(candidate))
            {
                if (SynchronizeMembershipTaxes?.Invoke() != true)
                    return FactionOperationResult.RecoveryRequired("Tax billing or collection at the cutoff must finish before changing membership.");
                if (candidate.Territory.Sequence != factionData.Territory.Sequence
                    || candidate.Territory.Events.LastOrDefault()?.Hash != factionData.Territory.Events.LastOrDefault()?.Hash)
                    return FactionOperationResult.Error("Territorial source changed during tax collection; retry the operation.");
                if (candidate.Influence.Revision != factionData.Influence.Revision)
                    return FactionOperationResult.Error("Influence changed during tax collection; retry the operation.");
                candidate.Economy = factionData.Economy.Copy();
                candidate.MembershipTaxes = factionData.MembershipTaxes.Copy();
            }
            foreach (var existing in factionData.Factions)
            {
                var next = candidate.Factions.FirstOrDefault(f => f.Id == existing.Id);
                if (next == null || (!existing.RemovalPending && next.RemovalPending))
                {
                    var check = CheckExternalRemoval?.Invoke(existing.Id);
                    if (check != null && !check.Succeeded) return check;
                    var economyCheck = CheckEconomyRemoval?.Invoke(existing.Id);
                    if (economyCheck != null && !economyCheck.Succeeded) return economyCheck;
                }
            }
            var previousData = factionData.Copy();
            var previousBytes = publishedWorld?.CopyBytes() ?? JsonSerializer.SerializeToUtf8Bytes(previousData);
            WorldRegisterSnapshot publication;
            try
            {
                admissionCheck = CheckAdmissionChanges(candidate, mutinyAdmissions);
                if (!admissionCheck.Succeeded) return admissionCheck;
                foreach (var next in candidate.Factions)
                    foreach (string uid in next.MemberUids.Except(factionData.Factions.FirstOrDefault(f => f.Id == next.Id)?.MemberUids ?? new List<string>()))
                        FactionAdmissions.CompleteApplication(next, uid, auditActor?.PlayerUID ?? "system", FactionAdmissions.Now);
                NormalizeRankMemberships(candidate, recoveryFactionId);
                recoveryCheck = CheckRecoveryChanges(candidate, recoveryFactionId);
                if (!recoveryCheck.Succeeded) return recoveryCheck;
                candidate.MembershipTaxes.ApplyFactionChanges(candidate, api.World.Calendar.TotalDays,
                    auditActor?.PlayerUID ?? "system", InventoryJournal, JournalBillFunded == null ? null : JournalBillSettled, JournalPendingBills?.Invoke());
                if (influenceWrite) candidate.Influence.Upkeep.ObserveRecords(candidate.Influence, candidate.Economy,
                    effectiveDay ?? api.World.Calendar.TotalDays, JournalBillFunded);
                var beforeTerritory = TerritorySourceState.Capture(previousData, types);
                var nextTerritory = TerritorySourceState.Capture(candidate, types);
                TerritoryGate.CheckSource(beforeTerritory.Fingerprint() != nextTerritory.Fingerprint() || JsonSerializer.Serialize(previousData.Factions) != JsonSerializer.Serialize(candidate.Factions)
                    || JsonSerializer.Serialize(previousData.Diplomacy) != JsonSerializer.Serialize(candidate.Diplomacy));
                candidate.Territory.Capture(beforeTerritory, nextTerritory, effectiveDay ?? api.World.Calendar.TotalDays, auditActor?.PlayerUID ?? "system", auditAction);
                TransactionArchiveStore.StampFinalization(previousData.Economy, candidate.Economy, DateTimeOffset.UtcNow);
                ValidateFactionData(candidate);
                var external = CheckExternalChanges?.Invoke(candidate);
                if (external != null && !external.Succeeded) return external;

                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(candidate);
                // Allocate the private restoration copy before StoreData can accept the write.
                publication = new(bytes);

                registerWriteInProgress = true;
                try { WorldRegisterCommit.Store(api, FactionDataKey, bytes, previousBytes); }
                finally { registerWriteInProgress = false; }
            }
            catch (TerritoryMutationConflictException exception)
            {
                factionData = previousData;
                return FactionOperationResult.Error(exception.Message);
            }
            catch (Exception exception)
            {
                factionData = previousData;
                if (RecoveryRequiredException.Contains(exception))
                {
                    publishedWorld = null;
                    persistenceFault = LoadError = exception.Message;
                    api.Logger.Error("[FactionFramework] Faction register outcome requires review: " + exception);
                    return FactionOperationResult.RecoveryRequired("Faction register outcome requires administrator review. " + exception.Message);
                }
                api.Logger.Error(
                    "[FactionFramework] Could not store faction data: "
                    + exception);

                return FactionOperationResult.Error(
                    "Could not store faction data. "
                    + "Check the server log for details.");
            }

            var previous = previousData;
            publishedWorld = publication;
            factionData = candidate;
            InvalidateEconomyReads();
            WriteAudit(previous, candidate);
            // Faction data has committed. Projection failures must not report a failed faction mutation.
            if (Changed != null)
                foreach (Action listener in Changed.GetInvocationList())
                    try { listener(); }
                    catch (Exception ex) { api.Logger.Warning("[FactionFramework] Faction projection update pending: " + ex.Message); }

            return FactionOperationResult.Success(
                "Faction data stored.");
        }

        private FactionOperationResult CheckRecoveryChanges(FactionWorldData candidate, string? recoveryFactionId)
        {
            foreach (var existing in factionData.Factions.Where(FactionAuthorization.Unavailable))
            {
                if (existing.Id == recoveryFactionId) continue;
                var next = candidate.Factions.SingleOrDefault(f => f.Id == existing.Id);
                if (next == null || JsonSerializer.Serialize(existing) != JsonSerializer.Serialize(next))
                    return FactionOperationResult.Error(FactionAuthorization.UnavailableMessage);
            }
            return FactionOperationResult.Success("Recovery state preserved.");
        }

        //Command services
        public FactionOperationResult AddFaction(FactionRecord record)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            if (record.NativeGroupId.HasValue
                && pendingCreationFailureTests.Remove(record.LeaderUid))
            {
                api.Logger.Notification(
                    "[FactionFramework] Injected faction-add failure for "
                    + $"faction {record.Id}, native group {record.NativeGroupId}.");

                return FactionOperationResult.Error(
                    "Deliberate test failure: faction data was not stored.");
            }

            //Constructs a faction candidate from factiontype framework
            var candidate = factionData.Copy();
            candidate.CompletedFoundingTransactions.Add(record.Id);

            var founded = record.Copy();
            founded.Age = new FactionAge { SinceGameDays = api.World.Calendar.TotalDays, Source = "founded" };
            founded.RankData = FactionRankData.Create(founded, false);
            founded.MemberSinceUnixSeconds = founded.MemberUids.ToDictionary(uid => uid, _ => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            candidate.Factions.Add(founded);
            if (founded.ParentResidenceId != null)
                GrantChildLeaderStanding(candidate.Factions.Single(f => f.Id == founded.ParentResidenceId), founded.LeaderUid);
            // Consume approval only in the same saved transaction as successful founding.
            if (record.ParentResidenceId != null)
                candidate.Factions.Find(f => f.Id == record.ParentResidenceId)?.ChildFoundingApprovals
                    .RemoveAll(a => a.FounderUid == record.LeaderUid && a.ChildTypeId == record.TypeId);

            FactionOperationResult result =
                SaveAndActivate(candidate);

            if (!result.Succeeded)
            {
                return result;
            }

            return FactionOperationResult.Success(
                "Faction record stored.");
        }

        public bool HasCompletedFoundingTransaction(string id)
        {
            if (!IsLoaded) throw new RecoveryRequiredException("Faction evidence is unavailable. " + LoadError);
            return factionData.CompletedFoundingTransactions.Contains(id);
        }

        public List<FactionRecord> GetFactions()
        {
            if (!IsLoaded) throw new InvalidOperationException(LoadError ?? "Faction data is unavailable.");
            var copies = new List<FactionRecord>();

            foreach (var faction in factionData.Factions)
            {
                copies.Add(faction.Copy());
            }

            return copies;
        }

        public List<FactionRecord> GetPlayerFactions(string uid) => GetFactions().FindAll(f => f.MemberUids.Contains(uid));

        // Compatibility accessor: never choose an arbitrary faction.
        public FactionRecord? GetPlayerFaction(string uid)
        {
            var matches = GetPlayerFactions(uid);
            return matches.Count == 1 ? matches[0] : null;
        }

        public FactionOperationResult SelectFaction(string uid, string? requestedName,
            bool leaderOnly, out FactionRecord? selected)
        {
            selected = null;
            if (!IsLoaded) return FactionOperationResult.Error(LoadError ?? "Faction data is unavailable.");
            var matches = GetPlayerFactions(uid).FindAll(f => !leaderOnly || f.LeaderUid == uid);
            if (!string.IsNullOrWhiteSpace(requestedName))
                matches = matches.FindAll(f => string.Equals(f.Name, Regex.Replace(requestedName.Trim(), @" +", " "), StringComparison.OrdinalIgnoreCase));
            if (matches.Count != 1)
                return FactionOperationResult.Error(matches.Count == 0
                    ? "No qualifying direct membership. Specify a faction you belong to (and lead when required)."
                    : "Specify a faction name: " + string.Join(", ", matches.Select(f => f.Name)));
            selected = matches[0];
            return FactionOperationResult.Success("Faction selected.");
        }

        internal FactionOperationResult CheckJoin(string uid, string factionId)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var candidate = GetFactions();
            var target = candidate.Find(f => f.Id == factionId);
            if (target == null || FactionAuthorization.Unavailable(target)) return FactionOperationResult.Error("Faction is unavailable or pending recovery/removal.");
            if (!types.TryGetType(target.TypeId, out var type) || !type.Enabled)
                return FactionOperationResult.Error("The faction type is unavailable or disabled.");
            if (target.MemberUids.Contains(uid)) return FactionOperationResult.Error("Already a direct member of this faction.");
            try { FactionAdmissions.RequireAllowed(target, uid); }
            catch (InvalidOperationException ex) { return FactionOperationResult.Error(ex.Message); }
            target.MemberUids.Add(uid);
            try { new FactionMembershipModel(candidate, types.GetTypes()).Validate(); }
            catch (Exception ex) { return FactionOperationResult.Error(ex.Message); }
            return FactionOperationResult.Success("Membership is valid.");
        }

        internal FactionOperationResult CheckNewFaction(FactionRecord record)
        {
            var candidate = GetFactions();
            candidate.Add(record);
            try
            {
                if (record.ParentResidenceId != null)
                    GrantChildLeaderStanding(candidate.Single(f => f.Id == record.ParentResidenceId), record.LeaderUid);
                new FactionMembershipModel(candidate, types.GetTypes()).Validate();
            }
            catch (Exception ex) { return FactionOperationResult.Error(ex.Message); }
            return FactionOperationResult.Success("Membership is valid.");
        }

  
        //Faction removal services
        internal FactionOperationResult BeginFactionRemoval(
            IPlayer player,
            string requestedName,
            out FactionRecord? removalRecord)
        {
            removalRecord = null;

            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            string name = Regex.Replace(
                (requestedName ?? "").Trim(),
                @" +",
                " ");

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => string.Equals(
                    faction.Name,
                    name,
                    StringComparison.OrdinalIgnoreCase));

            if (target == null)
            {
                return FactionOperationResult.Error(
                    $"No faction named '{name}' exists.");
            }

            bool isLeader = target.LeaderUid == player.PlayerUID;
            bool isAdmin = player.HasPrivilege(Privilege.controlserver);

            if (!isLeader && !isAdmin)
            {
                return FactionOperationResult.Error(
                    "Only the faction leader or a server administrator "
                    + "can remove this faction.");
            }

            if (target.OwnershipTransition != null)
                return FactionOperationResult.Error("Resolve native ownership recovery with /factionsync before dissolution.");

            if (target.AffiliatedResidenceIds.Count != 0 || candidate.Factions.Any(f => f.ParentResidenceId == target.Id
                || f.AffiliatedResidenceIds.Contains(target.Id)))
                return FactionOperationResult.Error("Remove hierarchy and affiliation links before dissolving this faction.");
            try
            {
                new FactionMembershipModel(candidate.Factions.Where(f => f.Id != target.Id), types.GetTypes()).Validate();
            }
            catch (Exception ex) { return FactionOperationResult.Error("Dissolution unchanged. Resolve the memberships supported by this ownership first: " + ex.Message); }

            if (target.NativeGroupId.HasValue)
            {
                FactionOperationResult recoveryCheck =
                    CheckPlayerMembershipRecoveries(
                        target.NativeGroupId.Value);

                if (!recoveryCheck.Succeeded)
                {
                    return recoveryCheck;
                }
            }

            if (!target.RemovalPending)
            {
                target.RemovalPending = true;

                FactionOperationResult saved =
                    SaveAndActivate(candidate);

                if (!saved.Succeeded)
                {
                    return saved;
                }
            }

            removalRecord = target.Copy();

            return FactionOperationResult.Success(
                $"Faction '{target.Name}' is pending removal.");
        }
        private FactionOperationResult CleanupOfflineMembershipsForRemoval(
            FactionRecord faction)
        {
            if (!faction.RemovalPending)
            {
                return FactionOperationResult.Error(
                    "Membership cleanup requires a pending faction removal.");
            }

            if (!faction.NativeGroupId.HasValue)
            {
                return FactionOperationResult.Success(
                    "This faction has no native group membership to clean up.");
            }

            int groupId = faction.NativeGroupId.Value;

            if (api.Groups.PlayerGroupsById.ContainsKey(groupId))
            {
                return FactionOperationResult.Error(
                    "Membership cleanup cannot run while "
                    + "the native group still exists.");
            }

            var connectedPlayerUids =
                new HashSet<string>(StringComparer.Ordinal);

            foreach (var player in api.Server.Players)
            {
                if (player.ConnectionState != EnumClientState.Offline)
                {
                    connectedPlayerUids.Add(player.PlayerUID);
                }
            }

            var membershipsByPlayer =
                new Dictionary<
                    string,
                    Dictionary<int, PlayerGroupMembership>>(
                        StringComparer.Ordinal);

            foreach (var playerData in api.PlayerData.PlayerDataByUid.Values)
            {
                membershipsByPlayer.Add(
                    playerData.PlayerUID,
                    playerData.PlayerGroupMemberships);
            }

            FactionOperationResult result =
                FactionMembershipCleanup.RemoveOfflineReferences(
                    groupId,
                    membershipsByPlayer,
                    connectedPlayerUids,
                    out int removedCount);

            if (!result.Succeeded)
            {
                api.Logger.Warning(
                    "[FactionFramework] Membership cleanup stopped. "
                    + $"Faction ID: {faction.Id} | "
                    + $"Group ID: {groupId} | "
                    + $"Removed references: {removedCount} | "
                    + result.Message);

                return FactionOperationResult.Error(
                    result.Message + " The faction remains pending removal.");
            }

            api.Logger.Notification(
                "[FactionFramework] Offline membership cleanup complete. "
                + $"Faction ID: {faction.Id} | "
                + $"Group ID: {groupId} | "
                + $"Removed references: {removedCount}");

            return result;
        }

        internal FactionOperationResult CompleteFactionRemoval(
            string factionId)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => faction.Id == factionId);

            if (target == null)
            {
                return FactionOperationResult.Error(
                    "The faction record could not be found.");
            }

            if (!target.RemovalPending)
            {
                return FactionOperationResult.Error(
                    "Faction removal has not been started.");
            }

            if (target.MembershipRecovery != null)
            {
                return FactionOperationResult.Error(
                    "Saved membership recovery must be resolved "
                    + "before the faction record can be removed.");
            }

            if (target.NativeGroupId.HasValue)
            {
                FactionOperationResult recoveryCheck =
                    CheckPlayerMembershipRecoveries(
                        target.NativeGroupId.Value);

                if (!recoveryCheck.Succeeded)
                {
                    return recoveryCheck;
                }
            }

            if (target.NativeGroupId.HasValue
                && api.Groups.PlayerGroupsById.ContainsKey(
                    target.NativeGroupId.Value))
            {
                return FactionOperationResult.Error(
                    "The linked native group still exists. "
                    + "Complete group cleanup before removing the faction record.");
            }

            // Existing checks:
            // - Faction data is loaded.
            // - The target faction exists.
            // - RemovalPending is true.
            // - The native group no longer exists.
            FactionOperationResult cleanup =
                CleanupOfflineMembershipsForRemoval(target);

            if (!cleanup.Succeeded)
            {
                return cleanup;
            }

            //failure injection for debugging offline player record cleanup during group removal
            if (pendingRemovalCompletionFailures.Remove(target.Id))
            {
                api.Logger.Notification(
                    "[FactionFramework] Injected removal-completion failure "
                    + $"for '{target.Name}' ({target.Id}). "
                    + "Native group cleanup completed; "
                    + "the pending faction record was retained.");

                return FactionOperationResult.Error(
                    "Deliberate test failure after native group cleanup. "
                    + "The faction remains pending removal. "
                    + "Run /faction remove again to finish.");
            }

            InvalidateParentApprovals(candidate, target.Id, true);
            InvalidateAffiliationApprovals(candidate, target.Id);
            try { ApplyEconomyRemoval?.Invoke(candidate, target); }
            catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message); }
            RemoveInfluenceForDissolution(candidate, target);
            candidate.Factions.Remove(target);

            FactionOperationResult saved =
                SaveAndActivate(candidate, economyWrite: true, influenceWrite: true, recoveryFactionId: factionId);

            if (!saved.Succeeded)
            {
                return saved;
            }

            return WithSynchronization($"Faction '{target.Name}' has been removed.");
        }

        //Faction invititation services
        internal FactionOperationResult StoreInvitation(
            string factionId,
            FactionInvitationRecord invitation)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => faction.Id == factionId);

            if (target == null)
            {
                return FactionOperationResult.Error(
                    "The inviting faction no longer exists.");
            }

            if (FactionAuthorization.Unavailable(target))
            {
                return FactionOperationResult.Error(
                    "This faction cannot issue invitations "
                    + "while removal or recovery is pending.");
            }

            if (!InvitationAuthority(target, invitation.InviterPlayerUid))
            {
                return FactionOperationResult.Error(
                    "Only the current faction leader can issue invitations.");
            }

            var eligible = CheckJoin(invitation.TargetPlayerUid, target.Id);
            if (!eligible.Succeeded) return eligible;

            // Replace an older invitation from this faction to this player.
            target.Invitations.RemoveAll(
                existing =>
                    existing.TargetPlayerUid == invitation.TargetPlayerUid);

            target.Invitations.Add(invitation.Copy());

            return SaveAndActivate(candidate);
        }

        internal FactionOperationResult RemovePlayerInvitation(
            string factionId,
            string playerUid)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => faction.Id == factionId);

            if (target == null)
            {
                return FactionOperationResult.Error(
                    "That faction no longer exists.");
            }

            int removed = target.Invitations.RemoveAll(
                invitation => invitation.TargetPlayerUid == playerUid);

            if (removed == 0)
            {
                return FactionOperationResult.Error(
                    $"You have no invitation from '{target.Name}'.");
            }

            FactionOperationResult saved = SaveAndActivate(candidate);

            if (!saved.Succeeded)
            {
                return saved;
            }

            return FactionOperationResult.Success(
                $"You declined the invitation from '{target.Name}'.");
        }

        internal FactionOperationResult RevokeInvitation(
            string factionId,
            string leaderUid,
            string targetPlayerUid)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => faction.Id == factionId);

            if (target == null)
            {
                return FactionOperationResult.Error(
                    "That faction no longer exists.");
            }

            if (!FactionRanks.Has(target, leaderUid, FactionPermission.RevokeInvitations) && !IsServerAdmin(leaderUid))
            {
                return FactionOperationResult.Error(
                    "Only the faction leader may revoke its invitations.");
            }

            int removed = target.Invitations.RemoveAll(
                invitation =>
                    invitation.TargetPlayerUid == targetPlayerUid);

            if (removed == 0)
            {
                return FactionOperationResult.Error(
                    "That player has no invitation from your faction.");
            }

            FactionOperationResult saved = SaveAndActivate(candidate);

            if (!saved.Succeeded)
            {
                return saved;
            }

            return FactionOperationResult.Success(
                "The invitation was revoked.");
        }

        internal FactionOperationResult CommitInvitationAcceptance(string playerUid, string factionId, string invitationId)
            => CommitAdmission(playerUid, factionId, "invitation", invitationId);

        internal FactionOperationResult CommitMemberDeparture(
            string playerUid,
            string factionId)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => faction.Id == factionId);

            if (target == null)
            {
                return FactionOperationResult.Error(
                    "The faction no longer exists.");
            }

            if (!target.MemberUids.Contains(playerUid))
            {
                return FactionOperationResult.Error(
                    "You are no longer recorded as a member "
                    + "of this faction.");
            }

            if (target.LeaderUid == playerUid)
            {
                return FactionOperationResult.Error(
                    "The faction leader cannot leave.");
            }

            if (FactionAuthorization.Unavailable(target))
            {
                return FactionOperationResult.Error(
                    "Departure cannot complete while faction removal "
                    + "or membership recovery is pending.");
            }

            if (LeadsDirectChild(candidate, target.Id, playerUid))
                return FactionOperationResult.Error("A direct child leader must retain parent membership. Transfer leadership or resolve the relationship first.");
            target.MemberUids.Remove(playerUid);
            if (target.LeadershipNomination?.NomineeUid == playerUid) target.LeadershipNomination = null;

            FactionOperationResult saved = SaveAndActivate(candidate);

            if (!saved.Succeeded)
            {
                return saved;
            }

            return WithSynchronization($"You left '{target.Name}'.");
        }


        //Recovery services
        internal FactionOperationResult CheckDirectNativeGroupChange(
            int groupId)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable. "
                    + "Framework group restrictions cannot be checked.");
            }

            if (groupId <= 0)
            {
                return FactionOperationResult.Error(
                    "A valid native group ID is required.");
            }

            FactionRecord? linkedFaction = factionData.Factions.Find(
                faction => faction.NativeGroupId == groupId);

            if (linkedFaction != null)
            {
                return FactionOperationResult.Error(
                    $"This native group belongs to faction '{linkedFaction.Name}'. "
                    + "Use the faction commands to change its membership "
                    + "or remove the faction.");
            }

            bool administratorRecoveryPending =
                factionData.Factions.Exists(
                    faction => faction.MembershipRecovery != null
                        && faction.MembershipRecovery.GroupId == groupId);

            if (administratorRecoveryPending)
            {
                return FactionOperationResult.Error(
                    "This native group has unfinished framework membership "
                    + "recovery. Resolve that recovery before making "
                    + "direct native group changes.");
            }

            return FactionOperationResult.Success(
                "No saved framework association or recovery record "
                + "restricts direct changes to this native group.");
        }

        // Compatibility check for dissolution/debug services. Synchronization is no longer a rollback lock.
        internal FactionOperationResult CheckPlayerMembershipRecoveries(int groupId)
            => IsLoaded && groupId > 0 ? FactionOperationResult.Success("Membership changes are not blocked by synchronization.")
                : FactionOperationResult.Error("Faction data or group ID is unavailable.");

        internal FactionOperationResult ClearMembershipRecovery(
            int groupId,
            string playerUid)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => faction.NativeGroupId == groupId);

            if (target == null)
            {
                return FactionOperationResult.Error(
                    "The faction linked to this recovery could not be found.");
            }

            if (target.MembershipRecovery == null)
            {
                return FactionOperationResult.Success(
                    "No saved membership recovery remains.");
            }

            if (target.MembershipRecovery.PlayerUid != playerUid)
            {
                return FactionOperationResult.Error(
                    "The saved recovery belongs to a different player.");
            }

            target.MembershipRecovery = null;

            FactionOperationResult saved = SaveAndActivate(candidate, recoveryFactionId: target.Id);

            if (!saved.Succeeded)
            {
                return saved;
            }

            return FactionOperationResult.Success(
                "Completed membership recovery data cleared.");
        }

        internal FactionMembershipRecoveryData? GetMembershipRecovery(
            int groupId)
        {
            if (!IsLoaded)
            {
                return null;
            }

            foreach (var faction in factionData.Factions)
            {
                if (faction.NativeGroupId == groupId)
                {
                    return faction.MembershipRecovery?.Copy();
                }
            }

            return null;
        }

        internal FactionOperationResult StoreMembershipRecovery(
            FactionMembershipRecoveryData recovery)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            var candidate = factionData.Copy();

            FactionRecord? target = candidate.Factions.Find(
                faction => faction.NativeGroupId == recovery.GroupId);

            if (target == null || !target.RemovalPending)
            {
                return FactionOperationResult.Error(
                    "Recovery data requires a linked faction "
                    + "that is pending removal.");
            }

            if (target.MembershipRecovery != null)
            {
                return FactionOperationResult.Error(
                    "This faction already has saved membership recovery data. "
                    + "Resolve it before starting another administrator removal.");
            }

            target.MembershipRecovery = recovery.Copy();

            FactionOperationResult saved = SaveAndActivate(candidate, recoveryFactionId: target.Id);

            if (!saved.Succeeded)
            {
                return saved;
            }

            return FactionOperationResult.Success(
                "Original membership recovery data stored.");
        }

        //Validation Services
        private void ValidateFactionData(FactionWorldData candidate, bool previewTerritorialChange = false)
        {
            if (candidate.Diplomacy == null || candidate.DiplomacyVersion != 1) throw new InvalidOperationException("Missing or unsupported diplomacy register.");
            candidate.Diplomacy.Validate(candidate.Factions);
            if (candidate.Economy == null) throw new InvalidOperationException("Missing economy register. Data preserved.");
            candidate.Economy.Validate();
            ValidateEconomyOwners(candidate);
            if (candidate.Influence == null) throw new InvalidOperationException("Missing SoI register.");
            var projection = TerritorySourceState.Capture(candidate, types);
            if (previewTerritorialChange) projection.Validate();
            var expectedTerritory = previewTerritorialChange ? TerritorySourceState.Capture(factionData, types) : projection;
            if (candidate.Territory == null || candidate.Territory.Replay().Fingerprint() != expectedTerritory.Fingerprint())
                throw new InvalidOperationException("Territorial source evidence disagrees with faction state.");
            candidate.Influence.Validate(candidate.Factions, api.WorldManager.MapSizeX, api.WorldManager.MapSizeY, api.WorldManager.MapSizeZ);
            ValidateInfluenceFinance(candidate);
            if (JsonSerializer.SerializeToUtf8Bytes(candidate.Influence).Length > 64 * 1024 * 1024) throw new InvalidOperationException("SoI register exceeds the 64 MiB technical safeguard.");
            if (candidate.SchemaVersion != 9)
            {
                throw new Exception(
                    $"Unsupported faction data version: {candidate.SchemaVersion}. Expected 9 (versions 2�8 migrate on load). Data was preserved."
                );
            }

            if (candidate.Factions == null)
            {
                throw new Exception("The faction collection is missing.");
            }

            if (candidate.MembershipTaxes == null) throw new InvalidOperationException("Missing membership tax register.");
            candidate.MembershipTaxes.Validate(candidate);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nativeGroupIds = new HashSet<int>();
            var invitationIds = new HashSet<string>(StringComparer.Ordinal);


            foreach (var faction in candidate.Factions)
            {
                if (faction.Age == null) throw new InvalidOperationException("Missing faction age provenance.");
                faction.Age.Validate();
                if (faction.EstablishmentPolicy == null) throw new InvalidOperationException("Missing establishment policy.");
                faction.EstablishmentPolicy.Validate();
                FactionRanks.Validate(faction);
                ValidatePromotionState(faction);
                FactionAdmissions.Validate(faction);
                //Checks to make sure there is a Faction Id specified.
                if (faction == null)
                {
                    throw new Exception("A faction record is null.");
                }

                //Checks to see if if the faction ID is null/invalid/already exists.
                if (!Guid.TryParse(faction.Id, out Guid parsedId)
                    || parsedId == Guid.Empty
                    || !ids.Add(parsedId.ToString("N")))
                {
                    throw new Exception("A faction ID is invalid or duplicated.");
                }

                //Checks to see if the faction name is empty or already exists.
                if (string.IsNullOrWhiteSpace(faction.Name)
                    || !names.Add(faction.Name.Trim()))
                {
                    throw new Exception("A faction name is blank or duplicated.");
                }

                //Checks if the faction type or leader is missing.
                if (string.IsNullOrWhiteSpace(faction.TypeId)
                    || string.IsNullOrWhiteSpace(faction.LeaderUid))
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' is missing its type or leader."
                    );
                }

                //Checks if the faction is empty or doesn't have the leader as a member.
                if (faction.MemberUids == null
                    || !faction.MemberUids.Contains(faction.LeaderUid))
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' must include its leader as a member."
                    );
                }

                //Checks to make sure the Group ID is a positive number and that it is not assigned to another faction.
                if (faction.NativeGroupId.HasValue)
                {
                    int groupId = faction.NativeGroupId.Value;

                    if (groupId <= 0)
                    {
                        throw new Exception(
                            $"Faction '{faction.Name}' has an invalid native group ID.");
                    }

                    if (!nativeGroupIds.Add(groupId))
                    {
                        throw new Exception(
                            $"Native group ID {groupId} is assigned to multiple factions.");
                    }
                }

                //Checks the MembershipRecovery list saved to world to validate consistency
                if (faction.MembershipRecovery != null)
                {
                    FactionMembershipRecoveryData recovery =
                        faction.MembershipRecovery;

                    if (!faction.RemovalPending
                        || !faction.NativeGroupId.HasValue
                        || recovery.GroupId != faction.NativeGroupId.Value)
                    {
                        throw new Exception(
                            $"Faction '{faction.Name}' has recovery data "
                            + "that does not match a pending linked-group removal.");
                    }

                    // Preserve the actual name captured by an interrupted removal,
                    // including legacy names. Numeric linkage and owner remain guarded.
                    if (string.IsNullOrWhiteSpace(recovery.GroupName)
                        || recovery.GroupOwnerUid != faction.LeaderUid)
                    {
                        throw new Exception(
                            $"Faction '{faction.Name}' has recovery data "
                            + "with an inconsistent group name or owner.");
                    }

                    if (string.IsNullOrWhiteSpace(recovery.PlayerUid))
                    {
                        throw new Exception(
                            $"Faction '{faction.Name}' has recovery data "
                            + "without a player UID.");
                    }

                    if (recovery.OriginalLevel.HasValue
                        && (recovery.OriginalLevel.Value < 0
                            || recovery.OriginalLevel.Value > 3))
                    {
                        throw new Exception(
                            $"Faction '{faction.Name}' has an invalid "
                            + "original membership level in its recovery data.");
                    }
                }

                var memberIds = new HashSet<string>(StringComparer.Ordinal);

                foreach (string uid in faction.MemberUids)
                {
                    if (string.IsNullOrWhiteSpace(uid) || !memberIds.Add(uid))
                    {
                        throw new Exception(
                            $"Faction '{faction.Name}' has an invalid or duplicate member.");
                    }


                }

                ValidateChildFoundingApprovals(faction);

                //runs invite validator
                ValidateFactionInvitations(faction, invitationIds);

            }
            if (candidate.Factions.Any(f => names.Contains(f.Id) && !f.Name.Equals(f.Id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("A faction name cannot match another faction's stable ID.");
            ValidateLifecycleState(candidate);
            ValidateSeparationState(candidate);
            ValidateChildLeaderPolicies(candidate);
            ValidateAffiliationState(candidate);
            new FactionMembershipModel(candidate.Factions, types.GetTypes()).Validate();
        }

        private static void ValidateFactionInvitations(
            FactionRecord faction,
            HashSet<string> invitationIds)
        {
            if (faction.Invitations == null)
            {
                throw new Exception(
                    $"Faction '{faction.Name}' has no invitation collection.");
            }

            var targetPlayerUids =
                new HashSet<string>(StringComparer.Ordinal);

            foreach (var invitation in faction.Invitations)
            {
                if (invitation == null)
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' contains a null invitation.");
                }

                if (!Guid.TryParse(invitation.Id, out Guid invitationId)
                    || invitationId == Guid.Empty
                    || !invitationIds.Add(invitationId.ToString("N")))
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' has an invalid "
                        + "or duplicated invitation ID.");
                }

                if (string.IsNullOrWhiteSpace(invitation.TargetPlayerUid)
                    || string.IsNullOrWhiteSpace(invitation.InviterPlayerUid))
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' has an invitation "
                        + "without valid player UIDs.");
                }

                if (invitation.TargetPlayerUid == invitation.InviterPlayerUid)
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' contains a self-invitation.");
                }

                if (!targetPlayerUids.Add(invitation.TargetPlayerUid))
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' contains multiple "
                        + "invitations for the same player.");
                }

                if (invitation.CreatedAtUnixSeconds <= 0
                    || invitation.ExpiresAtUnixSeconds
                        <= invitation.CreatedAtUnixSeconds)
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' has invalid invitation times.");
                }

                try
                {
                    DateTimeOffset.FromUnixTimeSeconds(
                        invitation.CreatedAtUnixSeconds);

                    DateTimeOffset.FromUnixTimeSeconds(
                        invitation.ExpiresAtUnixSeconds);
                }
                catch (ArgumentOutOfRangeException)
                {
                    throw new Exception(
                        $"Faction '{faction.Name}' has invitation times "
                        + "outside the supported date range.");
                }
            }
        }

        internal FactionOperationResult SetRemovalCompletionFailureTest(
            string requestedName,
            bool enabled)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            string name = Regex.Replace(
                (requestedName ?? "").Trim(),
                @" +",
                " ");

            FactionRecord? faction = GetFactions().Find(
                entry => string.Equals(
                    entry.Name,
                    name,
                    StringComparison.OrdinalIgnoreCase));

            if (faction == null)
            {
                return FactionOperationResult.Error(
                    $"Faction '{name}' does not exist.");
            }

            if (!enabled)
            {
                bool removed =
                    pendingRemovalCompletionFailures.Remove(faction.Id);

                return FactionOperationResult.Success(
                    removed
                        ? "The removal-completion failure switch was cancelled."
                        : "No removal-completion failure was armed for this faction.");
            }

            if (!pendingRemovalCompletionFailures.Add(faction.Id))
            {
                return FactionOperationResult.Error(
                    "A removal-completion failure is already armed "
                    + "for this faction.");
            }

            return FactionOperationResult.Success(
                $"Removal of '{faction.Name}' will fail once after "
                + "native group and membership cleanup, "
                + "before the faction record is deleted.");
        }

        internal FactionOperationResult ArmCreationFailureTest(
            string playerUid)
        {
            if (!IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            pendingCreationFailureTests.Add(playerUid);

            return FactionOperationResult.Success(
                "Test enabled: your next linked-faction addition will be "
                + "rejected after inventory changes are applied.");
        }

        internal FactionOperationResult CancelCreationFailureTest(
            string playerUid)
        {
            bool removed = pendingCreationFailureTests.Remove(playerUid);

            return FactionOperationResult.Success(
                removed
                    ? "Faction creation failure test cancelled."
                    : "No faction creation failure test was enabled.");
        }

        //END METHODS
    }
}
