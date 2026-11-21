using System;
using System.Text.Json.Serialization;

namespace FactionFramework;

/// <summary>Calendar arithmetic shared by parcel taxes, membership dues and SoI upkeep.</summary>
// Day zero denotes the last day of the month. Other values are one-based.
public sealed record BillingSchedule([property: JsonRequired] int Months, [property: JsonRequired] int Day)
{
    public void Validate()
    {
        if (Months < 1 || Day < 0)
            throw new InvalidOperationException("Use a positive number of months and first, last, or a positive day number.");
    }

    public long Cutoff(long month, int daysPerMonth)
    {
        Validate();
        if (month < 0 || daysPerMonth < 1) throw new InvalidOperationException("Invalid billing calendar.");
        int day = Day == 0 ? daysPerMonth : Math.Min(Day, daysPerMonth);
        return checked(month * daysPerMonth + day - 1);
    }

    // The first opening is strictly after the effective time, including an exact cutoff.
    public long Anchor(double effectiveAt, int daysPerMonth)
    {
        if (!double.IsFinite(effectiveAt) || effectiveAt < 0 || daysPerMonth < 1)
            throw new InvalidOperationException("Invalid billing calendar time.");
        long month = checked((long)Math.Floor(effectiveAt / daysPerMonth));
        return Cutoff(month, daysPerMonth) > effectiveAt ? month : checked(month + 1);
    }

    internal long StartMonth(double day, int daysPerMonth, double? resumeAfter = null, long? lastOpenDueDay = null)
    {
        double earliest = Math.Max(day, resumeAfter ?? 0);
        long month = Anchor(earliest, daysPerMonth);
        // Existing full cycles retain their due date. A replacement may open at that date.
        if (lastOpenDueDay is long due && due > earliest)
            month = Math.Max(month, Anchor(due - 0.5, daysPerMonth));
        return month;
    }

    internal long Advance(long month)
    {
        Validate();
        if (month < 0) throw new InvalidOperationException("Invalid billing calendar month.");
        return checked(month + Months);
    }

    internal long SkipThrough(long month, int daysPerMonth, double day)
    {
        if (!double.IsFinite(day) || day < 0) throw new InvalidOperationException("Invalid billing calendar time.");
        if (Cutoff(month, daysPerMonth) > day) return month;
        long first = Anchor(day, daysPerMonth);
        long intervals = checked((checked(first - month) - 1) / Months + 1);
        return checked(month + checked(intervals * Months));
    }

    internal void ValidateCursor(long nextMonth, int daysPerMonth, long? anchorMonth = null)
    {
        _ = Cutoff(nextMonth, daysPerMonth);
        if (anchorMonth is long anchor && (anchor < 0 || nextMonth < anchor || (nextMonth - anchor) % Months != 0))
            throw new InvalidOperationException("Invalid billing schedule cadence.");
    }
}
