using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Data;

/// <summary>A rule that failed: its field, its text and how much it matters.</summary>
public sealed record ValidationFailure(FieldMetadata Field, string Message, Severity Severity, TableEntity Record)
{
    /// <summary>The failure as an error for the user, about the row and the field.</summary>
    public UserError ToUserError() => new(Message) { Record = Record, Field = Field.Key };
}

/// <summary>
/// Runs compiled field rules and change reactions (<see cref="FieldValidation"/>) over a row. Each rule's checks run in
/// order and stop at the first that fails; a rule whose <c>When</c> does not hold is skipped.
/// </summary>
public static class FieldValidationRunner
{
    /// <summary>
    /// The failures of the rules among <paramref name="validations"/> (reactions are skipped). <paramref name="page"/> is
    /// the page context for page rules, null for table rules.
    /// </summary>
    public static async Task<List<ValidationFailure>> CheckAsync(IEnumerable<FieldValidation> validations, TableEntity entity, IDataContext data,
        PageContext? page, PlatformDbContext? db, CancellationToken cancellationToken)
    {
        var scope = new ValidationScope(data, page, cancellationToken);
        var failures = new List<ValidationFailure>();
        foreach (var validation in validations)
        {
            if (validation.IsReaction) continue;
            var row = Row(entity, validation);
            if (validation.Definition.Conditions.Any(applies => !applies(row))) continue;
            var value = validation.Field.GetValue(entity);
            using var frame = Enter(db, validation);
            foreach (var check in validation.Definition.Checks)
            {
                if (await check.Test(row, value, scope)) continue;
                var message = check.Message?.Invoke(row) ?? check.DefaultMessage(validation.Field.Caption);
                failures.Add(new ValidationFailure(validation.Field, message, check.Severity, entity));
                break;
            }
            frame?.Check();
        }
        return failures;
    }

    /// <summary>Runs the change reactions among <paramref name="validations"/>, in order.</summary>
    public static async Task ReactAsync(IEnumerable<FieldValidation> validations, TableEntity entity, IDataContext data,
        PageContext? page, PlatformDbContext? db, CancellationToken cancellationToken)
    {
        var scope = new ValidationScope(data, page, cancellationToken);
        foreach (var validation in validations)
        {
            if (!validation.IsReaction) continue;
            using var frame = Enter(db, validation);
            await validation.Definition.Reaction!(Row(entity, validation), scope);
            frame?.Check();
        }
    }

    /// <summary>
    /// Every rule of the row's table (and its table extensions): all of them for a new row, otherwise only those of
    /// <paramref name="changed"/> and the rules that depend on one of them.
    /// </summary>
    public static IEnumerable<FieldValidation> RulesFor(TableMetadata table, IReadOnlyCollection<FieldMetadata>? changed)
        => table.Validations.Where(v => !v.IsReaction && (changed is null || changed.Any(v.RunsOn)));

    /// <summary>
    /// Throws the failures with <see cref="Severity.Error"/>: one as <see cref="FieldValidationException"/>, several as
    /// <see cref="CollectedErrorsException"/>; while errors are being collected, each one is reported instead.
    /// </summary>
    public static void ThrowErrors(IEnumerable<ValidationFailure> failures)
    {
        var errors = failures.Where(f => f.Severity == Severity.Error).Select(f => f.ToUserError()).ToList();
        if (errors.Count == 0) return;
        if (ErrorCollector.IsCollecting)
        {
            foreach (var error in errors) ErrorCollector.Report(error);
            return;
        }
        if (errors.Count == 1) throw new FieldValidationException(errors[0]);
        throw new CollectedErrorsException(errors);
    }

    private static object Row(TableEntity entity, FieldValidation validation)
        => validation.Definition.Row.IsInstanceOfType(entity) ? entity : entity.Extension(validation.Definition.Row);

    // Rules declared by a table run with the table's indirect permissions, like its hooks.
    private static CodeFrame? Enter(PlatformDbContext? db, FieldValidation validation)
        => db is null ? null : CodeFrame.EnterTable(db, validation.DeclaredBy);
}
