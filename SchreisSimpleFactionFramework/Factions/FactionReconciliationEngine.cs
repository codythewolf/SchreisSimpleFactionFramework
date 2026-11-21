using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework
{
    // The adapter supplies a complete membership snapshot for a managed group.
    // Levels use the native ordering: larger values confer more access.
    public interface IFactionGroupStore
    {
        Dictionary<string, int> Read(string factionId);
        void Set(string factionId, string playerUid, int? level);
    }

    public enum FactionSyncOperation
    {
        Inspect,
        Add,
        Remove,
        RankIncrease,
        RankReduction,
        Repair,
        ClientRefresh
    }

    public sealed class FactionSyncChange
    {
        public string FactionId { get; init; } = "";
        public string PlayerUid { get; init; } = "";
        public FactionSyncOperation Operation { get; init; }
        public int? PreviousLevel { get; init; }
        public int? DesiredLevel { get; init; }
    }

    public sealed class FactionSyncFailure
    {
        public string FactionId { get; init; } = "";
        public string PlayerUid { get; init; } = "";
        public FactionSyncOperation Operation { get; init; }
        public string Reason { get; init; } = "";
    }

    public sealed class FactionSyncDeferredOperation
    {
        public string FactionId { get; init; } = "";
        public string PlayerUid { get; init; } = "";
        public FactionSyncOperation Operation { get; init; }
        public string Reason { get; init; } = "";
    }

    public sealed class FactionReconciliationResult
    {
        public List<FactionSyncChange> Applied { get; } = new();
        public List<FactionSyncFailure> Failures { get; } = new();
        public List<FactionSyncDeferredOperation> Deferred { get; } = new();

        public bool Succeeded => IsFullySynchronized;
        public bool IsFullySynchronized => Failures.Count == 0 && Deferred.Count == 0;

        public IEnumerable<string> Messages()
        {
            foreach (var failure in Failures)
                yield return Format(failure.FactionId, failure.PlayerUid, failure.Operation, failure.Reason);
            foreach (var deferred in Deferred)
                yield return Format(deferred.FactionId, deferred.PlayerUid, deferred.Operation, deferred.Reason);
        }

        private static string Format(string factionId, string playerUid,
            FactionSyncOperation operation, string reason)
        {
            string subject = string.IsNullOrWhiteSpace(playerUid)
                ? (string.IsNullOrWhiteSpace(factionId) ? "synchronization" : factionId)
                : (string.IsNullOrWhiteSpace(factionId) ? playerUid : $"{factionId}/{playerUid}");
            return $"{subject}: {operation}: {reason}";
        }
    }

    public static class FactionReconciliationEngine
    {
        // No operation queue: every call plans from the latest saved desired state.
        public static FactionReconciliationResult Run(
            IReadOnlyDictionary<string, Dictionary<string, int>> desired,
            IFactionGroupStore store,
            IEnumerable<string>? initiallyBlocked = null)
        {
            var result = new FactionReconciliationResult();
            var blocked = new HashSet<string>(
                initiallyBlocked ?? Array.Empty<string>(),
                StringComparer.Ordinal);
            var actual = new Dictionary<string, Dictionary<string, int>>(
                StringComparer.Ordinal);
            bool inspectionFailed = false;

            foreach (var faction in desired)
            {
                try
                {
                    actual[faction.Key] = store.Read(faction.Key);
                }
                catch (Exception ex)
                {
                    inspectionFailed = true;
                    result.Failures.Add(new FactionSyncFailure
                    {
                        FactionId = faction.Key,
                        Operation = FactionSyncOperation.Inspect,
                        Reason = ex.Message
                    });
                }
            }

            // Finish every removal/rank reduction across all groups before additions.
            foreach (var faction in actual)
            {
                foreach (var member in faction.Value)
                {
                    bool retained = desired[faction.Key].TryGetValue(
                        member.Key, out int desiredLevel);
                    if (retained && member.Value <= desiredLevel)
                        continue;

                    FactionSyncOperation operation = retained
                        ? FactionSyncOperation.RankReduction
                        : FactionSyncOperation.Remove;
                    int? nextLevel = retained ? desiredLevel : null;

                    try
                    {
                        store.Set(faction.Key, member.Key, nextLevel);
                        result.Applied.Add(new FactionSyncChange
                        {
                            FactionId = faction.Key,
                            PlayerUid = member.Key,
                            Operation = operation,
                            PreviousLevel = member.Value,
                            DesiredLevel = nextLevel
                        });
                    }
                    catch (Exception ex)
                    {
                        blocked.Add(member.Key);
                        result.Failures.Add(new FactionSyncFailure
                        {
                            FactionId = faction.Key,
                            PlayerUid = member.Key,
                            Operation = operation,
                            Reason = ex.Message
                        });
                    }
                }
            }

            foreach (var faction in desired)
            {
                foreach (var member in faction.Value)
                {
                    int previousLevel = 0;
                    bool hadActual = actual.TryGetValue(faction.Key, out var members)
                        && members.TryGetValue(member.Key, out previousLevel);
                    FactionSyncOperation operation = !hadActual
                        ? FactionSyncOperation.Add
                        : previousLevel < member.Value
                            ? FactionSyncOperation.RankIncrease
                            : FactionSyncOperation.Repair;

                    if (inspectionFailed || blocked.Contains(member.Key))
                    {
                        result.Deferred.Add(new FactionSyncDeferredOperation
                        {
                            FactionId = faction.Key,
                            PlayerUid = member.Key,
                            Operation = operation,
                            Reason = inspectionFailed
                                ? "addition deferred until all required removals can be verified."
                                : "addition deferred because a required removal or rank reduction failed."
                        });
                        continue;
                    }

                    // Also repairs divergent online/offline copies and cache entries.
                    // Set must be idempotent and verify its postcondition.
                    try
                    {
                        store.Set(faction.Key, member.Key, member.Value);
                        if (!hadActual || previousLevel != member.Value)
                        {
                            result.Applied.Add(new FactionSyncChange
                            {
                                FactionId = faction.Key,
                                PlayerUid = member.Key,
                                Operation = operation,
                                PreviousLevel = hadActual ? previousLevel : null,
                                DesiredLevel = member.Value
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        result.Failures.Add(new FactionSyncFailure
                        {
                            FactionId = faction.Key,
                            PlayerUid = member.Key,
                            Operation = operation,
                            Reason = ex.Message
                        });
                    }
                }
            }

            return result;
        }
    }
}
