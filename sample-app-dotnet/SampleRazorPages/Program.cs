using AppLogging.Hosting;
using Microsoft.AspNetCore.Authentication.Cookies;
using SampleRazorPages;

var builder = WebApplication.CreateBuilder(args);

// Logs, traces and metrics (settings: the AppLog section of appsettings.json)
builder.AddAppLog();

builder.Services.AddRazorPages();
// The cookie is protected with the data protection keys. A real deployment must keep those outside the container
// (PersistKeysTo...), otherwise every restart signs everyone out.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
builder.Services.AddHealthChecks();
builder.Services.AddHttpClient<ProductsClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["SampleApi:BaseUrl"] ?? "http://localhost:8080");
    client.Timeout = TimeSpan.FromSeconds(10); // the default is 100 s, too long to keep a visitor waiting
});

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
