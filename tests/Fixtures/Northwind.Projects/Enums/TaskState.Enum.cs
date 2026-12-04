using DotFoundry.Pages;
using DotFoundry.Tables;

namespace Northwind.Projects;

public enum TaskState
{
    [Caption("To do"), Style(FieldStyle.Subordinate)] ToDo,
    [Caption("In progress"), Style(FieldStyle.StandardAccent)] InProgress,
    [Caption("In review"), Style(FieldStyle.Attention)] Review,
    [Style(FieldStyle.Favorable)] Done,
}
