using Yextly.Vardhall.Hub;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Plugins;

try
{
    if (AccountCommands.IsCommand(args))
    {
        await AccountCommands.RunAsync(args, Console.Out).ConfigureAwait(false);
        return 0;
    }

    var app = WebHost.Create(args);
    await using (app.ConfigureAwait(false))
    {
        await app.RunAsync().ConfigureAwait(false);
    }

    return 0;
}
catch (Exception ex) when (ex is WebHostException or PluginException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(AccountCommands.IsCommand(args) ? $"Nothing was done. {ex.Message}" : $"The pages are not served. {ex.Message}");
    return 1;
}
