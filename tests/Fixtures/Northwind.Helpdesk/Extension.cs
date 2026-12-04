using DotFoundry.Extensions;

// Helpdesk sobre el CRM: los tickets son de una cuenta, y la cuenta gana un nivel de soporte (extensión de tabla).
[assembly: Extension("northwind.helpdesk", Name = "Northwind Helpdesk", Dependencies = ["northwind.crm>=1.0"])]
