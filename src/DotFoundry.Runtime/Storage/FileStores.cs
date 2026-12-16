using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotFoundry.ControlPlane;
using DotFoundry.Data;
using DotFoundry.Files;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Environments;
using DotFoundry.Tables;
using DotFoundry.Runtime.Extensibility;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Storage;

/// <summary>A setting of an extension's file store as the Admin center shows it.</summary>
public sealed record FileStoreSettingValue(string Name, string Caption, FileStoreSettingType Type, bool Secret, bool Required, string? Value, bool HasValue);

/// <summary>
/// Which store holds each file and where new ones go. Every environment uses the platform's store
/// (<see cref="FileStorageSettingsService"/>) unless platform staff chose another one for it
/// (<see cref="TenantEnvironment.FileStore"/>): a built-in one or a <see cref="FileStoreHandler"/> of an extension installed
/// in it. Each file records its store (<see cref="StoredFile.Storage"/>; empty for files saved before that, which are in
/// <see cref="EffectiveFileStorage.LegacyStore"/>), so reads always go to the right place, also while a migration moves
/// them. Singleton.
/// </summary>
public sealed class FileStores(EnvironmentRegistry registry, FileStorageSettingsService settings, IServiceScopeFactory scopes, ILogger<FileStores> logger,
    IDataProtectionProvider? protection = null, TimeProvider? time = null)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    /// <summary>How long a change of store can take to reach every replica (the cache lifetime).</summary>
    public static TimeSpan PropagationDelay => Lifetime;

    private readonly IDataProtector? _protector = protection?.CreateProtector("DotFoundry.FileStores.v1");
    private readonly ConcurrentDictionary<string, (string? Choice, DateTime ReadAt)> _choices = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Environment, string Code), (EnvironmentFileStore? Row, DateTime ReadAt)> _configs = new();

    public FileStorageSettingsService Settings => settings;

    internal IServiceScopeFactory Scopes => scopes;

    /// <summary>The code a file's store field means: empty is the store of files older than the field.</summary>
    public string Normalize(string? storage) => string.IsNullOrEmpty(storage) ? settings.Current.LegacyStore : storage;

    /// <summary>The store new files of the environment go to.</summary>
    public async Task<string> ActiveCodeAsync(string environment, CancellationToken cancellationToken = default)
        => await ChoiceAsync(environment, cancellationToken) ?? settings.Current.Store;

    /// <summary>The store chosen for the environment, or null if it follows the platform's.</summary>
    public async Task<string?> ChoiceAsync(string environment, CancellationToken cancellationToken = default)
    {
        if (_choices.TryGetValue(environment, out var cached) && DateTime.UtcNow - cached.ReadAt < Lifetime) return cached.Choice;
        await using var context = await ControlContextAsync();
        var choice = await context.Set<TenantEnvironment>().AsNoTracking().Where(e => e.Name == environment).Select(e => e.FileStore).FirstOrDefaultAsync(cancellationToken);
        choice = string.IsNullOrWhiteSpace(choice) ? null : choice;
        _choices[environment] = (choice, DateTime.UtcNow);
        return choice;
    }

    /// <summary>Forgets what is cached for the environment (after a change made here).</summary>
    public void Invalidate(string environment)
    {
        _choices.TryRemove(environment, out _);
        foreach (var key in _configs.Keys.Where(k => k.Environment == environment).ToList())
            _configs.TryRemove(key, out _);
    }

    /// <summary>The store with that code for the environment; <see cref="FileStoreErrors.Unavailable"/> if it cannot be used here.</summary>
    public IBlobStore For(EnvironmentRuntime environment, string code)
    {
        if (settings.BuiltIn(code) is { } builtIn) return builtIn;
        if (environment.Services.Model.FindFileStore(code) is not { } metadata)
            throw new StorageException(T("The file store {0} is not installed in environment {1}. ({2})", code, environment.Name, FileStoreErrors.Unavailable));
        return new HandlerBlobStore(this, environment, metadata);
    }

    /// <summary>The store a file lives in.</summary>
    public IBlobStore ForFile(EnvironmentRuntime environment, string? storage) => For(environment, Normalize(storage));

    /// <summary>The store new files of the environment go to, and its code.</summary>
    public async Task<(string Code, IBlobStore Store)> ActiveAsync(EnvironmentRuntime environment, CancellationToken cancellationToken = default)
    {
        var code = await ActiveCodeAsync(environment.Name, cancellationToken);
        return (code, For(environment, code));
    }

    /// <summary>The stores an environment can choose: the configured built-in ones and those its extensions declare.</summary>
    public async Task<IReadOnlyList<EnvironmentFileStore>> OptionsAsync(string environment, CancellationToken cancellationToken = default)
    {
        if (registry.Find(environment) is { IsControlPlane: false } runtime)
            await SyncAsync(runtime, cancellationToken);
        await using var context = await ControlContextAsync();
        return await context.Set<EnvironmentFileStore>().AsNoTracking().Where(s => s.Environment == environment).OrderBy(s => s.Caption).ToListAsync(cancellationToken);
    }

    /// <summary>Every extension store detected in any environment, for the Admin center.</summary>
    public async Task<IReadOnlyList<EnvironmentFileStore>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await ControlContextAsync();
        return await context.Set<EnvironmentFileStore>().AsNoTracking().OrderBy(s => s.Environment).ThenBy(s => s.Caption).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Records in the control plane the file stores the environment's extensions declare, so the Admin center lists them
    /// even if the environment runs in another process; one no longer installed stays, marked unavailable, with its settings.
    /// </summary>
    public async Task SyncAsync(EnvironmentRuntime environment, CancellationToken cancellationToken = default)
    {
        if (environment.IsControlPlane) return;
        var declared = environment.Services.Model.FileStores;
        await using var scope = scopes.CreateAsyncScope();
        await using var context = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var rows = await db.Set<EnvironmentFileStore>().Where(s => s.Environment == environment.Name).ToListAsync(cancellationToken);
            foreach (var store in declared)
            {
                var row = rows.FirstOrDefault(r => r.Code == store.Code);
                if (row is null)
                {
                    row = new EnvironmentFileStore { Id = Guid.CreateVersion7(), Environment = environment.Name, Code = store.Code };
                    db.Add(row);
                }
                var schema = JsonSerializer.Serialize(store.Settings.Select(s => new SchemaEntry(s.Name, s.SourceCaption, s.Type, s.Secret, s.Required)));
                if (row.Caption != store.SourceCaption || row.ExtensionId != store.Extension.Id || row.Schema != schema || !row.Available)
                {
                    row.Caption = store.SourceCaption;
                    row.ExtensionId = store.Extension.Id;
                    row.Schema = schema;
                    row.Available = true;
                    row.DetectedAt = (time ?? TimeProvider.System).GetUtcNow();
                }
            }
            foreach (var gone in rows.Where(r => r.Available && declared.All(s => s.Code != r.Code)))
                gone.Available = false;
        }, cancellationToken);
    }

    /// <summary>The settings of an extension's store for the environment, as the Admin center shows them (secrets never).</summary>
    public async Task<IReadOnlyList<FileStoreSettingValue>> SettingsAsync(string environment, string code, CancellationToken cancellationToken = default)
    {
        var row = await ConfigAsync(environment, code, cancellationToken, fresh: true)
            ?? throw new PlatformException(T("The file store {0} is not installed in environment {1}. ({2})", code, environment, FileStoreErrors.Unavailable));
        var values = Values(row);
        return [.. Schema(row).Select(s => new FileStoreSettingValue(s.Name, s.Caption, s.Type, s.Secret, s.Required,
            s.Secret ? null : values.GetValueOrDefault(s.Name), !string.IsNullOrEmpty(values.GetValueOrDefault(s.Name))))];
    }

    /// <summary>Saves one setting (a secret is encrypted; an empty value clears it). <see cref="FileStoreErrors.InvalidSettings"/> if it does not fit its type.</summary>
    public async Task SaveSettingAsync(string environment, string code, string name, string? value, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var row = await db.Set<EnvironmentFileStore>().FirstOrDefaultAsync(s => s.Environment == environment && s.Code == code, cancellationToken)
                ?? throw new PlatformException(T("The file store {0} is not installed in environment {1}. ({2})", code, environment, FileStoreErrors.Unavailable));
            var setting = Schema(row).FirstOrDefault(s => s.Name == name)
                ?? throw new PlatformException(T("The file store has no setting {0}.", name));
            var values = StoredValues(row);
            value = value?.Trim();
            if (string.IsNullOrEmpty(value))
                values.Remove(name);
            else
            {
                if (Convert(setting.Type, value, out _) is false)
                    throw new FieldValidationException("Value", T("{0} is not a valid value for {1}. ({2})", value, setting.Caption, FileStoreErrors.InvalidSettings));
                values[name] = setting.Secret ? Protect(value) : value;
            }
            row.Settings = JsonSerializer.Serialize(values);
        }, cancellationToken);
        Invalidate(environment);
    }

    /// <summary>The captions of the required settings still empty.</summary>
    public async Task<IReadOnlyList<string>> MissingSettingsAsync(string environment, string code, CancellationToken cancellationToken = default)
    {
        if (FileStoreCodes.IsBuiltIn(code)) return [];
        var row = await ConfigAsync(environment, code, cancellationToken, fresh: true);
        if (row is null) return [];
        var values = Values(row);
        return [.. Schema(row).Where(s => s.Required && string.IsNullOrEmpty(values.GetValueOrDefault(s.Name))).Select(s => s.Caption)];
    }

    /// <summary>
    /// Checks the store with its current settings (<see cref="FileStoreHandler.TestAsync"/>); throws with the reason
    /// (<see cref="FileStoreErrors.InvalidSettings"/>, or <see cref="FileStoreErrors.Unavailable"/> if it does not run here).
    /// </summary>
    public async Task TestAsync(string environment, string code, CancellationToken cancellationToken = default)
    {
        if (await MissingSettingsAsync(environment, code, cancellationToken) is { Count: > 0 } missing)
            throw new PlatformException(T("Fill in {0} first. ({1})", string.Join(", ", missing), FileStoreErrors.InvalidSettings));
        IBlobStore store;
        if (FileStoreCodes.IsBuiltIn(code))
            store = settings.BuiltIn(code)!;
        else if (registry.Find(environment) is { IsControlPlane: false } runtime)
            store = For(runtime, code);
        else
            throw new PlatformException(T("Environment {0} does not run in this process, so its file store cannot be tested from here. ({1})", environment, FileStoreErrors.Unavailable));
        // Each environment's own database: nothing to reach.
        if (store.StoredWithEnvironmentDatabase) return;
        try
        {
            if (store is HandlerBlobStore handler)
                await handler.TestAsync(cancellationToken);
            else
                await foreach (var _ in store.ListAsync("env/", cancellationToken))
                    break;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not PlatformException)
        {
            throw new PlatformException(T("The file store does not work with these settings: {0} ({1})", ex.Message, FileStoreErrors.InvalidSettings));
        }
    }

    /// <summary>
    /// The stores the files of a database record (normalized), read straight from it so it works for an environment that is
    /// not loaded here or a saved copy. Empty if the database has no files table.
    /// </summary>
    public async Task<IReadOnlyList<string>> CodesInDatabaseAsync(string database, CancellationToken cancellationToken = default)
    {
        await using var connection = new Npgsql.NpgsqlConnection(registry.ConnectionStringFor(database, maxPoolSize: 1));
        await connection.OpenAsync(cancellationToken);
        try
        {
            await using var command = new Npgsql.NpgsqlCommand("select distinct storage from dotfoundry.stored_file", connection);
            var codes = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                codes.Add(Normalize(reader.IsDBNull(0) ? null : reader.GetString(0)));
            return [.. codes.Distinct(StringComparer.Ordinal)];
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState is Npgsql.PostgresErrorCodes.UndefinedColumn)
        {
            return [settings.Current.LegacyStore];
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState is Npgsql.PostgresErrorCodes.UndefinedTable or Npgsql.PostgresErrorCodes.InvalidSchemaName)
        {
            return [];
        }
    }

    /// <summary>
    /// Bytes of a database's files and how many of them live in the database itself (already part of its size).
    /// </summary>
    public async Task<(long Total, long InDatabase)> FileBytesAsync(string database, CancellationToken cancellationToken = default)
    {
        await using var connection = new Npgsql.NpgsqlConnection(registry.ConnectionStringFor(database, maxPoolSize: 2));
        await connection.OpenAsync(cancellationToken);
        var legacyInDatabase = settings.Current.LegacyStore == FileStoreCodes.Database;
        try
        {
            await using var command = new Npgsql.NpgsqlCommand(
                "select coalesce(sum(size), 0), coalesce(sum(size) filter (where storage = @database or (storage = '' and @legacy)), 0) from dotfoundry.stored_file", connection);
            command.Parameters.AddWithValue("database", FileStoreCodes.Database);
            command.Parameters.AddWithValue("legacy", legacyInDatabase);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return (reader.GetInt64(0), reader.GetInt64(1));
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState is Npgsql.PostgresErrorCodes.UndefinedColumn)
        {
            await using var command = new Npgsql.NpgsqlCommand("select coalesce(sum(size), 0) from dotfoundry.stored_file", connection);
            var total = System.Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
            return (total, legacyInDatabase ? total : 0);
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState is Npgsql.PostgresErrorCodes.UndefinedTable or Npgsql.PostgresErrorCodes.InvalidSchemaName)
        {
            return (0, 0);
        }
    }

    /// <summary>
    /// The stores outside the database that hold files of <paramref name="database"/>: copying, trashing or purging an
    /// environment handles their prefix. An extension's store needs its environment loaded in this process; otherwise
    /// <see cref="FileStoreErrors.NotHere"/>.
    /// </summary>
    public async Task<IReadOnlyList<(string Code, IBlobStore Store)>> ExternalStoresAsync(string database, string? environment, CancellationToken cancellationToken = default)
    {
        var codes = (await CodesInDatabaseAsync(database, cancellationToken)).ToList();
        if (environment is not null && await ChoiceAsync(environment, cancellationToken) is { } choice)
            codes.Add(choice);
        var result = new List<(string, IBlobStore)>();
        var seen = new HashSet<IBlobStore>(ReferenceEqualityComparer.Instance);
        foreach (var code in codes.Distinct(StringComparer.Ordinal))
        {
            IBlobStore store;
            if (settings.BuiltIn(code) is { } builtIn)
                store = builtIn;
            else if (environment is not null && registry.Find(environment) is { IsControlPlane: false } runtime)
                store = For(runtime, code);
            else
                throw new StorageException(T("Files of {0} are in the extension store {1}, which only runs where the environment is loaded. ({2})", environment ?? database, code, FileStoreErrors.NotHere));
            if (store.StoredWithEnvironmentDatabase || !seen.Add(store)) continue;
            result.Add((code, store));
        }
        return result;
    }

    /// <summary>
    /// Rejects a new model (<see cref="FileStoreErrors.InUse"/>) that drops a handler the environment uses: its chosen store,
    /// the target of an open migration or the store of any of its files.
    /// </summary>
    public async Task EnsureAvailableAsync(EnvironmentRuntime environment, MetadataModel model, CancellationToken cancellationToken = default)
    {
        if (environment.IsControlPlane) return;
        var used = new List<string>(await CodesInDatabaseAsync(environment.DatabaseName, cancellationToken));
        _choices.TryRemove(environment.Name, out _);
        if (await ChoiceAsync(environment.Name, cancellationToken) is { } choice) used.Add(choice);
        await using (var context = await ControlContextAsync())
            used.AddRange(await context.Set<FileMigration>().AsNoTracking()
                .Where(m => m.Environment == environment.Name && (m.Status == FileMigrationStatus.Pending || m.Status == FileMigrationStatus.Running))
                .Select(m => m.Target).ToListAsync(cancellationToken));
        var missing = used.Distinct(StringComparer.Ordinal).Where(c => !FileStoreCodes.IsBuiltIn(c) && model.FindFileStore(c) is null).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException(T("The file store {0} is in use in environment {1}: choose another store and wait for its file migration before uninstalling it. ({2})",
                string.Join(", ", missing), environment.Name, FileStoreErrors.InUse));
    }

    /// <summary>A copied environment uses the same store as its source, with the same settings.</summary>
    public async Task CopyConfigurationAsync(string source, string target, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var context = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
        await UnitOfWorkScope.RunAsync(new SingleContextFactory(context), async db =>
        {
            var from = await db.Set<TenantEnvironment>().AsNoTracking().FirstOrDefaultAsync(e => e.Name == source, cancellationToken);
            if (await db.Set<TenantEnvironment>().FirstOrDefaultAsync(e => e.Name == target, cancellationToken) is { } to && from is not null)
                to.FileStore = from.FileStore;
            var existing = await db.Set<EnvironmentFileStore>().Where(s => s.Environment == target).ToListAsync(cancellationToken);
            db.RemoveRange(existing);
            foreach (var row in await db.Set<EnvironmentFileStore>().AsNoTracking().Where(s => s.Environment == source).ToListAsync(cancellationToken))
                db.Add(new EnvironmentFileStore
                {
                    Id = Guid.CreateVersion7(), Environment = target, Code = row.Code, Caption = row.Caption, ExtensionId = row.ExtensionId,
                    Schema = row.Schema, Settings = row.Settings, Available = row.Available, DetectedAt = row.DetectedAt,
                });
        }, cancellationToken);
        Invalidate(target);
    }

    /// <summary>The environment's settings for a handler, converted to its settings type.</summary>
    internal async Task<object?> SettingsObjectAsync(EnvironmentRuntime environment, FileStoreMetadata store, CancellationToken cancellationToken)
    {
        if (store.SettingsType is null) return null;
        var row = await ConfigAsync(environment.Name, store.Code, cancellationToken);
        var values = row is null ? [] : Values(row);
        var instance = Activator.CreateInstance(store.SettingsType)!;
        foreach (var setting in store.Settings)
            if (values.TryGetValue(setting.Name, out var text) && !string.IsNullOrEmpty(text) && Convert(setting.Type, text, out var value))
                setting.Property.SetValue(instance, value);
        return instance;
    }

    private async Task<EnvironmentFileStore?> ConfigAsync(string environment, string code, CancellationToken cancellationToken, bool fresh = false)
    {
        if (!fresh && _configs.TryGetValue((environment, code), out var cached) && DateTime.UtcNow - cached.ReadAt < Lifetime) return cached.Row;
        await using var context = await ControlContextAsync();
        var row = await context.Set<EnvironmentFileStore>().AsNoTracking().FirstOrDefaultAsync(s => s.Environment == environment && s.Code == code, cancellationToken);
        _configs[(environment, code)] = (row, DateTime.UtcNow);
        return row;
    }

    private async Task<PlatformDbContext> ControlContextAsync()
    {
        var scope = scopes.CreateAsyncScope();
        var context = registry.ControlPlane.CreateContext(scope.ServiceProvider.GetRequiredService<EntityHooksInterceptor>());
        await scope.DisposeAsync();
        return context;
    }

    private sealed record SchemaEntry(string Name, string Caption, FileStoreSettingType Type, bool Secret, bool Required);

    private static IReadOnlyList<SchemaEntry> Schema(EnvironmentFileStore row)
        => JsonSerializer.Deserialize<List<SchemaEntry>>(row.Schema) ?? [];

    private static Dictionary<string, string> StoredValues(EnvironmentFileStore row)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(string.IsNullOrWhiteSpace(row.Settings) ? "{}" : row.Settings) ?? [];

    /// <summary>The values with secrets decrypted (one that cannot be decrypted counts as empty).</summary>
    private Dictionary<string, string> Values(EnvironmentFileStore row)
    {
        var values = StoredValues(row);
        foreach (var secret in Schema(row).Where(s => s.Secret))
        {
            if (!values.TryGetValue(secret.Name, out var stored)) continue;
            try
            {
                values[secret.Name] = _protector?.Unprotect(stored) ?? stored;
            }
            catch (System.Security.Cryptography.CryptographicException ex)
            {
                logger.LogError(ex, "Setting {Setting} of file store {Store} in {Environment} cannot be decrypted; enter it again in the Admin center.", secret.Name, row.Code, row.Environment);
                values.Remove(secret.Name);
            }
        }
        return values;
    }

    private string Protect(string value) => _protector?.Protect(value) ?? value;

    private static bool Convert(FileStoreSettingType type, string text, out object? value)
    {
        value = null;
        switch (type)
        {
            case FileStoreSettingType.Text: value = text; return true;
            case FileStoreSettingType.Boolean when bool.TryParse(text, out var b): value = b; return true;
            case FileStoreSettingType.Integer when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i): value = i; return true;
            case FileStoreSettingType.BigInteger when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l): value = l; return true;
            case FileStoreSettingType.Decimal when decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d): value = d; return true;
            default: return false;
        }
    }
}

