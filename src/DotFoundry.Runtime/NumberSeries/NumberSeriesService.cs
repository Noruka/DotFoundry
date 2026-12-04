using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.NumberSeries;

/// <summary>
/// Las series numéricas sobre la unidad de trabajo de un <see cref="PlatformDbContext"/> (<see cref="INumberSeries"/> para el
/// código de las extensiones). Sin huecos: la línea de la serie se bloquea con <c>SELECT … FOR UPDATE</c> en la transacción
/// y su «último número usado» se guarda con ella, así que dos usuarios que numeran a la vez se esperan y una transacción
/// revertida no consume número. Una línea con «Allow Gaps» se numera en una conexión aparte que confirma enseguida.
/// </summary>
public sealed class NumberSeriesService(PlatformDbContext context) : INumberSeries
{
    public Task<string> GetNextNoAsync(string seriesCode, DateOnly? date = null, CancellationToken cancellationToken = default)
        => NextAsync(seriesCode, date ?? Today, use: true, cancellationToken);

    public Task<string> PeekNextNoAsync(string seriesCode, DateOnly? date = null, CancellationToken cancellationToken = default)
        => NextAsync(seriesCode, date ?? Today, use: false, cancellationToken);

    public async Task TestManualAsync(string seriesCode, CancellationToken cancellationToken = default)
    {
        var series = await SeriesAsync(seriesCode, cancellationToken).ConfigureAwait(false);
        if (!series.ManualNos)
            throw new PlatformException(T("You may not enter numbers manually. If you want to enter numbers manually, please activate Manual Nos. in No. Series {0}.", series.Code));
    }

    public async Task EnsureAsync(string seriesCode, string description, string startingNo, bool manualNos = false, string? endingNo = null, CancellationToken cancellationToken = default)
    {
        var data = context.Data;
        if (await data.FindAsync<NoSeries>(seriesCode).ConfigureAwait(false) is not null) return;
        data.Add(new NoSeries { Code = seriesCode, Description = description, ManualNos = manualNos });
        data.Add(new NoSeriesLine { SeriesCode = seriesCode, StartingNo = startingNo, EndingNo = endingNo });
    }

    public async Task<bool> AreRelatedAsync(string defaultSeries, string relatedSeries, CancellationToken cancellationToken = default)
        => defaultSeries == relatedSeries
           || await context.Set<NoSeriesRelationship>().AnyAsync(r => r.Code == defaultSeries && r.SeriesCode == relatedSeries, cancellationToken).ConfigureAwait(false);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<NoSeries> SeriesAsync(string code, CancellationToken cancellationToken)
        => await context.Set<NoSeries>().FirstOrDefaultAsync(s => s.Code == code, cancellationToken).ConfigureAwait(false)
           ?? throw new PlatformException(T("The No. Series does not exist. Identification fields and values: Code='{0}'", code));

    private async Task<string> NextAsync(string code, DateOnly date, bool use, CancellationToken cancellationToken)
    {
        var series = await SeriesAsync(code, cancellationToken).ConfigureAwait(false);
        // El tramo abierto que empieza más tarde sin pasar de la fecha; sin fecha de inicio vale desde siempre.
        var line = await context.Set<NoSeriesLine>().AsNoTracking()
            .Where(l => l.SeriesCode == code && l.Open && (l.StartingDate == null || l.StartingDate <= date))
            .OrderByDescending(l => l.StartingDate.HasValue).ThenByDescending(l => l.StartingDate).ThenByDescending(l => l.LineNo)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformException(T("You cannot assign new numbers from the number series {0} on {1:yyyy-MM-dd}.", code, date));
        if (!use)
            return Next(series, line, date);
        if (line.AllowGaps)
            return await NextWithGapsAsync(series, line.LineNo, date, cancellationToken).ConfigureAwait(false);

        var table = context.Metadata.Table(typeof(NoSeriesLine));
        // Bloquea la línea hasta el final de la transacción y la vuelve a leer: otro usuario pudo numerar mientras tanto.
#pragma warning disable EF1002 // esquema y tabla salen de los metadatos; los valores van como parámetros
        await context.Database.ExecuteSqlRawAsync(
            $"""select 1 from "{table.Schema}"."{table.Name}" where series_code = @code and line_no = @line{CompanyCondition(table)} for update""",
            Parameters(table, code, line.LineNo), cancellationToken).ConfigureAwait(false);
#pragma warning restore EF1002
        var tracked = await context.Set<NoSeriesLine>().FirstAsync(l => l.SeriesCode == code && l.LineNo == line.LineNo, cancellationToken).ConfigureAwait(false);
        // Ya rastreada y usada en esta unidad de trabajo, sus valores son los buenos (aún sin escribir); si no, se relee tras el bloqueo.
        if (context.Entry(tracked).State == EntityState.Unchanged)
            await context.Entry(tracked).ReloadAsync(cancellationToken).ConfigureAwait(false);
        var next = Next(series, tracked, date);
        tracked.LastNoUsed = next;
        tracked.LastDateUsed = date;
        if (!string.IsNullOrEmpty(tracked.EndingNo) && next == tracked.EndingNo) tracked.Open = false;
        return next;
    }

