using DotFoundry.Extensions;

// The extension id is the NuGet package id (PackageId in the csproj); validation checks it.
// Dependencies: the extension that provides the Customer table (must be installed first).
[assembly: Extension("fabrikam.vehicles", Name = "Fabrikam Vehicles", Dependencies = ["acme.customers>=1.0"])]
