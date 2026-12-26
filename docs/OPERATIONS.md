# PepperX Operations

How to run PepperX day to day: deploying it, configuring it, scaling, restarting and upgrading without
downtime, backing up, monitoring, and troubleshooting. The commands use the Docker stack in
[`docker/`](../docker/), but every procedure also applies to processes you run another way. When PepperX sits
behind PepperX.Warden, most of this still holds; [The Warden stack](#the-warden-stack) covers what changes.

A **controller** (`pepperx-server`) answers clients. A **storage node** (`pepperx-storage`) holds the data, unless a single
controller does that itself. The API, the settings, and the compose service `node` call a controller a node.

[HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md) describes the cluster design and its failure behavior, and
[STORAGE.md](STORAGE.md) how data is protected and how storage nodes and disks are looked after.

## Contents

- [Deployment shapes](#deployment-shapes)
- [Configuration](#configuration)
- [Health and cluster membership](#health-and-cluster-membership)
- [Scaling](#scaling)
- [Rolling restarts and draining](#rolling-restarts-and-draining)
- [The Warden stack](#the-warden-stack)
- [Upgrading](#upgrading)
- [Converting the storage of 0.4.0 or earlier](#converting-the-storage-of-040-or-earlier)
- [Backups](#backups)
- [Persistence and recovery](#persistence-and-recovery)
- [Monitoring](#monitoring)
- [Lua scripts](#lua-scripts)
- [Factory reset](#factory-reset)
- [Verifying protocol reachability](#verifying-protocol-reachability)
- [Release checks](#release-checks)
- [Troubleshooting](#troubleshooting)
- [Security](#security)

---

## Deployment shapes

| Shape | How | Use it for |
|---|---|---|
| **Scale-out, Durable** | `docker/compose.yaml`: Switchboard in front of `PEPPERX_NODES` controllers (3 by default), six storage nodes, and PostgreSQL | Anything you want to keep running |
| **Single node, Durable** | `docker/compose.single.yaml`: one controller with its storage node in the same process, and PostgreSQL. Or one controller of your own against PostgreSQL | Small installations. One copy of the data, no failover, and no rolling restarts |
| **Behind Warden** | `docker/compose.warden.yaml`: an edge Switchboard, `WARDEN_REPLICAS` Warden replicas (2), `WARDEN_NODES` controllers (2), and three storage nodes, all without published ports | Several tenants, or anyone who needs authentication and access control ([WARDEN.md](WARDEN.md)) |
| **Memory** | `docker/compose.memory.yaml`: one controller, nothing persisted | Caches, tests, and data you can lose ([MEMORY_MODE.md](MEMORY_MODE.md)) |
| **From source** | `dotnet run --project src/PepperX.Server` | Development |

A controller started from source with no settings file writes `pepperx.json` with the defaults (Durable mode,
PostgreSQL on this machine, port 5432, database, user, and password `pepperx`, and data in
`./data/storage`) and then starts on it. Edit
that file, or point `PEPPERX_SETTINGS_FILE` at another one.

Growing from one node to several needs no copying: the storage node inside the controller becomes a process of its own
on the same volume ([STORAGE.md](STORAGE.md#from-one-node-to-separate-storage-nodes)). Several controllers always need separate
storage nodes. A second controller that would store data itself does not start.

---

## Configuration

### The settings file

A controller reads `pepperx.json` from its working directory once, at startup (`/app/pepperx.json` in the
image), or the file named by `PEPPERX_SETTINGS_FILE`. In `docker/compose.yaml` every controller mounts
[`docker/config/node.json`](../docker/config/node.json); see
[`docker/config/README.md`](../docker/config/README.md).

Settings that can change without editing the file:

- **`PUT /v1.0/admin/settings`**, which the dashboard's Settings page uses, changes a subset and saves it to the file: log
  level, checksum verification, delete coordination, request history, analytics, memory limits, and, over the API, the settings of
  distributed storage. Most apply at once, and the response lists the ones that need a restart. It changes **the controller that received
  it**.
- **`PUT /v1.0/admin/settings?scope=cluster`** changes **every controller**, also those that start later, and shows which of them use the
  change. [`REST_API.md`](REST_API.md#for-every-controller-scopecluster) describes it. Those that need a restart still need one on each controller:
  do a [rolling restart](#rolling-restarts-and-draining).
- **RESP `CONFIG SET`** changes the controller that received it only and is lost on restart.

At the start, a controller logs one warning for each name in the file that is not a setting, and for each number that is out of range, with the
value that it uses instead. It starts all the same. Names that begin with `_`, `$`, or `//` are taken for notes.

Keep production settings out of the repository and mount your own file:

```yaml
volumes:
  - /etc/pepperx/production.json:/app/pepperx.json
```

### Environment variables

These are for controllers. Each overrides the matching setting at startup, so a change that you save through the settings API lasts only
until the next start if a variable sets the same value. Saving any setting through the API writes all of them to the file, including
the values that came from variables, such as the database password and the cluster key. Protect the file like those secrets, or mount it read-only and
change settings in it by hand. Storage nodes have their own file and variables
([STORAGE.md](STORAGE.md#settings)).

| Variable | Setting |
|---|---|
| `PEPPERX_SETTINGS_FILE` | The settings file path |
| `PEPPERX_MODE` | `Memory` or `Durable`: sets `Storage.Driver` and `Database.Type` together |
| `PEPPERX_NODE_ID` | `Cluster.NodeId` (leave unset; each controller generates one) |
| `PEPPERX_DB_HOSTNAME`, `PEPPERX_DB_PORT`, `PEPPERX_DB_DATABASE`, `PEPPERX_DB_USERNAME`, `PEPPERX_DB_PASSWORD` | `Database.*` |
| `PEPPERX_STORAGE_SEEDS`, `PEPPERX_STORAGE_CLUSTER_KEY`, `PEPPERX_STORAGE_CA_CERTIFICATE_FILE` | `Storage.Distributed`: the storage nodes to use and the key they share with the controllers |
| `PEPPERX_STORAGE_VOLUMES`, `PEPPERX_STORAGE_INITIALIZE_VOLUMES`, `PEPPERX_STORAGE_IN_PROCESS_STORAGE_NODE_ID` | `Storage.Distributed.InProcessStorageNode`: where a single controller keeps its data |
| The other `PEPPERX_STORAGE_*` variables | `Storage.Distributed`: timeouts, failure detection, repair, and whether this controller runs storage jobs ([the full list](STORAGE.md#settings)) |
| `PEPPERX_STORAGE_ROOT` | `Storage.Disk.RootDirectory`: the old files that `convert-storage` reads. Nothing else uses it |
| `PEPPERX_REST_PORT`, `PEPPERX_S3_PORT`, `PEPPERX_WS_PORT`, `PEPPERX_MCP_HTTP_PORT`, `PEPPERX_MCP_TCP_PORT`, `PEPPERX_RESP_PORT` | Listener ports |
| `PEPPERX_PUBLIC_REST_PORT`, `PEPPERX_PUBLIC_S3_PORT`, `PEPPERX_PUBLIC_WS_PORT`, `PEPPERX_PUBLIC_MCP_HTTP_PORT`, `PEPPERX_PUBLIC_RESP_PORT`, `PEPPERX_PUBLIC_NFS_PORT`, `PEPPERX_PUBLIC_NFS_MOUNT_PORT`, `PEPPERX_PUBLIC_SMB_PORT` | `PublicPorts.*`: the ports clients connect to when a container or load balancer publishes others. Used only for the addresses the dashboard's Connect page and `Protocols` of the settings response show; no listener binds them. 0 (the default) means the listener's own port. The compose files set them from the host ports |
| `PEPPERX_RESP_PROXY_PROTOCOL`, `PEPPERX_RESP_TRUSTED_PROXIES` | `Resp.ProxyProtocol` ([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#proxy-protocol)) |
| `PEPPERX_MCP_HOSTNAME` | `Mcp.Hostname`: `127.0.0.1` (the default), or `*` for all interfaces ([MCP_API.md](MCP_API.md#binding)) |
| `PEPPERX_MCP_TCP_PROXY_PROTOCOL`, `PEPPERX_MCP_TCP_TRUSTED_PROXIES` | `Mcp.ProxyProtocol` |
| `PEPPERX_S3_ALLOW_ANONYMOUS`, `PEPPERX_S3_STATIC_ACCESS_KEY`, `PEPPERX_S3_STATIC_SECRET_KEY` | `S3.AllowAnonymous` (`false` requires signed requests), `S3.StaticAccessKey`, `S3.StaticSecretKey` ([S3_API.md](S3_API.md#s3allowanonymous)) |
| `PEPPERX_S3_BEHIND_WARDEN` | `S3.BehindWarden`: `true` on a controller whose S3 port only Warden reaches ([S3_API.md](S3_API.md#through-warden)) |
| `PEPPERX_S3_BASE_DOMAINS` | `S3.BaseDomains`, comma-separated: host names under which S3 requests are virtual-hosted style ([S3_API.md](S3_API.md#virtual-hosted-style-addressing)) |
| `PEPPERX_S3_CORS_ORIGINS` | `S3.CorsOrigins`, comma-separated: origins (`https://app.example.com`, or `*`) a browser page may call the S3 listener from; empty, the default, sends no CORS ([S3_API.md](S3_API.md#browser-access-cors)) |
| `PEPPERX_S3_VERIFY_CHUNK_SIGNATURES` | `S3.VerifyChunkSignatures` (`true`, the default, verifies chunk and trailer signatures with `S3.AllowAnonymous` false; [S3_API.md](S3_API.md#chunk-and-trailer-signatures)) |
| `PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST` | `S3.AttestEncryptionAtRest` (`true` only when the volume is encrypted; [S3_API.md](S3_API.md#headers-pepperx-refuses)) |
| `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM` | `S3.DefaultChecksumAlgorithm` (`CRC64NVME`, the default, or `None`): the checksum stored for an upload or write that carries none, on S3, REST, WebSockets, and MCP ([S3_API.md](S3_API.md#flexible-checksums)) |
| `PEPPERX_REST_TRUSTED_PROXIES`, `PEPPERX_S3_TRUSTED_PROXIES`, `PEPPERX_WS_TRUSTED_PROXIES`, `PEPPERX_MCP_HTTP_TRUSTED_PROXIES` | `Rest.TrustedProxies`, `S3.TrustedProxies`, `Websocket.TrustedProxies`, `Mcp.HttpTrustedProxies` ([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#forwarded-client-addresses-on-http)) |
| `PEPPERX_TELEMETRY_ENABLED`, `PEPPERX_TELEMETRY_OTLP_ENDPOINT`, `PEPPERX_TELEMETRY_OTLP_PROTOCOL` | `Telemetry.*` ([TELEMETRY.md](TELEMETRY.md)) |
| `PEPPERX_ANALYTICS_ENABLED` | `Analytics.Enabled` ([ANALYTICS.md](ANALYTICS.md)) |
| `PEPPERX_EXPIRY_SWEEPER_ENABLED`, `PEPPERX_EXPIRY_SWEEP_INTERVAL_SECONDS`, `PEPPERX_EXPIRY_SWEEP_BATCH_SIZE` | `Expiry.*`: the defaults of the `expiry-sweep` schedule and the size of a sweep batch ([JOBS.md](JOBS.md#schedules)) |
| `PEPPERX_JOBS_LEASE_SECONDS`, `PEPPERX_JOBS_POLL_MS`, `PEPPERX_JOBS_MAX_ATTEMPTS`, `PEPPERX_JOBS_BACKOFF_BASE_SECONDS`, `PEPPERX_JOBS_BACKOFF_MAX_SECONDS`, `PEPPERX_JOBS_RETENTION_HOURS`, `PEPPERX_JOBS_SCHEDULER_INTERVAL_MS`, `PEPPERX_JOBS_SUMMARY_INTERVAL_SECONDS` | `Jobs.*`: leases, retries, retention, and the scheduler of background jobs ([JOBS.md](JOBS.md#settings)) |
| `PEPPERX_NOTIFICATIONS_ENABLED` | `Notifications.Enabled` |
| `PEPPERX_RESP_SCRIPTING_*` | `Resp.Scripting.*`: whether Lua scripts run, on which protocols, and their limits ([RESP_API.md](RESP_API.md#settings-and-limits) lists the variables) |
| `PEPPERX_BACKUP_RETENTION_DAYS`, `PEPPERX_BACKUP_MAX_BACKUPS` | `Backups.*` ([BACKUPS.md](BACKUPS.md)) |
| `PEPPERX_MEMORY_MAX_BYTES`, `PEPPERX_MEMORY_EVICTION_POLICY` | `Storage.Memory.*` ([MEMORY_MODE.md](MEMORY_MODE.md)) |
| `PEPPERX_MAX_JSON_DOCUMENT_BYTES`, `PEPPERX_MAX_USER_METADATA_BYTES`, `PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD`, `PEPPERX_PENDING_EXTENT_TIMEOUT_SECONDS`, `PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS` | `Storage.*` limits |

List variables take commas (spaces and semicolons also separate). Switches read `1`, `true`, `yes`, or
`on` as on and anything else as off; `PEPPERX_ANALYTICS_ENABLED`, `PEPPERX_S3_ALLOW_ANONYMOUS`, and
`PEPPERX_S3_BEHIND_WARDEN` are stricter and stop the controller when the value is not a boolean. A port or count that is not a whole number is ignored and the setting keeps its
value, except that `PEPPERX_MEMORY_MAX_BYTES`, `PEPPERX_MAX_JSON_DOCUMENT_BYTES`,
`PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD`, `PEPPERX_MODE`, `PEPPERX_MEMORY_EVICTION_POLICY`, and
`PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM` stop the controller with a message when they cannot be read. The variables with a
number for `Storage.Distributed`, such as `PEPPERX_STORAGE_REPAIR_CONCURRENCY`, do so as well, also when the number is out of range.

Invalid settings stop the controller at startup with a line naming the field and the fix.

### Limits worth knowing

| Setting | Default | Effect |
|---|---|---|
| `Storage.MaxObjectBytes` | 5 GiB | Largest object on every protocol, including an S3 single `PutObject`; larger S3 objects need a multipart upload |
| `Storage.MaxUserMetadataBytes` | 2048 | Largest total of an object's user metadata, counted as the UTF-8 bytes of every name and value (the Amazon S3 limit). Clamped to 0 through 8192 |
| `Resp.MaxValueBytes` | 64 MiB | Largest value a RESP command may write |
| `Resp.Scripting.MaxDurationMs`, `MaxCommandsPerScript`, `MaxMemoryBytes` | 30 s, 100,000, 64 MiB | Run time, commands, and memory of one script ([Lua scripts](#lua-scripts)) |
| `Websocket.MaxMessageBytes` | 128 MiB | Largest WebSocket message |
| `Websocket.MaxConcurrentRequests` | 32 | Requests of one WebSocket connection in progress at once, until their responses are sent. Beyond that the controller stops reading from the connection until one is finished. 1 to 10,000 |
| `Mcp.MaxInlineBytes` | 8 MiB | Largest object an MCP tool returns inline |
| `Database.MaxPoolSize` | 100 | PostgreSQL connections per controller, plus up to a quarter as many again in each of four separate pools: write intents, snapshot claims, and two for shard records (at most 200 in all by default). Controllers × that total must fit within PostgreSQL's `max_connections` |
| `Database.MaxAutoPrepare` | 256 | Statements each PostgreSQL connection keeps prepared once used twice, so PostgreSQL parses and plans them once. 0 to 1000. Connect controllers to PostgreSQL directly or through a pooler in session mode: PepperX uses `LISTEN` and session locks, which PgBouncer in transaction mode breaks whatever this is set to |

---

## Health and cluster membership

| Check | What it tells you |
|---|---|
| `GET /v1.0/api/health` | The controller can serve: `200` with its mode. This is what Switchboard and the compose health check use |
| `GET /v1.0/admin/storage/health` | Whether the data is safe: `Status`, a `Summary` in words, and the numbers behind them ([STORAGE.md](STORAGE.md#health)) |
| `GET /v1.0/admin/cluster` | Controllers and storage nodes in one list, with `IsHealthy` |
| `GET /v1.0/admin/nodes` | Every controller registered in the database, with its last heartbeat and `IsAlive` |
| Switchboard `GET /_sb/v1.0/origins/pepperx-rest/health` | Each controller as Switchboard sees it: health, latency, connections, drain state |

```bash
curl -s http://127.0.0.1:8000/v1.0/api/health
curl -s http://127.0.0.1:8000/v1.0/admin/cluster
curl -s http://127.0.0.1:8000/v1.0/admin/storage/health
curl -s -H 'Authorization: Bearer sbadmin' http://127.0.0.1:9000/_sb/v1.0/origins/pepperx-rest/health
```

Controllers send a heartbeat every `Cluster.HeartbeatIntervalSeconds` (5). A controller with no heartbeat for
`Cluster.NodeDeadAfterSeconds` (60) is listed as dead until the `cluster-cleanup` schedule removes it. The dashboard's
Capacity view shows the same list.

---

## Scaling

More controllers answer more requests. More storage nodes hold more data and spread its disk work. Each grows without the other.

```bash
cd docker
docker compose up -d --scale node=4     # add a controller
docker compose up -d --scale node=3     # remove the highest-numbered one
```

A new controller registers itself, and Switchboard adds it within 5 seconds, once it passes two health
checks. Nothing else changes: no settings, no Switchboard configuration. Running `docker compose up -d`
without `--scale` returns to `PEPPERX_NODES`.

Removing a controller closes its open TCP connections, and their clients reconnect to another controller. HTTP
requests sent to it while it stops are retried on another controller. To remove one with no failed attempts
at all, [drain it](#draining-one-controller) first.

Each controller is a separate PostgreSQL client. Check `Database.MaxPoolSize` against `max_connections`
before adding many; a controller opens up to 1.25 times that number. The bundled PostgreSQL in `docker/compose.yaml`
allows 600 connections, enough for three controllers at the default pool size plus Switchboard, and the comment there shows the sizing:
raise it by 125 for each further one. Storage nodes do not connect to PostgreSQL.

**Storage nodes** are the services `storage-1` to `storage-6` in `docker/compose.yaml`, each with its own volume. To add one, copy a
service and its volume, add its name to `Seeds` in `config/node.json`, start it, and restart the controllers. Then rebalance if the
others are full. To remove one, drain and retire it first: its container holds data. [STORAGE.md](STORAGE.md#operations) has the calls.

---

## Rolling restarts and draining

```bash
cd docker
SB=http://127.0.0.1:9000 ./switchboard/rolling-restart.sh
```

For each controller in turn, the script:

1. Drains the controller in Switchboard. New requests and connections go to the other controllers.
2. Waits until it has no HTTP requests in flight and its MCP session pins have moved, or for
   `MAX_WAIT` seconds.
3. Restarts the container.
4. Waits for the controller's health check and a passing Switchboard check, then returns it to rotation.

Open RESP and MCP over TCP connections do not hold the restart back: they close when the controller restarts,
and their clients reconnect to another controller. Set `MAX_WAIT` to the TCP endpoints' `DrainTimeoutMs`
(300 seconds) to wait for them instead. `PROJECT` names the compose project (default `pepperx`), and
`SB_TOKEN` names the admin token (default `sbadmin`). The script requires `jq`.

Use a rolling restart after editing `config/node.json` and after saving settings that need a restart.
It does not move a controller to a new image: `docker restart` keeps the container's image
([Upgrading](#upgrading)).

### Restarting storage nodes

`rolling-restart.sh` restarts controllers only. Restart storage nodes one at a time, and wait until the storage health is `Healthy` before the next:

```bash
docker compose restart storage-1
curl -s http://127.0.0.1:8000/v1.0/admin/storage/health
```

Reads and writes continue while one is away. Nothing is copied unless it stays away for longer than
`Storage.Distributed.RepairDelaySeconds` (10 minutes).

### Draining one controller

Draining here means that Switchboard sends no more traffic to a controller. Draining a storage node is something else: it
moves data away ([STORAGE.md](STORAGE.md#take-a-storage-node-or-a-disk-out-of-use)).

```bash
ip=$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' pepperx-node-2)
curl -s -X POST -H 'Authorization: Bearer sbadmin' "http://127.0.0.1:9000/_sb/v1.0/origins/pepperx-rest%40$ip/drain"
curl -s -H 'Authorization: Bearer sbadmin' "http://127.0.0.1:9000/_sb/v1.0/origins/pepperx-rest%40$ip/drain"   # status
curl -s -X POST -H 'Authorization: Bearer sbadmin' "http://127.0.0.1:9000/_sb/v1.0/origins/pepperx-rest%40$ip/undrain"
```

Draining the controller's REST instance drains its other surfaces with it. A drain is held by the Switchboard
instance that received it, so with several Switchboard instances, drain on each.

---

## The Warden stack

[PepperX.Warden](WARDEN.md) adds a tier between Switchboard and the controllers. The controllers are the same controllers, so their
settings, backups, persistence, and upgrades work as described in the rest of this file. Three things change
day to day: the controllers publish no ports, every request needs credentials, and draining goes through Warden instead of
Switchboard.

```bash
cd docker
docker compose -f compose.warden.yaml up -d
docker compose -f compose.warden.yaml ps                         # health of every container
curl -s http://127.0.0.1:8000/v1.0/api/ready                     # readiness, through the edge
curl -s -H "x-api-key: $WARDEN_ADMIN_API_KEY" http://127.0.0.1:9000/v1.0/proxy/nodes
docker compose -f compose.warden.yaml up -d --scale warden=3 --scale node=3
```

Because the controllers publish nothing, the controller checks earlier in this file (`/v1.0/admin/nodes`, `CLIENT LIST`,
`redis-cli -p 6379`) have to go through Warden with a system administrator's credentials, or be run inside the
compose network with `docker exec`. Warden's own management API is on 9000 and the edge's on 9001.

**Health.** `GET /v1.0/api/ready` on a replica answers `503` while it has no database, no healthy controller, or is
shutting down, and the edge uses it to choose replicas. Losing `wx-system-state`, the reserved container Warden keeps
its rate-limit counters in, marks the `sharedstate` check degraded but leaves the replica ready. `GET
/v1.0/proxy/controllers` shows each controller as the answering replica sees it, with requests, TCP sessions, and WebSockets in
flight on that replica only.

**Draining and rolling restarts.** Drain a controller with `POST /v1.0/proxy/nodes/{nodeId}/drain` on the management API
(system administrators only; [WARDEN_REST_API.md](WARDEN_REST_API.md#proxy)). Every replica applies the drain
within about 10 seconds, and WebSockets to the controller are closed at the drain deadline so clients move. Undrain with
`.../undrain`. Warden replicas are drained on the edge (`/_sb/v1.0/origins/warden-rest@<address>/drain` on 9001).
`docker/warden/rolling-restart.sh` does both, controllers first and then replicas, one at a time:

```bash
cd docker
./warden/rolling-restart.sh --dry-run     # print the drains, restarts, and undrains
./warden/rolling-restart.sh               # every node, then every Warden replica
```

It needs `docker`, `curl`, and `jq`, and reads `WARDEN_ADMIN_API_KEY` and the ports from `docker/.env`. It refuses to
drain the last controller or replica in rotation unless given `--force`. On Windows, run it from Git Bash or WSL.

**Upgrading.** `./update.sh --warden` pulls the images and restarts the stack, keeping its volumes. It is for registry
images: for a local build, run its `docker build` commands again and then `docker compose -f compose.warden.yaml up -d`
([docker/README.md](../docker/README.md#operations)). Upgrade the controllers first, as in [Upgrading](#upgrading), then
Warden. Warden migrates its own database at start under a cross-process lock, so replicas starting together are safe.

**Factory reset.** `./factory/reset.sh --warden` (or `reset.bat --warden`) deletes the stack's volumes, starts it,
waits for readiness through the edge, and seeds two tenants, `acme` and `globex`, with users, credentials, containers,
and sample traffic (`factory/seed_warden.py`; the credentials are written to
`docker/warden/seed/credentials.local.json`). `--empty` skips the seed. Either way the stack has the admin API key, the
bootstrap administrator `admin@pepperx` with password `password` (public development defaults; change them in
production), and the `example` container with `hello.txt` that Warden puts in the `default` tenant on first start.

**Monitoring.** With the `telemetry` profile, Grafana at http://127.0.0.1:3001 has a `PepperX Warden` folder
(Overview, Authentication, Authorization, Protocols, Backend, High availability) next to the `PepperX` and
`Switchboard` folders. Warden's audit records and request history are on its management API and in the Warden
dashboard; the stack keeps request history 60 days (`requestHistory.retentionDays` in `warden/warden.json`) and
leaves health and readiness probes out of it. Worth alerting on, besides the controller alerts in [Monitoring](#monitoring): a replica out of the edge's
rotation, a rise in authentication failures or `429`s, `warden_audit_write_errors_total`, and
`warden_history_dropped_total`.

**Keys.** Every replica needs the same `Auth.TokenEncryptionKey` and `Auth.SecretEncryptionKey`
(`WARDEN_TOKEN_KEY` and `WARDEN_SECRET_KEY` in `docker/.env`). Changing the token key signs everyone out unless the
old key is kept in `auth.previousTokenEncryptionKeys`; changing the secret key makes stored credential secrets
unreadable. The committed values are development keys.

---

## Upgrading

Read the release's CHANGELOG entry first. It says whether the release changes the database schema or
the format of the stored files.

**A release with no schema or format change** (a patch release) can be applied while the cluster
serves:

```bash
cd docker
# set PEPPERX_VERSION in .env
docker compose pull
docker compose up -d --no-deps node
```

`docker restart`, and so `rolling-restart.sh`, keeps a container's image, so the controllers must be
recreated to move to the pulled one. Compose recreates them all together, without waiting on health
checks. Measured under load with two controllers: 5 of about 4,300 HTTP requests failed with `502`, and an
MCP over TCP client reconnected after 6 seconds. RESP clients reconnected without an error. For an
image upgrade with no failed requests, run the controllers under an orchestrator that replaces them one at a
time and waits for health (Docker Swarm's `update_config`, a Kubernetes Deployment), behind the same
Switchboard configuration.

Upgrade storage nodes one at a time, with `docker compose up -d --no-deps storage-1` and so on, and wait for `Healthy` between them. They
may run beside controllers of a neighboring version ([protocol versions](STORAGE_NODE_API.md#protocol-versions)).

**A release that changes the schema or the file format** (for example 0.4.0 to 0.5.0, or 0.5.0 to
0.6.0) needs every controller stopped first. Never run two versions against the same database at once: an
older controller does not know the newer data, and would serve it incorrectly.

1. Copy the volumes ([Backups](#backups)). There is no supported downgrade: once a migration has run,
   the way back is to restore this copy.
2. Stop the controllers and keep the volumes: `docker compose stop node`.
3. Set `PEPPERX_VERSION` in `.env` and run `docker compose pull`.
4. Start one controller, so it applies the migrations alone, then the rest. Each pending migration runs in
   its own transaction. Controllers take turns under a database lock; `v0.3.0` images published before
   2026-12-16 do not, so two of them starting at the same moment can collide on the same migration.

   ```bash
   docker compose up -d --wait --scale node=1
   docker compose up -d --wait
   docker compose logs node | grep 'applied migration'
   docker exec pepperx-postgres psql -U pepperx -d pepperx \
     -c 'SELECT version, description FROM schema_migrations ORDER BY version'
   ```

### Upgrading to 0.7.0: keys that cannot be file paths

From 0.7.0 every key must also be a file path, so that NFS and SMB can show it. The 0.7.0 migration renames the keys that cannot be,
and records each rename:

| Rule | What it renames | Example |
|---|---|---|
| `EmptySegment` | An empty part between two slashes | `logs//2026/a.txt` becomes `logs/_/2026/a.txt` |
| `LeadingSlash` | A leading `/` | `/a` becomes `_/a` |
| `DotSegment` | A `.` or `..` part | `a/../b` becomes `a/%2E%2E/b` |
| `NulByte` | A NUL byte | the byte becomes `%00` |
| `LongComponent` | A part over 255 bytes | the part is cut and given a hash of the whole part |
| `FileDirectoryClash` | A key that other keys use as a folder | `a` beside `a/b` becomes `a.file` |
| `TargetTaken` | A renamed key that already existed | `~` and the first 8 hex digits of the old key's SHA-256 go before the extension |

Applications that use one of these keys have to use the new one afterwards. Find out before upgrading with `check-keys`, which prints
what the migration would rename and changes nothing. It reads the database without migrating it, a 0.6.x database as well as a
migrated one, so run it with the 0.7.0 binary and the controllers' settings before step 4 below:

```bash
dotnet PepperX.Server.dll check-keys [--container NAME] [--format text|csv] [--settings FILE]
```

| Option | Meaning |
|---|---|
| `--container NAME` | Only this container |
| `--format text` | One line per key, then a count (the default) |
| `--format csv` | `container,old_key,old_key_base64,new_key,rule`, header row first. A key that is not text has `old_key` empty and its bytes in `old_key_base64` |
| `--settings FILE` | The settings file to read; otherwise the one the server reads, and the same environment variables |

```text
shop: 'logs//2026/a.txt' -> 'logs/_/2026/a.txt' (EmptySegment)
shop: 'base64:Y2ZnAC94' -> 'cfg%00/x' (NulByte)
2 key(s) would be renamed. The upgrade records each rename; GET /v1.0/admin/key-renames lists them afterwards.
```

| Exit code | Meaning |
|---|---|
| 0 | No key would be renamed |
| 3 | Some keys would be renamed; the output lists them |
| 1 | Refused: an unknown option, a `--format` other than `text` or `csv`, or settings with no PostgreSQL database (a Memory-mode controller keeps nothing to check) |

After the upgrade, `GET /v1.0/admin/key-renames` lists each rename, with `Accept: text/csv` as CSV
([Key renames](REST_API.md#key-renames)). The SDKs read them with `EnumerateKeyRenamesAsync` and `ExportKeyRenamesCsvAsync`
(C#), `enumerate_key_renames` and `export_key_renames_csv` (Python), and `enumerateKeyRenames` and `exportKeyRenamesCsv`
(JavaScript).

### Upgrading to 0.4.0

0.4.0 brings Lua scripts and seven schema migrations: 11 ("Lua scripts"), 12 ("Function libraries"), 13 ("Function
library sizes"), 14 ("Search changes logged at commit"), 15 ("Search changes: indexing writes, any isolation, flushes"), 16 ("Search
changes: marks that survive a move to another cluster"), and 17 ("Values whose last change missed their snapshot"). They run when the first 0.4.0 controller starts. 11 to 13 only add tables; 14 to 16 change columns of the search catalog and change log and
replace the change-log triggers. A database that the 0.3.0 images of 2026-12-18 have opened already has 14 to 17, so only 11 to 13
run. 17 marks structured values whose file on disk lacks the last change (see the changelog); the controllers then write those files again. Follow the steps above.

**Stop every controller of a 0.3.0 image from before 2026-12-18 before the first newer controller starts.** Two things go wrong otherwise:

- Migration 14 needs the `extents` table for itself. While an older controller writes, the new controller can exit with `deadlock detected`. The
  migration is then rolled back, and the controller starts once the older controllers are stopped.
- An older controller that keeps running, or is started again, removes change-log rows that the newer controllers need: `SKIPINITIALSCAN` indexes
  lose keys, and `FT.INFO` `max_doc_id` becomes too low. Stop the older controller and create those indexes again.

Migrations 14 and 16 also wait for every open transaction that has read `extents`, such as a running `pg_dump` or an open `psql` session. After
30 seconds the new controller gives up and exits, and the migration is rolled back. Start the controller again once that transaction has ended.

**Create some `SKIPINITIALSCAN` indexes again.** Migration 16 keeps what each index holds, but it cannot bring back what was lost before.
That concerns an index on a database that an unreleased 0.4.0 build of before 2026-12-18 has opened, and one that was moved to another
PostgreSQL cluster with `pg_dump` while it had migration 15 but not 16. `FT.DROPINDEX` it and create it again. From migration 16 on, such
a move loses nothing. Stop every controller while you replace the database under them.

**Write in `READ COMMITTED`.** The search change log relies on it. Leave PostgreSQL's `default_transaction_isolation` at
`read committed` (the default) for the PepperX database. PepperX sets it explicitly for RESP commands and `MULTI`; its other
writing transactions (backups, the expiry sweeper, object writes) use the server default. They stay correct under
`repeatable read` or `serializable`, but then every write of a hash or JSON value adds a row to the change log, also in a container
with no search index, until the row is an hour old.

Scripting is on by default over RESP. Let applications use scripts only when every controller runs 0.4.0:

- A controller on an older version answers `ERR unknown command 'EVAL'`, so behind a load balancer some calls would fail.
- The locks that keep scripts, `MULTI`, and object writes over REST and S3 apart work only when every controller takes them.

To start without scripts, set `PEPPERX_RESP_SCRIPTING_ENABLED=false` on every controller, or `Resp.Scripting.Enabled` to `false` in the
settings file. The script commands are then unknown, as before. Set it back to `true` and restart the controllers when you want them.
Libraries that were stored in the meantime are kept.

### Upgrading to 0.3.0

0.3.0 brings three schema migrations: 8 ("Object versioning"), 9 ("Object attributes", the S3 user
metadata, content headers, checksum, and multipart part layout of each object), and 10 ("Container counter
slots"). They run when the first 0.3.0 controller starts, and only add columns and tables. Every existing container comes up
unversioned, and every existing object reads as version `null` with empty attributes. Coming from
0.2.0, migration 8 fills `version_seq` for every existing row, so the first start on a large database
takes longer than usual.

The `v0.3.0` images were first published on 2026-12-11 with migration 8 only, and republished on
2026-12-13 with migration 9 as well, and twice on 2026-12-16: first with fixes, then with migration 10 and
the fix for Durable controllers that crashed under their first load. The publication of 2026-12-17 adds security fixes for PepperX.Warden and
no migration.
The tag did not change, so `docker compose pull` fetches the new
images with `PEPPERX_VERSION` still at `v0.3.0`, and a controller that has not been recreated since keeps
running the old one. Check that `schema_migrations` lists version 10.

Upgrade every Durable controller together, as above. A controller still on an image from before this release,
the 2026-12-11 `v0.3.0` images included, starts against the upgraded database without complaint but
knows nothing of the new fields. If it updates an object's tags or metadata, it writes the object back
without its user metadata, content headers, checksum, and part layout, and they are gone. Recreate
every controller on the new image before any client relies on those fields. From 0.2.0 or 0.1.x the
procedure is the same, and the first controller runs every migration the database lacks: 8 and 9 from
0.2.0, and 7, 8, and 9 from 0.1.x.

There is no downgrade. An earlier `v0.3.0` image still starts against the migrated database, but it
drops the new fields as described, and an image older than 0.3.0 does not know versions or delete
markers at all. Restore the volume copy instead.

A Memory-mode controller has no database and needs no migration. It starts empty on the new image, as it
does on every restart.

New settings always have defaults, so the settings file needs no change unless you want a different
value. `update.sh` (`update.bat` on Windows) runs `down`, `pull`, and `up` in one step.

Switchboard is upgraded the same way, with `SWITCHBOARD_VERSION`. Restarting it closes every client
connection, so do it in a maintenance window or run two Switchboard instances
([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#single-points-of-failure)).

---

## Converting the storage of 0.4.0 or earlier

Up to 0.4.0, Durable controllers kept their data as `.pxe` files in one directory that all of them shared (`Storage.Driver` `Disk`). This
version keeps it on [storage nodes](STORAGE.md) and does not start on the old files:

```text
PepperX cannot start: Storage.Driver is Disk, which this version no longer runs. Stop every controller, run "dotnet PepperX.Server.dll convert-storage", then set Storage.Driver to Distributed.
```

The command `convert-storage` reads each old file, writes it to the storage nodes in the new format, and reads it back before the database
points to it. PepperX is offline meanwhile. Nothing is deleted: the old files stay until you say so, so there has to be room for
both. A Memory-mode controller has nothing to convert.

**Decide first where the data goes.** One controller can keep it itself, as one copy, in `./data/storage` or the directories in
`PEPPERX_STORAGE_VOLUMES`. Several controllers need [separate storage nodes](STORAGE.md#separate-storage-nodes). Then the command needs the same seeds and
cluster key as the controllers, and it writes three copies.

1. **Back up** the database and the old directory. Once the new version has opened the database, going back means restoring both.
2. **Stop every controller** of the old version and wait a minute. The command refuses to run while the database has seen one in the
   last 60 seconds (`Cluster.NodeDeadAfterSeconds`).
3. **Check the files.** This changes no object. It exits with code 2 if files are damaged, and lists them in `convert-damaged.csv` next to
   the old directory:

   ```bash
   dotnet PepperX.Server.dll convert-storage --verify-only
   ```

4. **Convert.** The command shows from where, to where, under which policy, and how much space it needs, and asks before it starts. Without a
   terminal, add `--yes`. It can be stopped with Ctrl+C at any time, and the same command goes on where it stopped.

   ```text
   PepperX storage conversion
     From        /app/data/extents (old Disk format)
     To          6 storage nodes
     Policy      default (3 copies)
     To convert  48211 extents, 92.4 GiB
     Free space  547.2 GiB; 282.8 GiB needed. The old files stay until you delete them.
   ```

5. **Change the settings file**: set `Storage.Driver` to `Distributed`, or remove the line. Start PepperX, and check your data and
   `GET /v1.0/admin/storage/health`.
6. **Delete the old files** when you are sure that you will not go back. Stop the controllers for it, as in step 2:

   ```bash
   dotnet PepperX.Server.dll convert-storage --delete-old-files
   ```

The command reads the settings file and the variables that the server uses. The old directory is `Storage.Disk.RootDirectory`, or
`PEPPERX_STORAGE_ROOT`.

| Exit code | Meaning |
|---|---|
| 0 | Done |
| 1 | Refused, or stopped before the end. Nothing is half converted; run it again |
| 2 | Everything else is converted, but some files are damaged or missing. PepperX does not start until you restore them from a copy and run the command again, or give them up with `--skip-damaged` |

`convert-unreferenced.csv` lists old files that no database row names. They are not converted.

### In the Docker stack

The new [`docker/compose.yaml`](../docker/compose.yaml) has storage nodes and no longer mounts the old volume `extent-data`, which Docker keeps. Mount it for the conversion. From the
directory of the **old** stack, with its project name (`pepperx` by default):

```bash
docker compose stop node
```

Wait a minute. Then, in the `docker/` directory of the new version, with the same `PEPPERX_PROJECT_NAME`:

```bash
docker compose pull
mkdir -p conversion && chmod 777 conversion          # the lists of damaged files are written here

docker compose run --rm -v pepperx_extent-data:/old/extents -v "$PWD/conversion":/old \
  -e PEPPERX_STORAGE_ROOT=/old/extents node convert-storage --verify-only
docker compose run --rm -v pepperx_extent-data:/old/extents -v "$PWD/conversion":/old \
  -e PEPPERX_STORAGE_ROOT=/old/extents node convert-storage

docker compose up -d --wait
curl http://127.0.0.1:8000/v1.0/admin/storage/health
```

`docker compose run` starts PostgreSQL and the storage nodes first, and applies the migrations. If you keep a settings file of your own, change its `Storage` section
like that of `docker/config/node.json` before. Later, `docker volume rm pepperx_extent-data` deletes the old files.

---

## Backups

PepperX backups and volume copies protect against different failures.

**PepperX backups** are records in the database that pin a point-in-time view of a container or the
whole cluster. They copy no payloads: the extents they reference are kept on the storage nodes while any backup needs
them. They recover from mistakes such as a deleted container or an overwritten key. They do not
protect against losing more storage nodes than the protection policy allows, because they live on the same ones.

```bash
curl -X POST http://127.0.0.1:8000/v1.0/backups -H 'Content-Type: application/json' \
  -d '{"Name":"before-cleanup","Container":"documents"}'
curl http://127.0.0.1:8000/v1.0/backups
curl -X POST http://127.0.0.1:8000/v1.0/backups/<id>/restore -H 'Content-Type: application/json' \
  -d '{"TargetContainer":"documents-restored"}'
```

See [BACKUPS.md](BACKUPS.md) for the reference, retention, and restoring into a fresh database.

**Copies of an object on several storage nodes** protect against losing a disk or a machine, without any action of yours
([STORAGE.md](STORAGE.md#protection-policies)). They do not help after a deletion by mistake or when everything is lost.

**Volume copies** protect against losing everything. Stop the controllers and the storage nodes, then copy the volumes of all of them and the
database:

```bash
cd docker
docker compose stop node storage-1 storage-2 storage-3 storage-4 storage-5 storage-6
docker exec pepperx-postgres pg_dump -U pepperx -d pepperx -Fc > pepperx-metadata.dump
for i in 1 2 3 4 5 6; do
  docker run --rm -v pepperx_storage-$i-data:/data:ro -v "$PWD":/out alpine tar czf /out/storage-$i.tgz -C /data .
done
docker compose up -d --wait
```

In the single-node stack there is one volume, `pepperx-single_storage-data`. The volumes matter most. From them alone, a rehydrate rebuilds the
database. The database dump alone cannot bring back payloads. Restore a volume completely, with its `volume.json`, which says which storage node it belongs
to.

**Object versioning** is a third, finer layer: a versioned container keeps every overwritten,
changed, or deleted value (strings and structured values alike) as a noncurrent version that a client can restore on its own ([VERSIONING.md](VERSIONING.md)).
It lives on the same volumes, so it is not a backup either. Noncurrent versions use disk (or, in
Memory mode, memory) until they are deleted, so give versioned containers a retention setting. The
version retention sweep applies those settings every `Storage.VersionRetentionSweepIntervalSeconds`
(default 300, 10 to 86,400; `PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS`), on one controller at a time
in Durable mode. A container's `NoncurrentBytes` and `NoncurrentVersionCount` show what history costs.

---

## Persistence and recovery

| Volume | Contents | If it is lost |
|---|---|---|
| `storage-1-data` to `storage-6-data`, one for each storage node | Object payloads and data-type snapshots, as shards | One or two of them: nothing is lost with three copies, and repair makes new ones. More: what had all its copies there is gone |
| `storage-data` (`compose.single.yaml`) | The same, as the only copy | The data is gone. Restore from a copy |
| `postgres-data` | Metadata, members, cluster state, analytics, Switchboard's database | Recoverable: `POST /v1.0/admin/rehydrate` with `{"Mode":"Rebuild"}` reconstructs PepperX's metadata from the shards, with structured values as of their last snapshot. Retained extents need `rehydrate --from-backup <id>`. Switchboard's database is rebuilt from `sb.json` |

`docker compose down` keeps the volumes; `docker compose down -v` destroys them. Files that no database row names are counted and
never deleted automatically ([STORAGE.md](STORAGE.md#files-without-a-database-record)). A Memory-mode controller
keeps nothing on disk.

`FLUSHDB`, `FLUSHALL`, and transactions that delete more than 64 keys reply when the keys are deleted in PostgreSQL. The controller then
removes the files and rows in the background as a `TombstoneSweep` job, about 4,000 a second. If it stops meanwhile, any controller goes on. With
fewer keys the files are removed before the reply, except that of a value that somebody still reads: it goes after the last reader.

**Deleted keys can come back in a rebuild from files.** Only PostgreSQL knows that a key is deleted while its file still exists. If
the database is lost in that time and you run `rehydrate` with `Rebuild`, these keys are live again, although the client had its
reply. After a `FLUSHDB` of a million keys that time is about four minutes, and longer if all controllers stop. It does not matter as long
as the database exists, also after a crash of a controller or of PostgreSQL. To see whether files are left, count the rows:
`SELECT count(*) FROM extents WHERE state = 'Deleting';`. After a rebuild in such a case, run the `FLUSHDB` again before clients
write.

**Some commands can be slower for a while after a large flush.** PostgreSQL has to look at each deleted row again as long as a
transaction is open that began before the flush was committed. Until it ends, commands that go over the keys of the container take
longer: with 400,000 deleted rows about 50 ms more for a `FLUSHDB` of a few keys and 120 ms more for `DBSIZE`, and several times
that on a busy machine. Usually the transaction is an `ANALYZE` that autovacuum starts because of the flush; it takes about ten
seconds. A `pg_dump` or a forgotten session can stay open much longer. To find it:
`SELECT pid, backend_type, state, xact_start, query FROM pg_stat_activity WHERE backend_xmin IS NOT NULL ORDER BY xact_start;`.
Afterwards only a few milliseconds remain, until the next vacuum of the table `extents`.

### Rebuild metadata from storage

A rehydrate compares the database with the shards on the storage nodes. `Verify` reports differences, `Repair` adds what the database lacks, and `Rebuild` is for
an empty database. Use `Repair` after you restored an older copy of the database.

```bash
curl -X POST http://127.0.0.1:8000/v1.0/admin/rehydrate -H 'Content-Type: application/json' -d '{"Mode":"Verify"}'
docker compose run --rm node rehydrate --mode Verify          # the same from a container of its own
```

Use the version that wrote the storage, or a later one: 0.6.x cannot read what 0.7.0 records there.

With an empty database, run `rehydrate --mode Rebuild` before the controllers start. The command needs the storage nodes to be up. It gives back objects,
containers, function libraries, and structured values as of their last snapshot, and the protection policies that containers had of their own. The default
policy is made anew, with three copies for separate storage nodes.

Read the report. `SnapshotObjectsMissing` above 0 means that container snapshots came back without some of their objects, and `Drift` names
them with the reason. If a storage node was away, bring it back and run `Repair`, which adds them. After an upgrade, manifests of old
snapshots can lack files until the `SnapshotManifests` job has written them again ([SNAPSHOTS.md](SNAPSHOTS.md#upgrading)).

A single controller holds its volume locked while it runs. The command then answers `PepperX cannot rehydrate: Volume '...' is in use by another process`, so use the
route, or stop the controller first.

---

## Monitoring

| Tool | What | Where |
|---|---|---|
| **Grafana** | PepperX dashboards (HTTP, S3, RESP, MCP, storage, database, runtime, logs, and more) and Switchboard dashboards (traffic, latency, TCP connections, origins, failover) | http://127.0.0.1:3001 ([TELEMETRY.md](TELEMETRY.md)) |
| **Analytics** | Requests, errors, latency, throughput, top keys, and capacity from the last hour to the last month, with no telemetry stack needed | The dashboard's Analytics page, or `GET /v1.0/admin/analytics/*` ([ANALYTICS.md](ANALYTICS.md)) |
| **Cluster and Storage** | Controllers, storage nodes, volumes, repair, and whether the data is safe | The dashboard's Cluster and Storage pages, `GET /v1.0/admin/cluster`, and `GET /v1.0/admin/storage/health` |
| **Request history** | Every REST request with its status and timings | The dashboard's Request history page |
| **Switchboard dashboard** | Origins, health, drain state, live traffic | http://127.0.0.1:3002 |
| **Logs** | `docker compose logs -f node`, `docker compose logs -f switchboard`, or Loki in Grafana | |

What to alert on:

- A storage health other than `Healthy`: `AtRisk` and `Unavailable` at once, `Degraded` if it stays. The bundled Grafana has alerts for this, for
  volumes that fill up or fail, and for repair that cannot go on ([TELEMETRY.md](TELEMETRY.md#alerts)).
- A controller not healthy in Switchboard, or `IsAlive` false in `GET /v1.0/admin/nodes`.
- A rise in 5xx responses or in p99 latency (`PepperX - Overview`, Switchboard's `00 Overview`).
- Free space (`Capacity` in the storage health, `PepperX - Storage`, or `DiskFreeBytes` in analytics, one series for the whole cluster).
- `Extents.Lost` above 0 in the storage health: those objects have to come from a copy.
- PostgreSQL connections close to `max_connections`, and slow queries (`PepperX - Database`).
- Snapshot lag for structured values (`PepperX - Data Types`).
- Scripts that end in a limit or in `busy` (`pepperx_script_runs` by `pepperx_outcome`), and in Durable mode a rise in
  `pepperx_script_retries` ([Lua scripts](#lua-scripts)).
- In Memory mode, memory used against the limit and out-of-memory rejections (`PepperX - Memory`).
- In versioned containers, `NoncurrentBytes` growing without bound (no retention set), visible on the
  dashboard's Capacity page and in `GET /v1.0/admin/stats`.

---

## Lua scripts

What applications can do with scripts is in [SCRIPTING.md](SCRIPTING.md). This section is about running them.

**Settings.** `Resp.Scripting` in the settings file, the variables `PEPPERX_RESP_SCRIPTING_*`, or the dashboard's Settings page
([the full list](RESP_API.md#settings-and-limits)). Every controller of a cluster must have the same values. A controller logs what it
uses when it starts: `scripts are on for RESP: 30000 ms, 67108864 bytes each, 536870912 bytes in all, 100000 commands, 18 at once`.

**Memory.** Scripts may use `MaxTotalMemoryBytes` (512 MiB), and compiled scripts and function libraries `MaxCacheBytes` (64 MiB)
each. In Durable mode the first includes the strings that scripts have written and not committed yet. Scripts that get `memory_limit`
there often write too much in one transaction: split them, or raise `MaxMemoryBytes`.
Both come on top of everything else in the process. Lower these values in a small container.

**Connections (Durable mode).** A running script holds one PostgreSQL connection. `MaxConcurrent` is the number of processors by
default and never more than a quarter of `Database.MaxPoolSize`, so scripts cannot use up the pool.

**What to watch.**

| Sign | Where | What it means |
|---|---|---|
| `time_limit`, `memory_limit`, `command_limit` | `pepperx_script_runs` by `pepperx_outcome`; the panel "Lua Scripts by Outcome" | Scripts are too large. In Memory mode they may have left half of their work |
| `busy` | Same | Scripts found no free place within `BusyReplyThresholdMs` |
| Long waits | `pepperx_script_wait_duration`; the panel "Lua Script p95 Duration and Wait" | Too many or too slow scripts |
| Retries | `pepperx_script_retries` | Durable mode: scripts meet on keys that they do not declare |
| A full cache | `evicted_scripts` and `number_of_cached_scripts` in `INFO` | An application puts values into the source of its scripts instead of `ARGV` |

[TELEMETRY.md](TELEMETRY.md) describes the metrics. `groupBy=scriptCommand` in [analytics](ANALYTICS.md) shows which commands
scripts call.

**Stopping a script.** Connect to any controller, select the database in which the script runs, and send `SCRIPT KILL`, or
`FUNCTION KILL` for a function. It stops every script in that database that has run longer than `BusyReplyThresholdMs` (5
seconds), on every controller.

- `NOTBUSY` means that there is none in that database.
- In Durable mode the writes of the script are undone. It can be stopped at any time before its commit, also while it waits for keys,
  and the time limit covers those waits and every repeated run.
- In Memory mode a script that has written cannot be stopped (`UNKILLABLE`). `MaxDurationMs` ends it. A time series write
  (`TS.ADD`, `TS.MADD`, `TS.INCRBY`, `TS.DECRBY`, `TS.DEL`) in progress is the exception: it goes back, and the script is
  stopped, if the script has not written before it. `SHUTDOWN`, which the
  message names, does not exist in PepperX. If you cannot wait, restart the container, which loses all data of a Memory controller.

**When a controller fails (Durable mode).** PostgreSQL undoes the scripts that were running on it, and releases their keys when it
notices that the connection is gone. Their clients get a connection error and do not know whether the script was done just
before. Scripts, libraries, and finished work are in PostgreSQL, so the other controllers go on with them. See
[HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#scripts-and-job-queues).

**Turning scripts off.** `Resp.Scripting.Enabled` `false` and a restart of each controller. Stored libraries stay.

---

## Factory reset

```bash
cd docker
./factory/reset.sh                    # destroy the stack and its volumes, start it empty, and seed sample data
./factory/reset.sh --empty            # the same, without the seed data
./factory/reset.sh --memory           # the Memory stack
```

`reset.bat` takes the same options on Windows. This deletes every object. It is for development and
demonstrations.

---

## Verifying protocol reachability

Run this after changing any listener configuration. Ports come from `docker/.env`.

```bash
curl -fsS http://127.0.0.1:8000/v1.0/api/health && echo "REST ok"
curl -fsS -o /dev/null http://127.0.0.1:8001/ && echo "S3 ok"
redis-cli -p 6379 PING
curl -fsS http://127.0.0.1:8003/mcp \
  -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}}' | head -c 80
curl -s -o /dev/null -w '%{http_code}\n' --max-time 3 \
  -H 'Connection: Upgrade' -H 'Upgrade: websocket' \
  -H 'Sec-WebSocket-Version: 13' -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' \
  http://127.0.0.1:8002/                                           # expects 101
```

`docker/smoke/smoke.py smoke` checks every surface end to end, including large uploads
([`docker/README.md`](../docker/README.md#smoke-and-load-tests)).

A refused connection on one surface while REST answers usually means that listener's `Hostname` is not
`"*"` in the controller's settings: in a container it must be.

---

## Release checks

Checked by hand before a release, against the highly available stack and the Memory stack.

**Highly available stack:** `smoke.py smoke` passes. `smoke.py load` shows no failures while one controller is
stopped and started, while the stack scales from 2 to 3 controllers, and during `rolling-restart.sh`.

**RedisInsight**, connected to `127.0.0.1:6379` (through Switchboard) and `127.0.0.1:6381` (Memory):

- [ ] The connection opens without warnings, and the database list shows `db0` to `db15`.
- [ ] The browser lists keys, filters by pattern and by type, and shows TTLs.
- [ ] Strings: view, edit, set and remove a TTL.
- [ ] Hashes: add, edit, and delete fields; per-field TTLs show and can be set.
- [ ] Lists: push at both ends, edit an element, remove elements.
- [ ] Sets and sorted sets: add and remove members; edit a score.
- [ ] Streams: entries show with their IDs; consumer groups and pending entries show.
- [ ] JSON: the tree view loads, edits a nested value, adds and removes a key.
- [ ] Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, and vector sets show their type and
  their `INFO`.
- [ ] The workbench runs `FT.CREATE`, `FT.SEARCH`, and `FT.INFO`, and the search view lists the index.
- [ ] Deleting a key of each type works, and a key written over REST appears after a refresh.

---

## Troubleshooting

| Symptom | Likely cause | What to do |
|---|---|---|
| A controller does not start: `This controller would host its storage node in-process, but in-process storage node '...' of another controller is also running on this database` | Two controllers without `Seeds` | Start separate storage nodes and set `PEPPERX_STORAGE_SEEDS` on every controller ([STORAGE.md](STORAGE.md#from-one-node-to-separate-storage-nodes)) |
| A controller does not start: `Storage.Distributed.Seeds is empty, but this database has N separate storage nodes` | `Seeds` is missing in its settings | Set it as on the others |
| A controller does not start and names `convert-storage` | Data or settings of 0.4.0 or earlier | [Convert the storage](#converting-the-storage-of-040-or-earlier) |
| Writes answer `503 StorageUnavailable` | Fewer storage nodes are reachable than the policy needs for a write | `GET /v1.0/admin/storage/nodes` shows `State` and `LastError` of each |
| Every storage node is `Suspect` or `Down`, with `The signature does not match` | The cluster key differs | Use the same key on controllers and storage nodes |
| The same with `x-pepperx-date is N seconds from this storage node's clock` | The clocks differ by more than 5 minutes | Synchronize them |
| A storage node exits with code 2 | Its settings or volumes cannot be used | The line after `PepperX storage node cannot start:` says what to do |
| The storage health stays `Degraded` although all storage nodes are up | Repair cannot place a shard | `Repair.BlockedReason` and `Repair.PausedReason` in the storage health. With too few storage nodes for the policy, add one, or lower the policy with `Reprotect` ([STORAGE.md](STORAGE.md#when-something-fails)) |
| A controller exits at startup with a settings error | An invalid or contradictory setting | The log line names the field and the fix |
| A file stays locked or in use and nobody has it open | Its NFSv3 or SMB client vanished | See who holds it and release it: [Open files and locks](REST_API.md#open-files-and-locks) |
| `502` from Switchboard on every request | No healthy controller | `docker compose ps`, then `docker compose logs node` |
| `CLIENT LIST` shows one address for every client | PROXY protocol is off | [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#proxy-protocol) |
| Every RESP connection closes at once after turning on PROXY protocol | Switchboard sends the header and the controller does not accept it (PepperX v0.2.0, or `Enabled` false, or Switchboard's address not in `TrustedProxies`) | Turn it on in PepperX first, then in Switchboard |
| An MCP over TCP client is disconnected about 40 seconds after `initialize` | The client does not answer the server's pings | Answer `ping` requests ([MCP_API.md](MCP_API.md#keepalive-pings)) |
| An MCP over HTTP client gets "session not found" | Its session's controller was restarted | The client runs `initialize` again; MCP SDKs do this |
| S3 upload refused with `EntityTooLarge` | The object is larger than `Storage.MaxObjectBytes` (or 128 MiB on PepperX v0.2.0) | Use a multipart upload, or raise the limit |
| The dashboard's connect screen cannot reach the server | `PEPPERX_DASHBOARD_SERVER_URL` is not reachable from the browser | Use the REST address the browser can reach (`http://127.0.0.1:8000`) |
| Warden answers `401` to a valid token on some requests, or to every token after a restart | The replicas have different `Auth.TokenEncryptionKey` values, or the key changed | Give every replica the same key; keep the old one in `auth.previousTokenEncryptionKeys` while rotating |
| Warden readiness reports `0 of N nodes healthy` | The replica cannot reach the controllers at `backend.nodeHostname` | `docker compose -f compose.warden.yaml logs node`, then check the host name and ports in `warden/warden.json` |
| Every Warden password sign-in answers `400` | `x-password` and `x-secret-key` are refused without TLS | Put TLS on the edge and set `security.allowSecretsWithoutTls` (the stack sets it), or sign in with a token or a signed request |
| `ERR unknown command 'EVAL'` from some connections | Controllers older than 0.4.0 behind the same load balancer, or `Resp.Scripting.Enabled` `false` | Upgrade every controller ([Upgrading to 0.4.0](#upgrading-to-040)) |
| Clients get `BUSY` | A long script in Memory mode, or more scripts at once than `MaxConcurrent` allows | [Lua scripts](#lua-scripts) |
| `FLUSHDB` or `FLUSHALL` answers `ERR 40P01: deadlock detected` | Other clients wrote several keys of the database at once, or it has a search index; the flush was run four times and lost each time. Nothing was flushed | Send it again, or pause the writers first |
| PostgreSQL `too many clients` | Controllers × `Database.MaxPoolSize` exceeds `max_connections` | Lower the pool size or raise `max_connections` |

---

## Security

PepperX has no authentication of its own: it is backend infrastructure meant to sit behind a service
that does its own access control. [PepperX.Warden](WARDEN.md) is that service when you want one from this
repository: `docker/compose.warden.yaml` authenticates and authorizes every request on every protocol, and its controllers
publish no port. In the plain Docker stack:

- Only Switchboard publishes ports. Put authentication there (API keys or JWT validation on the
  endpoints) before exposing the data plane, or keep it on a private network.
- Change Switchboard's `AdminToken` and `SecretEncryptionKey` in `switchboard/sb.json`, the PostgreSQL
  passwords (in `compose.yaml`, `config/node.json`, `postgres-init/`, and `sb.json`), and Grafana's
  admin password. The committed values are public.
- Change the cluster key (`PEPPERX_STORAGE_CLUSTER_KEY` in `docker/.env`). Whoever has it can read and delete all data on the
  storage nodes. Let only controllers reach port 8010 ([STORAGE.md](STORAGE.md#threat-model)).
- Trust only your load balancers' addresses in `TrustedProxies`.

See [Security](../README.md#security).
