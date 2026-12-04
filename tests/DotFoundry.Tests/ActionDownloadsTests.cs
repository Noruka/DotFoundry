using Microsoft.Extensions.Time.Testing;
using DotFoundry.Pages;
using DotFoundry.Runtime.Actions;

namespace DotFoundry.Tests;

/// <summary>Archivos que entrega una acción (<c>ActionContext.Download</c>, punto 8): una descarga, del mismo usuario, unos minutos.</summary>
public class ActionDownloadsTests
{
    [Fact]
    public void A_download_is_for_one_use_by_the_same_user_while_it_lasts()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var downloads = new ActionDownloads(clock);
        var me = Guid.NewGuid();
        var file = new ActionFile("export.csv", "text/csv", [1, 2, 3]);

        var url = downloads.Issue(file, me);
        Assert.StartsWith("downloads/", url);
        var token = url["downloads/".Length..];
        Assert.Null(downloads.Redeem(token, Guid.NewGuid()));
        Assert.Same(file, downloads.Redeem(token, me));
        Assert.Null(downloads.Redeem(token, me));

        var late = downloads.Issue(file, me)["downloads/".Length..];
        clock.Advance(ActionDownloads.Lifetime + TimeSpan.FromSeconds(1));
        Assert.Null(downloads.Redeem(late, me));
    }

    [Fact]
    public void The_last_download_of_an_action_wins()
    {
        var context = new ActionContext<DotFoundry.Tables.TableEntity>(null!, null!, null, Array.Empty<DotFoundry.Tables.TableEntity>().AsQueryable(), 0, default);
        context.Download("a.csv", "text/csv", [1]);
        context.Download("b.zip", "application/zip", [2]);
        Assert.Equal("b.zip", context.DownloadFile!.Name);
    }

    [Fact]
    public void An_action_opens_a_list_or_diagram_with_filters()
    {
        var context = new ActionContext<DotFoundry.Tables.TableEntity>(null!, null!, null, Array.Empty<DotFoundry.Tables.TableEntity>().AsQueryable(), 0, default);
        context.OpenFiltered<Acme.Customers.CustomerNetworkDiagram>(new() { ["No"] = "C0001|C0002" });
        var open = Assert.Single(context.Opens);
        Assert.Equal(typeof(Acme.Customers.CustomerNetworkDiagram), open.PageType);
        Assert.Equal("C0001|C0002", open.Filters!["No"]);
    }
}
