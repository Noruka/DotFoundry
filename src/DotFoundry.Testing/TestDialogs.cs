using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Dialogs;
using DotFoundry.Tables;

namespace DotFoundry.Testing;

/// <summary>
/// The answers to the code's questions in a test (<c>Dialog.ConfirmAsync</c>, <c>StrMenuAsync</c>, <c>LookupAsync</c>,
/// <c>RunModalAsync</c>):
/// <see cref="TestSession.Answer"/> queues them and each question takes the next one. With no queued answers the
/// session has no user in front of it (like the API) and asking throws <c>DF0204</c>. Questions asked are kept in
/// <see cref="Asked"/>.
/// </summary>
public sealed class TestDialogs : IDialogSurface
{
    private readonly Queue<object?> _answers = new();
    private readonly List<string> _asked = [];

    /// <summary>The questions the code asked, in order (the question text or the menu instruction).</summary>
    public IReadOnlyList<string> Asked => _asked;

    internal void Enqueue(IEnumerable<object?> answers)
    {
        foreach (var answer in answers) _answers.Enqueue(answer);
    }

    private object? Next(string question)
    {
        _asked.Add(question);
        if (_answers.Count == 0)
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"The code asked '{question}' and the test has no answer left: add one with session.Answer(...).");
        return _answers.Dequeue();
    }

    public Task<bool> ConfirmAsync(string question, bool defaultAnswer, CancellationToken cancellationToken)
        => Task.FromResult(Next(question) is true);

    public Task<int?> MenuAsync(IReadOnlyList<string> options, int defaultOption, string? instruction, CancellationToken cancellationToken)
    {
        var answer = Next(instruction ?? string.Join(", ", options));
        return Task.FromResult(answer switch
        {
            null => (int?)null,
            int index => index,
            string text => options.ToList().IndexOf(text) is var at and >= 0 ? at : throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"'{text}' is not one of the options: {string.Join(", ", options)}."),
            Enum value => Array.IndexOf(Enum.GetValues(value.GetType()), value),
            _ => throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"A menu answer is the option's position, its text or null (cancel), not {answer}."),
        });
    }

    public Task<IReadOnlyList<Guid>?> PickAsync(PageMetadata page, IReadOnlyList<ListFilter> filters, bool many, CancellationToken cancellationToken)
    {
        var answer = Next($"Select {page.Table.Caption.ToLowerInvariant()}");
        IReadOnlyList<Guid>? picked = answer switch
        {
            null => null,
            TableEntity row => [row.SystemId],
            Guid id => [id],
            IEnumerable<TableEntity> rows => [.. rows.Select(r => r.SystemId)],
            _ => throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"A lookup answer is the picked row, several rows or null (cancel), not {answer}."),
        };
        if (picked is { Count: > 1 } && !many)
            throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"The code asked to pick one {page.Table.Caption} and the answer has {picked.Count}.");
        return Task.FromResult(picked);
    }

    public Task<bool> RunModalAsync(PageMetadata page, Guid systemId, CancellationToken cancellationToken)
        => Next(page.Caption) switch
        {
            bool ok => Task.FromResult(ok),
            var answer => throw new DotFoundryTestException(DotFoundryTestErrors.ActionDenied, $"A modal card answer is true (OK) or false (cancel), not {answer ?? "null"}."),
        };
}
