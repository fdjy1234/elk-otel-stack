using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace AppLogging.Hosting;

/// <summary>
/// Adds the request and user fields to every log written while handling a request, and the app.* fields of the
/// scopes around any log. What the message itself names is left as it is.
/// </summary>
internal sealed class SharedFieldsProcessor(IHttpContextAccessor accessor, IExternalScopeProvider scopes)
    : BaseProcessor<LogRecord>
{
    // Runs on the thread that wrote the log, so the request and the scopes are that log's own
    public override void OnEnd(LogRecord record)
    {
        var shared = new Dictionary<string, object?>();
        AddScopeFields(shared);
        AddRequestFields(shared);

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

    private void AddRequestFields(Dictionary<string, object?> fields)
    {
        // null outside a request, and in work that goes on after its request has ended
        if (accessor.HttpContext is not { } context)
        {
            return;
        }

        try
        {
            fields["http.request.method"] = context.Request.Method;
            fields["url.path"] = RequestLogMiddleware.OriginalPath(context);
            if (context.Connection.RemoteIpAddress is { } address)
            {
                // A dual-mode socket gives IPv4 callers as ::ffff:10.0.0.5
                fields["client.address"] = (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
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
