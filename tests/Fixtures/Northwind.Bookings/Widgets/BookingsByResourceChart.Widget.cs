using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Bookings;

[Caption("Bookings by resource")]
public class BookingsByResourceChart : ChartWidget<Booking>
{
    protected override void Build(ChartBuilder<Booking> chart) => chart
        .Where(b => b.Date, FilterOperator.DateIs, "ThisWeek").GroupBy(b => b.ResourceCode).Count().Kind(ChartKind.Bar).Icon(Icon.ChartColumn).OpensPage<BookingList>();
}
