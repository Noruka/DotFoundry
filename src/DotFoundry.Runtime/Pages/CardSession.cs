using Microsoft.EntityFrameworkCore;
using DotFoundry.Data.Querying;
using DotFoundry.Metadata;
using DotFoundry.Pages;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Pages;

/// <summary>
/// Una ficha abierta, sin interfaz: la fila, su versión, lo que falta por escribir y los errores, con el guardado
/// automático (Shiruka, 10/10/2026 y 17/10/2026). Un campo aceptado queda en el registro (<see cref="Dirty"/>) y
/// se escribe al salir, antes de una acción, al recargar o cuando una subpágina lo necesita; una fila nueva se inserta en
/// cuanto su clave está completa, salvo con <c>[Page(DelayedInsert = true)]</c>. Las reglas Visible y Editable miran la
/// fila guardada, como el servidor. La usan la ficha de la interfaz (<c>CardView</c>) y el <c>TestPage</c> del kit de
/// pruebas, para que las dos se comporten igual.
/// </summary>
public sealed class CardSession(PageMetadata page, TableService tables, PageRecordsRunner records, PageTriggerRunner? triggers = null)
{
    private readonly Dictionary<string, string> _errors = [];
    private Task? _saving;

    public PageMetadata Page { get; } = page;

    /// <summary>La fila que se edita (null hasta cargarla).</summary>
    public TableEntity? Entity { get; private set; }

    /// <summary>La versión (<c>xmin</c>) leída; null mientras la fila no se ha insertado.</summary>
    public uint? Version { get; private set; }

    /// <summary>La fila tal como está guardada: las reglas Editable y Visible de la página la miran a ella.</summary>
    public TableEntity? Stored { get; private set; }

    public bool IsNew => Version is null;
    public bool NotFound { get; set; }

    /// <summary>Hay cambios aceptados que aún no se han escrito en la base.</summary>
    public bool Dirty { get; private set; }

    /// <summary>Se ha escrito al menos una vez desde que se abrió.</summary>
    public bool SavedOnce { get; private set; }

    public bool Busy { get; private set; }

    /// <summary>El último guardado chocó con un cambio de otra persona: hay que recargar.</summary>
    public bool Conflict { get; private set; }

    /// <summary>El error de la ficha (no se pudo guardar, borrar o calcular las variables).</summary>
    public string? Error { get; set; }

    /// <summary>Errores por campo (clave del campo → mensaje): los valores que su validación no aceptó.</summary>
    public IReadOnlyDictionary<string, string> FieldErrors => _errors;

    public bool CanSave => tables.Can(Page.Table, IsNew ? TablePermission.Insert : TablePermission.Modify);

    // La fila de una tabla de configuración no se borra (Shiruka, 15/10/2026: páginas Setup sin New ni Delete).
    public bool CanDelete => !Page.Table.IsSetup && tables.Can(Page.Table, TablePermission.Delete);

    /// <summary>La clave está completa (el autoincremental no cuenta: lo numera PostgreSQL).</summary>
    public bool KeyComplete => Entity is not null && Page.Table.IsKeyComplete(Entity);

    /// <summary>Los campos de la clave que faltan por rellenar, para los avisos.</summary>
    public string MissingKey() => string.Join(", ", Page.Table.KeyToFill.Where(k => k.GetValue(Entity!) is null or "").Select(k => k.Caption));

    /// <summary>La ficha entera es de solo lectura para esta fila (el Editable de la página).</summary>
    public bool LockedByPage => !IsNew && Stored is not null && Page.Layout.EditableWhen is { } editable && !editable(Stored);

    /// <summary>Si el campo se muestra para la fila (su Visible).</summary>
    public bool Shown(PageFieldLayout item) => Entity is null || item.VisibleWhen is null || item.VisibleWhen(Entity);

    /// <summary>Los grupos que se muestran para la fila (Visible del grupo), con su posición original.</summary>
    public IEnumerable<(PageGroupLayout Group, int Index)> VisibleGroups()
        => Page.Layout.Groups.Select((g, i) => (g, i)).Where(g => Entity is null || g.g.VisibleWhen is null || g.g.VisibleWhen(Entity));

