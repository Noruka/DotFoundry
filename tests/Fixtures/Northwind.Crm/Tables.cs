using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Crm;

/// <summary>Tipo de cuenta; el estilo de cada valor la pinta como insignia en listas, fichas y diagramas.</summary>
public enum AccountType
{
    [Caption("Prospect"), Style(FieldStyle.Ambiguous)] Prospect,
    [Caption("Customer"), Style(FieldStyle.Favorable)] Customer,
    [Caption("Partner"), Style(FieldStyle.StandardAccent)] Partner,
    [Caption("Former customer"), Style(FieldStyle.Subordinate)] Former,
}

public enum Industry
{
    Software,
    Retail,
    Manufacturing,
    Healthcare,
    Education,
    [Caption("Financial services")] Finance,
    Other,
}

/// <summary>Etapas del embudo de ventas. <see cref="Won"/> y <see cref="Lost"/> cierran la oportunidad.</summary>
public enum OpportunityStage
{
    [Style(FieldStyle.Subordinate)] Lead,
    [Style(FieldStyle.Ambiguous)] Qualified,
    [Style(FieldStyle.StandardAccent)] Proposal,
    [Style(FieldStyle.Attention)] Negotiation,
    [Style(FieldStyle.Favorable)] Won,
    [Style(FieldStyle.Unfavorable)] Lost,
}

/// <summary>Con qué se relaciona una actividad además de su cuenta: elige la tabla del <see cref="Activity.RelatedNo"/>.</summary>
public enum ActivityRelatedType
{
    None,
    Account,
    Opportunity,
}

public enum ActivityType
{
    Call,
    [Caption("E-mail")] Email,
    Meeting,
    Task,
    Note,
}

/// <summary>
/// Una cuenta (empresa cliente o potencial). La cuenta madre (<see cref="ParentNo"/>) es una relación con la propia tabla:
/// el diagrama de jerarquía la pinta como árbol. Los totales del embudo son campos calculados sobre las oportunidades.
/// </summary>
[Table("account"), Caption("Account")]
public class Account : TableEntity
{
    /// <summary>Lo numera la serie de «Account Nos.» de la configuración del CRM (o se escribe, si la serie lo admite).</summary>
    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    [NumberSeries(typeof(CrmSetup), nameof(CrmSetup.AccountNos))]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [Field("type"), Caption("Type")]
    public AccountType Type { get; set; } = AccountType.Prospect;

    [Field("industry"), Caption("Industry")]
    public Industry Industry { get; set; } = Industry.Other;

    [MaxLength(20)]
    [Field("parent_no"), Caption("Parent Account")]
    [TableRelation(typeof(Account), DisplayField = nameof(Name), OnDelete = RelationDelete.SetNull)]
    public string? ParentNo { get; set; }

    [MaxLength(80)]
    [Field("email"), Caption("E-Mail")]
    public string? Email { get; set; }

    [MaxLength(30)]
    [Field("phone"), Caption("Phone")]
    public string? Phone { get; set; }

    [MaxLength(120)]
    [Field("website"), Caption("Website")]
    public string? Website { get; set; }

    [MaxLength(60)]
    [Field("city"), Caption("City")]
    public string? City { get; set; }

    [MaxLength(2)]
    [Field("country"), Caption("Country")]
    public string? Country { get; set; }

    [MaxLength(80)]
    [Field("owner"), Caption("Account Owner")]
    public string? Owner { get; set; }

    [Field("employees"), Caption("Employees")]
    public int Employees { get; set; }

    /// <summary>
    /// Atributos libres que trae otro sistema (un campo JSON, columna <c>jsonb</c>): se filtran por clave en la dirección
    /// (<c>?Attributes/segment=SMB</c>), en el código y en la API (<c>$filter=attributes/segment eq 'SMB'</c>).
    /// </summary>
    [Field("attributes"), Caption("Attributes")]
    public System.Text.Json.JsonDocument? Attributes { get; set; }

    [Field("annual_revenue"), Caption("Annual Revenue")]
    public decimal AnnualRevenue { get; set; }

    [Field("rating"), Caption("Rating")]
    public int Rating { get; set; }

    [MaxLength(200)]
    [Field("tags"), Caption("Tags")]
    public string? Tags { get; set; }

    [Field("notes"), Caption("Notes")]
    public string? Notes { get; set; }

    // ---- Calculados sobre las oportunidades y actividades (FlowFields) ----

