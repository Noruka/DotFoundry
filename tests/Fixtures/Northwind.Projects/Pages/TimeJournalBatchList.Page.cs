using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

[Page(UsageCategory.Lists, DelayedInsert = true), Caption("Time Journal Batches")]
public class TimeJournalBatchList : ListPage<TimeJournalBatch>
{
    protected override void Build(ListBuilder<TimeJournalBatch> list)
    {
        list.Column(b => b.Name).Width(160);
        list.Column(b => b.Description);
    }
}
