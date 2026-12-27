using AppLogging.Hosting;
using Microsoft.AspNetCore.Authentication.Cookies;
using SampleRazorPages;

var builder = WebApplication.CreateBuilder(args);

// Logs, traces and metrics (settings: the AppLog section of appsettings.json)
builder.AddAppLog();

builder.Services.AddRazorPages();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
builder.Services.AddHealthChecks();
builder.Services.AddHttpClient<ProductsClient>(client =>
    client.BaseAddress = new Uri(builder.Configuration["SampleApi:BaseUrl"] ?? "http://localhost:8080"));

var app = builder.Build();

// In Development the developer exception page is shown instead
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseAuthentication();
app.MapHealthChecks("/health");
app.MapRazorPages();

app.Run();
