using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using Xunit;
using static AppLogging.Hosting.Tests.TestApp;

namespace AppLogging.Hosting.Tests;

/// <summary>What a real server does with a request after the application is done, which TestServer does not.</summary>
public sealed class KestrelTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static (WebApplication App, List<LogRecord> Logs) CreateOnKestrel() => Create(builder =>
    {
        builder.WebHost.UseKestrel();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
    });

    [Theory]
    [InlineData("exception", 500)]
    [InlineData("bad request", 413)]
    [InlineData("OnStarting", 500)]
    [InlineData("Content-Length", 500)]
    [InlineData("OnCompleted", 200)]
    public async Task Failure_is_logged_once_with_the_status_the_client_got(string failure, int status)
    {
        var (app, logs) = CreateOnKestrel();
        await using (app)
        {
            app.MapGet("/broken", (HttpContext context) =>
            {
                switch (failure)
                {
                    case "exception":
                        throw new InvalidOperationException("boom");
                    case "bad request":
                        throw new BadHttpRequestException("too large", StatusCodes.Status413PayloadTooLarge);
                    case "OnStarting":
                        context.Response.OnStarting(() => throw new InvalidOperationException("boom"));
                        break;
                    case "Content-Length":
                        context.Response.ContentLength = 10;
                        break;
                    case "OnCompleted":
                        context.Response.OnCompleted(() => throw new InvalidOperationException("boom"));
                        break;
                }
            });
            await app.StartAsync(Cancellation);

            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var response = await client.GetAsync("/broken", Cancellation);
            Assert.Equal(status, (int)response.StatusCode);
            await app.RequestCompleted();
        }

        var error = Assert.Single(logs, r => r.Exception is not null);
        var line = Assert.Single(logs, IsRequestLog);
        Assert.Equal(status, Attributes(line)["http.response.status_code"]);
        Assert.NotEqual(default, line.TraceId);
        Assert.Equal(line.TraceId, error.TraceId);
        foreach (var record in (LogRecord[])[error, line])
        {
            Assert.Equal("GET", Attributes(record)["http.request.method"]);
            Assert.Equal("/broken", Attributes(record)["url.path"]);
            Assert.Equal("127.0.0.1", Attributes(record)["client.address"]);
        }
    }

    [Fact]
    public async Task Client_disconnect_is_not_an_error()
    {
        var (app, logs) = CreateOnKestrel();
        var started = new TaskCompletionSource();
        await using (app)
        {
            app.MapGet("/wait", async (HttpContext context) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            });
            await app.StartAsync(Cancellation);

            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            var request = client.GetAsync("/wait", giveUp.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
            await giveUp.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
            await app.RequestCompleted();
        }

        Assert.Equal(499, Attributes(Assert.Single(logs, IsRequestLog))["http.response.status_code"]);
        Assert.DoesNotContain(logs, r => r.LogLevel >= LogLevel.Error);
    }

    // Only the duplicate is dropped, not what the server has to say otherwise
    [Fact]
    public async Task Other_server_errors_are_sent()
    {
        var (app, logs) = CreateOnKestrel();
        await using (app)
        {
            app.MapGet("/broken", (HttpContext context) =>
            {
                context.Response.OnCompleted(() => throw new InvalidOperationException("afterwards"));
                throw new InvalidOperationException("first");
            });
            await app.StartAsync(Cancellation);

            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var response = await client.GetAsync("/broken", Cancellation);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            await app.RequestCompleted();
        }

        Assert.Equal(
            ["afterwards", "first"],
            logs.Where(r => r.Exception is not null).Select(r => r.Exception!.Message).Order());
    }
}
