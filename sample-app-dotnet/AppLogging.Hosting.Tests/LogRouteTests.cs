using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AppLogging.Hosting.Tests;

// The standard error output belongs to the whole process
[CollectionDefinition(nameof(LogRouteTests), DisableParallelization = true)]
public sealed class LogRouteCollection;

/// <summary>What the application does to logging after AddAppLog must not make the logs disappear in silence.</summary>
[Collection(nameof(LogRouteTests))]
public sealed class LogRouteTests
{
    [Fact]
    public async Task ClearProviders_after_AddAppLog_is_reported()
    {
        var output = await StartAndReadErrors(builder =>
        {
            builder.AddAppLog();
            builder.Logging.ClearProviders();
        });

        Assert.Contains("log 不會送到平台", output);
        Assert.Contains("ClearProviders()", output);
        Assert.Single(output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    // What UseSerilog does
    [Fact]
    public async Task Replaced_logger_factory_is_reported()
    {
        var output = await StartAndReadErrors(builder =>
        {
            builder.Logging.ClearProviders();
            builder.AddAppLog();
            builder.Services.AddSingleton<ILoggerFactory, OtherFactory>();
        });

        Assert.Contains(nameof(OtherFactory), output);
        Assert.Single(output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task ClearProviders_before_AddAppLog_is_fine()
    {
        var output = await StartAndReadErrors(builder =>
        {
            builder.Logging.ClearProviders();
            builder.AddAppLog();
        });

        Assert.Empty(output);
    }

    private static async Task<string> StartAndReadErrors(Action<HostApplicationBuilder> configure)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = TestApp.CreateDirectory(),
        });
        builder.Configuration["AppLog:ServiceName"] = "test";
        builder.Configuration["AppLog:Endpoint"] = "http://127.0.0.1:9"; // nothing listens here
        configure(builder);

        var original = Console.Error;
        using var output = new StringWriter();
        Console.SetError(output);
        try
        {
            using var host = builder.Build();
            await host.StartAsync(TestContext.Current.CancellationToken);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            Console.SetError(original);
        }
        return output.ToString();
    }

    private sealed class OtherFactory : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) =>
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }
    }
}
