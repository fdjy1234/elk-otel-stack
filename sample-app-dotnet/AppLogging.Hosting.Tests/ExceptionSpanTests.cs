using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Xunit;
using static AppLogging.Hosting.Tests.TestApp;

namespace AppLogging.Hosting.Tests;

// Instrumentation listens to the whole process, so the host of a test running at the same time would record an
// exception on these spans once more. An application has only one.
[CollectionDefinition(nameof(ExceptionSpanTests), DisableParallelization = true)]
public sealed class ExceptionSpanCollection;

[Collection(nameof(ExceptionSpanTests))]
public sealed class ExceptionSpanTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("no handler")]
    [InlineData("error page")]
    [InlineData("developer page")]
    [InlineData("IExceptionHandler")]
    public async Task Unhandled_exception_is_on_the_request_span_once(string handledBy)
    {
        var spans = new List<Activity>();
        var (app, _) = Create(builder =>
        {
            builder.Services.AddExceptionHandler<Handler>();
            builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
        });
        await using (app)
        {
            switch (handledBy)
            {
                case "error page":
                    app.UseExceptionHandler(new ExceptionHandlerOptions
                    {
                        ExceptionHandler = context => context.Response.WriteAsync("sorry"),
                    });
                    break;
                case "developer page":
                    app.UseDeveloperExceptionPage();
                    break;
                case "IExceptionHandler":
                    app.UseExceptionHandler(_ => { });
                    break;
            }
            app.MapGet("/broken", string () => throw new InvalidOperationException("boom"));
            await app.StartAsync(Cancellation);

            var request = app.GetTestClient().GetAsync("/broken", Cancellation);
            if (handledBy == "no handler")
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => request);
            }
            else
            {
                await request;
            }
            await app.RequestCompleted();
            await Ended(spans, ActivityKind.Server);
        }

        AssertOneException(Assert.Single(spans, s => s.Kind == ActivityKind.Server), typeof(InvalidOperationException));
    }

    [Fact]
    public async Task Exception_answered_below_500_is_not_an_error_of_the_request_span()
    {
        var spans = new List<Activity>();
        var (app, _) = Create(builder =>
        {
            builder.Services.AddExceptionHandler<NotFoundHandler>();
            builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
        });
        await using (app)
        {
            app.UseExceptionHandler(_ => { });
            app.MapGet("/orders", string () => throw new KeyNotFoundException("no such order"));
            await app.StartAsync(Cancellation);
            await app.GetTestClient().GetAsync("/orders", Cancellation);
            await app.RequestCompleted();
            await Ended(spans, ActivityKind.Server);
        }

        var span = Assert.Single(spans, s => s.Kind == ActivityKind.Server);
        Assert.Equal(404, span.GetTagItem("http.response.status_code"));
        Assert.DoesNotContain(span.Events, e => e.Name == "exception");
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
    }

    [Fact]
    public async Task Failed_outgoing_call_is_on_the_client_span_once()
    {
        var spans = new List<Activity>();
        var (app, _) = Create(builder => builder.Services.ConfigureOpenTelemetryTracerProvider(
            tracing => tracing.AddInMemoryExporter(spans)));
        await using (app)
        {
            await app.StartAsync(Cancellation);
            using var client = new HttpClient();
            await Assert.ThrowsAsync<HttpRequestException>(
                () => client.GetAsync("http://127.0.0.1:9", Cancellation)); // nothing listens here
            await Ended(spans, ActivityKind.Client);
        }

        AssertOneException(Assert.Single(spans, s => s.Kind == ActivityKind.Client), typeof(HttpRequestException));
    }

    // A span ends a moment after the work it measures
    private static async Task Ended(List<Activity> spans, ActivityKind kind)
    {
        for (var i = 0; i < 500 && !spans.ToArray().Any(s => s.Kind == kind); i++)
        {
            await Task.Delay(10, Cancellation);
        }
    }

    private static void AssertOneException(Activity span, Type type)
    {
        var recorded = Assert.Single(span.Events, e => e.Name == "exception");
        Assert.Equal(type.FullName, recorded.Tags.Single(tag => tag.Key == "exception.type").Value);
    }

    private sealed class NotFoundHandler : IExceptionHandler
    {
        public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return ValueTask.FromResult(true);
        }
    }

    private sealed class Handler : IExceptionHandler
    {
        public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return ValueTask.FromResult(true);
        }
    }
}
