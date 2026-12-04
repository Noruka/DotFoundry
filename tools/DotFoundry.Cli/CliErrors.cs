namespace DotFoundry.Cli;

/// <summary>
/// Códigos de error del asistente (<c>DF0340</c>–<c>DF0349</c>). No los produce el compilador de metadatos: salen en la
/// consola como <c>error DF0340: …</c> y la orden termina con código 1 (2 si los argumentos están mal escritos).
/// </summary>
public static class CliErrors
{
    /// <summary>El nombre del proyecto no es un nombre de espacio de nombres de C# (<c>Contoso.Sales</c>).</summary>
    public const string InvalidName = "DF0340";

    /// <summary>El id de la extensión no vale como id de paquete y de esquema, o es de la plataforma (<c>dotfoundry.*</c>).</summary>
    public const string InvalidId = "DF0341";

    /// <summary>La versión no es <c>mayor.menor.revisión</c> (con un cuarto número opcional).</summary>
    public const string InvalidVersion = "DF0342";

    /// <summary>La carpeta de destino ya existe y no está vacía.</summary>
    public const string OutputNotEmpty = "DF0343";

    /// <summary>La plantilla no está junto a la herramienta o <c>dotnet new</c> falló.</summary>
    public const string TemplateFailed = "DF0344";

    /// <summary>El origen de paquetes no es una dirección http(s) ni una carpeta que exista.</summary>
    public const string InvalidSource = "DF0345";

    /// <summary>Sin preguntas (<c>--yes</c> o entrada redirigida) no se dio el nombre.</summary>
    public const string MissingName = "DF0346";

    /// <summary>Una opción desconocida, sin su valor o con un valor que no es <c>true</c>/<c>false</c>.</summary>
    public const string InvalidArguments = "DF0347";

    /// <summary><c>check</c>: el ensamblado no existe, no se puede cargar o no es una extensión.</summary>
    public const string CheckFailed = "DF0348";
}

/// <summary>Un error del asistente con su código <c>DF</c>.</summary>
public sealed class CliException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
