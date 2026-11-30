using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionSynchronizationService : IDisposable, IFactionGroupStore
    {
        private readonly ICoreServerAPI api;
        private readonly FactionService factions;
        private readonly FactionNativeGroupAdapter native;
        private readonly long retryListenerId;
        private bool running;
        private bool ready;
        private string lastError = "";
        private Dictionary<string, FactionRecord> snapshot =
            new(StringComparer.Ordinal);

        private Dictionary<string, Dictionary<string, int>> desiredSnapshot = new(StringComparer.Ordinal);

        public FactionReconciliationResult? LastResult { get; private set; }
        public bool HasPendingSynchronization =>
            LastResult != null && !LastResult.IsFullySynchronized;

        public FactionSynchronizationService(
            ICoreServerAPI api,
            FactionService factions)
            : this(api, factions, loadOnSaveGameLoaded: true) { }

        internal FactionSynchronizationService(ICoreServerAPI api, FactionService factions, bool loadOnSaveGameLoaded)
        {
            this.api = api;
            this.factions = factions;
            native = new FactionNativeGroupAdapter(
                api,
                factionId => snapshot.GetValueOrDefault(factionId));

            factions.Synchronize = Reconcile;
            if (loadOnSaveGameLoaded) api.Event.SaveGameLoaded += Initialize;
            api.Event.PlayerNowPlaying += OnPlayer;
            retryListenerId = api.Event.RegisterGameTickListener(_ =>
            {
                if (ready && factions.IsLoaded && HasPendingSynchronization && !running)
                    Reconcile();
            }, 30000);
        }

        internal void Initialize()
        {
            ready = true;
            Reconcile();
        }

        private void OnPlayer(IServerPlayer player)
        {
            // Login is a client-representation refresh, not a global retry trigger.
            try
            {
                native.RefreshPlayerGroups(player);
            }
            catch (Exception ex)
            {
                api.Logger.Warning(
                    "[FactionFramework] Could not refresh native group list "
                    + $"for {player.PlayerUID}: {ex.Message}");
            }
        }

        public FactionOperationResult Reconcile()
        {
            // Never let callers mistake an earlier report for this attempt.
            LastResult = null;
            if (!ready || !factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction data or native groups are not ready.");
            }

            if (running)
            {
                return FactionOperationResult.Error(
                    "Synchronization is already running.");
            }

            running = true;

            try
            {
                var model = factions.MembershipModel();
                model.Validate();

                snapshot = factions.GetFactions().ToDictionary(
                    f => f.Id,
                    StringComparer.Ordinal);

                var desired =
                    new Dictionary<string, Dictionary<string, int>>(
                        StringComparer.Ordinal);
                var blocked = new HashSet<string>(StringComparer.Ordinal);

                foreach (var faction in snapshot.Values)
                {
                    if (faction.RemovalPending)
                    {
                        // Group dissolution has its own guarded lifecycle.
                        // Never recreate access while removal is pending.
                        foreach (var uid in model.Effective(faction.Id).Keys)
                        {
                            blocked.Add(uid);
                        }

                        if (faction.NativeGroupId.HasValue)
                        {
                            foreach (var data in api.PlayerData.PlayerDataByUid.Values)
                            {
                                if (data.PlayerGroupMemberships.ContainsKey(
                                    faction.NativeGroupId.Value))
                                {
                                    blocked.Add(data.PlayerUID);
                                }
                            }
                        }

                        continue;
                    }

                    desired[faction.Id] = model.Beneficiaries(faction.Id).Keys
                        .ToDictionary(
                            uid => uid,
                            uid => (int)(uid == faction.LeaderUid
                                ? EnumPlayerGroupMemberShip.Owner
                                : EnumPlayerGroupMemberShip.Member),
                            StringComparer.Ordinal);
                }

                desiredSnapshot = desired;
                FactionReconciliationResult result =
                    FactionReconciliationEngine.Run(
                        desired,
                        this,
                        blocked);

                foreach (var faction in snapshot.Values.Where(f => f.OwnershipTransition != null))
                {
                    if (result.Failures.Any(f => f.FactionId == faction.Id || string.IsNullOrWhiteSpace(f.FactionId))
                        || result.Deferred.Any(d => d.FactionId == faction.Id)) continue;
                    try
                    {
                        if (!native.CommitOwnershipTransition(faction))
                            throw new InvalidOperationException("Native owner updated; waiting for the game's group-data save before completing ownership recovery.");
                        var completed = factions.CompleteOwnershipTransition(faction.Id, faction.OwnershipTransition!);
                        if (!completed.Succeeded) throw new InvalidOperationException(completed.Message);
                    }
                    catch (Exception ex)
                    {
                        result.Failures.Add(new FactionSyncFailure
                        { FactionId = faction.Id, Operation = FactionSyncOperation.Repair, Reason = ex.Message });
                    }
                }
                native.RefreshPendingPlayers(result);
                LastResult = result;

                if (result.IsFullySynchronized)
                {
                    lastError = "";
                    return FactionOperationResult.Success(
                        BuildSummary(result));
                }

                return Report(result);
            }
            catch (Exception ex)
            {
                var result = new FactionReconciliationResult();
                result.Failures.Add(new FactionSyncFailure
                {
                    Operation = FactionSyncOperation.Inspect,
                    Reason = ex.Message
                });
                LastResult = result;
                return Report(result);
            }
            finally
            {
                running = false;
            }
        }

        public FactionOperationResult ReconcileForAuthorizedFaction(
            IServerPlayer player,
            string? requestedName)
        {
            if (!factions.IsLoaded)
            {
                return FactionOperationResult.Error(
                    "Faction world data is unavailable.");
            }

            bool isAdmin = player.HasPrivilege(Privilege.controlserver);
            FactionRecord? target = null;

            if (isAdmin && !string.IsNullOrWhiteSpace(requestedName))
            {
                string normalized = requestedName.Trim();
                target = factions.GetFactions().Find(f =>
                    string.Equals(
                        f.Name,
                        normalized,
                        StringComparison.OrdinalIgnoreCase));

                if (target == null)
                {
                    return FactionOperationResult.Error(
                        $"No faction named '{normalized}' exists.");
                }
            }
            else if (isAdmin && string.IsNullOrWhiteSpace(requestedName))
            {
                var records = factions.GetFactions();
                if (records.Count == 1)
                {
                    target = records[0];
                }
                else
                {
                    var selection = factions.SelectFaction(
                        player.PlayerUID,
                        null,
                        false,
                        out target);
                    if (!selection.Succeeded || target == null)
                    {
                        return FactionOperationResult.Error(
                            "Specify the faction name to refresh.");
                    }
                }
            }
            else
            {
                var selection = factions.SelectFaction(
                    player.PlayerUID,
                    requestedName,
                    true,
                    out target);
                if (!selection.Succeeded || target == null)
                {
                    return selection;
                }
            }

            FactionOperationResult overall = Reconcile();
            return SummarizeRefresh(target, overall, LastResult);
        }

        internal static FactionOperationResult SummarizeRefresh(
            FactionRecord target, FactionOperationResult overall,
            FactionReconciliationResult? report)
        {

            if (report == null)
            {
                return overall;
            }

            if (report.Failures.Any(f => string.IsNullOrWhiteSpace(f.FactionId)))
                return FactionOperationResult.Error(
                    $"Refresh for '{target.Name}' could not be verified. " + overall.Message);

            if (target.RemovalPending)
                return FactionOperationResult.Error(
                    $"'{target.Name}' is pending removal; membership refresh is suspended.");

            var failures = report.Failures
                .Where(f => f.FactionId == target.Id)
                .ToList();
            var deferred = report.Deferred
                .Where(d => d.FactionId == target.Id)
                .ToList();
            int applied = report.Applied.Count(c => c.FactionId == target.Id);

            if (failures.Count == 0 && deferred.Count == 0)
            {
                string extra = overall.Succeeded
                    ? ""
                    : " Other managed factions still have synchronization issues; check the server log or /factionsync.";
                return FactionOperationResult.Success(
                    $"Refreshed '{target.Name}'. Applied {applied} native membership change(s)."
                    + extra);
            }

            string details = string.Join(
                " | ",
                failures.Select(f => $"{f.Operation} {f.PlayerUid}: {f.Reason}")
                    .Concat(deferred.Select(d =>
                        $"Deferred {d.Operation} {d.PlayerUid}: {d.Reason}")));

            return FactionOperationResult.Error(
                $"Refresh for '{target.Name}' is incomplete. {details}");
        }

        private FactionOperationResult Report(FactionReconciliationResult result)
        {
            string message = string.Join(" | ", result.Messages());
            if (string.IsNullOrWhiteSpace(message))
            {
                message = "Native synchronization is incomplete.";
            }

            if (lastError != message)
            {
                api.Logger.Warning(
                    "[FactionFramework] Native synchronization pending: "
                    + message);
            }

            lastError = message;
            return FactionOperationResult.Error(message);
        }

        private static string BuildSummary(FactionReconciliationResult result)
        {
            return result.Applied.Count == 0
                ? "Native groups already match current effective membership."
                : $"Native groups synchronized; applied {result.Applied.Count} membership change(s).";
        }

        public Dictionary<string, int> Read(string factionId)
        {
            return native.ReadManagedMembership(factionId);
        }

        public void Set(string factionId, string playerUid, int? level)
        {
            var faction = snapshot.GetValueOrDefault(factionId);
            if (faction?.OwnershipTransition is { } transition
                && playerUid == transition.ToUid && level == (int)EnumPlayerGroupMemberShip.Owner
                && desiredSnapshot.TryGetValue(factionId, out var desired))
            {
                int? previousDesired = desired.TryGetValue(transition.FromUid, out int rank) ? rank : null;
                if (!NativeOwnershipTransition.CanPromoteSuccessor(faction, playerUid, level,
                    native.ReadManagedMembership(factionId), (int)EnumPlayerGroupMemberShip.Owner, previousDesired))
                    throw new InvalidOperationException("Successor promotion waits for the former owner's required removal or rank reduction.");
            }
            native.SetManagedMembership(factionId, playerUid, level);
        }

        public void Dispose()
        {
            api.Event.UnregisterGameTickListener(retryListenerId);
            api.Event.SaveGameLoaded -= Initialize;
            api.Event.PlayerNowPlaying -= OnPlayer;
            factions.Synchronize = null;
        }
    }
}



