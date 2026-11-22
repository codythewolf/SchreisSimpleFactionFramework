using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FactionFramework;

internal sealed partial class TransactionService
{
    internal void PrepareDissolution(EconomyWorldData next, FactionRecord faction, EconomyLedger closing,
        EconomyDissolution plan, Action<EconomyWorldData, EconomyLedger, EconomyDissolution> distribute)
    {
        var previous = factions.EconomySnapshot();
        if (next.Revision != previous.Revision)
            throw new InvalidOperationException("Economy changed while dissolution was being prepared. Retry against current holdings.");

        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("faction-dissolution/" + faction.Id)))[..32].ToLowerInvariant();
        if (previous.TransactionEvidence.Any(t => t.Id == id))
            throw new RecoveryRequiredException("A disposal transaction already exists for this faction. Transaction: " + id);

        var source = previous.Ledgers.Single(l => l.Id == closing.Id);
        distribute(next, closing, plan);
        var audit = AppendPosted(previous, next, "faction-dissolved", plan.ApprovedBy, [source.Id],
            JsonSerializer.Serialize(new { faction.Id, faction.Name, source.Disposal, plan.Allocations, plan.TaxDisposition }), id);
        var expected = DissolutionLegs(next, source, plan);
        if (source.Disposal == EconomyDisposal.Destroy)
            audit.Legs.AddRange(expected.Where(l => l.Endpoint == "system:destroyed"));

        if (!closing.Closed || audit.Legs.Count != expected.Count || !expected.ToHashSet().SetEquals(audit.Legs)
            || audit.Legs.GroupBy(l => l.Currency).Any(group => group.Sum(l => l.Delta) != 0))
            throw new RecoveryRequiredException("Disposal posting differs from the approved distribution. No funds changed.");

        // The faction removal saves this candidate with the ledger changes and the posting together.
        next.Revision = checked(previous.Revision + 1);
    }

    private static List<TransactionLeg> DissolutionLegs(EconomyWorldData next, EconomyLedger source, EconomyDissolution plan)
    {
        var funds = source.Currencies.Where(c => c.Value > 0).ToArray();
        var legs = funds.Select(c => new TransactionLeg("ledger:" + source.Id, c.Tag, -c.Value)).ToList();
        if (source.Disposal == EconomyDisposal.Split)
        {
            var recipients = next.Ledgers.Where(l => l.OwnerKind == "player").ToDictionary(l => l.OwnerId);
            legs.AddRange(plan.Allocations.Select(a => new TransactionLeg("ledger:" + recipients[a.PlayerUid].Id, a.Currency, a.Amount)));
        }
        else if (funds.Length > 0)
        {
            string destination = source.Disposal == EconomyDisposal.Destroy
                ? "system:destroyed" : "ledger:" + next.Ledgers.Single(l => l.OwnerKind == "server").Id;
            legs.AddRange(funds.Select(c => new TransactionLeg(destination, c.Tag, c.Value)));
        }
        return legs;
    }
}
