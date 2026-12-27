using AppLogging.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;

namespace AppLogging.Hosting.Tests;

internal static class TestApp
{
    // Temporary directories go under the home directory: OpenTelemetry refuses a log buffer below a directory
    // that others can write to, such as /tmp
    private static readonly string Root = CreateRoot();

    public static string CreateDirectory() =>
        Directory.CreateDirectory(Path.Combine(Root, Path.GetRandomFileName())).FullName;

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
        builder.AddAppLog();

        var logs = new List<LogRecord>();
        builder.Services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddInMemoryExporter(logs));

        var app = builder.Build();
        app.MapGet("/", () => "ok");
        return (app, logs);
    }
}
