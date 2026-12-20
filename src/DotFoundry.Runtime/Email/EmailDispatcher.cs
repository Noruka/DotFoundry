using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MimeKit;
using DotFoundry.Data;
using DotFoundry.Email;
using DotFoundry.Events;
using DotFoundry.Runtime.Environments;
using DotFoundry.Runtime.Extensibility;
using DotFoundry.Runtime.Storage;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Email;

/// <summary>What one outbox pass did in an environment.</summary>
public sealed record EmailDispatchResult(int Sent, int Retried, int Failed);

/// <summary>
/// Sends the outbox: every <see cref="EmailOptions.Interval"/>, and right away when a new email is committed
/// (<see cref="Wake"/>), it goes through the environments and sends queued emails whose time has come. It takes them with
/// <c>FOR UPDATE SKIP LOCKED</c> and moves them to <see cref="EmailStatus.Sending"/> in a short transaction, so two host
/// instances never send the same one; it honors each account's per-minute maximum and leaves emails of a disabled account
/// in the queue without spending attempts. A transient failure goes back to the queue with increasing delay
/// (<see cref="EmailRetries"/>) up to the attempts in <see cref="EmailSetup"/>; a permanent one marks it as failed. An
/// email stuck in sending (the process crashed) goes back to the queue after <see cref="EmailOptions.StuckAfter"/>: in the
/// worst case it is sent twice, which is better than losing it.
/// </summary>
public sealed class EmailDispatcher(EnvironmentRegistry registry, IServiceScopeFactory scopes, EmailOptions options, IEnumerable<IEmailConnector> connectors,
    FileStores stores, TimeProvider time, ILogger<EmailDispatcher> logger) : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Dictionary<EmailConnector, IEmailConnector> _connectors = connectors.ToDictionary(c => c.Kind);

    /// <summary>Wakes the sender (a new email was committed): it does not wait for the next pass.</summary>
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(options.Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Sending the email outbox failed.");
            }
        }
    }

    /// <summary>One pass over the control plane (the instance's own emails) and all environments.</summary>
    public async Task<EmailDispatchResult> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var total = new EmailDispatchResult(0, 0, 0);
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane).Prepend(registry.ControlPlane))
        {
            try
            {
                var result = await RunAsync(environment, cancellationToken);
                total = new(total.Sent + result.Sent, total.Retried + result.Retried, total.Failed + result.Failed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Sending the email outbox of {Environment} failed.", environment.Name);
            }
        }
        return total;
    }

    /// <summary>One pass over an environment's outbox: recovers stuck emails, takes the due ones and sends them.</summary>
    public async Task<EmailDispatchResult> RunAsync(EnvironmentRuntime environment, CancellationToken cancellationToken = default)
    {
        await using var scope = environment.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        List<EmailOutboxEntry> claimed;
        int maxAttempts;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
        {
            if (context.Metadata.FindTable(typeof(EmailOutboxEntry)) is null) return new(0, 0, 0);
            var now = time.GetUtcNow();
            // Nothing queued or stuck (the usual case): not even a transaction.
            var stuckBefore = now - options.StuckAfter;
            if (!await context.Set<EmailOutboxEntry>().AnyAsync(e => e.Status == EmailStatus.Queued && e.NextAttemptAt <= now
                    || e.Status == EmailStatus.Sending && e.SendingSince < stuckBefore, cancellationToken))
                return new(0, 0, 0);
            maxAttempts = (await context.Set<EmailSetup>().AsNoTracking().FirstOrDefaultAsync(cancellationToken))?.MaxAttempts ?? EmailDefaults.MaxAttempts;
            claimed = await ClaimAsync(context, now, cancellationToken);
        }

        int sent = 0, retried = 0, failed = 0;
        var files = EnvironmentFileStores.For(stores, environment);
        foreach (var entry in claimed)
        {
            var outcome = await SendAsync(factory, files, entry, cancellationToken);
            var status = await RecordAsync(environment, entry.EntryNo, entry.Company, outcome, maxAttempts, cancellationToken);
            switch (status)
            {
                case EmailStatus.Sent: sent++; break;
                case EmailStatus.Failed: failed++; break;
                default: retried++; break;
            }
        }
        return new(sent, retried, failed);
    }

    private sealed record Outcome(string? MessageId, string? Error, bool Transient);

    /// <summary>Requeues stuck emails and moves due ones to "Sending", without exceeding each account's per-minute maximum.</summary>
    private async Task<List<EmailOutboxEntry>> ClaimAsync(PlatformDbContext context, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var stuckBefore = now - options.StuckAfter;
        await context.Set<EmailOutboxEntry>().Where(e => e.Status == EmailStatus.Sending && e.SendingSince < stuckBefore)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, EmailStatus.Queued).SetProperty(e => e.SendingSince, (DateTimeOffset?)null), cancellationToken);

        var accounts = await context.Set<EmailAccount>().AsNoTracking().Where(a => a.Enabled)
            .Select(a => new { a.Code, a.MaxPerMinute }).ToListAsync(cancellationToken);
        var enabled = accounts.Select(a => a.Code).ToList();
        var limited = accounts.Where(a => a.MaxPerMinute > 0).Select(a => a.Code).ToList();
        // Two dispatchers counting the last minute at once would each see the whole quota: the account row lock makes
        // the second one wait and count after the first has committed its claims.
        if (limited.Count > 0)
            await context.Set<EmailAccount>().AsNoTracking().Where(a => limited.Contains(a.Code)).ForUpdate().ToListAsync(cancellationToken);
        var candidates = await context.Set<EmailOutboxEntry>()
            .Where(e => e.Status == EmailStatus.Queued && e.NextAttemptAt <= now && enabled.Contains(e.AccountCode))
            .OrderBy(e => e.EntryNo).Take(options.BatchSize)
            .ForUpdate(LockWait.SkipLocked)
            .ToListAsync(cancellationToken);

        var minuteAgo = now.AddMinutes(-1);
        var recent = limited.Count == 0 ? [] : await context.Set<EmailOutboxEntry>().AsNoTracking()
            .Where(e => limited.Contains(e.AccountCode) && (e.Status == EmailStatus.Sent && e.SentAt > minuteAgo || e.Status == EmailStatus.Sending))
            .GroupBy(e => e.AccountCode).Select(g => new { Account = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Account, g => g.Count, cancellationToken);
        var quota = accounts.Where(a => a.MaxPerMinute > 0).ToDictionary(a => a.Code, a => a.MaxPerMinute - recent.GetValueOrDefault(a.Code));

        var claimed = new List<EmailOutboxEntry>();
        foreach (var entry in candidates)
        {
            if (quota.TryGetValue(entry.AccountCode, out var left))
            {
                if (left <= 0) continue;
                quota[entry.AccountCode] = left - 1;
            }
            entry.Status = EmailStatus.Sending;
            entry.SendingSince = now;
            claimed.Add(entry);
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    /// <summary>Sends an email already taken; never throws except on cancellation: the failure goes in the result.</summary>
    private async Task<Outcome> SendAsync(IDbContextFactory<PlatformDbContext> factory, EnvironmentFileStores files, EmailOutboxEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            EmailAccount account;
            List<EmailOutboxAttachment> attachments;
            Dictionary<Guid, string> storage;
            await using (var context = await factory.CreateDbContextAsync(cancellationToken))
            {
                account = await context.Set<EmailAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Code == entry.AccountCode, cancellationToken)
                    ?? throw new EmailException(EmailErrors.AccountNotAvailable, T("The email account {0} does not exist.", entry.AccountCode));
                attachments = await context.Set<EmailOutboxAttachment>().AsNoTracking().Where(a => a.EntryNo == entry.EntryNo)
                    .OrderBy(a => a.LineNo).ToListAsync(cancellationToken);
                var ids = attachments.Where(a => a.File is not null).Select(a => a.File!.Value).ToList();
                storage = await context.Set<StoredFile>().IgnoreQueryFilters().AsNoTracking().Where(f => ids.Contains(f.Id))
                    .ToDictionaryAsync(f => f.Id, f => f.Storage, cancellationToken);
            }
            var email = Build(account, entry, attachments,
                (id, token) => files.ForFile(storage.GetValueOrDefault(id)).OpenReadAsync(files.KeyOf(id), token));
            var messageId = await ConnectorOf(account).SendAsync(account, email, cancellationToken);
            return new(messageId, null, false);
        }
        catch (EmailSendException ex)
        {
            return new(null, Code(ex.Message), ex.Transient);
        }
        catch (EmailException ex)
        {
            return new(null, ex.Message, false);
        }
        catch (CryptographicException ex)
        {
            return new(null, Unreadable(entry.AccountCode, ex), false);
        }
        catch (PlatformException ex)
        {
            return new(null, ex.Message, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Sending email {Entry} failed unexpectedly.", entry.EntryNo);
            return new(null, Code(ex.Message), true);
        }
    }

    /// <summary>The account's connector.</summary>
    public IEmailConnector ConnectorOf(EmailAccount account)
        => _connectors.TryGetValue(account.Connector, out var connector) ? connector
            : throw new EmailException(EmailErrors.AccountMisconfigured, T("The email account {0} uses a connector this platform does not have.", account.Code));

    /// <summary>The outbox email ready for the connector: the account's sender and the stored addresses.</summary>
    public OutgoingEmail Build(EmailAccount account, EmailOutboxEntry entry, IReadOnlyList<EmailOutboxAttachment> attachments, Func<Guid, CancellationToken, Task<Stream?>> open)
    {
        if (!EmailAddresses.IsValid(account.FromAddress))
            throw new EmailException(EmailErrors.AccountMisconfigured, T("The email account {0} has no valid From address.", account.Code));
        var replyTo = string.IsNullOrWhiteSpace(entry.ReplyTo) ? null : EmailAddresses.Parse([entry.ReplyTo]).FirstOrDefault();
        return new OutgoingEmail(
            new MailboxAddress(account.FromName ?? string.Empty, account.FromAddress),
            EmailAddresses.Parse([entry.To]), EmailAddresses.Parse([entry.Cc]), EmailAddresses.Parse([entry.Bcc]), replyTo,
            entry.Subject, entry.Body, entry.BodyFormat == EmailBodyFormat.Html,
            [.. attachments.Where(a => a.File is not null).Select(a => new OutgoingAttachment(a.FileName, a.ContentType, a.ContentId, a.Size,
                async token => await open(a.File!.Value, token)
                    ?? throw new EmailSendException(T("The attachment {0} is missing from the storage.", a.FileName), transient: false)))]);
    }

    /// <summary>Records the result (and publishes the event) in the email's company, as the system. Returns the new status.</summary>
    private async Task<EmailStatus> RecordAsync(EnvironmentRuntime environment, int entryNo, string? company, Outcome outcome, int maxAttempts, CancellationToken cancellationToken)
    {
        await using var scope = environment.CreateScope(scopes, company);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        EmailOutboxEntry? saved = null;
        try
        {
            await using var unit = await UnitOfWorkScope.BeginAsync(factory, cancellationToken);
            var entry = await unit.Context.Set<EmailOutboxEntry>().FirstAsync(e => e.EntryNo == entryNo, cancellationToken);
            Apply(entry, outcome, maxAttempts, time.GetUtcNow());
            if (entry.Status == EmailStatus.Failed)
                logger.LogWarning("Email {Entry} of {Environment} failed after {Attempts} attempts: {Error}", entry.EntryNo, environment.Name, entry.Attempts, entry.LastError);
            await unit.Context.SaveChangesAsync(cancellationToken);
            saved = entry;

            IIntegrationEvent? e = entry.Status switch
            {
                EmailStatus.Sent => new OnAfterEmailSent(entry.EntryNo, entry.SourceTable, entry.SourceRecord),
                EmailStatus.Failed => new OnAfterEmailFailed(entry.EntryNo, entry.SourceTable, entry.SourceRecord, entry.LastError ?? string.Empty),
                _ => null,
            };
            if (e is not null && unit.Context.Metadata.SubscribersOf(e.GetType()).Any())
            {
                await using var execution = ExtensionExecution.Begin(unit.Context, scope.ServiceProvider, environment.Services);
                var publisher = scope.ServiceProvider.GetRequiredService<IEventPublisher>();
                if (e is OnAfterEmailSent sentEvent) await publisher.PublishAsync(sentEvent, cancellationToken);
                else await publisher.PublishAsync((OnAfterEmailFailed)e, cancellationToken);
            }
            await unit.CompleteAsync(cancellationToken);
            return entry.Status;
        }
        catch (Exception ex) when (saved is not null && ex is not OperationCanceledException)
        {
            // A failing subscriber does not undo the send: the email already went out (or already failed). Log it and save only the status.
            logger.LogError(ex, "A subscriber failed after email {Entry} was {Status}.", entryNo, saved.Status);
            return await RecordWithoutEventsAsync(factory, entryNo, saved, cancellationToken);
        }
    }

    /// <summary>The status after an attempt: sent, requeued with increasing delay (transient, attempts left) or failed.</summary>
    public static void Apply(EmailOutboxEntry entry, (string? MessageId, string? Error, bool Transient) outcome, int maxAttempts, DateTimeOffset now)
        => Apply(entry, new Outcome(outcome.MessageId, outcome.Error, outcome.Transient), maxAttempts, now);

    private static void Apply(EmailOutboxEntry entry, Outcome outcome, int maxAttempts, DateTimeOffset now)
    {
        entry.Attempts++;
        entry.SendingSince = null;
        if (outcome.Error is null)
        {
            entry.Status = EmailStatus.Sent;
            entry.SentAt = now;
            entry.MessageId = outcome.MessageId is { Length: > 250 } id ? id[..250] : outcome.MessageId;
            entry.LastError = null;
            entry.NextAttemptAt = null;
            return;
        }
        entry.LastError = outcome.Error.Length > 2048 ? outcome.Error[..2048] : outcome.Error;
        if (outcome.Transient && entry.Attempts < maxAttempts)
        {
            entry.Status = EmailStatus.Queued;
            entry.NextAttemptAt = now + EmailRetries.Delay(entry.Attempts);
        }
        else
        {
            entry.Status = EmailStatus.Failed;
            entry.NextAttemptAt = null;
        }
    }

    /// <summary>After a failed subscriber, saves only the email's status, in a new transaction.</summary>
    private static async Task<EmailStatus> RecordWithoutEventsAsync(IDbContextFactory<PlatformDbContext> factory, int entryNo, EmailOutboxEntry values, CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        await context.Set<EmailOutboxEntry>().Where(e => e.EntryNo == entryNo).ExecuteUpdateAsync(u => u
            .SetProperty(e => e.Status, values.Status)
            .SetProperty(e => e.Attempts, values.Attempts)
            .SetProperty(e => e.SendingSince, (DateTimeOffset?)null)
            .SetProperty(e => e.SentAt, values.SentAt)
            .SetProperty(e => e.MessageId, values.MessageId)
            .SetProperty(e => e.LastError, values.LastError)
            .SetProperty(e => e.NextAttemptAt, values.NextAttemptAt), cancellationToken);
        return values.Status;
    }

    private static string Code(string message) => message.Contains("(DF0", StringComparison.Ordinal) ? message : $"{message} ({EmailErrors.SendFailed})";

    public static string Unreadable(string account, Exception ex)
        => T("The credentials of the email account {0} cannot be decrypted (the Data Protection keys were lost or changed); enter them again. {1}", account, ex.Message) + $" ({EmailErrors.SecretUnreadable})";
}
