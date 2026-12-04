using System.Reflection;

namespace DotFoundry.Runtime;

/// <summary>Cómo arranca la plataforma en este host.</summary>
public sealed class PlatformOptions
{
    /// <summary>
    /// Nombre de la cadena de conexión (la inyecta Aspire como <c>ConnectionStrings:dotfoundry</c>). Esa base de datos es el
    /// plano de control (clientes, entornos, Hangfire); las de los entornos se crean en el mismo servidor con ese usuario,
    /// que por tanto necesita el privilegio CREATEDB.
    /// </summary>
    public string ConnectionStringName { get; set; } = "dotfoundry";

    /// <summary>Nombre con el que las sesiones se refieren al plano de control (el centro de administración).</summary>
    public string ControlEnvironmentName { get; set; } = "admin";

    /// <summary>
    /// Zona horaria por defecto de la plataforma (<c>DotFoundry:TimeZone</c>, identificador IANA como <c>Europe/Madrid</c>), para lo
    /// que no tiene la de un usuario, un navegador ni un entorno. Null, UTC. Ver <see cref="UserTimeZone"/>.
    /// </summary>
    public string? TimeZone { get; set; }

    /// <summary>Prefijo de las bases de datos de los entornos: <c>{prefijo}{cliente}_{entorno}</c>.</summary>
    public string EnvironmentDatabasePrefix { get; set; } = "dotfoundry_env_";

    /// <summary>
    /// Si el plano de control está vacío al arrancar, se crean este cliente y este entorno de producción con su primera
    /// empresa, para que la plataforma sea usable sin pasar por el centro de administración.
    /// </summary>
    public string DefaultCustomerCode { get; set; } = "default";
    public string DefaultCustomerName { get; set; } = "Default customer";
    public string DefaultEnvironmentName { get; set; } = "production";
    public string DefaultCompanyName { get; set; } = "Main";

    /// <summary>
    /// Extensiones compiladas con el host. En el paso 3 se sustituyen por las que el tenant tiene instaladas en la base de
    /// datos; mientras, es la forma de probar una extensión.
    /// </summary>
    public List<Assembly> Extensions { get; } = [];

    /// <summary>
    /// Extensiones de sistema además de la propia plataforma (15/10/2026): se cargan, como ella, en todos los entornos y en
    /// el plano de control. La seguridad añade aquí la suya, con las páginas de usuarios, roles, permisos y clientes de la API.
    /// </summary>
    public List<Assembly> SystemExtensions { get; } = [];

    /// <summary>
    /// Registros que se añaden al contenedor de servicios de las extensiones de cada entorno después de los suyos
    /// (<c>IExtensionStartup</c>), así que los sustituyen. Lo usa el kit de pruebas (<c>ReplaceService</c>); el host no.
    /// </summary>
    public Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? ExtensionServiceOverrides { get; set; }

    /// <summary>
    /// Días que se guardan la base de un entorno borrado y las copias de producción hechas antes de actualizar una extensión
    /// (03/12/2026); después, el job diario <c>dotfoundry:environment-snapshots</c> las elimina. Ver <c>EnvironmentSnapshots</c>.
    /// </summary>
    public int SnapshotRetentionDays { get; set; } = 7;

    /// <summary>
    /// Cuánto espera como mucho una transacción a que otra suelte una fila bloqueada (03/12/2026, <c>DotFoundry:Data:LockTimeout</c>,
    /// 10 s): después, el usuario ve que otra sesión está cambiando ese registro y la transacción se revierte.
    /// </summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Conexiones como mucho por entorno cuando la cadena de conexión no fija <c>Maximum Pool Size</c> (03/12/2026). Con N
    /// entornos activos, N por este número (más las del plano de control y Hangfire) tiene que caber en el
    /// <c>max_connections</c> de PostgreSQL.
    /// </summary>
    public int EnvironmentMaxPoolSize { get; set; } = 20;

    /// <summary>
    /// Cuánto espera como mucho una pregunta al usuario (<c>Dialog.ConfirmAsync</c>, 03/12/2026, <c>DotFoundry:Dialogs:Timeout</c>,
    /// 10 min): sin respuesta, cuenta como cancelada y lo que la esperaba se revierte (<c>DF0206</c>).
    /// </summary>
    public TimeSpan DialogTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Copia de la base de un entorno de producción antes de actualizar una extensión. El kit de pruebas la quita.</summary>
    public bool BackupBeforeUpgrade { get; set; } = true;

    /// <summary>Sincronizar el esquema de PostgreSQL al arrancar.</summary>
    public bool SynchronizeSchemaOnStartup { get; set; } = true;

    /// <summary>Arrancar el servidor de Hangfire en este proceso (colas <c>default</c>, <c>validation</c> y <c>environments</c>).</summary>
    public bool RunJobServer { get; set; } = true;
}
