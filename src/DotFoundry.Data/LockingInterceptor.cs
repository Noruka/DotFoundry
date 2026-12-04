using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data;

/// <summary>
/// Bloqueos de filas desde el código de las extensiones (03/12/2026, punto 2.6 del repaso):
/// <list type="bullet">
/// <item>Al compilar una consulta, cambia <see cref="QueryLocking.ForUpdate{T}"/> por una etiqueta de EF Core
/// (<c>TagWith</c>) y rechaza los agregados, que PostgreSQL no bloquea (<c>DF0193</c>).</item>
/// <item>Al ejecutar un comando con esa etiqueta, añade <c>FOR UPDATE OF</c> la tabla raíz (no las de un <c>LEFT JOIN</c>,
/// que PostgreSQL no admite), con <c>NOWAIT</c> o <c>SKIP LOCKED</c> si se pidió.</item>
/// <item>Al abrir una transacción, fija la espera máxima de un bloqueo (<c>SET LOCAL lock_timeout</c>), así una sesión
/// no espera indefinidamente a otra.</item>
/// </list>
/// </summary>
public sealed class LockingInterceptor(TimeSpan lockTimeout) : IDbCommandInterceptor, IDbTransactionInterceptor
{
    /// <summary>
    /// La parte que rescribe las consultas: una sola instancia para todos los contextos, porque EF Core guarda un proveedor
    /// de servicios interno por cada juego de interceptores de consulta.
    /// </summary>
    public static readonly IInterceptor Queries = new QueryRewriter();

