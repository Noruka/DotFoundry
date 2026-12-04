using DotFoundry.Pages;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace Acme.Customers;

[Page(UsageCategory.Lists), Caption("Customers")]
public class CustomerList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.Name);
        list.Column(c => c.Status).Control(FieldControl.Badge);   // insignia con el [Style] de cada valor
        list.Column(c => c.CreditLimit).Format("N2");
        list.Column(c => c.Kind);
        list.Column(c => c.Rating).Control(FieldControl.Rating).Width(130);
        list.Column(c => c.Email).Control(FieldControl.Email);
        list.Column(c => c.CustomerSince);
        list.Column(c => c.Blocked);
        list.Column(c => c.Balance).Format("N2").Style<Customer>(c => c.Balance > c.CreditLimit ? FieldStyle.Unfavorable : FieldStyle.Standard); // calculados: se ordena y se filtra por ellos en SQL
        list.Column(c => c.InvoiceCount);
        // Computed: el de Sql se ordena y filtra como los calculados; el de memoria, no.
        list.Column(c => c.AvailableCredit).Format("N2");
        list.Column(c => c.CreditUsedPct).Format("N1");
        list.CardPage<CustomerCard>();
        list.OrderBy(c => c.No);
        list.Paging(PagingMode.Pages, 10);
        // Panel de filtros: todas las columnas más las etiquetas, que no son columna.
        list.FilterField(c => c.Tags);
        // Panel lateral derecho (FactBoxes), que sigue a la fila seleccionada.
        list.FactBox<CustomerDetailsFactBox>();
        list.FactBox<CustomerContactsPart>().Link<CustomerContact>(c => c.CustomerNo, c => c.No);
    }

    // Acciones de la lista. Las que reciben IQueryable<Customer>
    // actúan sobre la selección (también sobre «todas las que coinciden»); las que no reciben filas son de página.

    /// <summary>Promocionada: botón propio en la barra. Pide confirmación con el número de filas.</summary>
    [PageAction("Block", Icon = "ban", Promoted = true, Confirm = "Block {count} customer(s)? They will not be able to place orders.", Destructive = true, Permission = "Modify")]
    public async Task Block(IQueryable<Customer> selected, ActionContext<Customer> context)
    {
        var count = 0;
        foreach (var customer in selected.Where(c => !c.Blocked))
        {
            customer.Blocked = true;
            count++;
        }
        context.Message(count == 0 ? T("The selected customers were already blocked.") : T("{0} customer(s) blocked.", count));
        await Task.CompletedTask;
    }

    [PageAction("Unblock", Icon = "circle-check", Promoted = true)]
    public void Unblock(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
            customer.Blocked = false;
    }

    /// <summary>En el menú «Actions», dentro del submenú «Credit».</summary>
    [PageAction("Raise credit limit 10%", Icon = "trending-up", Group = "Credit")]
    public void RaiseCreditLimit(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
            customer.CreditLimit = Math.Round(customer.CreditLimit * 1.10m, 2);
    }

    /// <summary>Un error de negocio: se revierte todo lo que la acción hubiera cambiado y el mensaje llega a la UI.</summary>
    [PageAction("Clear credit limit", Icon = "circle-x", Group = "Credit", Confirm = "Set the credit limit of {count} customer(s) to zero?")]
    public void ClearCreditLimit(IQueryable<Customer> selected)
    {
        foreach (var customer in selected)
        {
            if (customer.Blocked)
                throw new PlatformException(T("Customer {0} is blocked; unblock it before changing its credit.", customer.No));
            customer.CreditLimit = 0;
        }
    }

    /// <summary>Acción de página: no necesita selección. Informa en una notificación.</summary>
    [PageAction("Customer statistics", Icon = "chart-bar", Area = ActionArea.Reports)]
    public void Statistics(ActionContext<Customer> context)
    {
        var customers = context.Data.Query<Customer>();
        var total = customers.Count();
        var blocked = customers.Count(c => c.Blocked);
        var credit = total == 0 ? 0 : customers.Sum(c => c.CreditLimit);
        context.Message(T("{0} customers, {1} blocked, {2:N2} total credit.", total, blocked, credit));
    }

    /// <summary>Navegación: abre otra página apilada encima de esta.</summary>
    [PageAction("Customers (scroll)", Icon = "rows-3", Area = ActionArea.Navigation)]
    public void OpenScrollList(ActionContext<Customer> context) => context.Open<CustomerScrollList>();

    /// <summary>La red de clientes como diagrama (nodos y enlaces), apilada encima de la lista.</summary>
    [PageAction("Customer network", Icon = "workflow", Area = ActionArea.Navigation)]
    public void OpenNetwork(ActionContext<Customer> context) => context.Open<CustomerNetworkDiagram>();
}

