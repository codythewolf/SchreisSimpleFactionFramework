using System;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace FactionFramework;

internal interface ICofferBackend
{
    void CanPlace(IPlayer player, string id, BlockPos pos);
    void Place(IPlayer player, string id, BlockPos pos);
    void CanBreak(IPlayer player, string id, BlockPos pos);
    bool RecoverableAssignment(string id, BlockPos pos);
    void Unplaced(string id, BlockPos pos);
    void CloseAt(BlockPos pos);
    void OpenCoffer(IPlayer player, BlockPos pos, string id);
    void CofferAction(IPlayer player, BlockPos pos, CofferRequest request);
}
internal static class CofferBackends
{
    private static readonly ConditionalWeakTable<IWorldAccessor, ICofferBackend> Explicit = new();
    internal static void Attach(IWorldAccessor world, ICofferBackend backend)
    { if (Explicit.TryGetValue(world, out _)) throw new InvalidOperationException("A Coffer backend already owns this world."); Explicit.Add(world, backend); }
    internal static void Detach(IWorldAccessor world, ICofferBackend backend)
    { if (Explicit.TryGetValue(world, out var old) && ReferenceEquals(old, backend)) Explicit.Remove(world); }
    internal static ICofferBackend? Find(IWorldAccessor world) => Explicit.TryGetValue(world, out var backend) ? backend
        : world.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>()?.Economy is { } economy ? new Legacy(economy) : null;
    internal static ICofferBackend Require(IWorldAccessor world) => Find(world) ?? throw new InvalidOperationException("Economy unavailable.");
    private sealed class Legacy(EconomyService economy) : ICofferBackend
    {
        public void CanPlace(IPlayer p, string id, BlockPos pos) => economy.CanPlace(p, id, pos);
        public void Place(IPlayer p, string id, BlockPos pos) => economy.Place(p, id, pos);
        public void CanBreak(IPlayer p, string id, BlockPos pos) => economy.CanBreak(p, id, pos);
        public bool RecoverableAssignment(string id, BlockPos pos) => economy.RecoverableAssignment(id, pos);
        public void Unplaced(string id, BlockPos pos) => economy.Unplaced(id, pos);
        public void CloseAt(BlockPos pos) => economy.CloseAt(pos);
        public void OpenCoffer(IPlayer p, BlockPos pos, string id) => economy.OpenCoffer(p, pos, id);
        public void CofferAction(IPlayer p, BlockPos pos, CofferRequest request) => economy.CofferAction(p, pos, request);
    }
}
internal static class CofferLocalAccess
{
    internal static void Require(IWorldAccessor world, IPlayer player, BlockPos pos, EnumBlockAccessFlags access)
    {
        var range = typeof(IPlayer).GetMethod("IsInInteractionRangeOf", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            null, new[] { typeof(BlockPos), typeof(float) }, null);
        if (range == null || range.Invoke(player, new object[] { pos, 0f }) is not true) throw new InvalidOperationException("Coffer is outside interaction range or the native range check is unavailable.");
        if (!world.Claims.TryAccess(player, pos, access)) throw new InvalidOperationException("Local land protection denies this operation.");
    }
}
