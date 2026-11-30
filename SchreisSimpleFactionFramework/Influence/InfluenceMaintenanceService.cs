using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework;

public static class InfluenceMaintenanceRules
{
    public static long RequiredMembers(InfluenceSettings settings, int active)
    {
        if (active == 0) return 0;
        return settings.Maintenance.Select(r => r.Evaluate(active, true)).Where(n => n.HasValue)
            .Select(n => checked((long)decimal.Ceiling(n!.Value))).DefaultIfEmpty(0).Max();
    }

    public static InfluenceRecord[] DisableOrder(InfluenceSettings settings, IEnumerable<InfluenceRecord> records, int fullMembers)
    {
        if (fullMembers < 0) throw new InvalidOperationException("Negative effective membership count.");
        var active = records.Where(r => r.Active).OrderByDescending(r => r.FoundedSequence).ToArray();
        int sustainable = active.Length;
        while (sustainable > 0 && RequiredMembers(settings, sustainable) > fullMembers) sustainable--;
        return active.Take(active.Length - sustainable).ToArray();
    }
}

// All deadlines are UTC wall time. Calendar progression and online-player count are deliberately irrelevant.
public sealed class InfluenceMaintenanceService : IDisposable
{
    private readonly ICoreServerAPI api;
    private readonly FactionService factions;
    private readonly FactionTypeService types;
    private readonly Func<DateTimeOffset> now;
    private readonly HashSet<(string Player, string Faction, string Episode)> warned = new();
    private readonly Dictionary<string, string> failures = new(StringComparer.Ordinal);
    private bool started, disposed, checking, queued;
    private long listener;
    private sealed record Notice(string Faction, string Message, string? Episode = null);

    public InfluenceMaintenanceService(ICoreServerAPI api, FactionService factions, FactionTypeService types, Func<DateTimeOffset>? now = null)
    { this.api = api; this.factions = factions; this.types = types; this.now = now ?? (() => DateTimeOffset.UtcNow); }

    public void Start() => Start(registerRunGame: true);

