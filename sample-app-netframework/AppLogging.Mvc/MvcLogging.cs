using System.Web.Mvc;
using Microsoft.Extensions.Logging;

namespace AppLogging
{
    public static class MvcLogging
    {
        /// <summary>
        /// Logs exceptions that a filter such as HandleErrorAttribute turns into an error page.
        /// Those never reach Application_Error or <see cref="RequestLogModule"/>.
        /// </summary>
        public static void UseAppLog(this GlobalFilterCollection filters) =>
            // MVC runs exception filters from the highest order to the lowest, so this one runs last
            filters.Add(new Filter(), int.MinValue);

        private sealed class Filter : IExceptionFilter
        {
            public void OnException(ExceptionContext context)
            {
                // Not handled means it goes on to RequestLogModule, which logs it
                if (context.ExceptionHandled)
                {
                    AppLog.For<Filter>().LogError(context.Exception, "Unhandled exception: {exception.message}", context.Exception.Message);
                }
            }
        }
    }
}