    [Field("open_pipeline"), Caption("Open Pipeline")]
    [FlowField(FlowMethod.Sum, typeof(Opportunity), nameof(Opportunity.Amount))]
    [FlowFilter(nameof(Opportunity.AccountNo), Field = nameof(No))]
    [FlowFilter(nameof(Opportunity.Closed), Const = false)]
    public decimal OpenPipeline { get; set; }

    [Field("won_amount"), Caption("Won Amount")]
    [FlowField(FlowMethod.Sum, typeof(Opportunity), nameof(Opportunity.Amount))]
    [FlowFilter(nameof(Opportunity.AccountNo), Field = nameof(No))]
    [FlowFilter(nameof(Opportunity.Stage), Const = nameof(OpportunityStage.Won))]
    public decimal WonAmount { get; set; }

    [Field("opportunity_count"), Caption("Opportunities")]
    [FlowField(FlowMethod.Count, typeof(Opportunity))]
    [FlowFilter(nameof(Opportunity.AccountNo), Field = nameof(No))]
    public int OpportunityCount { get; set; }

    [Field("has_open_opportunities"), Caption("Open Deals")]
    [FlowField(FlowMethod.Exist, typeof(Opportunity))]
    [FlowFilter(nameof(Opportunity.AccountNo), Field = nameof(No))]
    [FlowFilter(nameof(Opportunity.Closed), Const = false)]
    public bool HasOpenOpportunities { get; set; }

    [Field("average_deal"), Caption("Average Deal")]
    [FlowField(FlowMethod.Average, typeof(Opportunity), nameof(Opportunity.Amount))]
    [FlowFilter(nameof(Opportunity.AccountNo), Field = nameof(No))]
    public decimal? AverageDeal { get; set; }

    [Field("last_activity"), Caption("Last Activity")]
    [FlowField(FlowMethod.Max, typeof(Activity), nameof(Activity.Date))]
    [FlowFilter(nameof(Activity.AccountNo), Field = nameof(No))]
    public DateOnly? LastActivity { get; set; }

    [MaxLength(100)]
    [Field("parent_name"), Caption("Parent Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Name))]
    [FlowFilter(nameof(No), Field = nameof(ParentNo))]
    public string? ParentName { get; set; }

    public override void OnInsert()
    {
        TestField(No, nameof(No));
        TestField(Name, nameof(Name));
    }

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(ParentNo) when ParentNo == No:
                throw new FieldValidationException(nameof(ParentNo), T("An account cannot be its own parent."));
            case nameof(Country) when Country is { Length: > 0 }:
                if (Country.Length != 2 || !Country.All(char.IsLetter))
                    throw new FieldValidationException(nameof(Country), T("Use the two-letter ISO code (ES, FR, US…)."));
                Country = Country.ToUpperInvariant();
                break;
            case nameof(Employees) when Employees < 0:
                throw new FieldValidationException(nameof(Employees), T("The number of employees cannot be negative."));
        }
    }
}

/// <summary>Persona de contacto. Numerada por PostgreSQL (<c>[AutoIncrement]</c>); puede no tener cuenta (un lead suelto).</summary>
[Table("contact"), Caption("Contact")]
public class Contact : TableEntity
{
    [Key, AutoIncrement]
    [Field("no"), Caption("No.")]
    public int No { get; set; }

    [MaxLength(100)]
    [Field("name"), Caption("Name")]
    public string Name { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name), OnDelete = RelationDelete.SetNull)]
    public string? AccountNo { get; set; }

    [MaxLength(60)]
    [Field("job_title"), Caption("Job Title")]
    public string? JobTitle { get; set; }

    [MaxLength(80)]
    [Field("email"), Caption("E-Mail")]
    public string? Email { get; set; }

    [MaxLength(30)]
    [Field("phone"), Caption("Phone")]
    public string? Phone { get; set; }

    [Field("decision_maker"), Caption("Decision Maker")]
    public bool DecisionMaker { get; set; }

    [Field("opted_out"), Caption("Opted Out")]
    public bool OptedOut { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Account.Name))]
    [FlowFilter(nameof(Account.No), Field = nameof(AccountNo))]
    public string? AccountName { get; set; }

    public override void OnInsert() => TestField(Name, nameof(Name));

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Email) && Email is { Length: > 0 } && !Email.Contains('@'))
            throw new FieldValidationException(nameof(Email), T("That does not look like an e-mail address."));
    }
}

