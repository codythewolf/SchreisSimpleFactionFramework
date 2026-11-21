using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed partial class FactionService
    {
        private const int InspectionPageSize = 10;

        // Keep inspection visibility separate from selectors that authorize membership changes.
        internal FactionOperationResult SelectInspectionFaction(IPlayer player, string? requestedName,
            out FactionRecord? selected)
        {
            selected = null;
            if (!IsLoaded) return FactionOperationResult.Error("Faction world data is unavailable.");
            bool admin = player.HasPrivilege(Privilege.controlserver);
            var records = GetFactions();
            if (string.IsNullOrWhiteSpace(requestedName))
            {
                var defaults = records.Where(f => f.MemberUids.Contains(player.PlayerUID)).ToList();
                if (defaults.Count == 0 && admin) defaults = records;
                if (defaults.Count != 1)
                    return FactionOperationResult.Error(defaults.Count == 0
                        ? "You have no direct faction membership. Specify an accessible faction name."
                        : "Specify a faction name: " + string.Join(", ", defaults
                            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => f.Name)));
                selected = defaults[0];
            }
            else
            {
                selected = FindFoundingParent(requestedName);
                if (selected == null) return FactionOperationResult.Error("No such faction.");
            }
            if (!admin && !selected.MemberUids.Contains(player.PlayerUID)
                && !MembershipModel().Beneficiaries(selected.Id).ContainsKey(player.PlayerUID))
            {
                selected = null;
                return FactionOperationResult.Error("You may inspect only factions where you have direct or inherited membership.");
            }
            return FactionOperationResult.Success("Inspection authorized.");
        }

        internal static FactionOperationResult ParseInspectionRequest(string? request, string? pageText, out string? name, out int page)
        {
            name = string.IsNullOrWhiteSpace(request) ? null : request.Trim();
            page = 1;
            if (pageText != null && (!int.TryParse(pageText, NumberStyles.None,
                CultureInfo.InvariantCulture, out page) || page < 1))
                return FactionOperationResult.Error("Page must be a positive whole number.");
            return FactionOperationResult.Success("Inspection arguments accepted.");
        }

        private string InspectionPlayerName(string uid)
        {
            string? name = api.PlayerData.GetPlayerDataByUid(uid)?.LastKnownPlayername;
            return string.IsNullOrWhiteSpace(name) ? $"Unknown player (UID: {uid})" : name;
        }

        public FactionOperationResult ListMembers(IPlayer player, string? requestedName = null)
            => ListMembers(player, requestedName, 1);

        public FactionOperationResult ListMembers(IPlayer player, string? requestedName, int page)
        {
            var selection = SelectInspectionFaction(player, requestedName, out var faction);
            if (!selection.Succeeded || faction == null) return selection;
            if (!player.HasPrivilege(Privilege.controlserver) && !MembershipModel().Beneficiaries(faction.Id).ContainsKey(player.PlayerUID))
                return FactionOperationResult.Error("Full membership is required to inspect the roster; use /faction access for your own status.");
            var records = GetFactions().ToDictionary(f => f.Id, StringComparer.Ordinal);
            var model = MembershipModel();
            var effective = model.Effective(faction.Id);
            var beneficiaries = model.Beneficiaries(faction.Id);
            var lines = new List<string>();
            foreach (var member in effective.Values.OrderBy(m => m.PlayerUid == faction.LeaderUid ? 0 : 1)
                .ThenBy(m => InspectionPlayerName(m.PlayerUid), StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.PlayerUid, StringComparer.Ordinal))
            {
                var sources = member.SourceFactionIds.Where(id => id != faction.Id)
                    .Select(id => records[id].Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                string origin = member.IsDirect ? "direct" : "inherited";
                if (sources.Count != 0)
                    origin = (member.IsDirect ? "direct and inherited" : "inherited") + " through " + string.Join(", ", sources);
                string role = member.IsDirect ? FactionRanks.Rank(faction, member.PlayerUid).Name
                    : FactionRanks.Required(faction, FactionRankKind.Member).Name;
                bool eligible = beneficiaries.ContainsKey(member.PlayerUid);
                lines.Add($"{InspectionPlayerName(member.PlayerUid)} — {role}; {origin}; chat: {(eligible ? "yes" : "no")}");
            }
            return InspectionPage($"Effective members of '{faction.Name}' ({faction.MemberUids.Count} direct; {effective.Count} effective)",
                lines, page, "members", faction.Name);
        }

        public FactionOperationResult DescribeTree(IPlayer player, string? requestedName = null, int page = 1)
        {
            var selection = SelectInspectionFaction(player, requestedName, out var root);
            if (!selection.Succeeded || root == null) return selection;
            if (!player.HasPrivilege(Privilege.controlserver) && !MembershipModel().Beneficiaries(root.Id).ContainsKey(player.PlayerUID))
                return FactionOperationResult.Error("Full membership is required to inspect the tree; use /faction access for your own status.");
            var children = GetFactions().Where(f => f.ParentResidenceId != null)
                .ToLookup(f => f.ParentResidenceId!, StringComparer.Ordinal);
            var pending = new Stack<(FactionRecord Faction, string Path)>();
            pending.Push((root, root.Name));
            var lines = new List<string>();
            while (pending.Count != 0)
            {
                var (faction, path) = pending.Pop();
                string type = types.TryGetType(faction.TypeId, out var definition)
                    ? $"{definition.DisplayName} ({faction.TypeId})" : faction.TypeId;
                lines.Add($"{path} — Type: {type}; Leader: {InspectionPlayerName(faction.LeaderUid)}");
                foreach (var child in children[faction.Id].OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenByDescending(f => f.Id, StringComparer.Ordinal))
                    // A literal '>' is parsed as VTML markup by the client chat renderer.
                    pending.Push((child, path + " → " + child.Name));
            }
            return InspectionPage($"Faction tree for '{root.Name}' ({lines.Count} {(lines.Count == 1 ? "faction" : "factions")})", lines, page, "tree", root.Name);
        }

        private static FactionOperationResult InspectionPage(string heading, List<string> lines, int page,
            string command, string factionName)
        {
            int pages = Math.Max(1, (int)Math.Ceiling(lines.Count / (double)InspectionPageSize));
            if (page < 1 || page > pages)
                return FactionOperationResult.Error($"Page is out of range. Choose a page from 1 to {pages}.");
            var output = new List<string> { $"{heading} — Page {page}/{pages}" };
            output.AddRange(lines.Skip((page - 1) * InspectionPageSize).Take(InspectionPageSize));
            if (page < pages) output.Add($"Next: /faction {command} {FactionCommandArguments.Quote(factionName)} {page + 1}");
            return FactionOperationResult.Success(string.Join("\n", output));
        }
    }
}
