using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Storage;

/// <summary>
/// Changing where files are stored. Choosing another store for an environment (or for the platform, affecting every
/// environment that follows it) records the choice and creates a <see cref="FileMigration"/> that
/// <see cref="FileMigrationRunner"/> works through; until it finishes or is cancelled, that store cannot change again
/// (<see cref="FileStoreErrors.MigrationRunning"/>). Singleton.
/// </summary>
public sealed class FileMigrations(EnvironmentRegistry registry, FileStores stores, IServiceScopeFactory scopes, TimeProvider time,
    FileMigrationRunner? runner = null)
{
    /// <summary>The environment's latest migration, or null.</summary>
    public async Task<FileMigration?> LatestAsync(string environment, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        return await context.Set<FileMigration>().AsNoTracking().Where(m => m.Environment == environment)
            .OrderByDescending(m => m.SystemCreatedAt).ThenByDescending(m => m.Id).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The latest migration of each environment that had one.</summary>
    public async Task<IReadOnlyDictionary<string, FileMigration>> LatestByEnvironmentAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        var all = await context.Set<FileMigration>().AsNoTracking().OrderByDescending(m => m.SystemCreatedAt).ThenByDescending(m => m.Id).ToListAsync(cancellationToken);
        return all.GroupBy(m => m.Environment).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>How many migrations are pending or running in the platform.</summary>
    public async Task<int> OpenCountAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        return await context.Set<FileMigration>().CountAsync(m => m.Status == FileMigrationStatus.Pending || m.Status == FileMigrationStatus.Running, cancellationToken);
    }

    /// <summary>
    /// Chooses the store of an environment (null or empty: the platform's) and queues moving its files there. Checks that no
    /// migration is open, that the store is available with its required settings and, where the environment runs here, that
    /// it works.
    /// </summary>
    public async Task ChangeEnvironmentStoreAsync(string environment, string? code, CancellationToken cancellationToken = default)
    {
        code = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        if (code == await stores.ChoiceAsync(environment, cancellationToken)) return;
        await RequireNoOpenAsync([environment], cancellationToken);
        var target = code ?? stores.Settings.Current.Store;
        await ValidateAsync(environment, target, cancellationToken);
        await using (var scope = scopes.CreateAsyncScope())
        await using (var context = Control(scope))
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
            {
                var row = await db.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == environment, cancellationToken)
                    ?? throw new PlatformException(T("Environment '{0}' does not exist.", environment));
                row.FileStore = code;
                db.Add(NewMigration(environment, target));
            }, cancellationToken);
        }
        stores.Invalidate(environment);
        runner?.Wake();
    }

    /// <summary>
    /// Saves the platform's file settings; if its store changes, queues a migration for every active environment that
    /// follows it. The new store must work, or nothing changes.
    /// </summary>
    public async Task<FileStorageSettings> ChangePlatformSettingsAsync(FileStorageSettings values, string? s3SecretKey, CancellationToken cancellationToken = default)
    {
        var settings = stores.Settings;
        var before = await settings.ReadAsync(cancellationToken);
        var previousStore = settings.Current.Store;
        var target = FileStoreCodes.Of(values.Store);
        List<string> following = [];
        if (target != previousStore)
        {
            await using var scope = scopes.CreateAsyncScope();
            await using var context = Control(scope);
            following = await context.Set<TenantEnvironment>().AsNoTracking()
                .Where(e => e.FileStore == null || e.FileStore == "").Where(e => e.State == EnvironmentState.Active)
                .Select(e => e.Name).ToListAsync(cancellationToken);
            await RequireNoOpenAsync(following, cancellationToken);
        }
        var saved = await settings.SaveAsync(values, s3SecretKey, cancellationToken);
        if (target == previousStore) return saved;
        try
        {
            await stores.TestAsync(string.Empty, target, cancellationToken);
        }
        catch
        {
            await settings.SaveAsync(before, null, cancellationToken);
            throw;
        }
        await using (var scope = scopes.CreateAsyncScope())
        await using (var context = Control(scope))
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), db =>
            {
                foreach (var environment in following)
                    db.Add(NewMigration(environment, target));
                return Task.CompletedTask;
            }, cancellationToken);
        }
        foreach (var environment in following)
            stores.Invalidate(environment);
        runner?.Wake();
        return saved;
    }

    /// <summary>Stops the environment's open migration: the moved files stay in the new store, the rest where they were.</summary>
    public async Task CancelAsync(string environment, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            foreach (var migration in await db.Set<FileMigration>().Where(m => m.Environment == environment
                && (m.Status == FileMigrationStatus.Pending || m.Status == FileMigrationStatus.Running)).ToListAsync(cancellationToken))
            {
                migration.Status = FileMigrationStatus.Cancelled;
                migration.FinishedAt = time.GetUtcNow();
            }
        }, cancellationToken);
    }

    /// <summary>Queues another pass to the environment's current store (after a migration that failed or was cancelled).</summary>
    public async Task RetryAsync(string environment, CancellationToken cancellationToken = default)
    {
        await RequireNoOpenAsync([environment], cancellationToken);
        var target = await stores.ActiveCodeAsync(environment, cancellationToken);
        await ValidateAsync(environment, target, cancellationToken);
        await using (var scope = scopes.CreateAsyncScope())
        await using (var context = Control(scope))
        {
            await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), db =>
            {
                db.Add(NewMigration(environment, target));
                return Task.CompletedTask;
            }, cancellationToken);
        }
        runner?.Wake();
    }

    private async Task ValidateAsync(string environment, string target, CancellationToken cancellationToken)
    {
        if (FileStoreCodes.IsBuiltIn(target))
        {
            if (!stores.Settings.IsConfigured(target))
                throw new PlatformException(T("The {0} store is not configured: fill in its settings on the File storage page first. ({1})", target, FileStoreErrors.InvalidSettings));
        }
        else if ((await stores.OptionsAsync(environment, cancellationToken)).FirstOrDefault(s => s.Code == target) is not { Available: true })
            throw new PlatformException(T("The file store {0} is not installed in environment {1}. ({2})", target, environment, FileStoreErrors.Unavailable));
        if (await stores.MissingSettingsAsync(environment, target, cancellationToken) is { Count: > 0 } missing)
            throw new PlatformException(T("Fill in {0} first. ({1})", string.Join(", ", missing), FileStoreErrors.InvalidSettings));
        // Tested where it can run: an environment in its own container tests it when its migration starts.
        if (FileStoreCodes.IsBuiltIn(target) || registry.Find(environment) is { IsControlPlane: false })
            await stores.TestAsync(environment, target, cancellationToken);
    }

    private async Task RequireNoOpenAsync(IReadOnlyCollection<string> environments, CancellationToken cancellationToken)
    {
        if (environments.Count == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        var busy = await context.Set<FileMigration>().AsNoTracking()
            .Where(m => environments.Contains(m.Environment) && (m.Status == FileMigrationStatus.Pending || m.Status == FileMigrationStatus.Running))
            .Select(m => m.Environment).Distinct().ToListAsync(cancellationToken);
        if (busy.Count > 0)
            throw new PlatformException(T("The files of {0} are still being moved: wait for that migration to finish, or cancel it, before changing the store again. ({1})",
                string.Join(", ", busy), FileStoreErrors.MigrationRunning));
    }

    private FileMigration NewMigration(string environment, string target)
        => new() { Id = Guid.CreateVersion7(), Environment = environment, Target = target, Status = FileMigrationStatus.Pending };

    private PlatformDbContext Control(AsyncServiceScope scope) => registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
}

