using System;
using AppLogging;
using Microsoft.Extensions.Logging;

namespace SampleWorker
{
    /// <summary>The work itself. It does not know whether the service or the task scheduler runs it.</summary>
    internal static class OrderJobs
    {
        private static readonly ILogger Log = AppLog.For(typeof(OrderJobs));

        public static void SyncOrders()
        {
            foreach (var orderId in new[] { "A1001", "A1002" })
            {
                Log.LogInformation("Order {app.order_id} synchronized", orderId);
            }
            Log.LogWarning("Order {app.order_id} skipped: {app.reason}", "A1003", "no delivery address");
        }

        // Not caught here on purpose: AppLog.RunJob records it
        public static void ImportPrices() => throw new TimeoutException("Price server did not respond");
    }
}
