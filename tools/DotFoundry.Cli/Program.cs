using DotFoundry.Cli;

// dotnet dotfoundry (25/11/2026): asistente del SDK. `dotnet dotfoundry new` pregunta los datos de una extensión nueva
// (nombre, nombre visible, id, editor, versión, descripción, ejemplo, pruebas, carpeta y origen de los paquetes) y la crea
// con la plantilla dotfoundry-extension. Con todo en la línea de órdenes y --yes no pregunta nada.
//
//   dotnet tool install -g DotFoundry.Cli --add-source ./nupkgs
//   dotnet dotfoundry new
//   dotnet dotfoundry new Contoso.Sales --publisher Contoso --version 1.0.0 --no-sample --yes
return await DotFoundryCli.RunAsync(args, Console.In, Console.Out, Console.Error, interactive: !Console.IsInputRedirected);
