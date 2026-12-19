# Change log

**English** · [Español](../es/sdk/change-log.md)

A change log that is **always on**: every
PostgreSQL table of every extension records what changes, with no configuration. Every committed
change leaves entries in the environment's `dotfoundry.change_log_entry` system table:

| Change | Entries |
|---|---|
| Insert | One per row, without values (the row itself has them). |
| Modify | One per field that changed, with the old and the new value. |
| Delete | One per row, with a snapshot of all its fields in `snapshot` (`jsonb`). |

Each entry records when, who (`user_id`, `user_code`), the origin (`User`, `API client` or `System`, from the session's
claims), the company (empty for a shared table), the table (`schema.table`), the row's `SystemId`, its key as
text (`No=C0001`) and a `transaction_id` shared by a whole save. Values are stored as invariant text: ISO
8601 dates in UTC, decimal point, the member name of an enum. A field that some page renders with
`FieldControl.Password` is recorded as `***`: the fact that it changed is kept, never the value. A table extension field is a
change of the extended row, with the extension's schema in front (`fabrikam_vehicles.rating`).

## It does not affect saving

The interceptor compares the original and current values in memory (no queries), keeps
the entries in the context and only hands them over when the transaction commits; a rolled-back transaction or a failed
save leaves nothing. An in-process memory queue writes them every second with binary `COPY`, on another connection and in
another transaction: if the database does not respond, it retries, and whatever cannot be written (queue full after waiting one
second, or five failed attempts) goes in full to the application log instead of being silently lost. That is why an entry
appears about a second after the save. On a normal host shutdown what is pending is written; if the
process dies abruptly (out of memory, `kill -9`, the server shuts down), whatever was still in the queue is lost, at most
the last second of already committed changes. The log is a history to consult, not an accounting guarantee.

## Excluding something

`[NoChangeLog]` on the table or on a field. It is for what changes all the time or is of no interest:
telemetry, queues, a number series' "last number used". The system tables of that kind (`api_change`, `stored_file`,
the Report Inbox, packages, personalization, diagram layout…) already have it. System columns
(`system_*`) are never logged. On a virtual table, a calculated field or a FlowFilter it does nothing and is `DF0281`.

```csharp
[Table("sensor_reading"), NoChangeLog]          // the whole table excluded
public class SensorReading : TableEntity { … }

[NoChangeLog, Field("last_seen")]               // only this field excluded
public DateTimeOffset LastSeen { get; set; }
```

## Viewing it

The *Change Log Entries* page (Ctrl+K, administration) lists the whole environment, newest first, with
"Open record" and "Deleted record" (the values it had when it was deleted). `card.ChangeLog()` or `list.ChangeLog()` adds to
a page the *Change Log* FactBox with the row's latest changes and a link to the list filtered by it; only on
lists and cards whose table is logged (otherwise `DF0280`). From code, `IChangeLog` is received through injection:

```csharp
public async Task Audit(Customer customer, ActionContext<Customer> context, IChangeLog changeLog)
{
    var history = await changeLog.HistoryAsync(customer, take: 20);   // most recent first
    context.Show("History", string.Join("\n", history.Select(h => $"{h.ChangedAt:g} {h.FieldCaption}: {h.OldValue} → {h.NewValue}")));
}
```

`FlushAsync` writes what is pending right away (for a test or a report that needs it immediately).

## Retention and permissions

*Change Log Setup* stores how many days entries are kept (365 by default; 0, for
ever); a daily job deletes the oldest ones in batches and the "Delete old entries" action does it right away. Entries
cannot be inserted, changed or deleted from the application. `CHANGELOG-VIEW` grants the list and the FactBox; `CHANGELOG-ADMIN`,
also the setup.

## Limits

What does not go through EF Core is not logged: `ExecuteUpdate`/`ExecuteDelete` and direct SQL (the same as the
`OnModify`/`OnDelete` hooks). Neither are virtual tables (security changes will have their own log) nor reads
(the access log is a separate development). The entry's key is a v7 `Guid` (`entry_id`) and not a sequential number: that way no
shared sequence is needed and ordering by key is capture order.
