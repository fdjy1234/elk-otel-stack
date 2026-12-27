using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using Xunit;
using static AppLogging.Hosting.Tests.TestApp;

namespace AppLogging.Hosting.Tests;

public sealed class CircuitFieldsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Circuit_wins_over_http_context()
    {
        var circuit = await Open("/orders", new Users(SignedIn("demo.user")));
        var (app, logs) = Create();
        await using (app)
        {
            // The connection's own request stays the current one for as long as the page is open
            app.MapGet("/_blazor", () => InCircuit(circuit, async () =>
            {
                await Task.Yield();
                app.Logger.LogInformation("Clicked");
            }));
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetStringAsync("/_blazor", Cancellation);
        }

        var a = Attributes(Assert.Single(logs, log => log.FormattedMessage == "Clicked"));
        Assert.Equal("/orders", a["url.path"]);
        Assert.Equal("demo.user", a["user.id"]);
        Assert.False(a.ContainsKey("http.request.method"));
        Assert.False(a.ContainsKey("client.address"));
    }

    // Blazor also does work for a circuit outside its inbound activities, for example when it closes
    [Theory]
    [InlineData("", "/_blazor")]
    [InlineData("", "/_blazor/negotiate")]
    [InlineData("/shop", "/_blazor")]
    [InlineData("/shop", "/_blazor/disconnect")]
    public async Task Connection_of_a_circuit_gives_only_the_user(string pathBase, string path)
    {
        var a = Attributes(await LogInRequest(pathBase, path));

        Assert.Equal("demo.user", a["user.id"]);
        Assert.DoesNotContain(a.Keys, k => k is "http.request.method" or "url.path" or "client.address");
    }

    [Theory]
    [InlineData("", "/orders")]
    [InlineData("/shop", "/_blazors")]
    public async Task Other_requests_keep_their_fields(string pathBase, string path)
    {
        var a = Attributes(await LogInRequest(pathBase, path));

        Assert.Equal("GET", a["http.request.method"]);
        Assert.Equal(pathBase + path, a["url.path"]);
        Assert.Equal("127.0.0.1", a["client.address"]);
        Assert.Equal("demo.user", a["user.id"]);
    }

    // Components are disposed after the circuit has closed, outside any inbound activity
    [Fact]
    public async Task Log_while_the_circuit_closes_has_its_page()
    {
        var circuit = await Open("/orders", new Users(SignedIn("demo.user")));
        var a = Attributes(await LogInRequest("", "/_blazor/disconnect", async () =>
        {
            await circuit.OnCircuitClosedAsync(null!, Cancellation);
        }));

        Assert.Equal("/orders", a["url.path"]);
        Assert.Equal("demo.user", a["user.id"]);
        Assert.DoesNotContain(a.Keys, k => k is "http.request.method" or "client.address");
    }

    [Fact]
    public async Task Path_has_no_query_string()
    {
        Assert.Equal("/orders", (await Open("/orders?card=1#top")).Path);
        Assert.Equal("/", (await Open("/")).Path);
        Assert.Equal("/訂單", (await Open("/訂單?card=1")).Path); // decoded, as the path of a request is
    }

    [Fact]
    public async Task Current_is_cleared_after_activity()
    {
        var circuit = await Open("/orders");
        CircuitFields? during = null;

        // Not async, so that what the handler leaves behind would be seen here
        var finished = InCircuit(circuit, () =>
        {
            during = CircuitFields.Current.Value;
            return Task.CompletedTask;
        });
        Assert.Null(CircuitFields.Current.Value);
        await finished;
        Assert.Same(circuit, during);

        var failed = InCircuit(circuit, () => throw new InvalidOperationException("boom"));
        Assert.Null(CircuitFields.Current.Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
        Assert.Null(CircuitFields.Current.Value);
    }

    // Blazor does not wait for an event handler, so the activity is over before the handler is
    [Fact]
    public async Task Work_that_outlives_the_activity_keeps_the_fields()
    {
        var circuit = await Open("/orders");
        var release = new TaskCompletionSource();
        Task<CircuitFields?>? click = null;

        await InCircuit(circuit, () =>
        {
            click = Click();
            return Task.CompletedTask;
        });
        release.SetResult();

        Assert.Same(circuit, await click!);

        async Task<CircuitFields?> Click()
        {
            await release.Task;
            return CircuitFields.Current.Value;
        }
    }

    [Fact]
    public async Task User_follows_the_authentication_state()
    {
        var users = new Users(SignedIn("demo.user"));
        var circuit = await Open("/", users);
        Assert.Equal("demo.user", circuit.UserId);

        users.Change(SignedIn("other.user"));
        Assert.Equal("other.user", circuit.UserId);

        users.Change(Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()))));
        Assert.Null(circuit.UserId);
    }

    [Fact]
    public async Task Missing_or_failing_authentication_gives_no_user()
    {
        Assert.Null((await Open("/")).UserId);
        Assert.Null((await Open("/", new Users(null))).UserId);
        Assert.Null((await Open("/", new Users(
            Task.FromException<AuthenticationState>(new InvalidOperationException("no state"))))).UserId);
        // Never answers, which must not hold up the page
        Assert.Null((await Open("/", new Users(new TaskCompletionSource<AuthenticationState>().Task))).UserId);
    }

    // Blazor ends the event's activity first and reports the exception after that. The hub's call is current then.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unhandled_exception_belongs_to_the_event(bool insideHubCall)
    {
        Activity? click = null;
        var logs = await LogInCircuit(loggers =>
        {
            using var call = insideHubCall ? Hub.StartActivity("ComponentHub/BeginInvokeDotNetFromJS") : null;
            click = Click();
            click.Stop();
            Activity.Current = call;

            var error = new InvalidOperationException("boom");
            loggers.CreateLogger(Circuits + "RemoteRenderer").LogWarning(error, "Unhandled");
            loggers.CreateLogger(Circuits + "CircuitHost").LogError(error, "Unhandled");
        });

        var log = Assert.Single(logs, log => log.Exception != null);
        Assert.Equal(Circuits + "CircuitHost", log.CategoryName);
        Assert.Equal(LogLevel.Error, log.LogLevel);
        Assert.Equal(click!.TraceId, log.TraceId);
        Assert.Equal(click.SpanId, log.SpanId);
        var recorded = Assert.Single(click.Events, e => e.Name == "exception");
        Assert.Contains(recorded.Tags, tag => tag is { Key: "exception.message", Value: "boom" });
    }

    [Fact]
    public async Task Trace_started_by_an_event_handler_is_kept()
    {
        Activity? own = null;
        var logs = await LogInCircuit(loggers =>
        {
            using var click = Click();
            Activity.Current = null;
            using (own = new Activity("own").Start())
            {
                loggers.CreateLogger("Page").LogInformation("Hello");
            }
        });

        Assert.Equal(own!.TraceId, Assert.Single(logs, log => log.CategoryName == "Page").TraceId);
    }

    [Fact]
    public async Task Trace_of_an_event_does_not_reach_later_work()
    {
        var logs = await LogInCircuit(_ => Click().Dispose(), loggers => loggers.CreateLogger("Page").LogInformation("Hello"));

        Assert.Equal(default, Assert.Single(logs, log => log.CategoryName == "Page").TraceId);
    }

    // Validation creates every registered service's dependencies, and is on in Development
    [Fact]
    public void Host_without_blazor_starts_in_development()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = CreateDirectory(),
            EnvironmentName = Environments.Development,
        });
        builder.Configuration["AppLog:ServiceName"] = "test";
        builder.Configuration["AppLog:Endpoint"] = "http://127.0.0.1:9";
        builder.AddAppLog();

        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var fields = Assert.IsType<CircuitFields>(Assert.Single(scope.ServiceProvider.GetServices<CircuitHandler>()));
        Assert.Null(fields.Path);
    }

    // One log written in a signed-in request, outside any circuit
    private static async Task<LogRecord> LogInRequest(string pathBase, string path, Func<Task>? before = null)
    {
        var (app, logs) = Create();
        await using (app)
        {
            app.UsePathBase(pathBase);
            app.Run(async context =>
            {
                context.User = (await SignedIn("demo.user")).User;
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                await (before?.Invoke() ?? Task.CompletedTask);
                app.Logger.LogInformation("Closing");
            });
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetAsync(pathBase + path, Cancellation);
        }
        return Assert.Single(logs, log => log.FormattedMessage == "Closing");
    }

    private const string Circuits = "Microsoft.AspNetCore.Components.Server.Circuits.";

    // The names of the sources that Blazor and SignalR use
    private static readonly ActivitySource Components = new("Microsoft.AspNetCore.Components");
    private static readonly ActivitySource Hub = new("Microsoft.AspNetCore.SignalR.Server");

    // As Blazor does it: a trace of its own
    private static Activity Click()
    {
        Activity.Current = null;
        return Components.StartActivity("Microsoft.AspNetCore.Components.HandleEvent")!;
    }

    // Each piece of work is one inbound activity of the same circuit
    private static async Task<List<LogRecord>> LogInCircuit(params Action<ILoggerFactory>[] work)
    {
        var circuit = await Open("/orders");
        var (app, logs) = Create();
        await using (app)
        {
            await app.StartAsync(Cancellation);
            foreach (var action in work)
            {
                await InCircuit(circuit, () =>
                {
                    action(app.Services.GetRequiredService<ILoggerFactory>());
                    return Task.CompletedTask;
                });
            }
        }
        return logs;
    }

    private static Task InCircuit(CircuitFields circuit, Func<Task> work) =>
        circuit.CreateInboundActivityHandler(_ => work())(null!); // only Blazor can create the context

    private static async Task<CircuitFields> Open(string page, AuthenticationStateProvider? users = null)
    {
        var services = new ServiceCollection()
            .AddHttpContextAccessor()
            .AddSingleton<NavigationManager>(new Page(page));
        if (users != null)
        {
            services.AddSingleton(users);
        }
        var fields = new CircuitFields(services.BuildServiceProvider());
        await fields.OnCircuitOpenedAsync(null!, Cancellation).WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        return fields;
    }

    private static Task<AuthenticationState> SignedIn(string name) => Task.FromResult(new AuthenticationState(
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "test"))));

    private sealed class Page : NavigationManager
    {
        public Page(string page) => Initialize("http://localhost/", "http://localhost" + page);
    }

    private sealed class Users(Task<AuthenticationState>? state) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            state ?? throw new InvalidOperationException("no state");

        public void Change(Task<AuthenticationState> changed) => NotifyAuthenticationStateChanged(changed);
    }
}
