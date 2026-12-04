using Microsoft.Extensions.DependencyInjection;
using DotFoundry.Extensions;

namespace Northwind.Subscriptions;

public sealed class SubscriptionsStartup : IExtensionStartup
{
    public void ConfigureServices(IServiceCollection services) => services.AddScoped<IBillingEngine, BillingEngine>();
}