/// <summary>La misma lista con desplazamiento infinito (lotes de 50 virtualizados), para ver los dos modos de paginación.</summary>
[Page(UsageCategory.Lists), Caption("Customers (scroll)")]
public class CustomerScrollList : ListPage<Customer>
{
    protected override void Build(ListBuilder<Customer> list)
    {
        list.Column(c => c.No).Width(120);
        list.Column(c => c.Name);
        list.Column(c => c.CreditLimit).Format("N2");
        list.Column(c => c.Kind);
        list.CardPage<CustomerCard>();
        list.OrderBy(c => c.Name);
        list.Paging(PagingMode.InfiniteScroll);
    }
}

[Page, Caption("Customer Card")]
public class CustomerCard : CardPage<Customer>
{
    protected override void Build(CardBuilder<Customer> card)
    {
        // FastTabs: cada grupo se pliega y, plegado, resume en su cabecera los campos promovidos.
        card.Layout(CardLayout.FastTabs);
        card.Group("General", g =>
        {
            g.Description("Identification and how to reach the customer.");
            g.Field(c => c.No);
            g.Field(c => c.Name).Importance(Importance.Promoted).Placeholder("Company or person name");
            g.Field(c => c.Status).Control(FieldControl.ToggleGroup).Importance(Importance.Promoted);
            g.Field(c => c.Kind);
            g.Field(c => c.Priority).Control(FieldControl.Radio);
            g.Field(c => c.Email).Control(FieldControl.Email).Placeholder("name@example.com");
            g.Field(c => c.Phone).Control(FieldControl.Masked).Mask("999 999 999").Help("Nine digits; the spaces are added for you.");
            g.Field(c => c.Website).Control(FieldControl.Url);
            g.Field(c => c.OpeningTime);                                   // TimeOnly: editor de hora
            g.Field(c => c.CustomerSince);
            g.Field(c => c.LastContactAt).Importance(Importance.Additional);
            g.Field(c => c.Newsletter).Control(FieldControl.Checkbox).Importance(Importance.Additional);
            g.Field(c => c.Blocked).Importance(Importance.Additional);
        });
        card.Group("Commercial", g =>
        {
            g.Field(c => c.Channels).Help("Every channel the customer accepts.");        // [Flags]: selector múltiple
            g.Field(c => c.Tags).Control(FieldControl.Tags).Placeholder("Add a tag…");
            g.Field(c => c.Rating).Control(FieldControl.Rating).Range(0, 5);
            g.Field(c => c.DiscountPct).Control(FieldControl.Slider).Range(0, 50, 0.5).Format("N1").Importance(Importance.Promoted);
            g.Field(c => c.MonthlyOrders).Control(FieldControl.Stepper).Range(0, 999);
            g.Field(c => c.Satisfaction).Control(FieldControl.Progress).Range(0, 100).Help("Measured by the yearly survey.");
            g.Field(c => c.Color).Control(FieldControl.Color);
        });
        card.Group("Credit", g => g.Field(c => c.CreditLimit).Control(FieldControl.Currency).Importance(Importance.Promoted));
        card.Group("Notes", g =>
        {
            g.Columns(1).Collapsed();
            g.Field(c => c.Notes).Control(FieldControl.RichText).Placeholder("Anything worth remembering about this customer…");
            g.Field(c => c.Logo).Control(FieldControl.Image);
        });
        card.Group("Statistics", g =>
        {
            g.Collapsed();
            // Campos calculados: siempre de solo lectura, con el valor al abrir la ficha.
            g.Field(c => c.Balance).Format("N2").Style<Customer>(c => c.Balance > c.CreditLimit ? FieldStyle.Unfavorable : FieldStyle.Favorable);
            g.Field(c => c.OpenAmount).Format("N2");
            g.Field(c => c.InvoiceCount);
            g.Field(c => c.LastInvoiceDate);
            g.Field(c => c.AvailableCredit).Format("N2");
            g.Field(c => c.CreditUsedPct).Format("N1");
        });
        // Subpágina en el contenido (como las líneas de un documento) y FactBox a la derecha.
        card.Part<CustomerContactsPart>().Caption("Contact persons").Link<CustomerContact>(c => c.CustomerNo, c => c.No);
        // Inserción en línea: «New» añade un comentario en el grid de la subpágina, numerado al insertarse.
        card.Part<CustomerCommentsPart>().Caption("Comments").Link<CustomerComment>(c => c.CustomerNo, c => c.No);
        card.FactBox<CustomerDetailsFactBox>();
    }

