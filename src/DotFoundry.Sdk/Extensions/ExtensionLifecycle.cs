using DotFoundry.Tables;

namespace DotFoundry.Extensions;

/// <summary>
/// La instalación y la actualización de una extensión en una sola clase: una extensión declara como mucho
/// una, heredando de aquí. El framework la ejecuta al instalar la extensión por primera vez (<see cref="OnInstallAsync"/>
/// y, por cada empresa del entorno, <see cref="OnInstallPerCompanyAsync"/>), al crear una empresa nueva
/// (<see cref="OnInstallPerCompanyAsync"/> de todas las extensiones instaladas) y al instalar una versión más alta
/// (<see cref="OnUpgradeAsync"/> y <see cref="OnUpgradePerCompanyAsync"/>). Cada método corre en su propia transacción; si
/// lanza, la instalación o actualización falla y queda registrada. La clase se crea por inyección de dependencias.
/// </summary>
public abstract class ExtensionLifecycle
{
    /// <summary>Una vez por entorno, al instalar por primera vez: datos comunes a todas las empresas.</summary>
    public virtual Task OnInstallAsync(LifecycleContext context) => Task.CompletedTask;

    /// <summary>Una vez por empresa, al instalar por primera vez y al crear una empresa: datos iniciales, tablas de configuración.</summary>
    public virtual Task OnInstallPerCompanyAsync(LifecycleContext context) => Task.CompletedTask;

    /// <summary>Una vez por entorno, al pasar de una versión a otra más alta: mover datos de campos <see cref="ObsoletedAttribute"/>.</summary>
    public virtual Task OnUpgradeAsync(UpgradeContext context) => Task.CompletedTask;

    /// <summary>Una vez por empresa, al pasar de una versión a otra más alta.</summary>
    public virtual Task OnUpgradePerCompanyAsync(UpgradeContext context) => Task.CompletedTask;
}

/// <summary>Lo que recibe un paso de instalación: los datos del entorno (filtrados por la empresa, si la hay) y la versión que se instala.</summary>
public class LifecycleContext
{
    public LifecycleContext(IDataContext data, string? company, Version version, CancellationToken cancellationToken)
    {
        Data = data;
        Company = company;
        Version = version;
        CancellationToken = cancellationToken;
    }

    /// <summary>Consultas y cambios en la transacción del paso; se guardan al terminar el método.</summary>
    public IDataContext Data { get; }

    /// <summary>La empresa del paso, o null en los pasos por entorno.</summary>
    public string? Company { get; }

    /// <summary>La versión de la extensión que se instala.</summary>
    public Version Version { get; }

    public CancellationToken CancellationToken { get; }
}

/// <summary>Lo que recibe un paso de actualización: además, la versión anterior y las etiquetas de upgrade.</summary>
public sealed class UpgradeContext : LifecycleContext
{
    private readonly IUpgradeTags _tags;

    public UpgradeContext(IDataContext data, string? company, Version version, Version fromVersion, IUpgradeTags tags, CancellationToken cancellationToken)
        : base(data, company, version, cancellationToken)
    {
        FromVersion = fromVersion;
        _tags = tags;
    }

    /// <summary>La versión que estaba instalada.</summary>
    public Version FromVersion { get; }

    /// <summary>
    /// Si ya se ejecutó el paso con esa etiqueta (en esta empresa, o en el entorno si el paso es por entorno): un
    /// paso idempotente comprueba la etiqueta, hace su trabajo y la marca.
    /// </summary>
    public Task<bool> HasTagAsync(string tag) => _tags.HasAsync(tag, Company, CancellationToken);

    /// <summary>Marca la etiqueta como ejecutada; se guarda con la misma transacción del paso.</summary>
    public Task SetTagAsync(string tag) => _tags.SetAsync(tag, Company, CancellationToken);
}

/// <summary>Las etiquetas de upgrade de una extensión; lo implementa la plataforma.</summary>
public interface IUpgradeTags
{
    Task<bool> HasAsync(string tag, string? company, CancellationToken cancellationToken = default);
    Task SetAsync(string tag, string? company, CancellationToken cancellationToken = default);
}
