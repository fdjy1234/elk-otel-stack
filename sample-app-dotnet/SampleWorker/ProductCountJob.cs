namespace SampleWorker;

/// <summary>The work itself: the same for the long-running service and for a single run.</summary>
public sealed class ProductCountJob(ProductsClient products, ILogger<ProductCountJob> logger)
{
    public const string Name = "product-count";

    public async Task RunAsync(CancellationToken cancellationToken, bool simulateFailure = false)
    {
        if (simulateFailure)
        {
            throw new InvalidOperationException("Simulated job failure");
        }

        var found = await products.ListAsync(cancellationToken);
        logger.LogInformation("Found {app.item_count} products", found.Length);
    }
}
