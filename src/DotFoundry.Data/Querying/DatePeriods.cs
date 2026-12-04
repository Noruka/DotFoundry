using DotFoundry.Pages;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Cortes de los periodos de fecha de los widgets (<see cref="DatePeriod"/>): dónde empieza el periodo que contiene un
/// instante, el anterior o el del año pasado y los últimos N, en la zona horaria del usuario. Cada periodo se devuelve como
/// <see cref="WidgetPeriod"/>: las fronteras como instantes UTC (para los campos con hora, que se guardan en UTC) y como
/// fechas (para <c>DateOnly</c>). Las semanas empiezan el lunes.
/// </summary>
public static class DatePeriods
{
    /// <summary>El periodo que contiene <paramref name="now"/>, desplazado <paramref name="offset"/> periodos (−1 es el anterior).</summary>
    public static WidgetPeriod Current(DateTimeOffset now, TimeZoneInfo zone, DatePeriod period, int offset = 0)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var start = Add(Start(DateOnly.FromDateTime(local), period), period, offset);
        return Of(start, Add(start, period, 1), zone, period);
    }

    /// <summary>Los últimos <paramref name="count"/> periodos, del más antiguo al actual.</summary>
    public static IReadOnlyList<WidgetPeriod> Last(DateTimeOffset now, TimeZoneInfo zone, DatePeriod period, int count)
        => [.. Enumerable.Range(0, count).Select(i => Current(now, zone, period, i - count + 1))];

    /// <summary>El periodo con el que se compara: el anterior o el mismo del año pasado.</summary>
    public static WidgetPeriod Compared(WidgetPeriod current, Comparison comparison, TimeZoneInfo zone)
    {
        var kind = current.Kind ?? throw new InvalidOperationException("Only a period can be compared.");
        var start = comparison == Comparison.SamePeriodLastYear ? current.StartDate.AddYears(-1) : Add(current.StartDate, kind, -1);
        return Of(start, Add(start, kind, 1), zone, kind);
    }

    /// <summary>El primer día del periodo que contiene <paramref name="date"/>.</summary>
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

    /// <summary>El tramo de fechas <c>[start, end)</c> con sus fronteras como instantes UTC de la medianoche en la zona.</summary>
    public static WidgetPeriod Of(DateOnly start, DateOnly end, TimeZoneInfo zone, DatePeriod? kind)
        => new(Midnight(start, zone), Midnight(end, zone), start, end, kind);

    /// <summary>La medianoche de esa fecha en la zona, como instante; si el cambio de hora se la salta, la primera hora válida.</summary>
    private static DateTimeOffset Midnight(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        return new DateTimeOffset(utc, TimeSpan.Zero);
    }

    /// <summary>
    /// El filtro con la sintaxis de filtros que abre la lista de ese tramo (<c>2026-10-01..2026-10-31</c>), con las
    /// fechas del último día incluido, como se escriben en la dirección.
    /// </summary>
    public static string Filter(WidgetPeriod period)
        => period.StartDate.AddDays(1) == period.EndDate
            ? period.StartDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : $"{period.StartDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}..{period.EndDate.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>El texto corto de un periodo para un eje o un aviso, en la cultura actual.</summary>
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