    private sealed class QueryRewriter : IQueryExpressionInterceptor
    {
        public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData) => Rewrite(queryExpression);
    }

    /// <summary>Código de error de <see cref="QueryLocking.ForUpdate{T}"/> sobre un agregado.</summary>
    public const string ForUpdateOnAggregate = "DF0193";

    private const string Tag = "dotfoundry:for-update:";

    private static readonly System.Reflection.MethodInfo TagWithMethod = typeof(EntityFrameworkQueryableExtensions)
        .GetMethods().Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.TagWith) && m.GetParameters().Length == 2);

    private static readonly HashSet<string> Aggregates =
    [
        nameof(Queryable.Count), nameof(Queryable.LongCount), nameof(Queryable.Sum), nameof(Queryable.Average), nameof(Queryable.Min),
        nameof(Queryable.Max), nameof(Queryable.Any), nameof(Queryable.All), nameof(Queryable.Contains), nameof(Queryable.GroupBy),
        nameof(Queryable.Distinct), nameof(Queryable.Aggregate),
        "CountAsync", "LongCountAsync", "SumAsync", "AverageAsync", "MinAsync", "MaxAsync", "AnyAsync", "AllAsync", "ContainsAsync",
    ];

    public TimeSpan LockTimeout => lockTimeout;

    private static Expression Rewrite(Expression queryExpression)
    {
        var rewriter = new ForUpdateRewriter();
        var rewritten = rewriter.Visit(queryExpression);
        if (!rewriter.Found) return queryExpression;
        if (rewriter.Aggregate is { } aggregate)
            throw new PlatformException(T("ForUpdate cannot lock the rows of {0}: read the rows with ForUpdate and count or add them up afterwards.", aggregate) + $" ({ForUpdateOnAggregate})");
        return rewritten;
    }

    /// <summary>Si la cadena de métodos de una consulta pasa por <see cref="QueryLocking.ForUpdate{T}"/>.</summary>
    private static bool Marked(Expression source)
    {
        while (source is MethodCallExpression call && call.Arguments.Count > 0)
        {
            if (call.Method.IsGenericMethod && QueryLocking.Markers.ContainsKey(call.Method.GetGenericMethodDefinition())) return true;
            source = call.Arguments[0];
        }
        return false;
    }

    /// <summary>Quita las marcas de bloqueo (la más estricta gana) y apunta si hay un agregado por encima de ellas.</summary>
    private sealed class ForUpdateRewriter : ExpressionVisitor
    {
        public bool Found { get; private set; }
        public string? Aggregate { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.IsGenericMethod && QueryLocking.Markers.TryGetValue(node.Method.GetGenericMethodDefinition(), out var wait))
            {
                Found = true;
                var source = Visit(node.Arguments[0]);
                return Expression.Call(TagWithMethod.MakeGenericMethod(node.Method.GetGenericArguments()[0]), source, Expression.Constant(Tag + wait));
            }
            // Un agregado cuya fuente lleva la marca (no uno dentro de un predicado sobre otra tabla).
            if (Aggregate is null && Aggregates.Contains(node.Method.Name) && node.Arguments.Count > 0
                && (node.Method.DeclaringType == typeof(Queryable) || node.Method.DeclaringType == typeof(EntityFrameworkQueryableExtensions))
                && Marked(node.Arguments[0]))
                Aggregate = node.Method.Name.Replace("Async", "", StringComparison.Ordinal);
            return base.VisitMethodCall(node);
        }
    }

    public InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        AddLocking(command);
        return result;
    }

    public ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        AddLocking(command);
        return ValueTask.FromResult(result);
    }

    /// <summary>Añade la cláusula de bloqueo al final de un comando marcado.</summary>
    public static void AddLocking(DbCommand command)
    {
        var text = command.CommandText;
        var at = text.IndexOf(Tag, StringComparison.Ordinal);
        if (at < 0) return;
        var end = text.IndexOf('\n', at);
        var wait = Enum.Parse<LockWait>(text[(at + Tag.Length)..(end < 0 ? text.Length : end)].Trim());
        var alias = RootAlias(text);
        var clause = (alias is null ? " FOR UPDATE" : $" FOR UPDATE OF {alias}") + wait switch
        {
            LockWait.NoWait => " NOWAIT",
            LockWait.SkipLocked => " SKIP LOCKED",
            _ => "",
        };
        command.CommandText = text.TrimEnd().TrimEnd(';') + clause;
    }

    /// <summary>El alias de lo primero que sigue al <c>FROM</c> de la consulta principal (una tabla o una subconsulta), o null.</summary>
    public static string? RootAlias(string sql)
    {
        var depth = 0;
        var quoted = false;
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c == '\'' ) { quoted = !quoted; continue; }
            if (quoted) continue;
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') { i = sql.IndexOf('\n', i) is var nl && nl < 0 ? sql.Length : nl; continue; }
            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (depth == 0 && IsWord(sql, i, "FROM"))
            {
                var j = i + 4;
                while (j < sql.Length && char.IsWhiteSpace(sql[j])) j++;
                if (j < sql.Length && sql[j] == '(')
                {
                    // Una subconsulta: su alias va tras el paréntesis que la cierra.
                    var inner = 0;
                    for (; j < sql.Length; j++)
                    {
                        if (sql[j] == '(') inner++;
                        else if (sql[j] == ')' && --inner == 0) { j++; break; }
                    }
                }
                else
                {
                    while (j < sql.Length && !char.IsWhiteSpace(sql[j])) j++;
                }
                var rest = sql[j..].TrimStart();
                if (!rest.StartsWith("AS ", StringComparison.OrdinalIgnoreCase)) return null;
                rest = rest[3..].TrimStart();
                var length = 0;
                if (rest.StartsWith('"')) length = rest.IndexOf('"', 1) + 1;
                else while (length < rest.Length && (char.IsLetterOrDigit(rest[length]) || rest[length] == '_')) length++;
                return length > 0 ? rest[..length] : null;
            }
        }
        return null;
    }

    private static bool IsWord(string sql, int i, string word)
        => string.Compare(sql, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
            && (i == 0 || !char.IsLetterOrDigit(sql[i - 1]) && sql[i - 1] != '_' && sql[i - 1] != '"')
            && (i + word.Length >= sql.Length || char.IsWhiteSpace(sql[i + word.Length]));

    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        using var command = SetTimeout(connection, result);
        command.ExecuteNonQuery();
        return result;
    }

    public async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        await using var command = SetTimeout(connection, result);
        await command.ExecuteNonQueryAsync(cancellationToken);
        return result;
    }

    private DbCommand SetTimeout(DbConnection connection, DbTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SET LOCAL lock_timeout = '{(long)lockTimeout.TotalMilliseconds}ms'";
        return command;
    }
}
