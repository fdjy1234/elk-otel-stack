using System.Web.Http;
using System.Web.Http.ExceptionHandling;
using Microsoft.Extensions.Logging;

namespace AppLogging
{
    public static class WebApiLogging
    {
        /// <summary>
        /// Logs unhandled exceptions from Web API controllers. Web API turns them into a 500 response
        /// itself, so they never reach Application_Error or <see cref="RequestLogModule"/>.
        /// </summary>
        public static void UseAppLog(this HttpConfiguration config) =>
            config.Services.Add(typeof(IExceptionLogger), new Logger());

        private sealed class Logger : ExceptionLogger
        {
            public override void Log(ExceptionLoggerContext context) =>
                AppLog.For<Logger>().LogError(context.Exception, "Unhandled exception: {exception.message}", context.Exception.Message);
        }
    }
}
