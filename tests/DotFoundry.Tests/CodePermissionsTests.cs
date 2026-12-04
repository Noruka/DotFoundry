using System.Reflection;
using Acme.Customers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Metadata;
using DotFoundry.Runtime;
using DotFoundry.Runtime.Actions;
using DotFoundry.Security;
using DotFoundry.Security.Model;
using DotFoundry.Security.Services;
using DotFoundry.Tables;
using DotFoundry.Tests.Support;

namespace DotFoundry.Tests;

/// <summary>
/// Permisos en el código de las extensiones (03/12/2026, punto 1.1 del repaso): lo que hace el código corre con los permisos de
/// quien actúa más los indirectos que declara con <see cref="IndirectPermissionAttribute"/> y que le dan sus conjuntos.
/// </summary>
public class CodePermissionsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly Assembly Package = DynamicAssembly.Compile("t.codeperm", """
        [Table("invoice")] public class Invoice : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; [Field("posted")] public bool Posted { get; set; } }
        [Table("ledger")] public class Ledger : TableEntity { [Key, Field("entry_no")] public int EntryNo { get; set; } [Field("invoice_no")] public string InvoiceNo { get; set; } = ""; }
        public class Poster
        {
            [DotFoundry.Security.IndirectPermission(typeof(Ledger), DotFoundry.Security.TablePermission.Insert | DotFoundry.Security.TablePermission.Read)]
            public void Post() { }
            public void Plain() { }
        }
        """, "CodePerm.Pkg");

    private static readonly MetadataModel Model = MetadataCompiler.Compile(Package);
    private static readonly Type Invoice = Package.GetType("Invoice")!;
    private static readonly Type Ledger = Package.GetType("Ledger")!;
    private static readonly MethodInfo Post = Package.GetType("Poster")!.GetMethod("Post")!;
    private static readonly MethodInfo Plain = Package.GetType("Poster")!.GetMethod("Plain")!;

    public async ValueTask InitializeAsync()
    {
        if (!pg.IsAvailable) return;
        await using var context = pg.CreateContext(Model);
        await pg.Synchronizer(context).SynchronizeAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Permisos de prueba por tabla: directos e indirectos.</summary>
    private sealed class Fake(Dictionary<Type, TablePermission> direct, Dictionary<Type, TablePermission>? indirect = null, bool super = false) : IPermissions
    {
        public bool Can(Type entityType, TablePermission permission) => super || (direct.GetValueOrDefault(entityType) & permission) == permission;
        public TablePermission Indirect(Type entityType) => indirect?.GetValueOrDefault(entityType) ?? TablePermission.None;
        public bool CanRun(Type pageType) => true;
        public bool IsSuper => super;
        public void Require(Type entityType, TablePermission permission) { if (!Can(entityType, permission)) throw new PermissionDeniedException("denied"); }
        public void RequireRun(Type pageType) { }
    }

    private static TableEntity New(Type type, Action<dynamic> set)
    {
        var row = (TableEntity)Activator.CreateInstance(type)!;
        set(row);
        return row;
    }

    [Fact]
    public void A_read_needs_the_permission_inside_code()
    {
        if (!pg.IsAvailable) return;
        using var db = pg.CreateContext(Model);
        var reader = new Fake(new() { [Invoice] = TablePermission.Read });
        using (CodeFrame.Enter(db, reader, Plain))
        {
            Assert.Throws<PermissionDeniedException>(() => Query(db, Ledger));
            Query(db, Invoice);
        }
        // Fuera de código de extensión (la plataforma ya comprobó con TableService) no se comprueba.
        Query(db, Ledger);
    }

    [Fact]
    public void Indirect_permissions_need_both_the_declaration_and_the_permission_set()
    {
        if (!pg.IsAvailable) return;
        using var db = pg.CreateContext(Model);
        var poster = new Fake(new() { [Invoice] = TablePermission.Read | TablePermission.Modify }, new() { [Ledger] = TablePermission.Read | TablePermission.Insert });
        // Con la declaración: lee e inserta en el libro.
        using (var frame = CodeFrame.Enter(db, poster, Post)!)
        {
            Query(db, Ledger);
            db.Data.Add(New(Ledger, r => { r.EntryNo = 1; r.InvoiceNo = "I1"; }));
            frame.Check();
            Assert.Equal(TablePermission.Read | TablePermission.Insert, ((IPermissions)poster).Effective(Ledger));
        }
        Assert.Equal(TablePermission.None, ((IPermissions)poster).Effective(Ledger));
        db.ChangeTracker.Clear();
        // Sin la declaración, el permiso indirecto solo no sirve.
        using (var frame = CodeFrame.Enter(db, poster, Plain)!)
        {
            Assert.Throws<PermissionDeniedException>(() => Query(db, Ledger));
            db.Data.Add(New(Ledger, r => { r.EntryNo = 2; r.InvoiceNo = "I1"; }));
            Assert.Throws<PermissionDeniedException>(frame.Check);
        }
        db.ChangeTracker.Clear();
        // Con la declaración pero sin el permiso indirecto en el conjunto, tampoco.
        var clerk = new Fake(new() { [Invoice] = TablePermission.All });
        using (var frame = CodeFrame.Enter(db, clerk, Post)!)
        {
            db.Data.Add(New(Ledger, r => { r.EntryNo = 3; r.InvoiceNo = "I1"; }));
            Assert.Throws<PermissionDeniedException>(frame.Check);
        }
    }

    [Fact]
    public void A_nested_frame_does_not_inherit_the_outer_declarations_and_pending_changes_are_judged_by_their_frame()
    {
        if (!pg.IsAvailable) return;
        using var db = pg.CreateContext(Model);
        var poster = new Fake(new() { [Invoice] = TablePermission.All }, new() { [Ledger] = TablePermission.All });
        // Lo pendiente antes del primer marco es de la plataforma: se da por bueno.
        db.Data.Add(New(Ledger, r => { r.EntryNo = 10; r.InvoiceNo = "P"; }));
        using (var outer = CodeFrame.Enter(db, poster, Post)!)
        {
            db.Data.Add(New(Ledger, r => { r.EntryNo = 11; r.InvoiceNo = "P"; }));
            // Al abrir uno anidado, lo del de fuera se juzga con el de fuera (que lo declara).
            using (var inner = CodeFrame.Enter(db, poster, Plain)!)
            {
                Assert.Throws<PermissionDeniedException>(() => Query(db, Ledger));
                db.Data.Add(New(Ledger, r => { r.EntryNo = 12; r.InvoiceNo = "P"; }));
                Assert.Throws<PermissionDeniedException>(inner.Check);
            }
        }
    }

    [Fact]
    public void Super_and_code_without_security_are_not_checked()
    {
        if (!pg.IsAvailable) return;
        using var db = pg.CreateContext(Model);
        Assert.Null(CodeFrame.Enter(db, null, Plain));
        using var frame = CodeFrame.Enter(db, new Fake([], super: true), Plain)!;
        Query(db, Ledger);
        db.Data.Add(New(Ledger, r => { r.EntryNo = 20; r.InvoiceNo = "S"; }));
        frame.Check();
    }

    [Fact]
    public async Task A_page_action_writes_with_the_permissions_of_the_user()
    {
        if (!pg.IsAvailable) return;
        var model = MetadataCompiler.Compile(typeof(Customer).Assembly);
        await using (var context = pg.CreateContext(model))
            await pg.Synchronizer(context).SynchronizeAsync();
        var factory = new Factory(pg, model);
        var tables = new TableService(factory, TimeProvider.System);
        var saved = await tables.SaveAsync(model.Table(typeof(Customer)), new Customer { No = "CP-" + Guid.NewGuid().ToString("N")[..8], Name = "Code permissions" }, null);
        var list = model.FindPage(typeof(CustomerList).FullName!)!;
        // Quien puede leer clientes pero no modificarlos: la acción lo intenta y la escritura se rechaza.
        var reader = new ServiceCollection().AddSingleton<IPermissions>(new Fake(new() { [typeof(Customer)] = TablePermission.Read })).BuildServiceProvider();
        var runner = new PageActionRunner(factory, new DevelopmentUser(), new AllowAllActions(), TimeProvider.System, reader);
        await Assert.ThrowsAsync<PermissionDeniedException>(() => runner.RunAsync(list, list.FindAction("Block")!, ActionTarget.Rows(model.Table(typeof(Customer)), [saved.Entity.SystemId])));
        var stored = await tables.FindAsync(model.Table(typeof(Customer)), saved.Entity.SystemId);
        Assert.False(((Customer)stored!.Entity).Blocked);
        // Con Modify, sí.
        var writer = new ServiceCollection().AddSingleton<IPermissions>(new Fake(new() { [typeof(Customer)] = TablePermission.Read | TablePermission.Modify })).BuildServiceProvider();
        await new PageActionRunner(factory, new DevelopmentUser(), new AllowAllActions(), TimeProvider.System, writer)
            .RunAsync(list, list.FindAction("Block")!, ActionTarget.Rows(model.Table(typeof(Customer)), [saved.Entity.SystemId]));
        Assert.True(((Customer)(await tables.FindAsync(model.Table(typeof(Customer)), saved.Entity.SystemId))!.Entity).Blocked);
    }

    [Fact]
    public void IndirectPermission_on_something_that_is_not_a_table_is_DF0124()
    {
        var assembly = DynamicAssembly.Compile("t.badindirect", """
            [Table("thing")] public class Thing : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            public class Code
            {
                [DotFoundry.Security.IndirectPermission(typeof(string), DotFoundry.Security.TablePermission.Read)] public void A() { }
                [DotFoundry.Security.IndirectPermission(typeof(Thing), DotFoundry.Security.TablePermission.None)] public void B() { }
            }
            """, "BadIndirect");
        var error = Assert.Throws<MetadataException>(() => MetadataCompiler.Compile(assembly));
        Assert.Equal(2, error.Errors.Count(e => e.Code == MetadataErrorCodes.InvalidIndirectPermission));
    }

    [Fact]
    public void Permission_sets_carry_indirect_entries_from_code_to_the_effective_permissions()
    {
        var assembly = DynamicAssembly.Compile("t.indirectset", """
            [Table("doc")] public class Doc : TableEntity { [Key, Field("no")] public string No { get; set; } = ""; }
            [Table("entry")] public class Entry : TableEntity { [Key, Field("no")] public int No { get; set; } }
            [DotFoundry.Security.PermissionSet("T-POSTING", "Posting")]
            public sealed class Posting : DotFoundry.Security.PermissionSetDefinition
            {
                protected override void Build(DotFoundry.Security.PermissionSetBuilder p) => p
                    .Table<Doc>(DotFoundry.Security.TablePermission.All)
                    .Indirect<Entry>(DotFoundry.Security.TablePermission.Read | DotFoundry.Security.TablePermission.Insert);
            }
            """, "IndirectSet");
        var model = MetadataCompiler.Compile(assembly);
        var set = Assert.Single(model.PermissionSets);
        var entries = PermissionSetSync.Entries(set).ToList();
        var entry = Assert.Single(entries, e => e.ObjectName.EndsWith(".entry", StringComparison.Ordinal));
        Assert.False(entry.Read);
        Assert.Equal(TablePermission.Read | TablePermission.Insert, entry.Indirect);
        var effective = EffectivePermissions.From(entries);
        Assert.False(effective.Can(entry.ObjectName, TablePermission.Read));
        Assert.Equal(TablePermission.Read | TablePermission.Insert, effective.Indirect(entry.ObjectName));
        // Lo directo cuenta también como indirecto.
        var doc = entries.Single(e => e.ObjectName.EndsWith(".doc", StringComparison.Ordinal)).ObjectName;
        Assert.Equal(TablePermission.All, effective.Indirect(doc));
    }

    /// <summary>La lectura se comprueba al pedir la consulta.</summary>
    private static void Query(PlatformDbContext db, Type table)
    {
        try { typeof(DataContext).GetMethod(nameof(DataContext.Query), Type.EmptyTypes)!.MakeGenericMethod(table).Invoke(db.Data, null); }
        catch (TargetInvocationException e) when (e.InnerException is not null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException); }
    }

    private sealed class Factory(PostgresFixture pg, MetadataModel model) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => pg.CreateContext(model);
    }
}
