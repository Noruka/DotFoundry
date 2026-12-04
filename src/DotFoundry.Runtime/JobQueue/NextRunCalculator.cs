using Cronos;
using DotFoundry.Jobs;

namespace DotFoundry.Runtime.JobQueue;

/// <summary>
/// Cuándo le toca a una entrada de la cola (03/12/2026). Sin recurrencia, en su inicio más temprano o enseguida. Con cron,
/// la siguiente coincidencia en su zona horaria. Si no, los días marcados dentro de la ventana de horas (que puede cruzar la
/// medianoche): cada <see cref="JobQueueEntry.MinutesBetweenRuns"/> minutos desde la ejecución anterior o, con 0, una vez al
/// día a la hora de inicio. Las horas son de pared en la zona de la entrada: con los cambios de hora, una hora que no existe
/// se pasa a la siguiente que sí. Pasada la caducidad no hay siguiente (null).
/// </summary>
public static class NextRunCalculator
{
    /// <summary>La expresión cron de cinco campos, o null si no se entiende.</summary>
    public static CronExpression? Parse(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron) || cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 5)
            return null;
        try { return CronExpression.Parse(cron.Trim(), CronFormat.Standard); }
        catch (CronFormatException) { return null; }
    }

    /// <summary>La siguiente ejecución después de <paramref name="after"/> (la anterior o ahora), o null si ya no hay.</summary>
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
    /// La primera hora permitida desde <paramref name="candidate"/>: él mismo si cae dentro de la ventana de un día marcado
    /// (con minutos entre ejecuciones), o el siguiente inicio de ventana de un día marcado.
    /// </summary>
    private static DateTimeOffset? Window(JobQueueEntry entry, DateTimeOffset candidate, bool inclusive, TimeZoneInfo zone)
    {
        var days = entry.RunOn == JobQueueDays.None ? JobQueueDays.All : entry.RunOn;
        var start = entry.StartingTime ?? TimeOnly.MinValue;
        var end = entry.EndingTime;
        var local = TimeZoneInfo.ConvertTime(candidate, zone);
        if (entry.MinutesBetweenRuns > 0 && Inside(local.DateTime, days, start, end))
            return candidate;
        // El siguiente inicio de ventana (o la hora del día, con 0 minutos) en un día marcado, a partir del día del candidato.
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

    /// <summary>Si una hora local cae dentro de la ventana de un día marcado (la ventana que cruza la medianoche es del día en que empieza).</summary>
    private static bool Inside(DateTime local, JobQueueDays days, TimeOnly start, TimeOnly? end)
    {
        var time = TimeOnly.FromDateTime(local);
        var day = local.DayOfWeek;
        if (end is not { } until || until == start)
            return Allowed(days, day) && time >= start;
        if (until > start)
            return Allowed(days, day) && time >= start && time < until;
        // Cruza la medianoche: de la hora de inicio de un día marcado hasta la de fin del día siguiente.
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

    /// <summary>Una hora de pared de la zona en UTC; la que no existe (se adelantó el reloj) pasa a la siguiente que sí.</summary>
    private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        // Una hora repetida (se atrasó el reloj) es la primera vez que pasa: el desfase mayor.
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
