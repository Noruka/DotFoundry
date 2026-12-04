using Cronos;
using DotFoundry.Jobs;

namespace DotFoundry.Runtime.JobQueue;

/// <summary>
/// When a queue entry is due. Without recurrence, at its earliest start or right away. With cron, the next match in its
/// time zone. Otherwise, the marked days within the hour window (which may cross midnight): every
/// <see cref="JobQueueEntry.MinutesBetweenRuns"/> minutes since the previous run or, with 0, once a day at the start
/// time. Times are wall-clock times in the entry's zone: across DST changes, a nonexistent time moves to the next one
/// that exists. After the expiry there is no next run (null).
/// </summary>
public static class NextRunCalculator
{
    /// <summary>The five-field cron expression, or null if it cannot be parsed.</summary>
    public static CronExpression? Parse(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron) || cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 5)
            return null;
        try { return CronExpression.Parse(cron.Trim(), CronFormat.Standard); }
        catch (CronFormatException) { return null; }
    }

    /// <summary>The next run after <paramref name="after"/> (the previous run or now), or null if there is none.</summary>
    public static DateTimeOffset? Next(JobQueueEntry entry, DateTimeOffset after, TimeZoneInfo zone)
    {
        var earliest = entry.EarliestStartAt is { } start && start > after ? start : (DateTimeOffset?)null;
        DateTimeOffset? next;
        if (!entry.Recurring)
            next = earliest ?? after;
        else if (Parse(entry.Cron) is { } cron)
            next = earliest is { } from ? cron.GetNextOccurrence(from, zone, inclusive: true) : cron.GetNextOccurrence(after, zone);
        else
            next = Window(entry, earliest ?? (entry.MinutesBetweenRuns > 0 ? after.AddMinutes(entry.MinutesBetweenRuns) : after), earliest is not null, zone);
        if (next is { } value && entry.ExpiresAt is { } expires && value > expires)
            return null;
        return next?.ToUniversalTime();
    }

    /// <summary>
    /// The first allowed time from <paramref name="candidate"/>: the candidate itself if it falls in the window of a marked
    /// day (with minutes between runs), or the next window start on a marked day.
    /// </summary>
    private static DateTimeOffset? Window(JobQueueEntry entry, DateTimeOffset candidate, bool inclusive, TimeZoneInfo zone)
    {
        var days = entry.RunOn == JobQueueDays.None ? JobQueueDays.All : entry.RunOn;
        var start = entry.StartingTime ?? TimeOnly.MinValue;
        var end = entry.EndingTime;
        var local = TimeZoneInfo.ConvertTime(candidate, zone);
        if (entry.MinutesBetweenRuns > 0 && Inside(local.DateTime, days, start, end))
            return candidate;
        // The next window start (or the time of day, with 0 minutes) on a marked day, from the candidate's day on.
        var day = DateOnly.FromDateTime(local.DateTime);
        for (var i = 0; i < 9; i++, day = day.AddDays(1))
        {
            if (!Allowed(days, day.DayOfWeek)) continue;
            var at = ToUtc(day.ToDateTime(start), zone);
            if (inclusive ? at >= candidate : at > candidate || entry.MinutesBetweenRuns > 0 && at >= candidate)
                return at;
        }
        return null;
    }

    /// <summary>Whether a local time falls in the window of a marked day (a window crossing midnight belongs to the day it starts).</summary>
    private static bool Inside(DateTime local, JobQueueDays days, TimeOnly start, TimeOnly? end)
    {
        var time = TimeOnly.FromDateTime(local);
        var day = local.DayOfWeek;
        if (end is not { } until || until == start)
            return Allowed(days, day) && time >= start;
        if (until > start)
            return Allowed(days, day) && time >= start && time < until;
        // Crosses midnight: from the start time on a marked day until the end time of the following day.
        return time >= start && Allowed(days, day) || time < until && Allowed(days, local.AddDays(-1).DayOfWeek);
    }

    public static bool Allowed(JobQueueDays days, DayOfWeek day) => days.HasFlag(day switch
    {
        DayOfWeek.Monday => JobQueueDays.Monday,
        DayOfWeek.Tuesday => JobQueueDays.Tuesday,
        DayOfWeek.Wednesday => JobQueueDays.Wednesday,
        DayOfWeek.Thursday => JobQueueDays.Thursday,
        DayOfWeek.Friday => JobQueueDays.Friday,
        DayOfWeek.Saturday => JobQueueDays.Saturday,
        _ => JobQueueDays.Sunday,
    });

    /// <summary>A wall-clock time in the zone as UTC; a nonexistent one (clock moved forward) moves to the next valid time.</summary>
    private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        // A repeated time (clock moved back) is its first occurrence: the larger offset.
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
