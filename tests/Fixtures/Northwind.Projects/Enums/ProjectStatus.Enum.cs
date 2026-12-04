using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

public enum ProjectStatus
{
    [Style(FieldStyle.Ambiguous)] Planning,
    [Style(FieldStyle.Favorable)] Active,
    [Caption("On hold"), Style(FieldStyle.Attention)] OnHold,
    [Style(FieldStyle.Subordinate)] Completed,
    [Style(FieldStyle.Unfavorable)] Cancelled,
}
