using System.Globalization;
using Acme.Customers;
using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using DotFoundry.Globalization;
using DotFoundry.Metadata;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.UI;
using DotFoundry.UI.Services;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Tests;

/// <summary>Languages: embedded catalogs, metadata captions, language-neutral addresses and user culture.</summary>
public class TranslationsTests
{
    /// <summary>Language and region during the test, as the culture cookie sets them in a circuit.</summary>
    private static IDisposable Culture(string region, string language)
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        return new Scope(() => (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui));
    }

    private sealed class Scope(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    [Fact]
    public void T_translates_with_the_callers_catalog_and_formats_with_the_region()
    {
        using (Culture("es-ES", "es"))
        {
            Assert.Equal("Hola Ana, debe 1.234,50.", T("Hello {0}, you owe {1:N2}.", "Ana", 1234.5m));
            Assert.Equal("Solo en las pruebas", T("Only in the tests"));
            // Without a translation (or an empty one), the English from code.
            Assert.Equal("Untranslated on purpose", T("Untranslated on purpose"));
            Assert.Equal("Never seen {0}", T("Never seen {0}"));
            Assert.Equal("Never seen 7", T("Never seen {0}", 7));
        }
        using (Culture("en-US", "en"))
            Assert.Equal("Hello Ana, you owe 1,234.50.", T("Hello {0}, you owe {1:N2}.", "Ana", 1234.5m));
        // A background process's invariant culture is English.
        using (Culture("en-US", ""))
            Assert.Equal("Only in the tests", T("Only in the tests"));
    }

    [Fact]
    public void Of_falls_back_to_every_loaded_catalog()
    {
        Translations.Load(typeof(TranslationsTests).Assembly);
        using (Culture("es-ES", "es"))
            Assert.Equal("Solo en las pruebas", Of(typeof(object).Assembly, "Only in the tests"));
    }

    [Theory]
    [InlineData("Translations/Northwind.Crm.es.json", true, "es")]
    [InlineData("Northwind.Crm.Translations.Northwind.Crm.fr.json", true, "fr")]
    [InlineData("Translations/blueprint.es.json", true, "es")]
    [InlineData("Translations/data.json", false, "")]
    [InlineData("Northwind.Crm.Resources.es.json", false, "")]
    public void Translation_resources_are_recognised_by_name(string resource, bool expected, string language)
    {
        Assert.Equal(expected, Translations.IsTranslation(resource, out var found));
        Assert.Equal(language, found);
    }

    [Fact]
    public void The_platform_embeds_its_catalogs_in_its_own_assemblies()
    {
        Assert.Contains("es", Translations.Of(typeof(DotFoundryBbLocalizer).Assembly).Keys);
        Assert.Contains("es", Translations.Of(typeof(DotFoundry.Runtime.TableService).Assembly).Keys);
        Assert.Contains("es", Translations.Of(typeof(TranslationsTests).Assembly).Keys);
    }

    [Fact]
    public void Metadata_captions_follow_the_user_language_and_keep_the_source_caption()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        var page = model.Pages.Single(p => p.ClrType == typeof(CustomerList));
        var field = model.Table(typeof(Customer)).Field(nameof(Customer.CreditLimit));
        using (Culture("es-ES", "es"))
        {
            Assert.Equal("Customers", page.SourceCaption);
            Assert.NotEqual("Customers", page.Caption);
            Assert.Equal("Credit Limit", field.SourceCaption);
            Assert.NotEqual("Credit Limit", field.Caption);
            // The address is still the code caption's, the same for every language.
            Assert.Equal("customers", PageRoutes.Slug(model, page));
        }
        using (Culture("en-US", "en"))
        {
            Assert.Equal("Customers", page.Caption);
            Assert.Equal("Credit Limit", field.Caption);
        }
    }

    /// <summary>
    /// What <c>dotfoundry-translations --check</c> does, on the samples: no caption left without a Spanish translation.
    /// </summary>
    [Fact]
    public void The_samples_translate_every_caption_to_Spanish()
    {
        System.Reflection.Assembly[] samples = [typeof(Customer).Assembly, typeof(Fabrikam.Vehicles.Vehicle).Assembly, .. SampleExtensionsCompilerTests.Assemblies];
        var model = MetadataCompiler.Compile(samples);
        var missing = new List<string>();
        foreach (var assembly in samples)
        {
            var spanish = Translations.Of(assembly).TryGetValue("es", out var texts) ? texts : new Dictionary<string, string>();
            void Check(string text) { if (!spanish.TryGetValue(text, out var value) || value.Length == 0) missing.Add($"{assembly.GetName().Name}: {text}"); }
            foreach (var table in model.Tables.Where(t => t.ClrType.Assembly == assembly))
            {
                if (table.Extends is null) Check(table.SourceCaption);
                foreach (var field in table.Fields.Where(f => !f.IsSystem && f.Property.DeclaringType?.Assembly == assembly)) Check(field.SourceCaption);
            }
            foreach (var page in model.Pages.Where(p => p.ClrType.Assembly == assembly))
            {
                Check(page.SourceCaption);
                foreach (var action in page.Actions.Where(a => a.Method.DeclaringType?.Assembly == assembly)) Check(action.SourceCaption);
            }
        }
        Assert.Empty(missing);
    }

    [Fact]
    public void Filters_in_the_address_are_written_the_same_in_every_language()
    {
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        var table = model.Table(typeof(Customer));
        var since = table.Field(nameof(Customer.CustomerSince));
        var kind = table.Field(nameof(Customer.Kind));
        IReadOnlyList<DotFoundry.Data.Querying.ListFilter> filters =
        [
            new(since.Key, DotFoundry.Data.Querying.ListOperator.GreaterOrEqual, new DateOnly(2026, 10, 15)),
            new(kind.Key, DotFoundry.Data.Querying.ListOperator.Equals, nameof(CustomerKind.Company)),
        ];
        Dictionary<string, string?> english, spanish;
        using (Culture("en-US", "en")) english = PageRoutes.FilterQuery(table, filters);
        using (Culture("es-ES", "es")) spanish = PageRoutes.FilterQuery(table, filters);
        Assert.Equal(english, spanish);
        using (Culture("es-ES", "es"))
        {
            var back = PageRoutes.FiltersFrom(table, "/customers?" + string.Join("&", english.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}")));
            Assert.Equal(2, back.Count);
        }
    }

    [Fact]
    public void Blueprint_texts_come_from_the_platform_catalog()
    {
        var localizer = new DotFoundryBbLocalizer();
        using (Culture("en-US", "en"))
            Assert.Equal(new DefaultBbLocalizer()["Combobox.EmptyMessage"], localizer["Combobox.EmptyMessage"]);
        using (Culture("es-ES", "es"))
        {
            Assert.NotEqual(new DefaultBbLocalizer()["Combobox.EmptyMessage"], localizer["Combobox.EmptyMessage"]);
            Assert.Contains("3", localizer["FileUpload.MaxFiles", 3]);
            // A key that does not exist is returned as is, like Blueprint's.
            Assert.Equal("Nope.Missing", localizer["Nope.Missing"]);
        }
    }

    [Fact]
    public void The_user_culture_goes_to_the_culture_cookie()
    {
        var http = new DefaultHttpContext();
        UserCultures.Apply(http, new AppUser { Language = "es", Region = null });
        var cookie = http.Response.Headers.SetCookie.ToString();
        Assert.Contains(CookieRequestCultureProvider.DefaultCookieName, cookie);
        Assert.Contains(Uri.EscapeDataString("c=es-ES|uic=es"), cookie);

        http = new DefaultHttpContext();
        UserCultures.Apply(http, new AppUser { Language = null, Region = "en-GB" });
        Assert.Contains(Uri.EscapeDataString("c=en-GB|uic=en"), http.Response.Headers.SetCookie.ToString());

        // Without preferences the cookie is deleted: the browser decides.
        http = new DefaultHttpContext();
        UserCultures.Apply(http, new AppUser());
        Assert.Contains("expires=Thu, 01 Jan 1970", http.Response.Headers.SetCookie.ToString());

        Assert.Equal("es", UserCultures.Language("ES"));
        Assert.Null(UserCultures.Language("xx"));
        Assert.Equal("es-MX", UserCultures.Region("es-mx"));
        Assert.Null(UserCultures.Region("es"));
        Assert.Equal("es-ES", UserCultures.RegionFor("es"));
    }
    [Theory]
    [InlineData("es-ES,es;q=0.9,en;q=0.8", "es-ES", "es")]
    [InlineData("es-MX", "es-MX", "es")]
    // A region that is not offered uses the language's default.
    [InlineData("es-PE", "es-ES", "es")]
    [InlineData("es", "es-ES", "es")]
    [InlineData("en-GB,en;q=0.9", "en-GB", "en")]
    [InlineData("en", "en-US", "en")]
    // A language without a translation is skipped, even if its region is offered, and the next one by quality is used.
    [InlineData("fr-FR,fr;q=0.9,de;q=0.8,it;q=0.7,es;q=0.6", "es-ES", "es")]
    [InlineData("en;q=0.5,es-AR;q=0.8", "es-AR", "es")]
    [InlineData("es;q=0,en-IE", "en-IE", "en")]
    public void The_browser_language_is_used_when_supported(string header, string region, string language)
        => Assert.Equal((region, language), UserCultures.FromBrowser(header));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("fr-FR,fr;q=0.9")]
    [InlineData("de-DE,*;q=0.5")]
    [InlineData("xx-YY,zz")]
    public void An_unsupported_browser_language_falls_back(string? header)
        => Assert.Null(UserCultures.FromBrowser(header));
}
