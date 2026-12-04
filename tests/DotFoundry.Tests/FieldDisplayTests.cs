using Acme.Customers;
using DotFoundry.Pages;
using DotFoundry.UI.Services;

namespace DotFoundry.Tests;

/// <summary>Cómo la UI muestra los valores de los nuevos controles: captions de enumerados, [Flags], estilos, etiquetas e imágenes.</summary>
public class FieldDisplayTests
{
    [Fact]
    public void Enum_members_use_their_caption_and_flags_join_them()
    {
        Assert.Equal("On hold", FieldDisplay.Text(CustomerStatus.OnHold));
        Assert.Equal("Government", FieldDisplay.Text(CustomerKind.Government));
        Assert.Equal("E-mail, SMS", FieldDisplay.Text(ContactChannel.Email | ContactChannel.Sms));
        Assert.Equal(string.Empty, FieldDisplay.Text(ContactChannel.None));
        Assert.Equal(["Email", "Sms"], FieldDisplay.FlagNames(typeof(ContactChannel), ContactChannel.Email | ContactChannel.Sms));
        Assert.Equal(ContactChannel.Phone | ContactChannel.Post, FieldDisplay.FlagsFrom(typeof(ContactChannel), ["Phone", "Post"]));
        Assert.Equal(ContactChannel.None, FieldDisplay.FlagsFrom(typeof(ContactChannel), null));
    }

    [Fact]
    public void Style_comes_from_the_page_then_the_enum_member()
    {
        var property = typeof(Customer).GetProperty(nameof(Customer.Status))!;
        var plain = new PageFieldLayout(property, null, FieldControl.Badge, null, null, false);
        Assert.Equal(FieldStyle.Attention, FieldDisplay.Style(plain, null, CustomerStatus.OnHold));
        Assert.Equal(FieldStyle.Unfavorable, FieldDisplay.Style(plain with { Style = FieldStyle.Unfavorable }, null, CustomerStatus.Active));
        var computed = plain with { StyleSelector = e => ((Customer)e).Blocked ? FieldStyle.Unfavorable : FieldStyle.Favorable };
        Assert.Equal(FieldStyle.Unfavorable, FieldDisplay.Style(computed, new Customer { Blocked = true }, CustomerStatus.Active));
        Assert.Equal(BlazorBlueprint.Components.BadgeVariant.SoftWarning, FieldDisplay.BadgeVariant(FieldStyle.Attention));
        Assert.Equal(BlazorBlueprint.Components.BadgeVariant.Secondary, FieldDisplay.BadgeVariant(FieldStyle.Standard));
    }

    [Fact]
    public void Tags_sizes_and_images()
    {
        Assert.Equal(["vip", "north"], FieldDisplay.Tags(" vip, north ,"));
        Assert.Empty(FieldDisplay.Tags(null));
        Assert.Equal("12.0 KB", FieldDisplay.Size(12 * 1024).Replace(',', '.'));
        Assert.Equal("2.3 KB", FieldDisplay.Text(new byte[2355]).Replace(',', '.'));
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0];
        Assert.StartsWith("data:image/png;base64,", FieldDisplay.ImageUrl(png));
        Assert.Equal("https://x/y.png", FieldDisplay.ImageUrl("https://x/y.png"));
        Assert.Null(FieldDisplay.ImageUrl(Array.Empty<byte>()));
    }
}
