using DotFoundry.Cli;

// SDK wizard. `dotnet dotfoundry new` asks for the details of a new extension (name, display name, id, publisher,
// version, description, sample, tests, folder and package source) and creates it from the dotfoundry-extension template.
// With everything on the command line plus --yes it asks nothing.
//
//   dotnet tool install -g DotFoundry.Tool --add-source ./nupkgs
//   dotnet dotfoundry new
//   dotnet dotfoundry new Contoso.Sales --publisher Contoso --version 1.0.0 --no-sample --yes
return await DotFoundryCli.RunAsync(args, Console.In, Console.Out, Console.Error, interactive: !Console.IsInputRedirected);
