using DotFoundry.Extensions;

// El id de la extensión es el id del paquete NuGet (PackageId en el csproj); la validación lo comprueba.
// Dependencies: la extensión de la que toma la tabla Customer (debe estar instalada antes).
[assembly: Extension("fabrikam.vehicles", Name = "Fabrikam Vehicles", Dependencies = ["acme.customers>=1.0"])]
