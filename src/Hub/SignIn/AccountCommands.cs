using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>What somebody with access to the container can do without the pages.</summary>
internal static class AccountCommands
{
    public const string SetUp = "setup";
    public const string Recover = "recover";

    private const string PasswordFileOption = "password-file";
    private const string AccountOption = "account";

    public static bool IsCommand(IReadOnlyList<string> args) => (args.Count > 0) && (args[0] is SetUp or Recover);

    /// <param name="args">The command and its options.</param>
    /// <param name="output">Receives the result.</param>
    /// <param name="configure">Changes the services. For tests.</param>
    /// <param name="cancellationToken">Stops the command.</param>
    public static async Task RunAsync(IReadOnlyList<string> args, TextWriter output, Action<IServiceCollection>? configure = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddEnvironmentVariables().AddCommandLine([.. args.Skip(1)]);
        builder.Services.AddSingleton(TimeProvider.System);
        SignInSetup.AddAccounts(builder.Services, SignInSettings.Read(builder.Configuration, builder.Environment));
        configure?.Invoke(builder.Services);

        using var host = builder.Build();
        var scope = host.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            try
            {
                await (args[0] == SetUp ? SetUpAsync(scope.ServiceProvider, builder.Configuration, output, cancellationToken) : RecoverAsync(scope.ServiceProvider, builder.Configuration, output, cancellationToken)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or DbUpdateException or InvalidOperationException)
            {
                throw new WebHostException($"The database cannot be used. {ex.GetBaseException().Message}", ex);
            }
        }
    }

    private static async Task SetUpAsync(IServiceProvider services, ConfigurationManager configuration, TextWriter output, CancellationToken cancellationToken)
    {
        var fileName = configuration[PasswordFileOption];
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new WebHostException($"Say where the password of the first administrator goes, with --{PasswordFileOption} <file>.");
        }

        var isNew = await services.GetRequiredService<InstallationService>().SetUpAsync(fileName, cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(isNew
            ? $"The database is ready. Sign in as \"{InstallationService.FirstAdministrator}\" with the password in {fileName}, and delete the file after that."
            : "The database was set up before, and its tables are up to date. No password was created.", cancellationToken).ConfigureAwait(false);
    }

    private static async Task RecoverAsync(IServiceProvider services, ConfigurationManager configuration, TextWriter output, CancellationToken cancellationToken)
    {
        if (await services.GetRequiredService<VardhallDbContext>().IsNewerAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new WebHostException(InstallationService.NewerDatabase);
        }

        var name = configuration[AccountOption] ?? InstallationService.FirstAdministrator;
        var link = await services.GetRequiredService<AccountService>().RecoverAsync(name, cancellationToken).ConfigureAwait(false)
            ?? throw new WebHostException($"\"{name}\" is no administrator. Name one with --{AccountOption} <user name>.");
        await output.WriteLineAsync($"Open this below the address of Vardhall within {AccountService.RecoveryLifetime.TotalMinutes:0} minutes. It works once:", cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(link.Address, cancellationToken).ConfigureAwait(false);
    }
}
