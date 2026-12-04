using DotFoundry.Jobs;

namespace Northwind.Bookings;

[Job("mark-no-shows", Caption = "Mark no-shows", Cron = "0 * * * *")]
public sealed class MarkNoShowsJob(TimeProvider clock) : IJob
{
    public async Task RunAsync(JobContext context)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var time = TimeOnly.FromDateTime(now);
        foreach (var booking in context.Data.Query<Booking>().Where(b => b.Status == BookingStatus.Confirmed && (b.Date < today || (b.Date == today && b.EndTime < time))))
            booking.SetStatus(BookingStatus.NoShow);
        await context.Data.SaveChangesAsync(context.CancellationToken);
    }
}
