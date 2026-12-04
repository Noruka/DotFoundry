# DotFoundry.Testing

Test kit for [DotFoundry](https://github.com/Noruka/DotFoundry) extensions on xUnit v3: a real environment with a disposable PostgreSQL database per test class, sessions with user, company and permission sets, `TestPage<T>` to drive cards and lists without a UI, and `DotFoundryAssert` to check the model and the package.

```csharp
public sealed class SalesEnvironment : DotFoundryTestEnvironment
{
    protected override void Configure(DotFoundryTestOptions options) => options
        .AddExtension<Customer>()
        .AddCompany("Main");
}

public class CustomerTests(SalesEnvironment env) : IClassFixture<SalesEnvironment>
{
    [Fact]
    public void Model_compiles() => DotFoundryAssert.CompilesWithoutErrors(typeof(Customer).Assembly);
}
```

It needs the `DOTFOUNDRY_TEST_PG` variable with the connection string of a PostgreSQL server and an admin user; without it, the tests are skipped. The `dotfoundry-extension` template already creates the test project.

## More information

- Source code, documentation and self-hosting guide: https://github.com/Noruka/DotFoundry
- Technical documentation (in Spanish): https://github.com/Noruka/DotFoundry/tree/master/docs
- License: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Changes to DotFoundry files are published with their source; extensions that only use the SDK are yours and can stay private.
