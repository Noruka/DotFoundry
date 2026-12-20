using System.Globalization;
using DotFoundry.Cli;

namespace DotFoundry.Tests;

/// <summary>
/// The <c>dotnet dotfoundry new</c> wizard (tools/DotFoundry.Cli): argument parsing, data rules, prompts answered from
/// input and, end to end, the extension created from the repository template.
/// </summary>
public class CliTests
{
    private static readonly string RepositoryTemplate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "templates", "DotFoundry.Extension"));

    public CliTests() => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

    [Fact]
    public async Task Check_compiles_the_model_of_a_built_extension()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await DotFoundryCli.RunAsync(["check", typeof(Acme.Customers.Customer).Assembly.Location, "--no-baseline"], TextReader.Null, output, error, interactive: false));
        Assert.Contains("Acme.Customers.dll: uses only the APIs an extension may use.", output.ToString());
        Assert.Equal(1, await DotFoundryCli.RunAsync(["check", "missing.dll"], TextReader.Null, output, error, interactive: false));
        Assert.Contains(CliErrors.CheckFailed, error.ToString());
        Assert.Equal(1, await DotFoundryCli.RunAsync(["check", typeof(DotFoundryCli).Assembly.Location], TextReader.Null, output, error, interactive: false));
    }

    [Fact]
    public async Task Check_finds_and_checks_the_extension_project_of_a_folder()
    {
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Fixtures", "Acme.Customers"));
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await DotFoundryCli.RunAsync(["check", fixture, "-c", configuration, "--no-build", "--no-baseline"], TextReader.Null, output, error, interactive: false));
        Assert.Contains("Acme.Customers.dll: the model compiles without errors", output.ToString());
        Assert.Equal(2, await DotFoundryCli.RunAsync(["check", "--bogus"], TextReader.Null, output, error, interactive: false));
    }

    [Fact]
    public void Check_picks_the_only_extension_project_of_a_folder()
    {
        var root = Directory.CreateTempSubdirectory("dotfoundry-check-");
        try
        {
            void Project(string relative, string reference)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root.FullName, relative))!);
                File.WriteAllText(Path.Combine(root.FullName, relative), $"<Project><ItemGroup><PackageReference Include=\"{reference}\" /></ItemGroup></Project>");
            }

            var empty = Assert.Throws<CliException>(() => CheckCommand.FindProject(root.FullName));
            Assert.Equal(CliErrors.CheckFailed, empty.Code);

            // A solution folder: the extension project in a subfolder, its test project next to it.
            Project("Contoso.Sales/Contoso.Sales.csproj", "DotFoundry.Sdk");
            Project("Contoso.Sales.Tests/Contoso.Sales.Tests.csproj", "DotFoundry.Testing");
            Assert.Equal(Path.Combine(root.FullName, "Contoso.Sales", "Contoso.Sales.csproj"), CheckCommand.FindProject(root.FullName));

            // The template's layout: the extension project in the folder itself, tests inside it.
            var extension = Path.Combine(root.FullName, "Contoso.Sales");
            Project("Contoso.Sales/Contoso.Sales.Tests/Contoso.Sales.Tests.csproj", "DotFoundry.Testing");
            Assert.Equal(Path.Combine(extension, "Contoso.Sales.csproj"), CheckCommand.FindProject(extension));

            Project("Contoso.Service/Contoso.Service.csproj", "DotFoundry.Sdk");
            var two = Assert.Throws<CliException>(() => CheckCommand.FindProject(root.FullName));
            Assert.Contains("more than one extension project", two.Message);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Arguments_fill_the_options_and_leave_the_rest_to_the_wizard()
    {
        var options = NewExtensionOptions.Parse(["Contoso.Sales", "--publisher", "Contoso Ltd", "--version", "2.0.0", "--no-sample", "--tests", "false", "-y"]);

        Assert.Equal("Contoso.Sales", options.Name);
        Assert.Equal("Contoso Ltd", options.Publisher);
        Assert.Equal("2.0.0", options.Version);
        Assert.False(options.Sample);
        Assert.False(options.Tests);
        Assert.True(options.Yes);
        Assert.Null(options.Id);
        Assert.Null(options.Description);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("Contoso.Sales", "Other")]
    [InlineData("--publisher")]
    [InlineData("--tests", "maybe")]
    public void Wrong_arguments_are_NF0347(params string[] args)
        => Assert.Equal(CliErrors.InvalidArguments, Assert.Throws<CliException>(() => NewExtensionOptions.Parse(args)).Code);

    [Theory]
    [InlineData("Contoso.Sales", true)]
    [InlineData("Contoso", true)]
    [InlineData("Contoso.Sales2", true)]
    [InlineData("Contoso-Sales", false)]
    [InlineData("2Contoso", false)]
    [InlineData("Contoso..Sales", false)]
    public void A_name_is_a_namespace(string name, bool valid) => Assert.Equal(valid, ExtensionNames.NameError(name) is null);

    [Theory]
    [InlineData("contoso.sales", true)]
    [InlineData("contoso-sales", true)]
    [InlineData("contoso_sales2", true)]
    [InlineData("Contoso.Sales", false)]
    [InlineData("contoso..sales", false)]
    [InlineData("1contoso", false)]
    [InlineData("dotfoundry.sales", false)]
    [InlineData("dotfoundry", false)]
    public void An_id_gives_a_package_and_a_schema(string id, bool valid) => Assert.Equal(valid, ExtensionNames.IdError(id) is null);

    [Fact]
    public void An_id_longer_than_a_PostgreSQL_identifier_is_rejected()
        => Assert.NotNull(ExtensionNames.IdError(new string('a', ExtensionNames.MaxIdLength + 1)));

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("10.2.3.4", true)]
    [InlineData("1.0", false)]
    [InlineData("1.0.0-beta", false)]
    public void A_version_has_three_or_four_numbers(string version, bool valid) => Assert.Equal(valid, ExtensionNames.VersionError(version) is null);

    [Fact]
    public void Without_questions_the_defaults_come_from_the_name()
    {
        var options = Wizard("", interactive: false).Complete(new NewExtensionOptions { Name = "Contoso.Sales" }, "0.1.0");

        Assert.Equal(("Contoso.Sales", "contoso.sales", "Contoso", "1.0.0"), (options.DisplayName, options.Id, options.Publisher, options.Version));
        Assert.Equal((true, true, ""), (options.Sample, options.Tests, options.Source));
        Assert.Equal(Path.Combine(".", "Contoso.Sales"), options.Output);
        Assert.Equal("0.1.0", options.DotFoundryVersion);
    }

    [Fact]
    public void Without_questions_the_name_is_required()
        => Assert.Equal(CliErrors.MissingName, Assert.Throws<CliException>(() => Wizard("", interactive: false).Complete(new(), "0.1.0")).Code);

    [Fact]
    public void A_wrong_value_on_the_command_line_is_its_error()
    {
        var error = Assert.Throws<CliException>(() => Wizard("", interactive: true).Complete(new NewExtensionOptions { Name = "Contoso.Sales", Version = "1" }, "0.1.0"));
        Assert.Equal(CliErrors.InvalidVersion, error.Code);
    }

    [Fact]
    public void The_wizard_asks_what_is_missing_and_asks_again_after_a_wrong_answer()
    {
        var output = new StringWriter();
        // name (bad, good), display name, id (Enter), publisher, version (bad, good), description, sample, tests,
        // folder, source.
        var answers = string.Join('\n', "Fabrikam-Fleet", "Fabrikam.Fleet", "Fabrikam Fleet", "", "Fabrikam Inc.", "1.2", "1.2.0", "Fleet management.", "n", "", "", "", "");
        var wizard = new NewExtensionWizard(new StringReader(answers), output, interactive: true);

        var options = wizard.Complete(new NewExtensionOptions { Output = Path.Combine(Path.GetTempPath(), "dotfoundry-cli-" + Guid.NewGuid().ToString("N")) }, "0.1.0");

        Assert.Equal("Fabrikam.Fleet", options.Name);
        Assert.Equal("Fabrikam Fleet", options.DisplayName);
        Assert.Equal("fabrikam.fleet", options.Id);
        Assert.Equal("Fabrikam Inc.", options.Publisher);
        Assert.Equal("1.2.0", options.Version);
        Assert.Equal("Fleet management.", options.Description);
        Assert.False(options.Sample);
        Assert.True(options.Tests);
        Assert.Equal("", options.Source);
        Assert.Contains("'Fabrikam-Fleet' is not a valid project name", output.ToString());
        Assert.Contains("'1.2' is not a valid version", output.ToString());
        Assert.Contains("Extension id (package id) [fabrikam.fleet]: ", output.ToString());

        Assert.True(wizard.Confirm(options));                          // the last empty answer accepts the summary
        Assert.Contains("Summary", output.ToString());
    }

    [Fact]
    public void The_wizard_speaks_Spanish_with_a_Spanish_culture()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es-ES");
        var output = new StringWriter();
        new NewExtensionWizard(new StringReader("Contoso.Sales\n"), output, interactive: true)
            .Complete(new NewExtensionOptions { Output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) }, "0.1.0");

        Assert.Contains("Nombre del proyecto (espacio de nombres): ", output.ToString());
        Assert.Contains("Editor [Contoso]: ", output.ToString());
    }

    [Fact]
    public void A_folder_that_is_not_empty_is_NF0343()
    {
        var folder = Directory.CreateTempSubdirectory("dotfoundry-cli-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "x.txt"), "x");
            var error = Assert.Throws<CliException>(() => Wizard("", interactive: false).Complete(new NewExtensionOptions { Name = "Contoso.Sales", Output = folder }, "0.1.0"));
            Assert.Equal(CliErrors.OutputNotEmpty, error.Code);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void A_package_source_is_a_url_or_an_existing_folder()
    {
        Assert.Null(ExtensionNames.SourceError("https://pkgs.example.com/v3/index.json", out _));
        Assert.Null(ExtensionNames.SourceError(Path.GetTempPath(), out var full));
        Assert.True(Path.IsPathFullyQualified(full));
        Assert.NotNull(ExtensionNames.SourceError(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), out _));
    }

    [Fact]
    public void Every_text_has_its_Spanish_translation()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es-ES");
        Assert.All(Texts.Keys.Where(k => k is not "no" and not "n"), key => Assert.NotEqual(key, Texts.T(key)));
    }

    [Fact]
    public async Task New_creates_the_extension_with_the_template()
    {
        var root = Directory.CreateTempSubdirectory("dotfoundry-cli-").FullName;
        try
        {
            var feed = Directory.CreateDirectory(Path.Combine(root, "feed")).FullName;
            var output = Path.Combine(root, "Contoso.Sales");
            var stdout = new StringWriter();
            var stderr = new StringWriter();

            var code = await DotFoundryCli.RunAsync(
                ["new", "Contoso.Sales", "--display-name", "Contoso Sales", "--publisher", "Contoso Ltd", "--version", "2.1.0",
                 "--description", "Sales for Contoso.", "--no-tests", "-o", output, "--source", feed, "--template", RepositoryTemplate, "--yes"],
                TextReader.Null, stdout, stderr, interactive: true);

            Assert.True(code == 0, stderr.ToString());
            var csproj = File.ReadAllText(Path.Combine(output, "Contoso.Sales.csproj"));
            Assert.Contains("<PackageId>contoso.sales</PackageId>", csproj);
            Assert.Contains("<Version>2.1.0</Version>", csproj);
            Assert.Contains("<Authors>Contoso Ltd</Authors>", csproj);
            Assert.Contains("<Description>Sales for Contoso.</Description>", csproj);
            Assert.Contains($"""Version="{DotFoundryCli.Version}" """.TrimEnd(), csproj);
            Assert.DoesNotContain("Tests", csproj);
            Assert.Contains("""[assembly: Extension("contoso.sales", Name = "Contoso Sales")]""", File.ReadAllText(Path.Combine(output, "App.cs")));
            Assert.True(File.Exists(Path.Combine(output, "Tables", "Item.Table.cs")));
            Assert.True(File.Exists(Path.Combine(output, "Pages", "ItemCard.Page.cs")));
            Assert.True(File.Exists(Path.Combine(output, "Translations", "Contoso.Sales.es.json")));
            Assert.False(Directory.Exists(Path.Combine(output, "Contoso.Sales.Tests")));
            Assert.Contains(feed, File.ReadAllText(Path.Combine(output, "nuget.config")));
            Assert.Contains("contoso.sales.2.1.0.nupkg", File.ReadAllText(Path.Combine(output, "README.md")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task New_without_sample_creates_an_empty_extension()
    {
        var root = Directory.CreateTempSubdirectory("dotfoundry-cli-").FullName;
        try
        {
            var output = Path.Combine(root, "Fabrikam.Fleet");
            var stderr = new StringWriter();

            var code = await DotFoundryCli.RunAsync(["new", "Fabrikam.Fleet", "--id", "fabrikam-fleet", "--no-sample", "-o", output, "--template", RepositoryTemplate],
                TextReader.Null, TextWriter.Null, stderr, interactive: false);

            Assert.True(code == 0, stderr.ToString());
            Assert.Equal(["App.cs", "Fabrikam.Fleet.csproj", "README.md", "dotfoundry.json", "global.json"],
                Directory.GetFiles(output).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
            var tests = File.ReadAllText(Path.Combine(output, "Fabrikam.Fleet.Tests", "ModelTests.cs"));
            Assert.Contains("""Assembly.Load("Fabrikam.Fleet")""", tests);
            Assert.Contains("""DotFoundryPackages.Built("fabrikam-fleet")""", tests);
            Assert.DoesNotContain("Item", tests);
            Assert.False(File.Exists(Path.Combine(output, "Fabrikam.Fleet.Tests", "ItemTests.cs")));
            Assert.False(Directory.Exists(Path.Combine(output, "Tables")));
            Assert.False(Directory.Exists(Path.Combine(output, "Pages")));
            Assert.DoesNotContain("#if", File.ReadAllText(Path.Combine(output, "README.md")));
        }
        finally { Directory.Delete(root, true); }
    }

    private static NewExtensionWizard Wizard(string input, bool interactive) => new(new StringReader(input), TextWriter.Null, interactive);
}
