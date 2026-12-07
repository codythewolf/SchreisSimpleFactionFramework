using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed class CofferRequest
{
    public string Session { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Action { get; set; } = "";
    public int Slot { get; set; }
    public int Page { get; set; }
    public int Button { get; set; }
    public bool Shift { get; set; }
    public int Wheel { get; set; }
}
public sealed class CofferViewSlot
{
    public string GroupId { get; set; } = "";
    public string Template { get; set; } = "";
    public int Quantity { get; set; }
}
public sealed class CofferView
{
    public string Session { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Title { get; set; } = "Coffer";
    public string Summary { get; set; } = "";
    public int Page { get; set; }
    public int Pages { get; set; }
    public bool Close { get; set; }
    public List<CofferViewSlot> Slots { get; set; } = new();
}
public sealed partial class EconomyService
{
    public const string CofferAttribute = "factionframeworkCofferId";
    public const string CofferCode = "schreissimplefactionframework:coffer";
    public const int CofferSlots = 54;
    public const int CofferSlotMaximum = int.MaxValue;
    private sealed class CofferSession
    {
        public string PlayerUid = "", CofferId = "", Token = Guid.NewGuid().ToString("N"), Fingerprint = "";
        public BlockPos Pos = null!;
        public CofferView View = new();
    }
    private sealed record CofferPreview(string Token, string LinkId, string Basis, DateTimeOffset Expires);
    private readonly PreviewStore<CofferPreview> cofferPreviews = new(q => q.Expires, q => q.Token);
    private readonly Dictionary<string, CofferSession> cofferSessions = new();
    private long cofferTick;
    private bool refreshingCoffers;
    internal static bool At(EconomyCoffer c, BlockPos pos) => c.X == pos.X && c.Y == pos.Y && c.Z == pos.Z && c.Dimension == pos.dimension;
    private static string LinkBasis(EconomyCoffer link) => JsonSerializer.Serialize(link);
    internal EconomyCoffer Link(string id) => Read().CofferSnapshot(id);
    private static Caller PlayerCaller(IPlayer player) => new() { Player = player, Type = EnumCallerType.Player };
    internal void LocalAccess(IPlayer player, BlockPos pos, EnumBlockAccessFlags access)
    {
        // 1.22.7 exposes the BlockPos range helper as a non-public default interface method.
        // Use that native check rather than inventing a different interaction distance; fail closed if it changes.
        CofferLocalAccess.Require(api.World, player, pos, access);
    }
    internal void CanPlace(IPlayer player, string id, BlockPos pos)
    {
        Ready(); LocalAccess(player, pos, EnumBlockAccessFlags.BuildOrBreak);
        if (string.IsNullOrEmpty(id)) return;
        var link = Link(id); Resolve(PlayerCaller(player), link.LedgerId, EconomyRight.ManageCoffers, false);
        if (link.X.HasValue) throw new InvalidOperationException("This assigned Coffer already has an active location; invalidate a lost assignment before replacing it.");
    }
    internal void Place(IPlayer player, string id, BlockPos pos)
    {
        if (string.IsNullOrEmpty(id)) return; CanPlace(player, id, pos);
        var next = Data(); var link = next.Coffers.Single(c => c.Id == id); link.X = pos.X; link.Y = pos.Y; link.Z = pos.Z; link.Dimension = pos.dimension;
        Require(Commit(next, "coffer-placed", player.PlayerUID, new[] { link.LedgerId }, id));
    }
    internal void Unplaced(string id, BlockPos pos)
    {
        CloseAt(pos);
        if (string.IsNullOrEmpty(id)) return;
        var next = Data(); var link = next.Coffers.FirstOrDefault(c => c.Id == id && !c.Invalidated && At(c, pos)); if (link == null) return;
        link.X = link.Y = link.Z = null; Require(Commit(next, "coffer-unplaced", "server", new[] { link.LedgerId }, id));
    }
    internal void CanBreak(IPlayer player, string id, BlockPos pos)
    {
        Ready(); LocalAccess(player, pos, EnumBlockAccessFlags.BuildOrBreak);
        if (string.IsNullOrEmpty(id)) return;
        var link = Data().Coffers.SingleOrDefault(c => c.Id == id && !c.Invalidated);
        if (link == null) return; // Invalidated physical blocks are unassigned material, never access to funds.
        Resolve(PlayerCaller(player), link.LedgerId, EconomyRight.ManageCoffers, false);
        if (!At(link, pos)) throw new InvalidOperationException("Coffer location does not match its assignment.");
    }
    internal bool RecoverableAssignment(string id, BlockPos pos) => Data().Coffers.Any(c => c.Id == id && !c.Invalidated && At(c, pos));
    public FactionOperationResult AcquireCoffer(Caller caller)
    {
        return Attempt(() =>
        {
            Ready(); var player = caller.Player ?? throw new InvalidOperationException("Coffer acquisition requires a player inventory.");
            var plan = PrepareCofferAcquisition(api.World, player, config, (inventory, fee) => currency.Prepare(inventory, player, fee));
            Require(transactions.ExecuteInventory(Data(), "coffer-acquired", Actor(caller), [],
                "Unassigned block; consumed server acquisition requirements.", player, plan, "coffer-acquisition", config.CofferCost));
        });
    }
    internal static CurrencyInventoryPlan PrepareCofferAcquisition(IWorldAccessor world, IPlayer player, EconomyConfig config,
        Action<CurrencyInventoryPlan, CurrencyCost> payment)
    {
        var block = world.GetBlock(new AssetLocation(CofferCode)) ?? throw new InvalidOperationException("Coffer block asset is unavailable.");
        var plan = new CurrencyInventoryPlan(world);
        plan.Include(player);
        foreach (var requirement in config.CofferRequirements)
        {
            bool Matches(ItemStack stack) => stack.Item?.Code.ToString() == requirement.ItemCode;
            if (requirement.Consume) plan.Deduct(player, Matches, requirement.Quantity);
            else plan.Reserve(player, Matches, requirement.Quantity);
        }
        if (config.CofferCost != null) payment(plan, config.CofferCost);
        plan.Insert(player, new ItemStack(block, 1), 1);
        return plan;
    }
    public FactionOperationResult BindCoffer(Caller caller, string reference, string tag, BlockPos pos)
    {
        return Attempt(() =>
        {
            var player = caller.Player ?? throw new InvalidOperationException("Binding requires a player."); LocalAccess(player, pos, EnumBlockAccessFlags.BuildOrBreak);
            var block = api.World.BlockAccessor.GetBlockEntity(pos) as BlockEntityEconomyCoffer ?? throw new InvalidOperationException("Look at a placed Coffer.");
            if (!string.IsNullOrEmpty(block.CofferId)) throw new InvalidOperationException("Unbind this Coffer before assigning it again.");
            currency.Resolve(tag); var l = Resolve(caller, reference, EconomyRight.ManageCoffers, false);
            if (l.Dissolution != null) throw new InvalidOperationException("Ledger is reserved for dissolution.");
            var next = Data(); if (next.Coffers.Any(c => c.LedgerId == l.Id && c.Currency == tag && !c.Invalidated)) throw new InvalidOperationException("An assigned Coffer already reserves this ledger/currency, including carried Coffers. Invalidate a lost assignment first.");
            var link = new EconomyCoffer { LedgerId = l.Id, Currency = tag, X = pos.X, Y = pos.Y, Z = pos.Z, Dimension = pos.dimension }; next.Coffers.Add(link);
            block.SetAssignment(link.Id);
            var saved = Commit(next, "coffer-bound", Actor(caller), new[] { l.Id }, LinkBasis(link));
            if (!saved.Succeeded && !saved.RequiresRecovery) block.SetAssignment(""); Require(saved);
        });
    }
    internal EconomyCoffer ManagedLink(Caller caller, string reference, string tag)
    {
        var l = Resolve(caller, reference, EconomyRight.ManageCoffers, false);
        if (l.Dissolution != null) throw new InvalidOperationException("Ledger is reserved for dissolution.");
        return Data().Coffers.SingleOrDefault(c => c.LedgerId == l.Id && c.Currency == tag && !c.Invalidated) ?? throw new InvalidOperationException("No current Coffer reservation.");
    }
    internal FactionOperationResult PreviewInvalidation(Caller caller, EconomyCoffer link)
    {
        string token = PreviewConfirmation.NewToken(); cofferPreviews[Actor(caller)] = new(token, link.Id, LinkBasis(link), DateTimeOffset.UtcNow.AddSeconds(60));
        return FactionOperationResult.Success($"Invalidate Coffer {link.Id} | Ledger: {link.LedgerId} | Currency: {link.Currency}. Funds remain in the ledger. Old assigned items will no longer activate."
            + PreviewConfirmation.Prompt("/coffer confirm ", token));
    }
    internal FactionOperationResult ConfirmInvalidation(Caller caller, string token)
    {
        return Attempt(() =>
        {
            if (!cofferPreviews.TryMatchShort(Actor(caller), token, Actor(caller), DateTimeOffset.UtcNow, out var quote)) throw new InvalidOperationException("Coffer confirmation missing or expired.");
            cofferPreviews.Remove(Actor(caller)); var link = Link(quote.LinkId); ManagedLink(caller, link.LedgerId, link.Currency);
            if (LinkBasis(link) != quote.Basis) throw new InvalidOperationException("Coffer state changed; request a fresh preview.");
            var next = Data(); var invalid = next.Coffers.Single(c => c.Id == link.Id); invalid.Invalidated = true; invalid.X = invalid.Y = invalid.Z = null;
            Require(Commit(next, "coffer-invalidated", Actor(caller), new[] { link.LedgerId }, link.Id));
            if (link.X.HasValue)
            {
                var pos = new BlockPos(link.X.Value, link.Y!.Value, link.Z!.Value, link.Dimension); CloseAt(pos);
                if (api.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityEconomyCoffer be && be.CofferId == link.Id) be.SetAssignment("");
            }
        });
    }
    internal void StartCoffers()
    {
        cofferTick = api.Event.RegisterGameTickListener(_ => RefreshCoffers(), 250);
        Changed += RefreshCoffers;
    }

    private (EconomyCoffer Link, EconomyLedgerRead Ledger) SessionAccess(IPlayer player, BlockPos pos, string id, EconomyReadState? read = null)
    {
        read ??= Read(); Ready(read); LocalAccess(player, pos, EnumBlockAccessFlags.Use);
        var be = api.World.BlockAccessor.GetBlockEntity(pos) as BlockEntityEconomyCoffer;
        var link = read.CofferSnapshot(id);
        if (be?.CofferId != id || !At(link, pos)) throw new InvalidOperationException("Coffer assignment/location mismatch.");
        var ledger = read.Ledger(link.LedgerId) ?? throw new InvalidOperationException("Coffer ledger is missing.");
        Authorize(PlayerCaller(player), ledger.OwnerKind, ledger.OwnerId, EconomyRight.View, read);
        if (ledger.Closed) throw new InvalidOperationException("This ledger is closed. Administrators can inspect its retained history.");
        Ready(read); // Native access callbacks must not leave us inspecting an obsolete published state.
        return (link, ledger);
    }
    internal void OpenCoffer(IPlayer player, BlockPos pos, string id)
    {
        var read = Read(); SessionAccess(player, pos, id, read);
        var occupied = cofferSessions.Values.FirstOrDefault(s => s.CofferId == id);
        if (occupied != null && occupied.PlayerUid != player.PlayerUID) throw new InvalidOperationException("This Coffer is being used by another player.");
        foreach (var old in cofferSessions.Values.Where(s => s.PlayerUid == player.PlayerUID).ToArray()) Close(old);
        var session = new CofferSession { PlayerUid = player.PlayerUID, CofferId = id, Pos = pos.Copy() };
        cofferSessions[player.PlayerUID] = session;
        try
        {
            SendView(session, player, 0, true, read);
            BlockEntityEconomyCoffer.SetLidOpen(api.World, pos, true);
        }
        catch { Close(session); throw; }
    }
    private string CofferFingerprint(EconomyReadState read, EconomyCoffer link, EconomyLedgerRead ledger)
        => JsonSerializer.Serialize(new { Holdings = read.Currency(ledger.Id, link.Currency)?.Fingerprint, ledger.Frozen, Catalogue = currency.Fingerprint });
    private void SendView(CofferSession s, IPlayer player, int page, bool force, EconomyReadState? read = null)
    {
        read ??= Read();
        var access = SessionAccess(player, s.Pos, s.CofferId, read); var h = read.Currency(access.Ledger.Id, access.Link.Currency);
        string fingerprint = CofferFingerprint(read, access.Link, access.Ledger);
        if (!force && s.Fingerprint == fingerprint) return;
        long stackCount = h?.Coins.Sum(g => 1 + (g.Quantity - 1) / CofferSlotMaximum) ?? 0;
        int pages = checked((int)Math.Max(1, (stackCount + CofferSlots - 1) / CofferSlots)); page = Math.Clamp(page, 0, pages - 1);
        var view = new CofferView { Session = s.Token, Revision = Guid.NewGuid().ToString("N"), Page = page, Pages = pages, Title = access.Link.Currency + " Coffer", Summary = currency.FormatAmount(access.Link.Currency, h?.Value ?? 0) + (access.Ledger.Frozen ? " | Frozen" : "") };
        long skip = (long)page * CofferSlots;
        foreach (var g in h?.Coins.AsEnumerable() ?? Enumerable.Empty<EconomyCoinRead>())
        {
            long chunks = 1 + (g.Quantity - 1) / CofferSlotMaximum;
            if (skip >= chunks) { skip -= chunks; continue; }
            long remaining = g.Quantity - skip * CofferSlotMaximum; skip = 0;
            while (remaining > 0 && view.Slots.Count < CofferSlots) { int n = (int)Math.Min(remaining, CofferSlotMaximum); view.Slots.Add(new() { GroupId = g.Id, Template = g.Template, Quantity = n }); remaining -= n; }
            if (view.Slots.Count == CofferSlots) break;
        }
        s.View = view; s.Fingerprint = fingerprint; Send(player, s.Pos, view);
    }
    private void Send(IPlayer player, BlockPos pos, CofferView view)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(view);
        if (bytes.Length > 2 * 1024 * 1024) throw new InvalidOperationException("Coffer page exceeds the 2 MiB synchronization safeguard; use ledger commands for these large coin attributes.");
        if (player is IServerPlayer server) api.Network.SendBlockEntityPacket(server, pos, BlockEntityEconomyCoffer.ViewPacket, bytes);
    }
    private void Close(CofferSession s)
    {
        cofferSessions.Remove(s.PlayerUid);
        BlockEntityEconomyCoffer.SetLidOpen(api.World, s.Pos, false);
        var p = api.World.AllOnlinePlayers.FirstOrDefault(p => p.PlayerUID == s.PlayerUid);
        if (p != null) try { Send(p, s.Pos, new() { Session = s.Token, Close = true }); } catch { /* A disconnect must still release the server session. */ }
    }
    internal void CloseAt(BlockPos pos) { foreach (var s in cofferSessions.Values.Where(s => s.Pos.Equals(pos)).ToArray()) Close(s); }
    private void RefreshCoffers()
    {
        if (refreshingCoffers || cofferSessions.Count == 0) return;
        refreshingCoffers = true;
        try
        {
            EconomyReadState read;
            try { read = Read(); }
            catch { foreach (var s in cofferSessions.Values.ToArray()) Close(s); return; }
            foreach (var s in cofferSessions.Values.ToArray())
                try
                {
                    if (!factions.IsCurrentEconomyRead(read)) read = Read();
                    var player = api.Server.Players.FirstOrDefault(p => p.PlayerUID == s.PlayerUid && p.ConnectionState == EnumClientState.Playing) ?? throw new InvalidOperationException();
                    SendView(s, player, s.View.Page, false, read);
                }
                catch { Close(s); }
        }
        finally { refreshingCoffers = false; }
    }
    internal void CofferAction(IPlayer player, BlockPos pos, CofferRequest request)
    {
        if (!cofferSessions.TryGetValue(player.PlayerUID, out var s) || !s.Pos.Equals(pos) || request.Session != s.Token) throw new InvalidOperationException("No authorized Coffer session.");
        if (request.Action == "close") { Close(s); return; }
        var read = Read(); var access = SessionAccess(player, pos, s.CofferId, read);
        if (request.Revision != s.View.Revision || s.Fingerprint != CofferFingerprint(read, access.Link, access.Ledger))
        { SendView(s, player, s.View.Page, true, read); throw new InvalidOperationException("Coffer holdings changed; use the refreshed view."); }
        if (request.Action == "page") { SendView(s, player, request.Page, true); return; }
        if (request.Action != "click" || request.Slot < 0 || request.Slot >= CofferSlots || (request.Button != (int)EnumMouseButton.Left && request.Button != (int)EnumMouseButton.Right && request.Button != (int)EnumMouseButton.Wheel)) throw new InvalidOperationException("Invalid Coffer action.");
        TransferCoffer(player, s, request); SendView(s, player, s.View.Page, true);
    }
    private void TransferCoffer(IPlayer player, CofferSession s, CofferRequest request)
    {
        var link = Link(s.CofferId); var caller = PlayerCaller(player); var mouse = player.InventoryManager.MouseItemSlot;
        var plan = new CurrencyInventoryPlan(api.World); plan.Include(player);
        bool deposit = !request.Shift && !mouse.Empty && (request.Button != (int)EnumMouseButton.Wheel || request.Wheel > 0);
        var l = Resolve(caller, link.LedgerId, deposit ? EconomyRight.Deposit : EconomyRight.Withdraw); var next = Data(); var target = next.Ledgers.Single(x => x.Id == l.Id); var h = Holdings(target, link.Currency);
        if (deposit)
        {
            var entry = currency.Resolve(link.Currency).Items.SingleOrDefault(e => CurrencyService.Matches(e, mouse.Itemstack!)) ?? throw new InvalidOperationException("Only this Coffer's enabled currency items may be deposited.");
            int quantity = request.Button == (int)EnumMouseButton.Right || request.Button == (int)EnumMouseButton.Wheel ? 1 : mouse.StackSize;
            plan.IncludeSlot(player, mouse); Add(target, link.Currency, entry, mouse.Itemstack!, quantity); plan.DeductSlot(player, mouse, quantity);
        }
        else
        {
            if (request.Slot >= s.View.Slots.Count) return;
            string groupId = s.View.Slots[request.Slot].GroupId; var group = h.Coins.Single(g => g.Id == groupId); var item = Template(group);
            long visibleQuantity = Math.Min(group.Quantity, s.View.Slots[request.Slot].Quantity);
            long quantity;
            if (request.Shift) { quantity = Math.Min(visibleQuantity, plan.InsertCapacity(player, item)); if (quantity < 1) throw new InvalidOperationException("Make room in your carried inventory."); plan.Insert(player, item, quantity); }
            else
            {
                int room = Math.Min(item.Collectible.MaxStackSize, mouse.MaxSlotStackSize) - mouse.StackSize;
                quantity = Math.Min(Math.Min(visibleQuantity, room), request.Button == (int)EnumMouseButton.Right ? (visibleQuantity + 1L) / 2 : request.Button == (int)EnumMouseButton.Wheel ? 1 : room);
                if (quantity < 1) throw new InvalidOperationException("Cursor has no space for these coins."); plan.InsertSlot(player, mouse, item, quantity);
            }
            group.Quantity -= quantity; h.Coins.RemoveAll(g => g.Quantity == 0);
        }
        Require(transactions.ExecuteInventory(next, deposit ? "coffer-deposit" : "coffer-withdraw",
            player.PlayerUID, [l.Id], s.CofferId, player, plan, l.Id));
    }
}
