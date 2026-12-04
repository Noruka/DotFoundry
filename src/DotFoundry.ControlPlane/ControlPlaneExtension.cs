using DotFoundry.Extensions;

// The control plane is a separate system extension: its tables go through the same metadata compiler and schema
// synchronizer as any other, but they are only loaded into the control database, never into a customer environment.
[assembly: Extension(DotFoundry.ControlPlane.ControlPlaneExtension.Id, Name = "DotFoundry Control Plane", Schema = "dotfoundry_control")]

namespace DotFoundry.ControlPlane;

public static class ControlPlaneExtension
{
    public const string Id = "dotfoundry.control";
}
