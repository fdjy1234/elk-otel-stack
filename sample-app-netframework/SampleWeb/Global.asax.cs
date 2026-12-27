using System;
using System.Web;
using System.Web.Http;
using AppLogging;

namespace SampleWeb
{
    public class Global : HttpApplication
    {
        protected void Application_Start(object sender, EventArgs e)
        {
            AppLog.Start();

            // Only for applications with Web API controllers
            GlobalConfiguration.Configure(config =>
            {
                config.UseAppLog();
                config.MapHttpAttributeRoutes();
            });
        }
    }
}
