using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class EconomyService
{
    internal EconomyLedger InfluenceSource(Caller caller, string reference, IReadOnlyList<CurrencyCost> costs)
    {
        if (costs.Count == 0) throw new InvalidOperationException("There is no currency charge; omit the ledger option.");
        var source = Resolve(caller, reference, EconomyRight.Pay);
        var trial = Copy(source);
        foreach (var cost in costs) TakeValue(trial, cost.CurrencyId, cost.BaseUnits);
        return source;
    }
    internal void DebitInfluence(FactionWorldData next, Caller caller, string sourceId, IReadOnlyList<CurrencyCost> costs, string id, string reference)
    {
        InfluenceSource(caller, sourceId, costs);
        var previous = next.Economy.Copy();
        var source = next.Economy.Ledgers.Single(l => l.Id == sourceId);
        foreach (var cost in costs) TakeValue(source, cost.CurrencyId, cost.BaseUnits);
        next.Economy.Revision = checked(previous.Revision + 1);
        AppendAudit(previous, next.Economy, "influence-payment", Actor(caller), new[] { sourceId }, JsonSerializer.Serialize(new { InfluenceId = reference, Costs = costs }), id);
    }
}