    /// <summary>Las reglas Editable de la página y del campo sobre la fila guardada (una fila nueva siempre se edita).</summary>
    public bool Editable(PageFieldLayout item)
        => IsNew || Stored is null || ((Page.Layout.EditableWhen?.Invoke(Stored) ?? true) && (item.EditableWhen?.Invoke(Stored) ?? true));

    /// <summary>Si quien usa la ficha puede escribir en el campo: lo que la ficha pinta como editor y no de solo lectura.</summary>
    public bool CanEdit(PageFieldLayout item)
    {
        var field = Page.Field(item.Property);
        return !(item.ReadOnly || field.IsVariable || field.AutoIncrement || field.IsCalculated || (field.IsKey && !IsNew && !CanRename) || !Editable(item));
    }

    /// <summary>
    /// Si se puede cambiar la clave de la fila guardada (renombrar, 03/12/2026): la tabla lo permite y quien usa la ficha puede
    /// modificarla. La clave se edita como cualquier campo y el cambio se escribe con <see cref="RenameAsync"/>.
    /// </summary>
    public bool CanRename => !IsNew && Page.Table.AllowRename && !Page.Table.IsVirtual && CanSave;

    /// <summary>Si la clave en pantalla ya no es la guardada: hay un renombrado pendiente de confirmar.</summary>
    public bool KeyChanged => !IsNew && Entity is not null && Stored is not null && Page.Table.BusinessKey.Any(k => !Equals(k.GetValue(Entity), k.GetValue(Stored)));

    /// <summary>Deshace el cambio de clave en pantalla (quien edita no quiso renombrar).</summary>
    public void CancelRename()
    {
        if (Entity is null || Stored is null) return;
        foreach (var key in Page.Table.BusinessKey) key.SetValue(Entity, key.GetValue(Stored));
        foreach (var key in Page.Table.BusinessKey) _errors.Remove(key.Key);
        Dirty = Page.Table.AllFields.Any(f => f.IsStored && !f.IsSystem && !Equals(f.GetValue(Entity), f.GetValue(Stored)));
    }

