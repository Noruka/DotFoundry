using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Northwind.Projects;

/// <summary>A dependency between two tasks: the diagram's link table.</summary>
[Table("task_dependency"), Caption("Task Dependency")]
public class TaskDependency : TableEntity, IComputedFields<TaskDependency>
{
    [Key, AutoIncrement]
    [Field("entry_no"), Caption("Entry No.")]
    public int EntryNo { get; set; }

    [Field("from_task_no"), Caption("From Task")]
    [TableRelation(typeof(ProjectTask), DisplayField = nameof(ProjectTask.Title), OnDelete = RelationDelete.Cascade)]
    public int FromTaskNo { get; set; }

    [Field("to_task_no"), Caption("To Task")]
    [TableRelation(typeof(ProjectTask), DisplayField = nameof(ProjectTask.Title), OnDelete = RelationDelete.Cascade)]
    public int ToTaskNo { get; set; }

    [Field("kind"), Caption("Kind")]
    public DependencyKind Kind { get; set; } = DependencyKind.FinishToStart;

    /// <summary>State of the source task: the target's "Blocked By" counts dependencies whose source is not done.</summary>
    [Field("from_state"), Caption("From State")]
    [Computed]
    public TaskState? FromState { get; set; }

    [Field("from_completed"), Obsoleted(ObsoleteState.Removed, "Replaced by the calculated FromState.")]
    public bool FromCompletedColumn { get; set; }

    public override void OnInsert()
    {
        if (FromTaskNo == ToTaskNo)
            throw new PlatformException(T("A task cannot depend on itself."));
    }

    public static void Computed(ComputedBuilder<TaskDependency> c)
    {
        c.Field(x => x.FromState).Lookup<ProjectTask>(p => p.State, (x, p) => p.No == x.FromTaskNo);
    }
}