    // Acciones de la ficha: reciben la fila (rastreada) y lo que le cambien se guarda al terminar. La ficha guarda sus
    // propios cambios antes de ejecutarlas. Con una fila nueva (sin guardar) están deshabilitadas.

    [PageAction("Toggle blocked", Icon = "ban", Promoted = true)]
    public void ToggleBlocked(Customer customer, ActionContext<Customer> context)
    {
        customer.Blocked = !customer.Blocked;
        context.Message(customer.Blocked ? T("{0} is now blocked.", customer.Name) : T("{0} is no longer blocked.", customer.Name));
    }

    [PageAction("Contacted today", Icon = "phone", Promoted = true, Tooltip = "Sets the last contact to now")]
    public void ContactedToday(Customer customer) => customer.LastContactAt = DateTimeOffset.UtcNow;

    /// <summary>Booleano de la página: vale falso, así que la primera acción de abajo no se muestra y la segunda sale deshabilitada.</summary>
    public bool Off() => false;

    [PageAction("Hidden by a boolean", Icon = "eye-off", Promoted = true, Visible = nameof(Off))]
    public void HiddenByBoolean(ActionContext<Customer> context) { }

    [PageAction("Disabled by a boolean", Icon = "lock", Promoted = true, Enabled = nameof(Off))]
    public void DisabledByBoolean(ActionContext<Customer> context) { }

    [PageAction("All customers", Icon = "rows-3", Area = ActionArea.Navigation)]
    public void OpenList(ActionContext<Customer> context) => context.Open<CustomerList>();

    /// <summary>La misma ficha con los grupos en pestañas, apilada encima de esta.</summary>
    [PageAction("Customer (tabs)", Icon = "panels-top-left", Area = ActionArea.Navigation)]
    public void OpenTabs(Customer customer, ActionContext<Customer> context) => context.Open<CustomerTabsCard>(customer);
}

/// <summary>La ficha del cliente con <see cref="CardLayout.Tabs"/>: una pestaña por grupo. Sin categoría: se abre desde la ficha.</summary>
[Page, Caption("Customer (tabs)")]
public class CustomerTabsCard : CardPage<Customer>
{
    protected override void Build(CardBuilder<Customer> card)
    {
        card.Layout(CardLayout.Tabs);
        card.Group("General", g =>
        {
            g.Field(c => c.No);
            g.Field(c => c.Name);
            g.Field(c => c.Status);
            g.Field(c => c.Kind);
            g.Field(c => c.Email).Control(FieldControl.Email);
        });
        card.Group("Commercial", g =>
        {
            g.Field(c => c.Channels);
            g.Field(c => c.Rating).Control(FieldControl.Rating);
            g.Field(c => c.DiscountPct).Control(FieldControl.Stepper).Range(0, 50, 0.5);
            g.Field(c => c.Satisfaction).Control(FieldControl.Progress);
        });
        card.Group("Notes", g =>
        {
            g.Columns(1);
            g.Field(c => c.Notes).Control(FieldControl.Markdown).Help("Markdown here, rich text on the main card: the same column, two editors.");
        });
    }
}
