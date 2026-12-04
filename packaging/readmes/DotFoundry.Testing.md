# DotFoundry.Testing

Kit de pruebas para extensiones de [DotFoundry](https://github.com/Noruka/DotFoundry) sobre xUnit v3: un entorno real con PostgreSQL desechable por clase de prueba, sesiones con usuario, empresa y conjuntos de permisos, `TestPage<T>` para manejar fichas y listas sin interfaz, y `DotFoundryAssert` para comprobar el modelo y el paquete.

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

Necesita la variable `DOTFOUNDRY_TEST_PG` con la cadena de conexión de un PostgreSQL con usuario administrador; sin ella, las pruebas se saltan. La plantilla `dotfoundry-extension` ya crea el proyecto de pruebas.

## Más información

- Código, documentación y guía de autoalojamiento: https://github.com/Noruka/DotFoundry
- Documentación técnica (en español): https://github.com/Noruka/DotFoundry/tree/master/docs
- Licencia: [MPL-2.0](https://github.com/Noruka/DotFoundry/blob/master/LICENSE). Los cambios a los archivos de DotFoundry se publican con su código; las extensiones que solo usan el SDK son tuyas y pueden ser privadas.
