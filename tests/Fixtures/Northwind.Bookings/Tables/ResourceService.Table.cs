using System.ComponentModel.DataAnnotations;
using DotFoundry.Tables;

namespace Northwind.Bookings;

/// <summary>Which services each resource provides (composite key: both codes).</summary>
[Table("resource_service"), Caption("Resource Service")]
public class ResourceService : TableEntity
{
    [Key, MaxLength(20)]
    [Field("resource_code"), Caption("Resource")]
    [TableRelation(typeof(Resource), DisplayField = nameof(Resource.Name), OnDelete = RelationDelete.Cascade)]
    public string ResourceCode { get; set; } = string.Empty;

    [Key, MaxLength(20)]
    [Field("service_code"), Caption("Service")]
    [TableRelation(typeof(Service), DisplayField = nameof(Service.Name), OnDelete = RelationDelete.Cascade)]
    public string ServiceCode { get; set; } = string.Empty;

    [MaxLength(80)]
    [Field("service_name"), Caption("Service Name")]
    [FlowField(FlowMethod.Lookup, typeof(Service), nameof(Service.Name))]
    [FlowFilter(nameof(Service.Code), Field = nameof(ServiceCode))]
    public string? ServiceName { get; set; }
}
