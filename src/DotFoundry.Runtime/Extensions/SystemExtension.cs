using DotFoundry.Extensions;

// The platform itself is a system extension: its tables (installed packages) live in the "dotfoundry" schema and go
// through the same metadata compiler and schema synchronizer as any extension's.
[assembly: Extension(DotFoundry.Runtime.Extensions.SystemExtension.Id, Name = "DotFoundry System", Schema = "dotfoundry")]
// The metadata tables are declared in the SDK, so extension code can query them, and compiled here.
[assembly: DotFoundry.Metadata.IncludeSdkTables]

namespace DotFoundry.Runtime.Extensions;

public static class SystemExtension
{
    public const string Id = "dotfoundry.platform";
}
