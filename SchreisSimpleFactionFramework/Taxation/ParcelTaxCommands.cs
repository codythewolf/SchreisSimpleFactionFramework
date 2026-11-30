using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelService
{
    internal static int? UpgradeParcelRegister(JsonNode node)
    {
        int? version = node["SchemaVersion"]?.GetValue<int>();
        if (version is not (1 or 2)) return null;
        if (node.AsObject().ContainsKey("Taxes"))
            throw new InvalidOperationException("Unexpected tax data in legacy parcel register.");
        if (version == 1)
        {
            if (node["Authority"] != null) throw new InvalidOperationException("Unexpected authority data in legacy parcel register.");
            node["Authority"] = JsonSerializer.SerializeToNode(new ParcelAuthorityWorldData());
        }
        node["Taxes"] = JsonSerializer.SerializeToNode(new ParcelTaxData());
        node["SchemaVersion"] = 3;
        return version;
    }

    internal void SaveTaxPolicy(string factionId, ParcelTaxPolicy policy)
    {
        EnsureProtection();
        var candidate = Copy(data);
        candidate.Taxes.Policies[factionId] = policy;
        Store(candidate, taxWrite: true);
        data = candidate;
    }

    internal void SetTaxPolicyEnabled(string factionId, bool enabled, string actor = "server")
    {
        EnsureProtection();
        if (enabled && (TaxScheduler?.Ready != true || !TaxScheduler.Synchronize()))
            throw new RecoveryRequiredException("The server calendar could not be verified for parcel tax billing.");
        var candidate = Copy(data);
        var calendar = api.World.Calendar;
        if (enabled)
        {
            var draft = candidate.Taxes.Policies.GetValueOrDefault(factionId)
                ?? throw new InvalidOperationException("Save a parcel tax draft before enabling billing.");
            candidate.Taxes.EnablePolicy(factionId, draft, calendar.TotalDays, calendar.DaysPerMonth);
            candidate.Taxes.RecordCalendarObservation(calendar.TotalDays, calendar.HoursPerDay);
        }
        else
        {
            bool observed = TaxScheduler?.Synchronize() == true;
            if (HasActiveTaxPolicies && !observed && candidate.Taxes.ObservedHoursPerDay == calendar.HoursPerDay)
                throw new RecoveryRequiredException("The server calendar could not be verified before disabling parcel taxes.");
            candidate = Copy(data);
            if (observed && candidate.Taxes.HasDuePolicyCycle(factionId, calendar.TotalDays))
                throw new InvalidOperationException("A tax cutoff is awaiting processing. Try disabling the policy again after it is processed.");
            candidate.Taxes.DisablePolicy(factionId, observed ? calendar.TotalDays : candidate.Taxes.LastObservedDay ?? calendar.TotalDays);
        }
        if (factionId != ParcelTaxData.MaintenanceCreditor && data.Taxes.ActivePolicies.ContainsKey(factionId) != enabled)
            ParcelAuthorityEngine.Audit(candidate.Authority, ParcelTaxEligibilityReader.PolicyEvent, actor, factionId,
                calendar.TotalDays, new { Enabled = enabled });
        Store(candidate, taxWrite: true);
        data = candidate;
    }
}

public sealed class ParcelTaxCommands
{
    private readonly ICoreServerAPI api;
    private readonly FactionService factions;
    private readonly ParcelService parcels;
    private readonly ParcelCurrencyAccess currency;
    private const string Usage = "Use /faction tax <faction> info, draft <currency> <fixed> <perBlock> [<months> <first|last|day>], enable, disable, or estimate <parcel>.";

    public ParcelTaxCommands(ICoreServerAPI api, FactionService factions, ParcelService parcels, CurrencyService currency)
        : this(api, factions, parcels, ParcelCurrencyAccess.From(currency)) { }

    internal ParcelTaxCommands(ICoreServerAPI api, FactionService factions, ParcelService parcels, ParcelCurrencyAccess currency)
    {
        this.api = api;
        this.factions = factions;
        this.parcels = parcels;
        this.currency = currency;
    }


