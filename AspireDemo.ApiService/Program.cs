using System.Diagnostics;
using System.Text.Json;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

// Add service defaults & Aspire client integrations.
builder.AddServiceDefaults();
builder.AddRedisClient("cache");

// Add services to the container.
builder.Services.AddProblemDetails();

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

string[] summaries = ["Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"];

// Simulated product catalog ("database") to demonstrate the Redis cache-aside pattern.
Dictionary<int, Product> productDatabase = new()
{
    [1] = new(1, "Mechanical Keyboard", 129.99m, "Accessories"),
    [2] = new(2, "27-inch 4K Monitor", 449.00m, "Displays"),
    [3] = new(3, "Noise-Cancelling Headphones", 279.50m, "Audio"),
    [4] = new(4, "USB-C Docking Station", 189.00m, "Accessories"),
};

app.MapGet("/", () => "API service is running. Try /weatherforecast, /products, /redis/counter, or /redis/kv/{key}.");

app.MapGet("/weatherforecast", () =>
{
    var forecast = Enumerable.Range(1, 5).Select(index =>
        new WeatherForecast
        (
            DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
            Random.Shared.Next(-20, 55),
            summaries[Random.Shared.Next(summaries.Length)]
        ))
        .ToArray();
    return forecast;
})
.WithName("GetWeatherForecast");

// --- Redis Example 1: Cache-Aside Pattern ---

app.MapGet("/products", async (IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    var items = new List<ProductSummary>();

    foreach (var product in productDatabase.Values)
    {
        var cacheKey = $"product:{product.Id}";
        var ttl = await db.KeyTimeToLiveAsync(cacheKey);
        items.Add(new ProductSummary(
            product.Id,
            product.Name,
            product.Category,
            IsCached: ttl.HasValue,
            TtlSeconds: ttl.HasValue ? Math.Round(ttl.Value.TotalSeconds, 1) : null));
    }

    return Results.Ok(items);
})
.WithName("GetProducts");

app.MapGet("/products/{id:int}", async (int id, IConnectionMultiplexer redis, ILogger<Program> logger) =>
{
    var sw = Stopwatch.StartNew();
    var db = redis.GetDatabase();
    var cacheKey = $"product:{id}";

    var cachedJson = await db.StringGetAsync(cacheKey);
    if (cachedJson.HasValue)
    {
        var cachedProduct = JsonSerializer.Deserialize<Product>(cachedJson.ToString())!;
        var ttl = await db.KeyTimeToLiveAsync(cacheKey);
        sw.Stop();

        logger.LogInformation("Redis cache HIT for {CacheKey} in {ElapsedMs}ms", cacheKey, sw.ElapsedMilliseconds);
        return Results.Ok(new CachedProductResponse(
            cachedProduct,
            Source: "redis",
            ElapsedMs: sw.ElapsedMilliseconds,
            TtlSeconds: ttl.HasValue ? Math.Round(ttl.Value.TotalSeconds, 1) : null,
            FetchedAtUtc: DateTimeOffset.UtcNow));
    }

    if (!productDatabase.TryGetValue(id, out var product))
    {
        return Results.NotFound(new { error = $"Product {id} not found." });
    }

    // Simulate slow database query on cache miss
    await Task.Delay(400);

    var expiry = TimeSpan.FromSeconds(30);
    await db.StringSetAsync(cacheKey, JsonSerializer.Serialize(product), expiry);
    sw.Stop();

    logger.LogInformation("Redis cache MISS for {CacheKey}; loaded from database and cached for {TtlSeconds}s", cacheKey, expiry.TotalSeconds);
    return Results.Ok(new CachedProductResponse(
        product,
        Source: "database",
        ElapsedMs: sw.ElapsedMilliseconds,
        TtlSeconds: expiry.TotalSeconds,
        FetchedAtUtc: DateTimeOffset.UtcNow));
})
.WithName("GetProductById");

app.MapDelete("/products/{id:int}/cache", async (int id, IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    var removed = await db.KeyDeleteAsync($"product:{id}");
    return Results.Ok(new { key = $"product:{id}", invalidated = removed });
})
.WithName("InvalidateProductCache");

// --- Redis Example 2: Distributed Atomic Counter ---

const string CounterKey = "demo:distributed-counter";

app.MapGet("/redis/counter", async (IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    var value = await db.StringGetAsync(CounterKey);
    var count = value.HasValue && long.TryParse(value.ToString(), out var parsed) ? parsed : 0;
    return Results.Ok(new CounterResponse(CounterKey, count));
})
.WithName("GetRedisCounter");

app.MapPost("/redis/counter/increment", async (IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    var count = await db.StringIncrementAsync(CounterKey);
    return Results.Ok(new CounterResponse(CounterKey, count));
})
.WithName("IncrementRedisCounter");

app.MapPost("/redis/counter/reset", async (IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    await db.KeyDeleteAsync(CounterKey);
    return Results.Ok(new CounterResponse(CounterKey, 0));
})
.WithName("ResetRedisCounter");

// --- Redis Example 3: Key-Value Store with TTL ---

app.MapGet("/redis/kv/{key}", async (string key, IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    var redisKey = $"demo:kv:{key}";
    var value = await db.StringGetAsync(redisKey);

    if (!value.HasValue)
    {
        return Results.NotFound(new { key = redisKey, message = "Key not found or expired." });
    }

    var ttl = await db.KeyTimeToLiveAsync(redisKey);
    return Results.Ok(new KeyValueResponse(
        key,
        value.ToString(),
        ttl.HasValue ? Math.Round(ttl.Value.TotalSeconds, 1) : null));
})
.WithName("GetRedisKeyValue");

app.MapPut("/redis/kv/{key}", async (string key, SetKeyValueRequest request, IConnectionMultiplexer redis) =>
{
    if (string.IsNullOrWhiteSpace(request.Value))
    {
        return Results.BadRequest(new { error = "Value must not be empty." });
    }

    var ttlSeconds = Math.Clamp(request.TtlSeconds ?? 60, 1, 3600);
    var db = redis.GetDatabase();
    var redisKey = $"demo:kv:{key}";

    await db.StringSetAsync(redisKey, request.Value, TimeSpan.FromSeconds(ttlSeconds));
    return Results.Ok(new KeyValueResponse(key, request.Value, ttlSeconds));
})
.WithName("SetRedisKeyValue");

app.MapDelete("/redis/kv/{key}", async (string key, IConnectionMultiplexer redis) =>
{
    var db = redis.GetDatabase();
    var redisKey = $"demo:kv:{key}";
    var deleted = await db.KeyDeleteAsync(redisKey);
    return Results.Ok(new { key, deleted });
})
.WithName("DeleteRedisKeyValue");

app.MapDefaultEndpoints();

app.Run();

record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
{
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
}

record Product(int Id, string Name, decimal Price, string Category);

record ProductSummary(int Id, string Name, string Category, bool IsCached, double? TtlSeconds);

record CachedProductResponse(Product Product, string Source, long ElapsedMs, double? TtlSeconds, DateTimeOffset FetchedAtUtc);

record CounterResponse(string Key, long Count);

record SetKeyValueRequest(string Value, int? TtlSeconds = 60);

record KeyValueResponse(string Key, string Value, double? TtlSeconds);
