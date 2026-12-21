using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using DotFoundry.Globalization;

namespace DotFoundry.Tables;

/// <summary>
/// An in-memory instance of a table: rows of <typeparamref name="TEntity"/> that are never written to the database and
/// disappear with the object. For buffers in the middle of a process (totals per customer before posting, a preview of
/// what will be created), and to show computed rows in a list from code (<see cref="Dialogs.IUserDialogs.LookupAsync{TPage, TEntity}(TemporaryTable{TEntity})"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The primary key is the table's (its <c>[Key]</c> properties in declaration order, or <c>SystemId</c> without
/// any) and is unique: adding a second row with the same key throws <c>DF0642</c>. A row without a <c>SystemId</c> gets
/// one, and an <c>[AutoIncrement]</c> key left at 0 gets the next number.</item>
/// <item><see cref="Query"/> is ordinary LINQ over the rows, sorted by the key; the async operators of
/// <c>DotFoundry.Linq</c> work on it too.</item>
/// <item>Nothing runs on its own: no save hooks (<c>OnInsert</c>…), no field rules, no table events, no permissions, no
/// company. Check rules with <see cref="IDataContext.CheckAsync{TEntity}"/> if they matter.</item>
/// <item>The table keeps the objects it is given. A row read with <see cref="IDataContext.Query{TEntity}()"/> is tracked
/// and its changes would be saved: copy it with <see cref="CopyFromAsync"/> or <see cref="TableEntity.Clone"/> first.</item>
/// <item>Changing the key of a row that is already in the table is allowed: the next lookup by key sees the new
/// value.</item>
/// <item>It is not thread-safe and lives as long as the variable that holds it.</item>
/// </list>
/// </remarks>
/// <example>
/// <code>
/// var totals = new TemporaryTable&lt;CustomerTotal&gt;();
/// foreach (var line in lines)
/// {
///     var total = totals.Find(line.CustomerNo) ?? totals.Add(new CustomerTotal { CustomerNo = line.CustomerNo });
///     total.Amount += line.Amount;
/// }
/// var picked = await context.LookupAsync&lt;CustomerTotals, CustomerTotal&gt;(totals);
/// </code>
/// </example>
public sealed class TemporaryTable<TEntity> : IReadOnlyCollection<TEntity> where TEntity : TableEntity
{
    private static readonly PropertyInfo[] KeyProperties = FindKeys();
    private static readonly PropertyInfo? AutoIncrementKey =
        KeyProperties is [{ } single] && single.PropertyType == typeof(int) && single.IsDefined(typeof(AutoIncrementAttribute), true) ? single : null;

    private readonly List<TEntity> _rows = [];
    private readonly Dictionary<RowKey, TEntity> _byKey = [];

    /// <summary>An empty temporary table.</summary>
    public TemporaryTable() { }

    /// <summary>A temporary table with these rows (see <see cref="Add"/>).</summary>
    public TemporaryTable(IEnumerable<TEntity> rows) => AddRange(rows);

    /// <summary>How many rows it has.</summary>
    public int Count => _rows.Count;

    /// <summary>Whether it has no rows.</summary>
    public bool IsEmpty => _rows.Count == 0;

    /// <summary>
    /// A query over the rows, sorted by the primary key: filter, sort, group and sum with LINQ as on a stored table. The
    /// rows it returns are the table's own objects: changing them changes the table.
    /// </summary>
    public IQueryable<TEntity> Query() => Sorted().AsQueryable();

