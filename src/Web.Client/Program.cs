using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.SignIn;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<DisplaySettings>();
builder.Services.AddScoped<PagePlace>();
builder.Services.AddScoped<PlatformMenu>();
builder.Services.AddScoped<LimitTexts>();
builder.Services.AddScoped<SessionState>();
builder.Services.AddScoped(x => new HubApi(x.GetRequiredService<HttpClient>(), x.GetRequiredService<SessionState>().Forget));

var host = builder.Build();
// Before the first page, so its times never change in front of the reader
await host.Services.GetRequiredService<DisplaySettings>().LoadAsync().ConfigureAwait(true);
await host.RunAsync().ConfigureAwait(true);
