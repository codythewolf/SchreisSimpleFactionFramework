using System;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal static class JournalLedgerReference
{
    internal static Party Owner(ICoreServerAPI api, Caller caller, System.Func<string, FactionRecord?> findFaction, string reference)
        => reference switch
        {
            "me" => new(PartyKind.Player, caller.Player?.PlayerUID ?? throw new InvalidOperationException("Personal ledger requires a player.")),
            "server" => new(PartyKind.Server, "server"),
            _ when reference.StartsWith("faction:", StringComparison.Ordinal) =>
                new(PartyKind.Faction, (findFaction(reference[8..]) ?? throw new InvalidOperationException("Unknown faction.")).Id),
            _ when reference.StartsWith("player:", StringComparison.Ordinal) =>
                new(PartyKind.Player, (api.PlayerData.GetPlayerDataByUid(reference[7..]) ?? api.PlayerData.GetPlayerDataByLastKnownName(reference[7..]))?.PlayerUID
                    ?? throw new InvalidOperationException("Unknown player. They must have joined this server before.")),
            _ => throw new InvalidOperationException("Use me, player:<nameOrUid>, faction:<nameOrId>, server, or a ledger ID. Quote references containing spaces.")
        };

    internal static LedgerDefinition? Find(JournalReadView read, ICoreServerAPI api, Caller caller,
        System.Func<string, FactionRecord?> findFaction, string reference)
        => read.Ledger(reference) ?? read.Ledger(Owner(api, caller, findFaction, reference));

    internal static LedgerDefinition Resolve(ICoreServerAPI api, System.Func<string, FactionRecord?> findFaction,
        JournalRuntime runtime, JournalLedgerPolicy policy, Caller caller, string reference, EconomyRight right, DateTimeOffset now,
        LedgerDefinition? payer = null)
    {
        var read = runtime.Read();
        var ledger = read.Ledger(reference);
        if (right == EconomyRight.View && ledger != null && caller.HasPrivilege(Privilege.controlserver))
            return ledger; // Administrators can inspect a retained ledger by ID.
        var owner = ledger?.Owner ?? Owner(api, caller, findFaction, reference);
        ledger ??= read.Ledger(owner);
        if (payer == null)
            policy.RequireLedgerRight(caller, ledger ?? new LedgerDefinition("", owner, 0, false, false), right);
        else
        {
            Require(payer.Owner != owner, "Source and recipient must differ.");
            policy.RequireLedgerRecipient(owner);
        }
        Require(ledger?.Closed != true, "This ledger is closed. Administrators can inspect it by ID.");
        if (ledger != null) return ledger;

        string id = PreviewConfirmation.NewToken();
        runtime.Ledgers.Register(caller, id, id, id, owner, now, payer == null ? right : null, payer?.Id);
        return runtime.Read().Ledger(id)!;
    }
}
