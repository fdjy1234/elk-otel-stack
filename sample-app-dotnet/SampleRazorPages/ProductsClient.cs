namespace SampleRazorPages;

/// <summary>Reads the products of SampleApi. The call carries the trace.id on to the API's logs.</summary>
public sealed class ProductsClient(HttpClient http)
{
    public async Task<Product[]> ListAsync(CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<Product[]>("products", cancellationToken) ?? [];
}

public sealed record Product(string Name);