/// <summary>
/// An extension's <see cref="FileStoreHandler"/> seen as a store: each operation creates the handler inside an extension
/// execution of its environment (injection, outbound rules, the environment's private address allow-list) with the
/// environment's settings.
/// </summary>
internal sealed class HandlerBlobStore(FileStores stores, EnvironmentRuntime environment, FileStoreMetadata store) : IBlobStore
{
    public Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken = default)
        => RunAsync(handler => handler.PutAsync(key, content, length, contentType, cancellationToken), cancellationToken);

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
        => RunAsync(handler => handler.OpenReadAsync(key, cancellationToken), cancellationToken);

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
        => RunAsync(handler => handler.DeleteAsync(key, cancellationToken), cancellationToken);

    public async IAsyncEnumerable<BlobInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Listed whole inside one execution: the ambient execution does not survive between the iterator's steps.
        var items = await RunAsync(handler => ListAllAsync(handler, prefix, cancellationToken), cancellationToken);
        foreach (var item in items)
            yield return new BlobInfo(item.Key, item.Size, item.LastModified);
    }

    public Task<int> CopyPrefixAsync(string sourcePrefix, string targetPrefix, CancellationToken cancellationToken = default)
        => RunAsync(async handler =>
        {
            var items = await ListAllAsync(handler, sourcePrefix, cancellationToken);
            foreach (var item in items)
                await handler.CopyAsync(item.Key, targetPrefix + item.Key[sourcePrefix.Length..], cancellationToken);
            return items.Count;
        }, cancellationToken);

    public Task<int> DeletePrefixAsync(string prefix, CancellationToken cancellationToken = default)
        => RunAsync(async handler =>
        {
            var items = await ListAllAsync(handler, prefix, cancellationToken);
            foreach (var item in items)
                await handler.DeleteAsync(item.Key, cancellationToken);
            return items.Count;
        }, cancellationToken);

    public Task<Uri?> DownloadUriAsync(string key, string fileName, string contentType, bool inline = false, CancellationToken cancellationToken = default)
        => RunAsync(handler => handler.DownloadUriAsync(key, fileName, contentType, inline, cancellationToken), cancellationToken);

    public Task TestAsync(CancellationToken cancellationToken)
        => RunAsync(handler => handler.TestAsync(cancellationToken), cancellationToken);

    private static async Task<List<FileStoreItem>> ListAllAsync(FileStoreHandler handler, string prefix, CancellationToken cancellationToken)
    {
        var items = new List<FileStoreItem>();
        await foreach (var item in handler.ListAsync(prefix, cancellationToken))
            if (item.Key.StartsWith(prefix, StringComparison.Ordinal))
                items.Add(item);
        return items;
    }

    private Task RunAsync(Func<FileStoreHandler, Task> call, CancellationToken cancellationToken)
        => RunAsync(async handler => { await call(handler); return 0; }, cancellationToken);

    private async Task<TResult> RunAsync<TResult>(Func<FileStoreHandler, Task<TResult>> call, CancellationToken cancellationToken)
    {
        // The model may have been replaced since this store was resolved: always use the current handler type.
        var metadata = environment.Services.Model.FindFileStore(store.Code)
            ?? throw new StorageException(T("The file store {0} is not installed in environment {1}. ({2})", store.Code, environment.Name, FileStoreErrors.Unavailable));
        var settings = await stores.SettingsObjectAsync(environment, metadata, cancellationToken);
        await using var scope = environment.CreateScope(stores.Scopes);
        await using var context = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>().CreateDbContextAsync(cancellationToken);
        // Opened here and not in a helper: the ambient execution is an AsyncLocal, lost when an async helper returns.
        await using var execution = ExtensionExecution.Begin(context, scope.ServiceProvider, environment.Services);
        var handler = (FileStoreHandler)execution.CreateInstance(metadata.ClrType);
        handler.SettingsValue = settings;
        return await call(handler);
    }
}

