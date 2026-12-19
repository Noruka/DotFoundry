namespace DotFoundry.Tables;

/// <summary>
/// The field is numbered from a number series: when a row is inserted with the field empty, the platform takes the next
/// number of the series whose code is stored in a field of a setup table
/// (<c>[NumberSeries&lt;CrmSetup&gt;(nameof(CrmSetup.AccountNos))]</c>). If the user types
/// the number, the series must allow manual numbers. Only on a text field of the primary key; the setup is a
/// <see cref="SetupTable"/> and its field is text (<c>DF0081</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public abstract class NumberSeriesAttribute : Attribute
{
    private protected NumberSeriesAttribute(Type setupType, string setupField)
    {
        SetupType = setupType;
        SetupField = setupField;
    }

    public Type SetupType { get; }
    public string SetupField { get; }
}

/// <summary>Numbers the field from the series whose code is in <paramref name="setupField"/> of <typeparamref name="TSetup"/>.</summary>
public sealed class NumberSeriesAttribute<TSetup>(string setupField) : NumberSeriesAttribute(typeof(TSetup), setupField)
    where TSetup : SetupTable;

/// <summary>
/// The field stores a number series code (a setup table's "Account Nos."): on the card it is picked from the company's
/// series list, as a relation to the platform's series table (which an extension cannot name with
/// <c>[TableRelation]</c> because it only references the SDK).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class NoSeriesCodeAttribute : Attribute
{
}

/// <summary>
/// The environment's number series (tables <c>no_series</c>, <c>no_series_line</c> and <c>no_series_relationship</c>,
/// per company). Resolved through dependency injection in actions, subscribers and jobs; fields with
/// <see cref="NumberSeriesAttribute"/> do not need it. Gapless: the number is reserved in the requester's transaction
/// (the series line stays locked until commit), except on lines with "Allow Gaps", which commit separately and do not
/// wait.
/// </summary>
public interface INumberSeries
{
    /// <summary>The next number of the series on that date (today if not given), marked as used.</summary>
    Task<string> GetNextNoAsync(string seriesCode, DateOnly? date = null, CancellationToken cancellationToken = default);

    /// <summary>The number <see cref="GetNextNoAsync"/> would return, without using it.</summary>
    Task<string> PeekNextNoAsync(string seriesCode, DateOnly? date = null, CancellationToken cancellationToken = default);

    /// <summary>Fails if the series does not allow manually typed numbers ("Manual Nos.").</summary>
    Task TestManualAsync(string seriesCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the series with a range starting at <paramref name="startingNo"/> if it does not exist (in the current
    /// company); if it exists, leaves it alone. For an extension's installation, which seeds its series as its setup's
    /// defaults.
    /// </summary>
    Task EnsureAsync(string seriesCode, string description, string startingNo, bool manualNos = false, string? endingNo = null, CancellationToken cancellationToken = default);

    /// <summary>Is <paramref name="relatedSeries"/> the series itself or one related to <paramref name="defaultSeries"/>?</summary>
    Task<bool> AreRelatedAsync(string defaultSeries, string relatedSeries, CancellationToken cancellationToken = default);
}
