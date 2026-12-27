using System.Security.Claims;
using AppLogging.Hosting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using SampleBlazor;
using SampleBlazor.Components;

var builder = WebApplication.CreateBuilder(args);

// Logs, traces and metrics (settings: the AppLog section of appsettings.json)
builder.AddAppLog();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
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

app.UseAuthentication();
app.UseAntiforgery();
app.MapHealthChecks("/health");
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// Ordinary forms post to these: a cookie can only be set by a response, and a button's event has none
var account = app.MapGroup("").WithMetadata(new RequireAntiforgeryTokenAttribute());
// UseAntiforgery only checks the token; without form parameters nothing else acts on the outcome
account.AddEndpointFilter(async (context, next) =>
    context.HttpContext.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: true }
        ? await next(context)
        : Results.BadRequest());
// For demonstration only: anyone gets in as demo.user, without a password
account.MapPost("/sign-in", () => Results.SignIn(
    new ClaimsPrincipal(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "demo.user")], CookieAuthenticationDefaults.AuthenticationScheme)),
    new AuthenticationProperties { RedirectUri = "/" }));
account.MapPost("/sign-out", () => Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }));

app.Run();
