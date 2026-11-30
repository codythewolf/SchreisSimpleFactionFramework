using System;
using System.Collections.Generic;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalCofferLocation(int X, int Y, int Z, int Dimension);
internal sealed record JournalCofferDefinition(string Id, string Ledger, string Currency, long Revision, bool Invalidated, JournalCofferLocation? Location);
internal sealed record JournalCofferChange(JournalCofferDefinition? Before, JournalCofferDefinition After);
internal sealed record CofferChanged(JournalCofferChange Change) : JournalPayload;
internal static class JournalCofferValidation
{
    internal static void Definition(JournalCofferDefinition value)
    {
        Require(value != null, "Missing Coffer definition."); Id(value.Id); Id(value.Ledger); Currency(value.Currency);
        Require(value.Revision >= 0 && (!value.Invalidated || value.Location == null), "Invalid Coffer revision/location.");
        if (value.Location != null) Require(value.Location.Y >= 0 && value.Location.Dimension >= 0, "Invalid Coffer location.");
    }
    internal static void All(IEnumerable<JournalCofferDefinition> coffers, System.Func<string, bool> knownLedger)
    {
        var active = new HashSet<(string, string)>(); var places = new HashSet<JournalCofferLocation>(); var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var coffer in coffers)
        {
            Definition(coffer); Require(ids.Add(coffer.Id) && knownLedger(coffer.Ledger), "Duplicate Coffer or missing ledger.");
            if (!coffer.Invalidated) Require(active.Add((coffer.Ledger, coffer.Currency)) && (coffer.Location == null || places.Add(coffer.Location)), "Coffer reservation/location is already occupied.");
        }
    }
}
