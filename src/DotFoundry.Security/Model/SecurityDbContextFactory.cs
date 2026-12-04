using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DotFoundry.Security.Model;

/// <summary>
/// Solo para <c>dotnet ef migrations add</c> (no se conecta a nada): la cadena es de relleno. Ver docs/seguridad.md.
/// </summary>
public sealed class SecurityDbContextFactory : IDesignTimeDbContextFactory<SecurityDbContext>
{
    public SecurityDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<SecurityDbContext>().UseNpgsql("Host=localhost;Database=dotfoundry").Options);
}
