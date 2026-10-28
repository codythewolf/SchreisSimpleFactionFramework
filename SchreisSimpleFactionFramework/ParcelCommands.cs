using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelCommands : IDisposable
{
    private sealed class TemporarySubplot
    {
        public string Id = Guid.NewGuid().ToString("N");
        public BlockPos Start = null!;
        public BlockPos? End;
        public ParcelSubplot Bounds()
        {
            if (End == null) throw new InvalidOperationException("Set the end corner with /parcel addsubplot end first.");
            if (Start.dimension != End.dimension) throw new InvalidOperationException("Both corners must be in the same dimension.");
            var bounds = ParcelSubplot.Between(Start.X, Start.Z, End.X, End.Z);
            bounds.Id = Id; return bounds;
        }
    }
    private sealed class Workspace
    {
        public string ParcelId = "";
        public TemporarySubplot? Temporary;
    }
    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly ParcelAdministratorTransferService? ownership;
    private readonly ParcelPurchaseService? purchases;
    private readonly ParcelSaleService? sales;
    private readonly ParcelDocumentService? documents;
    private readonly ParcelProtectionRepairService repairs;
    private readonly Dictionary<string, Workspace> workspaces = new();
    public ParcelCommands(ICoreServerAPI api, ParcelService parcels, ParcelAdministratorTransferService? ownership = null, ParcelPurchaseService? purchases = null, ParcelSaleService? sales = null, ParcelDocumentService? documents = null) { this.api = api; this.parcels = parcels; this.ownership = ownership; this.purchases = purchases; this.sales = sales; this.documents = documents; repairs = new(api, parcels); }
    private string Reference(Caller caller, string value) => parcels.ResolveReference(caller, value);
    public void Register()
    {
        var root = api.ChatCommands.Create("parcel").WithDescription("Parcel records, native protection and subplot creation.").RequiresPrivilege(Privilege.chat);
        Add("list", "List registered parcels and drafts.", false);
        Add("info", "Inspect a parcel by name or stable ID.", false, "parcel");
        Add("changes", "Inspect parcel boundary changes.", false, "parcel");
        Add("history", "Inspect parcel registration and ownership changes.", false, "parcel");
        Add("here", "Inspect the parcel at your feet.", false);
        Add("sync", "Verify native parcel protection and migrate unlinked parcel records.", true);
        Add("repairhistory", "Inspect the latest 20 protection repair audit entries; accepts a released parcel's stable ID.", true, "parcel");
        root.BeginSubCommand("repair").WithDescription("Preview and confirm restoring a missing native claim without replacing existing claims.")
            .RequiresPrivilege(Privilege.controlserver).WithArgs(new FactionQuotedOptionsParser("parcel / confirm token"))
            .HandleWith(args =>
            {
                var result = repairs.Handle(args.Caller, (string[])args[0]);
                return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
            }).EndSubCommand();
        Add("select", "Select a parcel for adding subplots; clears your temporary subplot.", true, "parcel");
        root.BeginSubCommand("discard").WithDescription("Preview and confirm deleting an empty unowned draft.")
            .RequiresPrivilege(Privilege.controlserver).WithArgs(new FactionQuotedOptionsParser("draft / confirm token"))
            .HandleWith(args =>
            {
                var result = Discard(args.Caller, (string[])args[0]);
                return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
            }).EndSubCommand();
        root.BeginSubCommand("create").WithDescription("Create and select an unowned parcel; omit the name to generate one.")
            .RequiresPrivilege(Privilege.controlserver)
            .WithArgs(new FactionQuotedArgumentParser("name", mandatory: false))
            .HandleWith(args => Handle("create", args)).EndSubCommand();
        var add = root.BeginSubCommand("addsubplot").WithDescription("Prepare, inspect and confirm a subplot for your selected parcel.")
            .RequiresPrivilege(Privilege.controlserver);
        foreach (var entry in new[] {
            ("start", "Create a temporary subplot with a start corner at your feet."),
            ("end", "Set the end corner at your feet and validate the boundary."),
            ("info", "Review temporary subplot corners, area and current validity."),
            ("confirm", "Validate again and save the temporary subplot to the parcel."),
            ("cancel", "Discard your temporary subplot without changing the parcel.") })
        {
            string operation = "subplot-" + entry.Item1;
            add.BeginSubCommand(entry.Item1).WithDescription(entry.Item2).RequiresPrivilege(Privilege.controlserver)
                .HandleWith(args => Handle(operation, args)).EndSubCommand();
        }
        add.EndSubCommand();
        root.BeginSubCommand("owner").WithDescription("Preview an administrator ownership assignment, then confirm it.")
            .RequiresPrivilege(Privilege.controlserver).WithArgs(new FactionQuotedOptionsParser("parcel owner recipient / confirm token"))
            .HandleWith(args =>
            {
                var result = ownership?.Handle(args.Caller, (string[])args[0]) ?? FactionOperationResult.Error("Ownership service unavailable.");
                return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
            }).EndSubCommand();
        foreach (string operation in new[] { "policy", "rules" })
        {
            string action = operation;
            root.BeginSubCommand(action).WithDescription("Inspect or update parcel " + action + ".")
                .WithArgs(new FactionQuotedArgumentParser("parcel", last: false), new FactionQuotedOptionsParser("operation"))
                .HandleWith(args =>
                {
                    FactionOperationResult result;
                    try
                    {
                        string reference = Reference(args.Caller, (string)args[0]);
                        result = action == "policy" ? parcels.ParcelPolicyCommand(args.Caller, reference, (string[])args[1])
                            : parcels.ParcelRulesCommand(args.Caller, reference, (string[])args[1]);
                    }
                    catch (Exception ex) { result = FactionOperationResult.Error(ex.Message); }
                    return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
                }).EndSubCommand();
        }
        root.BeginSubCommand("rename").WithDescription("Rename a parcel with owner or delegated authority.")
            .WithArgs(new FactionQuotedArgumentParser("parcel", last: false), new FactionQuotedArgumentParser("name"))
            .HandleWith(args =>
            {
                FactionOperationResult result;
                try { result = parcels.RenameParcel(args.Caller, Reference(args.Caller, (string)args[0]), (string)args[1]); }
                catch (Exception ex) { result = FactionOperationResult.Error(ex.Message); }
                return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
            }).EndSubCommand();
        root.BeginSubCommand("offer").WithDescription("Inspect or configure an unowned parcel acquisition offer.")
            .WithArgs(new FactionQuotedArgumentParser("parcel", last: false), new FactionQuotedOptionsParser("offer operation"))
            .HandleWith(args =>
            {
                var result = purchases?.Offer(args.Caller, (string)args[0], (string[])args[1]) ?? FactionOperationResult.Error("Purchase service unavailable.");
                return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
            }).EndSubCommand();
        root.BeginSubCommand("buy").WithDescription("Preview and confirm a listed parcel purchase using inventory or an authorized ledger.")
            .WithArgs(new FactionQuotedOptionsParser("parcel [faction name] [inventory / ledger source] / confirm token"))
            .HandleWith(args =>
            {
                var values = (string[])args[0];
                var result = sales?.HandlesBuy(args.Caller, values) == true ? sales.Buy(args.Caller, values) : purchases?.Buy(args.Caller, values) ?? FactionOperationResult.Error("Purchase service unavailable.");
                return result.Succeeded ? TextCommandResult.Success(NativeChatText.Escape(result.Message)) : TextCommandResult.Error(NativeChatText.Escape(result.Message));
            }).EndSubCommand();
        api.Event.PlayerDisconnect += OnPlayerDisconnect;
        void Add(string operation, string description, bool admin, params string[] names)
        {
            var command = root.BeginSubCommand(operation).WithDescription(description);
            if (admin) command.RequiresPrivilege(Privilege.controlserver);
            if (names.Length > 0) command.WithArgs(names.Select((n, i) => (ICommandArgumentParser)new FactionQuotedArgumentParser(n, last: i == names.Length - 1)).ToArray());
            command.HandleWith(args => Handle(operation, args)); command.EndSubCommand();
        }
    }
    private void OnPlayerDisconnect(IServerPlayer player) { workspaces.Remove(player.PlayerUID); discards.Remove(player.PlayerUID); repairs.Forget(player.PlayerUID); ownership?.Forget(player.PlayerUID); purchases?.Forget(player.PlayerUID); }
    public void Dispose() { api.Event.PlayerDisconnect -= OnPlayerDisconnect; workspaces.Clear(); discards.Clear(); repairs.Clear(); }
    private Vec3i RelativePosition(int x, int z) => new BlockPos(x, 0, z, 0).ToLocalPosition(api);
    private string Coordinates(BlockPos position)
    {
        var relative = position.ToLocalPosition(api);
        return $"X {relative.X}, Z {relative.Z}";
    }
    private string Bounds(ParcelSubplot subplot)
    {
        var min = RelativePosition(subplot.MinX, subplot.MinZ);
        var max = RelativePosition(subplot.MaxX, subplot.MaxZ);
        return $"X {min.X}..{max.X}, Z {min.Z}..{max.Z}";
    }
    private string Geometry(IEnumerable<ParcelSubplot> plots) => string.Join("\n", plots.Select((s, i) =>
    {
        var start = RelativePosition(s.MinX, s.MinZ);
        var end = RelativePosition(s.MaxX, s.MaxZ);
        return $"{i + 1}. {s.Id}: Start: [X: {start.X}, Z: {start.Z}] End: [X: {end.X}, Z: {end.Z}] - {s.Area} sq. blocks";
    }));
    private static string Status(ParcelRecord parcel) => parcel.IsDraft ? "draft (no confirmed boundaries)" : "registered";
    private string Describe(ParcelRecord parcel) =>
        $"{parcel.Name} (ID={parcel.Id})\nStatus: {Status(parcel)} | Owner: {parcels.OwnerDescription(parcel)} | Dimension: {parcel.DimensionId}\n"
        + $"Area: {parcel.Area} square blocks | subplots: {parcel.Subplots.Count}\n"
        + $"Created: in-game day {parcel.CreatedGameTotalDays:0.###} | Registered by: {parcel.OwnershipHistory[0].ActorUid}\n"
        + $"Ownership history: {parcel.OwnershipHistory.Count} event(s) | Latest actor: {parcel.OwnershipHistory[^1].ActorUid} | In-game day: {parcel.OwnershipHistory[^1].GameTotalDays:0.###}\n"
        + (parcel.OwnerKind == "faction" ? $"Parcel policy: {parcel.LastAppliedPolicyId ?? "none"} | Copied rules: {parcel.PrivilegeRules.Count}\n" : "")
        + (parcel.PurchaseOffer == null ? "" : "Purchase: " + (parcel.PurchaseOffer.Enabled ? "offer enabled" : "offer disabled") + " | Inspect with /parcel offer <parcel> info\n")
        + "Coordinates:\n" + Geometry(parcel.Subplots) + $"\nNative protection: {parcels.ProtectionStatus(parcel.Id)}.";
    private TextCommandResult Handle(string operation, TextCommandCallingArgs args)
    {
        try
        {
            string Value() => Reference(args.Caller, (string)args[0]);
            IPlayer Player() => args.Caller.Player ?? throw new InvalidOperationException("This command requires a player.");
            Workspace Active()
            {
                if (!workspaces.TryGetValue(Player().PlayerUID, out var workspace))
                    throw new InvalidOperationException("Create a parcel with /parcel create or select one with /parcel select <nameOrId> first.");
                parcels.Find(workspace.ParcelId); // Fail closed if data or the selected parcel becomes unavailable.
                return workspace;
            }
            TemporarySubplot Temporary(Workspace workspace) => workspace.Temporary
                ?? throw new InvalidOperationException("No temporary subplot. Use /parcel addsubplot start first.");
            ParcelSubplot ValidateTemporary(Workspace workspace)
            {
                var bounds = Temporary(workspace).Bounds();
                parcels.ValidateSubplot(workspace.ParcelId, bounds); return bounds;
            }
            string message;
            switch (operation)
            {
                case "repairhistory":
                    var repairsHistory = parcels.ProtectionRepairHistory(args.Caller, (string)args[0]);
                    string auditText = repairsHistory.Count == 0 ? "No protection repairs recorded for this parcel."
                        : "Protection repair audit (latest 20):\n" + string.Join("\n", repairsHistory.TakeLast(20).Reverse().Select(e => $"{e.Id} | Parcel: {e.ParcelId} | Actor: {e.ActorUid} | UTC: {e.CompletedUtc} | In-game day: {e.GameTotalDays:0.###}"));
                    return TextCommandResult.Success(NativeChatText.Escape(auditText));
                case "sync":
                    var sync = parcels.ReconcileProtection();
                    return sync.Succeeded ? TextCommandResult.Success(sync.Message) : TextCommandResult.Error(sync.Message);
                case "list":
                    var records = parcels.Snapshot().Parcels;
                    message = records.Count == 0 ? "No parcels are registered." : "Parcels:\n" + string.Join("\n", records.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(p => $"{p.Name} ({p.Id}): {Status(p)}; {parcels.OwnerDescription(p)}; {p.Area} square blocks; {p.Subplots.Count} subplot(s).")); break;
                case "changes":
                    var changed = parcels.Find(Value());
                    message = $"Boundary history for '{changed.Name}' (ID={changed.Id}):\n" + (changed.BoundaryHistory.Count == 0 ? "No expansion or subplot-release events recorded." : string.Join("\n", changed.BoundaryHistory.Select(e =>
                        $"{e.Id}: {e.Operation} | In-game day {e.GameTotalDays:0.###} | Actor: {e.ActorUid} | Area: {e.AreaBefore} -> {e.AreaAfter} | Added IDs: {string.Join(",", e.AddedSubplotIds)} | Removed IDs: {string.Join(",", e.RemovedSubplotIds)} | Transaction: {e.TransactionId ?? "none"}")));
                    if (changed.SubdivisionHistory.Count > 0) message += "\nSubdivisions:\n" + string.Join("\n", changed.SubdivisionHistory.Select(e =>
                        $"{e.Id}: source={e.SourceParcelId} | created={e.CreatedParcelId} | In-game day {e.GameTotalDays:0.###} | Actor: {e.ActorUid} | Area: {e.AreaBefore} -> {e.RemainingArea} + {e.CreatedArea} | Moved IDs: {string.Join(",", e.MovedSubplotIds)}"));
                    if (changed.AssemblyHistory.Count > 0) message += "\nAssemblies:\n" + string.Join("\n", changed.AssemblyHistory.Select(e =>
                        $"{e.Id}: survivor={e.SurvivorParcelId} | In-game day {e.GameTotalDays:0.###} | Actor: {e.ActorUid} | Area: {e.AreaBefore} -> {e.AreaAfter} | Absorbed: {string.Join("; ", e.Absorbed.Select(a => a.ParcelId + " [" + a.Area + " square blocks; subplot IDs: " + string.Join(",", a.SubplotIds) + "]"))}"));
                    break;
                case "history":
                    var historical = parcels.Find(Value());
                    message = $"Ownership history for '{historical.Name}' (ID={historical.Id}):\n" + string.Join("\n", historical.OwnershipHistory.Select((h, i) =>
                        $"{i + 1}. In-game day {h.GameTotalDays:0.###} | Owner: {h.OwnerKind}{(h.OwnerId == null ? "" : " (ID=" + h.OwnerId + ")")} | Actor: {h.ActorUid}" + (h.Gift == null ? "" : $" | Gift: {h.Gift.OfferId} | Offered by: {h.Gift.GiverUid}"))); break;
                case "info":
                    var inspected = parcels.Find(Value()); message = Describe(inspected);
                    if (inspected.SaleOffer != null && sales != null) message += "\n" + sales.Describe(inspected);
                    break;
                case "here":
                    var position = Player().Entity.Pos.AsBlockPos;
                    var here = parcels.At(position.dimension, position.X, position.Z);
                    message = here == null ? "No registered parcel at this location." : Describe(here); break;
                case "create":
                    var createdResult = parcels.Create(args[0] as string, Player().Entity.Pos.AsBlockPos.dimension, Player().PlayerUID, out var created);
                    if (!createdResult.Succeeded) return TextCommandResult.Error(createdResult.Message);
                    workspaces[Player().PlayerUID] = new Workspace { ParcelId = created!.Id };
                    message = createdResult.Message; break;
                case "select":
                    var selected = parcels.Find(Value());
                    workspaces[Player().PlayerUID] = new Workspace { ParcelId = selected.Id };
                    message = $"Selected parcel '{selected.Name}' ({selected.Id}). Use /parcel addsubplot start to add boundaries."; break;
                case "subplot-start":
                    var workspace = Active(); var first = Player().Entity.Pos.AsBlockPos;
                    var parcel = parcels.Find(workspace.ParcelId);
                    if (first.dimension != parcel.DimensionId || first.X < 0 || first.Z < 0 || first.X >= api.WorldManager.MapSizeX || first.Z >= api.WorldManager.MapSizeZ)
                        throw new InvalidOperationException("Start corner must be inside the parcel's world dimension and map bounds.");
                    workspace.Temporary = new TemporarySubplot { Start = first.Copy() };
                    message = $"Temporary subplot {workspace.Temporary.Id} created for '{parcel.Name}'. Start: {Coordinates(first)} (relative to world spawn). Move to the end corner and run /parcel addsubplot end."; break;
                case "subplot-end":
                    var ending = Active();
                    Temporary(ending).End = Player().Entity.Pos.AsBlockPos.Copy();
                    var valid = ValidateTemporary(ending);
                    message = $"Subplot boundary is valid: {valid.Area} square blocks; {Bounds(valid)} (relative to world spawn). "
                        + "Review with /parcel addsubplot info or register it with /parcel addsubplot confirm."; break;
                case "subplot-info":
                    var inspecting = Active(); var temp = Temporary(inspecting);
                    var target = parcels.Find(inspecting.ParcelId);
                    message = $"Temporary subplot {temp.Id} for '{target.Name}' ({target.Id})\nCoordinates: relative to world spawn\nStart: {Coordinates(temp.Start)}, dimension {temp.Start.dimension}\n";
                    if (temp.End == null) message += "End: unset. Use /parcel addsubplot end.";
                    else
                    {
                        message += $"End: {Coordinates(temp.End)}, dimension {temp.End.dimension}\n";
                        try
                        {
                            var bounds = ValidateTemporary(inspecting);
                            message += $"Area: {bounds.Area} square blocks. Boundary is valid. Use /parcel addsubplot confirm.";
                        }
                        catch (Exception ex) { message += "Boundary is invalid: " + ex.Message + " Adjust it with /parcel addsubplot end or start again."; }
                    }
                    break;
                case "subplot-confirm":
                    var confirming = Active();
                    var result = parcels.AddSubplot(confirming.ParcelId, ValidateTemporary(confirming), Player().PlayerUID);
                    if (!result.Succeeded) return TextCommandResult.Error(result.Message);
                    confirming.Temporary = null; message = result.Message; break;
                case "subplot-cancel":
                    Active().Temporary = null; message = "Temporary subplot discarded. Confirmed parcel boundaries are unchanged."; break;
                default: throw new InvalidOperationException("Unknown parcel command.");
            }
            return TextCommandResult.Success(message);
        }
        catch (Exception ex) { return TextCommandResult.Error(ex.Message); }
    }
}
