# Docker

A complete PepperX deployment: PostgreSQL, two nodes, the dashboard, and an observability stack
(OpenTelemetry Collector, Prometheus, Tempo, Loki, Grafana). Which of these start, and every published
port, is set in [`.env`](.env); see [Deployment shapes](#deployment-shapes).

That stack runs PepperX in **Durable mode**, which keeps everything in PostgreSQL and extent files. A
second compose file, `compose.memory.yaml`, runs one node in **Memory mode**, which keeps everything in
process memory and persists nothing; see [Memory mode](#memory-mode) and
[MEMORY_MODE.md](../MEMORY_MODE.md). Both run every data type ([DATA_TYPES.md](../DATA_TYPES.md)) and the
Query Engine ([SEARCH.md](../SEARCH.md)).

```bash
cd docker
docker compose up -d
```

| | |
|---|---|
| Dashboard | http://localhost:3000 (connect to `http://localhost:8000`) |
| node1 REST | http://localhost:8000 (Swagger UI at `/swagger`) |
| node2 REST | http://localhost:8010 |
| PostgreSQL | `localhost:5442` |

---

## Layout

| Path | Contents |
|---|---|
| `compose.yaml` | The full stack: PostgreSQL, two nodes, dashboard, observability (profiles select what starts) |
| `compose.memory.yaml` | One Memory-mode node, dashboard, optional observability; no PostgreSQL ([Memory mode](#memory-mode)) |
| `.env` | Profiles, image version, published ports, and the OTLP endpoint, with the defaults |
| `compose.test.yaml` | PostgreSQL and Redis, for running the test suite |
| `server/Dockerfile` | Server image |
| `dashboard/Dockerfile` | Dashboard image (Vite build, served by nginx) |
| `config/` | Settings files mounted into each node (`node1.json`, `node2.json`, `memory.json`) |
| `factory/` | Reset-and-seed scripts |

---

## Images

`compose.yaml` **pulls** published images rather than building them:

| Service | Image |
|---|---|
| node1, node2 | `jchristn77/pepperx-server:v0.2.0` |
| dashboard | `jchristn77/pepperx-dashboard:v0.2.0` |

That means this directory works from a bare checkout of just `docker/`, and that everyone running the
stack gets the same bits rather than whatever their local build produced.

### Building them yourself

From the **repository root**, not from `docker/`:

```bat
build-all.bat v0.2.0          :: both images
build-server.bat v0.2.0       :: just the server
build-dashboard.bat v0.2.0    :: just the dashboard
```

These build for `linux/amd64` and `linux/arm64/v8` on Docker Build Cloud and push both the version tag
and `latest`. Multi-architecture manifests cannot be loaded into the local daemon, which is why they
push rather than `--load`.

To build a single-architecture image locally for testing instead:

```bash
docker build -f docker/server/Dockerfile -t pepperx-server:local .
docker build -f docker/dashboard/Dockerfile -t pepperx-dashboard:local .
```

Both take the repository root as context: the server image needs `src/` and `pepperx.json`, the
dashboard image needs `dashboard/` and `docker/dashboard/nginx.conf`. To run what you just built,
point either compose file at the local repositories and tag; nothing in the YAML changes:

```bash
PEPPERX_SERVER_IMAGE=pepperx-server PEPPERX_DASHBOARD_IMAGE=pepperx-dashboard \
  PEPPERX_VERSION=local docker compose up -d
```

---

## Deployment shapes

`compose.yaml` is one file with two optional [profiles](https://docs.docker.com/compose/how-tos/profiles/).
PostgreSQL, `node1`, and the dashboard always start.

| Profile | Adds |
|---|---|
| `cluster` | `node2`, a second node sharing the database and extent volume |
| `telemetry` | `otel-collector`, `prometheus`, `tempo`, `loki`, `grafana` |

`.env` sets `COMPOSE_PROFILES=cluster,telemetry`, which is the stack as it has always been. Change it
there, or override it for one command:

```bash
docker compose up -d                                  # two nodes + telemetry (the .env default)
COMPOSE_PROFILES=telemetry docker compose up -d       # one node + telemetry
COMPOSE_PROFILES= docker compose up -d                # one node, no bundled telemetry
```

When you change profiles on a running stack, add `--remove-orphans` (or run `docker compose down`
first) so containers from the profile you dropped are stopped.

### The `.env` file

Compose reads `docker/.env` automatically. Every value in it is the previous hard-coded default, so
leaving it alone changes nothing. A variable set in the shell overrides the file.

| Variable | Default | Notes |
|---|---|---|
| `COMPOSE_PROFILES` | `cluster,telemetry` | See above |
| `PEPPERX_PROJECT_NAME` | `pepperx` | Compose project name; prefixes volumes and the network |
| `PEPPERX_VERSION` | `v0.2.0` | Image tag for `pepperx-server` and `pepperx-dashboard` |
| `PEPPERX_SERVER_IMAGE`, `PEPPERX_DASHBOARD_IMAGE` | `jchristn77/pepperx-server`, `jchristn77/pepperx-dashboard` | Image repositories, for running a local build |
| `PEPPERX_TELEMETRY_ENABLED` | `true` | Whether nodes export OTLP at all |
| `PEPPERX_OTLP_ENDPOINT` | `http://otel-collector:4317` | Where nodes send metrics, traces, and logs |
| `PEPPERX_OTLP_PROTOCOL` | `grpc` | `grpc` (4317) or `http/protobuf` (4318) |
| `PEPPERX_POSTGRES_PORT` | `5442` | |
| `PEPPERX_NODE1_REST_PORT` ... `_S3_PORT`, `_WS_PORT`, `_MCP_HTTP_PORT`, `_MCP_TCP_PORT`, `_RESP_PORT` | `8000`-`8004`, `6379` | node1 |
| `PEPPERX_NODE2_REST_PORT` ... `_RESP_PORT` | `8010`-`8014`, `6380` | node2 (`cluster` profile) |
| `PEPPERX_DASHBOARD_PORT` | `3000` | |
| `PEPPERX_DASHBOARD_SERVER_URL` | `http://127.0.0.1:8000` | Pre-filled on the connect screen; keep in step with `PEPPERX_NODE1_REST_PORT` |
| `PEPPERX_OTLP_GRPC_PORT` / `PEPPERX_OTLP_HTTP_PORT` | `4317` / `4318` | Bundled collector (`telemetry` profile) |
| `PEPPERX_PROMETHEUS_PORT`, `PEPPERX_GRAFANA_PORT`, `PEPPERX_LOKI_PORT`, `PEPPERX_TEMPO_PORT` | `9090`, `3001`, `3100`, `3200` | `telemetry` profile |
| `PEPPERX_MEMORY_*` | see [Memory mode](#memory-mode) | Used only by `compose.memory.yaml` |

Only the host side of each mapping changes. Inside the compose network every service keeps its fixed
port, so the node settings files never need to change with `.env`.

### Single node

PepperX is fully supported on one node. Leave `cluster` out of `COMPOSE_PROFILES`. The trade-offs:

- **No redundancy.** If the node stops, the deployment is down until it restarts. PostgreSQL and the
  extent volume are equally single points of failure in either shape, so a second node protects
  against node and host-process failures only.
- **No cross-node checks.** The shared-volume and cross-node behaviors described in
  [Why two nodes](#why-two-nodes) are not exercised. If you will run more nodes in production, test
  with `cluster` at least once.
- **Background work runs on the one node.** The janitor, the expiry sweeper, and rehydration all run
  there. They are designed for any number of nodes, so nothing changes when you add one later.
- **Notifications are node-local in practice.** WebSocket subscribers still receive every event,
  because there is only one node producing them.

Growing later needs no migration: start a second node against the same database and extent volume.

### Running beside another stack

Two things collide when PepperX runs on the same host as another compose stack: published ports and
the observability services. Move the ports in `.env`, leave the `telemetry` profile out, and point
`PEPPERX_OTLP_ENDPOINT` at the collector the other stack already runs.

The nodes resolve `host.docker.internal` to the host (compose adds `host-gateway` for Linux), so a
collector that the other stack publishes on the host's 4317 is reachable as
`http://host.docker.internal:4317`. Telemetry then lands in that stack's Prometheus, Tempo, Loki, and
Grafana, labeled `service_name="PepperX"`.

Example: a stack that already publishes 3000, 3001, 4317, 4318, 8000, 8889, and 9090.

```dotenv
COMPOSE_PROFILES=
PEPPERX_OTLP_ENDPOINT=http://host.docker.internal:4317
PEPPERX_NODE1_REST_PORT=8100
PEPPERX_NODE1_S3_PORT=8101
PEPPERX_NODE1_WS_PORT=8102
PEPPERX_NODE1_MCP_HTTP_PORT=8103
PEPPERX_NODE1_MCP_TCP_PORT=8104
PEPPERX_DASHBOARD_PORT=3010
PEPPERX_DASHBOARD_SERVER_URL=http://127.0.0.1:8100
```

The other values (PostgreSQL 5442, RESP 6379) are kept unless they clash too. If the other stack's
collector is not published on the host, join its Docker network instead and use its service name
(for example `http://otel-collector:4317`) by adding the network to `node1` in a
`compose.override.yaml`. To run with no telemetry at all, set `PEPPERX_TELEMETRY_ENABLED=false`.

Applications in another compose stack can reach PepperX through the host
(`http://host.docker.internal:8100`) or, on a shared network, at `http://node1:8000`.

---

## Memory mode

`compose.memory.yaml` runs one PepperX node in Memory mode: every object, hash, list, stream, JSON
document, sketch, time series, and vector set lives in the node's process memory. There is no
PostgreSQL and no extent volume. It needs server image 0.2.0 or later.

```bash
cd docker
docker compose -f compose.memory.yaml up -d
```

| | |
|---|---|
| Dashboard | http://localhost:3010 (connect to `http://localhost:8100`) |
| node REST | http://localhost:8100 (Swagger UI at `/swagger`) |
| RESP | `redis-cli -p 6381` |
| Grafana | http://localhost:3011 (`telemetry` profile) |

**A Memory-mode node does not persist data.** Stopping, restarting, recreating, or upgrading the
container loses everything in it. `POST /v1.0/admin/restart` refuses unless called with
`?confirmDataLoss=true`, rehydrate is refused, and backups are refused (`NotSupportedInMode`). Use the
Durable stack for anything you need to keep.

**Memory mode is single node.** A Memory node has no shared database, so it cannot coordinate with
anything. Two Memory nodes behind a load balancer are two unrelated datasets: a key written through
one is missing on the other. That is why this file has no `cluster` profile. At startup the node forces
`Cluster.DeleteCoordinationMode` to `Local` and `Notifications.ClusterFanout` to `false`;
`config/memory.json` already sets both, so it logs no warning.

### How the mode is chosen

Mode is the pair `Storage.Driver` and `Database.Type`: `Memory` with `Memory` is Memory mode, `Disk`
with `Postgresql` is Durable mode, and any other pair stops the node at startup with a line naming the
fix. `config/memory.json` sets the Memory pair, and the compose file also sets `PEPPERX_MODE=Memory`,
which sets both fields and wins over the file. `GET /v1.0/api/health` reports `"Mode":"Memory"`, and
RESP `INFO server` reports `pepperx_mode:memory`.

### Memory limit and eviction

| Variable | Default | Meaning |
|---|---|---|
| `PEPPERX_MEMORY_LIMIT` | `2g` | The node container's `mem_limit` |
| `PEPPERX_MEMORY_MAX_BYTES` | `0` | `Storage.Memory.MaxMemoryBytes`; `0` = 75% of what the .NET runtime may use |
| `PEPPERX_MEMORY_EVICTION_POLICY` | `noeviction` | Redis's names: `noeviction`, `allkeys-lru`, `allkeys-lfu`, `allkeys-random`, `volatile-lru`, `volatile-lfu`, `volatile-random`, `volatile-ttl` |

With `0`, the limit follows the container: .NET caps its heap at 75% of the cgroup limit, and the node
takes 75% of that, so the default `2g` gives a data limit of about 1.1 GiB (1207959552 bytes; the
startup line prints it). The rest is headroom for the runtime, connection buffers, and request history.
Set `PEPPERX_MEMORY_MAX_BYTES` to an exact byte count to choose it yourself, and keep it well below
`PEPPERX_MEMORY_LIMIT`, or the kernel kills the container before the node evicts.

Under `noeviction` a write that would pass the limit fails with Redis's `OOM` error. Under the other
policies the node evicts by sampling, as Redis does. The policy and the limit can be changed without a
restart through `PUT /v1.0/admin/settings` (the dashboard's Settings page) or RESP `CONFIG SET`.

### Other variables

| Variable | Default | Notes |
|---|---|---|
| `PEPPERX_MEMORY_PROJECT_NAME` | `pepperx-memory` | Compose project; prefixes containers, volumes, and the network |
| `PEPPERX_MEMORY_VERSION` | empty, so `PEPPERX_VERSION` | Image tag for this stack |
| `PEPPERX_MEMORY_OTLP_ENDPOINT` | `http://otel-collector:4317` | The Memory stack's own collector |
| `PEPPERX_MEMORY_REST_PORT` ... `_S3_PORT`, `_WS_PORT`, `_MCP_HTTP_PORT`, `_MCP_TCP_PORT`, `_RESP_PORT` | `8100`-`8104`, `6381` | |
| `PEPPERX_MEMORY_DASHBOARD_PORT`, `PEPPERX_MEMORY_DASHBOARD_SERVER_URL` | `3010`, `http://127.0.0.1:8100` | Keep the URL in step with the REST port |
| `PEPPERX_MEMORY_OTLP_GRPC_PORT`, `_OTLP_HTTP_PORT`, `_PROMETHEUS_PORT`, `_GRAFANA_PORT`, `_LOKI_PORT`, `_TEMPO_PORT` | `4327`, `4328`, `9091`, `3011`, `3101`, `3201` | `telemetry` profile |

`COMPOSE_PROFILES` applies to this file as well. `telemetry` starts the Memory stack's own collector,
Prometheus, Tempo, Loki, and Grafana, provisioned from the same files as the Durable stack's; `cluster`
means nothing here.

### Running Memory mode beside the Durable stack

The two stacks use different project names, container names, and host ports, so both can run on one
host with no edits:

```bash
docker compose up -d                              # Durable: 8000-8004, 8010-8014, RESP 6379/6380, dashboard 3000
docker compose -f compose.memory.yaml up -d       # Memory:  8100-8104, RESP 6381, dashboard 3010
```

With `telemetry` in `COMPOSE_PROFILES` each stack runs its own observability containers (Grafana on
3001 and 3011). To have one Grafana show both, start the Memory stack without the profile and send its
telemetry to the Durable stack's collector:

```bash
COMPOSE_PROFILES= PEPPERX_MEMORY_OTLP_ENDPOINT=http://host.docker.internal:4317 \
  docker compose -f compose.memory.yaml up -d
```

The Durable nodes and the Memory node never share data, even when their telemetry lands in one place.
Every series carries a `pepperx_mode` label (`Durable` or `Memory`), and Grafana provisions the
`PepperX - Memory` and `PepperX - Data Types` dashboards in both stacks; see
[TELEMETRY.md](../TELEMETRY.md#grafana-dashboards).

---

## Upgrading a Durable stack to 0.2.0

Stop every node, then start every node on 0.2.0. **Do not run 0.1.x and 0.2.0 nodes against the same
database at the same time.** 0.2.0 stores hashes, lists, streams, JSON, and the other new types as
member rows in new tables and writes their snapshots in a new extent format (version 2). A 0.1.x node
knows neither, so in a mixed cluster it would serve those keys incorrectly, and a rehydration it ran
would skip them.

1. Copy both volumes (see [Backups](#backups)). There is no supported downgrade: once migration 7 has
   run, the way back to 0.1.x is to restore this copy.
2. Stop the stack, keeping its volumes:

   ```bash
   docker compose down
   ```

3. Set `PEPPERX_VERSION=v0.2.0` in `.env`, then pull and start:

   ```bash
   docker compose pull
   docker compose up -d --wait
   ```

4. The first node to start applies migration 7 ("Native data types") in one transaction; the others
   find it applied and do nothing. Check it:

   ```bash
   docker compose logs node1 | grep 'applied migration 7'
   docker exec pepperx-postgres psql -U pepperx -d pepperx \
     -c 'SELECT version, description FROM schema_migrations ORDER BY version'
   ```

   Existing objects, RESP strings, TTLs, and container settings are untouched, and the new types work
   at once on every node.

The node settings files need no changes: every 0.2.0 setting has a default. The new Durable keys
(`Storage.StructuredSnapshotDelaySeconds`, `Storage.MaxStructuredWriteBytes`, `Storage.MaxRenderMembers`,
`Storage.MaxJsonDocumentBytes`, `Storage.VectorExactScanThreshold`, the `Resp` pub/sub and transaction
limits, and the `Backups` block) can be added when you want a value other than the default.

This procedure was checked on a v0.1.4 two-node stack: objects and RESP keys written on 0.1.4, both
nodes replaced with 0.2.0 on the same volumes, migration 7 applied once, and everything read back
through the other node, with TTLs intact.

---

## Backups

PepperX backups and volume copies protect a Durable stack against different failures.

**PepperX backups** (0.2.0 and later) are records in the database that pin a point-in-time view of a
container or of the whole node. They copy no payloads: a backup references the extents its objects are
made of, and those extents are kept while any backup needs them, even after the objects are deleted or
replaced. They recover from mistakes (a deleted container, an overwritten key), not from losing a
volume, because they live on the same volumes.

```bash
# Back up one container (leave out Container for the whole node)
curl -X POST http://localhost:8000/v1.0/backups -H 'Content-Type: application/json' \
  -d '{"Name":"before-cleanup","Container":"documents"}'

curl http://localhost:8000/v1.0/backups                          # list
curl -X POST http://localhost:8000/v1.0/backups/<id>/restore \
  -H 'Content-Type: application/json' -d '{"TargetContainer":"documents-restored"}'
curl -X DELETE http://localhost:8000/v1.0/backups/<id>           # release its extents
```

Retention is set by `Backups.RetentionDays` and `Backups.MaxBackups`. Each backup also writes a metadata
export into the extent volume, so `rehydrate --from-backup <id>` can restore it into a fresh database.

**Volume copies** protect against losing a disk or a host. Stop the stack (or at least all writes),
then copy both volumes:

```bash
docker compose stop node1 node2
docker exec pepperx-postgres pg_dump -U pepperx -d pepperx -Fc > pepperx-metadata.dump
docker run --rm -v pepperx_extent-data:/data:ro -v "$PWD":/out alpine \
  tar czf /out/pepperx-extents.tgz -C /data .
docker compose start node1 node2
```

The extent volume matters most: with it alone, `POST /v1.0/admin/rehydrate` with `{"Mode":"Rebuild"}`
rebuilds the database (structured values as of their last snapshot). The database dump alone cannot
bring back payloads.

A Memory-mode node has nothing on disk to copy and refuses backups. Export what you need through the
API before you stop it.

See [BACKUPS.md](../BACKUPS.md) for the full backup and restore reference.

---

## RedisInsight checklist

RedisInsight is checked by hand against both stacks before a release. Connect it to `localhost:6379`
(Durable node1), `localhost:6380` (node2), and `localhost:6381` (Memory), then on each:

- [ ] The connection opens without warnings and the database list shows `db0` to `db15`.
- [ ] The browser lists keys, filters by pattern and by type, and shows TTLs.
- [ ] Strings: view, edit, set and remove a TTL.
- [ ] Hashes: add, edit, and delete fields; per-field TTLs show and can be set.
- [ ] Lists: push at both ends, edit an element, remove elements.
- [ ] Sets and sorted sets: add and remove members; edit a score.
- [ ] Streams: entries show with their ids; consumer groups and pending entries show.
- [ ] JSON: the tree view loads, edits a nested value, adds and removes a key.
- [ ] Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, and vector sets show their type and
  their `INFO` (RedisInsight has no editor for these; the workbench runs their commands).
- [ ] The workbench runs `FT.CREATE`, `FT.SEARCH`, and `FT.INFO`, and the search view lists the index.
- [ ] Deleting a key of each type works, and a key written over REST appears after a refresh.
- [ ] Durable only: an edit through node1 is visible through node2.

---

## Why two nodes

A single-node stack hides the mistakes that only appear with more than one. The important one:
**both nodes mount the same extent volume**. Nodes are stateless and interchangeable, so any node may
be asked to serve any object. Point them at separate volumes and reads will intermittently 404
depending on which node the load balancer picked.

Verify the cluster is really working by writing through one node and reading through the other:

```bash
curl -X PUT 'http://localhost:8000/v1.0/containers/telemetry/object?key=cross.txt' \
  -H 'Content-Type: text/plain' --data-binary 'written on node1'

curl 'http://localhost:8010/v1.0/containers/telemetry/object?key=cross.txt'
# -> written on node1
```

Both nodes appear in `GET /v1.0/admin/nodes` and in the dashboard's Capacity view.

---

## Verifying protocol reachability

Worth running after changing any listener configuration, and the reason this section exists: the
WebSocket and MCP listeners bound loopback when configured with `Hostname: "*"`, which made them
unreachable from outside a container while REST and S3 on the same node worked. The ports were
published and nothing was listening on the interface Docker forwards to.

The in-process test suite cannot catch that: it binds loopback by nature, and on Windows the
wildcard prefix needs a `urlacl` reservation a test run cannot assume. So this check belongs here:

```bash
# REST, S3
curl -fsS http://localhost:8000/v1.0/api/health && echo "REST ok"
curl -fsS -o /dev/null http://localhost:8001/ && echo "S3 ok"

# RESP
redis-cli -p 6379 PING

# MCP: expects a JSON-RPC result, not a connection refusal
curl -fsS http://localhost:8003/mcp \
  -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}}' | head -c 80

# WebSockets: expects 101 Switching Protocols.
# --max-time is required: after a successful upgrade curl holds the connection open forever,
# so without it this command never returns.
curl -s -o /dev/null -w '%{http_code}\n' --max-time 3 \
  -H 'Connection: Upgrade' -H 'Upgrade: websocket' \
  -H 'Sec-WebSocket-Version: 13' -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' \
  http://localhost:8002/
```

A connection refusal from any of these while REST answers means that listener bound the wrong
interface. Check `Hostname` for that protocol in `config/nodeN.json`; it must be `"*"` in a
container.

---

## Ports

These are the defaults; each is a variable in [`.env`](#the-env-file). `node2` publishes the same
protocols on a `+10` offset so both can run on one host:

| Protocol | node1 | node2 |
|---|---|---|
| REST | 8000 | 8010 |
| S3 | 8001 | 8011 |
| WebSockets | 8002 | 8012 |
| MCP (HTTP) | 8003 | 8013 |
| MCP (TCP) | 8004 | 8014 |
| RESP | 6379 | 6380 |

PostgreSQL is published on **5442**, not 5432. The nodes reach it over the compose network and do not
need the mapping at all (it exists so you can inspect metadata with `psql`), and using the default
port would collide with the PostgreSQL most developers already run locally, making the stack refuse
to start over a mapping nothing depends on.

---

## Configuration

See [`config/README.md`](config/README.md). In short: edit `config/nodeN.json`, then
`docker compose restart nodeN`. Settings are read once at startup.

The dashboard is configured by environment variable instead, since it is a static bundle:

| Variable | Default | Notes |
|---|---|---|
| `PEPPERX_SERVER_URL` | `http://127.0.0.1:8000` | Pre-filled on the connect screen |

The container writes it into `config.json` in the web root at startup and the app reads that before
rendering. Note that the **browser** resolves the address: a compose service name like
`http://node1:8000` resolves inside the network and nowhere else. It must also be the REST port
(8000). `docker ps` shows 6379 on the same container, but that is the Redis RESP listener.

An operator's own last-used endpoint takes precedence over this default, so it only affects a
first visit.

Keep production settings out of the repository and mount your own file:

```yaml
volumes:
  - /etc/pepperx/production.json:/app/pepperx.json:ro
```

---

## Factory reset

[`factory/reset.sh`](factory/) (POSIX) and [`factory/reset.bat`](factory/) (Windows) tear the stack
down **including its volumes**, bring it back up clean, and seed sample data:

```bash
./factory/reset.sh                    # reset the Durable stack and seed it
./factory/reset.sh --empty            # reset the Durable stack, leave it empty
./factory/reset.sh --memory           # reset the Memory stack (compose.memory.yaml) and seed it
./factory/reset.sh --memory --empty   # reset the Memory stack, leave it empty
```

With `--memory` the script works on `compose.memory.yaml` and its `PEPPERX_MEMORY_*` ports, and stops
before seeding if the node does not report Memory mode (an image older than 0.2.0).

This deletes every object in the deployment. It is for development and demos.

The seed data exists so the dashboard has something to show: a freshly reset node with an empty Home
view tells you nothing about whether the deployment actually works. It creates four containers, eight
objects exercising all three metadata forms, and enough traffic (including deliberate 404s) to give
the activity chart both series.

---

## Persistence

| Volume | Contents |
|---|---|
| `postgres-data` | Metadata index |
| `extent-data` | Object payloads |

`docker compose down` keeps both. `docker compose down -v` destroys them. See [Backups](#backups) for
copying them.

The Memory stack has no data volume. Its only volumes belong to the bundled telemetry containers.

Losing `postgres-data` is recoverable: the extents are self-describing, so
`POST /v1.0/admin/rehydrate` with `{"Mode":"Rebuild"}` reconstructs the entire database by reading
extent headers off disk, with structured values as of their last snapshot. Objects that were deleted
but kept for a backup (`Retained` extents) are not recovered by a storage-only rebuild; restore them
with `rehydrate --from-backup <id>`. Losing `extent-data` is not recoverable: that is the actual data.
Extent files that no database row names are reported by the janitor and never deleted.

---

## Security

Nothing in this stack is authenticated, and the credentials in `config/` are public knowledge:
they are checked into the repository. This is a development and evaluation stack. Read
[Security](../README.md#security) before putting any of it on a network you do not control.
