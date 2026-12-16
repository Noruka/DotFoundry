using System.Text;
using System.Text.Json;
using DotFoundry.Data;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.ChangeLog;

// The change log in the UI, *Change Log Entries* and *Change Log Setup*: the environment-wide list, the read-only entry
// card and the retention setup. The FactBox for a card or list that declares ChangeLog() is DotFoundry.UI/Pages/ChangeLogBox.

[Page(UsageCategory.Administration), Caption("Change Log Entries")]
public class ChangeLogEntryList : ListPage<ChangeLogEntry>
{
    protected override void Build(ListBuilder<ChangeLogEntry> list)
    {
        list.Column(e => e.ChangedAt).Width(180);
        list.Column(e => e.UserCode).Width(130);
        list.Column(e => e.Origin).Width(110);
        list.Column(e => e.Company).Width(130);
        list.Column(e => e.TableName).Width(220);
        list.Column(e => e.PrimaryKey).Width(200);
        list.Column(e => e.TypeOfChange).Width(130);
        list.Column(e => e.FieldName).Width(180);
        list.Column(e => e.OldValue).Width(240);
        list.Column(e => e.NewValue).Width(240);
        list.FilterField(e => e.RecordId);
        list.FilterField(e => e.TransactionId);
        list.CardPage<ChangeLogEntryCard>();
        list.OrderBy(e => e.ChangedAt, descending: true);
        list.Paging(PagingMode.InfiniteScroll);
    }

    [PageAction("Open record", Icon = Icon.ExternalLink, Promoted = true, Area = ActionArea.Navigation, Enabled = nameof(CanOpen),
        Tooltip = "Opens the card of the changed record.")]
    public void Open(ChangeLogEntry entry, ActionContext<ChangeLogEntry> context, ChangeLogService changeLog)
        => ChangeLogActions.OpenRecord(entry, context, changeLog.Model);

    [PageAction("Deleted record", Icon = Icon.FileX, Area = ActionArea.Related, Enabled = nameof(IsDeletion),
        Tooltip = "Shows the values the record had when it was deleted.")]
    public void Deleted(ChangeLogEntry entry, ActionContext<ChangeLogEntry> context, ChangeLogService changeLog)
        => ChangeLogActions.ShowSnapshot(entry, context, changeLog.Model);

    public bool CanOpen(ChangeLogEntry entry) => entry.TypeOfChange != ChangeLogType.Deletion;
    public bool IsDeletion(ChangeLogEntry entry) => entry.TypeOfChange == ChangeLogType.Deletion;
}

[Page, Caption("Change Log Entry")]
public class ChangeLogEntryCard : CardPage<ChangeLogEntry>
{
    protected override void Build(CardBuilder<ChangeLogEntry> card)
    {
        card.Editable(_ => false, "Change log entries cannot be changed.");
        card.Group("General", g =>
        {
            g.Field(e => e.ChangedAt);
            g.Field(e => e.TypeOfChange);
            g.Field(e => e.TableName);
            g.Field(e => e.PrimaryKey);
            g.Field(e => e.Company);
            g.Field(e => e.FieldName);
            g.Field(e => e.OldValue).FullWidth();
            g.Field(e => e.NewValue).FullWidth();
        });
        card.Group("Origin", g =>
        {
            g.Field(e => e.UserCode);
            g.Field(e => e.UserId);
            g.Field(e => e.Origin);
            g.Field(e => e.RecordId);
            g.Field(e => e.TransactionId);
            g.Field(e => e.EntryId);
        });
    }

    [PageAction("Open record", Icon = Icon.ExternalLink, Promoted = true, Area = ActionArea.Navigation, Enabled = nameof(CanOpen),
        Tooltip = "Opens the card of the changed record.")]
    public void Open(ChangeLogEntry entry, ActionContext<ChangeLogEntry> context, ChangeLogService changeLog)
        => ChangeLogActions.OpenRecord(entry, context, changeLog.Model);

    [PageAction("Deleted record", Icon = Icon.FileX, Promoted = true, Area = ActionArea.Related, Enabled = nameof(IsDeletion),
        Tooltip = "Shows the values the record had when it was deleted.")]
    public void Deleted(ChangeLogEntry entry, ActionContext<ChangeLogEntry> context, ChangeLogService changeLog)
        => ChangeLogActions.ShowSnapshot(entry, context, changeLog.Model);

