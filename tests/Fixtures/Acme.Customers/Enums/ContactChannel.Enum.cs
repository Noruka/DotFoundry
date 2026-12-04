using DotFoundry.Tables;

namespace Acme.Customers;

/// <summary>A [Flags] enum is stored as an integer and edited with a multi-select.</summary>
[Flags]
public enum ContactChannel
{
    None = 0,
    [Caption("E-mail")] Email = 1,
    Phone = 2,
    Post = 4,
    [Caption("SMS")] Sms = 8,
}