/// <summary>
/// Una oportunidad de venta. La probabilidad sigue a la etapa al validarla y el importe ponderado se recalcula en
/// <see cref="OnValidate"/>; ganarla o perderla la cierra (acciones de la página y evento de integración <see cref="OpportunityWon"/>).
/// </summary>
[Table("opportunity"), Caption("Opportunity")]
public class Opportunity : TableEntity
{
    [Key, MaxLength(20)]
    [Field("no"), Caption("No.")]
    [NumberSeries(typeof(CrmSetup), nameof(CrmSetup.OpportunityNos))]
    public string No { get; set; } = string.Empty;

    [MaxLength(100)]
    [Field("title"), Caption("Title")]
    public string Title { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name))]
    public string AccountNo { get; set; } = string.Empty;

    // Solo los contactos de la cuenta de la oportunidad: el desplegable los filtra y guardar otro falla.
    [Field("contact_no"), Caption("Contact No.")]
    [TableRelation(typeof(Contact), DisplayField = nameof(Contact.Name), OnDelete = RelationDelete.SetNull, Filter = "AccountNo=FIELD(AccountNo)")]
    public int? ContactNo { get; set; }

    [Field("stage"), Caption("Stage")]
    public OpportunityStage Stage { get; set; } = OpportunityStage.Lead;

    [Field("amount"), Caption("Amount")]
    public decimal Amount { get; set; }

    [Field("probability"), Caption("Probability %")]
    public int Probability { get; set; } = 10;

    [Field("weighted_amount"), Caption("Weighted Amount")]
    public decimal WeightedAmount { get; set; }

    [Field("expected_close"), Caption("Expected Close")]
    public DateOnly? ExpectedClose { get; set; }

    [Field("closed"), Caption("Closed")]
    public bool Closed { get; set; }

    [Field("closed_on"), Caption("Closed On")]
    public DateOnly? ClosedOn { get; set; }

    /// <summary>Si sigue abierta y su cierre previsto ya pasó (para pintarla en rojo; en una consulta, <c>ExpectedClose "..t-1D"</c>).</summary>
    public bool IsOverdue(DateOnly today) => !Closed && ExpectedClose < today;

    /// <summary>La marca que ponía un job diario (15/10/2026): la columna se borra con <c>[Obsoleted(Removed)]</c>.</summary>
    [Field("overdue"), Obsoleted(ObsoleteState.Removed, "Filter ExpectedClose with ..t-1D.")]
    public bool OverdueColumn { get; set; }

    [MaxLength(80)]
    [Field("owner"), Caption("Owner")]
    public string? Owner { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Account.Name))]
    [FlowFilter(nameof(Account.No), Field = nameof(AccountNo))]
    public string? AccountName { get; set; }

    [Field("activity_count"), Caption("Activities")]
    [FlowField(FlowMethod.Count, typeof(Activity))]
    [FlowFilter(nameof(Activity.OpportunityNo), Field = nameof(No))]
    public int ActivityCount { get; set; }

    /// <summary>Probabilidad por defecto de cada etapa, como la tabla de etapas de un CRM.</summary>
    public static int DefaultProbability(OpportunityStage stage) => stage switch
    {
        OpportunityStage.Lead => 10,
        OpportunityStage.Qualified => 25,
        OpportunityStage.Proposal => 50,
        OpportunityStage.Negotiation => 75,
        OpportunityStage.Won => 100,
        _ => 0,
    };

    /// <summary>Lleva la oportunidad a una etapa y deja coherentes la probabilidad, el cierre y el ponderado.</summary>
    public void MoveTo(OpportunityStage stage, DateOnly today)
    {
        Stage = stage;
        Probability = DefaultProbability(stage);
        Closed = stage is OpportunityStage.Won or OpportunityStage.Lost;
        ClosedOn = Closed ? today : null;
        Recalculate();
    }

    public void Recalculate() => WeightedAmount = Math.Round(Amount * Probability / 100m, 2);

    public override void OnInsert()
    {
        TestField(No, nameof(No));
        TestField(AccountNo, nameof(AccountNo));
        Recalculate();
    }

    public override void OnModify() => Recalculate();

    public override void OnValidate(string fieldName)
    {
        switch (fieldName)
        {
            case nameof(Amount) when Amount < 0:
                throw new FieldValidationException(nameof(Amount), T("The amount cannot be negative."));
            case nameof(Probability) when Probability is < 0 or > 100:
                throw new FieldValidationException(nameof(Probability), T("The probability goes from 0 to 100."));
            case nameof(Stage):
                MoveTo(Stage, DateOnly.FromDateTime(DateTime.UtcNow));
                break;
        }
        Recalculate();
    }
}

