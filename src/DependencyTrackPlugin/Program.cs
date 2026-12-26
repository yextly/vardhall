using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.DependencyTrackPlugin;
using Yextly.Vardhall.Plugins;

try
{
    var app = PluginWebHost.Create(args);
    await using (app.ConfigureAwait(false))
    {
        await app.RunAsync().ConfigureAwait(false);
    }

    return 0;
}
catch (Exception ex) when (ex is PluginException or HubException or IOException)
{
    Console.Error.WriteLine($"The plugin did not start. {ex.Message}");
    return 1;
}