    internal FactionOperationResult HandleMaintenance(Caller caller, string[] args)
    {
        const string id = ParcelTaxData.MaintenanceCreditor;
        try
        {
            if (!caller.HasPrivilege(Privilege.controlserver))
                throw new InvalidOperationException("Only a server administrator can configure global parcel maintenance.");
            if (args is ["draft", _, _, _]) args = [..args, "1", "first"];
            string actor = caller.Player?.PlayerUID ?? "server";
            if (args is ["draft", var tag, var fixedText, var rate, var months, var day])
            {
                var policy = ParsePolicy(tag, fixedText, rate, months, day, actor, api.World.Calendar.TotalDays);
                currency.RequireEnabled(policy.Terms.Currency);
                parcels.SaveTaxPolicy(id, policy);
                return FactionOperationResult.Success(Describe("Global maintenance draft (inactive)", policy));
            }
            var taxes = parcels.Snapshot().Taxes;
            var draft = taxes.Policies.GetValueOrDefault(id);
            if (args is ["enable"])
            {
                if (draft == null) throw new InvalidOperationException("Save a global maintenance draft before enabling.");
                currency.RequireEnabled(draft.Terms.Currency);
                parcels.SetTaxPolicyEnabled(id, true, actor);
                taxes = parcels.Snapshot().Taxes;
            }
            else if (args is ["disable"])
            {
                parcels.SetTaxPolicyEnabled(id, false, actor);
                return FactionOperationResult.Success("Global parcel maintenance disabled. Issued bills remain due.");
            }
            else if (args is not [] && args is not ["info"])
                throw new InvalidOperationException("Use /parcel maintenance [info|enable|disable] or /parcel maintenance draft <currency> <fixed> <perBlock> [<months> <first|last|day>].");
            string active = taxes.ActivePolicies.TryGetValue(id, out var schedule)
                ? Describe("Active global maintenance", schedule.Policy) + $" Next shared cutoff: elapsed game day {schedule.NextCutoff}."
                : "Global parcel maintenance is disabled.";
            return FactionOperationResult.Success(active + "\n" + (draft == null ? "No maintenance draft." : Describe("Global maintenance draft", draft)));
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex) ? FactionOperationResult.RecoveryRequired(ex.Message) : FactionOperationResult.Error(ex.Message);
        }
    }

    public FactionOperationResult Handle(Caller caller, string reference, string[] arguments)
    {
        try
        {
            var faction = factions.GetFactions().SingleOrDefault(f => f.Id == reference
                || f.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Unknown faction.");
            string actor = caller.Player?.PlayerUID ?? "server";
            FactionAuthorization.RequirePermission(faction, caller, FactionPermission.ConfigureParcelTaxes,
                changing: arguments is not ["info"] && arguments is not ["estimate", _]);

            if (arguments is ["draft", _, _, _]) arguments = [..arguments, "1", "first"];
            if (arguments is ["draft", var tag, var fixedText, var rateText, var monthsText, var dayText])
            {
                var policy = ParsePolicy(tag, fixedText, rateText, monthsText, dayText, actor, api.World.Calendar.TotalDays);
                currency.RequireEnabled(policy.Terms.Currency);
                parcels.SaveTaxPolicy(faction.Id, policy);
                return FactionOperationResult.Success("Draft saved. " + Describe("Tax draft (inactive)", policy));
            }

            if (arguments is ["enable"] || arguments is ["disable"])
            {
                bool enable = arguments[0] == "enable";
                if (enable)
                {
                    var savedDraft = parcels.Snapshot().Taxes.Policies.GetValueOrDefault(faction.Id)
                        ?? throw new InvalidOperationException("Save a parcel tax draft before enabling billing.");
                    currency.RequireEnabled(savedDraft.Terms.Currency);
                }
                parcels.SetTaxPolicyEnabled(faction.Id, enable, actor);
                return FactionOperationResult.Success(enable ? "Parcel tax policy enabled. " + DescribeActive(parcels.Snapshot().Taxes.ActivePolicies[faction.Id])
                    : "Parcel tax policy disabled. Open cycles ended. Issued bills remain due.");
            }

            if (arguments is not ["info"] && arguments is not ["estimate", _])
                throw new InvalidOperationException(Usage);

            var world = parcels.Snapshot();
            var draft = world.Taxes.Policies.GetValueOrDefault(faction.Id);
            if (arguments is ["info"])
                return FactionOperationResult.Success((world.Taxes.ActivePolicies.TryGetValue(faction.Id, out var active)
                    ? DescribeActive(active) : "Parcel tax billing is disabled.") + "\n"
                    + (draft == null ? "No parcel tax draft." : Describe("Tax draft (inactive)", draft)));
            if (draft == null) throw new InvalidOperationException("Save a parcel tax draft before estimating.");
            var parcel = parcels.Find(caller, arguments[1]);
            if (!world.Authority.Parcels.TryGetValue(parcel.Id, out var state)
                || ParcelAuthorityResolver.Resolve(state, world.Authority.Source, updateChoice: false).GovernorId != faction.Id)
                throw new InvalidOperationException("The parcel needs a resolved governing authority matching this faction.");

            currency.RequireEnabled(draft.Terms.Currency);
            int daysPerMonth = checked((int)api.World.Calendar.DaysPerMonth);
            long month = draft.Schedule.Anchor(api.World.Calendar.TotalDays, daysPerMonth);
            long start = draft.Schedule.Cutoff(month, daysPerMonth);
            long end = draft.Schedule.Cutoff(draft.Schedule.Advance(month), daysPerMonth);
            var sample = ParcelTaxCycle.Open(parcel, faction.Id, draft.Terms, start, end);
            return FactionOperationResult.Success($"Draft estimate for '{parcel.Name}': {sample.Area} blocks, "
                + $"{currency.FormatAmount(draft.Terms.Currency, sample.Amount)} per complete cycle. "
                + $"Sample window: elapsed game days {start} to {end}.");
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex)
                ? FactionOperationResult.RecoveryRequired(ex.Message)
                : FactionOperationResult.Error(ex.Message);
        }
    }

    internal static ParcelTaxPolicy ParsePolicy(string tag, string fixedText, string rateText, string monthsText,
        string dayText, string actor, double time)
    {
        var culture = CultureInfo.InvariantCulture;
        if (!long.TryParse(fixedText, NumberStyles.None, culture, out long fixedCharge)
            || !decimal.TryParse(rateText, NumberStyles.AllowDecimalPoint, culture, out decimal rate)
            || !int.TryParse(monthsText, NumberStyles.None, culture, out int months))
            throw new InvalidOperationException(Usage);
        int day = dayText switch
        {
            "first" => 1,
            "last" => 0,
            _ when int.TryParse(dayText, NumberStyles.None, culture, out int number) && number > 0 => number,
            _ => throw new InvalidOperationException(Usage)
        };
        var policy = new ParcelTaxPolicy(new(tag, fixedCharge, rate), new(months, day), actor, time);
        policy.Validate();
        return policy;
    }

    private static string DescribeActive(ParcelTaxActivePolicy active)
        => Describe("Active parcel tax policy", active.Policy) + $" Next shared cutoff: elapsed game day {active.NextCutoff}.";

    private static string Describe(string heading, ParcelTaxPolicy policy)
    {
        string day = policy.Schedule.Day == 0 ? "last" : policy.Schedule.Day.ToString(CultureInfo.InvariantCulture);
        return FormattableString.Invariant($"{heading}: {policy.Terms.Currency}, fixed {policy.Terms.Fixed}, {policy.Terms.PerBlock:0.00} per block. Every {policy.Schedule.Months} in-game month(s), midnight on day {day}.");
    }
}