/// <summary>
/// Lo que pide «Mark as lost» antes de cerrar: las opciones de la acción, una tabla virtual sin origen que la UI pide en un
/// diálogo y la API recibe como parámetros (<c>DotFoundry.markLost</c> con <c>{"closedOn": "…"}</c>).
/// </summary>
[Table("lose_options", Type = TableType.Virtual), Caption("Mark as Lost")]
public class LoseOptions : TableEntity
{
    [Field("closed_on"), Caption("Closed On")]
    public DateOnly ClosedOn { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(ClosedOn) && ClosedOn > DateOnly.FromDateTime(DateTime.UtcNow))
            throw new FieldValidationException(nameof(ClosedOn), T("The close date cannot be in the future."));
    }
}

/// <summary>Una actividad (llamada, reunión, tarea…) sobre una cuenta y, opcionalmente, una oportunidad. Se crean en línea.</summary>
[Table("activity"), Caption("Activity")]
public class Activity : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [MaxLength(20)]
    [Field("account_no"), Caption("Account No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name), OnDelete = RelationDelete.Cascade)]
    public string AccountNo { get; set; } = string.Empty;

    [MaxLength(20)]
    [Field("opportunity_no"), Caption("Opportunity No.")]
    [TableRelation(typeof(Opportunity), DisplayField = nameof(Opportunity.Title), OnDelete = RelationDelete.SetNull)]
    public string? OpportunityNo { get; set; }

    [Field("type"), Caption("Type")]
    public ActivityType Type { get; set; } = ActivityType.Call;

    [Field("related_type"), Caption("Related To")]
    public ActivityRelatedType RelatedType { get; set; }

    // Una relación condicional: según RelatedType, una cuenta o una oportunidad abierta; con None, ninguna (no hay
    // desplegable y no se comprueba). No es una clave foránea: la comprueba la plataforma al validar y al guardar.
    [MaxLength(20)]
    [Field("related_no"), Caption("Related No.")]
    [TableRelation(typeof(Account), DisplayField = nameof(Account.Name), When = "RelatedType=Account")]
    [TableRelation(typeof(Opportunity), DisplayField = nameof(Opportunity.Title), When = "RelatedType=Opportunity", Filter = "Closed=No")]
    public string? RelatedNo { get; set; }

    [MaxLength(120)]
    [Field("subject"), Caption("Subject")]
    public string Subject { get; set; } = string.Empty;

    [Field("date"), Caption("Date")]
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow);

    [Field("done"), Caption("Done")]
    public bool Done { get; set; }

    [MaxLength(80)]
    [Field("owner"), Caption("Owner")]
    public string? Owner { get; set; }

    [MaxLength(100)]
    [Field("account_name"), Caption("Account Name")]
    [FlowField(FlowMethod.Lookup, typeof(Account), nameof(Account.Name))]
    [FlowFilter(nameof(Account.No), Field = nameof(AccountNo))]
    public string? AccountName { get; set; }

    public override void OnInsert()
    {
        TestField(AccountNo, nameof(AccountNo));
        TestField(Subject, nameof(Subject));
    }
}

/// <summary>
/// Configuración del CRM, una sola fila por empresa: las series que numeran
/// cuentas y oportunidades y los valores por defecto de una oportunidad nueva. Se edita en <c>/crm-setup</c>.
/// </summary>
[Table("crm_setup"), Caption("CRM Setup")]
public class CrmSetup : SetupTable
{
    [MaxLength(20)]
    [Field("account_nos"), Caption("Account Nos.")]
    [NoSeriesCode]
    public string? AccountNos { get; set; }

    [MaxLength(20)]
    [Field("opportunity_nos"), Caption("Opportunity Nos.")]
    [NoSeriesCode]
    public string? OpportunityNos { get; set; }

    /// <summary>Meses hasta el cierre previsto de una oportunidad nueva.</summary>
    [Field("default_close_months"), Caption("Default Close (months)")]
    public int DefaultCloseMonths { get; set; } = 1;

    /// <summary>El buzón de correo del entorno desde el que escribe el CRM (03/12/2026); vacío, el de por defecto.</summary>
    [MaxLength(20), DotFoundry.Email.EmailAccountCode]
    [Field("email_account"), Caption("Email Account")]
    public string? EmailAccount { get; set; }

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(DefaultCloseMonths) && DefaultCloseMonths < 1)
            throw new FieldValidationException(nameof(DefaultCloseMonths), T("An opportunity closes at least one month ahead."));
    }
}
