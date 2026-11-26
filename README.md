# Why an ASP.NET Core API slows down under load: six causes, measured

An ASP.NET Core (.NET 10) minimal API with a bad and a good version of six common mistakes,
a small load tool, and the numbers of one machine. Every pair returns the same data, so the
difference you measure comes from how the code gets it.

| # | Cause | Bad | Good |
|---|---|---|---|
| 1 | Blocking on async work | `/bad/blocking`: `.Result` | `/good/blocking`: `await` |
| 2 | Full, tracked entities for a read | `/bad/orders`: `Include` + tracking | `/good/orders`: `AsNoTracking` + `Select` |
| 3 | No cache for a repeated read | `/bad/report` | `/good/report`: output cache, 10 s, varies by `status` only |
| 4 | A new `HttpClient` per call | `/bad/forecast` | `/good/forecast`: `IHttpClientFactory` + standard resilience handler |
| 5 | Returning the entity | `/bad/order-entities`, `/bad/customers/{id}` | `/good/orders`, `/good/customers/{id}` |
| 6 | Allocations in a hot path | `/bad/export`: `+=` and `string.Format` | `/good/export`: `StringBuilder`; `/good/export-pooled`: `ArrayPool` + `Span` |

`src/Downstream` stands in for an external service and counts the TCP connections it receives.
The data is a SQLite file with 500 customers and 20,000 orders, created on first start in the
temp folder.

## Results on one machine

`results/load.txt` and `results/load-run2.txt` are two full runs (SDK 10.0.401, runtime 10.0.12,
12 logical processors, Windows 11). Each scenario starts both apps fresh. Requests per second from
run 1 / run 2:

| Scenario | Bad | Good |
|---|---|---|
| 1. Blocking, 100 workers | 19 / 16 (p50 5.1 s / 7.1 s) | 1614 / 1613 (p50 61.8 ms) |
| 2. Orders page, 32 workers | 3633 / 2967 (290 KB allocated per request) | 10797 / 11006 (66 KB) |
| 3. Report, 32 workers | 116 / 120 (the query ran for every request) | 93038 / 88343 (the query ran once) |
| 4. Forecast, 3000 requests | 3000 TCP connections, 3005 sockets in TIME_WAIT | 16 connections (one per worker), 2 in TIME_WAIT |
| 5. Entity vs DTO, 32 workers | 7058 / 7129, 77,755 bytes per response | 11041 / 12243, 11,700 bytes |
| 6. CSV of 2000 rows, 16 workers | 140 / 210, 54,260 KB allocated per request | 2946 / 3478 (680 KB); pooled 2944 / 3282 (550 KB) |

Scenario 4 was measured again after the r1 changes (`results/load-forecast-r1.txt`, runs A and B);
the other scenarios did not change.

Read them as a comparison on one machine, not as a capacity figure. The load client runs on the
same machine as the API.

## Things the code shows on purpose

- The pooled CSV writer allocates less than the `StringBuilder` version, but it is not faster here:
  most of the 550 KB per request comes from the database query, not from the text.
- The output cache key includes the whole URL by default. `/good/report` varies by `status` only,
  so `?status=Paid&junk=123` does not create a new entry or run the query again.
- Responses to requests with an `Authorization` header are not cached by default.
- Returning the customer entity with its orders fails with a reference cycle (HTTP 500).
- The timeouts of the standard resilience handler end when the response headers arrive. A service
  that sends the headers at once and the body slowly would hold the request for as long as it
  likes, so `/good/forecast` also links a 5 s token to the whole call, body included (H23: 504
  after 5.07 s; the bad version waited 9.6 s).
- `/good/forecast` answers 504 Gateway Timeout when time runs out (the 5 s token or a timeout of
  the resilience handler) and 502 Bad Gateway when the service fails: an error status, a refused
  connection, a body over the cap or an open circuit. On this Windows machine a refused local connection takes
  about 2 s, so with nothing listening the 5 s run out first and the answer is 504 (H16).
- `GetStringAsync` keeps the whole body in memory and accepts up to 2 GB by default. The typed
  client caps it at 1 MB with `MaxResponseContentBufferSize` (H25: 502, 1.9 MB allocated; the bad
  version took a 50 MB body and allocated 294 MB, H26).
- The standard resilience handler retries GET requests; `DisableForUnsafeHttpMethods` keeps it
  from repeating a POST. The demo uses shorter timeouts than the defaults: the downstream service
  is on the same machine.
- `/bad/export` formats the totals with the server culture: under `es-ES` it writes `3420,66`,
  which breaks a comma-separated file.

## Run

Requirements: .NET SDK 10.0.401 or a later 10.0 patch, and bash (Git Bash on Windows).

```bash
dotnet test --solution SlowApiLab.slnx
bash run-load.sh > results/load.txt          # about 6 minutes
bash run-contract.sh > results/contract.txt  # hostile and edge-case requests
```

`run-load.sh` uses ports 5301 and 5302. Before starting, the scripts stop if those ports are taken
or another SlowApi or Downstream is running, and they only stop the processes they started.
`bash run-load.sh 4` runs one scenario. The
`new HttpClient` scenario is limited to 3000 requests: each one keeps a local port in TIME_WAIT.

## What this code does not protect

- One instance only: the output cache lives in the process memory. Several instances need a shared
  store, such as the Redis output cache store.
- Any request with an `Authorization` header skips the cache, even though this API does not check
  it: the cache protects against normal load, not against a client that wants to load the database.
- No authentication or authorization: every route is open. A DTO decides which fields go out, not
  who asks for them; `/good/customers/{id}` returns any customer.
- The demo timeouts (2 s per attempt, 5 s for the call) suit a service on the same machine. The
  per-attempt limit must sit above the normal latency of the real service, or the good version
  fails where the bad one answered, and the retries triple the calls.
- The cache does not limit how many different `status` values are cached; here the list is fixed.
- Retries add load to a dependency that is already failing; the circuit breaker in the standard
  handler only opens after 100 requests in 30 s with 10% failures (the defaults).
- `/bad/*` endpoints exist to be measured. Do not copy them.
- The load tool is a closed loop on the same machine: it measures differences between versions,
  not the capacity of a real server.

## License

MIT. See `LICENSE`.
