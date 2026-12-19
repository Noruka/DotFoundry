using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Runtime.Http;

namespace DotFoundry.Tests;

/// <summary>
/// Property-based tests (FsCheck) of the code that reads text typed by users or administrators: generated input,
/// biased towards each syntax's own characters, must either be accepted or rejected with the documented error.
/// </summary>
public class PropertyTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly Config Runs = Config.QuickThrowOnFailure.WithMaxTest(1000);

    private enum State { Open, Pending, Closed }

    private static readonly Type[] FilterTypes =
    [
        typeof(string), typeof(int), typeof(decimal), typeof(bool), typeof(Guid), typeof(DateOnly), typeof(DateTimeOffset),
        typeof(TimeOnly), typeof(State),
    ];

    /// <summary>Text made of the filter syntax characters and a few values, plus fully random text.</summary>
    private static Arbitrary<string> FilterText()
    {
        var tokens = Gen.Elements(
            "|", "&", "(", ")", "..", "<", ">", "<=", ">=", "<>", "'", "''", "@", "*", "?", " ", "%me",
            "t", "today", "w", "-7D", "CM", "-CY", "+1M", "2026-10-01", "10", "-3.5", "Yes", "No", "a", "Open", "\\");
        var structured = tokens.ListOf().Select(parts => string.Concat(parts));
        return Gen.OneOf(structured, ArbMap.Default.GeneratorFor<string>().Where(s => s is not null)).ToArbitrary();
    }

    [Fact]
    public void Any_filter_text_parses_or_fails_with_a_syntax_error()
    {
        Prop.ForAll(FilterText(), text =>
        {
            foreach (var type in FilterTypes)
            {
                try
                {
                    FilterExpression.Parse(text, type, Now);
                }
                catch (FilterSyntaxException)
                {
                }
            }
        }).Check(Runs);
    }

    [Fact]
    public void A_quoted_value_is_taken_literally()
    {
        var text = ArbMap.Default.GeneratorFor<NonEmptyString>()
            .Select(s => s.Get)
            .Where(s => s.Trim().Length > 0)
            .ToArbitrary();
        Prop.ForAll(text, value =>
        {
            var quoted = "'" + value.Replace("'", "''") + "'";
            var term = FilterExpression.Parse(quoted, typeof(string), Now) as FilterTerm;
            return term is not null && term.Comparison == FilterComparison.Equal && (string?)term.Value == value;
        }).Check(Runs);
    }

    [Fact]
    public void Text_with_escaped_wildcards_matches_itself_and_nothing_longer()
    {
        Prop.ForAll(ArbMap.Default.ArbFor<NonNull<string>>(), text =>
        {
            var regex = Wildcards.ToRegex(Regex.Replace(text.Get, @"[*?\\]", @"\$0"));
            return Wildcards.IsMatch(text.Get, regex) && !Wildcards.IsMatch(text.Get + "x", regex);
        }).Check(Runs);
    }

    [Fact]
    public void Date_formulas_add_and_subtract_days_symmetrically_and_period_ends_bound_the_date()
    {
        var days = Gen.Choose(-3650, 3650).ToArbitrary();
        var dates = Gen.Choose(0, 365 * 200).Select(n => new DateOnly(1950, 1, 1).AddDays(n)).ToArbitrary();
        Prop.ForAll(dates, days, (date, n) =>
        {
            var there = FilterExpression.CalcDate($"{n}D", date);
            var back = FilterExpression.CalcDate($"{-n}D", there);
            var start = FilterExpression.CalcDate("-CM", date);
            var end = FilterExpression.CalcDate("CM", date);
            return back == date
                && start <= date && date <= end
                && start.Day == 1 && end.AddDays(1).Day == 1 && start.Month == date.Month && end.Month == date.Month;
        }).Check(Runs);
    }

    [Fact]
    public void Any_private_network_entry_is_accepted_or_rejected_with_a_reason()
    {
        var tokens = Gen.Elements("10.", "0.", "192.168.", "1", "255", "/", "8", "33", "::", "ffff:", ".", "*.", "host", "-", " ");
        var text = Gen.OneOf(
            tokens.ListOf().Select(parts => string.Concat(parts)),
            ArbMap.Default.GeneratorFor<string>()).ToArbitrary();
        Prop.ForAll(text, value =>
        {
            var entry = PrivateNetworkEntry.Parse(value, out var error);
            return (entry is null) == (error is not null);
        }).Check(Runs);
    }
}
