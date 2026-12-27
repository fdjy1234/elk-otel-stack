using System.Diagnostics;
using System.Web;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Instrumentation.AspNet;

[assembly: PreApplicationStartMethod(typeof(AppLogging.RequestLogModule), nameof(AppLogging.RequestLogModule.Register))]

namespace AppLogging
{
    /// <summary>Logs one line per request, and every unhandled exception.</summary>
    public sealed class RequestLogModule : IHttpModule
    {
        private static readonly object TimerKey = new object();

        /// <summary>Called by ASP.NET before Application_Start, so Web.config needs no module entries.</summary>
        public static void Register()
        {
            // This module first: its EndRequest must run before the other one ends the trace
            HttpApplication.RegisterModule(typeof(RequestLogModule));
            HttpApplication.RegisterModule(typeof(TelemetryHttpModule));
        }

        public void Init(HttpApplication application)
        {
            application.BeginRequest += (sender, e) =>
                ((HttpApplication)sender).Context.Items[TimerKey] = Stopwatch.StartNew();
            application.Error += (sender, e) => LogError(((HttpApplication)sender).Context);
            application.EndRequest += (sender, e) => LogRequest(((HttpApplication)sender).Context);
        }

        private static void LogError(HttpContext context)
        {
            var error = context.Error;
            if (error is HttpUnhandledException && error.InnerException != null)
            {
                error = error.InnerException; // Web Forms wraps what the page threw
            }

            // Missing pages are the caller's mistake, not a fault in the application
            var level = error is HttpException http && http.GetHttpCode() < 500 ? LogLevel.Warning : LogLevel.Error;
            AppLog.For<RequestLogModule>().Log(level, error, "Unhandled exception: {exception.message}", error.Message);
        }

        private static void LogRequest(HttpContext context)
        {
            // This handler only passes a URL without extension on, such as "/" to Default.aspx. The page logs
            // its own line with the real status; the one here is 200 even when the page failed.
            if (context.Handler?.GetType().FullName == "System.Web.Handlers.TransferRequestHandler")
            {
                return;
            }

            var seconds =(context.Items[TimerKey] as Stopwatch)?.Elapsed.TotalSeconds ?? 0;
            AppLog.For<RequestLogModule>().LogInformation(
                "{http.request.method} {url.path} responded {http.response.status_code} in {http.server.request.duration} s",
                context.Request.HttpMethod, context.Request.Path, context.Response.StatusCode, System.Math.Round(seconds, 4));
        }

        public void Dispose()
        {
        }
    }
}
