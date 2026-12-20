using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;

namespace DotFoundry.Runtime.Api.Webhooks;

/// <summary>
/// Sends API subscription notifications: every <see cref="WebhookOptions.Interval"/> it goes through the environments,
/// takes the recorded changes (<see cref="ApiChange"/>) after the last one each subscription was notified of and sends a
/// <c>POST</c> to its receiver with <c>{"value": [{subscriptionId, clientState, expirationDateTime, resource, changeType,
/// lastModifiedDateTime}]}</c>. Several changes to one row are merged into one; more than
/// <see cref="WebhookOptions.MaxChanges"/> are sent as a single <c>collection</c>. A failing receiver is retried with
/// increasing delay and, after <see cref="WebhookOptions.DisableAfter"/>, the subscription is disabled. A PostgreSQL
/// advisory lock per environment prevents two host instances from sending the same thing. Changes already notified to all
/// subscriptions are deleted, as are expired subscriptions.
/// </summary>
public sealed class WebhookDispatcher(EnvironmentRegistry registry, IServiceScopeFactory scopes, IHttpClientFactory clients, WebhookOptions options,
    TimeProvider time, ILogger<WebhookDispatcher> logger) : BackgroundService
{
    // pg_try_advisory_lock with a fixed key: "dotfoundry-webhooks" in each environment's database.
    private const long LockKey = 0x7765626b68_6f6f6b;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // Maximum changes read per subscription and pass; if there are more, the notification is a "collection" and continues next pass.
    private const int ReadLimit = 50_000;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Sending the API webhooks failed.");
            }
        }
    }

    /// <summary>One pass over all environments; returns how many notifications were accepted.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var sent = 0;
        foreach (var environment in registry.Environments.Where(e => !e.IsControlPlane))
        {
            try
            {
                sent += await RunAsync(environment, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Sending the API webhooks of {Environment} failed.", environment.Name);
            }
        }
        return sent;
    }

    private sealed record Notification(ApiSubscription Subscription, object Body, int UpTo);

    private async Task<int> RunAsync(EnvironmentRuntime environment, CancellationToken cancellationToken)
    {
        await using var scope = environment.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        if (context.Metadata.FindTable(typeof(ApiSubscription)) is null) return 0;
        var now = time.GetUtcNow();
        // With nothing to do, no lock: most environments have no subscriptions.
        if (!await context.Set<ApiSubscription>().AnyAsync(cancellationToken) && !await context.Set<ApiChange>().AnyAsync(cancellationToken))
            return 0;

        await context.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            if (!await context.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({LockKey}) AS \"Value\"").SingleAsync(cancellationToken))
                return 0;
            try
            {
                return await SendAsync(context, now, environment, scope.ServiceProvider.GetService<Telemetry.ExtensionTelemetry>(), cancellationToken);
            }
            finally
            {
                await context.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({LockKey}) AS \"Value\"").SingleAsync(CancellationToken.None);
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }

    private async Task<int> SendAsync(PlatformDbContext context, DateTimeOffset now, EnvironmentRuntime environment, Telemetry.ExtensionTelemetry? telemetry,
        CancellationToken cancellationToken)
    {
        // Expired ones are removed; their pending changes go with the cleanup below.
        await context.Set<ApiSubscription>().Where(s => s.ExpirationDateTime <= now).ExecuteDeleteAsync(cancellationToken);
        var subscriptions = await context.Set<ApiSubscription>()
            .Where(s => s.Status == ApiSubscriptionStatus.Active && (s.NextAttemptAt == null || s.NextAttemptAt <= now))
            .ToListAsync(cancellationToken);

        var notifications = new List<Notification>();
        foreach (var subscription in subscriptions)
        {
            var changes = await context.Set<ApiChange>().AsNoTracking()
                .Where(c => c.TableName == subscription.TableName && c.EntryNo > subscription.LastEntryNo)
                .OrderBy(c => c.EntryNo).Take(ReadLimit).ToListAsync(cancellationToken);
            if (changes.Count == 0) continue;
            var upTo = changes[^1].EntryNo;
            var mine = changes.Where(c => c.Company is null || c.Company == subscription.Company).ToList();
            var merged = Merge(mine);
            if (merged.Count == 0)
            {
                // Nothing for its company (or created and deleted within the window): advance without notifying.
                subscription.LastEntryNo = upTo;
                continue;
            }
            notifications.Add(new Notification(subscription, Body(subscription, merged, changes.Count == ReadLimit), upTo));
        }

        var outcomes = new Dictionary<ApiSubscription, string?>();
        await Parallel.ForEachAsync(notifications, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Parallelism), CancellationToken = cancellationToken },
            async (notification, token) =>
            {
                var error = await PostAsync(notification, token);
                lock (outcomes) outcomes[notification.Subscription] = error;
            });

        var accepted = 0;
        foreach (var notification in notifications)
        {
            var subscription = notification.Subscription;
            if (outcomes[subscription] is not { } error)
            {
                accepted++;
                subscription.LastEntryNo = notification.UpTo;
                subscription.LastNotifiedAt = now;
                subscription.Attempts = 0;
                subscription.FailingSince = null;
                subscription.NextAttemptAt = null;
                subscription.LastError = null;
                continue;
            }
            subscription.Attempts++;
            subscription.FailingSince ??= now;
            subscription.LastError = error.Length > 500 ? error[..500] : error;
            var wait = TimeSpan.FromSeconds(Math.Min(3600, 30 * Math.Pow(2, Math.Min(subscription.Attempts - 1, 10))));
            subscription.NextAttemptAt = now + wait;
            if (now - subscription.FailingSince >= options.DisableAfter)
            {
                subscription.Status = ApiSubscriptionStatus.Disabled;
                logger.LogWarning("The API subscription {Subscription} of {Client} was disabled: its receiver has been failing since {Since}.", subscription.SubscriptionId, subscription.ClientId, subscription.FailingSince);
            }
            telemetry?.Emit(new Telemetry.TelemetryEvent(Telemetry.TelemetrySignals.WebhookFailed,
                $"An API subscription on {subscription.TableName} could not notify its receiver (attempt {subscription.Attempts}).", DotFoundry.Telemetry.TelemetrySeverity.Warning)
            {
                Extension = context.Metadata.Tables.FirstOrDefault(t => t.Name == subscription.TableName)?.Extension,
                Dimensions = new Dictionary<string, string>
                {
                    ["table"] = subscription.TableName, ["resource"] = subscription.Resource,
                    ["attempts"] = subscription.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["disabled"] = subscription.Status == ApiSubscriptionStatus.Disabled ? "true" : "false",
                },
                InstanceOnly = new Dictionary<string, string> { ["error.message"] = error },
                Origin = new Telemetry.TelemetryOrigin(environment.Name, environment.Type, null, null),
            });
        }
        await context.SaveChangesAsync(cancellationToken);
        await CleanAsync(context, cancellationToken);
        return accepted;
    }

    /// <summary>One change per row: the last one, unless it was created in the window (still <c>created</c>) or created and deleted (nothing).</summary>
    private static List<ApiChange> Merge(List<ApiChange> changes)
    {
        var result = new List<ApiChange>();
        foreach (var row in changes.GroupBy(c => c.RowId))
        {
            var created = row.Any(c => c.ChangeType == ApiChangeType.Created);
            var last = row.Last();
            if (created && last.ChangeType == ApiChangeType.Deleted) continue;
            result.Add(created ? new ApiChange { RowId = last.RowId, Company = last.Company, TableName = last.TableName, EntryNo = last.EntryNo, ChangeType = ApiChangeType.Created, ChangedAt = last.ChangedAt } : last);
        }
        return result;
    }

    private object Body(ApiSubscription subscription, List<ApiChange> changes, bool truncated)
    {
        var set = subscription.Resource;
        if (truncated || changes.Count > options.MaxChanges)
            return new
            {
                value = new[]
                {
                    Item(subscription, set, "collection", changes.Min(c => c.ChangedAt)),
                },
            };
        return new { value = changes.Select(c => Item(subscription, $"{set}({c.RowId})", c.ChangeType.ToString().ToLowerInvariant(), c.ChangedAt)).ToArray() };
    }

    private static object Item(ApiSubscription subscription, string resource, string changeType, DateTimeOffset at) => new
    {
        subscriptionId = subscription.SubscriptionId,
        clientState = subscription.ClientState,
        expirationDateTime = subscription.ExpirationDateTime,
        resource,
        changeType,
        lastModifiedDateTime = at,
    };

    /// <summary>Sends the notification; null if the receiver accepted it (2xx), otherwise the failure reason.</summary>
    private async Task<string?> PostAsync(Notification notification, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.NotificationTimeout);
        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(notification.Body, Json);
            using var request = new HttpRequestMessage(HttpMethod.Post, notification.Subscription.NotificationUrl)
            {
                Content = new ByteArrayContent(body) { Headers = { ContentType = new("application/json") { CharSet = "utf-8" } } },
            };
            // Notification signature: the receiver verifies it with the key it received when subscribing.
            if (notification.Subscription.SigningSecret is { Length: > 0 } secret)
                WebhookSignature.Sign(request, secret, body, time.GetUtcNow());
            using var response = await clients.CreateClient(WebhookOptions.HttpClientName).SendAsync(request, timeout.Token);
            return response.IsSuccessStatusCode ? null : $"The receiver answered {(int)response.StatusCode} {response.ReasonPhrase}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return ex is TaskCanceledException ? $"The receiver did not answer in {options.NotificationTimeout.TotalSeconds:0} seconds." : ex.Message;
        }
    }

    /// <summary>
    /// Deletes changes that no longer need to be kept: those of tables without active subscriptions and, for tables with
    /// subscriptions, those already notified to all of them.
    /// </summary>
    private static async Task CleanAsync(PlatformDbContext context, CancellationToken cancellationToken)
    {
        var cursors = await context.Set<ApiSubscription>().AsNoTracking()
            .Where(s => s.Status == ApiSubscriptionStatus.Active)
            .GroupBy(s => s.TableName)
            .Select(g => new { Table = g.Key, Done = g.Min(s => s.LastEntryNo) })
            .ToListAsync(cancellationToken);
        var tables = cursors.Select(c => c.Table).ToList();
        await context.Set<ApiChange>().Where(c => !tables.Contains(c.TableName)).ExecuteDeleteAsync(cancellationToken);
        foreach (var cursor in cursors)
            await context.Set<ApiChange>().Where(c => c.TableName == cursor.Table && c.EntryNo <= cursor.Done).ExecuteDeleteAsync(cancellationToken);
    }
}
