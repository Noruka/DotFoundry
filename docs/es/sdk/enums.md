# Enumerados extensibles

[English](../../sdk/enums.md) · **Español**

Un campo con un conjunto de valores que otras extensiones pueden ampliar se declara con `ExtensibleEnum<T>`.
Es una clase sellada con un campo
`public static readonly` por valor; el nombre del valor es el del campo y el número que se le da, su **ordinal**, que es lo
que se guarda en la base de datos:

```csharp
[Implements<ICustomerStatusPolicy>(Default = typeof(InvoicingAllowed), UnknownValue = typeof(InvoicingBlocked))]
public sealed class CustomerStatus : ExtensibleEnum<CustomerStatus>
{
    [Caption("Active"), Style(FieldStyle.Favorable)] public static readonly CustomerStatus Active = Value(0);
    [Caption("On hold"), Style(FieldStyle.Attention)] public static readonly CustomerStatus OnHold = Value(1);
    [Caption("Closed"), Style(FieldStyle.Unfavorable), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus Closed = Value(2);
}

[Field("status"), Caption("Status")]
public CustomerStatus Status { get; set; } = CustomerStatus.Active;   // obligatorio; CustomerStatus? si puede faltar
```

Otra extensión le añade valores con una clase estática `[ExtendsEnum]`. Sus valores salen en la
ficha, la lista, los filtros, el kanban y la API de todo entorno donde estén instaladas las dos:

```csharp
[ExtendsEnum<CustomerStatus>]
public static class FleetCustomerStatus
{
    [Caption("Fleet review"), Style(FieldStyle.Ambiguous), Implementation<InvoicingBlocked>]
    public static readonly CustomerStatus FleetReview = CustomerStatus.Value(50000);
}
```

- **Cuándo usar cada uno**: un conjunto cerrado que nadie más debe ampliar, o un `[Flags]`, sigue
  siendo un `enum` de C#; lo que otra extensión pueda querer ampliar es un `ExtensibleEnum`. Todo `ExtensibleEnum` se puede
  ampliar.
- **Valores**: cada valor es una única instancia, así que `==` compara valores (también en LINQ: `c.Status == CustomerStatus.Closed`
  se traduce a SQL por el ordinal). `[Caption]`, `[Style]` y `[Obsoleted]` se ponen en el campo como en un `enum`; un valor
  obsoleto se sigue leyendo y mostrando, pero no se ofrece al elegir.
- **Ordinales**: los elige quien declara el valor. Solo se comprueba que no se repitan (no hay tramos
  por extensión): dos valores con el mismo ordinal o el mismo nombre en un entorno impiden instalar la segunda extensión
  (`DF0171`, `DF0172`). Conviene que cada extensión use números altos y propios (50000, 50001…) para no chocar con otras.
- **Valores desconocidos**: si se desinstala la extensión que añadía un valor, sus filas conservan el ordinal. Se leen como
  un valor desconocido (`IsUnknown`, nombre y caption = el número), se pueden filtrar por el número y se vuelven a guardar
  igual; la ficha lo enseña como una opción más que no se puede volver a elegir.
- **Los valores del entorno en código**: `IEnumValues` (por constructor o como parámetro de una acción, un suscriptor o un
  job) da `All<T>()`, `TryParse<T>(texto, out valor)` por nombre, caption u ordinal y `FromOrdinal<T>(n)`. Lo que no hay que
  hacer es un `switch` sobre los valores: no conoce los que añaden otras extensiones.
- **Comportamiento por valor**: `[Implements<IInterfaz>(Default = …, UnknownValue = …)]` en la clase y
  `[Implementation<Clase>]` en cada valor que no use la `Default`. `IEnumImplementations.Get<IInterfaz>(valor)`
  crea la implementación del valor resolviendo su constructor con los servicios de la extensión y de la plataforma; un
  valor desconocido usa `UnknownValue` y, sin ella, da un error que lo explica. Un valor sin implementación ni `Default` es
  `DF0174`. Muestra: `SalesInvoiceEvents` en Acme pregunta a la política del estado del cliente si se le puede facturar,
  y Fabrikam bloquea las facturas de los clientes en «Fleet review» con la suya.
- **Filtros y direcciones**: un valor se escribe por su nombre (`?Status=FleetReview`), su caption o su ordinal, con la
  sintaxis de filtros de siempre (`Active|FleetReview`, `<>Closed`).
- **API**: el campo es un `EnumType` de OData con los valores del entorno, por nombre; un ordinal desconocido viaja como su
  número y no se puede escribir.
- **Errores**: la clase no es sellada, no deriva de `ExtensibleEnum` de sí misma o un valor no es `public static readonly`
  (`DF0170`); `[ExtendsEnum]` en una clase que no es estática, sobre un `enum` de C# o sobre un enumerado que no está
  instalado (`DF0173`); una página que nombra un valor que no declara ninguna extensión instalada (`DF0175`). El analizador
  avisa de `DF0170` y `DF0173` mientras se escribe.

Detalle de cómo se guarda en [data.md, «Enumerados»](../data.md#enumerados); recorrido `tests/e2e/enums.mjs`.
