using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AppLogging.Hosting;

/// <summary>
/// The server (Kestrel, or IIS in-process) logs every exception that leaves the application, also the one
/// RequestLogMiddleware has just dealt with. This logger sends nothing: it looks at each server error just before
/// the OpenTelemetry logger gets it, whose filter then asks here whether to drop it. A filter alone is not given
/// the exception.
/// </summary>
internal sealed class ServerDuplicateLog : ILoggerProvider, ILogger
{
    public static readonly string[] Categories =
    [
        "Microsoft.AspNetCore.Server.Kestrel",
        "Microsoft.AspNetCore.Server.IIS.Core.IISHttpServer",
    ];

    private static readonly HttpContextAccessor Accessor = new();

    // Both loggers are called one after the other on the thread that writes the log
    [ThreadStatic]
    private static bool duplicate;

    /// <summary>For the OpenTelemetry logger's filter on the server's categories.</summary>
    public static bool IsDuplicate(LogLevel level) => level >= LogLevel.Error && duplicate;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        duplicate = false;
        if (exception != null && Accessor.HttpContext is { } context)
        {
            duplicate = RequestLogMiddleware.HasHandled(context, exception);
            if (!duplicate)
            {
                // The middleware may get this one again, wrapped by the server
                RequestLogMiddleware.NoteServerReport(context, exception);
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => this;

    public bool IsEnabled(LogLevel logLevel) => true;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public void Dispose()
    {
    }
}
