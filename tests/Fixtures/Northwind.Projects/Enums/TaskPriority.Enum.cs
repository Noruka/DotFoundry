using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

public enum TaskPriority
{
    [Style(FieldStyle.Subordinate)] Low,
    Medium,
    [Style(FieldStyle.Attention)] High,
    [Style(FieldStyle.Unfavorable)] Critical,
}
