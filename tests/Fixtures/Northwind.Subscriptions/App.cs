using DotFoundry.Extensions;

// SaaS subscriptions and recurring billing on top of the CRM accounts.
[assembly: Extension("northwind.subscriptions", Name = "Northwind Subscriptions", Dependencies = ["northwind.crm>=1.0"])]
