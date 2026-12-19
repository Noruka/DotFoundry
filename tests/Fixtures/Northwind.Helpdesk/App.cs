using DotFoundry.Extensions;

// Helpdesk on top of the CRM: tickets belong to an account, and the account gets a support level (table extension).
[assembly: Extension("northwind.helpdesk", Name = "Northwind Helpdesk", Dependencies = ["northwind.crm>=1.0"])]
