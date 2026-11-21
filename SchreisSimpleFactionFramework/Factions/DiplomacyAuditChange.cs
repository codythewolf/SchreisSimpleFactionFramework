using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public sealed class DiplomacyAuditChange
{
    public string Kind { get; set; } = "";
    public string RecordId { get; set; } = "";
    public List<string> FactionIds { get; set; } = new();
    public JsonElement? Before { get; set; }
    public JsonElement? After { get; set; }

    internal static List<DiplomacyAuditChange> Between(FactionDiplomacyData before, FactionDiplomacyData after)
    {
        var result = new List<DiplomacyAuditChange>();
        void Compare<T>(string kind, IEnumerable<T> old, IEnumerable<T> next, System.Func<T, string> id, System.Func<T, List<string>> factions)
        {
            var previous = old.ToDictionary(id);
            foreach (var record in next)
            {
                previous.TryGetValue(id(record), out var prior);
                if (JsonSerializer.Serialize(prior) == JsonSerializer.Serialize(record)) continue;
                result.Add(new() { Kind = kind, RecordId = id(record), FactionIds = factions(record),
                    Before = prior == null ? null : JsonSerializer.SerializeToElement(prior), After = JsonSerializer.SerializeToElement(record) });
            }
        }
        Compare("relationship", before.Relationships, after.Relationships, r => r.Id, r => [r.FirstId, r.SecondId]);
        Compare("proposal", before.Proposals, after.Proposals, p => p.Id, p => [p.FromId, p.ToId]);
        Compare("hosting", before.HostingApprovals, after.HostingApprovals, a => a.Id, a => [a.RootId, a.ChildId, a.ParentId]);
        return result;
    }
}
