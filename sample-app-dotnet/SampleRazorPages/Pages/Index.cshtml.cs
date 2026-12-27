using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SampleRazorPages.Pages;

public class IndexModel(ProductsClient products, ILogger<IndexModel> logger) : PageModel
{
    public string? Result { get; private set; }

    // For demonstration only: anyone gets in as demo.user, without a password
    public async Task<IActionResult> OnPostSignInAsync()
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "demo.user")], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(new ClaimsPrincipal(identity));
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSignOutAsync()
    {
        await HttpContext.SignOutAsync();
        return RedirectToPage();
    }

    public void OnPostCreateOrder()
    {
        var orderId = "A" + Random.Shared.Next(1000, 9999);
        logger.LogInformation("Order {app.order_id} created with {app.item_count} items", orderId, 3);
        Result = "已建立訂單 " + orderId;
    }

    public void OnPostLowStock()
    {
        logger.LogWarning("Product {app.product_id} is low on stock: {app.stock_left} left", "P-42", 2);
        Result = "已記錄庫存警告";
    }

    public async Task OnPostFindProductsAsync(CancellationToken cancellationToken)
    {
        var found = await products.ListAsync(cancellationToken);
        logger.LogInformation("Found {app.item_count} products", found.Length);
        Result = $"找到 {found.Length} 項商品：{string.Join('、', found.Select(product => product.Name))}";
    }

    // Not caught here on purpose: AppLogging records it
    public void OnPostFail() => throw new InvalidOperationException("Payment gateway rejected the request");
}
