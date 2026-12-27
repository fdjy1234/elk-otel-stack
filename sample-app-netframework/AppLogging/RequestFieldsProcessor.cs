using System.Collections.Generic;
using System.Web;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace AppLogging
{
    /// <summary>Adds the shared request and user fields to every log written while handling a request.</summary>
    internal sealed class RequestFieldsProcessor : BaseProcessor<LogRecord>
    {
        // Runs on the thread that wrote the log, so HttpContext.Current is that request
        public override void OnEnd(LogRecord record)
        {
            var context = HttpContext.Current;
            if (context == null)
            {
                return;
            }

            HttpRequest request;
            try
            {
                request = context.Request;
            }
            catch (HttpException) // Application_Start has a context but no request
            {
                return;
            }

            var fields = new List<KeyValuePair<string, object>>();
            if (record.Attributes != null)
            {
                fields.AddRange(record.Attributes);
            }
            Add(fields, "http.request.method", request.HttpMethod);
            Add(fields, "url.path", request.Path); // without the query string, which can hold personal data
            Add(fields, "client.address", request.UserHostAddress);
            if (context.User?.Identity?.IsAuthenticated == true)
            {
                Add(fields, "user.id", context.User.Identity.Name);
            }
            record.Attributes = fields;
        }

        private static void Add(List<KeyValuePair<string, object>> fields, string name, object value)
        {
            if (!fields.Exists(field => field.Key == name))
            {
                fields.Add(new KeyValuePair<string, object>(name, value));
            }
        }
    }
}
