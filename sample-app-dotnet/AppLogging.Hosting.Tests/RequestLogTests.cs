using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using Xunit;
using static AppLogging.Hosting.Tests.TestApp;

namespace AppLogging.Hosting.Tests;

public sealed class RequestLogTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_line_per_request()
    {
        var (app, logs) = Create();
        await using (app)
        {
            app.MapGet("/orders", () => "ok");
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetStringAsync("/orders?card=1234", Cancellation);
            await app.RequestCompleted();
        }

        var r = Assert.Single(logs, IsRequestLog);
        Assert.Equal(LogLevel.Information, r.LogLevel);
        Assert.StartsWith("GET /orders responded 200 in ", r.FormattedMessage);
        var a = Attributes(r);
        Assert.Equal("GET", a["http.request.method"]);
        Assert.Equal("/orders", a["url.path"]);
        Assert.Equal(200, a["http.response.status_code"]);
        Assert.IsType<double>(a["http.server.request.duration"]);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/health/")]
    [InlineData("/_blazor")]
    [InlineData("/_blazor/negotiate")]
    [InlineData("/_framework/blazor.web.js")]
    public async Task Quiet_paths_are_not_logged(string path)
    {
        var (app, logs) = Create();
        await using (app)
        {
            app.MapGet(path, () => "ok");
            await app.StartAsync(Cancellation);
            Assert.Equal("ok", await app.GetTestClient().GetStringAsync(path, Cancellation));
            await app.RequestCompleted();
        }

        Assert.DoesNotContain(logs, IsRequestLog);
    }

    [Theory]
    [InlineData("/health/claims")]
    [InlineData("/health/live/orders")]
    public async Task Pages_below_health_are_logged(string path)
    {
        var (app, logs) = Create();
        await using (app)
        {
            app.MapGet(path, () => "ok");
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetStringAsync(path, Cancellation);
            await app.RequestCompleted();
        }

        Assert.Equal(path, Attributes(Assert.Single(logs, IsRequestLog))["url.path"]);
    }

    [Fact]
    public async Task Static_assets_are_not_logged()
    {
        var files = CreateDirectory();
        File.WriteAllText(Path.Combine(files, "site.css"), "body");
        var manifest = Path.Combine(files, "staticwebassets.endpoints.json");
        File.WriteAllText(manifest, """
            {"Version":1,"ManifestType":"Publish","Endpoints":[{"Route":"site.css","AssetFile":"site.css",
            "Selectors":[],"EndpointProperties":[],"ResponseHeaders":[
            {"Name":"Content-Length","Value":"4"},{"Name":"Content-Type","Value":"text/css"},
            {"Name":"ETag","Value":"\"1\""},{"Name":"Last-Modified","Value":"Thu, 01 Jan 2026 00:00:00 GMT"}]}]}
            """);
        var (app, logs) = Create(builder => builder.Environment.WebRootFileProvider = new PhysicalFileProvider(files));
        await using (app)
        {
            app.MapStaticAssets(manifest);
            await app.StartAsync(Cancellation);
            Assert.Equal("body", await app.GetTestClient().GetStringAsync("/site.css", Cancellation));
            await app.RequestCompleted();
        }

        Assert.DoesNotContain(logs, IsRequestLog);
    }

    [Theory]
    [InlineData("no handler")]
    [InlineData("error page")]
    [InlineData("developer page")]
    [InlineData("IExceptionHandler")]
    public async Task Unhandled_exception_is_logged_once(string handledBy)
    {
        var (app, logs) = Create(builder => builder.Services.AddSingleton<HandlerSwitch>().AddExceptionHandler<Handler>());
        await using (app)
        {
            switch (handledBy)
            {
                case "error page":
                    // Handler leaves this one to the page
                    app.UseExceptionHandler("/Error");
                    break;
                case "developer page":
                    app.UseDeveloperExceptionPage();
                    break;
                case "IExceptionHandler":
                    app.Services.GetRequiredService<HandlerSwitch>().On = true;
                    app.UseExceptionHandler(_ => { });
                    break;
            }
            app.MapGet("/Error", () => app.Logger.LogInformation("Showing the error page"));
            app.MapGet("/broken", string () => throw new InvalidOperationException("boom"));
            await app.StartAsync(Cancellation);

            var request = app.GetTestClient().GetAsync("/broken", Cancellation);
            if (handledBy == "no handler")
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => request);
            }
            else
            {
                Assert.Equal(HttpStatusCode.InternalServerError, (await request).StatusCode);
            }
            await app.RequestCompleted();
        }

        var error = Assert.Single(logs, r => r.Exception is not null);
        Assert.Equal((LogLevel.Error, "Unhandled exception: boom"), (error.LogLevel, error.FormattedMessage));
        Assert.Equal("/broken", Attributes(error)["url.path"]);
        // The exporter adds this from the exception; a second one would be a duplicate key on the platform
        Assert.DoesNotContain("exception.message", Attributes(error).Keys);
        Assert.NotEqual(default, error.TraceId);

        var line = Assert.Single(logs, IsRequestLog);
        Assert.Equal(error.TraceId, line.TraceId);
        Assert.Equal((500, "/broken"), ((int)Attributes(line)["http.response.status_code"]!, Attributes(line)["url.path"]));

        if (handledBy == "error page")
        {
            var page = Assert.Single(logs, r => r.FormattedMessage == "Showing the error page");
            Assert.Equal("/broken", Attributes(page)["url.path"]);
        }
    }

    [Theory]
    [InlineData(404)]
    [InlineData(409)]
    public async Task Exception_answered_with_4xx_is_a_warning(int status)
    {
        var (app, logs) = Create(builder => builder.Services
            .AddSingleton(new HandlerSwitch { On = true, Status = status }).AddExceptionHandler<Handler>());
        await using (app)
        {
            app.UseExceptionHandler(_ => { });
            app.MapGet("/orders", string () => throw new KeyNotFoundException("no such order"));
            await app.StartAsync(Cancellation);
            Assert.Equal(status, (int)(await app.GetTestClient().GetAsync("/orders", Cancellation)).StatusCode);
            await app.RequestCompleted();
        }

        var warning = Assert.Single(logs, r => r.Exception is not null);
        Assert.Equal(LogLevel.Warning, warning.LogLevel);
        Assert.Contains("no such order", warning.FormattedMessage);
        Assert.DoesNotContain("unhandled", warning.FormattedMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(status, Attributes(Assert.Single(logs, IsRequestLog))["http.response.status_code"]);
    }

    // Some applications answer every failure with 200 and a code in the body, or redirect to an error page
    [Theory]
    [InlineData(200)]
    [InlineData(302)]
    public async Task Exception_answered_as_if_nothing_failed_stays_an_error(int status)
    {
        var (app, logs) = Create(builder => builder.Services
            .AddSingleton(new HandlerSwitch { On = true, Status = status }).AddExceptionHandler<Handler>());
        await using (app)
        {
            app.UseExceptionHandler(_ => { });
            app.MapGet("/orders", string () => throw new InvalidOperationException("boom"));
            await app.StartAsync(Cancellation);
            Assert.Equal(status, (int)(await app.GetTestClient().GetAsync("/orders", Cancellation)).StatusCode);
            await app.RequestCompleted();
        }

        var error = Assert.Single(logs, r => r.Exception is not null);
        Assert.Equal((LogLevel.Error, "Unhandled exception: boom"), (error.LogLevel, error.FormattedMessage));
    }

    // The page answers for a failure, whatever its status
    [Fact]
    public async Task Exception_shown_by_an_error_page_stays_an_error()
    {
        var (app, logs) = Create();
        await using (app)
        {
            app.UseExceptionHandler("/Error");
            app.MapGet("/Error", (HttpContext context) => context.Response.StatusCode = 200);
            app.MapGet("/broken", string () => throw new InvalidOperationException("boom"));
            await app.StartAsync(Cancellation);
            Assert.Equal(HttpStatusCode.OK, (await app.GetTestClient().GetAsync("/broken", Cancellation)).StatusCode);
            await app.RequestCompleted();
        }

        var error = Assert.Single(logs, r => r.Exception is not null);
        Assert.Equal((LogLevel.Error, "Unhandled exception: boom"), (error.LogLevel, error.FormattedMessage));
    }

    [Fact]
    public async Task Started_response_keeps_its_status()
    {
        var (app, logs) = Create();
        await using (app)
        {
            app.MapGet("/broken", async (HttpContext context) =>
            {
                context.Response.StatusCode = StatusCodes.Status202Accepted;
                await context.Response.WriteAsync("part");
                await context.Response.Body.FlushAsync();
                throw new InvalidOperationException("boom");
            });
            await app.StartAsync(Cancellation);

            using var response = await app.GetTestClient().GetAsync(
                "/broken", HttpCompletionOption.ResponseHeadersRead, Cancellation);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            // The body breaks off once the exception has left the application
            await Assert.ThrowsAnyAsync<Exception>(() => response.Content.ReadAsStringAsync(Cancellation));
        }

        Assert.Equal(LogLevel.Error, Assert.Single(logs, r => r.Exception is not null).LogLevel);
        Assert.Equal(202, Attributes(Assert.Single(logs, IsRequestLog))["http.response.status_code"]);
    }

    // The server answers such an exception with the status it carries
    [Theory]
    [InlineData(400, LogLevel.Warning)]
    [InlineData(413, LogLevel.Warning)]
    [InlineData(503, LogLevel.Error)]
    public async Task Unhandled_bad_request_has_its_own_status(int status, LogLevel level)
    {
        var (app, logs) = Create();
        await using (app)
        {
            app.MapGet("/broken", string () => throw new BadHttpRequestException("bad", status));
            await app.StartAsync(Cancellation);
            await Assert.ThrowsAsync<BadHttpRequestException>(
                () => app.GetTestClient().GetAsync("/broken", Cancellation));
        }

        Assert.Equal(level, Assert.Single(logs, r => r.Exception is not null).LogLevel);
        Assert.Equal(status, Attributes(Assert.Single(logs, IsRequestLog))["http.response.status_code"]);
    }

    [Fact]
    public async Task Handled_bad_request_is_a_warning()
    {
        var (app, logs) = Create();
        HttpStatusCode answered;
        await using (app)
        {
            app.UseExceptionHandler("/Error");
            app.MapGet("/Error", () => "sorry");
            app.MapGet("/broken", string () => throw new BadHttpRequestException("bad"));
            await app.StartAsync(Cancellation);
            answered = (await app.GetTestClient().GetAsync("/broken", Cancellation)).StatusCode;
            await app.RequestCompleted();
        }

        var error = Assert.Single(logs, r => r.Exception is not null);
        Assert.Equal((LogLevel.Warning, "Unhandled exception: bad"), (error.LogLevel, error.FormattedMessage));
        Assert.Equal((int)answered, Attributes(Assert.Single(logs, IsRequestLog))["http.response.status_code"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Client_disconnect_is_not_an_error(bool errorPage)
    {
        var (app, logs) = Create();
        var started = new TaskCompletionSource();
        await using (app)
        {
            if (errorPage)
            {
                app.UseExceptionHandler("/Error");
            }
            app.MapGet("/wait", async (HttpContext context) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            });
            await app.StartAsync(Cancellation);

            using var client = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            var request = app.GetTestClient().GetAsync("/wait", client.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
            await client.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

            await app.RequestCompleted(); // the server notices after the client has given up
        }

        var line = Assert.Single(logs, IsRequestLog);
        Assert.Equal(499, Attributes(line)["http.response.status_code"]);
        Assert.DoesNotContain(logs, r => r.LogLevel >= LogLevel.Error);
    }

    [Theory]
    [InlineData("/health", "/orders")]
    [InlineData("/health/live", "/health/claims")]
    [InlineData("/health/ready", "/health/claims")]
    [InlineData("/_blazor/negotiate", "/orders")]
    [InlineData("/_framework/blazor.web.js", "/orders")]
    public async Task Quiet_paths_are_not_traced(string quiet, string normal)
    {
        // The listener also sees the requests of tests running at the same time, so this client's name is unique
        var id = Guid.NewGuid().ToString("N");
        var spans = new List<Activity>();
        var (app, _) = Create(builder => builder.Services.ConfigureOpenTelemetryTracerProvider(
            tracing => tracing.AddInMemoryExporter(spans)));
        string[] Traced() => spans.ToArray()
            .Where(s => s.Kind == ActivityKind.Server && s.GetTagItem("user_agent.original") is string agent && agent == id)
            .Select(s => (string)s.GetTagItem("url.path")!)
            .ToArray();
        await using (app)
        {
            app.MapGet(quiet, () => "ok");
            app.MapGet(normal, () => "ok");
            await app.StartAsync(Cancellation);
            var client = app.GetTestClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd(id);
            await client.GetStringAsync(quiet, Cancellation);
            await app.RequestCompleted();
            await client.GetStringAsync(normal, Cancellation);

            // The span ends a moment after the request has completed
            for (var i = 0; i < 500 && !Traced().Contains(normal); i++)
            {
                await Task.Delay(10, Cancellation);
            }
        }

        Assert.Equal([normal], Traced());
    }

    private sealed class HandlerSwitch
    {
        public bool On { get; set; }

        public int Status { get; init; } = StatusCodes.Status500InternalServerError;
    }

    private sealed class Handler(HandlerSwitch handles) : IExceptionHandler
    {
        public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token)
        {
            context.Response.StatusCode = handles.Status;
            return ValueTask.FromResult(handles.On);
        }
    }
}
