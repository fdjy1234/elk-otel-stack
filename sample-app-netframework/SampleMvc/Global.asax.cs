using System;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using AppLogging;

namespace SampleMvc
{
    public class Global : HttpApplication
    {
        protected void Application_Start(object sender, EventArgs e)
        {
            AppLog.Start();

            GlobalFilters.Filters.Add(new HandleErrorAttribute());
            GlobalFilters.Filters.UseAppLog();

            RouteTable.Routes.MapRoute("Default", "{controller}/{action}/{id}",
                new { controller = "Home", action = "Index", id = UrlParameter.Optional });
        }
    }
}