    /// <summary>«Allow Gaps»: el número se reserva y se confirma en una conexión propia, sin esperar ni bloquear a nadie después.</summary>
    private async Task<string> NextWithGapsAsync(NoSeries series, int lineNo, DateOnly date, CancellationToken cancellationToken)
    {
        var table = context.Metadata.Table(typeof(NoSeriesLine));
        await using var connection = new NpgsqlConnection(context.Database.GetConnectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var read = new NpgsqlCommand(
            $"""select starting_no, ending_no, increment_by, last_no_used, last_date_used from "{table.Schema}"."{table.Name}" where series_code = @code and line_no = @line{CompanyCondition(table)} for update""",
            connection, transaction);
        read.Parameters.AddRange(Parameters(table, series.Code, lineNo));
        var line = new NoSeriesLine { SeriesCode = series.Code, LineNo = lineNo };
        await using (var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new PlatformException(T("You cannot assign new numbers from the number series {0}.", series.Code));
            line.StartingNo = reader.GetString(0);
            line.EndingNo = reader.IsDBNull(1) ? null : reader.GetString(1);
            line.IncrementBy = reader.GetInt32(2);
            line.LastNoUsed = reader.IsDBNull(3) ? null : reader.GetString(3);
            line.LastDateUsed = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateOnly>(4);
        }
        var next = Next(series, line, date);
        await using var write = new NpgsqlCommand(
            $"""update "{table.Schema}"."{table.Name}" set last_no_used = @next, last_date_used = @date, open = @open where series_code = @code and line_no = @line{CompanyCondition(table)}""",
            connection, transaction);
        write.Parameters.AddRange(Parameters(table, series.Code, lineNo));
        write.Parameters.AddWithValue("next", next);
        write.Parameters.AddWithValue("date", date);
        write.Parameters.AddWithValue("open", string.IsNullOrEmpty(line.EndingNo) || next != line.EndingNo);
        await write.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return next;
    }

    private static string Next(NoSeries series, NoSeriesLine line, DateOnly date)
    {
        if (series.DateOrder && line.LastDateUsed is { } last && date < last)
            throw new PlatformException(T("You cannot assign new numbers from the number series {0} on a date before {1:yyyy-MM-dd}.", series.Code, last));
        var next = string.IsNullOrEmpty(line.LastNoUsed) ? line.StartingNo : NumberText.Increment(line.LastNoUsed, line.IncrementBy);
        if (!string.IsNullOrEmpty(line.EndingNo) && NumberText.Compare(next, line.EndingNo) > 0)
            throw new PlatformException(T("You cannot assign new numbers from the number series {0}: the line ends at {1}.", series.Code, line.EndingNo));
        return next;
    }

    private string CompanyCondition(TableMetadata table) => table.DataPerCompany && context.CurrentCompany is not null ? " and company_name = @company" : "";

    private NpgsqlParameter[] Parameters(TableMetadata table, string code, int lineNo)
    {
        var parameters = new List<NpgsqlParameter> { new("code", code), new("line", lineNo) };
        if (table.DataPerCompany && context.CurrentCompany is not null) parameters.Add(new("company", context.CurrentCompany));
        return [.. parameters];
    }
}

/// <summary>
/// Numera los campos con <c>[NumberSeries]</c> de las filas nuevas (<see cref="IKeyNumbering"/>): toma el código de la serie
/// del campo de la tabla de configuración y, si el campo viene vacío, el siguiente número; si viene escrito, comprueba que la
/// serie admita números manuales. Sin estado: lo comparten todos los contextos.
/// </summary>
public sealed class NumberSeriesKeys : IKeyNumbering
{
    public static readonly NumberSeriesKeys Instance = new();

    // Los números que puso la plataforma al añadir: al guardar no se tratan como escritos a mano.
    private readonly ConditionalWeakTable<TableEntity, Dictionary<string, string>> _assigned = [];

    public void Assign(PlatformDbContext context, TableEntity entity, TableMetadata table)
        => NumberAsync(context, entity, table, testManual: false, CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();

    public Task BeforeInsertAsync(PlatformDbContext context, TableEntity entity, TableMetadata table, CancellationToken cancellationToken)
        => NumberAsync(context, entity, table, testManual: true, cancellationToken);

    private async Task NumberAsync(PlatformDbContext context, TableEntity entity, TableMetadata table, bool testManual, CancellationToken cancellationToken)
    {
        var service = new NumberSeriesService(context);
        foreach (var field in table.BusinessKey.Where(f => f.NumberSeries is not null))
        {
            var numbering = field.NumberSeries!;
            var value = field.GetValue(entity) as string;
            var assigned = _assigned.TryGetValue(entity, out var marks) && marks.TryGetValue(field.Key, out var mark) && mark == value;
            if (assigned) continue;
            var setup = await context.Query(numbering.Setup).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var code = setup is null ? null : numbering.SetupField.GetValue(setup) as string;
            if (string.IsNullOrEmpty(value))
            {
                if (string.IsNullOrEmpty(code))
                    throw new FieldValidationException(field.Property.Name, T("{0} must have a value in {1}: Primary Key=''. It cannot be zero or empty.", numbering.SetupField.Caption, numbering.Setup.Caption));
                var series = await context.Set<NoSeries>().FirstOrDefaultAsync(s => s.Code == code, cancellationToken).ConfigureAwait(false);
                if (series is { DefaultNos: false })
                    throw new FieldValidationException(field.Property.Name, T("{0} must have a value: No. Series {1} does not number new rows by itself (Default Nos.).", field.Caption, code));
                var next = await service.GetNextNoAsync(code, null, cancellationToken).ConfigureAwait(false);
                field.SetValue(entity, next);
                _assigned.AddOrUpdate(entity, new Dictionary<string, string>(marks ?? []) { [field.Key] = next });
            }
            else if (testManual && !string.IsNullOrEmpty(code))
            {
                try
                {
                    await service.TestManualAsync(code, cancellationToken).ConfigureAwait(false);
                }
                catch (PlatformException ex) when (ex is not FieldValidationException)
                {
                    throw new FieldValidationException(field.Property.Name, ex.Message);
                }
            }
        }
    }
}
