using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using DotFoundry.Data;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace DotFoundry.Runtime.Storage;

/// <summary>
/// Objects inside each environment's own PostgreSQL database, in <c>dotfoundry.storage_object</c> (one row per object) and
/// <c>dotfoundry.storage_chunk</c> (the content in fixed-size pieces, so neither writing nor reading ever holds a whole
/// file in memory). Keys must start with an environment prefix (<c>env/{database}/</c>): the database named there holds
/// the object. Because the files live with the data, copying, backing up, moving to the trash or restoring an environment's
/// database carries its files without any extra step (<see cref="IBlobStore.StoredWithEnvironmentDatabase"/>).
/// </summary>
public sealed class DatabaseBlobStore(Func<string, string> connectionStringFor) : IBlobStore
{
    /// <summary>Size of each stored piece of content.</summary>
    public const int ChunkSize = 1024 * 1024;

    private const string Schema = "dotfoundry";
    private const string Objects = Schema + ".storage_object";
    private const string Chunks = Schema + ".storage_chunk";

    private readonly ConcurrentDictionary<string, Task> _ready = new(StringComparer.Ordinal);

    public bool StoredWithEnvironmentDatabase => true;

    public Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken = default)
    {
        var (database, local) = Split(key);
        var start = content.CanSeek ? content.Position : -1;
        return RunAsync(database, async connection =>
        {
            // A retry after the tables were recreated starts the content again, if the stream allows it.
            if (start >= 0) content.Position = start;
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await ExecuteAsync(connection, $"delete from {Objects} where key = @key", cancellationToken, ("key", local));
            await ExecuteAsync(connection, $"insert into {Objects} (key, size, content_type, chunk_size, modified_at) values (@key, 0, @type, @chunk, now())",
                cancellationToken, ("key", local), ("type", contentType), ("chunk", ChunkSize));
            await using var insert = new NpgsqlCommand($"insert into {Chunks} (key, no, data) values (@key, @no, @data)", connection);
            insert.Parameters.AddWithValue("key", local);
            var number = insert.Parameters.Add("no", NpgsqlDbType.Integer);
            var data = insert.Parameters.Add("data", NpgsqlDbType.Bytea);
            var buffer = new byte[ChunkSize];
            long size = 0;
            for (var no = 0; ; no++)
            {
                var filled = await content.ReadAtLeastAsync(buffer, ChunkSize, throwOnEndOfStream: false, cancellationToken);
                if (filled == 0) break;
                number.Value = no;
                data.Value = new ArraySegment<byte>(buffer, 0, filled);
                await insert.ExecuteNonQueryAsync(cancellationToken);
                size += filled;
                if (filled < ChunkSize) break;
            }
            await ExecuteAsync(connection, $"update {Objects} set size = @size where key = @key", cancellationToken, ("key", local), ("size", size));
            await transaction.CommitAsync(cancellationToken);
            return 0;
        }, cancellationToken);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var (database, local) = Split(key);
        var header = await RunAsync(database, async connection =>
        {
            await using var command = new NpgsqlCommand($"select size, chunk_size from {Objects} where key = @key", connection);
            command.Parameters.AddWithValue("key", local);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken) ? (reader.GetInt64(0), reader.GetInt32(1)) : ((long, int)?)null;
        }, cancellationToken);
        return header is var (size, chunkSize) ? new ChunkedReadStream(connectionStringFor(database), local, size, chunkSize) : null;
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var (database, local) = Split(key);
        return RunAsync(database, connection => ExecuteAsync(connection, $"delete from {Objects} where key = @key", cancellationToken, ("key", local)), cancellationToken);
    }

    public async IAsyncEnumerable<BlobInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (database, local) = SplitPrefix(prefix);
        var environment = FileStorage.EnvironmentPrefix(database);
        var list = await RunAsync(database, async connection =>
        {
            await using var command = new NpgsqlCommand($"select key, size, modified_at from {Objects} where starts_with(key, @prefix) order by key", connection);
            command.Parameters.AddWithValue("prefix", local);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var result = new List<BlobInfo>();
            while (await reader.ReadAsync(cancellationToken))
                result.Add(new BlobInfo(environment + reader.GetString(0), reader.GetInt64(1), reader.GetFieldValue<DateTimeOffset>(2)));
            return result;
        }, cancellationToken);
        foreach (var blob in list) yield return blob;
    }

    public async Task<int> CopyPrefixAsync(string sourcePrefix, string targetPrefix, CancellationToken cancellationToken = default)
    {
        var (sourceDatabase, sourceLocal) = SplitPrefix(sourcePrefix);
        var (targetDatabase, targetLocal) = SplitPrefix(targetPrefix);
        if (sourceDatabase == targetDatabase)
        {
            // Same database: copied by the server, without the bytes passing through the application.
            return await RunAsync(sourceDatabase, async connection =>
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                var parameters = new (string, object)[] { ("source", sourceLocal), ("target", targetLocal), ("length", sourceLocal.Length + 1) };
                const string renamed = "@target || substr(key, @length)";
                await ExecuteAsync(connection, $"delete from {Objects} where key in (select {renamed} from {Objects} where starts_with(key, @source))", cancellationToken, parameters);
                var count = await ExecuteAsync(connection, $"insert into {Objects} (key, size, content_type, chunk_size, modified_at) " +
                    $"select {renamed}, size, content_type, chunk_size, now() from {Objects} where starts_with(key, @source)", cancellationToken, parameters);
                await ExecuteAsync(connection, $"insert into {Chunks} (key, no, data) select {renamed}, no, data from {Chunks} where starts_with(key, @source)", cancellationToken, parameters);
                await transaction.CommitAsync(cancellationToken);
                return count;
            }, cancellationToken);
        }
        var copied = 0;
        await foreach (var blob in ListAsync(sourcePrefix, cancellationToken))
        {
            await using var content = await OpenReadAsync(blob.Key, cancellationToken);
            if (content is null) continue;
            var name = blob.Key[(blob.Key.LastIndexOf('/') + 1)..];
            await PutAsync(targetPrefix + blob.Key[sourcePrefix.Length..], content, content.Length, ContentTypes.For(name), cancellationToken);
            copied++;
        }
        return copied;
    }

    public Task<int> DeletePrefixAsync(string prefix, CancellationToken cancellationToken = default)
    {
        var (database, local) = SplitPrefix(prefix);
        return RunAsync(database, connection => ExecuteAsync(connection, $"delete from {Objects} where starts_with(key, @prefix)", cancellationToken, ("prefix", local)), cancellationToken);
    }

    /// <summary>Always through the application: the database has no address of its own for the browser.</summary>
    public Task<Uri?> DownloadUriAsync(string key, string fileName, string contentType, bool inline = false, CancellationToken cancellationToken = default)
        => Task.FromResult<Uri?>(null);

    /// <summary>
    /// Moves the objects a previous file store left (a <see cref="LocalDiskBlobStore"/> folder) into the databases of
    /// <paramref name="databases"/>, deleting each file once it is stored. Objects of other databases are left where they
    /// are. Returns how many were moved; run at startup, so switching an installation to this store keeps its files.
    /// </summary>
    public async Task<int> ImportAsync(IBlobStore source, IEnumerable<string> databases, ILogger logger, CancellationToken cancellationToken = default)
    {
        var moved = 0;
        foreach (var database in databases.Distinct(StringComparer.Ordinal))
        {
            var prefix = FileStorage.EnvironmentPrefix(database);
            var blobs = new List<BlobInfo>();
            await foreach (var blob in source.ListAsync(prefix, cancellationToken)) blobs.Add(blob);
            foreach (var blob in blobs)
            {
                await using (var content = await source.OpenReadAsync(blob.Key, cancellationToken))
                {
                    if (content is null) continue;
                    var name = blob.Key[(blob.Key.LastIndexOf('/') + 1)..];
                    await PutAsync(blob.Key, content, blob.Size, ContentTypes.For(name), cancellationToken);
                }
                await source.DeleteAsync(blob.Key, cancellationToken);
                moved++;
            }
            if (blobs.Count > 0)
                logger.LogInformation("{Count} files of {Database} moved from the previous file storage into the database.", blobs.Count, database);
        }
        return moved;
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a connection to <paramref name="database"/>, creating the tables the first time.
    /// If they are missing (the database was dropped and created again under the same name), they are created again
    /// and the work is retried once.
    /// </summary>
    private async Task<T> RunAsync<T>(string database, Func<NpgsqlConnection, Task<T>> work, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionStringFor(database));
                await connection.OpenAsync(cancellationToken);
                var ready = _ready.GetOrAdd(database, _ => CreateTablesAsync(connection, cancellationToken));
                try
                {
                    await ready;
                }
                catch
                {
                    _ready.TryRemove(new KeyValuePair<string, Task>(database, ready));
                    throw;
                }
                return await work(connection);
            }
            catch (PostgresException ex) when (attempt == 0 && ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName)
            {
                _ready.TryRemove(database, out _);
            }
            catch (NpgsqlException ex)
            {
                throw new StorageException($"Storage error in database '{database}': {ex.Message}", ex);
            }
        }
    }

    private static async Task CreateTablesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        // One statement batch is one transaction, so the lock is released when it ends; it keeps two first uploads at once
        // from both creating the tables.
        await ExecuteAsync(connection, $"""
            select pg_advisory_xact_lock(hashtext('{Objects}'));
            create schema if not exists {Schema};
            create table if not exists {Objects} (
                key text primary key,
                size bigint not null,
                content_type text not null,
                chunk_size integer not null,
                modified_at timestamptz not null);
            create table if not exists {Chunks} (
                key text not null references {Objects} (key) on delete cascade,
                no integer not null,
                data bytea not null,
                primary key (key, no));
            """, cancellationToken);
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The database a key belongs to and the key inside it.</summary>
    private static (string Database, string Local) Split(string key)
    {
        var (database, local) = SplitPrefix(key);
        if (local.Length == 0 || local.Split('/').Any(part => part is "" or "." or ".."))
            throw new StorageException($"'{key}' is not a valid storage key.");
        return (database, local);
    }

    private static (string Database, string Local) SplitPrefix(string prefix)
    {
        const string root = "env/";
        var end = prefix.StartsWith(root, StringComparison.Ordinal) ? prefix.IndexOf('/', root.Length) : -1;
        if (end <= root.Length)
            throw new StorageException($"'{prefix}' is not inside an environment: the database store keeps each environment's files in its own database.");
        return (prefix[root.Length..end], prefix[(end + 1)..]);
    }

    /// <summary>Reads an object one piece at a time; seekable, so downloads can serve byte ranges.</summary>
    private sealed class ChunkedReadStream(string connectionString, string key, long length, int chunkSize) : Stream
    {
        private byte[]? _chunk;
        private long _chunkNo = -1;
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => _position = value < 0 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
        }

        public override int Read(byte[] buffer, int offset, int count) => SyncOverAsync.Run(() => ReadAsync(buffer.AsMemory(offset, count)).AsTask());

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= length || buffer.Length == 0) return 0;
            var no = _position / chunkSize;
            if (no != _chunkNo)
            {
                _chunk = await LoadAsync(no, cancellationToken);
                _chunkNo = no;
            }
            var offset = (int)(_position - no * chunkSize);
            var count = Math.Min(buffer.Length, _chunk!.Length - offset);
            if (count <= 0) return 0;
            _chunk.AsMemory(offset, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        private async Task<byte[]> LoadAsync(long no, CancellationToken cancellationToken)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var command = new NpgsqlCommand($"select data from {Chunks} where key = @key and no = @no", connection);
                command.Parameters.AddWithValue("key", key);
                command.Parameters.AddWithValue("no", (int)no);
                return await command.ExecuteScalarAsync(cancellationToken) as byte[]
                    ?? throw new StorageException($"Storage error: part {no} of '{key}' is missing.");
            }
            catch (NpgsqlException ex)
            {
                throw new StorageException($"Storage error reading '{key}': {ex.Message}", ex);
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => length + offset,
        };

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
