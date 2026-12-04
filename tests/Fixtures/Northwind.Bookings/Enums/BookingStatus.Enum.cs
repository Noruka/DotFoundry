using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

public enum BookingStatus
{
    [Style(FieldStyle.Ambiguous)] Requested,
    [Style(FieldStyle.StandardAccent)] Confirmed,
    [Caption("Checked in"), Style(FieldStyle.Strong)] CheckedIn,
    [Style(FieldStyle.Favorable)] Completed,
    [Style(FieldStyle.Subordinate)] Cancelled,
    [Caption("No-show"), Style(FieldStyle.Unfavorable)] NoShow,
}
