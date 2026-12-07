using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Physical boundary only. Balances, reservations and native inventory receipts
// remain authoritative in the journal/provider, never in this UI projection.
internal interface IJournalCofferWorld
{
    string? Assignment(BlockPos pos);
    void Assign(BlockPos pos, string id);
    void Access(IPlayer player, BlockPos pos, EnumBlockAccessFlags access);
    void Send(IPlayer player, BlockPos pos, CofferView view);
}
internal sealed class JournalCofferWorld(ICoreServerAPI api) : IJournalCofferWorld
{
    public string? Assignment(BlockPos pos) => (api.World.BlockAccessor.GetBlockEntity(pos) as BlockEntityEconomyCoffer)?.CofferId;
    public void Assign(BlockPos pos, string id)
        => (api.World.BlockAccessor.GetBlockEntity(pos) as BlockEntityEconomyCoffer ?? throw new InvalidOperationException("Look at a placed Coffer.")).SetAssignment(id);
    public void Access(IPlayer player, BlockPos pos, EnumBlockAccessFlags access) => CofferLocalAccess.Require(api.World, player, pos, access);
    public void Send(IPlayer player, BlockPos pos, CofferView view)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(view);
        Require(bytes.Length <= 2 * 1024 * 1024, "Coffer page exceeds the 2 MiB synchronization safeguard; use ledger commands.");
        if (player is IServerPlayer server) api.Network.SendBlockEntityPacket(server, pos, BlockEntityEconomyCoffer.ViewPacket, bytes);
    }
}

