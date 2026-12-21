# Reglas de validación

[English](../../sdk/validations.md) · **Español**

Una tabla declara sus reglas de negocio campo a campo, con un builder tipado: qué valores acepta un campo y qué pasa
cuando cambia. Las reglas se ejecutan cuando el usuario cambia un campo (en una ficha, en una lista editable, en una hoja
de trabajo), cuando el código llama a `data.ValidateAsync`, y otra vez al guardar la fila por cualquier camino, la API
incluida. Si fallan varias reglas, el usuario ve todos los mensajes a la vez.

```csharp
public class Customer : TableEntity, IValidations<Customer>
{
    [Key, MaxLength(20)] public string No { get; set; } = "";
    [MaxLength(100)] public string Name { get; set; } = "";
    [MaxLength(80)] public string? Email { get; set; }
    [MaxLength(10)] public string Country { get; set; } = "";
    [MaxLength(10)] public string? PostCode { get; set; }
    public decimal CreditLimit { get; set; }
    public decimal DiscountPct { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }

    public static void Validations(ValidationBuilder<Customer> v)
    {
        v.RuleFor(x => x.Name).NotEmpty();
        v.RuleFor(x => x.Email).EmailAddress();
        v.RuleFor(x => x.CreditLimit).InclusiveBetween(0m, 1_000_000m);
        v.RuleFor(x => x.DiscountPct).LessThanOrEqualTo(30m).WithSeverity(Severity.Warning)
            .WithMessage(T("A discount above 30 % needs the sales manager's approval."));
        v.RuleFor(x => x.PostCode).Matches("^[0-9]{5}$").When(x => x.Country == "ES");
        v.RuleFor(x => x.EndDate).Must((x, end) => end is null || x.StartDate is null || end >= x.StartDate)
            .WithMessage(T("The end date cannot be before the start date.")).DependsOn(x => x.StartDate);
        v.RuleFor(x => x.Country).MustAsync(async (x, code, data, ct) => await data.FindAsync<Country>(code) is not null);

        v.OnChange(x => x.Country, x => x.Country = x.Country.ToUpperInvariant());
    }
}
```

`Validations` es estático y se ejecuta una vez, al cargar la extensión: describe las reglas, no comprueba nada. El campo
de cada lambda es una propiedad de la tabla, así que un renombrado es un error de compilación y no un texto roto.

## Reglas: `RuleFor`

`RuleFor(x => x.Campo)` empieza una regla para un campo almacenado, seguida de una o más comprobaciones. Las
comprobaciones de una regla se ejecutan en orden y la regla se detiene en la primera que falla, así que
`NotEmpty().MaximumLength(30)` da un mensaje, no dos. Cada regla es independiente: al guardar se ejecutan todas y se
informa de todos los fallos.

| Comprobación | Falla cuando |
|---|---|
| `NotEmpty()` | El valor es nulo, un texto vacío o en blanco, o el valor por defecto de su tipo (`0`, `false`, `Guid.Empty`, el primer valor del enumerado) |
| `Empty()` | El valor no está vacío en ese sentido |
| `NotNull()` | El valor es nulo |
| `Equal(v)`, `NotEqual(v)` | El valor no es / es `v` |
| `GreaterThan(v)`, `GreaterThanOrEqualTo(v)`, `LessThan(v)`, `LessThanOrEqualTo(v)` | La comparación es falsa |
| `InclusiveBetween(a, b)`, `ExclusiveBetween(a, b)` | El valor está fuera del rango (con o sin sus límites) |
| `MaximumLength(n)`, `MinimumLength(n)`, `Length(min, max)` | Un texto es más largo o más corto |
| `Matches(patrón)` | Un texto no cumple la expresión regular |
| `EmailAddress()` | Un texto no es una dirección de correo |
| `Must(v => …)`, `Must((x, v) => …)` | El predicado devuelve `false`; la segunda forma recibe también la fila |
| `MustAsync((x, v, data, ct) => …)` | El predicado asíncrono devuelve `false`; puede leer otras tablas con `IDataContext` |

Un valor nulo pasa todas las comprobaciones salvo `NotEmpty` y `NotNull`, así que un campo opcional solo se comprueba
cuando tiene valor. Las comprobaciones de texto solo valen para campos `string`. Los mensajes por defecto usan el título
del campo en el idioma del usuario ("Límite de crédito debe estar entre 0 y 1000000.").

Después de las comprobaciones, estos modificadores ajustan la regla:

- `When(x => …)` y `Unless(x => …)` deciden si la regla entera se ejecuta para esa fila.
- `WithMessage("…")` sustituye el mensaje de la comprobación anterior; `WithMessage(x => …)` lo construye a partir de la
  fila. Pasa el texto por `T(…)` para que se traduzca ([Idiomas](../languages.md)).
- `WithSeverity(Severity.Warning)` convierte la comprobación anterior en un aviso: el usuario lo ve como un aviso en la
  página y el valor se acepta. Al guardar, los avisos nunca bloquean.
- `DependsOn(x => x.Otro, …)` vuelve a ejecutar la regla cuando cambia uno de esos campos, así que una regla sobre
  `EndDate` que compara con `StartDate` se comprueba también cuando cambia la fecha de inicio. El error se muestra en el
  campo que cambió el usuario.

## Reacciones: `OnChange`

`OnChange(x => x.Campo, …)` se ejecuta cuando el nuevo valor de un campo ha pasado sus reglas, para actualizar otros
campos de la fila: recalcular un precio, copiar una descripción, normalizar un texto. Recibe la fila y, en su forma
asíncrona, un `IDataContext` para leer otras tablas:

