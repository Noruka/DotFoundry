using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DotFoundry.Security.Model;

/// <summary>
/// Only for <c>dotnet ef migrations add</c> (connects to nothing): the connection string is a placeholder.
/// See docs/seguridad.md.
/// </summary>
public sealed class SecurityDbContextFactory : IDesignTimeDbContextFactory<SecurityDbContext>
{
    public SecurityDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<SecurityDbContext>().UseNpgsql("Host=localhost;Database=dotfoundry").Options);
}
