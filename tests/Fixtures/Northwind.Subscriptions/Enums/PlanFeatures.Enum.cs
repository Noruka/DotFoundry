using DotFoundry.Tables;

namespace Northwind.Subscriptions;

[Flags]
public enum PlanFeatures
{
    None = 0,
    [Caption("API access")] Api = 1,
    [Caption("Single sign-on")] Sso = 2,
    [Caption("Audit log")] AuditLog = 4,
    [Caption("Priority support")] PrioritySupport = 8,
    [Caption("Custom domain")] CustomDomain = 16,
}
