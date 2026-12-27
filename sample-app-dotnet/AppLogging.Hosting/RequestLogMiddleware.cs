using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.Logging;

namespace AppLogging.Hosting;

/// <summary>Logs one line per request, and every unhandled exception.</summary>
internal sealed class RequestLogMiddleware(RequestDelegate next, ILogger<RequestLogMiddleware> logger)
{
    private static readonly object PathKey = new();
    private static readonly object HandledKey = new();
    private static readonly object ReportedKey = new();

    // Below this are the connections of Blazor's circuits
    private static readonly PathString CircuitPath = "/_blazor";

    // Health checks. Exactly these: an application can have pages of its own below /health
    private static readonly PathString[] HealthPaths = ["/health", "/health/live", "/health/ready"];

    // What Blazor needs for itself, with everything below
    private static readonly PathString[] BlazorPaths = [CircuitPath, "/_framework"];

    public static bool IsQuiet(PathString path) =>
        HealthPaths.Contains(new PathString(path.Value?.TrimEnd('/'))) || BlazorPaths.Any(quiet => path.StartsWithSegments(quiet));

    /// <summary>Whether this request is a circuit's own connection, and so not about any page.</summary>
    public static bool IsCircuitConnection(HttpContext context) =>
        context.Request.Path.StartsWithSegments(CircuitPath);

    /// <summary>The path that was asked for, even after the request was passed on to an error page.</summary>
    public static string OriginalPath(HttpContext context) =>
        context.Items.TryGetValue(PathKey, out var path) ? (string)path! : FullPath(context.Request);

    // Without the query string, which can hold personal data
    private static string FullPath(HttpRequest request) => request.PathBase.Add(request.Path).Value ?? "";

    /// <summary>Whether this exception has left the pipeline through here, logged or meant not to be.</summary>
    public static bool HasHandled(HttpContext context, Exception exception) =>
        context.Items.TryGetValue(HandledKey, out var handled) && ReferenceEquals(handled, exception);

    /// <summary>Records that the server has logged this exception while the request was still being handled.</summary>
    public static void NoteServerReport(HttpContext context, Exception exception) =>
        context.Items[ReportedKey] = exception;

    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        var quiet = IsQuiet(context.Request.Path);
        context.Items[PathKey] = FullPath(context.Request);

        try
        {
            await next(context);
        }
        catch (Exception e)
        {
            // A caller that goes away cancels what was being done for it, which is no fault of the application.
            // 499 is what ASP.NET Core's own error handlers answer then.
            var gone = e is OperationCanceledException or IOException && context.RequestAborted.IsCancellationRequested;
            if (!gone)
            {
                LogError(context, e);
            }
            context.Items[HandledKey] = e; // the server is about to see it too
            if (!quiet)
            {
                // What the caller gets: once the response has started its status is out. Otherwise the server
                // answers with the status a bad request carries, and with 500 for anything else.
                var status = context.Response.HasStarted ? context.Response.StatusCode
                    : gone ? StatusCodes.Status499ClientClosedRequest
                    : (e as BadHttpRequestException)?.StatusCode ?? StatusCodes.Status500InternalServerError;
                LogRequest(context, status, started);
            }
            throw;
        }

        // An error page or an IExceptionHandler has answered the request
        if (context.Features.Get<IExceptionHandlerFeature>()?.Error is { } error)
        {
            if (IsExpected(context))
            {
                Log(LogLevel.Warning, error, static (_, e) => "Handled exception: " + e!.Message);
            }
            else
            {
                LogError(context, error);
                RecordOnSpan(context, error);
            }
        }
        // A static file is known by its endpoint; an extension in the path would not tell
        if (!quiet && context.GetEndpoint()?.Metadata.GetMetadata<StaticAssetDescriptor>() is null)
        {
            // Only then is the status final: the server still has to start the response, and can fail to
            context.Response.OnCompleted(() =>
            {
                LogRequest(context, context.Response.StatusCode, started);
                return Task.CompletedTask;
            });
        }
    }

    // The application turned the exception into an answer such as 404, usually in an IExceptionHandler: no fault. Only
    // 4xx says so; some applications answer real failures with 200 or a redirect. An error page is for faults,
    // whatever its status. It is known by its endpoint: the exception handler clears that of the request that failed,
    // and only passing the request on to a page sets a new one.
    private static bool IsExpected(HttpContext context) =>
        context.Response.StatusCode is >= 400 and < 500 && context.GetEndpoint() is null;

    // The tracing instrumentation records only what nothing handled. The developer exception page is both: it
    // answers the request, and reports the exception as unhandled, so that one is on the span already.
    private static void RecordOnSpan(HttpContext context, Exception error)
    {
        if (context.Features.Get<IHttpActivityFeature>()?.Activity is { } activity
            && !activity.Events.Any(e => e.Name == "exception"))
        {
            activity.AddException(error);
        }
    }

    // A server that fails to start the response logs why, then throws this wrapper at the application
    private static bool WrapsServerReport(HttpContext context, Exception error) =>
        error is ObjectDisposedException { InnerException: { } inner }
        && context.Items.TryGetValue(ReportedKey, out var reported)
        && (ReferenceEquals(inner, reported)
            || inner is AggregateException all && all.InnerExceptions.Any(e => ReferenceEquals(e, reported)));

    // The exception's message is not a field of the log: the exporter already sends it as exception.message
    private void LogError(HttpContext context, Exception error)
    {
        if (WrapsServerReport(context, error))
        {
            return;
        }

        // A bad request is the caller's mistake, not a fault in the application
        var level = error is BadHttpRequestException { StatusCode: < 500 } ? LogLevel.Warning : LogLevel.Error;
        Log(level, error, static (_, e) => "Unhandled exception: " + e!.Message);
    }

    private void Log(
        LogLevel level, Exception error, Func<IReadOnlyList<KeyValuePair<string, object?>>, Exception?, string> message) =>
        logger.Log(level, default, [], error, message);

    private void LogRequest(HttpContext context, int status, long started) =>
        logger.LogInformation(
            "{http.request.method} {url.path} responded {http.response.status_code} in {http.server.request.duration} s",
            context.Request.Method, OriginalPath(context), status,
            Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds, 4));
}

/// <summary>Puts the middleware in front of the application's own, so that the application needs no code.</summary>
internal sealed class RequestLogStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseMiddleware<RequestLogMiddleware>();
        next(app);
    };
}
