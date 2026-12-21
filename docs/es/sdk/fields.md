# Campos y validación

[English](../../sdk/fields.md) · **Español**

Un campo es una propiedad pública de lectura y escritura de una tabla. Su tipo de C# decide el tipo de columna y el
control con que la pinta la interfaz; los atributos añaden reglas que la plataforma hace cumplir en cada guardado, desde
la interfaz, la API o el código.

```csharp
public class Customer : TableEntity
{
    [Key, MaxLength(20), NotBlank] public string No { get; set; } = "";
    [MaxLength(100)] public string Name { get; set; } = "";
    [DecimalPlaces(2, 2), MinValue(0), ToolTip("The most the customer may owe before new orders are blocked.")]
    public decimal CreditLimit { get; set; }
    public CustomerKind Kind { get; set; }                      // un enumerado
    public bool Blocked { get; set; }
    [Caption("E-Mail"), MaxLength(80)] public string? Email { get; set; }
    [Secret, MaxLength(200)] public string? ApiKey { get; set; }
}
```

## Declarar un campo

- **Nombre y caption.** La columna es el nombre de la propiedad en snake_case (`CreditLimit` → `credit_limit`), o el que
  da `[Field("…")]`; como con las tablas, renombrar una propiedad sin `[Field]` renombra la columna. El caption es
  `[Caption("…")]` o el nombre de la propiedad separado en palabras («Credit Limit»). `[NotMapped]` deja fuera una
  propiedad.
- **Ayuda emergente.** `[ToolTip("…")]` es una explicación corta que aparece al dejar el puntero sobre el
  caption del campo en una ficha o sobre la cabecera de su columna en una lista, en todas las páginas que enseñan el
  campo, y describe la propiedad en el `$metadata` de una página API. Como un caption, es una clave de traducción. Una
  página puede dar su propio texto con `.ToolTip("…")`
  ([Páginas](pages.md#ayuda-emergente-de-los-campos-y-texto-de-la-página)). El analizador sugiere
  una para cada campo que no la tiene (`DF0580`, solo información: nunca hace fallar una compilación).
- **Tipos.** Texto (`string`, con `[MaxLength]` para un `varchar`), números (`int`, `long`, `short`, `decimal`, `double`,
  `float`), `bool`, fechas y horas (`DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`), `Guid`, `byte[]`, enumerados
  de C# (también `[Flags]`), [enumerados extensibles](enums.md) y columnas JSON
  ([Campos JSON](../data.md#campos-json-jsonb)). Un tipo que admite null (`string?`, `decimal?`) hace el campo opcional.
  Cada tipo tiene un control por defecto ([Controles y disposiciones](../components.md#control-por-defecto)).
- **Valores por defecto.** Una fila nueva toma el valor que le da el inicializador de la propiedad.
- **Otros tipos de campo.** Un campo puede apuntar a otra tabla ([Relaciones](relations.md)), calcularse a partir de otra
  tabla ([FlowFields](flowfields.md)) o de la propia fila ([Campos computed](computed-fields.md)), guardar un archivo
  ([Campos `[Media]`](files.md)) o un usuario ([Campos de usuario](#campos-de-usuario-usercode-y-me)).
- **Reglas de negocio.** Una regla que depende de otros campos o tablas, y lo que pasa cuando cambia un campo, se declaran
  campo a campo con `IValidations<T>` ([Reglas de validación](validations.md)), o en un suscriptor de otra extensión
  ([Eventos](events.md#antes-de-validar-un-campo-onbeforevalidate-y-validar-desde-código)).

## Propiedades de campo

`[MaxLength]`, `[NotBlank]`, `[MinValue]`/`[MaxValue]`, `[DecimalPlaces]`, `[BlankZero]` y `[Secret]` (texto cifrado en la base,
fuera de la API, de Excel y del registro de cambios; ver [Campos secretos](../data.md#campos-secretos)) se ponen en la propiedad de la
tabla (o de una extensión de tabla). La regla la aplica la plataforma al validar el campo y al guardar desde
cualquier camino, también desde el código de la extensión, así que no hace falta repetirla en una [regla de validación](validations.md). Tabla de
atributos, mensajes y caminos en [data.md, «Propiedades de campo»](../data.md#propiedades-de-campo); muestra en
`Acme.Customers/Tables/Customer.Table.cs` (`No`, `CreditLimit`, `DiscountPct`, `MonthlyOrders`).

## Comprobar un campo: `TestField`

`TestField` comprueba el valor de un campo desde un gancho o sobre cualquier fila (`invoice.TestField(invoice.Status, …)`). Tiene dos formas:

- `TestField(Name)` falla si el campo tiene el valor por defecto de su tipo: null, un texto vacío o en blanco, `0`,
  `false`, la fecha u hora por defecto, `Guid.Empty` o un valor de enumerado con ordinal 0. Mensaje: "Name debe tener un valor."
- `TestField(Status, DocumentStatus.Open)` falla si el campo tiene cualquier otro valor (el texto se compara exacto y un
  texto null equivale a `""`). Mensaje: "Status debe ser igual a 'Open'. El valor actual es 'Released'."

Las dos lanzan `FieldValidationException` para ese campo, así que la ficha muestra el error a su lado. El nombre del
campo se toma de la expresión y el mensaje muestra su caption en el idioma del usuario. No pases el nombre tú:
`TestField(Code, nameof(Code))` es el error de analizador `DF0135`, porque en un campo de texto el segundo argumento es el
valor que debe tener.

```csharp
public override void OnInsert()
{
    TestField(CustomerNo);
    TestField(Status, DocumentStatus.Open);
}
```

## Campos de usuario (`[UserCode]`) y `%me`

Para relacionar un registro con un usuario: `[UserCode]` en un campo de texto guarda el código de un usuario de la
plataforma (`ICurrentUser.UserCode`, ver [seguridad](../security.md#código-de-usuario)). La ficha lo edita con un lookup que
busca usuarios por código, nombre o correo; al validar se guarda el código en mayúsculas y uno que no existe se rechaza
(`'X' is not a user.`). También vale en un campo calculado (un `Lookup` del campo de usuario de otra tabla), que
se pinta y filtra igual.

En un filtro, `%me` es el código de quien consulta: en listas, vistas, widgets, acciones (`ActionContext.User.UserCode`) y
filtros de borrado. Sin usuario (un cliente M2M, un job), `%me` no coincide con nada. Muestra en Northwind.Helpdesk:

```csharp
[UserCode, MaxLength(50), Field("user_code"), Caption("User")]
public string? UserCode { get; set; }                                   // Agent: el usuario que trabaja como agente

[UserCode, MaxLength(50), Field("agent_user"), Caption("Agent User"), Computed]
public string? AgentUser { get; set; }                                  // Ticket: el usuario del agente asignado
// In Ticket.Computed:
c.Field(x => x.AgentUser).Lookup<Agent>(a => a.UserCode, (x, a) => a.Code == x.AgentCode);

list.View("My tickets", v => v.Where(t => t.Status, Ticket.OpenFilter).Where(t => t.AgentUser, "%me"));
```

`[UserCode]` en algo que no es texto o junto a `[TableRelation]` o `[FlowFilterField]` es `DF0087`. No hay tabla «User
Setup» de la plataforma: cada extensión guarda su configuración por usuario en su propia tabla con un campo `[UserCode]`
como clave.
