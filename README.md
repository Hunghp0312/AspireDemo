# .NET Aspire + Redis Demo

This solution demonstrates a distributed **.NET Aspire** application using a managed **Redis** container across both the **Blazor Web Frontend** and the **Minimal API Backend**, complete with Service Discovery, OpenTelemetry observability, health checks, and HTTP resilience.

## Architecture

- **`AspireDemo.AppHost`**: Orchestrates the Redis container (`cache`), `apiservice`, and `webfrontend`, wiring service discovery and startup ordering (`WaitFor(cache)` / `WaitFor(apiService)`).
- **`AspireDemo.ServiceDefaults`**: Configures OpenTelemetry tracing/metrics/logging, health checks (`/health`, `/alive`), service discovery, and standard HTTP resilience (`Polly`).
- **`AspireDemo.ApiService`**: Uses `Aspire.StackExchange.Redis` (`builder.AddRedisClient("cache")`) to interact directly with Redis via `IConnectionMultiplexer`.
- **`AspireDemo.Web`**: Uses `Aspire.StackExchange.Redis.OutputCaching` (`builder.AddRedisOutputCache("cache")`) for output caching on `/weather`, plus an interactive `/redis` page calling the backend Redis endpoints via Aspire service discovery (`https+http://apiservice`).

## Redis Examples Included

1. **Cache-Aside Pattern (`GET /products`, `GET /products/{id}`, `DELETE /products/{id}/cache`)**
   - First request misses Redis, simulates a ~400 ms database query, and caches the JSON payload in Redis for 30 seconds (`product:{id}`).
   - Subsequent requests hit Redis directly with single-digit millisecond latency and report remaining TTL.
   - `DELETE /products/{id}/cache` invalidates the key.
2. **Distributed Atomic Counter (`GET /redis/counter`, `POST /redis/counter/increment`, `POST /redis/counter/reset`)**
   - Uses Redis `INCR` (`StringIncrementAsync`) on `demo:distributed-counter` so state is shared across reloads, tabs, and replicas.
3. **Key-Value Store with TTL (`GET/PUT/DELETE /redis/kv/{key}`)**
   - Stores and retrieves string values under `demo:kv:{key}` with configurable expiration (1–3600 seconds).
4. **Output Caching (`/weather`)**
   - Uses `[OutputCache(Duration = 5)]` backed by Redis in `AspireDemo.Web`.

## Running the Project

Ensure Docker Desktop (or Podman) is running, then start the AppHost:

```powershell
cd 01-net-aspire
dotnet run --project AspireDemo.AppHost
```

Open the Aspire Dashboard URL printed in the console:
1. Click the **`webfrontend`** endpoint and navigate to **Redis Demo** (`/redis`) to try all three Redis patterns interactively.
2. Open the **Resources**, **Structured logs**, **Traces**, and **Metrics** tabs in the Aspire Dashboard to inspect telemetry spanning `webfrontend` -> `apiservice` -> `cache`.

---

## Verification Results & Report Evidence

All 3 orchestrated resources (`cache`, `apiservice`, and `webfrontend`) started cleanly and reported **Running / Healthy** in the Aspire Dashboard with `0` failed traces and `0` log errors.

### Summary of Observed Results

| Resource | Type | Health State | Endpoint(s) | Key Observations |
|---|---|---|---|---|
| `cache` | Redis (`docker.io/library/redis:8.10`) | Healthy | `tcp://localhost:61664`, `rediss://localhost:61663` | Redis 8.10.5 running with TLS & auto-generated `REDIS_PASSWORD`; 51 healthy traces (`PING` checks from both `apiservice` and `webfrontend`). |
| `apiservice` | .NET Project (`AspireDemo.ApiService`) | Healthy | `http://localhost:5522` | Cache **MISS** loaded from simulated DB (`~412 ms`) and cached for 30 s; subsequent cache **HIT** served from Redis in **`4–5 ms`** (~80–100x faster). 39 traces (0 failed), 57 structured logs (0 errors). |
| `webfrontend` | .NET Project (`AspireDemo.Web`) | Healthy | `http://localhost:5023` | Resolved `https+http://apiservice/products` to `http://localhost:5522/products` via Aspire Service Discovery + Polly resilience handler (`200 OK` in `~17 ms`). 153 traces (0 failed), 45 metric instruments. |

### 1. Interactive Redis Cache Demo UI (`/redis`) — Cache MISS vs. Cache HIT Latency

- **First fetch (Cache MISS — Database):** Fetching **Product 1 (Mechanical Keyboard)** for the first time triggered a cache miss (`Source: DATABASE`, `Latency: 412 ms`) and stored the entry in Redis with a `30.0 s` TTL (`Cached (30 s left)`).

![Redis Cache Demo UI - Cache MISS](./images/redis-demo-ui.png)

- **Subsequent fetch (Cache HIT — Redis):** Fetching **Product 1** again within the 30-second TTL returned directly from Redis (`Source: REDIS`, `Latency: 13 ms` end-to-end, `TTL: 27.1 s` remaining) — a **~32x latency reduction** on the UI (`412 ms` -> `13 ms`) and **~80–100x** in `apiservice` (`4–5 ms` on warm hits).

![Redis Cache Demo UI - Cache HIT](./images/redis-demo-cache-hit.jpg)

### 2. Aspire Dashboard — `apiservice` (Cache HIT vs. Cache MISS Logs & Relationships)

The `apiservice` structured logs and console output verify the cache-aside behavior in real time:
- **Cache MISS**: `Redis cache MISS for product:2/3/4; loaded from database and cached for 30s`
- **Cache HIT**: `Redis cache HIT for product:1 in 5ms` and `Redis cache HIT for product:1 in 4ms`
- **Relationships**: `webfrontend` -> `apiservice` -> `cache`

![Aspire Dashboard - apiservice](./images/aspire-dashboard-apiservice.jpg)

### 3. Aspire Dashboard — `webfrontend` (Service Discovery, Resilience & Relationships)

The `webfrontend` resource view confirms Aspire Service Discovery resolving `https+http://apiservice/products` to `http://localhost:5522/products`, standard `Polly` resilience execution, OpenTelemetry metrics/traces, and direct relationships to both `apiservice` and `cache`.

![Aspire Dashboard - webfrontend](./images/aspire-dashboard-webfrontend.jpg)

### 4. Aspire Dashboard — `cache` (Managed Redis Container)

The `cache` resource view shows the Aspire-managed `docker.io/library/redis:8.10` container running in healthy state with TLS (`rediss://`), automatic `REDIS_PASSWORD` injection, incoming `PING` traces, and connections from both `apiservice` and `webfrontend`.

![Aspire Dashboard - Redis cache](./images/aspire-dashboard-redis-cache.png)
