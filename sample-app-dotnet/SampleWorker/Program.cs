using AppLogging.Hosting;
using SampleWorker;

// No argument: keeps running. "product-count [--fail]": runs once and ends, for a scheduler to start.
var once = args is ["product-count"] or ["product-count", "--fail"];
if (!once && args.Length > 0)
{
    Console.Error.WriteLine("""
        不認得的參數。用法：
          SampleWorker                          常駐，定時查詢商品
          SampleWorker product-count [--fail]   查詢一次後結束（--fail 模擬失敗）
        """);
    return 2;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    // The program's folder, where appsettings.json is. A scheduler may start the program from any other folder.
    ContentRootPath = AppContext.BaseDirectory,
});

// Logs, traces and metrics (settings: the AppLog section of appsettings.json)
builder.AddAppLog();

builder.Services.AddHttpClient<ProductsClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["SampleApi:BaseUrl"] ?? "http://localhost:8080");
    client.Timeout = TimeSpan.FromSeconds(10); // the default is 100 s, too long for a call that is repeated
});
builder.Services.AddTransient<ProductCountJob>();
if (!once)
{
    builder.Services.AddHostedService<ProductCountService>();
}

// Disposing the host sends the logs and traces that are still waiting, so every way out has to get past this
using var host = builder.Build();

if (!once)
{
    await host.RunAsync();
    return 0;
}

// A run has a trace.id only on a started host
await host.StartAsync();
var stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping; // Ctrl+C
var exitCode = 0;
try
{
    await host.Services.GetRequiredService<JobRunner>().RunAsync(
        ProductCountJob.Name,
        token => host.Services.GetRequiredService<ProductCountJob>().RunAsync(token, args is [_, "--fail"]),
        stopping);
}
catch (Exception)
{
    exitCode = 1; // JobRunner has logged why
}

// Up to 70 s, and only when an earlier run left logs behind that it could not send
await host.SendBufferedLogsAsync(stopping);
await host.StopAsync();
return exitCode;
