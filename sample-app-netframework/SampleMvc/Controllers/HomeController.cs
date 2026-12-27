using System;
using System.Diagnostics;
using System.Web.Mvc;
using System.Web.Security;
using AppLogging;
using Microsoft.Extensions.Logging;

namespace SampleMvc.Controllers
{
    public class HomeController : Controller
    {
        private static readonly ILogger Log = AppLog.For<HomeController>();

        public ActionResult Index() => View();

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult Create()
        {
            var orderId = "A" + new Random().Next(1000, 9999);
            Log.LogInformation("Order {app.order_id} created with {app.item_count} items", orderId, 3);
            return Result("已建立訂單 " + orderId);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult LowStock()
        {
            Log.LogWarning("Product {app.product_id} is low on stock: {app.stock_left} left", "P-42", 2);
            return Result("已記錄庫存警告");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult Fail()
        {
            // Not caught here on purpose: HandleErrorAttribute shows the error page, AppLogging records it
            throw new InvalidOperationException("Payment gateway rejected the request");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SignIn()
        {
            FormsAuthentication.SetAuthCookie("demo.user", false);
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public ActionResult SignOut()
        {
            FormsAuthentication.SignOut();
            return RedirectToAction("Index");
        }

        private ActionResult Result(string text)
        {
            ViewBag.Result = text + "，trace.id：" + Activity.Current?.TraceId;
            return View("Index");
        }
    }
}
