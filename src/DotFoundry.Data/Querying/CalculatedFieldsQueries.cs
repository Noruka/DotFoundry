using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Diagnostics;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Calculated fields in queries from code: when a query is compiled, replaces each
/// <c>x.Field</c> of a FlowField or a <c>Sql</c> computed field with its subquery or expression (<see cref="FlowFields.Build"/>),
/// so <c>data.Query&lt;Customer&gt;().Where(c =&gt; c.Balance &gt; 0).OrderBy(c =&gt; c.Margin)</c> translates to SQL. An in-memory
/// computed field does not exist in the database: using it in a query throws with <c>DF0154</c>. A single instance for all
/// contexts, because EF Core keeps an internal service provider per set of query interceptors.
/// </summary>
public sealed class CalculatedFieldsQueries : IQueryExpressionInterceptor
{
    public static readonly IInterceptor Instance = new CalculatedFieldsQueries();

    private CalculatedFieldsQueries() { }

    public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
        => eventData.Context is PlatformDbContext context ? new Rewriter(context).Visit(queryExpression) : queryExpression;

    private sealed class Rewriter(PlatformDbContext context) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Member is not PropertyInfo property || node.Expression is null || !typeof(TableEntity).IsAssignableFrom(node.Expression.Type)
                || context.Metadata.FindTable(node.Expression.Type) is not { } table
                || table.Fields.FirstOrDefault(f => f.Property.Name == property.Name) is not { IsCalculated: true } field)
                return base.VisitMember(node);
            if (!field.IsSqlCalculated)
                throw new PlatformException(T("'{0}' is calculated in memory after the rows are read: it cannot be used in a query. Read the rows and use CalcFieldsAsync.", $"{table.ClrType.Name}.{property.Name}") + " (DF0154)");
            return FlowFields.Build(field, Visit(node.Expression), context.Query);
        }
    }
}
