using Yextly.Vardhall.Collector.Hub;
using Yextly.Vardhall.Web;

try
{
    var app = WebHost.Create(args);
    await using (app.ConfigureAwait(false))
    {
        await app.RunAsync().ConfigureAwait(false);
    }

    return 0;
}
catch (Exception ex) when (ex is WebHostException or HubException or IOException)
{
    Console.Error.WriteLine($"The pages are not served. {ex.Message}");
    return 1;
}
