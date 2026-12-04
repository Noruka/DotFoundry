using DotFoundry.Extensions;

// Suscripciones y facturación recurrente de un SaaS sobre las cuentas del CRM.
[assembly: Extension("northwind.subscriptions", Name = "Northwind Subscriptions", Dependencies = ["northwind.crm>=1.0"])]
