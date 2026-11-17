using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed class MembershipTaxCommands(ICoreServerAPI api, FactionService factions, ParcelService parcels, CurrencyService currency)
{
    private const string Usage = "Use /faction membertax <faction> info, draft <currency> <default> [<months> <first|last|day>], rank <rank> <amount|default>, enable, or disable.";

    internal void Register()
    {
        api.ChatCommands.First(c => c.Key == "faction").Value.BeginSubCommand("membertax")
            .WithDescription("Configure membership dues for direct full members.")
            .WithArgs(new FactionQuotedArgumentParser("faction", last: false), new FactionQuotedOptionsParser("operation"))
            .HandleWith(args =>
            {
                var result = Handle(args.Caller, (string)args[0], (string[])args[1]);
                string message = NativeChatText.Escape(result.Message);
                return result.Succeeded ? TextCommandResult.Success(message) : TextCommandResult.Error(message);
            }).EndSubCommand();
    }

    internal FactionOperationResult Handle(Caller caller, string reference, string[] args)
    {
        try
        {
            var faction = factions.GetFactions().FirstOrDefault(f => f.Id == reference || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase));
            if (faction is not { RemovalPending: false, OwnershipTransition: null })
                throw new InvalidOperationException("Faction is unavailable.");
            if (!caller.HasPrivilege(Privilege.controlserver)
                && !FactionRanks.Has(faction, caller.Player?.PlayerUID ?? "", FactionPermission.ConfigureParcelTaxes))
                throw new InvalidOperationException("Your direct faction rank cannot configure taxes.");

            if (args is ["info"])
            {
                var data = factions.MembershipTaxSnapshot();
                string current = data.Active.TryGetValue(faction.Id, out var active)
                    ? Describe("Active", active.Policy) + $" | Next opening: elapsed game day {active.NextCutoff}"
                    : "Membership tax billing is disabled.";
                return FactionOperationResult.Success(current + "\n" + (data.Drafts.TryGetValue(faction.Id, out var draft)
                    ? Describe("Draft", draft) : "No membership tax draft."));
            }

            var calendar = api.World.Calendar;
            string message = "Membership tax settings saved.";
            factions.EditMembershipTaxes(taxes =>
            {
                switch (args)
                {
                    case ["draft", var tag, var amount, ..] when args.Length is 3 or 5:
                        currency.Resolve(tag);
                        var parsed = ParcelTaxCommands.ParsePolicy(tag, amount, "0", args.Length == 5 ? args[3] : "1",
                            args.Length == 5 ? args[4] : "first", EconomyService.Actor(caller), calendar.TotalDays);
                        var previous = taxes.Drafts.GetValueOrDefault(faction.Id);
                        // Amounts are denominated in the policy currency. Preserve overrides only within that currency.
                        taxes.Drafts[faction.Id] = new(tag, parsed.Terms.Fixed,
                            previous?.Currency == tag ? new(previous.RankAmounts) : new(), parsed.Schedule);
                        message = "Membership tax draft saved. Enable it to apply the new terms."
                            + (previous != null && previous.Currency != tag && previous.RankAmounts.Count > 0
                                ? " Currency changed. Set the rank overrides in the new currency before enabling." : "");
                        break;
                    case ["rank", var name, var value]:
                        var draft = taxes.Drafts.GetValueOrDefault(faction.Id) ?? throw new InvalidOperationException("Save a membership tax draft first.");
                        var rank = FactionRanks.Resolve(faction, name);
                        if (rank == null || rank.Kind == FactionRankKind.Initiate)
                            throw new InvalidOperationException("Choose an exact full-member rank.");
                        if (value == "default") draft.RankAmounts.Remove(rank.Id);
                        else if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long rate) && MembershipTaxPolicy.ValidAmount(rate))
                            draft.RankAmounts[rank.Id] = rate;
                        else throw new InvalidOperationException("Use a nonnegative whole amount or default.");
                        message = "Membership tax rank override saved to the draft.";
                        break;
                    case ["enable"]:
                        var policy = taxes.Drafts.GetValueOrDefault(faction.Id) ?? throw new InvalidOperationException("Save a membership tax draft first.");
                        currency.Resolve(policy.Currency);
                        if (!taxes.Tracking)
                        {
                            taxes.LastObservedDay = calendar.TotalDays;
                            taxes.HoursPerDay = calendar.HoursPerDay;
                            taxes.AppliedClockChange = parcels.LastTaxClockChange;
                        }
                        taxes.Enable(faction.Id, policy, calendar.TotalDays, calendar.DaysPerMonth);
                        message = "Membership tax billing enabled.";
                        break;
                    case ["disable"]:
                        taxes.Disable(faction.Id, calendar.TotalDays);
                        message = "Membership tax billing disabled. Issued bills remain payable.";
                        break;
                    default: throw new InvalidOperationException(Usage);
                }
            });
            return FactionOperationResult.Success(message);
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

    private static string Describe(string label, MembershipTaxPolicy policy)
        => $"{label} membership tax | Currency: {policy.Currency} | Default: {policy.DefaultAmount} base units"
            + $" | Every {policy.Schedule.Months} month(s) on {(policy.Schedule.Day == 0 ? "the last day" : $"day {policy.Schedule.Day}")}"
            + (policy.RankAmounts.Count == 0 ? "" : "\nRank overrides: " + string.Join(", ", policy.RankAmounts.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}")));
}
