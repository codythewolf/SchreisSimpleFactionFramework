using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed class JournalCofferCommands(ICoreServerAPI api, JournalRuntime runtime, JournalLedgerPolicy policy,
    System.Func<string, FactionRecord?> findFaction, EconomyConfig config)
{
    private sealed record Invalidation(string Token, JournalCofferDefinition Link, BlockPos? Position, DateTimeOffset Expires);
    private readonly PreviewStore<Invalidation> quotes = new(q => q.Expires, q => q.Token);
    private JournalCofferBackend Coffers => runtime.Coffers!;
    internal void ApplyConfig(EconomyConfig updated) => config = updated;

    internal FactionOperationResult Create(Caller caller)
    {
        runtime.Read();
        return runtime.GameplayFees!.AcquireCoffer(caller, config, DateTimeOffset.UtcNow);
    }

    internal FactionOperationResult Bind(Caller caller, string reference, string tag, BlockPos pos)
    {
        runtime.Read();
        Require(Coffers.Assignment(caller, pos, EnumBlockAccessFlags.BuildOrBreak).Length == 0, "Unbind this Coffer before assigning it again.");
        Coffers.RequireCurrency(tag);
        var ledger = Ledger(caller, reference);
        string id = Coffers.Bind(caller, ledger.Id, tag, pos);
        return FactionOperationResult.Success($"Bound Coffer {id} to ledger {ledger.Id} for {tag}.");
    }

    internal FactionOperationResult Describe(Caller caller, BlockPos pos)
    {
        runtime.Read();
        return FactionOperationResult.Success(Coffers.Describe(caller, pos));
    }

    internal FactionOperationResult PreviewLocal(Caller caller, BlockPos pos)
    {
        runtime.Read();
        var id = Coffers.Assignment(caller, pos, EnumBlockAccessFlags.BuildOrBreak);
        var link = Coffers.Manage(caller, id);
        Require(Coffers.RecoverableAssignment(id, pos), "Coffer assignment/location mismatch.");
        return Preview(caller, link, pos);
    }

    internal FactionOperationResult PreviewRemote(Caller caller, string reference, string tag)
    {
        var ledger = Ledger(caller, reference);
        var link = runtime.Read().Coffers.SingleOrDefault(c => !c.Invalidated && c.Ledger == ledger.Id && c.Currency == tag)
            ?? throw new InvalidOperationException("No current Coffer reservation.");
        return Preview(caller, link, null);
    }

    private LedgerDefinition Ledger(Caller caller, string reference)
    {
        var ledger = JournalLedgerReference.Resolve(api, findFaction, runtime, policy, caller, reference, EconomyRight.ManageCoffers, DateTimeOffset.UtcNow);
        Require(ledger.DissolutionApproval == null, "Ledger is reserved for dissolution.");
        return ledger;
    }

    private FactionOperationResult Preview(Caller caller, JournalCofferDefinition link, BlockPos? pos)
    {
        var now = DateTimeOffset.UtcNow;
        string token = PreviewConfirmation.NewToken();
        quotes.Prune(now);
        quotes[EconomyService.Actor(caller)] = new(token, link, pos?.Copy(), now.AddSeconds(60));
        return FactionOperationResult.Success($"Invalidate Coffer {link.Id} | Ledger: {link.Ledger} | Currency: {link.Currency}. "
            + "Funds remain in the ledger. Old assigned items will no longer activate."
            + PreviewConfirmation.Prompt("/coffer confirm ", token));
    }

    internal FactionOperationResult Confirm(Caller caller, string token)
    {
        runtime.Read();
        string actor = EconomyService.Actor(caller);
        Require(quotes.TryMatchShort(actor, token, actor, DateTimeOffset.UtcNow, out var quote), "Coffer confirmation missing or expired.");
        quotes.Remove(actor);
        var current = Coffers.Manage(caller, quote.Link.Id);
        Require(current == quote.Link, "Coffer state changed; request a fresh preview.");
        if (quote.Position is { } pos)
            Require(Coffers.Assignment(caller, pos, EnumBlockAccessFlags.BuildOrBreak) == current.Id, "Physical Coffer assignment changed.");
        Coffers.Invalidate(caller, current.Id, current);
        return FactionOperationResult.Success($"Invalidated Coffer {current.Id}. Funds remain in the ledger.");
    }

    internal void Disconnect(IServerPlayer player) => quotes.Remove(player.PlayerUID);
}