/// <summary>
/// The stores of one environment, for the services that read and write its files (<see cref="FileStorage"/>, the email
/// outbox, copying companies). Scoped to the session's environment; tests can build one over a single store.
/// </summary>
public sealed class EnvironmentFileStores
{
    private readonly Func<CancellationToken, Task<(string Code, IBlobStore Store)>> _active;
    private readonly Func<string?, IBlobStore> _forFile;
    private readonly Func<long> _maxFileSize;
    private readonly Func<string?, string> _normalize;

    private EnvironmentFileStores(string database, Func<CancellationToken, Task<(string, IBlobStore)>> active, Func<string?, IBlobStore> forFile, Func<long> maxFileSize,
        Func<string?, string> normalize)
    {
        Database = database;
        _active = active;
        _forFile = forFile;
        _maxFileSize = maxFileSize;
        _normalize = normalize;
    }

    /// <summary>The store code a file's <see cref="StoredFile.Storage"/> means.</summary>
    public string Normalize(string? storage) => _normalize(storage);

    /// <summary>The environment's database: the object keys start with it.</summary>
    public string Database { get; }

    /// <summary>Maximum size of an uploaded file, in bytes.</summary>
    public long MaxFileSize => _maxFileSize();

    /// <summary>The store new files go to, and its code (recorded on each file).</summary>
    public Task<(string Code, IBlobStore Store)> ActiveAsync(CancellationToken cancellationToken = default) => _active(cancellationToken);

    /// <summary>The store a file lives in, by its <see cref="StoredFile.Storage"/>.</summary>
    public IBlobStore ForFile(string? storage) => _forFile(storage);

    /// <summary>The object key of a file of this environment.</summary>
    public string KeyOf(Guid id) => FileStorage.KeyOf(Database, id);

    public static EnvironmentFileStores For(FileStores stores, EnvironmentRuntime environment)
        => new(environment.DatabaseName, token => stores.ActiveAsync(environment, token), storage => stores.ForFile(environment, storage), () => stores.Settings.Current.MaxFileSize,
            stores.Normalize);

    /// <summary>Every file in one store, whatever it records (tests and tools).</summary>
    public static EnvironmentFileStores Single(IBlobStore store, string database, long maxFileSize = 2L * 1024 * 1024 * 1024)
        => new(database, _ => Task.FromResult((string.Empty, store)), _ => store, () => maxFileSize, _ => string.Empty);
}
