using System.Globalization;

namespace DotFoundry.Cli;

/// <summary>
/// Console texts. As in the platform, the English text is the key; with a Spanish UI culture (<c>LANG=es_ES.UTF-8</c>,
/// or Windows in Spanish) the translation is shown. Texts not listed here stay in English.
/// </summary>
public static class Texts
{
    private static readonly Dictionary<string, string> Spanish = new(StringComparer.Ordinal)
    {
        ["New DotFoundry extension. Press Enter to accept the value in brackets."] = "Extensión nueva de DotFoundry. Pulsa Enter para aceptar el valor entre corchetes.",
        ["Project name (namespace)"] = "Nombre del proyecto (espacio de nombres)",
        ["Display name"] = "Nombre visible",
        ["Extension id (package id)"] = "Id de la extensión (id del paquete)",
        ["Extension id"] = "Id",
        ["Publisher"] = "Editor",
        ["Version"] = "Versión",
        ["Description"] = "Descripción",
        ["A DotFoundry extension."] = "Extensión de DotFoundry.",
        ["Add the sample tables and pages (items and categories)?"] = "¿Añadir las tablas y páginas de ejemplo (productos y categorías)?",
        ["Add the test project (DotFoundry.Testing)?"] = "¿Añadir el proyecto de pruebas (DotFoundry.Testing)?",
        ["Folder"] = "Carpeta",
        ["DotFoundry package source (folder or URL, empty for nuget.org)"] = "Origen de los paquetes de DotFoundry (carpeta o URL, vacío para nuget.org)",
        ["Summary"] = "Resumen",
        ["Project"] = "Proyecto",
        ["Sample content"] = "Ejemplo",
        ["Test project"] = "Pruebas",
        ["Package source"] = "Origen",
        ["yes"] = "sí",
        ["no"] = "no",
        ["y"] = "s",
        ["n"] = "n",
        ["Answer {0} or {1}."] = "Responde {0} o {1}.",
        ["Create the extension?"] = "¿Crear la extensión?",
        ["Cancelled: nothing was created."] = "Cancelado: no se ha creado nada.",
        ["A value is required."] = "Hace falta un valor.",
        ["The assembly {0} does not exist: build the extension first."] = "El ensamblado {0} no existe: compila antes la extensión.",
        ["{0} is not a .NET assembly: {1}"] = "{0} no es un ensamblado de .NET: {1}",
        ["{0} has no [Extension] attribute: it is not a DotFoundry extension."] = "{0} no tiene el atributo [Extension]: no es una extensión de DotFoundry.",
        ["{0}: the model compiles without errors ({1} tables, {2} pages)."] = "{0}: el modelo compila sin errores ({1} tablas, {2} páginas).",
        ["{0}: {1} model error(s)."] = "{0}: {1} error(es) de modelo.",
        ["Checking {0}…"] = "Comprobando {0}…",
        ["The build failed: fix the errors above and run the check again."] = "La compilación ha fallado: corrige los errores de arriba y vuelve a lanzar la comprobación.",
        ["{0} is neither a folder, a .csproj nor a .dll."] = "{0} no es una carpeta, un .csproj ni un .dll.",
        ["{0} does not exist."] = "{0} no existe.",
        ["There is no extension project in {0}: pass the folder or .csproj of the extension."] = "No hay ningún proyecto de extensión en {0}: indica la carpeta o el .csproj de la extensión.",
        ["{0} has more than one extension project ({1}): pass the one to check."] = "{0} tiene más de un proyecto de extensión ({1}): indica cuál comprobar.",
        ["Could not find the assembly that {0} builds (a project with a single target framework is expected)."] = "No se ha encontrado el ensamblado que genera {0} (se espera un proyecto con un único framework de destino).",
        ["The extension needs a name: dotnet dotfoundry new Contoso.Sales."] = "La extensión necesita un nombre: dotnet dotfoundry new Contoso.Sales.",
        ["'{0}' is not a valid project name: use letters, digits and dots, like Contoso.Sales."] = "«{0}» no es un nombre de proyecto válido: usa letras, dígitos y puntos, como Contoso.Sales.",
        ["'{0}' is not a valid extension id: lowercase letters and digits separated by '.', '-' or '_', at most {1} characters, like contoso.sales."] = "«{0}» no es un id de extensión válido: letras minúsculas y dígitos separados por «.», «-» o «_», como mucho {1} caracteres, como contoso.sales.",
        ["The extension id '{0}' is reserved for the platform."] = "El id de extensión «{0}» está reservado a la plataforma.",
        ["'{0}' is not a valid version: use major.minor.patch, like 1.0.0."] = "«{0}» no es una versión válida: usa mayor.menor.revisión, como 1.0.0.",
        ["The package source '{0}' is not an http(s) address or an existing folder."] = "El origen de paquetes «{0}» no es una dirección http(s) ni una carpeta que exista.",
        ["The folder '{0}' already exists and is not empty."] = "La carpeta «{0}» ya existe y no está vacía.",
        ["The option {0} needs a value."] = "La opción {0} necesita un valor.",
        ["The option {0} takes true or false, not '{1}'."] = "La opción {0} admite true o false, no «{1}».",
        ["Unknown option '{0}'."] = "Opción desconocida: «{0}».",
        ["Unknown command '{0}'."] = "Orden desconocida: «{0}».",
        ["The extension template is not next to the tool ({0})."] = "La plantilla de extensión no está junto a la herramienta ({0}).",
        ["dotnet new failed (exit code {0}):"] = "dotnet new ha fallado (código {0}):",
        ["Could not run dotnet: {0}"] = "No se ha podido ejecutar dotnet: {0}",
        ["Creating {0}…"] = "Creando {0}…",
        ["Created {0} in {1}."] = "Creada {0} en {1}.",
        ["Next steps:"] = "Siguientes pasos:",
        ["build the extension (also leaves the .nupkg in bin/Debug)"] = "compila la extensión (también deja el .nupkg en bin/Debug)",
        ["run the tests (with DOTFOUNDRY_TEST_PG, also the database ones)"] = "ejecuta las pruebas (con DOTFOUNDRY_TEST_PG, también las de base de datos)",
        ["the package to upload in Extensions"] = "el paquete que se sube en Extensions",
        ["(platform staff must consent to this library when installing the package)"] = "(el personal de la plataforma debe dar su consentimiento a esta biblioteca al instalar el paquete)",
        ["{0}: uses only the APIs an extension may use."] = "{0}: solo usa las API que puede usar una extensión.",
        ["The environment address is missing: dotnet dotfoundry symbols https://<instance>/<organization>/<environment>."] = "Falta la dirección del entorno: dotnet dotfoundry symbols https://<instancia>/<organización>/<entorno>.",
        ["'{0}' is not an environment address: use https://<instance>/<organization>/<environment>."] = "«{0}» no es la dirección de un entorno: usa https://<instancia>/<organización>/<entorno>.",
        ["Set the API client: --client-id (or {0}) and the secret in {1}."] = "Indica el cliente de API: --client-id (o {0}) y el secreto en {1}.",
        ["The folder '{0}' does not exist."] = "La carpeta «{0}» no existe.",
        ["Environment {0}: DotFoundry {1}."] = "Entorno {0}: DotFoundry {1}.",
        ["symbols"] = "símbolos",
        ["no symbols"] = "sin símbolos",
        ["code hidden"] = "código oculto",
        ["Added the source {0} to {1}."] = "Añadido el origen {0} a {1}.",
        ["warning: {0} references DotFoundry.Sdk {1}, the environment runs {2}."] = "aviso: {0} usa DotFoundry.Sdk {1} y el entorno ejecuta {2}.",
        ["Next: set {0} and run dotnet restore."] = "Siguiente paso: define {0} y ejecuta dotnet restore.",
        ["Could not reach {0}: {1}"] = "No se ha podido conectar con {0}: {1}",
        ["The instance rejected the client id or secret."] = "La instancia ha rechazado el id o el secreto del cliente.",
        ["The symbol feed answered {0}: {1}"] = "El feed de símbolos ha respondido {0}: {1}",
        ["The symbol feed answered something that is not its manifest."] = "El feed de símbolos ha respondido algo que no es su manifiesto.",
        ["Say which .dfsnap file to read: dotnet dotfoundry debug <file.dfsnap>."] = "Indica qué archivo .dfsnap leer: dotnet dotfoundry debug <archivo.dfsnap>.",
        ["Say which .dfsnap file to replay (\"snapshot\" in launch.json)."] = "Indica qué archivo .dfsnap reproducir (\"snapshot\" en launch.json).",
        ["The file '{0}' does not exist."] = "El archivo '{0}' no existe.",
        ["This is not a snapshot this version can read."] = "Esta versión no sabe leer esta instantánea.",
        ["The snapshot cannot be read: {0}"] = "No se puede leer la instantánea: {0}",
        ["The snapshot has no {0}."] = "La instantánea no tiene {0}.",
        ["Environment {0}, DotFoundry {1}."] = "Entorno {0}, DotFoundry {1}.",
        ["Session {0} by {1}: {2}."] = "Sesión {0} de {1}: {2}.",
        ["{0} execution(s), {1} event(s)."] = "{0} ejecución(es), {1} evento(s).",
        ["The recording was truncated: it reached its limit of events before the session closed."] = "La grabación se ha cortado: llegó a su límite de eventos antes de cerrarse la sesión.",
        ["The recording failed: {0}"] = "La grabación ha fallado: {0}",
        ["{0} line(s) in {1} method(s)."] = "{0} línea(s) en {1} método(s).",
        ["(did not finish while the session was open)"] = "(no terminó mientras la sesión estaba abierta)",
        ["Replaying {0}: {1} execution(s), {2} event(s) from {3}."] = "Reproduciendo {0}: {1} ejecución(es), {2} evento(s) de {3}.",
        ["Only recorded variables can be read."] = "Solo se pueden leer las variables grabadas.",
        ["Exceptions in extension code"] = "Excepciones en el código de la extensión",
        ["Give the instance address, the environment (tenant/environment) and the session id to attach (\"address\", \"environment\" and \"session\" in launch.json)."] = "Indica la dirección de la instancia, el entorno (inquilino/entorno) y el id de la sesión para adjuntarte (\"address\", \"environment\" y \"session\" en launch.json).",
        ["Give the debug session token (\"token\" in launch.json or the {0} environment variable)."] = "Indica el token de la sesión de depuración (\"token\" en launch.json o la variable de entorno {0}).",
        ["Attached to the live debug session {0} in {1}."] = "Adjuntado a la sesión de depuración en vivo {0} en {1}.",
        ["Waiting for the session"] = "Esperando a la sesión",
        ["A live session cannot go back; replay its snapshot for that."] = "Una sesión en vivo no puede retroceder; para eso reproduce su instantánea.",
        ["The connection to the environment was lost: {0}"] = "Se perdió la conexión con el entorno: {0}",
        ["Execution {0} went on by itself: it was stopped for too long."] = "La ejecución {0} continuó sola: llevaba demasiado tiempo detenida.",
        ["The debug session was closed."] = "La sesión de depuración se cerró.",
        ["Could not connect to {0}: {1}"] = "No se pudo conectar a {0}: {1}",
        ["The environment refused the debugger ({0}): check the session id, its token and that it is a live sandbox session."] = "El entorno rechazó el depurador ({0}): comprueba el id de la sesión, su token y que sea una sesión en vivo de un sandbox.",
    };

    private static bool IsSpanish => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es";

    /// <summary>The translated text, with <c>{0}</c>… replaced by the arguments.</summary>
    public static string T(string text, params object?[] args)
    {
        var translated = IsSpanish && Spanish.TryGetValue(text, out var es) ? es : text;
        return args.Length == 0 ? translated : string.Format(CultureInfo.CurrentCulture, translated, args);
    }

    /// <summary>The texts that have a translation (for tests).</summary>
    public static IReadOnlyCollection<string> Keys => Spanish.Keys;
}
