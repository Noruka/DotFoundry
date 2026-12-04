using DotFoundry.Runtime.Dialogs;

namespace DotFoundry.Testing;

/// <summary>
/// Las respuestas a las preguntas del código en una prueba (03/12/2026, <c>Dialog.ConfirmAsync</c>, <c>StrMenuAsync</c>):
/// <see cref="TestSession.Answer"/> las pone en cola y cada pregunta toma la siguiente. Sin respuestas en cola la sesión
/// no tiene usuario delante (como la API) y preguntar lanza <c>DF0204</c>. Las preguntas hechas quedan en <see cref="Asked"/>.
/// </summary>
public sealed class TestDialogs : IDialogSurface
{
    private readonly Queue<object?> _answers = new();
    private readonly List<string> _asked = [];

    /// <summary>Las preguntas que hizo el código, en orden (el texto de la pregunta o la instrucción del menú).</summary>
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
}
