using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace AppLogging.Hosting;

/// <summary>
/// Adds the request and user fields to every log written while handling a request, the page and user fields to
/// every log written in a Blazor circuit, and the app.* fields of the scopes around any log. What the message
/// itself names is left as it is.
/// </summary>
internal sealed class SharedFieldsProcessor(IHttpContextAccessor accessor, IExternalScopeProvider scopes)
    : BaseProcessor<LogRecord>
{
    private const string CircuitHostCategory = "Microsoft.AspNetCore.Components.Server.Circuits.CircuitHost";

    // Runs on the thread that wrote the log, so the request and the scopes are that log's own
    public override void OnEnd(LogRecord record)
    {
        var shared = new Dictionary<string, object?>();
        AddScopeFields(shared);
        if (CircuitFields.Current.Value is { } circuit)
        {
            AddCircuitFields(shared, circuit);
            if (CircuitFields.Event.Value is { } activity)
            {
                ConnectToEvent(record, activity);
            }
        }
        else
        {
            AddRequestFields(shared);
        }

        // Each name once, and what the message says comes first
        var fields = new List<KeyValuePair<string, object?>>();
        var names = new HashSet<string>();
        foreach (var field in (record.Attributes ?? []).Concat(shared))
        {
            if (names.Add(field.Key))
            {
                fields.Add(field);
            }
        }
        record.Attributes = fields;
    }

    // Outer scopes come first, so an inner one wins. Only app.* is ours; ASP.NET Core adds scopes of its own.
    private void AddScopeFields(Dictionary<string, object?> fields) =>
        scopes.ForEachScope(
            static (scope, fields) =>
            {
                if (scope is IEnumerable<KeyValuePair<string, object?>> values)
                {
                    foreach (var (name, value) in values)
                    {
                        if (name.StartsWith("app.", StringComparison.Ordinal))
                        {
                            fields[name] = value;
                        }
                    }
                }
            },
            fields);

    // Neither a method nor a client address: there is no request behind what happens in a circuit
    private static void AddCircuitFields(Dictionary<string, object?> fields, CircuitFields circuit)
    {
        if (circuit.Path is { } path)
        {
            fields["url.path"] = path;
        }
        if (circuit.UserId is { } user)
        {
            fields["user.id"] = user;
        }
    }

    private static void ConnectToEvent(LogRecord record, Activity activity)
    {
        // Once the event's activity has ended, that of the SignalR call which brought the event is current again,
        // if there is one. Any other was started by the event's handler, and is right.
        if (Activity.Current is null or { Source.Name: "Microsoft.AspNetCore.SignalR.Server" })
        {
            record.TraceId = activity.TraceId;
            record.SpanId = activity.SpanId;
            record.TraceFlags = activity.ActivityTraceFlags;
        }

        // For the platform's error view, as with requests and jobs. Blazor gives the exception to its log only,
        // after the activity has ended; the exporter sends activities in batches, so it is still in time.
        if (record is { CategoryName: CircuitHostCategory, LogLevel: LogLevel.Error, Exception: { } error }
            && !activity.Events.Any(e => e.Name == "exception"))
        {
            activity.AddException(error);
        }
    }

    private void AddRequestFields(Dictionary<string, object?> fields)
    {
        // null outside a request, and in work that goes on after its request has ended
        if (accessor.HttpContext is not { } context)
        {
            return;
        }

        try
        {
            if (CircuitFields.ClosingIn(context) is { } circuit)
            {
                AddCircuitFields(fields, circuit);
                return;
            }
            // What a circuit does outside its events must not look like a request for a page called /_blazor
            if (!RequestLogMiddleware.IsCircuitConnection(context))
            {
                fields["http.request.method"] = context.Request.Method;
                fields["url.path"] = RequestLogMiddleware.OriginalPath(context);
                if (context.Connection.RemoteIpAddress is { } address)
                {
                    // A dual-mode socket gives IPv4 callers as ::ffff:10.0.0.5
                    fields["client.address"] =
                        (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
                }
            }
            if (context.User.Identity is { IsAuthenticated: true, Name: { } user })
            {
                fields["user.id"] = user;
            }
        }
        catch (Exception)
        {
            // The request ended while another thread was writing this log. How that fails varies, and logging
            // must never throw into the application.
        }
    }
}