internal sealed class JournalCofferBackend(ICoreServerAPI api, JournalCoordinator bank, JournalLedgerPolicy policy,
    JournalCurrencyPlanner planner, JournalInventoryAdapter inventory, IJournalCofferWorld world, Action<int> capacity, Action changed) : ICofferBackend, IDisposable
{
    private sealed class Session(IPlayer player, string id, BlockPos pos)
    {
        internal IPlayer Player = player;
        internal string Id = id, Token = Guid.NewGuid().ToString("N"), Fingerprint = "";
        internal BlockPos Pos = pos.Copy();
        internal CofferView View = new();
    }
    private readonly Dictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private bool busy, refreshing, disposed;
    private static Caller As(IPlayer player) => new() { Player = player, Type = EnumCallerType.Player };
    private static Caller Server() => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private static JournalCofferLocation Location(BlockPos pos) => new(pos.X, pos.Y, pos.Z, pos.dimension);
    private static BlockPos Position(JournalCofferLocation pos) => new(pos.X, pos.Y, pos.Z, pos.Dimension);
    private JournalCofferDefinition Link(JournalReadView read, string id)
        => read.Coffer(id) is { Invalidated: false } link ? link : throw new InvalidOperationException("Coffer assignment is missing or invalidated.");
    private LedgerDefinition Ledger(JournalReadView read, JournalCofferDefinition link)
    {
        var ledger = read.Ledger(link.Ledger) ?? throw new InvalidOperationException("Missing Coffer ledger.");
        Require(!ledger.Closed, "This ledger is closed."); return ledger;
    }
    internal void RequireCurrency(string tag) => planner.RequireCurrency(bank.Read(), tag);

    internal string Describe(Caller caller, BlockPos pos)
    {
        string id = Assignment(caller, pos, EnumBlockAccessFlags.Use);
        if (id.Length == 0) return "Unassigned Coffer.";
        var read = bank.Read();
        var link = Link(read, id);
        Require(link.Location == Location(pos), "Coffer assignment/location mismatch.");
        policy.RequireLedgerRight(caller, Ledger(read, link), EconomyRight.View);
        return $"Coffer {link.Id} | Ledger: {link.Ledger} | Currency: {link.Currency} | Placed: True";
    }

    internal string Assignment(Caller caller, BlockPos pos, EnumBlockAccessFlags access)
    {
        var player = caller.Player ?? throw new InvalidOperationException("Coffer interaction requires a player.");
        world.Access(player, pos, access);
        return world.Assignment(pos) ?? throw new InvalidOperationException("Look at a placed Coffer.");
    }

    internal JournalCofferDefinition Manage(Caller caller, string id)
    {
        var read = bank.Read();
        var link = Link(read, id);
        RequireManagement(caller, Ledger(read, link));
        return link;
    }

    private void RequireManagement(Caller caller, LedgerDefinition ledger)
    {
        policy.RequireLedgerRight(caller, ledger, EconomyRight.ManageCoffers);
        Require(ledger.DissolutionApproval == null, "Ledger is reserved for dissolution.");
    }
    internal void ValidateOpening()
    {
        foreach (var link in bank.Read().Coffers.Where(c => !c.Invalidated))
            planner.RequireKnownCurrency(bank.Read(), link.Currency);
    }
    internal void Authorize(Caller caller, JournalReadView read, JournalRequest request)
    {
        var change = JournalLedgerAdapter.Input<JournalCofferChange>(request); var after = change.After; JournalCofferValidation.Definition(after);
        var ledger = Ledger(read, after);
        if (request.Action == "coffer.unplace")
        {
            Require(caller.Type == EnumCallerType.Console && caller.HasPrivilege(Privilege.controlserver), "Unplacement requires a server callback.");
            Require(change.Before?.Location != null && after.Location == null && !after.Invalidated, "Invalid unplacement.");
        }
        else
        {
            RequireManagement(caller, ledger);
            if (request.Action is "coffer.bind" or "coffer.place")
            {
                var player = caller.Player ?? throw new InvalidOperationException("Placement requires a player.");
                Require(after.Location != null && !after.Invalidated, "Missing placement location."); var pos = Position(after.Location);
                world.Access(player, pos, EnumBlockAccessFlags.BuildOrBreak);
                Require(world.Assignment(pos) == (request.Action == "coffer.bind" ? "" : after.Id), "Physical Coffer assignment changed.");
                planner.RequireCurrency(read, after.Currency);
                Require(request.Action == "coffer.bind" ? change.Before == null : change.Before is { Location: null, Invalidated: false }, "Coffer is already assigned/placed.");
            }
            else Require(request.Action == "coffer.invalidate" && change.Before != null && after.Invalidated && after.Location == null, "Invalid Coffer administration action.");
        }
        Require(read.Coffer(after.Id) == change.Before, "Coffer assignment changed; retry with current state.");
        if (change.Before != null)
            Require(after.Id == change.Before.Id && after.Ledger == change.Before.Ledger && after.Currency == change.Before.Currency
                && after.Revision == checked(change.Before.Revision + 1) && !change.Before.Invalidated, "Invalid Coffer transition.");
        else Require(after.Revision == 0 && !after.Invalidated, "Invalid new Coffer reservation.");
    }
    private static TransactionTerms Terms(JournalReadView read, JournalCofferDefinition link)
    {
        var owner = read.Ledger(link.Ledger)!.Owner;
        return JournalLedgerAdapter.Terms(JournalTransactionKind.LedgerAdministration, link.Id, owner, owner) with { Origin = new("coffer", link.Id) };
    }
    internal void ValidateCommit(JournalReadView read, JournalCommit commit)
    {
        var change = JournalLedgerAdapter.Input<JournalCofferChange>(commit.Request);
        Require(commit.Events.Length == 2 && commit.Events[0].Payload is TransactionOpened open
            && JournalPersistence.Hash(open.Terms) == JournalPersistence.Hash(Terms(read, change.After))
            && commit.Events[1].Payload is CofferChanged payload && payload.Change == change, "Coffer event differs from authorized request.");
    }
    private void Save(Caller caller, string id, string action, JournalCofferChange change)
    {
        long before = bank.Read().Sequence;
        try
        {
            policy.Run(caller, () => {
                capacity(1); return bank.Submit(new(id, id, EconomyService.Actor(caller), action, JournalLedgerAdapter.Json(change)), 0,
                    [new TransactionOpened(Terms(bank.Read(), change.After)), new CofferChanged(change)], DateTimeOffset.UtcNow);
            });
        }
        finally { if (bank.Read().Sequence != before) changed(); }
    }
    internal string Bind(Caller caller, string ledger, string tag, BlockPos pos)
    {
        var id = Guid.NewGuid().ToString("N"); var link = new JournalCofferDefinition(id, ledger, tag, 0, false, Location(pos));
        Save(caller, Guid.NewGuid().ToString("N"), "coffer.bind", new(null, link));
        // Publish authority first. A failed block update leaves a reserved,
        // unusable assignment for explicit invalidation; it never changes funds.
        world.Assign(pos, id); return id;
    }
    internal void Invalidate(Caller caller, string id, JournalCofferDefinition? expected = null)
    {
        var old = Link(bank.Read(), id);
        Require(expected == null || old == expected, "Coffer state changed; request a fresh preview.");
        Save(caller, Guid.NewGuid().ToString("N"), "coffer.invalidate", new(old, old with { Revision = checked(old.Revision + 1), Invalidated = true, Location = null }));
        if (old.Location != null)
        {
            var pos = Position(old.Location); CloseAt(pos);
            if (world.Assignment(pos) == id) world.Assign(pos, "");
        }
    }
    public void CanPlace(IPlayer player, string id, BlockPos pos)
    {
        world.Access(player, pos, EnumBlockAccessFlags.BuildOrBreak); if (string.IsNullOrEmpty(id)) return;
        var read = bank.Read(); var link = Link(read, id); policy.RequireLedgerRight(As(player), Ledger(read, link), EconomyRight.ManageCoffers);
        Require(link.Location == null, "This Coffer assignment already has an active location.");
    }
    public void Place(IPlayer player, string id, BlockPos pos)
    {
        if (string.IsNullOrEmpty(id)) return; CanPlace(player, id, pos); var old = Link(bank.Read(), id);
        Save(As(player), Guid.NewGuid().ToString("N"), "coffer.place", new(old, old with { Revision = checked(old.Revision + 1), Location = Location(pos) }));
    }
    public void CanBreak(IPlayer player, string id, BlockPos pos)
    {
        world.Access(player, pos, EnumBlockAccessFlags.BuildOrBreak);
        if (string.IsNullOrEmpty(id) || bank.Read().Coffer(id) is not { Invalidated: false } link) return;
        policy.RequireLedgerRight(As(player), Ledger(bank.Read(), link), EconomyRight.ManageCoffers);
        Require(link.Location == Location(pos), "Coffer location does not match its assignment.");
    }
    public bool RecoverableAssignment(string id, BlockPos pos) => bank.Read().Coffer(id) is { Invalidated: false } link && link.Location == Location(pos);
    public void Unplaced(string id, BlockPos pos)
    {
        CloseAt(pos); if (!RecoverableAssignment(id, pos)) return; var old = Link(bank.Read(), id);
        Save(Server(), Guid.NewGuid().ToString("N"), "coffer.unplace", new(old, old with { Revision = checked(old.Revision + 1), Location = null }));
    }
    private (JournalCofferDefinition Link, LedgerDefinition Ledger) Access(IPlayer player, BlockPos pos, string id)
    {
        Require(!disposed && player is IServerPlayer { ConnectionState: EnumClientState.Playing }, "Coffer player is unavailable.");
        world.Access(player, pos, EnumBlockAccessFlags.Use);
        // Capture after native callbacks, which may themselves change authority.
        var read = bank.Read(); var link = Link(read, id);
        Require(link.Location == Location(pos) && world.Assignment(pos) == id, "Coffer assignment/location mismatch.");
        var ledger = Ledger(read, link); policy.RequireLedgerRight(As(player), ledger, EconomyRight.View); return (link, ledger);
    }
    public void OpenCoffer(IPlayer player, BlockPos pos, string id)
    {
        Access(player, pos, id);
        Require(!sessions.Values.Any(s => s.Id == id && s.Player.PlayerUID != player.PlayerUID), "This Coffer is being used by another player.");
        if (sessions.TryGetValue(player.PlayerUID, out var old)) Close(old);
        var session = new Session(player, id, pos); sessions.Add(player.PlayerUID, session);
        try
        {
            View(session, 0, true);
            BlockEntityEconomyCoffer.SetLidOpen(api.World, pos, true);
        }
        catch { Close(session); throw; }
    }
    private string Fingerprint(JournalCofferDefinition link, LedgerDefinition ledger)
        => JournalPersistence.Hash(new { link.Revision, Ledger = ledger.Revision, ledger.Frozen, ledger.Closed,
            Account = bank.Read().Account(ledger.Id, link.Currency)?.Revision ?? 0, bank.Read().CatalogueHash });
    private void View(Session session, int page, bool force)
    {
        var access = Access(session.Player, session.Pos, session.Id); var read = bank.Read();
        string fingerprint = Fingerprint(access.Link, access.Ledger);
        if (!force && session.Fingerprint == fingerprint) return;
        var account = read.Account(access.Ledger.Id, access.Link.Currency); var coins = account?.Coins.Values ?? Enumerable.Empty<CoinState>();
        long count = coins.Sum(c => checked(1 + (c.Quantity - 1) / EconomyService.CofferSlotMaximum));
        int pages = checked((int)Math.Max(1, (count + EconomyService.CofferSlots - 1) / EconomyService.CofferSlots)); page = Math.Clamp(page, 0, pages - 1);
        var view = new CofferView { Session = session.Token, Revision = Guid.NewGuid().ToString("N"), Title = access.Link.Currency + " Coffer",
            Page = page, Pages = pages, Summary = planner.FormatAmount(read, access.Link.Currency, read.Balance(access.Ledger.Id, access.Link.Currency)) + (access.Ledger.Frozen ? " | Frozen" : "") };
        long skip = (long)page * EconomyService.CofferSlots;
        foreach (var coin in coins)
        {
            long chunks = 1 + (coin.Quantity - 1) / EconomyService.CofferSlotMaximum;
            if (skip >= chunks) { skip -= chunks; continue; }
            long remaining = coin.Quantity - skip * EconomyService.CofferSlotMaximum; skip = 0;
            while (remaining > 0 && view.Slots.Count < EconomyService.CofferSlots)
            { int n = (int)Math.Min(remaining, EconomyService.CofferSlotMaximum); view.Slots.Add(new() { GroupId = coin.Id, Template = coin.Template, Quantity = n }); remaining -= n; }
            if (view.Slots.Count == EconomyService.CofferSlots) break;
        }
        session.Fingerprint = fingerprint; session.View = view; world.Send(session.Player, session.Pos, view);
    }
    internal void RequireTransfer(Caller caller, JournalInventoryOrder order)
    {
        var session = caller.Player == null ? null : sessions.GetValueOrDefault(caller.Player.PlayerUID);
        Require(session != null && session.Id == order.CofferId, "No live Coffer session authorizes this transfer.");
        var access = Access(caller.Player!, session!.Pos, session.Id);
        Require(access.Link.Ledger == order.Target && access.Link.Currency == order.Currency, "Coffer transfer targets a different account.");
    }
    public void CofferAction(IPlayer player, BlockPos pos, CofferRequest request)
    {
        var session = sessions.GetValueOrDefault(player.PlayerUID);
        Require(!busy && session != null && session.Pos.Equals(pos) && session.Token == request.Session, "No authorized Coffer session.");
        if (request.Action == "close") { Close(session!); return; }
        var access = Access(player, pos, session!.Id);
        if (request.Revision != session.View.Revision || session.Fingerprint != Fingerprint(access.Link, access.Ledger))
        { View(session, session.View.Page, true); throw new InvalidOperationException("Coffer holdings changed; use the refreshed view."); }
        if (request.Action == "page") { View(session, request.Page, true); return; }
        Require(request.Action == "click" && request.Slot is >= 0 and < EconomyService.CofferSlots
            && request.Button is (int)EnumMouseButton.Left or (int)EnumMouseButton.Right or (int)EnumMouseButton.Wheel, "Invalid Coffer action.");
        busy = true;
        try { Transfer(session, request, access.Link); }
        finally { busy = false; try { View(session, session.View.Page, true); } catch { Close(session); } }
    }
    private void Transfer(Session session, CofferRequest request, JournalCofferDefinition link)
    {
        var player = session.Player; var mouse = player.InventoryManager.MouseItemSlot; string id = Guid.NewGuid().ToString("N");
        bool deposit = !request.Shift && !mouse.Empty && (request.Button != (int)EnumMouseButton.Wheel || request.Wheel > 0);
        if (deposit)
        {
            long quantity = request.Button is (int)EnumMouseButton.Right or (int)EnumMouseButton.Wheel ? 1 : mouse.StackSize;
            Completed(inventory.CofferDeposit(As(player), id, link.Ledger, link.Currency, quantity, link.Id, DateTimeOffset.UtcNow)); return;
        }
        if (request.Slot >= session.View.Slots.Count) return;
        var visible = session.View.Slots[request.Slot];
        var coin = bank.Read().Account(link.Ledger, link.Currency)?.Coins.GetValueOrDefault(visible.GroupId) ?? throw new InvalidOperationException("Coin group changed.");
        var item = CurrencyInventoryPlan.Decode(coin.Template, api.World)!; long available = Math.Min(coin.Quantity, visible.Quantity), qty;
        if (request.Shift)
        { var plan = new CurrencyInventoryPlan(api.World); plan.Include(player); qty = Math.Min(available, plan.InsertCapacity(player, item)); }
        else
        {
            long room = Math.Min(item.Collectible.MaxStackSize, mouse.MaxSlotStackSize) - mouse.StackSize;
            qty = Math.Min(Math.Min(available, room), request.Button == (int)EnumMouseButton.Right ? (available + 1) / 2 : request.Button == (int)EnumMouseButton.Wheel ? 1 : room);
        }
        Require(qty > 0, "Make room for these coins.");
        Completed(inventory.CofferWithdraw(As(player), id, link.Ledger, link.Currency, coin.Id, qty, !request.Shift, link.Id, DateTimeOffset.UtcNow));
    }
    private static void Completed(JournalInventoryPaymentResult result)
    { Require(result.Status == JournalInventoryPaymentStatus.Completed, $"Coffer transfer {result.Id}: {result.Status}. {result.Detail}"); }
    private void Close(Session session)
    {
        sessions.Remove(session.Player.PlayerUID);
        BlockEntityEconomyCoffer.SetLidOpen(api.World, session.Pos, false);
        try { world.Send(session.Player, session.Pos, new() { Session = session.Token, Close = true }); } catch { /* Disconnect cannot retain a session lock. */ }
    }
    public void CloseAt(BlockPos pos) { foreach (var s in sessions.Values.Where(s => s.Pos.Equals(pos)).ToArray()) Close(s); }
    internal void Refresh()
    {
        if (busy || refreshing || disposed) return; refreshing = true;
        try { foreach (var s in sessions.Values.ToArray()) try { View(s, s.View.Page, false); } catch { Close(s); } }
        finally { refreshing = false; }
    }
    public void Dispose() { if (disposed) return; foreach (var s in sessions.Values.ToArray()) Close(s); disposed = true; }
}
