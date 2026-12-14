using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionAuditSettings
    {
        public int RetentionDays { get; set; } = 90;
        public int MaxFileBytes { get; set; } = 5 * 1024 * 1024;
        public void Validate()
        {
            if (RetentionDays < 1 || RetentionDays > 3650 || MaxFileBytes < 65536)
                throw new InvalidOperationException("Audit retention must be 1–3650 days and file size at least 65536 bytes.");
        }
    }
    public sealed class FactionAuditChange
    {
        public string FactionId { get; set; } = "";
        public FactionRecord? Before { get; set; }
        public FactionRecord? After { get; set; }
    }
    public sealed class FactionAuditEntry
    {
        public string EventId { get; set; } = Guid.NewGuid().ToString("N");
        public DateTimeOffset Utc { get; set; } = DateTimeOffset.UtcNow;
        public string ActorUid { get; set; } = "system";
        public string ActorName { get; set; } = "System";
        public bool Administrator { get; set; }
        public string Action { get; set; } = "state change";
        public List<string> AffectedFactionIds { get; set; } = new();
        public List<FactionAuditChange> Changes { get; set; } = new();
        public List<DiplomacyAuditChange> DiplomacyChanges { get; set; } = new();
        public FactionSeparationSettings? SeparationPolicyBefore { get; set; }
        public FactionSeparationSettings? SeparationPolicyAfter { get; set; }
        public int? SchemaVersionBefore { get; set; }
        public int? SchemaVersionAfter { get; set; }
    }

    public sealed partial class FactionService
    {
        private IPlayer? auditActor;
        private string auditAction = "system reconciliation";
        private string? auditWarning;
        private FactionAuditSettings? auditSettings;

        internal OnCommandDelegate AuditedHandler(OnCommandDelegate handler, string action)
            => args => WithAuditActor(args.Caller.Player, action, () => handler(args));

        internal T WithAuditActor<T>(IPlayer? actor, string action, Func<T> change)
        {
            var oldActor = auditActor;
            string oldAction = auditAction;
            auditActor = actor;
            auditAction = action;
            try { return change(); }
            finally { auditActor = oldActor; auditAction = oldAction; }
        }

        private string AuditDirectory => Path.Combine(api.GetOrCreateDataPath("FactionFrameworkAudit"),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(api.WorldManager.SaveGame.SavegameIdentifier.ToString()))));

        private void WriteAudit(FactionWorldData before, FactionWorldData after)
        {
            try { WriteAuditCore(before, after); }
            catch (Exception ex) { ReportAuditFailure(ex); }
        }

        private void ReportAuditFailure(Exception ex)
        {
            auditSettings = null;
            auditWarning = "Faction change saved, but its audit entry could not be written. Check the server log.";
            api.Logger.Warning("[FactionFramework] " + auditWarning + " " + ex.Message);
            try { (auditActor as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup, auditWarning, EnumChatType.Notification); }
            catch { /* Diagnostics must not change the committed operation's outcome. */ }
        }

        private void WriteAuditCore(FactionWorldData before, FactionWorldData after)
        {
            // Only gameplay fields belong in the operator log. Namespace data stays in the save.
            static FactionRecord? AuditView(FactionRecord? record) =>
                record?.CustomData == null ? record : record.Copy();

            var previous = before.Factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
            var current = after.Factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
            var changes = new List<FactionAuditChange>();
            foreach (string id in previous.Keys.Union(current.Keys, StringComparer.Ordinal))
            {
                var old = AuditView(previous.GetValueOrDefault(id));
                var next = AuditView(current.GetValueOrDefault(id));
                if (old == null || next == null || !JsonSerializer.SerializeToUtf8Bytes(old).AsSpan()
                        .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(next)))
                    changes.Add(new() { FactionId = id, Before = old, After = next });
            }
            var diplomacyChanges = DiplomacyAuditChange.Between(before.Diplomacy, after.Diplomacy);
            if (changes.Count == 0 && diplomacyChanges.Count == 0 && before.SchemaVersion == after.SchemaVersion) return;
            var entry = new FactionAuditEntry { ActorUid = auditActor?.PlayerUID ?? "system",
                ActorName = auditActor?.PlayerName ?? "System", Administrator = auditActor?.HasPrivilege(Privilege.controlserver) == true,
                Action = auditAction, Changes = changes, DiplomacyChanges = diplomacyChanges,
                SchemaVersionBefore = before.SchemaVersion == after.SchemaVersion ? null : before.SchemaVersion,
                SchemaVersionAfter = before.SchemaVersion == after.SchemaVersion ? null : after.SchemaVersion };
            var affected = changes.Select(c => c.FactionId).ToHashSet(StringComparer.Ordinal);
            foreach (var change in diplomacyChanges) affected.UnionWith(change.FactionIds);
            foreach (var f in before.Factions)
                if (affected.Contains(FactionDiplomacyData.RootOf(previous, f.Id))) affected.Add(f.Id);
            foreach (var f in after.Factions)
                if (affected.Contains(FactionDiplomacyData.RootOf(current, f.Id))) affected.Add(f.Id);
            foreach (var change in changes)
            {
                var old = change.Before;
                var next = change.After;
                if (old?.ParentResidenceId != next?.ParentResidenceId)
                {
                    if (old?.ParentResidenceId is { } previousParent) affected.Add(previousParent);
                    if (next?.ParentResidenceId is { } newParent) affected.Add(newParent);
                }
                var oldLinks = old?.AffiliatedResidenceIds ?? new();
                var newLinks = next?.AffiliatedResidenceIds ?? new();
                affected.UnionWith(oldLinks.Except(newLinks).Concat(newLinks.Except(oldLinks)));
                if (JsonSerializer.Serialize(old?.ParentAdmissionApproval) != JsonSerializer.Serialize(next?.ParentAdmissionApproval))
                {
                    if (old?.ParentAdmissionApproval is { } previousApproval) affected.Add(previousApproval.ParentId);
                    if (next?.ParentAdmissionApproval is { } newApproval) affected.Add(newApproval.ParentId);
                }
                if (JsonSerializer.Serialize(old?.ChildLeaderApproval) != JsonSerializer.Serialize(next?.ChildLeaderApproval))
                {
                    if (old?.ChildLeaderApproval is { } previousSuccessor) affected.Add(previousSuccessor.ParentId);
                    if (next?.ChildLeaderApproval is { } newSuccessor) affected.Add(newSuccessor.ParentId);
                }
                if (old?.SeparationApproval is { } oldSeparation) affected.Add(oldSeparation.ParentId);
                if (next?.SeparationApproval is { } newSeparation) affected.Add(newSeparation.ParentId);
                if (old?.TraitorTag is { } oldTag) affected.Add(oldTag.BetrayedFactionId);
                if (next?.TraitorTag is { } newTag) affected.Add(newTag.BetrayedFactionId);
                var oldApprovals = old?.AffiliationApprovals ?? new();
                var newApprovals = next?.AffiliationApprovals ?? new();
                foreach (string residence in oldApprovals.Select(a => a.ResidenceId).Union(newApprovals.Select(a => a.ResidenceId)))
                    if (JsonSerializer.Serialize(oldApprovals.Find(a => a.ResidenceId == residence))
                        != JsonSerializer.Serialize(newApprovals.Find(a => a.ResidenceId == residence))) affected.Add(residence);
            }
            entry.AffectedFactionIds = affected.OrderBy(id => id, StringComparer.Ordinal).ToList();
            // Native group creation completes asynchronously outside the chat handler scope.
            var creations = changes.Where(c => c.Before == null && c.After != null).ToList();
            if (auditActor == null && creations.Count == 1 && creations[0].After is { } founded)
            {
                entry.ActorUid = founded.LeaderUid;
                entry.ActorName = api.PlayerData.GetPlayerDataByUid(founded.LeaderUid)?.LastKnownPlayername ?? founded.LeaderUid;
                entry.Administrator = IsServerAdmin(founded.LeaderUid);
                entry.Action = "faction founded";
            }
            AppendAuditEntry(entry);
        }

        private void WriteSeparationPolicyAudit(FactionSeparationSettings before, FactionSeparationSettings after)
        {
            AppendAuditEntry(new FactionAuditEntry
            {
                ActorUid = auditActor?.PlayerUID ?? "system", ActorName = auditActor?.PlayerName ?? "System",
                Administrator = auditActor?.HasPrivilege(Privilege.controlserver) == true,
                Action = "global secession policy", SeparationPolicyBefore = before, SeparationPolicyAfter = after
            });
        }

        private void AppendAuditEntry(FactionAuditEntry entry)
        {
            try
            {
                if (auditSettings == null)
                {
                    var loadedSettings = ConfigurationInitialization.Read<FactionAuditSettings>(api, ConfigurationDefaults.Audit, allowInitialize: true);
                    loadedSettings.Validate(); auditSettings = loadedSettings;
                }
                string directory = AuditDirectory;
                Directory.CreateDirectory(directory);
                foreach (string old in Directory.GetFiles(directory, "audit-*.jsonl"))
                    if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-auditSettings.RetentionDays)) File.Delete(old);
                string? file = Directory.GetFiles(directory, "audit-*.jsonl").OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault();
                if (file == null || new FileInfo(file).Length >= auditSettings.MaxFileBytes)
                    file = Path.Combine(directory, "audit-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") + ".jsonl");
                File.AppendAllText(file, JsonSerializer.Serialize(entry) + Environment.NewLine, Encoding.UTF8);
                auditWarning = null;
            }
            catch (Exception ex)
            {
                // Gameplay is already committed. Never present this as a rejected mutation.
                ReportAuditFailure(new IOException("Event " + entry.EventId + ": " + ex.Message, ex));
            }
        }

        internal FactionOperationResult ReadAudit(IPlayer actor, string name, int page)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            bool admin = actor.HasPrivilege(Privilege.controlserver);
            var faction = name == "*" && admin ? null : FindFoundingParent(name);
            if (faction == null && !(admin && name == "*")) return FactionOperationResult.Error("No such faction; administrators may use * for global history.");
            if (!admin && !FactionRanks.Has(faction!, actor.PlayerUID, FactionPermission.ReadAudit))
                return FactionOperationResult.Error("Your direct rank cannot read this faction's audit history.");
            if (page < 1) return FactionOperationResult.Error("Page must be positive.");
            try
            {
                var entries = new List<FactionAuditEntry>();
                if (Directory.Exists(AuditDirectory))
                    foreach (string file in Directory.GetFiles(AuditDirectory, "audit-*.jsonl"))
                        foreach (string line in File.ReadLines(file))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            var entry = JsonSerializer.Deserialize<FactionAuditEntry>(line);
                            if (entry != null && (faction == null || entry.AffectedFactionIds.Contains(faction.Id)
                                || entry.Changes.Any(c => c.FactionId == faction.Id))) entries.Add(entry);
                        }
                entries = entries.OrderByDescending(e => e.Utc).ThenByDescending(e => e.EventId).ToList();
                int pages = Math.Max(1, (entries.Count + 4) / 5);
                if (page > pages) return FactionOperationResult.Error("Page out of range. Last page: " + pages);
                var lines = new List<string> { $"Audit for '{name}' — Page {page}/{pages}; {entries.Count} events" };
                if (auditWarning != null) lines.Add(auditWarning);
                var root = faction == null ? null : FactionDiplomacyData.Root(factionData.Factions, faction.Id);
                foreach (var entry in entries.Skip((page - 1) * 5).Take(5))
                {
                    lines.Add($"{entry.Utc:yyyy-MM-dd HH:mm:ss} UTC — {entry.ActorName} [{entry.ActorUid}]; {entry.Action}; admin: {entry.Administrator}; event {entry.EventId}");
                    if (faction == null && entry.SchemaVersionAfter.HasValue)
                        lines.Add($"World schema: {entry.SchemaVersionBefore} → {entry.SchemaVersionAfter}");
                    if (faction == null && entry.SeparationPolicyAfter != null)
                        lines.Add("Secession policy: " + JsonSerializer.Serialize(entry.SeparationPolicyBefore) + " → " + JsonSerializer.Serialize(entry.SeparationPolicyAfter));
                    foreach (var change in entry.DiplomacyChanges.Where(c => faction == null || c.FactionIds.Contains(faction.Id)
                        || c.FactionIds.Contains(root!)))
                    {
                        string State(JsonElement? element) => element is not { } e ? "none"
                            : e.TryGetProperty("State", out var state) ? state.GetString() ?? "unknown"
                            : e.TryGetProperty("EndedUtc", out var ended) && ended.ValueKind != JsonValueKind.Null ? "ended"
                            : e.TryGetProperty("Status", out var status) ? ((DiplomaticStatus)status.GetInt32()).ToString() : "changed";
                        lines.Add($"Diplomacy {change.Kind} {change.RecordId}: {State(change.Before)} → {State(change.After)}");
                    }
                    // Never expose the other endpoint's record through a faction-filtered view.
                    foreach (var change in entry.Changes.Where(c => faction == null || c.FactionId == faction.Id))
                        lines.Add($"Faction {change.FactionId}: {change.Before?.Name ?? "(created)"} → {change.After?.Name ?? "(deleted)"}; "
                            + "changed fields: " + ChangedFields(change.Before, change.After));
                    if (faction != null && entry.Changes.All(c => c.FactionId != faction.Id))
                        lines.Add("Relationship event affecting this faction.");
                }
                return FactionOperationResult.Success(string.Join("\n", lines));
            }
            catch (Exception ex) { api.Logger.Warning("[FactionFramework] Audit read failed: " + ex.Message); return FactionOperationResult.Error("Could not read audit history. Check the server log."); }
        }

        private static string ChangedFields(FactionRecord? before, FactionRecord? after)
        {
            if (before == null || after == null) return "record";
            var old = JsonSerializer.SerializeToElement(before);
            return string.Join(", ", JsonSerializer.SerializeToElement(after).EnumerateObject()
                .Where(p => !old.TryGetProperty(p.Name, out var previous) || previous.GetRawText() != p.Value.GetRawText()).Select(p => p.Name));
        }
    }
}
