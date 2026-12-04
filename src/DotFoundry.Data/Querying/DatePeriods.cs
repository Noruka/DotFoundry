using DotFoundry.Pages;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Date period boundaries for widgets (<see cref="DatePeriod"/>): where the period containing an instant starts,
/// the previous one or last year's, and the last N, in the user's time zone. Each period is returned as a
/// <see cref="WidgetPeriod"/>: the boundaries as UTC instants (for fields with time, stored in UTC) and as
/// dates (for <c>DateOnly</c>). Weeks start on Monday.
/// </summary>
public static class DatePeriods
{
    /// <summary>The period containing <paramref name="now"/>, shifted by <paramref name="offset"/> periods (−1 is the previous one).</summary>
    public static WidgetPeriod Current(DateTimeOffset now, TimeZoneInfo zone, DatePeriod period, int offset = 0)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var start = Add(Start(DateOnly.FromDateTime(local), period), period, offset);
        return Of(start, Add(start, period, 1), zone, period);
    }

    /// <summary>The last <paramref name="count"/> periods, from oldest to current.</summary>
    public static IReadOnlyList<WidgetPeriod> Last(DateTimeOffset now, TimeZoneInfo zone, DatePeriod period, int count)
        => [.. Enumerable.Range(0, count).Select(i => Current(now, zone, period, i - count + 1))];

    /// <summary>The period to compare with: the previous one or the same one last year.</summary>
    public static WidgetPeriod Compared(WidgetPeriod current, Comparison comparison, TimeZoneInfo zone)
    {
        var kind = current.Kind ?? throw new InvalidOperationException("Only a period can be compared.");
        var start = comparison == Comparison.SamePeriodLastYear ? current.StartDate.AddYears(-1) : Add(current.StartDate, kind, -1);
        return Of(start, Add(start, kind, 1), zone, kind);
    }

    /// <summary>The first day of the period containing <paramref name="date"/>.</summary>
    public static DateOnly Start(DateOnly date, DatePeriod period) => period switch
    {
        DatePeriod.Day => date,
        DatePeriod.Week => date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
        DatePeriod.Month => new DateOnly(date.Year, date.Month, 1),
        DatePeriod.Quarter => new DateOnly(date.Year, (date.Month - 1) / 3 * 3 + 1, 1),
        _ => new DateOnly(date.Year, 1, 1),
    };

    public static DateOnly Add(DateOnly start, DatePeriod period, int count) => period switch
    {
        DatePeriod.Day => start.AddDays(count),
        DatePeriod.Week => start.AddDays(7 * count),
        DatePeriod.Month => start.AddMonths(count),
        DatePeriod.Quarter => start.AddMonths(3 * count),
        _ => start.AddYears(count),
    };

    /// <summary>The date range <c>[start, end)</c> with its boundaries as UTC instants of midnight in the zone.</summary>
    public static WidgetPeriod Of(DateOnly start, DateOnly end, TimeZoneInfo zone, DatePeriod? kind)
        => new(Midnight(start, zone), Midnight(end, zone), start, end, kind);

    /// <summary>Midnight of that date in the zone, as an instant; if a DST change skips it, the first valid time.</summary>
    private static DateTimeOffset Midnight(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        return new DateTimeOffset(utc, TimeSpan.Zero);
    }

    /// <summary>
    /// The filter, in filter syntax, that opens the list for that range (<c>2026-10-01..2026-10-31</c>), with the
    /// last included day's date, as written in the URL.
    /// </summary>
    public static string Filter(WidgetPeriod period)
        => period.StartDate.AddDays(1) == period.EndDate
            ? period.StartDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : $"{period.StartDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}..{period.EndDate.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Short text for a period on an axis or a notification, in the current culture.</summary>
    public static string Label(WidgetPeriod period)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var start = period.StartDate;
        return period.Kind switch
        {
            DatePeriod.Day => start.ToString("d MMM", culture),
            DatePeriod.Week => start.ToString("d MMM", culture),
            DatePeriod.Month => start.ToString("MMM yyyy", culture),
            DatePeriod.Quarter => $"Q{(start.Month - 1) / 3 + 1} {start.Year}",
            DatePeriod.Year => start.Year.ToString(culture),
            _ => string.Empty,
        };
    }
}
