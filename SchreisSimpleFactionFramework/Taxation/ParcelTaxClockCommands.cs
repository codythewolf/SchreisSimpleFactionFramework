using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal sealed class ParcelTaxClockCommands : IDisposable
{
    private static readonly HashSet<string> ClockMethods = new(StringComparer.Ordinal)
    {
        "cmdTimeAdd", "cmdTimeSet", "cmdTimeSetMonth"
    };

    private readonly ICoreServerAPI api;
    private readonly ParcelService parcels;
    private readonly List<(IChatCommand Command, FieldInfo Field, OnCommandDelegate Original, OnCommandDelegate Wrapper)> hooks = new();

    public ParcelTaxClockCommands(ICoreServerAPI api, ParcelService parcels)
    {
        this.api = api;
        this.parcels = parcels;
    }

    internal bool Installed { get; private set; }

    internal void Install()
    {
        if (Installed) return;
        var time = api.ChatCommands.FirstOrDefault(entry => entry.Key == "time").Value
            ?? throw new InvalidOperationException("The native time command is unavailable.");
        var methods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var command in time.Subcommands.Distinct())
        {
            var field = command.GetType().GetField("handler", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field?.GetValue(command) is not OnCommandDelegate original
                || original.Method.DeclaringType?.FullName != "Vintagestory.Server.CmdTime"
                || !ClockMethods.Contains(original.Method.Name))
                continue;
            methods.Add(original.Method.Name);
            hooks.Add((command, field, original, args => Run(original, args)));
        }
        if (!methods.SetEquals(ClockMethods))
        {
            hooks.Clear();
            throw new InvalidOperationException("The native time mutation handlers could not all be identified.");
        }

        try
        {
            foreach (var hook in hooks) hook.Command.HandleWith(hook.Wrapper);
            Installed = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private TextCommandResult Run(OnCommandDelegate original, TextCommandCallingArgs args)
    {
        ParcelTaxClockIntent? intent = null;
        try
        {
            intent = parcels.BeginTaxClockChange(args.Caller.Player?.PlayerUID ?? "server");
        }
        catch (Exception ex)
        {
            return TextCommandResult.Error("Could not prepare tax calendar tracking: " + ex.Message);
        }

        if (intent == null) return original(args);
        // If the native handler throws, the saved intent remains available for recovery.
        TextCommandResult result = original(args);
        try
        {
            parcels.FinishTaxClockChange(intent);
            return result;
        }
        catch (Exception ex)
        {
            api.Logger.Error("[FactionFramework] Tax clock change needs recovery: {0}", ex.Message);
            return TextCommandResult.Error("The time command ran, but tax calendar tracking needs administrator review.");
        }
    }

    public void Dispose()
    {
        foreach (var hook in hooks)
            if (Equals(hook.Field.GetValue(hook.Command), hook.Wrapper))
                hook.Command.HandleWith(hook.Original);
        hooks.Clear();
        Installed = false;
    }
}

public sealed partial class ParcelService
{
    internal ParcelTaxClockIntent? BeginTaxClockChange(string actor)
    {
        if (!IsLoaded || !data.Taxes.NeedsClockTracking && factions?.TracksMembershipTaxClock != true
            && factions?.TracksInfluenceUpkeep != true) return null;
        EnsureProtection();
        TransactionService.RequireBillingComplete(factions?.BillingRestrictions);
        var candidate = Copy(data);
        var intent = candidate.Taxes.BeginClockChange(actor, api.World.Calendar.TotalDays);
        Store(candidate, taxWrite: true);
        data = candidate;
        return intent;
    }

    internal void FinishTaxClockChange(ParcelTaxClockIntent intent)
    {
        RequireLoaded();
        var candidate = Copy(data);
        double after = api.World.Calendar.TotalDays;
        candidate.Taxes.FinishClockChange(intent, after);
        if (HasActiveTaxPolicies && candidate.Taxes.ObservedHoursPerDay == api.World.Calendar.HoursPerDay)
            candidate.Taxes.RecordCalendarObservation(after, api.World.Calendar.HoursPerDay);
        Store(candidate, taxWrite: true);
        data = candidate;
        TaxScheduler?.AcknowledgeClockChange(after);
    }
}
