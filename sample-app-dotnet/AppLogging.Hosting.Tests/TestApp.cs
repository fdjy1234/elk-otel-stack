using AppLogging.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using Xunit;

namespace AppLogging.Hosting.Tests;

internal static class TestApp
{
    // Temporary directories go under the home directory: OpenTelemetry refuses a log buffer below a directory
    // that others can write to, such as /tmp
    private static readonly string Root = CreateRoot();

    public static string CreateDirectory() =>
        CreateDirectory(Path.Combine(CreateDirectory(Root), Path.GetRandomFileName()));

    // For the current user only, whatever the umask: with 002, common for ordinary users on Linux, a directory is
    // writable by the group by default, and OpenTelemetry refuses a log buffer below such a directory
    public static string CreateDirectory(string path) => OperatingSystem.IsWindows()
        ? Directory.CreateDirectory(path).FullName
        : Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)
            .FullName;

    private static string CreateRoot()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".applog-tests-" + Environment.ProcessId);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        };
        return root;
    }

    // Throws if a field appears twice
    public static Dictionary<string, object?> Attributes(LogRecord record) => record.Attributes!.ToDictionary();

    // The one line per request, among whatever else was logged
    public static bool IsRequestLog(LogRecord record) =>
        record.CategoryName == "AppLogging.Hosting.RequestLogMiddleware" && record.Exception is null;

    // Until the server is done with one more request. The response reaches the client before that.
    public static async Task RequestCompleted(this WebApplication app) =>
        Assert.True(await app.Services.GetRequiredService<CompletedRequests>().Count.WaitAsync(
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "The request did not complete");

    private sealed class CompletedRequests : IStartupFilter
    {
        public SemaphoreSlim Count { get; } = new(0);

        // Registered first, so it is the last thing done for a request
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, rest) =>
            {
                context.Response.OnCompleted(() =>
                {
                    Count.Release();
                    return Task.CompletedTask;
                });
                try
                {
                    await rest(context);
                }
                // TestServer does not run OnCompleted for a request that ends in an exception
                catch when (context.RequestServices.GetRequiredService<IServer>() is TestServer)
                {
                    Count.Release();
                    throw;
                }
            });
            next(app);
        };
    }

    public static (WebApplication App, List<LogRecord> Logs) Create(Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = CreateDirectory(),
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders(); // keeps the test output clean
        builder.Configuration["AppLog:ServiceName"] = "test";
        builder.Configuration["AppLog:Endpoint"] = "http://127.0.0.1:9"; // nothing listens here
        configure?.Invoke(builder);
        // Before AddAppLog, so that it is outside the request logging
        var completed = new CompletedRequests();
        builder.Services.AddSingleton(completed).AddSingleton<IStartupFilter>(completed);
        builder.AddAppLog();

        var logs = new List<LogRecord>();
        builder.Services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddInMemoryExporter(logs));

        var app = builder.Build();
        app.MapGet("/", () => "ok");
        return (app, logs);
    }
}
