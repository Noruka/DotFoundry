using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

public enum DependencyKind
{
    [Caption("Finish to start"), Style(FieldStyle.StandardAccent)] FinishToStart,
    [Caption("Start to start"), Style(FieldStyle.Ambiguous)] StartToStart,
    [Caption("Blocks"), Style(FieldStyle.Unfavorable)] Blocks,
}
