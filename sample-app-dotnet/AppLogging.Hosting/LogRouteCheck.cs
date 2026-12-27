using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;

namespace AppLogging.Hosting;

/// <summary>
/// Says at the start when the application has changed its logging in a way that keeps the logs from the platform;
/// traces and metrics would go on, so nobody would notice. Written to the standard error output, since a log could
/// get lost the same way.
/// </summary>
internal sealed class LogRouteCheck(IEnumerable<ILoggerProvider> providers, ILoggerFactory factory) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!providers.OfType<OpenTelemetryLoggerProvider>().Any())
        {
            Console.Error.WriteLine(
                "AppLog：log 不會送到平台，因為 AddAppLog() 之後又呼叫了 ClearProviders()。"
                + "請把 ClearProviders() 移到 AddAppLog() 之前。");
        }
        // Only the built-in factory is known to pass the logs on to every provider
        else if (factory is not LoggerFactory)
        {
            Console.Error.WriteLine(
                $"AppLog：log 可能不會送到平台，因為內建的 LoggerFactory 被換成了 {factory.GetType()}（例如 UseSerilog）。");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
