using System;
using System.Diagnostics;
using System.Web.Security;
using System.Web.UI;
using AppLogging;
using Microsoft.Extensions.Logging;

namespace SampleWeb
{
    public partial class DefaultPage : Page
    {
        private static readonly ILogger Log = AppLog.For<DefaultPage>();

        protected void Page_Load(object sender, EventArgs e)
        {
            CurrentUser.Text = User.Identity.IsAuthenticated ? User.Identity.Name : "（未登入）";
        }

        protected void Create_Click(object sender, EventArgs e)
        {
            var orderId = "A" + new Random().Next(1000, 9999);
            Log.LogInformation("Order {app.order_id} created with {app.item_count} items", orderId, 3);
            ShowResult("已建立訂單 " + orderId);
        }

        protected void LowStock_Click(object sender, EventArgs e)
        {
            Log.LogWarning("Product {app.product_id} is low on stock: {app.stock_left} left", "P-42", 2);
            ShowResult("已記錄庫存警告");
        }

        protected void Fail_Click(object sender, EventArgs e)
        {
            // Not caught here on purpose: AppLogging records it
            throw new InvalidOperationException("Payment gateway rejected the request");
        }

        protected void SignIn_Click(object sender, EventArgs e)
        {
            FormsAuthentication.SetAuthCookie("demo.user", false);
            Response.Redirect("~/");
        }

        protected void SignOut_Click(object sender, EventArgs e)
        {
            FormsAuthentication.SignOut();
            Response.Redirect("~/");
        }

        private void ShowResult(string text)
        {
            Result.Text = text + "，trace.id：" + Activity.Current?.TraceId;
        }
    }
}
