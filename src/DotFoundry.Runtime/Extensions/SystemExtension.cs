using DotFoundry.Extensions;

// La propia plataforma es una extensión de sistema: sus tablas (paquetes instalados) viven en el esquema «dotfoundry» y pasan
// por el mismo compilador de metadatos y el mismo sincronizador que las de cualquier extensión.
[assembly: Extension(DotFoundry.Runtime.Extensions.SystemExtension.Id, Name = "DotFoundry System", Schema = "dotfoundry")]

namespace DotFoundry.Runtime.Extensions;

public static class SystemExtension
{
    public const string Id = "dotfoundry.platform";
}
