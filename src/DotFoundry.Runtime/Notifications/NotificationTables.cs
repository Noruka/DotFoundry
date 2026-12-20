using System.ComponentModel.DataAnnotations;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Runtime.Notifications;

// The users' inboxes and the page notices each user chose not to see again. Both are environment-wide
// (DataPerCompany = false): a message stores the company it was sent from, and opening it switches to that company.
// See docs/sdk/notifications.md.

/// <summary>
/// A message in a user's inbox (<see cref="DotFoundry.Notifications.INotifications"/>): written in the sender's
/// transaction, shown by the bell in the app bar until read, deleted after
/// <see cref="PlatformOptions.NotificationRetentionDays"/> days.
/// </summary>
[Table("user_notification", DataPerCompany = false), Caption("User Notification"), NoChangeLog]
[Index(nameof(UserCode), nameof(EntryNo))]
public class UserNotificationEntry : TableEntity
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    /// <summary>The recipient.</summary>
    [UserCode, MaxLength(50)]
    [Field("user_code"), Caption("User")]
    public string UserCode { get; set; } = string.Empty;

    [MaxLength(DotFoundry.Notifications.UserNotification.MaxMessageLength)]
    [Field("message"), Caption("Message")]
    public string Message { get; set; } = string.Empty;

    [MaxLength(DotFoundry.Notifications.UserNotification.MaxDetailLength)]
    [Field("detail"), Caption("Detail")]
    public string? Detail { get; set; }

    /// <summary>The company it was sent from, where it opens; empty when sent outside a company.</summary>
    [MaxLength(30)]
    [Field("company"), Caption("Company")]
    public string? Company { get; set; }

    /// <summary>The table of the record it is about (its physical name), or empty.</summary>
    [MaxLength(128)]
    [Field("source_table"), Caption("Source Table")]
    public string? SourceTable { get; set; }

    [Field("source_record"), Caption("Source Record")]
    public Guid? SourceRecord { get; set; }

    /// <summary>The page it opens (its name), or empty for the record's card.</summary>
    [MaxLength(250)]
    [Field("page"), Caption("Page")]
    public string? Page { get; set; }

    /// <summary>The list filters, as JSON (field → filter).</summary>
    [Field("filters"), Caption("Filters")]
    public string? Filters { get; set; }

    [Field("sent_at"), Caption("Sent At")]
    public DateTimeOffset SentAt { get; set; }

    /// <summary>Who sent it: a user code, a name, or empty for a process.</summary>
    [MaxLength(100)]
    [Field("sent_by"), Caption("Sent By")]
    public string? SentBy { get; set; }

    [Field("read_at"), Caption("Read At")]
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>
/// A page notice a user chose not to see again ("Don't show again"), by its id. Listed in "My settings", where
/// "Show again" deletes it.
/// </summary>
[Table("hidden_notification", DataPerCompany = false), Caption("Hidden Notification"), NoChangeLog]
public class HiddenNotification : TableEntity
{
    [Key, UserCode, MaxLength(50)]
    [Field("user_code"), Caption("User")]
    public string UserCode { get; set; } = string.Empty;

    [Key, MaxLength(DotFoundry.Notifications.PageNotification.MaxIdLength)]
    [Field("notification_id"), Caption("Notification")]
    public string NotificationId { get; set; } = string.Empty;

    /// <summary>The text of the notice when it was hidden, so the user recognizes it.</summary>
    [MaxLength(500)]
    [Field("message"), Caption("Message")]
    public string Message { get; set; } = string.Empty;

    [Field("hidden_at"), Caption("Hidden At")]
    public DateTimeOffset HiddenAt { get; set; }
}

/// <summary>"Hidden notifications" in "My settings": the notices the user chose not to see again.</summary>
[Page, Caption("Hidden notifications")]
public class HiddenNotificationPart : ListPartPage<HiddenNotification>
{
    protected override void Build(ListBuilder<HiddenNotification> list)
    {
        list.SourceTableView(v => v.Where(n => n.UserCode, "%me"));
        list.Column(n => n.Message);
        list.Column(n => n.HiddenAt).Width(170);
        list.OrderBy(n => n.HiddenAt, descending: true);
    }

    [PageAction("Show again", Icon = Icon.Eye, Promoted = true, Permission = "Delete", Tooltip = "Show these notices again when they apply.")]
    public void ShowAgain(IQueryable<HiddenNotification> selected, ActionContext<HiddenNotification> context)
    {
        foreach (var hidden in selected.ToList()) context.Data.Remove(hidden);
    }
}
