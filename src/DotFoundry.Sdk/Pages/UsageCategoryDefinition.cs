namespace DotFoundry.Pages;

/// <summary>
/// A search group (Ctrl+K) of the extension's own, next to the built-in <see cref="UsageCategory"/> values. It is declared
/// as a sealed class whose caption is its <c>[Caption]</c> (translated like any other caption) or, without it, the class
/// name split into words:
/// <code>
/// [Caption("Fleet")]
/// public sealed class FleetCategory : UsageCategoryDefinition;
///
/// [Page(typeof(FleetCategory)), Caption("Vehicles")]
/// public class VehicleList : ListPage&lt;Vehicle&gt; { … }
///
/// [Report("vehicle-usage", typeof(FleetCategory)), Caption("Vehicle usage")]
/// public class VehicleUsageReport : ReportDefinition { … }
/// </code>
/// Its identity is the full type name, so another extension that depends on this one can place its own pages and reports
/// in the same group. The search shows the built-in groups first, in their usual order, and then the extension groups
/// that have something the user can open, by caption. A type that does not derive from this class, is abstract or is not
/// in an installed extension is <c>DF0460</c>.
/// </summary>
public abstract class UsageCategoryDefinition;