    public bool CanOpen(ChangeLogEntry entry) => entry.TypeOfChange != ChangeLogType.Deletion;
    public bool IsDeletion(ChangeLogEntry entry) => entry.TypeOfChange == ChangeLogType.Deletion;
}

[Page(UsageCategory.Administration), Caption("Change Log Setup")]
public class ChangeLogSetupCard : SetupPage<ChangeLogSetup>
{
    protected override void Build(CardBuilder<ChangeLogSetup> card)
    {
        card.Group("General", g =>
        {
            g.Field(s => s.RetentionDays).Help("Entries older than this are deleted every night. 0 keeps them forever. Every change to every table is always logged; a table or field is left out only by its developer, with [NoChangeLog].");
        });
    }

    [PageAction("Delete old entries", Icon = Icon.Trash2, Promoted = true, Destructive = true,
        Confirm = "Deletes now the entries older than the retention period. They cannot be recovered.")]
    public async Task DeleteOld(ChangeLogSetup setup, ActionContext<ChangeLogSetup> context, ChangeLogService changeLog, CancellationToken cancellationToken)
    {
        if (setup.RetentionDays <= 0)
        {
            context.Message(T("The retention period is 0: entries are kept forever."));
            return;
        }
        var removed = await changeLog.DeleteOlderThanAsync(setup.RetentionDays, cancellationToken);
        context.Message(T("{0} entries deleted.", removed));
    }

    [PageAction("Change Log Entries", Icon = Icon.History, Area = ActionArea.Navigation)]
    public void Entries(ActionContext<ChangeLogSetup> context) => context.Open<ChangeLogEntryList>();
}

internal static class ChangeLogActions
{
    /// <summary>Opens the card of the changed row: the one its list opens, or the table's first card.</summary>
    public static void OpenRecord(ChangeLogEntry entry, ActionContext context, MetadataModel model)
    {
        var table = model.Tables.FirstOrDefault(t => t.QualifiedName == entry.TableName && !t.IsExtension)
            ?? throw new PlatformException(T("The table {0} is no longer installed.", entry.TableName));
        var cards = model.Pages.Where(p => p.Kind == PageKind.Card && p.Table == table && !p.IsPublic).ToList();
        var fromList = model.Pages.Where(p => p.Kind == PageKind.List && p.Table == table).Select(p => p.Layout.CardPageType).FirstOrDefault(t => t is not null);
        var card = cards.FirstOrDefault(p => p.ClrType == fromList) ?? cards.FirstOrDefault()
            ?? throw new PlatformException(T("The table {0} has no card page.", entry.TableName));
        context.Open(card.ClrType, entry.RecordId);
    }

    /// <summary>The row's values when it was deleted, one per line with the field caption if the field still exists.</summary>
    public static void ShowSnapshot(ChangeLogEntry entry, ActionContext context, MetadataModel model)
    {
        if (entry.Snapshot is null)
        {
            context.Message(T("This entry has no record values."));
            return;
        }
        var table = model.Tables.FirstOrDefault(t => t.QualifiedName == entry.TableName && !t.IsExtension);
        var text = new StringBuilder();
        foreach (var property in entry.Snapshot.RootElement.EnumerateObject())
        {
            var caption = table is null ? null : ChangeLogValues.FindField(table, property.Name)?.Caption;
            var value = property.Value.ValueKind == JsonValueKind.Null ? string.Empty : property.Value.ToString();
            text.Append(caption ?? property.Name).Append(": ").AppendLine(value);
        }
        context.Show(T("Deleted record · {0} {1}", entry.TableName, entry.PrimaryKey), text.ToString().TrimEnd());
    }
}

/// <summary>View the change log: the list, the entry card and the FactBox of the pages that show it.</summary>
[PermissionSet("CHANGELOG-VIEW", "View the change log")]
public sealed class ChangeLogViewPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<ChangeLogEntry>(TablePermission.Read)
        .Page<ChangeLogEntryList>()
        .Page<ChangeLogEntryCard>();
}

/// <summary>Besides viewing it, configure retention and delete old entries.</summary>
[PermissionSet("CHANGELOG-ADMIN", "Change log setup")]
public sealed class ChangeLogAdminPermissions : PermissionSetDefinition
{
    protected override void Build(PermissionSetBuilder permissions) => permissions
        .Table<ChangeLogEntry>(TablePermission.Read)
        .Table<ChangeLogSetup>(TablePermission.All)
        .Page<ChangeLogEntryList>()
        .Page<ChangeLogEntryCard>()
        .Page<ChangeLogSetupCard>();
}