```csharp
v.OnChange(x => x.ItemNo, async (x, data, ct) =>
{
    var item = await data.GetAsync<Item>(x.ItemNo);
    x.Description = item.Description;
    x.UnitPrice = item.UnitPrice;
});
```

Una reacción solo se ejecuta cuando ese campo cambia desde la interfaz o desde `data.ValidateAsync`; no se ejecuta al
guardar. Si una reacción lanza una excepción, el cambio se deshace.

## Al cambiar un campo

Cuando el usuario cambia un campo, o el código llama a `data.ValidateAsync(row, x => x.Campo, valor)`:

1. Se asigna el nuevo valor.
2. Se ejecutan los suscriptores de `OnBeforeValidate` ([Eventos](events.md#antes-de-validar-un-campo-onbeforevalidate-y-validar-desde-código)).
3. Se ejecutan las reglas de ese campo y las que dependen de él: las de la tabla, las de sus extensiones de tabla y, en
   una página, las de la página. Todos los fallos se muestran juntos, bajo el campo.
4. Se ejecutan las reacciones `OnChange` de la tabla y de sus extensiones.
5. Se ejecutan los suscriptores de `OnAfterValidate`.
6. En una página, se ejecutan las reacciones de la página.

Si falla cualquier paso, la fila vuelve a los valores que tenía antes del cambio, incluidos los cambios de las
reacciones. Las reglas de los atributos (`[MaxLength]`, `[NotBlank]`, `[MinValue]`…) se comprueban como siempre
([Campos](fields.md#propiedades-de-campo)).

## Al guardar

Antes de escribir una fila, desde la ficha, una lista, la API, un trabajo o el código, las reglas se ejecutan otra vez:

- **Fila nueva**: todas las reglas de la tabla y de sus extensiones.
- **Fila modificada**: las reglas de los campos cuyo valor ha cambiado y las que dependen de ellos. Una fila guardada
  antes de que existiera una regla se puede seguir editando sin corregir todos los valores antiguos.

Todos los errores del guardado se informan juntos con los de los atributos de campo: en la ficha cada uno va bajo su
campo, y la API responde `400` con todos los errores en `details` ([Llamar a la API, "Errores"](../api.md#10-errores)).
Las reacciones y las reglas de página no se ejecutan al guardar.

## Comprobar sin guardar: `CheckAsync`

`data.CheckAsync(row)` ejecuta todas las reglas de la tabla de la fila como en una inserción y devuelve un
`ValidationResult` en vez de lanzar una excepción: `IsValid`, `Errors` y `Warnings`, cada uno un `UserError` con su
campo. Úsalo antes de una acción que solo deba continuar con filas válidas:

```csharp
var result = await data.CheckAsync(order, cancellationToken);
if (!result.IsValid) throw new CollectedErrorsException(result.Errors);
```

## Extensiones de tabla

Una extensión de tabla declara reglas para sus propios campos de la misma forma, y añade reglas a los campos de la tabla
base con `Base<T>()`. Solo puede añadir reglas: no puede quitar ni sustituir las de la tabla.

```csharp
[ExtendsTable<Customer>]
public class CustomerFleet : TableExtension<Customer>, IValidations<CustomerFleet>
{
    public decimal FleetDiscount { get; set; }

    public static void Validations(ValidationBuilder<CustomerFleet> v)
    {
        v.RuleFor(x => x.FleetDiscount).InclusiveBetween(0m, 50m);
        v.Base<Customer>().RuleFor(c => c.Email).NotEmpty().WithMessage(T("Fleet customers need an email address."));
    }
}
```

Las reglas que declara una extensión se ejecutan con los permisos de esa extensión, como el resto de su código.

## Reglas de página: `IPageValidations`

Una página puede añadir reglas y reacciones que solo se aplican cuando el usuario edita la fila en esa página, por
ejemplo una comprobación más estricta en una página de alta simplificada. Se ejecutan después de las reglas y reacciones
de la tabla, reciben un `PageContext` (el usuario, la hora, los diálogos) y nunca se ejecutan desde la API, desde el
código ni al guardar:

```csharp
public class QuickCustomerCard : CardPage<Customer>, IPageValidations<Customer>
{
    public static void Validations(ValidationBuilder<Customer> v)
    {
        v.RuleFor(x => x.CreditLimit).LessThanOrEqualTo(5_000m)
            .WithMessage(T("Customers created here start with a credit limit of 5000 or less."));
        v.OnChange(x => x.Country, async (x, page) =>
        {
            if (x.Country != "ES" && !await page.ConfirmAsync(T("Foreign customers need a VAT number. Continue?")))
                throw new PlatformException(T("The country was not changed."));
        });
    }
}
```

Una extensión de página las declara con la misma interfaz en la clase de la extensión de página. Solo pueden tenerlas
las páginas donde el usuario edita campos: fichas, listas, partes de lista y hojas de trabajo.

## Errores

| Código | Cuándo |
|---|---|
| `DF0540` | Una regla o reacción nombra algo que no es un campo almacenado de la tabla, o `Base<T>()` nombra una tabla que la extensión no extiende |
| `DF0541` | Una regla o reacción de tabla usa el `PageContext`, que solo existe en una página |
| `DF0542` | `RuleFor` sin ninguna comprobación |
| `DF0543` | Reglas de página en una página donde no se pueden editar campos |

`CommitAsync` dentro de una regla o una reacción se rechaza en tiempo de ejecución y el analizador lo señala (`DF0192`).
Catálogo completo en [Códigos de error](../errors.md).
