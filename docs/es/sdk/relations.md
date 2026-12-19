# Relaciones entre tablas

[English](../../sdk/relations.md) · **Español**

Un campo que guarda un valor de otra tabla lleva una relación. Vale para una tabla de la misma extensión o de otra de la
que esta dependa (`Dependencies` en `[assembly: Extension]`; el proyecto la referencia con `PrivateAssets="all"`, como
`tests/Fixtures/Fabrikam.Vehicles`). Una relación simple se declara con `[TableRelation]`:

```csharp
[MaxLength(20), Field("customer_no"), Caption("Customer No.")]
[TableRelation<Customer>(DisplayField = nameof(Customer.Name))]
public string CustomerNo { get; set; } = string.Empty;          // string? si la relación es opcional
```

- Apunta por defecto a la clave primaria de la tabla relacionada; un argumento nombra otro campo
  (`nameof(Item.SearchName)`, `nameof(TableEntity.SystemId)`), único o no. El campo debe tener el mismo tipo .NET que el
  campo al que apunta.
- **Clave foránea** cuando el destino es único: la clave primaria (de un solo campo, o completada por la fila, ver más
  abajo) o `SystemId`. El sincronizador la crea (`fk_<tabla>_<campo>`), también entre esquemas de extensiones distintas.
  `OnDelete` elige `Restrict` (por defecto: no se puede borrar la fila mientras alguien la referencie; la UI muestra qué
  tabla la retiene), `Cascade` o `SetNull` (el campo debe admitir null; solo se vacía el campo, nunca la empresa ni los
  demás campos de la clave).
- **Sin clave foránea** cuando el destino no es único (cualquier otro campo, también uno con `[Unique]`, cuyo índice
  ignora los valores vacíos): el framework comprueba al guardar que alguna fila tenga ese valor, e impide borrar, o cambiar
  el valor de, la última fila que lo tiene mientras alguien la referencie. `OnDelete = RelationDelete.None` lo desactiva;
  `Cascade` y `SetNull` no son posibles (`DF0183`). Cada guardado busca el valor, así que la tabla relacionada necesita un
  índice que empiece por ese campo: sin él la validación del paquete avisa con `DF0187`.
- Multiempresa: toda tabla es por empresa salvo `[Table("x", DataPerCompany = false)]` (ver `docs/es/environments.md`).
  Entre dos tablas por empresa el valor se busca en la empresa de la fila (la clave foránea lleva la empresa delante);
  una tabla compartida solo puede tener clave foránea a una tabla por empresa por `SystemId` (`DF0030`).
- En la ficha el campo se edita con un desplegable de Blueprint (`BbCombobox`) que busca en el servidor por el campo de
  destino y por `DisplayField`, en lotes de 50 con desplazamiento infinito (una opción por valor, aunque varias filas lo
  compartan). Un valor que no existe se rechaza al guardar con un error junto al campo.
- Cada opción muestra el valor y el campo de `DisplayField` (`C0001 · Acme`). Con `ShowKey = false` (y un
  `DisplayField`) el desplegable y el valor de solo lectura (celdas de lista, FactBoxes) muestran solo ese campo: para
  claves que son identificadores técnicos, como el nombre de tipo de un Role Center. El texto de solo lectura se busca una
  vez por valor y circuito, así que úsalo con tablas relacionadas pequeñas.
- Un campo de relación añadido a una tabla que ya tiene filas debe admitir null: si no, el valor por defecto de las
  filas existentes no estaría en la tabla relacionada y la clave foránea no se podría crear.
- Todas las claves foráneas llevan `ON UPDATE CASCADE`: renombrar la fila a la que apuntan (más abajo) cambia también
  el campo de las filas que la referencian. El sincronizador rehace las que se crearon sin él.

## Relaciones con condiciones y filtros

Las relaciones que dependen de la fila o filtran la tabla relacionada se declaran en código: la tabla implementa
`ITableRelations<T>` y las enumera en su método estático `Relations`, con expresiones tipadas en vez de texto, así que
renombrar un campo es un error de compilación. Un campo no puede tener a la vez `[TableRelation]` y una línea en
`Relations` (`DF0185`).

```csharp
public class SalesLine : TableEntity, ITableRelations<SalesLine>
{
    public SalesLineType Type { get; set; }
    [MaxLength(20)] public string? No { get; set; }
    [MaxLength(10)] public string? VariantCode { get; set; }

    public static void Relations(RelationBuilder<SalesLine> r)
    {
        // Branches: the first whose When holds applies.
        r.Field(x => x.No).When(x => x.Type == SalesLineType.Item)
            .To<Item>().Where((x, i) => !i.Blocked).Display(i => i.Description);
        r.Field(x => x.No).When(x => x.Type == SalesLineType.Resource)
            .To<Resource>().Display(res => res.Name);

        // The variant of the line's item: the key (ItemNo, Code) is completed by the row.
        r.Field(x => x.VariantCode).To<ItemVariant>(v => v.Code).Where((x, v) => v.ItemNo == x.No);
    }
}
```

- `Field(x => x.F)` es el campo que guarda el valor; `To<T>()` apunta a la clave primaria de `T` y
  `To<T>(t => t.Campo)` a cualquier campo. `Display`, `ShowKey(false)` y `OnDelete(…)` son el `DisplayField`, el
  `ShowKey` y el `OnDelete` del atributo.
