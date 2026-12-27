using System.Reflection;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AppLogging.Hosting;

public static class AppLogExtensions
{
    /// <summary>
    /// Sends the application's logs, traces and metrics to the platform. Settings come from the AppLog section
    /// of the configuration: ServiceName (required), Environment, Endpoint, MinimumLevel and BufferDirectory.
    /// </summary>
    public static TBuilder AddAppLog<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        // A second call would send everything twice
        if (builder.Services.Any(service => service.ImplementationType == typeof(RequestLogStartupFilter)))
        {
            return builder;
        }

        var settings = AppLogSettings.Load(builder.Configuration, builder.Environment.ContentRootPath);

        if (settings.BufferDirectory != null)
        {
            // OpenTelemetry reads these from IConfiguration
            builder.Configuration.AddInMemoryCollection(AppLogSettings.DiskRetrySettings(settings.BufferDirectory));
        }

        // Only what is sent to the platform is filtered; other logging providers keep their own rules.
        // A rule for one provider wins over the category rules in appsettings.json.
        var frameworkLevel = settings.MinimumLevel > LogLevel.Warning ? settings.MinimumLevel : LogLevel.Warning;
        builder.Logging
            // Not rules for "Microsoft" and "System": those would match every category that starts that way, also
            // the application's own, such as SystemIntegration
            .AddFilter<OpenTelemetryLoggerProvider>((category, level) =>
                level >= (IsFramework(category) ? frameworkLevel : settings.MinimumLevel))
            // These report unhandled exceptions too; RequestLogMiddleware does that, once
            .AddFilter<OpenTelemetryLoggerProvider>(
                "Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogLevel.None)
            .AddFilter<OpenTelemetryLoggerProvider>(
                "Microsoft.AspNetCore.Diagnostics.DeveloperExceptionPageMiddleware", LogLevel.None)
            // Reports what goes wrong in a Blazor page as a warning, just before CircuitHost does as an error
            .AddFilter<OpenTelemetryLoggerProvider>(
                "Microsoft.AspNetCore.Components.Server.Circuits.RemoteRenderer", LogLevel.None);
        // The server reports the exceptions that leave the application; those already logged are dropped
        foreach (var category in ServerDuplicateLog.Categories)
        {
            builder.Logging
                .AddFilter<OpenTelemetryLoggerProvider>(
                    category, level => level >= frameworkLevel && !ServerDuplicateLog.IsDuplicate(level))
                .AddFilter<ServerDuplicateLog>(category, LogLevel.Error);
        }
        builder.Logging.AddFilter<ServerDuplicateLog>(null, LogLevel.None);
        // First, so that it is called before the OpenTelemetry logger
        builder.Services.Insert(0, ServiceDescriptor.Singleton<ILoggerProvider, ServerDuplicateLog>());

        builder.Services.AddHostedService<LogRouteCheck>();
        builder.Services.AddHttpContextAccessor();
        // The logger factory hands the scopes to this one, where SharedFieldsProcessor can read them
        builder.Services.AddSingleton<IExternalScopeProvider, LoggerExternalScopeProvider>();
        builder.Services.AddTransient<IStartupFilter, RequestLogStartupFilter>();
        builder.Services.AddSingleton<JobRunner>();
        builder.Services.AddSingleton(settings);
        builder.Services.AddScoped<CircuitHandler, CircuitFields>(); // one per circuit; unused without Blazor

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(settings.ServiceName, serviceVersion: ApplicationVersion())
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment"] = settings.Environment,
                    ["host.name"] = Environment.MachineName,
                    ["os.type"] = OsType(), // otherwise the collector fills in its own, which is linux
                }))
            .WithLogging(
                logging => logging
                    .AddProcessor<SharedFieldsProcessor>() // before the exporters, which read what it adds
                    .AddOtlpExporter(exporter => Configure(exporter, settings, "v1/logs")),
                options =>
                {
                    options.IncludeFormattedMessage = true;
                    options.ParseStateValues = true;
                    options.IncludeScopes = false;
                })
            .WithTracing(tracing => tracing
                .AddSource(JobRunner.SourceName)
                // Blazor: each event in a page is a trace of its own
                .AddSource("Microsoft.AspNetCore.Components", "Microsoft.AspNetCore.Components.Server.Circuits")
                .AddProcessor<CircuitEventProcessor>()
                .AddAspNetCoreInstrumentation(aspNetCore =>
                {
                    aspNetCore.Filter = context => !RequestLogMiddleware.IsQuiet(context.Request.Path);
                    aspNetCore.RecordException = true; // the platform's error view is built from these
                })
                // No RecordException here: .NET 11 records a failed call's exception itself
                .AddHttpClientInstrumentation()
                .AddOtlpExporter(exporter => Configure(exporter, settings, "v1/traces")))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(
                    "Microsoft.AspNetCore.Components",
                    "Microsoft.AspNetCore.Components.Lifecycle",
                    "Microsoft.AspNetCore.Components.Server.Circuits")
                .AddOtlpExporter(exporter => Configure(exporter, settings, "v1/metrics")));

        if (settings.BufferError != null)
        {
            builder.Services.AddHostedService(services => new BufferWarning(
                services.GetRequiredService<ILogger<BufferWarning>>(), settings.BufferError));
        }

        return builder;
    }

    /// <summary>
    /// For a program that runs once and ends: call it after the work and before <c>host.StopAsync()</c>. Gives the
    /// logs that an earlier run could not send the time to be sent, at most 70 seconds. Returns at once when there
    /// are none, or when the platform cannot be reached. Never throws, also not when it is canceled.
    /// </summary>
    public static Task SendBufferedLogsAsync(this IHost host, CancellationToken cancellationToken = default) =>
        host.Services.GetService<AppLogSettings>() is { BufferDirectory: { } directory } settings
            ? BufferDrain.WaitAsync(directory, settings.Endpoint, BufferDrain.OneResend, cancellationToken)
            : Task.CompletedTask;

    private static void Configure(OtlpExporterOptions exporter, AppLogSettings settings, string path)
    {
        exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
        exporter.Endpoint = new Uri($"{settings.Endpoint.AbsoluteUri.TrimEnd('/')}/{path}");
    }

    private static string? ApplicationVersion() => Assembly.GetEntryAssembly()?.GetName().Version?.ToString();

    private static bool IsFramework(string? category) =>
        category is "Microsoft" or "System"
        || category != null
        && (category.StartsWith("Microsoft.", StringComparison.Ordinal)
            || category.StartsWith("System.", StringComparison.Ordinal));

    private static string OsType() =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "darwin" : "linux";

    // Nothing can be logged while the application is still being built, so this waits for the start
    private sealed class BufferWarning(ILogger<BufferWarning> logger, Exception error) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            logger.LogWarning(error,
                "Log buffer directory is not writable; logs are lost while the platform is unreachable");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
