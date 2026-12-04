using DotFoundry.Tables;

namespace Northwind.Crm;

public enum Industry
{
    Software,
    Retail,
    Manufacturing,
    Healthcare,
    Education,
    [Caption("Financial services")] Finance,
    Other,
}
