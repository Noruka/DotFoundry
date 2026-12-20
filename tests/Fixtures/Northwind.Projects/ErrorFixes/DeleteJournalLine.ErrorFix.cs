using DotFoundry.Tables;

namespace Northwind.Projects;

/// <summary>Fixes a journal line that cannot be posted by deleting it (offered next to "Line N has no hours.").</summary>
public class DeleteJournalLine : IErrorFix
{
    public async Task FixAsync(ErrorFixContext context)
    {
        if (await context.RecordAsync<TimeJournalLine>() is { } line)
            context.Data.Remove(line);
    }
}
