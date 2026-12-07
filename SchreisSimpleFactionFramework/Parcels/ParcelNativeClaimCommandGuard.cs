using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

// Guard native UI entry points, without changing ordinary native claim administration.
public sealed class ParcelNativeClaimCommandGuard : IDisposable
{
    private readonly ICoreServerAPI api;
    private bool disposed;
    private readonly NativeCommandPreconditions preconditions = new();
    private object controller = null!;
    private FieldInfo temporaryClaims = null!;
    public ParcelNativeClaimCommandGuard(ICoreServerAPI api) { this.api = api; }
    private static IChatCommand Child(IChatCommand parent, string name) => parent.Subcommands.FirstOrDefault(c => c.Name == name)
        ?? throw new InvalidOperationException("Missing native claim command: " + name);
    public void Register()
    {
        var land = api.ChatCommands.FirstOrDefault(c => c.Key == "land").Value
            ?? throw new InvalidOperationException("Native /land command is unavailable.");
        var here = Child(land, "adminfreehere");
        var free = Child(land, "free");
        var bulk = Child(land, "adminfree");
        var claim = Child(land, "claim");
        var load = Child(claim, "load");
        var nativeHandler = here.GetType().GetField("handler", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(here) as Delegate;
        controller = nativeHandler?.Target ?? throw new InvalidOperationException("Cannot inspect native claim command context; guards were not installed.");
        temporaryClaims = controller.GetType().GetField("TempClaims", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Cannot inspect native temporary claims; guards were not installed.");
        var changes = claim.Subcommands.Where(c => c.Name != "load" && c.Name != "new" && c.Name != "cancel").ToArray();
        preconditions.Add(here, args => Check(() =>
        {
            var pos = args.Caller.Pos;
            var target = api.World.Claims.All.FirstOrDefault(c => c.PositionInside(pos));
            return target != null && ParcelNativeProtection.IsManaged(target);
        }));
        preconditions.Add(free, CheckIndexed);
        preconditions.Add(load, CheckIndexed);
        preconditions.Add(bulk, args => Check(() => api.World.Claims.All.Any(c => ParcelNativeProtection.IsManaged(c) && !string.IsNullOrEmpty(c.OwnedByPlayerUid))));
        foreach (var command in changes)
        {
            bool saving = command.Name == "save";
            preconditions.Add(command, args => Check(() =>
            {
                if (saving && args.RawArgs.Clone().PopAll().Contains(ParcelNativeProtection.MarkerPrefix, StringComparison.Ordinal)) return true;
                if (args.Caller.Player == null || temporaryClaims.GetValue(controller) is not IDictionary entries || !entries.Contains(args.Caller.Player)) return false;
                var progress = entries[args.Caller.Player]!;
                var current = progress.GetType().GetField("Claim")?.GetValue(progress) as LandClaim;
                var original = progress.GetType().GetField("OriginalClaim")?.GetValue(progress) as LandClaim;
                if ((current != null && ParcelNativeProtection.IsManaged(current)) || (original != null && ParcelNativeProtection.IsManaged(original))) return true;
                return saving && current != null && api.World.Claims.All.Where(ParcelNativeProtection.IsManaged)
                    .Any(managed => managed.Areas.Any(a => current.Areas.Any(a.Intersects)));
            }));
        }
    }
    private TextCommandResult CheckIndexed(TextCommandCallingArgs args) => Check(() =>
    {
        if (args.Caller.Player == null || !int.TryParse(args.RawArgs.Clone().PopWord(), out int index)) return false;
        var own = api.World.Claims.All.Where(c => c.OwnedByPlayerUid == args.Caller.Player.PlayerUID).ToArray();
        return index >= 0 && index < own.Length && ParcelNativeProtection.IsManaged(own[index]);
    });
    private TextCommandResult Check(Func<bool> blocked)
    {
        if (disposed) return TextCommandResult.Success();
        try { return blocked() ? TextCommandResult.Error("This native claim is managed by FactionFramework. Use parcel commands; direct native changes are blocked.") : TextCommandResult.Success(); }
        catch (Exception ex) { return TextCommandResult.Error("Native parcel guard could not verify this operation: " + ex.Message); }
    }
    public void Dispose()
    {
        disposed = true;
        preconditions.Dispose();
    }
}
