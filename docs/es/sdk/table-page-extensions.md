# Extender otras extensiones

[English](../../sdk/table-page-extensions.md) · **Español**

Una extensión puede construirse sobre otra sin tocarla: añade campos a sus tablas, los coloca en sus páginas, añade
acciones y reacciona a sus eventos ([Eventos](events.md)). La otra extensión se declara como dependencia (`Dependencies`
en `[assembly: Extension]`, [Crear una extensión](create-extension.md#dependencias-y-versiones)) y el proyecto la
referencia con `PrivateAssets="all"`. La muestra completa es `tests/Fixtures/Fabrikam.Vehicles`, que extiende `Customer` de `tests/Fixtures/Acme.Customers`; su recorrido en el navegador es `tests/e2e/extensibility.mjs`. Sus errores de metadatos son `DF0050` a `DF0055`.

## Extensiones de tabla

```csharp
[ExtendsTable<Customer>]
public class CustomerFleet : TableExtension<Customer>, IValidations<CustomerFleet>
{
    [Field("fleet_discount"), Caption("Fleet Discount %")]
    public decimal FleetDiscount { get; set; }

    [MaxLength(60), Field("fleet_manager"), Caption("Fleet Manager")]
    public string? FleetManager { get; set; }

    public static void Validations(ValidationBuilder<CustomerFleet> v)
    {
        v.RuleFor(x => x.FleetDiscount).InclusiveBetween(0m, 50m);          // como en una tabla
        v.Base<Customer>().RuleFor(c => c.Email).NotEmpty();                 // añade una regla a un campo de la tabla
    }
}
```

- Los campos viven en una **tabla compañera** del esquema de la extensión que extiende, con el mismo nombre que la tabla
  extendida (`fabrikam_vehicles.customer`): una fila por fila base, clave `system_id` igual al `SystemId` de la fila base,
  clave foránea en cascada (al borrar el cliente se va su compañera) y la empresa copiada si la tabla es por empresa. La
  tabla extendida no cambia; `SchemaSynchronizer` crea la compañera como una tabla más.
- En código, `customer.Extension<CustomerFleet>()` da la extensión de esa fila (se crea vacía si no hay fila compañera;
  `IsPersisted` dice si existe en la base de datos) y lo que se cambie se guarda con la fila base en el mismo
  `SaveChanges`, también si solo se tocaron campos de la extensión. Una fila leída con `IDataContext.Query<T>()` trae sus
  compañeras con `data.LoadExtensionsAsync(fila)`; las que carga `TableService` (lista, ficha, acciones) ya vienen con ellas.
- Un campo de extensión no puede llamarse como un campo de la tabla o de otra extensión suya (`DF0050`, que el analizador
  también marca frente a la tabla): pon a los campos de una extensión su propio prefijo (`FleetDiscount`), así la tabla
  puede añadir campos en una versión posterior sin romperla. Los nombres de clase de las extensiones, como los de todo
  objeto, también son únicos en el entorno (`DF0006`; ver [Nombres físicos](../data.md#nombres-físicos)).
- Un campo de extensión se identifica en filtros y orden por su **clave** `Extensión.Propiedad`
  (`FieldMetadata.Key`: `CustomerFleet.FleetDiscount`); los campos propios siguen siendo `Propiedad`.
  `TableMetadata.AllFields` recorre los propios y los de todas las extensiones; `FindField(clave)` y `Field(PropertyInfo)`
  encuentran cualquiera. Un campo de extensión solo se calcula y se filtra si quien actúa puede leer la tabla compañera.
- Reglas (`DF0050`): la clase deriva de `TableExtension<T>` y lleva `[ExtendsTable<T>]` con la misma `T`; `T` es
  una tabla instalada y no otra extensión; dos extensiones de la misma tabla no comparten nombre de clase.
- **Relaciones y campos calculados**: una extensión de tabla declara `[TableRelation]`, FlowFields y
  `[FlowFilterField]` como una tabla (su `IComputedFields<T>` solo puede declarar FlowFields). La relación es una clave
  foránea de la tabla compañera (la violación llega como error del campo `Extensión.Propiedad`; borrar el destino
  referenciado se impide). En la condición de un FlowField, `x.Campo` es un campo de la propia extensión y
  `x.Base().Campo` uno de la tabla extendida. El calculado se evalúa sobre la fila extendida, así que tiene valor aunque
  la fila no tenga compañera, y se ordena, filtra y usa en vistas como cualquier otro (`AccountSupport.OpenTickets` con
  `>0`). Muestra en el helpdesk, sobre la cuenta del CRM:

  ```csharp
  [ExtendsTable<Account>]
  public class AccountSupport : TableExtension<Account>, IComputedFields<AccountSupport>
  {
      [MaxLength(20), Field("support_agent"), Caption("Support Agent")]
      [TableRelation<Agent>(DisplayField = nameof(Agent.Name))]
      public string? SupportAgent { get; set; }

      [Field("support_agent_email"), Caption("Agent E-Mail"), Computed]
      public string? SupportAgentEmail { get; set; }

      [Field("open_tickets"), Caption("Open Tickets"), Computed]
      public int OpenTickets { get; set; }

      public static void Computed(ComputedBuilder<AccountSupport> c)
      {
          c.Field(x => x.SupportAgentEmail).Lookup<Agent>(a => a.Email, (x, a) => a.Code == x.SupportAgent); // field of the extension
          c.Field(x => x.OpenTickets).Count<Ticket>((x, t) => t.AccountNo == x.Base().No                     // field of the extended table
              && t.Status != TicketStatus.Resolved && t.Status != TicketStatus.Closed);
      }
  }
  ```
- Lo que no hay: cambiar campos de la tabla base.

## Extensiones de página con disposición

```csharp
[ExtendsPage<CustomerCard>]
public class CustomerCardFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddField<CustomerFleet>(f => f.FleetManager).After<Customer>(c => c.Email);   // en el grupo del ancla
        page.AddGroup("Fleet", g => { g.Field<CustomerFleet>(f => f.FleetDiscount).Format("N2"); g.Field<CustomerFleet>(f => f.PreferredFuel); });
    }

    [PageAction("Vehicles", Area = ActionArea.Related)]                                    // las acciones van igual
    public void OpenVehicles(ActionContext<Customer> context) => context.Open<VehicleList>();
}

[ExtendsPage<CustomerList>]
public class CustomerListFleet : PageExtension<Customer>
{
    protected override void Build(PageExtensionBuilder<Customer> page)
    {
        page.AddColumn<CustomerFleet>(f => f.FleetDiscount).After<Customer>(c => c.CreditLimit).Format("N2");
        page.AddFilterField<CustomerFleet>(f => f.FleetManager);
    }
}
```

- `AddColumn` (listas, ListParts y widgets de lista), `AddField` (fichas y FactBoxes; `InGroup("…")`, `After`/`Before` de un
  campo que la página ya muestra; sin ancla, al final del último grupo), `AddGroup` (fichas), `AddFilterField`, `AddPart` y
  `AddFactBox`. El campo puede ser de la tabla de la página o de cualquiera de sus extensiones de tabla.
- El campo o la columna añadidos admiten las mismas opciones que en la página propia (`Control`, `Format`, `ReadOnly`,
  `Help`, `ToolTip`, `Placeholder`, `Range`, `Mask`, `Importance`, `FullWidth`, `Style`, `Style<T>(fila => …)`), validadas igual
  (`DF0040`, `DF0041`); por ejemplo `page.AddColumn<AccountSupport>(s => s.Tier).After<Account>(a => a.Type).Control(FieldControl.Badge)`.
- Las extensiones se funden al compilar el modelo, en orden de dependencias; la página resultante es la que ven la UI,
  los permisos y las acciones. Errores `DF0051`: campo que no es de la tabla ni de sus extensiones, ancla o grupo que la
  página no muestra, columna en una ficha, campo repetido, `PageExtension<T>` de una tabla distinta a la de la página,
  `First()` junto con `After`/`Before`.
- `First()` pone la columna o el campo añadidos al principio en vez de al final: `page.AddColumn<CustomerFleet>(f => f.FleetDiscount).First()`
  es la primera columna de la lista; en una ficha, el primer campo de su grupo (`InGroup`, o el primer grupo).

**Anclas**: una extensión coloca elementos junto a cualquier elemento con nombre de la página (ver
[Páginas compuestas](parts.md#páginas-compuestas-zonas-y-elementos-con-nombre)), también de otra extensión que ya se haya fundido, y
cambia sus propiedades:

```csharp
page.AddAfter("General", c => c.Group("Support", g => g.Field<AccountSupport>(s => s.SupportTier)));
page.AddBefore("AccountContactsPart", c => c.Part<AccountTicketsPart>().Caption("Tickets").Link<Ticket>(t => t.AccountNo, a => a.No));
page.AddLast("Selected", c => c.Group("Totals", g => g.Field(o => o.Amount)).Span(4));   // dentro de una fila, pestaña o zona
page.Modify("Activities", m => m.Visible(false));                                        // también Caption, Collapsed y Span
```

- `AddAfter`/`AddBefore` ponen los elementos detrás o delante del ancla, en su mismo contenedor; `AddFirst`/`AddLast`, al
  principio o al final de un contenedor (fila, pestaña, grupo o una zona: `PageZones.Content`, `Start`, `End`). Dentro de un
  grupo solo van campos (`c.Field(…)`), y un campo también sirve de ancla.
- `Modify(nombre, …)` cambia el caption, la visibilidad, si nace plegado o el `Span` de un elemento; un elemento oculto no
  se pinta ni sale en *Personalizar*.
- Los atajos de antes siguen valiendo: `AddGroup` añade el grupo detrás del último grupo del contenido, `AddPart` al final
  del contenido y `AddFactBox` al final del panel derecho.
- Las columnas de una lista también son anclas, por su nombre (el de la propiedad, o `.Name("…")`): `AddAfter("CreditLimit", c => c.Field(x => x.Email))`
  añade una columna detrás de esa, y `AddFirst`/`AddLast` con el nombre de la tabla (`PageZones.Repeater`, salvo que la
  página le diera otro) la ponen al principio o al final de las columnas.
- Un ancla que la página no tiene es `DF0023`; lo demás se valida como en la página propia (`DF0022`, `DF0024`, `DF0025`).

**Mover y cambiar lo que la página ya tiene**:

```csharp
page.Move("Statistics").After("General");                                      // un grupo, subpágina, fila, pestañas o pestaña
page.Move<Customer>(c => c.Phone).Before<Customer>(c => c.Email);              // un campo, también a otro grupo
page.MoveFirst(PageZones.Repeater, "Balance", "CreditLimit");                  // columnas al principio de la lista
page.MoveLast("Communication", "Phone", "Email");                              // varios, en ese orden
page.Modify<Customer>(c => c.CreditLimit, m => m.ReadOnly().Importance(Importance.Promoted).Width(140).Help("Approved by finance"));
page.Modify("Balance", m => m.Visible(false));                                 // también una columna de lista
```

- `Move(nombre)` o `Move<T>(x => x.Campo)` seguido de `After`, `Before`, `First` o `Last` mueve un elemento; `MoveAfter`,
  `MoveBefore`, `MoveFirst` y `MoveLast` mueven varios por nombre, manteniendo su orden. El elemento conserva su nombre,
  así que sigue siendo ancla y la personalización lo mantiene. Los movimientos se aplican después de los elementos que
  añade la extensión y antes de sus `Modify`.
- Un elemento va junto a otro elemento o dentro de un contenedor (una zona, una fila, unas pestañas o una pestaña); un
  campo, junto a otro campo o dentro de un grupo; una columna, junto a otra columna o al principio o al final de la tabla.
- `Modify` elige el elemento por nombre o, si es un campo o una columna, por propiedad (`Modify<T>(x => x.Campo, …)`).
  Además de `Caption`, `Visible`, `Collapsed` y `Span`, un campo o una columna admite `ReadOnly` (o `ReadOnly(false)` para
  volver a hacerlo editable; las reglas y permisos de la tabla siguen valiendo), `Importance`, `Width`, `Help` y `ToolTip`.
- Una columna de lista oculta con `Visible(false)` desaparece de la página (lista, exportación a Excel, *Personalizar*),
  pero las extensiones que se funden después aún pueden usarla de ancla.
- `DF0027`: un `Move` que no dice dónde, que mueve dos veces el mismo elemento, junto a sí mismo o dentro de sí mismo, o
  un campo entre un grupo y las columnas de la lista. `DF0028`: `ReadOnly`, `Importance`, `Width`, `Help` o `ToolTip` sobre algo que
  no es un campo. Un sitio donde no cabe es `DF0024`, como al añadir.
