using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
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
        }

        Assert.DoesNotContain(logs, IsRequestLog);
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

            // The server notices after the client has given up
            for (var i = 0; i < 500 && !logs.ToArray().Any(IsRequestLog); i++)
            {
                await Task.Delay(10, Cancellation);
            }
        }

        var line = Assert.Single(logs, IsRequestLog);
        Assert.Equal(499, Attributes(line)["http.response.status_code"]);
        Assert.DoesNotContain(logs, r => r.LogLevel >= LogLevel.Error);
    }

    private sealed class HandlerSwitch
    {
        public bool On { get; set; }
    }

    private sealed class Handler(HandlerSwitch handles) : IExceptionHandler
    {
        public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return ValueTask.FromResult(handles.On);
        }
    }
}
