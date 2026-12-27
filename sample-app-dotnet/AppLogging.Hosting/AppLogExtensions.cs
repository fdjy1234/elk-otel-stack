using System.Reflection;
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
            .AddFilter<OpenTelemetryLoggerProvider>(null, settings.MinimumLevel)
            .AddFilter<OpenTelemetryLoggerProvider>("Microsoft", frameworkLevel)
            .AddFilter<OpenTelemetryLoggerProvider>("System", frameworkLevel);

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
                logging => logging.AddOtlpExporter(exporter => Configure(exporter, settings, "v1/logs")),
                options =>
                {
                    options.IncludeFormattedMessage = true;
                    options.ParseStateValues = true;
                    options.IncludeScopes = false;
                })
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddOtlpExporter(exporter => Configure(exporter, settings, "v1/traces")))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddOtlpExporter(exporter => Configure(exporter, settings, "v1/metrics")));

        if (settings.BufferError != null)
        {
            builder.Services.AddHostedService(services => new BufferWarning(
                services.GetRequiredService<ILogger<BufferWarning>>(), settings.BufferError));
        }

        return builder;
    }

    private static void Configure(OtlpExporterOptions exporter, AppLogSettings settings, string path)
    {
        exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
        exporter.Endpoint = new Uri($"{settings.Endpoint.AbsoluteUri.TrimEnd('/')}/{path}");
    }

    private static string? ApplicationVersion() => Assembly.GetEntryAssembly()?.GetName().Version?.ToString();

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
