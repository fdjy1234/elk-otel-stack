using System.Diagnostics;
using System.Diagnostics.Metrics;
using AppLogging.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Logs, traces and metrics (settings: the AppLog section of appsettings.json)
// ---------------------------------------------------------------------------
builder.AddAppLog();

var serviceName = builder.Configuration["AppLog:ServiceName"]!;
var serviceVersion = "1.0.0";

// Custom ActivitySource and Meter
var activitySource = new ActivitySource(serviceName, serviceVersion);
var meter = new Meter(serviceName, serviceVersion);

// Custom metrics
var requestCounter = meter.CreateCounter<long>("api.requests.count", "requests", "Total API requests");
var activeRequests = meter.CreateUpDownCounter<long>("api.requests.active", "requests", "Active requests");
var requestDuration = meter.CreateHistogram<double>("api.request.duration", "ms", "Request duration");
var itemsGauge = meter.CreateObservableGauge("api.items.count", () => ProductStore.Products.Count, "items", "Number of items in store");

// The package does not know about these
builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource(serviceName));
builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(serviceName));

// Health checks
builder.Services.AddHealthChecks();

var app = builder.Build();

var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SampleApi");

// ---------------------------------------------------------------------------
// Middleware
// ---------------------------------------------------------------------------
app.UseHealthChecks("/health");

// ---------------------------------------------------------------------------
// API Endpoints
// ---------------------------------------------------------------------------

// GET / - Service info
app.MapGet("/", () => new
{
    service = serviceName,
    version = serviceVersion,
    timestamp = DateTime.UtcNow,
    endpoints = new[]
    {
        "GET  /                    - Service info",
        "GET  /health              - Health check",
        "GET  /weatherforecast     - Random weather data",
        "GET  /products            - List products",
        "POST /products            - Add product",
        "GET  /products/{id}       - Get product by ID",
        "GET  /slow                - Simulated slow endpoint",
        "GET  /error               - Simulated error",
        "GET  /chain               - Chained internal calls",
    }
}).WithName("ServiceInfo").WithTags("info");

// GET /weatherforecast - Weather forecast with custom span
app.MapGet("/weatherforecast", () =>
{
    using var activity = activitySource.StartActivity("GenerateWeatherForecast");
    requestCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "weatherforecast"));

    var summaries = new[] { "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching" };

    activity?.SetTag("forecast.days", 5);

    var forecast = Enumerable.Range(1, 5).Select(index =>
    {
        var tempC = Random.Shared.Next(-20, 55);
        return new WeatherForecast(
            DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
            tempC,
            summaries[Random.Shared.Next(summaries.Length)]
        );
    }).ToArray();

    activity?.SetTag("forecast.count", forecast.Length);
    logger.LogInformation("Generated {app.item_count} weather forecasts", forecast.Length);

    return Results.Ok(forecast);
}).WithName("GetWeatherForecast").WithTags("weather");

// GET /products - List all products
app.MapGet("/products", () =>
{
    using var activity = activitySource.StartActivity("ListProducts");
    requestCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "products"));

    activity?.SetTag("products.count", ProductStore.Products.Count);
    logger.LogInformation("Listing {app.item_count} products", ProductStore.Products.Count);

    return Results.Ok(ProductStore.Products.Values.ToList());
}).WithName("GetProducts").WithTags("products");

// POST /products - Create a new product
app.MapPost("/products", (ProductRequest request) =>
{
    using var activity = activitySource.StartActivity("CreateProduct");
    requestCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "products.create"));

    var id = ProductStore.NextId++;
    var product = new Product(id, request.Name, request.Price, DateTime.UtcNow);
    ProductStore.Products[id] = product;

    activity?.SetTag("product.id", id);
    activity?.SetTag("product.name", request.Name);
    activity?.AddEvent(new ActivityEvent("ProductCreated", tags: new ActivityTagsCollection
    {
        { "product.id", id },
        { "product.name", request.Name },
    }));

    logger.LogInformation("Created product {app.product_id}: {app.product_name} (${app.price})", id.ToString(), request.Name, request.Price);

    return Results.Created($"/products/{id}", product);
}).WithName("CreateProduct").WithTags("products");

// GET /products/{id} - Get product by ID
app.MapGet("/products/{id:int}", (int id) =>
{
    using var activity = activitySource.StartActivity("GetProduct");
    requestCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "products.get"));
    activity?.SetTag("product.id", id);

    if (ProductStore.Products.TryGetValue(id, out var product))
    {
        logger.LogInformation("Found product {app.product_id}: {app.product_name}", id.ToString(), product.Name);
        return Results.Ok(product);
    }

    activity?.SetStatus(ActivityStatusCode.Error, $"Product {id} not found");
    logger.LogWarning("Product {app.product_id} not found", id.ToString());
    return Results.NotFound(new { error = "Product not found", id });
}).WithName("GetProduct").WithTags("products");

