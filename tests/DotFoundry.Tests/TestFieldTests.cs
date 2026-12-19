using System.Globalization;
using DotFoundry.Tables;

namespace DotFoundry.Tests;

public class TestFieldTests
{
    public sealed class Priority : ExtensibleEnum<Priority>
    {
        public static readonly Priority Normal = Value(0);
        [Caption("Very high")] public static readonly Priority VeryHigh = Value(1);
    }

    public enum DocumentStatus { Open, Released }

    public class Order : TableEntity
    {
        public string No { get; set; } = "";
        [Caption("Ordering party")] public string CustomerNo { get; set; } = "";
        public decimal Amount { get; set; }
        public int Lines { get; set; }
        public bool Shipped { get; set; }
        public DateOnly OrderDate { get; set; }
        public DateTimeOffset PostedAt { get; set; }
        public Guid Contact { get; set; }
        public DocumentStatus Status { get; set; }
        public Priority Priority { get; set; } = Priority.Normal;
        public int? Discount { get; set; }
        public string? Notes { get; set; }
    }

    private static FieldValidationException Fails(Action test) => Assert.Throws<FieldValidationException>(test);

    [Fact]
    public void Fails_on_the_default_value_of_each_type()
    {
        var order = new Order();
        Assert.Equal("No", Fails(() => order.TestField(order.No)).FieldName);
        Fails(() => order.TestField(order.Amount));
        Fails(() => order.TestField(order.Lines));
        Fails(() => order.TestField(order.Shipped));
        Fails(() => order.TestField(order.OrderDate));
        Fails(() => order.TestField(order.PostedAt));
        Fails(() => order.TestField(order.Contact));
        Fails(() => order.TestField(order.Status));
        Fails(() => order.TestField(order.Priority));
        Fails(() => order.TestField(order.Discount));
        Fails(() => order.TestField(order.Notes));
        order.No = "   ";
        Fails(() => order.TestField(order.No));
        order.Discount = 0;
        Fails(() => order.TestField(order.Discount));
    }

    [Fact]
    public void Passes_when_the_field_has_a_value()
    {
        var order = new Order
        {
            No = "SO-1", Amount = 0.01m, Lines = -1, Shipped = true, OrderDate = new(2026, 1, 2), PostedAt = DateTimeOffset.UnixEpoch,
            Contact = Guid.NewGuid(), Status = DocumentStatus.Released, Priority = Priority.VeryHigh, Discount = 5, Notes = "x",
        };
        order.TestField(order.No);
        order.TestField(order.Amount);
        order.TestField(order.Lines);
        order.TestField(order.Shipped);
        order.TestField(order.OrderDate);
        order.TestField(order.PostedAt);
        order.TestField(order.Contact);
        order.TestField(order.Status);
        order.TestField(order.Priority);
        order.TestField(order.Discount);
        order.TestField(order.Notes);
    }

    [Fact]
    public void Compares_with_the_expected_value()
    {
        var order = new Order { No = "SO-1", Amount = 10, Status = DocumentStatus.Released, Priority = Priority.VeryHigh, Shipped = true };
        order.TestField(order.No, "SO-1");
        order.TestField(order.Amount, 10);
        order.TestField(order.Status, DocumentStatus.Released);
        order.TestField(order.Priority, Priority.VeryHigh);
        order.TestField(order.Shipped, true);
        order.TestField(order.Notes, "");
        Fails(() => order.TestField(order.No, "so-1"));
        Fails(() => order.TestField(order.Amount, 0));
        Fails(() => order.TestField(order.Status, DocumentStatus.Open));
        Fails(() => order.TestField(order.Priority, Priority.Normal));
        Assert.Equal("Shipped", Fails(() => order.TestField(order.Shipped, false)).FieldName);
    }

    [Fact]
    public void The_message_shows_the_caption_and_both_values_translated()
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var order = new Order { Priority = Priority.Normal, Amount = 1234.5m };
            Assert.Equal("Ordering party must have a value.", Fails(() => order.TestField(order.CustomerNo)).Message);
            Assert.Equal("Priority must be equal to 'Very high'. Current value is 'Normal'.", Fails(() => order.TestField(order.Priority, Priority.VeryHigh)).Message);
            Assert.Equal("Amount must be equal to '1000'. Current value is '1234.5'.", Fails(() => order.TestField(order.Amount, 1000)).Message);

            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es-ES");
            Assert.Equal("Ordering party debe tener un valor.", Fails(() => order.TestField(order.CustomerNo)).Message);
            Assert.Equal("Shipped debe ser igual a 'Sí'. El valor actual es 'No'.", Fails(() => order.TestField(order.Shipped, true)).Message);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui);
        }
    }
}