    internal void Start(bool registerRunGame)
    {
        if (started || disposed) return;
        started = true;
        factions.Changed += Queue;
        types.Changed += Queue;
        api.Event.PlayerNowPlaying += Login;
        api.Event.PlayerDisconnect += Disconnect;
        listener = api.Event.RegisterGameTickListener(_ => Check(), 15000);
        if (registerRunGame) api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, Check);
        else Check();
    }

    private void Queue()
    {
        if (disposed || queued) return;
        queued = true;
        api.Event.EnqueueMainThreadTask(() => { queued = false; if (!disposed) Check(); }, "faction-influence-maintenance");
    }
    private void Login(IServerPlayer player) => Queue();
    private void Disconnect(IServerPlayer player)
    { warned.RemoveWhere(k => k.Player == player.PlayerUID); failures.Remove("notice:" + player.PlayerUID); }
    private void Check()
    {
        if (disposed || !factions.IsLoaded) return;
        var result = Reconcile();
        if (!result.Succeeded) Report("register", result.Message);
        else failures.Remove("register");
    }
    private void Report(string key, string message)
    {
        if (failures.GetValueOrDefault(key) == message) return;
        failures[key] = message;
        api.Logger.Warning("{0}", "[FactionFramework] SoI maintenance will retry: " + message);
    }
    private static bool Unavailable(FactionRecord f) => FactionAuthorization.Unavailable(f);
    private InfluenceSettings Settings(FactionRecord f)
    {
        if (!types.TryGetType(f.TypeId, out var type) || !type.Enabled) throw new InvalidOperationException("Faction type unavailable for " + f.Name + ".");
        var settings = type.Influence?.Copy() ?? InfluenceSettings.Defaults(f.TypeId);
        settings.Validate(); return settings;
    }
    private static bool Receives(FactionRecord faction, string uid) => faction.LeaderUid == uid || InfluencePermissions.All.Any(p => FactionRanks.Has(faction, uid, p));
    private static string Warning(FactionRecord faction, InfluenceShortage shortage, int full, long required, int active)
        => $"SoI membership warning: {faction.Name} has {full} effective full members; {active} active SoIs require {required}. "
            + $"Correct the shortage by {shortage.DeadlineUtc.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC. Unsupported SoIs will be disabled newest-founded first. "
            + "Inspect: /faction soi " + FactionCommandArguments.Quote(faction.Name) + " maintenance";

    public FactionOperationResult Reconcile()
    {
        if (disposed) return FactionOperationResult.Error("SoI maintenance service is stopped.");
        if (checking) return FactionOperationResult.Success("SoI maintenance check already in progress.");
        checking = true;
        try
        {
            var world = factions.InfluenceSnapshot(); var data = world.Influence;
            var membership = factions.MembershipModel(); var notices = new List<Notice>();
            bool changed = false; var instant = now();
            foreach (var faction in world.Factions.Where(f => data.Records.Any(r => r.FactionId == f.Id) || data.Shortages.Any(s => s.FactionId == f.Id)))
            {
                if (Unavailable(faction)) continue;
                InfluenceSettings settings; int full; InfluenceRecord[] active; long required; InfluenceRecord[] disable;
                try
                {
                    settings = Settings(faction); full = membership.Beneficiaries(faction.Id).Count;
                    active = data.Records.Where(r => r.FactionId == faction.Id && r.Active).ToArray();
                    required = InfluenceMaintenanceRules.RequiredMembers(settings, active.Length);
                    disable = InfluenceMaintenanceRules.DisableOrder(settings, active, full);
                    failures.Remove(faction.Id);
                }
                catch (Exception ex) { Report(faction.Id, ex.Message); continue; }
                var shortage = data.Shortages.SingleOrDefault(s => s.FactionId == faction.Id);
                if (full >= required)
                {
                    if (shortage == null) continue;
                    data.Shortages.Remove(shortage); changed = true;
                    Event(data, "shortage-recovered", faction.Id, instant, new { Shortage = shortage, FullMembers = full, Active = active.Length, Required = required });
                    notices.Add(new(faction.Id, $"SoI membership shortage resolved: {faction.Name}. Its grace deadline is cancelled. Disabled SoIs remain disabled until explicitly reactivated."));
                    continue;
                }
                if (shortage == null)
                {
                    shortage = new() { Id = Guid.NewGuid().ToString("N"), FactionId = faction.Id, StartedUtc = instant, DeadlineUtc = instant.AddDays(settings.MembershipGraceDaysRealTime),
                        GraceDays = settings.MembershipGraceDaysRealTime, FullMembersAtStart = full, RequiredMembersAtStart = required, ActiveAtStart = active.Length };
                    data.Shortages.Add(shortage); changed = true;
                    Event(data, "shortage-start", faction.Id, instant, new { Shortage = shortage }, shortage.Id);
                    if (instant < shortage.DeadlineUtc) notices.Add(new(faction.Id, Warning(faction, shortage, full, required, active.Length), shortage.Id));
                }
                if (instant < shortage.DeadlineUtc) continue;
                var before = disable.Select(r => JsonSerializer.Deserialize<InfluenceRecord>(JsonSerializer.Serialize(r))!).ToArray();
                foreach (var record in disable) { record.Active = false; record.StateReason = "membership shortage"; }
                data.Shortages.Remove(shortage); changed = true;
                Event(data, "shortage-disable", faction.Id, instant, new { Shortage = shortage, FullMembers = full, Required = required, Before = before, After = disable });
                string names = string.Join(", ", disable.Take(5).Select(r => r.Name)) + (disable.Length > 5 ? ", ..." : "");
                notices.Add(new(faction.Id, $"SoI grace period expired: {faction.Name}. Disabled {disable.Length} newest-founded SoI(s): {names}. "
                    + $"Effective full members: {full}; remaining active: {active.Length - disable.Length}. Records and ownership are retained; reactivation is manual."));
            }
            if (changed)
            {
                data.Revision = checked(data.Revision + 1);
                var result = factions.CommitInfluence(world);
                if (!result.Succeeded) return result;
                var recipients = factions.InfluenceSnapshot().Factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
                foreach (var notice in notices) Publish(notice, recipients.GetValueOrDefault(notice.Faction));
                try { api.Logger.Notification("[FactionFramework] SoI membership maintenance state saved."); } catch { /* Saved evidence is authoritative. */ }
            }
            NotifyOutstanding();
            return FactionOperationResult.Success(changed ? "SoI maintenance changes saved." : "SoI maintenance is current.");
        }
        catch (Exception ex) { return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error("SoI maintenance check failed: " + ex.Message); }
        finally { checking = false; }
    }

    private void Event(InfluenceWorldData data, string kind, string faction, DateTimeOffset instant, object details, string? id = null)
        => data.Operations.Add(new() { Id = id ?? Guid.NewGuid().ToString("N"), Kind = kind, FactionId = faction, Actor = "server", Utc = instant,
            GameDays = api.World.Calendar.TotalDays, Details = JsonSerializer.Serialize(details) });

    private void Publish(Notice notice, FactionRecord? faction)
    {
        if (faction == null || Unavailable(faction)) return;
        foreach (var player in api.Server.Players.Where(p => p.ConnectionState == EnumClientState.Playing && Receives(faction, p.PlayerUID)))
        {
            if (notice.Episode != null && warned.Contains((player.PlayerUID, faction.Id, notice.Episode))) continue;
            try
            {
                player.SendMessage(GlobalConstants.GeneralChatGroup, NativeChatText.Escape(notice.Message), EnumChatType.Notification);
                if (notice.Episode != null) warned.Add((player.PlayerUID, faction.Id, notice.Episode));
            }
            catch (Exception ex) { Report("notice:" + player.PlayerUID, ex.Message); }
        }
    }
    private void NotifyOutstanding()
    {
        var world = factions.InfluenceSnapshot();
        var episodes = world.Influence.Shortages.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var membership = factions.MembershipModel();
        var factionsById = world.Factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
        warned.RemoveWhere(k => !episodes.Contains(k.Episode));
        foreach (var shortage in world.Influence.Shortages)
        {
            var faction = factionsById[shortage.FactionId];
            try
            {
                int active = world.Influence.Records.Count(r => r.FactionId == faction.Id && r.Active);
                Publish(new(faction.Id, Warning(faction, shortage, membership.Beneficiaries(faction.Id).Count,
                    InfluenceMaintenanceRules.RequiredMembers(Settings(faction), active), active), shortage.Id), faction);
            }
            catch (Exception ex) { Report(faction.Id, ex.Message); }
        }
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (started) { factions.Changed -= Queue; types.Changed -= Queue; api.Event.PlayerNowPlaying -= Login; api.Event.PlayerDisconnect -= Disconnect; api.Event.UnregisterGameTickListener(listener); }
        warned.Clear(); failures.Clear();
    }
}