/// <summary>
/// Works through the file migrations of the environments loaded in this process (the main instance, or the container of
/// an environment that has its own). A migration is leased, so two replicas never move the same environment at once. For
/// each file still in another store: read it, check it against the size and SHA-256 its row records, write it to the new
/// store, read it back and check it again, record the new store on the row and only then delete the old copy. Each file
/// records its store, so a stopped migration simply continues; a file that fails three times is left where it is and
/// counted, and the migration ends as failed with the last reason. Singleton.
/// </summary>
public sealed class FileMigrationRunner(EnvironmentRegistry registry, FileStores stores, IServiceScopeFactory scopes, TimeProvider time, ILogger<FileMigrationRunner> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    private const int BatchSize = 20;

    private readonly string _owner = $"{(System.Environment.MachineName is { Length: > 60 } name ? name[..60] : System.Environment.MachineName)}:{Guid.NewGuid():N}";
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Delays between the attempts of one file.</summary>
    public TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)];

    /// <summary>Looks for work now instead of at the next interval.</summary>
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Waits first: at startup the control plane schema may not be synchronized yet.
            try
            {
                await _wake.WaitAsync(Interval, stoppingToken);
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
                logger.LogError(ex, "The file migrations could not be processed.");
            }
        }
    }

    /// <summary>One pass: every open migration of an environment loaded here that nobody else holds. Returns how many ran.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!registry.Environments.Any(e => !e.IsControlPlane)) return 0;
        List<FileMigration> open;
        await using (var scope = scopes.CreateAsyncScope())
        await using (var context = Control(scope))
            open = await context.Set<FileMigration>().AsNoTracking()
                .Where(m => m.Status == FileMigrationStatus.Pending || m.Status == FileMigrationStatus.Running)
                .OrderBy(m => m.SystemCreatedAt).ToListAsync(cancellationToken);
        var ran = 0;
        foreach (var migration in open)
        {
            if (registry.Find(migration.Environment) is not { IsControlPlane: false } environment) continue;
            if (!await ClaimAsync(migration.Id, cancellationToken)) continue;
            await RunAsync(migration.Id, environment, cancellationToken);
            ran++;
        }
        return ran;
    }

    private async Task RunAsync(Guid id, EnvironmentRuntime environment, CancellationToken cancellationToken)
    {
        var migration = await FindAsync(id, cancellationToken);
        var files = EnvironmentFileStores.For(stores, environment);
        IBlobStore target;
        try
        {
            target = files.ForFile(migration.Target);
        }
        catch (StorageException ex)
        {
            await FinishAsync(id, FileMigrationStatus.Failed, ex.Message, cancellationToken);
            return;
        }
        var legacy = stores.Settings.Current.LegacyStore;
        var targetCode = migration.Target;
        var legacyIsTarget = legacy == targetCode;
        var failed = new HashSet<Guid>();
        var startedAt = migration.StartedAt ?? time.GetUtcNow();
        int moved = migration.Moved, failures = 0;
        var bytes = migration.Bytes;
        string? lastError = null;

        await using var scope = environment.CreateScope(scopes);
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        IQueryable<StoredFile> Pending(PlatformDbContext context)
            => context.Set<StoredFile>().IgnoreQueryFilters().Where(f => f.Storage != targetCode && !(legacyIsTarget && f.Storage == ""));
        int remaining;
        await using (var context = await factory.CreateDbContextAsync(cancellationToken))
            remaining = await Pending(context).CountAsync(cancellationToken);
        await UpdateAsync(id, m =>
        {
            m.Status = FileMigrationStatus.Running;
            m.StartedAt ??= startedAt;
            m.Total = moved + remaining;
            m.Failed = 0;
        }, cancellationToken);
        logger.LogInformation("File migration of {Environment} to {Target}: {Files} files to move.", environment.Name, targetCode, remaining);

        while (true)
        {
            List<StoredFile> batch;
            await using (var context = await factory.CreateDbContextAsync(cancellationToken))
                batch = await Pending(context).AsNoTracking().Where(f => !failed.Contains(f.Id)).OrderBy(f => f.Id).Take(BatchSize).ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                // A replica may still be uploading to the old store until its cache expires: look once more after that.
                var settled = startedAt + FileStores.PropagationDelay * 2;
                if (time.GetUtcNow() >= settled) break;
                await Task.Delay(settled - time.GetUtcNow(), time, cancellationToken);
                continue;
            }
            foreach (var file in batch)
            {
                var error = await MoveWithRetriesAsync(files, factory, file, targetCode, target, cancellationToken);
                if (error is null)
                {
                    moved++;
                    bytes += file.Size;
                }
                else
                {
                    failures++;
                    failed.Add(file.Id);
                    lastError = $"{file.FileName} ({file.Id}): {error}";
                    logger.LogWarning("File {File} of {Environment} could not be moved to {Target}: {Error}", file.Id, environment.Name, targetCode, error);
                }
            }
            var status = await UpdateAsync(id, m =>
            {
                m.Moved = moved;
                m.Failed = failures;
                m.Bytes = bytes;
                m.Total = Math.Max(m.Total, moved + failures);
                m.LastError = Truncate(lastError);
                m.LeaseUntil = time.GetUtcNow() + Lease;
            }, cancellationToken);
            if (status == FileMigrationStatus.Cancelled)
            {
                logger.LogInformation("File migration of {Environment} cancelled after {Moved} files.", environment.Name, moved);
                return;
            }
        }
        await FinishAsync(id, failures == 0 ? FileMigrationStatus.Completed : FileMigrationStatus.Failed, Truncate(lastError), cancellationToken);
        logger.LogInformation("File migration of {Environment} to {Target} finished: {Moved} moved, {Failed} failed.", environment.Name, targetCode, moved, failures);
    }

    private async Task<string?> MoveWithRetriesAsync(EnvironmentFileStores files, IDbContextFactory<PlatformDbContext> factory, StoredFile file, string targetCode, IBlobStore target,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await MoveAsync(files, factory, file, targetCode, target, cancellationToken);
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (attempt >= RetryDelays.Length) return ex.Message;
                await Task.Delay(RetryDelays[attempt], time, cancellationToken);
            }
        }
    }

    private static async Task MoveAsync(EnvironmentFileStores files, IDbContextFactory<PlatformDbContext> factory, StoredFile file, string targetCode, IBlobStore target,
        CancellationToken cancellationToken)
    {
        var key = files.KeyOf(file.Id);
        var source = files.ForFile(file.Storage);
        // Two codes for the same physical store (a test double): nothing to copy, and deleting would lose the file.
        if (!ReferenceEquals(source, target))
        {
            var temporary = Path.GetTempFileName();
            try
            {
                await using (var content = await source.OpenReadAsync(key, cancellationToken))
                {
                    if (content is null)
                    {
                        // Stopped after writing and before recording it: the new store already has it.
                        await using var already = await target.OpenReadAsync(key, cancellationToken);
                        if (already is null || !Matches(file, await HashAsync(already, null, cancellationToken)))
                            throw new StorageException(T("The content of '{0}' is missing from the storage.", file.FileName));
                        await RecordAsync(factory, file.Id, targetCode, cancellationToken);
                        return;
                    }
                    await using var buffer = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
                    var read = await HashAsync(content, buffer, cancellationToken);
                    if (!Matches(file, read))
                        throw new StorageException(T("'{0}' in its current store does not match its recorded size and hash. ({1})", file.FileName, FileStoreErrors.VerificationFailed));
                    buffer.Position = 0;
                    await target.PutAsync(key, buffer, read.Size, file.ContentType, cancellationToken);
                }
                await using (var written = await target.OpenReadAsync(key, cancellationToken))
                {
                    if (written is null || !Matches(file, await HashAsync(written, null, cancellationToken)))
                    {
                        try { await target.DeleteAsync(key, cancellationToken); } catch (StorageException) { }
                        throw new StorageException(T("'{0}' did not arrive intact in the new store. ({1})", file.FileName, FileStoreErrors.VerificationFailed));
                    }
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        await RecordAsync(factory, file.Id, targetCode, cancellationToken);
        if (!ReferenceEquals(source, target))
        {
            // A copy left behind is removed later by the cleanup: the row no longer says it is there.
            try { await source.DeleteAsync(key, cancellationToken); }
            catch (Exception ex) when (ex is StorageException or IOException or HttpRequestException) { }
        }
    }

    private static async Task RecordAsync(IDbContextFactory<PlatformDbContext> factory, Guid id, string targetCode, CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateDbContextAsync(cancellationToken);
        await context.Set<StoredFile>().IgnoreQueryFilters().Where(f => f.Id == id).ExecuteUpdateAsync(u => u.SetProperty(f => f.Storage, targetCode), cancellationToken);
    }

    private static bool Matches(StoredFile file, (long Size, string Sha256) read)
        => read.Size == file.Size && (string.IsNullOrEmpty(file.Sha256) || string.Equals(read.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase));

    private static async Task<(long Size, string Sha256)> HashAsync(Stream content, Stream? copy, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[81920];
        long size = 0;
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            size += read;
            hash.AppendData(chunk, 0, read);
            if (copy is not null)
                await copy.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        return (size, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private async Task<bool> ClaimAsync(Guid id, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        var claimed = await context.Set<FileMigration>()
            .Where(m => m.Id == id && (m.Status == FileMigrationStatus.Pending || m.Status == FileMigrationStatus.Running)
                && (m.LeaseUntil == null || m.LeaseUntil < now || m.LeaseOwner == _owner))
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.LeaseOwner, _owner).SetProperty(m => m.LeaseUntil, now + Lease), cancellationToken);
        return claimed == 1;
    }

    private async Task<FileMigration> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        return await context.Set<FileMigration>().AsNoTracking().FirstAsync(m => m.Id == id, cancellationToken);
    }

    /// <summary>Applies a change to the migration row unless it was cancelled meanwhile; returns its status.</summary>
    private async Task<FileMigrationStatus> UpdateAsync(Guid id, Action<FileMigration> change, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = Control(scope);
        var status = FileMigrationStatus.Cancelled;
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var row = await db.Set<FileMigration>().FirstAsync(m => m.Id == id, cancellationToken);
            status = row.Status;
            if (row.Status == FileMigrationStatus.Cancelled) return;
            change(row);
            status = row.Status;
        }, cancellationToken);
        return status;
    }

    private Task FinishAsync(Guid id, FileMigrationStatus status, string? error, CancellationToken cancellationToken)
        => UpdateAsync(id, m =>
        {
            m.Status = status;
            m.LastError = error ?? m.LastError;
            m.FinishedAt = time.GetUtcNow();
            m.LeaseOwner = null;
            m.LeaseUntil = null;
        }, cancellationToken);

    private static string? Truncate(string? text) => text is { Length: > 2000 } ? text[..2000] : text;

    private PlatformDbContext Control(AsyncServiceScope scope) => registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
}
