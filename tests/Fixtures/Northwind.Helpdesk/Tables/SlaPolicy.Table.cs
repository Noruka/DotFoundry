using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Helpdesk;

/// <summary>Service level agreement: first-response and resolution hours per support tier and priority.</summary>
[Table("sla_policy"), Caption("SLA Policy")]
public class SlaPolicy : TableEntity, IValidations<SlaPolicy>
{
    [Key]
    [Field("tier"), Caption("Support Tier")]
    public SupportTier Tier { get; set; }

    [Key]
    [Field("priority"), Caption("Priority")]
    public TicketPriority Priority { get; set; }

    [Field("first_response_hours"), Caption("First Response (h)")]
    public int FirstResponseHours { get; set; } = 8;

    [Field("resolution_hours"), Caption("Resolution (h)")]
    public int ResolutionHours { get; set; } = 48;

    public static void Validations(ValidationBuilder<SlaPolicy> v)
    {
        v.RuleFor(x => x.FirstResponseHours).GreaterThan(0).WithMessage(T("The hours must be greater than zero."));
        v.RuleFor(x => x.ResolutionHours).GreaterThan(0).WithMessage(T("The hours must be greater than zero."))
            .Must((x, hours) => hours >= x.FirstResponseHours).WithMessage(T("The resolution time cannot be shorter than the first response."))
            .DependsOn(x => x.FirstResponseHours);
    }
}
