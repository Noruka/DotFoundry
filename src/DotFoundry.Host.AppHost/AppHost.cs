var builder = DistributedApplication.CreateBuilder(args);

// PostgreSQL 18 (uuidv7 nativo) en contenedor, con los datos persistidos entre arranques.
var postgres = builder.AddPostgres("postgres")
    .WithImageTag("18")
    .WithDataVolume("dotfoundry-postgres-data")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithPgAdmin();

var database = postgres.AddDatabase("dotfoundry");

builder.AddProject<Projects.DotFoundry_Host_Web>("web")
    .WithReference(database)
    .WaitFor(database)
    .WithExternalHttpEndpoints();

builder.Build().Run();
