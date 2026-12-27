using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static AppLogging.Hosting.Tests.TestApp;

namespace AppLogging.Hosting.Tests;

/// <summary>
/// What IIS logs, imitated through the real logger factory under its category, since it cannot run here. As in
/// IISHttpContext, the server reports what leaves the application, on the request's own context.
/// </summary>
public sealed class ServerDuplicateLogTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Microsoft.AspNetCore.Server.Kestrel")]
    [InlineData("Microsoft.AspNetCore.Server.IIS.Core.IISHttpServer")]
    public async Task Server_report_of_a_logged_exception_is_dropped(string category)
    {
        var (app, logs) = CreateBehindServer(category);
        await using (app)
        {
            app.MapGet("/broken", string () => throw new InvalidOperationException("boom"));
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetStringAsync("/broken", Cancellation);
        }

        var error = Assert.Single(logs, r => r.Exception is not null);
        Assert.Equal("AppLogging.Hosting.RequestLogMiddleware", error.CategoryName);
    }

    // A failure while the response is being started: reported from inside the write, which then throws a wrapper
    [Theory]
    [InlineData("Microsoft.AspNetCore.Server.Kestrel")]
    [InlineData("Microsoft.AspNetCore.Server.IIS.Core.IISHttpServer")]
    public async Task Wrapper_of_a_reported_exception_is_not_logged_again(string category)
    {
        var (app, logs) = CreateBehindServer(category);
        await using (app)
        {
            var server = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);
            app.MapGet("/broken", string () =>
            {
                var boom = new InvalidOperationException("boom");
                server.LogError(boom, "An unhandled exception was thrown by the application.");
                throw new ObjectDisposedException("The response has been aborted.", boom);
            });
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetStringAsync("/broken", Cancellation);
        }

        var error = Assert.Single(logs, r => r.Exception is not null);
        Assert.Equal(("boom", category), (error.Exception!.Message, error.CategoryName));
    }

    // A startup filter registered before AddAppLog is outside the middleware, where the server is
    private static (WebApplication App, List<OpenTelemetry.Logs.LogRecord> Logs) CreateBehindServer(string category) =>
        Create(builder => builder.Services.AddSingleton<IStartupFilter>(new Server(category)));

    private sealed class Server(string category) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(category);
            app.Use(async (HttpContext context, RequestDelegate rest) =>
            {
                try
                {
                    await rest(context);
                }
                catch (Exception e)
                {
                    logger.LogError(e, "An unhandled exception was thrown by the application.");
                }
            });
            next(app);
        };
    }
}
