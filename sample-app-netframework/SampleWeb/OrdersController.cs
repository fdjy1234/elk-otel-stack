using System;
using System.Web.Http;
using AppLogging;
using Microsoft.Extensions.Logging;

namespace SampleWeb
{
    [RoutePrefix("api/orders")]
    public class OrdersController : ApiController
    {
        private static readonly ILogger Log = AppLog.For<OrdersController>();

        [HttpGet, Route("{id}")]
        public IHttpActionResult Get(string id)
        {
            switch (id)
            {
                case "missing":
                    Log.LogWarning("Order {app.order_id} not found", id);
                    return NotFound();
                case "broken":
                    // Not caught here on purpose: AppLogging records it
                    throw new TimeoutException("Order database did not respond");
                default:
                    Log.LogInformation("Order {app.order_id} viewed", id);
                    return Ok(new { id, status = "shipped" });
            }
        }
    }
}
