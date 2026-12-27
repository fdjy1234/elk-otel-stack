using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using Xunit;
using static AppLogging.Hosting.Tests.TestApp;

namespace AppLogging.Hosting.Tests;

public sealed class SharedFieldsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // TestServer has no connection, so the client address is filled in here
    private static void SignIn(WebApplication app) => app.Use((context, next) =>
    {
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "demo.user")], "test"));
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        return next(context);
    });

    // Runs one request against an endpoint that writes a log, and returns that log
    private static async Task<LogRecord> LogInRequest(Action<ILogger> write, Action<WebApplication>? configure = null)
    {
        var (app, logs) = Create();
        var category = app.Environment.ApplicationName;
        await using (app)
        {
            configure?.Invoke(app);
            app.MapGet("/orders", () => write(app.Logger));
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetStringAsync("/orders?card=1234", Cancellation);
        }

        return Assert.Single(logs, log => log.CategoryName == category);
    }

    [Fact]
    public async Task Log_in_request_has_request_fields()
    {
        var a = Attributes(await LogInRequest(logger => logger.LogInformation("Hello"), SignIn));

        Assert.Equal("GET", a["http.request.method"]);
        Assert.Equal("/orders", a["url.path"]);
        Assert.Equal("demo.user", a["user.id"]);
        Assert.Equal("127.0.0.1", a["client.address"]);
        Assert.DoesNotContain(a.Values, v => $"{v}".Contains("1234"));
    }

    [Fact]
    public async Task Anonymous_request_has_no_user_id()
    {
        var a = Attributes(await LogInRequest(logger => logger.LogInformation("Hello")));

        Assert.Equal("/orders", a["url.path"]);
        Assert.False(a.ContainsKey("user.id"));
    }

    [Fact]
    public async Task Message_field_wins_over_shared_field()
    {
        var record = await LogInRequest(logger =>
        {
            using var scope = logger.BeginScope("Order {app.order_id}", "from-scope");
            logger.LogInformation("{url.path} {app.order_id}", "/mine", "from-message");
        });

        var a = Attributes(record); // fails if a key appears twice

        Assert.Equal("/mine", a["url.path"]);
        Assert.Equal("from-message", a["app.order_id"]);
    }

    [Fact]
    public async Task Only_app_scope_fields_are_sent()
    {
        var record = await LogInRequest(logger =>
        {
            using var outer = logger.BeginScope(
                new Dictionary<string, object> { ["app.order_id"] = "A0", ["other"] = "x" });
            using var inner = logger.BeginScope("Order {app.order_id}", "A1");
            logger.LogInformation("Hello");
        });

        var a = Attributes(record);

        Assert.Equal("A1", a["app.order_id"]); // the inner scope wins
        Assert.DoesNotContain("other", a.Keys);
        Assert.DoesNotContain("RequestId", a.Keys);
        Assert.DoesNotContain("ConnectionId", a.Keys);
    }

    [Fact]
    public async Task Log_outside_request_has_no_request_fields()
    {
        var (app, logs) = Create();
        await using (app)
        {
            await app.StartAsync(Cancellation);
            using var scope = app.Logger.BeginScope("Job {app.job_name}", "cleanup");
            app.Logger.LogInformation("Outside");
        }

        var a = Attributes(Assert.Single(logs, log => log.FormattedMessage == "Outside"));
        Assert.Equal("cleanup", a["app.job_name"]);
        Assert.DoesNotContain(a.Keys, k => k is "http.request.method" or "url.path" or "client.address" or "user.id");
    }

    [Fact]
    public async Task Ipv4_mapped_client_address_is_plain_ipv4()
    {
        var a = Attributes(await LogInRequest(logger => logger.LogInformation("Hello"), app => app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:10.0.0.5");
            return next(context);
        })));

        Assert.Equal("10.0.0.5", a["client.address"]);
    }

    [Fact]
    public async Task Key_repeated_in_a_message_is_sent_once()
    {
        var inRequest = await LogInRequest(logger => logger.LogInformation("{app.id} {app.id}", "A", "B"));
        var (app, logs) = Create();
        await using (app)
        {
            await app.StartAsync(Cancellation);
            app.Logger.LogInformation("{app.id} {app.id}", "A", "B");
        }

        Assert.Equal("A", Attributes(inRequest)["app.id"]); // fails if a key appears twice
        Assert.Equal("A", Attributes(Assert.Single(logs, log => log.FormattedMessage == "A B"))["app.id"]);
    }

    // A request can be torn down while another thread is still writing a log for it
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Torn_down_request_does_not_break_logging(bool disposed)
    {
        var context = disposed ? new DefaultHttpContext() : new DefaultHttpContext(new FeatureCollection());
        if (disposed)
        {
            context.Uninitialize();
        }
        var (app, logs) = Create(builder => builder.Services.AddSingleton<IHttpContextAccessor>(
            new HttpContextAccessorStub { HttpContext = context }));
        await using (app)
        {
            await app.StartAsync(Cancellation);
            app.Logger.LogInformation("Still logged");
        }

        Assert.Single(logs, log => log.FormattedMessage == "Still logged");
    }

    private sealed class HttpContextAccessorStub : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    [Fact]
    public async Task Work_that_outlives_its_request_can_log()
    {
        var (app, logs) = Create();
        var release = new TaskCompletionSource();
        Task? work = null;
        await using (app)
        {
            SignIn(app);
            var accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
            app.MapGet("/orders", () =>
            {
                work = Task.Run(async () =>
                {
                    await release.Task;
                    while (accessor.HttpContext != null) // until the server is done with the request
                    {
                        await Task.Delay(10, Cancellation);
                    }
                    app.Logger.LogInformation("Later");
                });
            });
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetStringAsync("/orders", Cancellation);
            release.SetResult();
            await work!.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        }

        var a = Attributes(Assert.Single(logs, log => log.FormattedMessage == "Later"));
        Assert.DoesNotContain(a.Keys, k => k is "http.request.method" or "url.path" or "client.address" or "user.id");
    }
}
