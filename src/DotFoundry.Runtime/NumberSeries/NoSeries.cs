using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.NumberSeries;

/// <summary>
/// Una serie numérica (15/10/2026): un código que las tablas de configuración guardan
/// (<c>CrmSetup.AccountNos = "ACC"</c>) y del que salen los números de los campos con <c>[NumberSeries]</c>. Los tramos están
/// en <see cref="NoSeriesLine"/>. Por empresa, en el esquema de la plataforma.
/// </summary>
[Table("no_series"), Caption("No. Series")]
public class NoSeries : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    public string Code { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("description"), Caption("Description")]
    public string Description { get; set; } = string.Empty;

    /// <summary>Si la serie numera sola las filas nuevas (sin ella, el número siempre se escribe a mano).</summary>
    [Field("default_nos"), Caption("Default Nos.")]
    public bool DefaultNos { get; set; } = true;

    /// <summary>Si se puede escribir un número a mano en vez de tomar el siguiente.</summary>
    [Field("manual_nos"), Caption("Manual Nos.")]
    public bool ManualNos { get; set; }

    /// <summary>Si los números tienen que salir en orden de fecha (no se puede numerar con una fecha anterior a la última usada).</summary>
    [Field("date_order"), Caption("Date Order")]
    public bool DateOrder { get; set; }

    public override void OnInsert()
    {
        TestField(Code, nameof(Code));
        Code = Code.Trim().ToUpperInvariant();
    }
}

/// <summary>
/// Un tramo de una serie: desde qué fecha vale, de qué número a qué número, de cuánto en cuánto y cuál fue el último.
/// La serie usa el tramo abierto con la fecha de inicio más reciente que no pase de la fecha pedida. «Allow Gaps» hace que
/// el número se confirme aparte, sin esperar a la transacción (puede haber huecos si esta se revierte).
/// </summary>
[Table("no_series_line"), Caption("No. Series Line")]
public class NoSeriesLine : TableEntity
{
    [Key, MaxLength(20)]
    [Field("series_code"), Caption("Series Code")]
    [TableRelation(typeof(NoSeries), OnDelete = RelationDelete.Cascade)]
    public string SeriesCode { get; set; } = string.Empty;

    [Key, AutoIncrement]
    [Field("line_no"), Caption("Line No.")]
    public int LineNo { get; set; }

    [Field("starting_date"), Caption("Starting Date")]
    public DateOnly? StartingDate { get; set; }

    [MaxLength(20)]
    [Field("starting_no"), Caption("Starting No.")]
    public string StartingNo { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("ending_no"), Caption("Ending No.")]
    public string? EndingNo { get; set; }

    [Field("increment_by"), Caption("Increment-by No.")]
    public int IncrementBy { get; set; } = 1;

    /// <summary>Cambia con cada número: fuera del registro de cambios.</summary>
    [MaxLength(20), NoChangeLog]
    [Field("last_no_used"), Caption("Last No. Used")]
    public string? LastNoUsed { get; set; }

    [NoChangeLog]
    [Field("last_date_used"), Caption("Last Date Used")]
    public DateOnly? LastDateUsed { get; set; }

    [Field("open"), Caption("Open")]
    public bool Open { get; set; } = true;

    [Field("allow_gaps"), Caption("Allow Gaps in Nos.")]
    public bool AllowGaps { get; set; }

    public override void OnInsert() => Check();

    public override void OnModify() => Check();

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(StartingNo) or nameof(EndingNo) or nameof(LastNoUsed):
                var value = (string?)GetType().GetProperty(fieldName)!.GetValue(this);
                if (!string.IsNullOrEmpty(value) && !NumberText.HasNumber(value))
                    throw new FieldValidationException(fieldName, T("{0} must contain a number.", value));
                break;
            case nameof(IncrementBy) when IncrementBy < 1:
                throw new FieldValidationException(nameof(IncrementBy), T("Increment-by No. must be at least 1."));
        }
    }

    private void Check()
    {
        TestField(StartingNo, nameof(StartingNo));
        if (!NumberText.HasNumber(StartingNo))
            throw new FieldValidationException(nameof(StartingNo), T("{0} must contain a number.", StartingNo));
        if (IncrementBy < 1)
            throw new FieldValidationException(nameof(IncrementBy), T("Increment-by No. must be at least 1."));
        if (!string.IsNullOrEmpty(EndingNo) && NumberText.Compare(StartingNo, EndingNo) > 0)
            throw new FieldValidationException(nameof(EndingNo), T("Ending No. {0} is lower than Starting No. {1}.", EndingNo, StartingNo));
    }
}

/// <summary>Series relacionadas con otra, para elegir entre ellas al numerar (la serie de facturas de exportación junto a la normal).</summary>
[Table("no_series_relationship"), Caption("No. Series Relationship")]
public class NoSeriesRelationship : TableEntity
{
    [Key, MaxLength(20)]
    [Field("code"), Caption("Code")]
    [TableRelation(typeof(NoSeries), OnDelete = RelationDelete.Cascade)]
    public string Code { get; set; } = string.Empty;

    [Key, MaxLength(20)]
    [Field("series_code"), Caption("Series Code")]
    [TableRelation(typeof(NoSeries), DisplayField = nameof(NoSeries.Description))]
    public string SeriesCode { get; set; } = string.Empty;
}

[Page(UsageCategory.Administration), Caption("No. Series")]
public class NoSeriesList : ListPage<NoSeries>
{
    protected override void Build(ListBuilder<NoSeries> list)
    {
        list.Column(s => s.Code).Width(140);
        list.Column(s => s.Description);
        list.Column(s => s.DefaultNos).Width(120);
        list.Column(s => s.ManualNos).Width(120);
        list.Column(s => s.DateOrder).Width(120);
        list.CardPage<NoSeriesCard>();
        list.OrderBy(s => s.Code);
    }
}

[Page, Caption("No. Series Card")]
public class NoSeriesCard : CardPage<NoSeries>
{
    protected override void Build(CardBuilder<NoSeries> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.Code);
            g.Field(s => s.Description);
            g.Field(s => s.DefaultNos);
            g.Field(s => s.ManualNos);
            g.Field(s => s.DateOrder);
        });
        card.Part<NoSeriesLinesPart>().Caption("Lines").Link<NoSeriesLine>(l => l.SeriesCode, s => s.Code);
        card.Part<NoSeriesRelationshipsPart>().Caption("Relationships").Link<NoSeriesRelationship>(r => r.Code, s => s.Code);
    }
}

[Page(DelayedInsert = true), Caption("No. Series Lines")]
public class NoSeriesLinesPart : ListPartPage<NoSeriesLine>
{
    protected override void Build(ListBuilder<NoSeriesLine> list)
    {
        list.Column(l => l.StartingDate).Width(140);
        list.Column(l => l.StartingNo).Width(140);
        list.Column(l => l.EndingNo).Width(140);
        list.Column(l => l.IncrementBy).Width(110);
        list.Column(l => l.LastNoUsed).Width(140);
        list.Column(l => l.LastDateUsed).Width(140);
        list.Column(l => l.Open).Width(90);
        list.Column(l => l.AllowGaps).Width(110);
        list.OrderBy(l => l.StartingDate);
    }
}

[Page(DelayedInsert = true), Caption("No. Series Relationships")]
public class NoSeriesRelationshipsPart : ListPartPage<NoSeriesRelationship>
{
    protected override void Build(ListBuilder<NoSeriesRelationship> list)
    {
        list.Column(r => r.SeriesCode);
        list.OrderBy(r => r.SeriesCode);
    }
}
