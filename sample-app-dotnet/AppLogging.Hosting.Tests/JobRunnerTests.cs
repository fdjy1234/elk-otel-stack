using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using Xunit;
using static AppLogging.Hosting.Tests.TestApp;

namespace AppLogging.Hosting.Tests;

public sealed class JobRunnerTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A host without a web server, which is what a background program has
    private static async Task<(IHost Host, List<LogRecord> Logs, List<Activity> Spans)> StartHost()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = CreateDirectory(),
        });
        builder.Logging.ClearProviders(); // keeps the test output clean
        builder.Configuration["AppLog:ServiceName"] = "test";
        builder.Configuration["AppLog:Endpoint"] = "http://127.0.0.1:9"; // nothing listens here
        builder.AddAppLog();

        var logs = new List<LogRecord>();
        var spans = new List<Activity>();
        builder.Services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddInMemoryExporter(logs));
        builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));

        var host = builder.Build();
        await host.StartAsync(Cancellation);
        return (host, logs, spans);
    }

    private static JobRunner Runner(IHost host) => host.Services.GetRequiredService<JobRunner>();

    // The exporter also gets the request spans of web tests running at the same time
    private static Activity JobSpan(List<Activity> spans) =>
        Assert.Single(spans.ToArray(), span => span.Source.Name == JobRunner.SourceName);

    private static bool IsResult(LogRecord record) => record.CategoryName == "AppLogging.Hosting.JobRunner";

    [Fact]
    public async Task Success_is_logged_with_the_work_in_one_trace()
    {
        var (host, logs, spans) = await StartHost();
        using (host)
        {
            var logger = host.Services.GetRequiredService<ILogger<JobRunnerTests>>();
            await Runner(host).RunAsync("product-count", async _ =>
            {
                await Task.Yield();
                logger.LogInformation("Counting");
            }, Cancellation);
        }

        var result = Assert.Single(logs, IsResult);
        Assert.Equal(LogLevel.Information, result.LogLevel);
        Assert.StartsWith("Job product-count succeeded in ", result.FormattedMessage);
        var a = Attributes(result); // fails if a key appears twice
        Assert.Equal("succeeded", a["app.job_result"]);
        Assert.IsType<double>(a["app.job_duration"]);

        var work = Assert.Single(logs, log => log.FormattedMessage == "Counting");
        Assert.All([work, result], r => Assert.Equal("product-count", Attributes(r)["app.job_name"]));
        Assert.NotEqual(default, result.TraceId);
        Assert.Equal(result.TraceId, work.TraceId);

        var span = JobSpan(spans);
        Assert.Equal(result.TraceId, span.TraceId);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
    }

    [Fact]
    public async Task Failure_is_logged_and_reaches_the_caller()
    {
        var failure = new InvalidOperationException("Out of stock");
        var (host, logs, spans) = await StartHost();
        using (host)
        {
            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Runner(host).RunAsync("product-count", _ => throw failure, Cancellation));
            Assert.Same(failure, thrown);
        }

        var result = Assert.Single(logs, IsResult);
        Assert.Equal(LogLevel.Error, result.LogLevel);
        Assert.Same(failure, result.Exception);
        Assert.Equal("failed", Attributes(result)["app.job_result"]);
        Assert.Equal("product-count", Attributes(result)["app.job_name"]);
        var span = JobSpan(spans);
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        var recorded = Assert.Single(span.Events, e => e.Name == "exception");
        Assert.Equal(typeof(InvalidOperationException).FullName,
            recorded.Tags.Single(tag => tag.Key == "exception.type").Value);
    }

    [Fact]
    public async Task Shutdown_is_canceled_not_failed()
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var (host, logs, spans) = await StartHost();
        using (host)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => Runner(host).RunAsync("product-count", async token =>
                {
                    await stopping.CancelAsync();
                    token.ThrowIfCancellationRequested();
                }, stopping.Token));
        }

        var result = Assert.Single(logs, IsResult);
        Assert.Equal(LogLevel.Information, result.LogLevel);
        Assert.Equal("canceled", Attributes(result)["app.job_result"]);
        var span = JobSpan(spans);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.DoesNotContain(span.Events, e => e.Name == "exception");
    }

    [Fact]
    public async Task Own_timeout_is_a_failure()
    {
        var (host, logs, spans) = await StartHost();
        using (host)
        {
            await Assert.ThrowsAsync<TaskCanceledException>(
                () => Runner(host).RunAsync("product-count", _ => throw new TaskCanceledException(), Cancellation));
        }

        var result = Assert.Single(logs, IsResult);
        Assert.Equal(LogLevel.Error, result.LogLevel);
        Assert.Equal("failed", Attributes(result)["app.job_result"]);
        Assert.Equal(ActivityStatusCode.Error, JobSpan(spans).Status);
    }

    [Fact]
    public async Task Each_run_starts_a_new_trace()
    {
        var (host, logs, _) = await StartHost();
        ActivityTraceId outerTrace;
        using (host)
        {
            using var outer = new Activity("outer").Start();
            outerTrace = outer.TraceId;
            await Runner(host).RunAsync("first", _ => Task.CompletedTask, Cancellation);
            Assert.Same(outer, Activity.Current);
            await Runner(host).RunAsync("second", _ => Task.CompletedTask, Cancellation);
            Assert.Same(outer, Activity.Current);
        }

        var traces = logs.Where(IsResult).Select(r => r.TraceId).ToList();
        Assert.Equal(2, traces.Distinct().Count());
        Assert.DoesNotContain(default, traces);
        Assert.DoesNotContain(outerTrace, traces);
    }
}