// GET /slow - Simulated slow endpoint
app.MapGet("/slow", async () =>
{
    using var activity = activitySource.StartActivity("SlowOperation");
    requestCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "slow"));
    activeRequests.Add(1);

    var sw = Stopwatch.StartNew();

    var delayMs = Random.Shared.Next(500, 3000);
    activity?.SetTag("delay.ms", delayMs);
    logger.LogInformation("Starting slow operation with {app.delay_ms}ms delay", delayMs);

    // Simulate multi-step processing
    using (var step1 = activitySource.StartActivity("DatabaseQuery"))
    {
        step1?.SetTag("db.system", "postgresql");
        step1?.SetTag("db.statement", "SELECT * FROM orders WHERE status = 'pending'");
        await Task.Delay(delayMs / 3);
        step1?.AddEvent(new ActivityEvent("QueryCompleted", tags: new ActivityTagsCollection
        {
            { "db.rows_affected", Random.Shared.Next(10, 100) }
        }));
    }

    using (var step2 = activitySource.StartActivity("ExternalApiCall"))
    {
        step2?.SetTag("http.method", "GET");
        step2?.SetTag("http.url", "https://api.example.com/data");
        await Task.Delay(delayMs / 3);
    }

    using (var step3 = activitySource.StartActivity("DataProcessing"))
    {
        step3?.SetTag("processing.items", Random.Shared.Next(50, 500));
        await Task.Delay(delayMs / 3);
    }

    sw.Stop();
    requestDuration.Record(sw.ElapsedMilliseconds, new KeyValuePair<string, object?>("endpoint", "slow"));
    activeRequests.Add(-1);

    logger.LogInformation("Slow operation completed in {app.elapsed_ms}ms", sw.ElapsedMilliseconds);

    return Results.Ok(new
    {
        message = "Slow operation completed",
        duration_ms = sw.ElapsedMilliseconds,
        steps = new[] { "DatabaseQuery", "ExternalApiCall", "DataProcessing" }
    });
}).WithName("SlowOperation").WithTags("demo");

// GET /error - Simulated error endpoint
app.MapGet("/error", () =>
{
    using var activity = activitySource.StartActivity("ErrorOperation");
    requestCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "error"));

    var errorType = Random.Shared.Next(3);
    try
    {
        switch (errorType)
        {
            case 0:
                throw new InvalidOperationException("Simulated business logic error");
            case 1:
                throw new TimeoutException("Simulated timeout connecting to database");
            default:
                throw new HttpRequestException("Simulated external service unavailable");
        }
    }
    catch (Exception ex)
    {
        activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
        activity?.AddException(ex);
        logger.LogError(ex, "Error in endpoint: {app.error_type}", ex.GetType().Name);

        return Results.Problem(
            detail: ex.Message,
            statusCode: 500,
            title: ex.GetType().Name
        );
    }
}).WithName("SimulateError").WithTags("demo");

// GET /chain - Chained internal HTTP calls
app.MapGet("/chain", async (HttpContext ctx) =>
{
    using var activity = activitySource.StartActivity("ChainedOperation");
    requestCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "chain"));

    var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
    using var httpClient = new HttpClient();

    logger.LogInformation("Starting chained calls");

    // Chain: /chain -> /weatherforecast -> /products
    using (var step1 = activitySource.StartActivity("ChainStep1_Weather"))
    {
        var response = await httpClient.GetStringAsync($"{baseUrl}/weatherforecast");
        step1?.SetTag("response.length", response.Length);
    }

    using (var step2 = activitySource.StartActivity("ChainStep2_Products"))
    {
        var response = await httpClient.GetStringAsync($"{baseUrl}/products");
        step2?.SetTag("response.length", response.Length);
    }

    logger.LogInformation("Chained calls completed successfully");

    return Results.Ok(new
    {
        message = "Chained calls completed",
        calls = new[] { "/weatherforecast", "/products" }
    });
}).WithName("ChainedCalls").WithTags("demo");

// ---------------------------------------------------------------------------
// Seed initial data
// ---------------------------------------------------------------------------
ProductStore.Products[1] = new Product(1, "Laptop", 999.99m, DateTime.UtcNow);
ProductStore.Products[2] = new Product(2, "Mouse", 29.99m, DateTime.UtcNow);
ProductStore.Products[3] = new Product(3, "Keyboard", 79.99m, DateTime.UtcNow);
ProductStore.NextId = 4;

logger.LogInformation("Application started");

app.Run();

// ---------------------------------------------------------------------------
// Models
// ---------------------------------------------------------------------------
record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
{
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
}

record Product(int Id, string Name, decimal Price, DateTime CreatedAt);
record ProductRequest(string Name, decimal Price);

static class ProductStore
{
    public static readonly Dictionary<int, Product> Products = new();
    public static int NextId = 1;
}
