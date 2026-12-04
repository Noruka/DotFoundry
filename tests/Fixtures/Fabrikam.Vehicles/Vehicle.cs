using System.ComponentModel.DataAnnotations;
using Acme.Customers;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Fabrikam.Vehicles;

public enum FuelType
{
    Petrol,
    Diesel,
    Electric,
    Hybrid,
}

/// <summary>A fleet vehicle: the test extension's table.</summary>
[Table("vehicle"), Caption("Vehicle")]
public class Vehicle : TableEntity
{
    [Key, MaxLength(10)]
    [Field("plate"), Caption("Plate")]
    public string Plate { get; set; } = string.Empty;

    [MaxLength(60)]
    [Field("model"), Caption("Model")]
    public string Model { get; set; } = string.Empty;

    [Field("fuel"), Caption("Fuel")]
    public FuelType Fuel { get; set; } = FuelType.Petrol;

    [Field("seats"), Caption("Seats")]
    public int Seats { get; set; } = 5;

    [Field("in_service_since"), Caption("In Service Since")]
    public DateOnly? InServiceSince { get; set; }

    [Field("mileage"), Caption("Mileage")]
    public decimal Mileage { get; set; }

    // Relation to a table of ANOTHER extension (acme.customers, declared in Dependencies): the foreign key crosses
    // schemas and the card's drop-down searches customers. It is optional (string?), so it can stay empty.
    [MaxLength(20)]
    [Field("customer_no"), Caption("Customer No.")]
    [TableRelation(typeof(Customer), DisplayField = nameof(Customer.Name), OnDelete = RelationDelete.SetNull)]
    public string? CustomerNo { get; set; }

    [MaxLength(100)]
    [Field("customer_name"), Caption("Customer")]
    [FlowField(FlowMethod.Lookup, typeof(Customer), nameof(Customer.Name))]
    [FlowFilter(nameof(Customer.No), Field = nameof(CustomerNo))]
    public string? CustomerName { get; set; }

    public override void OnInsert() => TestField(Plate, nameof(Plate));

    public override void OnValidate(string fieldName)
    {
        if (fieldName == nameof(Seats) && Seats is < 1 or > 9)
            throw new FieldValidationException(nameof(Seats), T("A vehicle has between 1 and 9 seats."));
    }
}
