using DotFoundry.Tables;

namespace Northwind.Bookings;

[Flags]
public enum Weekdays
{
    None = 0,
    [Caption("Mon")] Monday = 1,
    [Caption("Tue")] Tuesday = 2,
    [Caption("Wed")] Wednesday = 4,
    [Caption("Thu")] Thursday = 8,
    [Caption("Fri")] Friday = 16,
    [Caption("Sat")] Saturday = 32,
    [Caption("Sun")] Sunday = 64,
}
