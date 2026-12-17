# PepperX Documentation

| Document | What it covers |
|---|---|
| **Running PepperX** | |
| [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md) | Nodes behind Switchboard: topology, how each protocol is balanced, failover, PROXY protocol, single points of failure, validation |
| [OPERATIONS.md](OPERATIONS.md) | Deployment shapes, configuration and environment variables, health, scaling, rolling restarts, upgrades, backups, monitoring, troubleshooting, security |
| [CACHING.md](CACHING.md) | The per-container object cache: what is cached, settings, coherence across nodes, tuning |
| [MEMORY_MODE.md](MEMORY_MODE.md) | Memory mode: choosing a mode, memory limits and eviction, sizing, moving from Redis |
| [REDIS_PERFORMANCE_COMPARISON.md](REDIS_PERFORMANCE_COMPARISON.md) | PepperX in Memory mode benchmarked against Redis: the method, the results, and the gaps found and fixed |
| [BACKUPS.md](BACKUPS.md) | Backups, restores, and extent references in Durable mode |
| [VERSIONING.md](VERSIONING.md) | Object versioning: versions, delete markers, retention, and how each protocol sees them |
| [TELEMETRY.md](TELEMETRY.md) | Metrics, traces, logs, and the Grafana dashboards |
| [ANALYTICS.md](ANALYTICS.md) | Built-in request, latency, and capacity analytics |
| [WARDEN.md](WARDEN.md) | PepperX.Warden: authentication, tenants, and access control in front of the nodes |
| [WARDEN_REST_API.md](WARDEN_REST_API.md) | Warden's management API, route by route |
| **APIs** | |
| [REST_API.md](REST_API.md) | The native REST surface; every capability is reachable here |
| [S3_API.md](S3_API.md) | The S3-compatible surface |
| [RESP_API.md](RESP_API.md) | Redis protocol (RESP2 and RESP3) |
| [WEBSOCKETS_API.md](WEBSOCKETS_API.md) | Operations and change notifications over one WebSocket connection |
| [MCP_API.md](MCP_API.md) | MCP tools for LLM agents, over HTTP and TCP |
| [DATA_TYPES.md](DATA_TYPES.md) | Every data type, the JSON envelope, how each protocol reads and writes it |
| [SCRIPTING.md](SCRIPTING.md) | Lua scripts and functions: examples, client libraries, job queues, limits, errors, differences from Redis |
| [SEARCH.md](SEARCH.md) | The Query Engine (`FT.*`) |
| **Elsewhere** | |
| [DOCKERHUB_README.md](DOCKERHUB_README.md) | The Docker Hub page for the images |
| [`../docker/`](../docker/) | The compose stacks, their variables, and the smoke tests |
| [`../sdk/`](../sdk/) | C#, Python, and JavaScript clients |
| [`../dashboard/`](../dashboard/) | The web console, and the Warden dashboard in `dashboard/warden/` |
| [`../postman/`](../postman/) | Postman collections for PepperX and PepperX.Warden |
| [`../archive/`](../archive/) | Completed design plans, kept for their decisions and history |

A running node serves its own API contract at `/openapi.json`, with Swagger UI at `/swagger`.
