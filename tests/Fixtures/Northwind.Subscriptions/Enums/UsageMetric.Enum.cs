using DotFoundry.Tables;

namespace Northwind.Subscriptions;

public enum UsageMetric
{
    [Caption("API calls")] ApiCalls,
    [Caption("Storage (GB)")] StorageGb,
    [Caption("Extra seats")] ExtraSeats,
}