- `Where((x, t) => …)` limita qué filas se pueden elegir: una comparación con un campo de la fila
  (`c.AccountNo == x.AccountNo`) toma el valor de la fila que se edita, una con una constante filtra siempre.
  `Where(t => !t.Blocked)` cuando no hace falta la fila; varias llamadas se combinan con AND. El desplegable solo ofrece
  esas filas y guardar otra falla junto al campo («Contact '7' does not meet the filter Account No.=C0001.»).
- Si el destino es un campo de la clave y `Where` toma el resto de la clave de campos de la fila (`v.ItemNo == x.No`), la
  relación es única y lleva una clave foránea compuesta
  (`(company_name, no, variant_code) → item_variant(company_name, item_no, code)`); `To<ItemVariant>()` sin campo elige el
  campo de la clave que `Where` deja libre. El resto de `Where` lo comprueba el framework además de la clave foránea.
- `When(x => …)` convierte la línea en una rama: varias líneas sobre el mismo campo se evalúan en el orden en que se
  declaran, vale la primera cuyo `When` se cumple, una sin `When` (como mucho una, va la última) es la de «si no», y sin
  ninguna activa el campo admite cualquier valor (la ficha lo edita como texto). Un campo de la clave no puede tener ramas
  (`DF0183`).
- `LookupOnly()` ofrece el desplegable pero no comprueba nada ni crea clave foránea.
- `When` y `Where` se ejecutan en memoria (para elegir la rama mientras se edita) y en SQL (desplegable, comprobaciones,
  borrados), así que solo usan campos guardados de la fila y de la tabla relacionada, constantes y valores de enumerados
  (también de `ExtensibleEnum`), `==`, `!=`, `<`, `<=`, `>`, `>=`, `&&`, `||`, `!`, campos sí/no,
  `new[] { … }.Contains(t.Campo)`, `StartsWith`, `EndsWith` y `Contains` sobre texto, y `== null`. Cualquier otra cosa es
  `DF0180` (`When`) o `DF0181` (`Where`); `When` no puede usar el propio campo de la relación.
- Una relación condicional no tiene clave foránea: el framework comprueba el valor al validar el campo (ficha, lista,
  API, `IDataContext.ValidateAsync`) y en todo guardado, también desde código, cuando cambia el campo o algo de lo que lee
  su relación (los campos de la fila en `When` y `Where`). Los errores son los mismos que los de la clave foránea:
  «'X' does not exist in Account.».
- Borrar una fila que una relación sin clave foránea referencia se impide, como `Restrict` (`Cascade` y `SetNull` dan
  `DF0183`; `None` lo permite). Renombrarla actualiza las filas que la referencian por esa relación, en su empresa, cuando
  el destino es único.
- El desplegable de la ficha sigue a la fila: si cambia `Type`, se recarga con la otra tabla. Las comparaciones simples de
  `Where` pasan a ser filtros fijos del diálogo «Seleccionar de la lista completa» (y valores por defecto de una fila
  creada allí); el resto se aplica como condición fija. El panel de filtros, el kanban y la planificación solo usan
  relaciones simples (una sin `When`).

Una extensión de tabla añade ramas a un campo de la tabla que extiende, por ejemplo para un valor que añade a un enumerado
extensible. El autor de la tabla lo permite con `Extensible()` en el campo (entonces toda rama del campo necesita `When`);
las ramas añadidas van detrás de las de la tabla.

```csharp
[ExtendsTable<SalesLine>]
public class SalesLineRental : TableExtension<SalesLine>, ITableRelations<SalesLineRental>
{
    public static void Relations(RelationBuilder<SalesLineRental> r)
        => r.Base<SalesLine>().Field(x => x.No).When(x => x.Type == SalesLineTypes.Rental).To<RentalAsset>();
}
```

Una rama sobre un campo que no es `Extensible()`, o sin `When`, es `DF0186`.

## Renombrar registros

Cambiar la clave de una fila guardada es renombrarla. Se puede en toda tabla salvo las virtuales, las de configuración,
las de clave autoincremental y las que no tienen `[Key]`; `[Table("x", AllowRename = false)]` lo impide en una tabla
concreta (`AllowRename = true` en una de las que no se pueden renombrar es `DF0184`).

- En la ficha la clave de una fila guardada se puede editar: al salir del campo se pregunta «Do you want to rename the
  record?», y al aceptar se renombra y la dirección pasa a la clave nueva. La lista en edición no renombra.
- Desde código: `await data.RenameAsync(cliente, "C0099")` (los valores de los campos `[Key]` en orden, sin la empresa), en la
  transacción de quien llama. Por la API, un `PATCH` que cambia un campo de la clave renombra después de guardar lo demás.
  `TableService.RenameAsync(tabla, systemId, versión, clave)` es lo que usan la ficha y la API.
- El orden: el evento `TableEvent.OnBeforeRename`, el gancho `OnRename()`/`OnRenameAsync(data, ct)` de la tabla (la fila ya
  tiene la clave nueva; la anterior se lee con `data.OriginalAsync(this)`), el `UPDATE` de la clave (con la versión leída:
  si otra sesión cambió la fila, conflicto de concurrencia), las relaciones condicionales que apuntan a la fila y
  `TableEvent.OnAfterRename`. No pasa por `OnModify`. Las claves foráneas cambian solas con `ON UPDATE CASCADE`.
- Si ya existe una fila con la clave nueva: «Customer 'C0099' already exists.». El registro de cambios apunta el cambio
  de cada campo de la clave.