    /// <summary>
    /// Adds a row and returns it. Throws <see cref="PlatformException"/> (<c>DF0642</c>) if a row with the same key is
    /// already there. A row without <c>SystemId</c> gets a new one; an <c>[AutoIncrement]</c> key left at 0 gets the
    /// highest number in the table plus one.
    /// </summary>
    public TEntity Add(TEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_rows.Contains(row))
            throw Duplicate(KeyOf(row));
        if (AutoIncrementKey is { } counter && (int)counter.GetValue(row)! == 0)
            counter.SetValue(row, _rows.Count == 0 ? 1 : _rows.Max(r => (int)counter.GetValue(r)!) + 1);
        if (row.SystemId == Guid.Empty)
            row.SystemId = Guid.NewGuid();
        var key = KeyOf(row);
        if (FindByKey(key) is not null)
            throw Duplicate(key);
        _rows.Add(row);
        _byKey[key] = row;
        return row;
    }

    /// <summary>Like <see cref="Add"/>, but returns false instead of throwing when the key is already there.</summary>
    public bool TryAdd(TEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            Add(row);
            return true;
        }
        catch (PlatformException ex) when (ex.Message.EndsWith($"({TemporaryTableErrors.DuplicateKey})", StringComparison.Ordinal))
        {
            return false;
        }
    }

    /// <summary>Adds several rows (<see cref="Add"/>); stops at the first duplicate key.</summary>
    public void AddRange(IEnumerable<TEntity> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows) Add(row);
    }

    /// <summary>
    /// Adds a copy (<see cref="TableEntity.Clone"/>) of every row of <paramref name="query"/>: changing the copies does not
    /// change the database. Returns how many it added. Throws <c>DF0642</c> if a key is already in the table.
    /// </summary>
    public async Task<int> CopyFromAsync(IQueryable<TEntity> query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = await Linq.AsyncQueryable.ToListAsync(query, cancellationToken);
        foreach (var row in rows) Add((TEntity)row.Clone());
        return rows.Count;
    }

    /// <summary>The row with that primary key (the values in the order of the <c>[Key]</c> properties), or null.</summary>
    public TEntity? Find(params object?[] key) => FindByKey(new RowKey(Normalize(key)));

    /// <summary>
    /// The row with that primary key; if it is not there, a <see cref="PlatformException"/> (<c>DF0643</c>) with the
    /// key, as <see cref="IDataContext.GetAsync{TEntity}"/> does for a stored table.
    /// </summary>
    public TEntity Get(params object?[] key)
        => Find(key) ?? throw new PlatformException(Translations.T("The temporary {0} does not exist. Identification fields and values: {1}", typeof(TEntity).Name, Describe(new RowKey(Normalize(key)))) + $" ({TemporaryTableErrors.RowNotFound})");

    /// <summary>Whether a row with that primary key is there.</summary>
    public bool Contains(params object?[] key) => Find(key) is not null;

    /// <summary>Removes the row; false if it was not in the table.</summary>
    public bool Remove(TEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!_rows.Remove(row)) return false;
        Reindex();
        return true;
    }

    /// <summary>Removes the rows that meet <paramref name="predicate"/> and returns how many.</summary>
    public int RemoveWhere(Func<TEntity, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var removed = _rows.RemoveAll(row => predicate(row));
        if (removed > 0) Reindex();
        return removed;
    }

    /// <summary>Removes every row.</summary>
    public void Clear()
    {
        _rows.Clear();
        _byKey.Clear();
    }

    /// <summary>The rows sorted by the primary key.</summary>
    public IEnumerator<TEntity> GetEnumerator() => Sorted().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The names of the primary key properties, in order.</summary>
    public static IReadOnlyList<string> KeyNames { get; } = [.. KeyProperties.Select(p => p.Name)];

    private List<TEntity> Sorted()
    {
        var sorted = new List<TEntity>(_rows);
        sorted.Sort((a, b) => KeyOf(a).CompareTo(KeyOf(b)));
        return sorted;
    }

    // The index can be stale if code changed a key in place: a hit is checked against the row's current key, and a
    // miss falls back to a scan that rebuilds it.
    private TEntity? FindByKey(RowKey key)
    {
        if (_byKey.TryGetValue(key, out var row) && KeyOf(row).Equals(key))
            return row;
        Reindex();
        return _byKey.GetValueOrDefault(key);
    }

    private void Reindex()
    {
        _byKey.Clear();
        foreach (var row in _rows) _byKey.TryAdd(KeyOf(row), row);
    }

    private static RowKey KeyOf(TEntity row) => new([.. KeyProperties.Select(p => p.GetValue(row))]);

    private static object?[] Normalize(object?[] key)
    {
        if (key.Length != KeyProperties.Length)
            throw new ArgumentException($"{typeof(TEntity).Name} has {KeyProperties.Length} key field(s) ({string.Join(", ", KeyNames)}) and {key.Length} value(s) were given.", nameof(key));
        var values = new object?[key.Length];
        for (var i = 0; i < key.Length; i++)
        {
            var type = Nullable.GetUnderlyingType(KeyProperties[i].PropertyType) ?? KeyProperties[i].PropertyType;
            values[i] = key[i] is null || type.IsInstanceOfType(key[i]) ? key[i]
                : type.IsEnum ? Enum.ToObject(type, key[i]!)
                : Convert.ChangeType(key[i], type, System.Globalization.CultureInfo.InvariantCulture);
        }
        return values;
    }

    private static PlatformException Duplicate(RowKey key)
        => new(Translations.T("The temporary {0} already exists. Identification fields and values: {1}", typeof(TEntity).Name, Describe(key)) + $" ({TemporaryTableErrors.DuplicateKey})");

    private static string Describe(RowKey key)
        => string.Join(", ", KeyProperties.Select((p, i) => $"{p.Name}='{key.Values[i]}'"));

    private static PropertyInfo[] FindKeys()
    {
        var keys = typeof(TEntity).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.IsDefined(typeof(KeyAttribute), true))
            .OrderBy(p => Depth(p.DeclaringType!))
            .ThenBy(p => p.MetadataToken)
            .ToArray();
        return keys.Length > 0 ? keys : [typeof(TableEntity).GetProperty(nameof(TableEntity.SystemId))!];
    }

    // Base class properties come before those of the derived class, as in the stored table.
    private static int Depth(Type type)
    {
        var depth = 0;
        for (var current = type.BaseType; current is not null; current = current.BaseType) depth++;
        return depth;
    }

    private readonly struct RowKey(object?[] values) : IEquatable<RowKey>, IComparable<RowKey>
    {
        public object?[] Values { get; } = values;

        public bool Equals(RowKey other)
        {
            for (var i = 0; i < Values.Length; i++)
                if (!Equals(Values[i], other.Values[i])) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is RowKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var value in Values) hash.Add(value);
            return hash.ToHashCode();
        }

        public int CompareTo(RowKey other)
        {
            for (var i = 0; i < Values.Length; i++)
            {
                var compared = (Values[i], other.Values[i]) switch
                {
                    (null, null) => 0,
                    (null, _) => -1,
                    (_, null) => 1,
                    (string a, string b) => string.CompareOrdinal(a, b),
                    (IComparable a, var b) => a.CompareTo(b),
                    _ => 0,
                };
                if (compared != 0) return compared;
            }
            return 0;
        }
    }
}

/// <summary>Error codes of temporary tables (<see cref="TemporaryTable{TEntity}"/>).</summary>
public static class TemporaryTableErrors
{
    /// <summary>A row was added with a key that is already in the temporary table.</summary>
    public const string DuplicateKey = "DF0642";

    /// <summary><see cref="TemporaryTable{TEntity}.Get"/> with a key that is not in the temporary table.</summary>
    public const string RowNotFound = "DF0643";
}
