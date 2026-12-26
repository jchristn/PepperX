# PepperX Documentation

| Document | What it covers |
|---|---|
| **Running PepperX** | |
| [ARCHITECTURE.md](ARCHITECTURE.md) | The processes, where data lives, the deployment shapes in diagrams, how files are stored and locked, and what happens on a write and a read |
| [STORAGE.md](STORAGE.md) | How objects are stored and protected: storage nodes, protection policies, failures, drains, repair, sizing, threat model, key rotation |
| [MULTIPROTOCOL_STORAGE_LAYOUT.md](MULTIPROTOCOL_STORAGE_LAYOUT.md) | How the data of every protocol is stored, read back, and protected: walkthroughs with the rows and files of each kind of write, and a worked example |
| [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md) | Controllers behind Switchboard: topology, how each protocol is balanced, failover, PROXY protocol, single points of failure, validation |
| [OPERATIONS.md](OPERATIONS.md) | Deployment shapes, configuration and environment variables, health, scaling, rolling restarts, upgrades, converting the storage of earlier versions, backups, monitoring, troubleshooting, security |
| [CACHING.md](CACHING.md) | The per-container object cache: what is cached, settings, coherence across controllers, tuning |
| [MEMORY_MODE.md](MEMORY_MODE.md) | Memory mode: choosing a mode, memory limits and eviction, sizing, moving from Redis |
| [REDIS_PERFORMANCE_COMPARISON.md](REDIS_PERFORMANCE_COMPARISON.md) | PepperX in Memory mode benchmarked against Redis: the method, the results, and the gaps found and fixed |
| [BACKUPS.md](BACKUPS.md) | Backups, restores, and extent references in Durable mode |
| [VERSIONING.md](VERSIONING.md) | Object versioning: versions, delete markers, retention, and how each protocol sees them |
| [SNAPSHOTS.md](SNAPSHOTS.md) | Container snapshots and clones: reading a snapshot in place, rollback, restore, clones, schedules, costs, and Memory mode |
| [TELEMETRY.md](TELEMETRY.md) | Metrics, traces, logs, and the Grafana dashboards |
| [JOBS.md](JOBS.md) | Background jobs, schedules, and liveness loops: how jobs run, recover, and retry, the kinds, the settings, and the metrics |
| [ANALYTICS.md](ANALYTICS.md) | Built-in request, latency, and capacity analytics |
| [WARDEN_NFS.md](WARDEN_NFS.md) | NFS through Warden: client certificates, tenant settings, roles per operation, locks, settings, known gaps |
| [WARDEN_SMB.md](WARDEN_SMB.md) | SMB through Warden: access keys and SMB passwords, encryption, roles per operation, locks, settings, known gaps |
| [WARDEN.md](WARDEN.md) | PepperX.Warden: authentication, tenants, and access control in front of the controllers |
| [WARDEN_REST_API.md](WARDEN_REST_API.md) | Warden's management API, route by route |
| **APIs** | |
| [REST_API.md](REST_API.md) | The native REST surface; every capability is reachable here |
| [FILES.md](FILES.md) | Files over NFS and SMB, the place to start: the model, turning the protocols on, what each protocol sees and when, limits, clients, balancing, security |
| [FILESYSTEM_API.md](FILESYSTEM_API.md) | A container as folders, files and symlinks over REST, WebSockets and MCP: paths, attributes, listings, rename, links, ranged reads and writes |
| [NFS.md](NFS.md) | NFS v3 and v4.x on a node: exports, mounting, rpcbind, squash, mode bits, COMMIT, locks and grace, filehandles, TLS, PROXY protocol, settings, known gaps |
| [SMB.md](SMB.md) | SMB 2.0.2 to 3.1.1 on a controller: accounts, shares, connecting, durability, attributes, locks, previous versions, settings, known gaps |
| [S3_API.md](S3_API.md) | The S3-compatible surface |
| [S3_COMPATIBILITY.md](S3_COMPATIBILITY.md) | Every S3 operation and how far PepperX supports it, the differences, and every extension beyond S3 (`x-pepperx-snapshot`, structured values, expiry metadata) |
| [RESP_API.md](RESP_API.md) | Redis protocol (RESP2 and RESP3) |
| [RESP_COMPATIBILITY.md](RESP_COMPATIBILITY.md) | Every Redis command family and how far PepperX supports it, what is not supported, and the `PEPPERX.*` commands beyond Redis |
| [WEBSOCKETS_API.md](WEBSOCKETS_API.md) | Operations and change notifications over one WebSocket connection |
| [MCP_API.md](MCP_API.md) | MCP tools for LLM agents, over HTTP and TCP |
| [DATA_TYPES.md](DATA_TYPES.md) | Every data type, the JSON envelope, how each protocol reads and writes it |
| [SCRIPTING.md](SCRIPTING.md) | Lua scripts and functions: examples, client libraries, job queues, limits, errors, differences from Redis |
| [SEARCH.md](SEARCH.md) | The Query Engine (`FT.*`) |
| [STORAGE_NODE_API.md](STORAGE_NODE_API.md) | The internal HTTP API between controllers and storage nodes, with its request signing. Not for applications |
| **Elsewhere** | |
| [DOCKERHUB_README.md](DOCKERHUB_README.md) | The Docker Hub page for the server image |
| [DOCKERHUB_STORAGE_README.md](DOCKERHUB_STORAGE_README.md) | The Docker Hub page for the storage node image |
| [`../docker/`](../docker/) | The compose stacks, their variables, and the smoke tests |
| [`../sdk/`](../sdk/) | C#, Python, and JavaScript clients |
| [`../dashboard/`](../dashboard/) | The web console, and the Warden dashboard in `dashboard/warden/` |
| [`../postman/`](../postman/) | Postman collections for PepperX and PepperX.Warden |
| [`../archive/`](../archive/) | Completed design plans, kept for their decisions and history |

A running controller serves its own API contract at `/openapi.json`, with Swagger UI at `/swagger`.
