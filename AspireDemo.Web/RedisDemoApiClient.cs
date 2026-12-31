using System.Net;

namespace AspireDemo.Web;

public class RedisDemoApiClient(HttpClient httpClient)
{
    public async Task<ProductSummary[]> GetProductsAsync(CancellationToken cancellationToken = default)
    {
        return await httpClient.GetFromJsonAsync<ProductSummary[]>("/products", cancellationToken) ?? [];
    }

    public async Task<CachedProductResponse?> GetProductAsync(int id, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetAsync($"/products/{id}", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await response.Content.ReadFromJsonAsync<CachedProductResponse>(cancellationToken: cancellationToken);
    }

    public async Task InvalidateProductCacheAsync(int id, CancellationToken cancellationToken = default)
    {
        await httpClient.DeleteAsync($"/products/{id}/cache", cancellationToken);
    }

    public async Task<CounterResponse> GetCounterAsync(CancellationToken cancellationToken = default)
    {
        return await httpClient.GetFromJsonAsync<CounterResponse>("/redis/counter", cancellationToken)
            ?? new CounterResponse("demo:distributed-counter", 0);
    }

    public async Task<CounterResponse> IncrementCounterAsync(CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsync("/redis/counter/increment", content: null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CounterResponse>(cancellationToken: cancellationToken)
            ?? new CounterResponse("demo:distributed-counter", 0);
    }

    public async Task<CounterResponse> ResetCounterAsync(CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsync("/redis/counter/reset", content: null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CounterResponse>(cancellationToken: cancellationToken)
            ?? new CounterResponse("demo:distributed-counter", 0);
    }

    public async Task<KeyValueResponse?> GetKeyValueAsync(string key, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.GetAsync($"/redis/kv/{Uri.EscapeDataString(key)}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<KeyValueResponse>(cancellationToken: cancellationToken);
    }

    public async Task<KeyValueResponse?> SetKeyValueAsync(string key, string value, int ttlSeconds = 60, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PutAsJsonAsync(
            $"/redis/kv/{Uri.EscapeDataString(key)}",
            new SetKeyValueRequest(value, ttlSeconds),
            cancellationToken);

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<KeyValueResponse>(cancellationToken: cancellationToken);
    }

    public async Task DeleteKeyValueAsync(string key, CancellationToken cancellationToken = default)
    {
        await httpClient.DeleteAsync($"/redis/kv/{Uri.EscapeDataString(key)}", cancellationToken);
    }
}

public record Product(int Id, string Name, decimal Price, string Category);

public record ProductSummary(int Id, string Name, string Category, bool IsCached, double? TtlSeconds);

public record CachedProductResponse(Product Product, string Source, long ElapsedMs, double? TtlSeconds, DateTimeOffset FetchedAtUtc);

public record CounterResponse(string Key, long Count);

public record SetKeyValueRequest(string Value, int? TtlSeconds = 60);

public record KeyValueResponse(string Key, string Value, double? TtlSeconds);
