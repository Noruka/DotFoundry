using DotFoundry.Extensions;

// El plano de control es una extensión de sistema aparte: sus tablas pasan por el mismo compilador de metadatos y el mismo
// sincronizador que las demás, pero solo se cargan en la base de datos de control, nunca en la de un entorno de cliente.
[assembly: Extension(DotFoundry.ControlPlane.ControlPlaneExtension.Id, Name = "DotFoundry Control Plane", Schema = "dotfoundry_control")]

namespace DotFoundry.ControlPlane;

public static class ControlPlaneExtension
{
    public const string Id = "dotfoundry.control";
}