    /// <summary>
    /// Renombra la fila a la clave que tiene en pantalla: primero escribe con la clave guardada lo demás pendiente y después
    /// cambia la clave (<see cref="TableService.RenameAsync"/>), con la fila releída. False, con el error, si no se pudo: la
    /// clave vuelve a la guardada.
    /// </summary>
    public async Task<bool> RenameAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null || Stored is null || IsNew || !KeyChanged) return false;
        var keys = Page.Table.BusinessKey.ToList();
        var newKey = keys.Select(k => k.GetValue(Entity)).ToArray();
        Busy = true;
        Error = null;
        Conflict = false;
        try
        {
            foreach (var key in keys) key.SetValue(Entity, key.GetValue(Stored));
            if (Page.Table.AllFields.Any(f => f.IsStored && !f.IsSystem && !Equals(f.GetValue(Entity), f.GetValue(Stored))))
            {
                var saved = await tables.SaveAsync(Page, Entity, Version, cancellationToken);
                Version = saved.Version;
                Stored = Entity.Clone();
            }
            var renamed = await tables.RenameAsync(Page.Table, Entity.SystemId, Version!.Value, newKey, cancellationToken);
            Entity = renamed.Entity;
            Version = renamed.Version;
            Stored = Entity.Clone();
            Dirty = false;
            SavedOnce = true;
            foreach (var key in keys) _errors.Remove(key.Key);
            await ApplyRecordAsync(cancellationToken);
            return true;
        }
        catch (FieldValidationException ex)
        {
            _errors[Page.Table.FindField(ex.FieldName)?.Key ?? ex.FieldName] = ex.Message;
            Error = ex.Message;
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
        }
        catch (DbUpdateConcurrencyException)
        {
            Conflict = true;
            Error = T("Someone else changed this row after you opened it. Reload to see the current values; your changes will be lost.");
        }
        catch (DbUpdateException ex)
        {
            Error = ex.InnerException?.Message ?? ex.Message;
        }
        finally
        {
            Busy = false;
        }
        Dirty = Page.Table.AllFields.Any(f => f.IsStored && !f.IsSystem && !Equals(f.GetValue(Entity), f.GetValue(Stored)));
        return false;
    }

    /// <summary>Una fila nueva con los valores por defecto de C# y los filtros de igualdad con los que se abrió (el enlace de la subpágina).</summary>
    public void New(IReadOnlyList<ListFilter>? defaults = null)
    {
        Reset();
        Entity = EntityTools.New(Page.Table);
        // La SystemId se fija ya: es parte de la clave de montaje de las subpáginas, que no deben rehacerse al insertar.
        if (!Page.Table.IsVirtual)
            Entity.SystemId = Guid.CreateVersion7();
        PartLinks.ApplyDefaults(Entity, defaults);
        Version = null;
        Stored = null;
        SavedOnce = false;
        NotFound = false;
    }

    /// <summary>
    /// Una fila nueva (<see cref="New"/>) rellenada por <see cref="IOnNewRecord{TEntity}"/> de la página (03/12/2026), con
    /// el estado de la página. Si el trigger lanza, la fila queda con lo que tenía y el error en <see cref="Error"/>.
    /// </summary>
    public async Task NewAsync(IReadOnlyList<ListFilter>? defaults = null, CancellationToken cancellationToken = default)
    {
        New(defaults);
        if (triggers is null) return;
        try
        {
            await triggers.NewRecordAsync(Page, Entity!, null, cancellationToken);
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
        }
        Extensibility.ComputedFieldsRunner.ApplyValues(Page.Table, Entity!);
    }

    /// <summary>Lee la fila con su versión y calcula las variables de la página.</summary>
    public async Task LoadAsync(Guid systemId, CancellationToken cancellationToken = default)
    {
        Reset();
        var record = await tables.FindAsync(Page.Table, systemId, cancellationToken);
        NotFound = record is null;
        Entity = record?.Entity;
        Version = record?.Version;
        Stored = Entity?.Clone();
        if (record?.Warnings is { Count: > 0 } warnings) Error = string.Join(" ", warnings);
        await ApplyRecordAsync(cancellationToken);
    }

    /// <summary>Vuelve a leer la fila ya insertada (tras una acción o al recargar).</summary>
    public Task ReloadAsync(CancellationToken cancellationToken = default)
        => IsNew || Entity is null ? Task.CompletedTask : LoadAsync(Entity.SystemId, cancellationToken);

    private void Reset()
    {
        Error = null;
        Conflict = false;
        Dirty = false;
        _errors.Clear();
    }

    /// <summary>
    /// El resultado de validar un campo (null si se aceptó). Aceptado, el cambio queda pendiente y una fila nueva con la
    /// clave completa se inserta ya (salvo con DelayedInsert); si no, se calculan las variables con el registro en memoria.
    /// </summary>
    public async Task ValidatedAsync(FieldMetadata field, string? error, CancellationToken cancellationToken = default)
    {
        if (error is not null)
        {
            _errors[field.Key] = error;
            return;
        }
        _errors.Remove(field.Key);
        Dirty = true;
        if (!Conflict) Error = null;
        if (_errors.Count == 0 && IsNew && !Page.DelayedInsert && KeyComplete && CanSave)
            await AutosaveAsync(cancellationToken);
        else
            // Las variables de la página (IAfterGetRecord) siguen al registro en memoria tras validar un campo.
            await ApplyRecordAsync(cancellationToken);
    }

    /// <summary>Un guardado cada vez: si llega otro cambio mientras se guarda, se guarda otra vez al terminar.</summary>
    private async Task AutosaveAsync(CancellationToken cancellationToken)
    {
        if (_saving is { } saving)
        {
            await saving;
            if (!Dirty) return;
        }
        _saving = SaveAsync(cancellationToken);
        try { await _saving; }
        finally { _saving = null; }
    }

    /// <summary>
    /// Termina el guardado en curso y escribe lo pendiente; false si queda algo sin escribir. Una fila nueva solo se
    /// inserta con la clave completa.
    /// </summary>
    public async Task<bool> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_saving is { } saving)
            await saving;
        if (Dirty && Entity is not null && (!IsNew || KeyComplete) && CanSave)
            await SaveAsync(cancellationToken);
        return !Dirty;
    }

    /// <summary>
    /// Una subpágina necesita la cabecera escrita (añadir, editar o abrir una línea): se escribe lo pendiente y una
    /// cabecera nueva se inserta aunque no se haya tocado. False, con <see cref="Error"/>, si no se puede.
    /// </summary>
    public async Task<bool> EnsureSavedAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return false;
        if (IsNew && !KeyComplete)
        {
            Error = T("Fill in {0} before adding lines.", MissingKey());
            return false;
        }
        if (IsNew) Dirty = true;
        var saved = await FlushAsync(cancellationToken);
        return saved && !IsNew;
    }

    /// <summary>Antes de una acción sobre la fila se escribe lo pendiente; si no se puede, la acción no corre.</summary>
    public Task<bool> SaveBeforeActionAsync(CancellationToken cancellationToken = default)
        => IsNew ? Task.FromResult(true) : FlushAsync(cancellationToken);

    /// <summary>Escribe el registro (Insert o Modify). Los errores quedan en <see cref="Error"/> y <see cref="FieldErrors"/>; true si se escribió.</summary>
    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return false;
        // Con la clave cambiada, guardar es renombrar (la ficha lo confirma antes; el kit de pruebas, no).
        if (KeyChanged) return await RenameAsync(cancellationToken);
        Busy = true;
        Error = null;
        Conflict = false;
        try
        {
            Dirty = false;
            var saved = await tables.SaveAsync(Page, Entity, Version, cancellationToken);
            Version = saved.Version;
            SavedOnce = true;
            Stored = Entity.Clone();
            await ApplyRecordAsync(cancellationToken);
            return true;
        }
        catch (FieldValidationException ex)
        {
            // El error nombra la propiedad; los editores se identifican por la clave del campo (en una extensión de tabla, «Clase.Propiedad»).
            _errors[Page.Table.FindField(ex.FieldName)?.Key ?? Page.Table.AllFields.FirstOrDefault(f => f.Property.Name == ex.FieldName)?.Key ?? ex.FieldName] = ex.Message;
            Error = ex.Message;
            Dirty = true;
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
            Dirty = true;
        }
        catch (DbUpdateConcurrencyException)
        {
            Conflict = true;
            Dirty = true;
            Error = T("Someone else changed this row after you opened it. Reload to see the current values; your changes will be lost.");
        }
        catch (DbUpdateException ex)
        {
            Error = ex.InnerException?.Message ?? ex.Message;
            Dirty = true;
        }
        finally
        {
            Busy = false;
        }
        return false;
    }

    /// <summary>Borra la fila; false, con <see cref="Error"/>, si no se pudo.</summary>
    public async Task<bool> DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return false;
        Busy = true;
        try
        {
            await tables.DeleteAsync(Page.Table, [Entity.SystemId], cancellationToken);
            Dirty = false;
            return true;
        }
        catch (Exception ex) when (ex is PlatformException or DbUpdateException)
        {
            Error = ex is DbUpdateException { InnerException: { } inner } ? inner.Message : ex.Message;
            return false;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Calcula las variables de la página para la fila (IAfterGetRecord; en la ficha también tras cada guardado).</summary>
    public async Task ApplyRecordAsync(CancellationToken cancellationToken = default)
    {
        if (Entity is null) return;
        // Los computed Value siguen a lo que se escribe (03/12/2026); los que leen datos se recalculan al guardar.
        Extensibility.ComputedFieldsRunner.ApplyValues(Page.Table, Entity);
        // El estado de la página también en la fila guardada, que es la que miran las reglas Editable.
        records.StampState(Page, [Entity, Stored]);
        if (!Page.HandlesRecords) return;
        try
        {
            await records.ApplyAsync(Page, [Entity], cancellationToken);
        }
        catch (PlatformException ex)
        {
            Error = ex.Message;
        }
    }
}
