using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Diagnostics;
using DotFoundry.Metadata;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Data.Querying;

/// <summary>
/// Los campos calculados en las consultas del código (03/12/2026, punto 2.1 del repaso): al compilar una consulta, cambia cada
/// <c>x.Campo</c> de un FlowField o de un computed <c>Sql</c> por su subconsulta o su expresión (<see cref="FlowFields.Build"/>),
/// así <c>data.Query&lt;Customer&gt;().Where(c =&gt; c.Balance &gt; 0).OrderBy(c =&gt; c.Margin)</c> se traduce a SQL. Un computed de
/// memoria no existe en la base de datos: usarlo en una consulta lanza con <c>DF0154</c>. Una sola instancia para todos los
/// contextos, porque EF Core guarda un proveedor de servicios interno por cada juego de interceptores de consulta.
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
