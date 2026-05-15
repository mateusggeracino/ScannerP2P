using Microsoft.EntityFrameworkCore;
using Polly;
using Polly.Extensions.Http;
using ScannerP2P.Components;
using ScannerP2P.Data;
using ScannerP2P.Services;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, _, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.Configure<ScannerOptions>(builder.Configuration.GetSection("Scanner"));
builder.Services.Configure<ExecutionOptions>(builder.Configuration.GetSection("Execution"));

var sqlite = builder.Configuration.GetConnectionString("Sqlite")
    ?? "Data Source=scanner.db;Cache=Shared";
builder.Services.AddDbContext<AppDbContext>(opt => opt.UseSqlite(sqlite));

builder.Services.AddSingleton<MarketStateService>();
builder.Services.AddSingleton<ActivityLogService>();
builder.Services.AddSingleton<SpreadCalculator>();
builder.Services.AddSingleton<ExecutionStateService>();
builder.Services.AddSingleton<IBrokerClient, DryRunBrokerClient>();
builder.Services.AddSingleton<IDestinationClient, DryRunDestinationClient>();
builder.Services.AddSingleton<ExecutionEngine>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ExecutionEngine>());

var retry = HttpPolicyExtensions
    .HandleTransientHttpError()
    .WaitAndRetryAsync(3, attempt => TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt)));

builder.Services.AddHttpClient("binance").AddPolicyHandler(retry);
builder.Services.AddHttpClient("awesome").AddPolicyHandler(retry);
builder.Services.AddHttpClient("mb").AddPolicyHandler(retry);
builder.Services.AddHttpClient("foxbit").AddPolicyHandler(retry);
builder.Services.AddHttpClient("novadax").AddPolicyHandler(retry);
builder.Services.AddHttpClient("bitso").AddPolicyHandler(retry);

builder.Services.AddHostedService<UsdOfficialCollector>();
builder.Services.AddHostedService<BinanceSpotCollector>();
builder.Services.AddHostedService<MercadoBitcoinSpotCollector>();
builder.Services.AddHostedService<FoxbitSpotCollector>();
builder.Services.AddHostedService<NovaDAXSpotCollector>();
builder.Services.AddHostedService<BitsoSpotCollector>();
builder.Services.AddHostedService<SpreadEngine>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
