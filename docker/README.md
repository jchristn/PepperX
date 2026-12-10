# Docker

Ready-to-run PepperX deployments.

| File | What it runs |
|---|---|
| `compose.yaml` | **Highly available, Durable mode.** Switchboard v7 in front of two or more PepperX nodes, PostgreSQL, the PepperX dashboard, the Switchboard dashboard, and the observability stack. Only Switchboard publishes ports. |
| `compose.memory.yaml` | One Memory-mode node and the dashboard, with optional observability. Keeps everything in process memory and persists nothing. |
| `compose.warden.yaml` | **PepperX.Warden: authentication, RBAC, and multitenancy.** An edge Switchboard in front of two Warden replicas in front of two PepperX nodes, with PostgreSQL and the observability stack. See [PepperX.Warden](#pepperxwarden). |
| `compose.test.yaml` | PostgreSQL, MySQL, SQL Server, and a reference Redis for the automated test suites. Not a deployment. |

```bash
cd docker
docker compose up -d
```

| | |
|---|---|
| PepperX dashboard | http://localhost:3000 (connect to `http://localhost:8000`) |
| REST | http://localhost:8000 (Swagger UI at `/swagger`) |
| S3 | http://localhost:8001 |
| WebSockets | ws://localhost:8002 |
| MCP | http://localhost:8003/mcp, or TCP `localhost:8004` |
| RESP | `redis-cli -p 6379` |
| Switchboard management API | http://localhost:9000 (admin token `sbadmin`) |
| Switchboard dashboard | http://localhost:3002 (sign in to `http://localhost:9000` with the admin token) |
| Grafana | http://localhost:3001 (`admin` / `admin`) |

Every address above is a Switchboard listener. Requests are spread across the nodes, and when a node
stops, Switchboard sends its traffic to the others.
[docs/HIGH_AVAILABILITY.md](../docs/HIGH_AVAILABILITY.md) explains the design, what fails over and
what does not, and the validation results. [docs/OPERATIONS.md](../docs/OPERATIONS.md) covers scaling,
rolling restarts, upgrades, backups, and troubleshooting.

---

## Layout

| Path | Contents |
|---|---|
| `compose.yaml` | The highly available stack ([Services, ports, and credentials](#services-ports-and-credentials)) |
| `compose.memory.yaml` | The single-node Memory-mode stack ([Memory mode](#memory-mode)) |
| `compose.warden.yaml` | The Warden stack ([PepperX.Warden](#pepperxwarden)) |
| `compose.test.yaml` | Test dependencies ([Test dependencies](#test-dependencies)) |
| `.env` | Every variable the stacks read, with its default |
| `warden/` | The Warden stack's settings: `warden.json`, `node.json`, `edge/sb.json`, `postgres-init/`, `grafana/`, `server/Dockerfile`, and `rolling-restart.sh` ([warden/README.md](warden/README.md)) |
| `config/` | PepperX settings files: `node.json` (shared by every Durable node) and `memory.json` |
| `switchboard/sb.json` | Switchboard settings: listeners, origins, endpoints, TCP endpoints, telemetry |
| `switchboard/rolling-restart.sh` | Restarts every node, one at a time, through Switchboard's drain API |
| `postgres-init/` | Creates Switchboard's role and database in the shared PostgreSQL on a fresh volume |
| `smoke/` | Smoke and load tests for the highly available stack and, with `--warden`, the Warden stack |
| `server/Dockerfile`, `dashboard/Dockerfile` | The PepperX images |
| `otel-collector/`, `prometheus/`, `tempo/`, `loki/`, `grafana/` | The observability stack. Grafana has a `PepperX` folder and four `Switchboard` folders, plus a `PepperX.Warden` folder in the Warden stack |
| `factory/` | Reset-and-seed scripts |
| `update.sh`, `update.bat` | Pull the latest registry images and restart, keeping data (not for local builds) |

---

## Services, ports, and credentials

### The highly available stack (`compose.yaml`)

Only `switchboard` publishes ports. Every other container is reachable only on the compose network, by
its service name. Host ports are the defaults in `.env`.

| Container | Image | Host port(s), through Switchboard | Inside the network | What it is |
|---|---|---|---|---|
| `pepperx-switchboard` | `jchristn77/switchboard:v7.0.0` | all of those below | | Load balancer and the only published container |
| `pepperx-node-<n>` | `jchristn77/pepperx-server:v0.2.0` | `8000` REST, `8001` S3, `8002` WebSockets, `8003` MCP over HTTP, `8004` MCP over TCP, `6379` RESP | `node:8000`-`8004`, `node:6379` | PepperX nodes (`PEPPERX_NODES`, 2 by default) |
| `pepperx-switchboard` | | `9000` management API | `switchboard:9000` | Switchboard's management API (`/_sb/v1.0/`) |
| `pepperx-dashboard` | `jchristn77/pepperx-dashboard:v0.2.0` | `3000` | `dashboard:80` | PepperX dashboard |
| `pepperx-grafana` | `grafana/grafana:11.4.0` | `3001` | `grafana:3000` | Grafana (`telemetry` profile) |
| `pepperx-switchboard-ui` | `jchristn77/switchboard-ui:v7.0.0` | `3002` | `switchboard-ui:80` | Switchboard dashboard |
| `pepperx-postgres` | `postgres:17` | none | `postgres:5432` | Databases `pepperx` and `switchboard` |
| `pepperx-otel-collector` | `otel/opentelemetry-collector-contrib:0.115.1` | none | `otel-collector:4317` (gRPC), `:4318` (HTTP) | OTLP collector (`telemetry`) |
| `pepperx-prometheus` | `prom/prometheus:v3.1.0` | none | `prometheus:9090` | Metrics (`telemetry`) |
| `pepperx-tempo` | `grafana/tempo:2.7.0` | none | `tempo:3200` | Traces (`telemetry`) |
| `pepperx-loki` | `grafana/loki:3.3.2` | none | `loki:3100` | Logs (`telemetry`) |

Volumes: `postgres-data`, `extent-data` (shared by every node), `switchboard-logs`, `prometheus-data`,
`tempo-data`, `loki-data`, `grafana-data`. `docker compose down -v` deletes them.

### Credentials

**Every credential here is a public default.** Change them before the stack is reachable by anyone
else; see [Security](../docs/OPERATIONS.md#security).

| What | Where you use it | Credential | Set in |
|---|---|---|---|
| Switchboard dashboard (http://localhost:3002), password sign-in | Server URL `http://localhost:9000` | `admin@switchboard` (or `admin`) / `password` | Switchboard's database, on first start. Change it on the **Users** page |
| Switchboard dashboard, token sign-in, and the management API | `Authorization: Bearer sbadmin` on `http://localhost:9000/_sb/v1.0/...` | `sbadmin` | `switchboard/sb.json`, `Management.AdminToken` |
| Switchboard secret encryption | Encrypts secrets Switchboard stores in its database | all-zero key | `switchboard/sb.json`, `Management.SecretEncryptionKey` |
| Grafana (http://localhost:3001) | Sign-in | `admin` / `admin` | `compose.yaml`, `GF_SECURITY_ADMIN_USER` / `_PASSWORD` |
| PostgreSQL, PepperX database | `docker exec -it pepperx-postgres psql -U pepperx` | `pepperx` / `pepperx`, database `pepperx` | `compose.yaml` (`POSTGRES_*`) and `config/node.json` (`Database`) |
| PostgreSQL, Switchboard database | `docker exec -it pepperx-postgres psql -U switchboard -d switchboard` | `switchboard` / `switchboard`, database `switchboard` | `postgres-init/10-switchboard.sql` and `switchboard/sb.json` (`Database`) |
| S3 (`http://localhost:8001`) | AWS CLI and SDKs | access key `pepperx`, secret key `pepperx`, region `us-west-1`; anonymous requests are also accepted | `config/node.json`, `S3` |
| PepperX REST, WebSockets, MCP, RESP, dashboard (http://localhost:3000) | | none: PepperX has no authentication. Connect the dashboard to `http://localhost:8000` | |

### The Memory-mode stack (`compose.memory.yaml`)

One container per service; each publishes its own port.

| Container | Host port | Credentials |
|---|---|---|
| `pepperx-memory-node` | `8100` REST, `8101` S3, `8102` WebSockets, `8103` MCP over HTTP, `8104` MCP over TCP, `6381` RESP | S3 `pepperx` / `pepperx` (`config/memory.json`); otherwise none |
| `pepperx-memory-dashboard` | `3010` (connect to `http://localhost:8100`) | none |
| `pepperx-memory-grafana` | `3011` | `admin` / `admin` |
| `pepperx-memory-otel-collector` | `4327` (gRPC), `4328` (HTTP) | none |
| `pepperx-memory-prometheus`, `-tempo`, `-loki` | `9091`, `3201`, `3101` | none |

The telemetry containers run only with the `telemetry` profile.

### The Warden stack (`compose.warden.yaml`)

See [PepperX.Warden](#pepperxwarden): only the edge Switchboard publishes ports. The Warden dashboard
(http://127.0.0.1:3000) signs in the system administrator `admin@pepperx` with `password`, Warden's built-in
default. Change it in production. On the first start the default tenant gets an example container, `example`,
holding `hello.txt` ([warden/README.md](warden/README.md#signing-in)).

### Test dependencies (`compose.test.yaml`)

| Container | Image | Host port | Credentials |
|---|---|---|---|
| `pepperx-test-postgres` | `postgres:17` | `5433` | `pepperx_test` / `pepperx_test`, database `pepperx_test` |
| `pepperx-test-redis` | `redis:8.12.1` | `6391` | none |
| `pepperx-test-mysql` | `mysql:8.4` | `3307` | `root` / `Test_Passw0rd` |
| `pepperx-test-sqlserver` | `mcr.microsoft.com/mssql/server:2022-latest` | `14333` | `sa` / `Test_Passw0rd` |

---

## The highly available stack

```
             clients, browsers, operators
                           │
   8000 REST  8001 S3  8002 WS  8003 MCP  8004 MCP/TCP  6379 RESP
   9000 management  3000 dashboard  3001 Grafana  3002 Switchboard UI
                           │
                  ┌────────┴────────┐
                  │   switchboard   │  health checks, failover, load balancing, drain
                  └────────┬────────┘
           ┌───────────────┼───────────────┐
        node-1          node-2   ...    node-N        PepperX, Durable mode
           └───────────────┼───────────────┘
              postgres (pepperx + switchboard databases)
              extent-data volume (shared by every node)
```

- **Nodes.** `node` is one scalable service with `PEPPERX_NODES` replicas (2 by default). Every
  replica mounts `config/node.json` and the `extent-data` volume. Each one generates its own cluster
  node ID at startup, so the replicas are distinct cluster members. Containers are named
  `<project>-node-<n>`.
- **Switchboard** resolves the service name `node` every 5 seconds and keeps one origin instance per
  replica, so adding or removing a node needs no configuration change. It checks each node's
  `/v1.0/api/health` every 2 seconds. A node's S3, WebSockets, MCP, and RESP instances follow its
  REST health check.
- **Nothing else publishes a port.** PostgreSQL, the nodes, and the telemetry containers are reachable
  only on the compose network. Use `docker exec -it pepperx-postgres psql -U pepperx` to inspect the
  database.

```bash
docker compose up -d --scale node=3                        # a third node
SB=http://localhost:9000 ./switchboard/rolling-restart.sh  # restart every node without failed requests
```

### Images

| Service | Image |
|---|---|
| `node` | `jchristn77/pepperx-server:v0.2.0` |
| `dashboard` | `jchristn77/pepperx-dashboard:v0.2.0` |
| `switchboard` | `jchristn77/switchboard:v7.0.0` |
| `switchboard-ui` | `jchristn77/switchboard-ui:v7.0.0` |

The stack pulls published images, so this directory works from a bare checkout of just `docker/`.

### PROXY protocol

RESP and MCP over TCP are proxied at the TCP level. Their origins in `switchboard/sb.json` set
`MaxParallelRequests` to 10000: for a TCP origin it caps the open connections per node, and Switchboard's
default of 10 refused the 21st RESP client of a two-node stack.

Without help, a node would see Switchboard's address
as every client's address. Switchboard can send a PROXY protocol v2 header with the client's real
address, and PepperX can accept it. The nodes are already configured to accept it from the compose
network (`PEPPERX_PROXY_PROTOCOL`, `PEPPERX_TRUSTED_PROXIES`).

To turn it on, set `"ProxyProtocol": "V2"` on the `pepperx-resp` and `pepperx-mcp-tcp` TCP endpoints in
`switchboard/sb.json` and restart Switchboard. `CLIENT LIST` then shows each client's own address.
**This needs a PepperX server newer than v0.2.0.** A v0.2.0 node closes connections that start with the
header, so leave it at `None` until the image is upgraded.

---

## Variables (`.env`)

Compose reads `docker/.env` automatically. A variable set in the shell, or in a file passed with
`--env-file`, overrides it. Only the host side of each port mapping changes; inside the network every
service keeps its fixed port, so `config/` and `switchboard/sb.json` never change with `.env`.

| Variable | Default | Notes |
|---|---|---|
| `COMPOSE_PROFILES` | `telemetry` | `telemetry` starts otel-collector, Prometheus, Tempo, Loki, and Grafana. Empty for none |
| `PEPPERX_PROJECT_NAME` | `pepperx` | Compose project; prefixes containers, volumes, and the network |
| `PEPPERX_NODES` | `2` | Node replicas. `--scale node=N` changes it at run time |
| `PEPPERX_VERSION` | `v0.2.0` | Tag of `pepperx-server` and `pepperx-dashboard` |
| `PEPPERX_SERVER_IMAGE`, `PEPPERX_DASHBOARD_IMAGE` | `jchristn77/pepperx-server`, `jchristn77/pepperx-dashboard` | Image repositories, for running a local build |
| `SWITCHBOARD_VERSION` | `v7.0.0` | Tag of `switchboard` and `switchboard-ui` |
| `SWITCHBOARD_IMAGE`, `SWITCHBOARD_UI_IMAGE` | `jchristn77/switchboard`, `jchristn77/switchboard-ui` | |
| `PEPPERX_PROXY_PROTOCOL` | `true` | Nodes accept a PROXY protocol v2 header on RESP and MCP over TCP |
| `PEPPERX_TRUSTED_PROXIES` | `172.16.0.0/12,192.168.0.0/16,10.0.0.0/8` | Addresses allowed to send the header |
| `PEPPERX_TELEMETRY_ENABLED` | `true` | Whether nodes export OTLP |
| `PEPPERX_OTLP_ENDPOINT` | `http://otel-collector:4317` | Where nodes send metrics, traces, and logs |
| `PEPPERX_OTLP_PROTOCOL` | `grpc` | `grpc` (4317) or `http/protobuf` (4318) |
| `PEPPERX_REST_PORT` ... `PEPPERX_S3_PORT`, `PEPPERX_WS_PORT`, `PEPPERX_MCP_HTTP_PORT`, `PEPPERX_MCP_TCP_PORT`, `PEPPERX_RESP_PORT` | `8000`-`8004`, `6379` | Switchboard's data-plane listeners |
| `PEPPERX_MANAGEMENT_PORT` | `9000` | Switchboard management API |
| `PEPPERX_DASHBOARD_PORT`, `PEPPERX_GRAFANA_PORT`, `PEPPERX_SWITCHBOARD_UI_PORT` | `3000`, `3001`, `3002` | The three web UIs, through Switchboard |
| `PEPPERX_DASHBOARD_SERVER_URL` | `http://127.0.0.1:8000` | Pre-filled on the dashboard's connect screen; keep in step with `PEPPERX_REST_PORT` |
| `PEPPERX_MEMORY_*` | see [Memory mode](#memory-mode) | Only `compose.memory.yaml` reads these |
| `WARDEN_*` | see [PepperX.Warden](#pepperxwarden) | Only `compose.warden.yaml` reads these (it also reads `COMPOSE_PROFILES`, `SWITCHBOARD_*`, and the `PEPPERX_TELEMETRY_ENABLED` and `PEPPERX_OTLP_*` node telemetry variables) |

### Running beside another stack

Give the stack its own project name and ports in an env file:

```dotenv
# ha-test.env
PEPPERX_PROJECT_NAME=pepperx-test
PEPPERX_REST_PORT=18000
PEPPERX_S3_PORT=18001
PEPPERX_WS_PORT=18002
PEPPERX_MCP_HTTP_PORT=18003
PEPPERX_MCP_TCP_PORT=18004
PEPPERX_RESP_PORT=16379
PEPPERX_MANAGEMENT_PORT=19000
PEPPERX_DASHBOARD_PORT=13000
PEPPERX_GRAFANA_PORT=13001
PEPPERX_SWITCHBOARD_UI_PORT=13002
PEPPERX_DASHBOARD_SERVER_URL=http://127.0.0.1:18000
```

```bash
docker compose --env-file ha-test.env up -d
```

Copy the other values from `.env` into the file: `--env-file` replaces `.env` rather than adding to it.

To send telemetry to a collector another stack already runs, leave out the `telemetry` profile and
set `PEPPERX_OTLP_ENDPOINT=http://host.docker.internal:4317` (compose maps `host.docker.internal` to
the host on Linux too). Change `Telemetry.Otlp.Endpoint` in `switchboard/sb.json` to match.

### Running a local build

```bash
docker build -f docker/server/Dockerfile -t pepperx-server:local .        # from the repository root
docker build -f docker/dashboard/Dockerfile -t pepperx-dashboard:local .
PEPPERX_SERVER_IMAGE=pepperx-server PEPPERX_DASHBOARD_IMAGE=pepperx-dashboard \
  PEPPERX_VERSION=local docker compose up -d
```

`build-all.sh` and `build-all.bat` (and `build-server.*` and `build-dashboard.*`) in the repository
root build multi-architecture images (`linux/amd64`, `linux/arm64/v8`) on Docker Build Cloud and push
them.

To update a local build, run the same `docker build` commands again, then the same `docker compose up -d`:
compose recreates the containers whose image changed and keeps the volumes. `update.sh` and `update.bat` are
for registry images: a local tag has nothing to pull, so their pull fails ("pull access denied"), and they
name the local images and stop. They stop the stack before pulling, so start it again with `docker compose up -d`.

---

## Smoke and load tests

```bash
cd docker/smoke
python3 -m venv .venv && .venv/bin/pip install -r requirements.txt
.venv/bin/python smoke.py smoke                  # every surface once, with 1 GiB uploads
.venv/bin/python smoke.py load --seconds 120     # every surface in a loop; run it while stopping a node
.venv/bin/python smoke.py client-list            # RESP CLIENT LIST as a node sees it
```

The script reads the same `PEPPERX_*_PORT` variables as compose (load them with
`set -a; . ./ha-test.env; set +a`), or takes `--host` and `--rest-port` and the other `--*-port` options.

- **`smoke`:** REST CRUD; a WebSocket round trip; MCP over HTTP (checking that a session stays on one
  node); MCP over TCP; RESP `SET`/`GET`, pub/sub across two connections, and `BLPOP` woken from another
  connection; an S3 single upload, an S3 multipart upload, and a REST upload, each read back and
  compared by SHA-256.
- **`load`:** keeps every surface busy and reports failures per surface. Use it while you stop a node,
  scale, or run `switchboard/rolling-restart.sh`.

For the Warden stack, seed it first (`factory/reset.sh --warden`), then add `--warden`:

```bash
.venv/bin/python smoke.py smoke --warden --s3-mib 64                # every surface, then the breach checks
.venv/bin/python smoke.py breach --warden                           # only the breach checks
.venv/bin/python smoke.py load --warden --seconds 300 --failover    # load with the failover drills
```

- **Credentials** come from `warden/seed/credentials.local.json` (`--credentials`): tenant `acme`'s seed
  credential runs every surface. Ports default to the `WARDEN_*_PORT` variables.
- **Breach checks** (in `smoke`, or alone with `breach`), per protocol: no credentials and a wrong
  secret are refused, `acme`'s Viewer credential cannot write, and `globex` cannot read, list, select,
  or subscribe its way to `acme`'s containers, keys, or messages, even under the same names.
- **Failover drills** (`--failover`, needs `docker`): while the load runs, stop one node, then one
  Warden replica, then the other node, starting each again after `--drill-seconds` (20), then restart
  PostgreSQL. The per-surface counts show what failed.
- The four wrong-secret checks count as failed sign-ins. Warden refuses every sign-in from an address
  after 10 failures in 5 minutes (the administrator API key too), so run the breach checks at most
  twice in five minutes from one machine.

---

## Memory mode

`compose.memory.yaml` runs one PepperX node in Memory mode, with every value in the node's process
memory: no PostgreSQL and no extent volume. See [docs/MEMORY_MODE.md](../docs/MEMORY_MODE.md).

```bash
docker compose -f compose.memory.yaml up -d
```

| | |
|---|---|
| Dashboard | http://localhost:3010 (connect to `http://localhost:8100`) |
| REST | http://localhost:8100 |
| RESP | `redis-cli -p 6381` |
| Grafana | http://localhost:3011 (`telemetry` profile) |

**A Memory-mode node does not persist data**, and **it is single node by design**. A Memory node shares
nothing, so two of them behind a load balancer would be two unrelated datasets. That is why this
stack has no Switchboard.

| Variable | Default | Meaning |
|---|---|---|
| `PEPPERX_MEMORY_LIMIT` | `2g` | The node container's memory limit |
| `PEPPERX_MEMORY_MAX_BYTES` | `0` | `Storage.Memory.MaxMemoryBytes`; `0` = 75% of what the .NET runtime may use (about 1.1 GiB with `2g`) |
| `PEPPERX_MEMORY_EVICTION_POLICY` | `noeviction` | Redis's policy names |
| `PEPPERX_MEMORY_PROJECT_NAME` | `pepperx-memory` | Compose project |
| `PEPPERX_MEMORY_VERSION` | empty, so `PEPPERX_VERSION` | Image tag |
| `PEPPERX_MEMORY_OTLP_ENDPOINT` | `http://otel-collector:4317` | The Memory stack's own collector |
| `PEPPERX_MEMORY_REST_PORT` ... `_RESP_PORT` | `8100`-`8104`, `6381` | |
| `PEPPERX_MEMORY_DASHBOARD_PORT`, `PEPPERX_MEMORY_DASHBOARD_SERVER_URL` | `3010`, `http://127.0.0.1:8100` | |
| `PEPPERX_MEMORY_OTLP_GRPC_PORT`, `_OTLP_HTTP_PORT`, `_PROMETHEUS_PORT`, `_GRAFANA_PORT`, `_LOKI_PORT`, `_TEMPO_PORT` | `4327`, `4328`, `9091`, `3011`, `3101`, `3201` | `telemetry` profile |

The Memory stack uses its own project name and ports, so it runs beside the highly available stack
with no edits.

---

## PepperX.Warden

`compose.warden.yaml` puts PepperX.Warden in front of PepperX: every request is authenticated, scoped
to one tenant, authorized, and accounted for, on every protocol. PepperX itself is unchanged and still
has no authentication: `compose.yaml` and `compose.memory.yaml` keep working exactly as before. Warden
ships as container images and compose files only; there are no native installers.

> **Not released yet.** All six data planes and the management API work, and the stack starts and
> reports ready, with the Warden dashboard on 3000. The failover drills (W14.7,
> `smoke.py load --warden --failover`) have not been run yet. See `WARDEN_PLAN.md`.

```bash
cd docker
docker compose -f compose.warden.yaml up -d
curl http://127.0.0.1:8000/v1.0/api/ready
```

The published ports are the same as `compose.yaml`'s, so run one of the two stacks at a time, or move
one of them ([Running beside another stack](#running-beside-another-stack); the Warden stack's
variables are `WARDEN_PROJECT_NAME` and the `WARDEN_*_PORT` variables below).

### Images

Neither the Warden images nor a PepperX server with the changes Warden needs (newer than v0.2.0) are
published yet, so build them from this repository and point the stack at them:

```bash
docker build -f docker/warden/server/Dockerfile -t pepperx-warden:local .   # from the repository root
docker build -f docker/warden/dashboard/Dockerfile -t pepperx-warden-dashboard:local .
docker build -f docker/server/Dockerfile -t pepperx-server:local .
cd docker
WARDEN_IMAGE=pepperx-warden WARDEN_DASHBOARD_IMAGE=pepperx-warden-dashboard WARDEN_VERSION=local \
  WARDEN_NODE_IMAGE=pepperx-server WARDEN_NODE_VERSION=local \
  docker compose -f compose.warden.yaml up -d
```

`build-warden.sh` and `build-warden.bat` in the repository root build and push the multi-architecture
`jchristn77/pepperx-warden` image; `build-warden-dashboard.*` builds `jchristn77/pepperx-warden-dashboard`.
`build-all.*` builds both.

### Topology

```
                      clients, browsers, operators
                                  │
   8000 REST  8001 S3  8002 WS  8003 MCP  8004 MCP/TCP  6379 RESP
   9000 Warden management  9001 edge management
   3000 Warden dashboard   3001 Grafana   3002 edge dashboard
   9090 Prometheus and 3200 Tempo (127.0.0.1, not through the edge)
                                  │
                      ┌───────────┴───────────┐
                      │    edge (Switchboard) │  L7 pass-through for HTTP,
                      │                       │  L4 with PROXY v2 for RESP and MCP over TCP
                      └───────────┬───────────┘
                   ┌──────────────┴──────────────┐
               warden-1                      warden-2         authenticate, resolve the tenant,
                   │                             │            authorize, rewrite names, account
                   └──────────────┬──────────────┘
                   ┌──────────────┴──────────────┐
                node-1                        node-2          PepperX, Durable mode, no ports published
                   └──────────────┬──────────────┘
         postgres (databases pepperx, warden, edge)   extent-data volume (shared by the nodes)
```

- **The edge** is the vanilla Switchboard image and the only container that publishes ports. It resolves
  the service name `warden` into one origin per replica and checks each replica's `/v1.0/api/ready`
  every 2 seconds; a replica that is not ready (no database, no healthy node, or draining) gets no
  traffic on any surface. MCP over HTTP sessions stay on one replica (`MCP-Session-Id` affinity). RESP
  and MCP over TCP carry each client's address to Warden in a PROXY v2 header.
- **Warden** runs `WARDEN_REPLICAS` replicas (2). Each one serves the management API on 9000 and the six
  data planes through an embedded Switchboard, whose origins are the `node` service. Replicas share the
  token and secret keys, the database, and a shared state container (`wx-system-state`) on the nodes for
  rate limits and cache invalidation. Singleton jobs (pruning, the reconciler) run on whichever replica
  holds the database lease.
- **The nodes** (`WARDEN_NODES`, 2) publish nothing: in this stack PepperX is reachable only through
  Warden. They trust forwarded addresses and PROXY v2 headers from the compose network
  (`warden/node.json`).

### Services, ports, and credentials

Host ports are the defaults in `.env`.

| Container | Image | Host port(s), through the edge | Inside the network | What it is |
|---|---|---|---|---|
| `pepperx-warden-edge` | `jchristn77/switchboard:v7.0.0` | all of those below, except Prometheus and Tempo | `edge:9001` (its management API) | The edge, and the published entry point |
| `pepperx-warden-warden-<n>` | `jchristn77/pepperx-warden:v0.2.0` | `8000` REST, `8001` S3, `8002` WebSockets, `8003` MCP over HTTP, `8004` MCP over TCP, `6379` RESP, `9000` management API | `warden:8000`-`8004`, `warden:6379`, `warden:9000` | Warden replicas (`WARDEN_REPLICAS`) |
| `pepperx-warden-node-<n>` | `jchristn77/pepperx-server` (`WARDEN_NODE_VERSION`) | none | `node:8000`-`8004`, `node:6379` | PepperX nodes (`WARDEN_NODES`) |
| `pepperx-warden-edge` | | `9001` edge management API | `edge:9001` | Switchboard's management API (`/_sb/v1.0/`) |
| `pepperx-warden-dashboard` | `jchristn77/pepperx-warden-dashboard:v0.2.0` | `3000` | `warden-dashboard:80` | Warden dashboard |
| `pepperx-warden-grafana` | `grafana/grafana:11.4.0` | `3001` | `grafana:3000` | Grafana (`telemetry` profile) |
| `pepperx-warden-edge-ui` | `jchristn77/switchboard-ui:v7.0.0` | `3002` | `edge-ui:80` | The edge's dashboard |
| `pepperx-warden-postgres` | `postgres:17` | none | `postgres:5432` | Databases `pepperx`, `warden`, and `edge` |
| `pepperx-warden-prometheus` | as in `compose.yaml` | `127.0.0.1:9090`, directly (not through the edge) | `prometheus:9090` | Metrics (`telemetry` profile), linked from the dashboard's Home |
| `pepperx-warden-tempo` | as in `compose.yaml` | `127.0.0.1:3200`, directly (not through the edge) | `tempo:3200` | Traces (`telemetry` profile); its HTTP API, linked from the dashboard's Home |
| `pepperx-warden-otel-collector`, `-loki` | as in `compose.yaml` | none | as in `compose.yaml` | Observability (`telemetry` profile) |

Volumes: `postgres-data`, `extent-data`, `edge-logs`, `prometheus-data`, `tempo-data`, `loki-data`,
`grafana-data`, prefixed with `pepperx-warden_`. `docker compose -f compose.warden.yaml down -v` deletes them.

**Every credential here is a public default.** Change them before the stack is reachable by anyone
else.

| What | Where you use it | Credential | How to change it |
|---|---|---|---|
| Warden system administrator | Dashboard sign-in (http://127.0.0.1:3000) and `POST /v1.0/token` on the management API | `admin@pepperx` / `password` (Warden's built-in default) | In the dashboard or the management API. Change it in production |
| Warden administrator API key | `x-api-key: <key>` on the management API (`http://127.0.0.1:9000`); acts as a system administrator | `pepperx-warden-dev-admin-key-not-for-production` | `WARDEN_ADMIN_API_KEY` in `.env` (empty for none) |
| Warden token key | Encrypts and signs every bearer token; shared by every replica | base64 of `dev-token-key-not-for-production` | `WARDEN_TOKEN_KEY` (`openssl rand -base64 32`). Changing it signs everyone out |
| Warden secret key | Encrypts stored credential secrets | base64 of `dev-secretkey-not-for-production` | `WARDEN_SECRET_KEY`. Stored secrets need the old key: rotate, do not just replace |
| Seeded users (`factory/reset.sh --warden`) | Dashboard sign-in, in tenant `acme` or `globex`: `admin@` (tenant administrator, badged Tenant admin), `editor@` (`Editor`, badged Operator), `viewer@` (`Viewer` only, badged Viewer), and `publisher@` (`Viewer`, plus the custom `ReportPublisher` role on `reports`, badged Operator because it may write objects), each `@acme.example` and `@globex.example` | `acme-password-not-for-production`, `globex-password-not-for-production` | Through the management API or the Warden dashboard, or `--empty` to seed nothing |
| Seeded credentials | `x-access-key` and `x-secret-key`, S3, RESP `AUTH` | generated at seeding, in `warden/seed/credentials.local.json` (git-ignored) | Rotate through the management API; re-running `factory/seed_warden.py` keeps working secrets in the file |
| PostgreSQL, Warden database | `docker exec -it pepperx-warden-postgres psql -U warden -d warden` | `warden` / `warden` | `warden/postgres-init/10-warden.sql` and `warden/warden.json` (`database`) |
| PostgreSQL, PepperX database | `docker exec -it pepperx-warden-postgres psql -U pepperx` | `pepperx` / `pepperx` | `compose.warden.yaml` (`POSTGRES_*`) and `warden/node.json` (`Database`) |
| PostgreSQL, edge database | `docker exec -it pepperx-warden-postgres psql -U edge -d edge` | `edge` / `edge` | `warden/postgres-init/10-warden.sql` and `warden/edge/sb.json` (`Database`) |
| Edge management API and dashboard (http://127.0.0.1:3002) | `Authorization: Bearer sbadmin` on `http://127.0.0.1:9001/_sb/v1.0/...`; dashboard password sign-in `admin` / `password` | `sbadmin` | `warden/edge/sb.json`, `Management.AdminToken`; the password on the dashboard's **Users** page |
| Edge secret encryption | Encrypts secrets the edge stores | all-zero key | `warden/edge/sb.json`, `Management.SecretEncryptionKey` |
| Grafana (http://127.0.0.1:3001) | Sign-in | `admin` / `admin` | `compose.warden.yaml`, `GF_SECURITY_ADMIN_USER` / `_PASSWORD` |
| Node S3 static keys | Not reachable from outside: nodes publish no port | `pepperx` / `pepperx` | `warden/node.json`, `S3` |

`warden/warden.json` also sets `security.allowSecretsWithoutTls`: passwords and secrets cross the edge
without TLS. Put TLS on the edge's listeners before using real credentials.

**Signing in to the dashboard.** Open http://127.0.0.1:3000 and sign in as `admin@pepperx` with `password`,
Warden's built-in bootstrap administrator; the system tenant's ID is `default`. The dashboard has no API-key
sign-in; the administrator API key is for the management API and scripts. The administrator is created once, in
the shared `warden` database, by whichever replica starts first, so the sign-in works whichever replica answers and
after replicas are recreated. Change the password in the dashboard, or start over with `factory/reset.sh --warden`.
A database created by an earlier release keeps its administrator and its system tenant `ten_default`; reset to
get the new defaults. `factory/seed_warden.py` prints this sign-in and checks that it works.

### Variables

| Variable | Default | Notes |
|---|---|---|
| `WARDEN_PROJECT_NAME` | `pepperx-warden` | Compose project and network name |
| `WARDEN_REPLICAS`, `WARDEN_NODES` | `2`, `2` | `--scale warden=N --scale node=M` changes them at run time |
| `WARDEN_VERSION` | `v0.2.0` | Tag of `pepperx-warden` and `pepperx-warden-dashboard` |
| `WARDEN_IMAGE`, `WARDEN_DASHBOARD_IMAGE` | `jchristn77/pepperx-warden`, `jchristn77/pepperx-warden-dashboard` | Image repositories, for running a local build |
| `WARDEN_NODE_IMAGE`, `WARDEN_NODE_VERSION` | `jchristn77/pepperx-server`, `v0.2.0` | The nodes behind Warden; they need a server newer than v0.2.0 ([Images](#images-1)) |
| `WARDEN_TOKEN_KEY`, `WARDEN_SECRET_KEY` | development keys | Base64 of 32 bytes each; see the credentials above |
| `WARDEN_ADMIN_API_KEY` | `pepperx-warden-dev-admin-key-not-for-production` | Empty for none |
| `WARDEN_OTLP_ENDPOINT` | `http://otel-collector:4317` | Where Warden sends metrics and traces; empty turns export off |
| `WARDEN_REST_PORT` ... `WARDEN_S3_PORT`, `WARDEN_WS_PORT`, `WARDEN_MCP_HTTP_PORT`, `WARDEN_MCP_TCP_PORT`, `WARDEN_RESP_PORT` | `8000`-`8004`, `6379` | The edge's data-plane listeners |
| `WARDEN_MANAGEMENT_PORT`, `WARDEN_EDGE_MANAGEMENT_PORT` | `9000`, `9001` | Warden's management API; the edge's own |
| `WARDEN_DASHBOARD_PORT`, `WARDEN_GRAFANA_PORT`, `WARDEN_EDGE_UI_PORT` | `3000`, `3001`, `3002` | The web UIs, through the edge |
| `WARDEN_PROMETHEUS_PORT`, `WARDEN_TEMPO_PORT` | `9090`, `3200` | Prometheus and Tempo on 127.0.0.1 (`telemetry` profile); the dashboard's Home links to them |
| `WARDEN_DASHBOARD_MANAGEMENT_URL`, `WARDEN_DASHBOARD_DATA_URL` | `http://127.0.0.1:9000`, `http://127.0.0.1:8000` | The management API and REST data port as the browser reaches them; keep them in step with `WARDEN_MANAGEMENT_PORT` and `WARDEN_REST_PORT` |

### Operations

```bash
docker compose -f compose.warden.yaml ps                                  # health of every container
curl http://127.0.0.1:8000/v1.0/api/ready                                 # readiness through the edge
curl http://127.0.0.1:9000/v1.0/api/health                                # liveness of a replica
docker compose -f compose.warden.yaml logs -f warden                      # every replica's log
docker compose -f compose.warden.yaml up -d --scale warden=3 --scale node=3
./update.sh --warden                                                      # pull registry images, restart, keep data
./warden/rolling-restart.sh                                               # restart nodes, then replicas, with drains
./factory/reset.sh --warden --empty                                       # delete everything and restart
```

- **Readiness and draining.** `GET /v1.0/api/ready` on a replica's 8000 or 9000 answers 503 while the
  replica has no database or no healthy node, and for `shutdown.readinessGraceMs` (5 seconds) after a
  stop signal, so the edge moves traffic away before the replica stops. Compose's healthcheck uses the
  same URL. Losing the shared state container only marks the check `degraded`; the replica stays ready.
- **Restarting a replica** (`docker restart pepperx-warden-warden-1`) drops only what it was serving at
  that moment; the edge already sends new requests to the other replica. The service's `stop_grace_period` (45 s)
  covers the readiness grace and the session drain, so `docker stop` does not kill a replica the edge
  still routes to. `warden/rolling-restart.sh`
  restarts every node (drained through Warden's `/v1.0/proxy/nodes/{address}/drain`) and then every
  replica (drained on the edge), one at a time; `--dry-run` shows the steps first
  ([warden/README.md](warden/README.md#rolling-restartsh)).
- **Updating.** `update.sh --warden` (or `update.bat --warden`) is for registry images: it pulls, then
  runs `down` and `up -d`, and volumes survive. A local build ([Images](#images-1), `WARDEN_VERSION=local`)
  has nothing to pull, so the pull fails with "pull access denied" and the script stops before touching the
  stack, saying which images are local. Update a local build by running the `docker build` commands in
  [Images](#images-1) again (the `build-*.sh` scripts build and push the published images instead), then
  `docker compose -f compose.warden.yaml up -d` with the same `WARDEN_*_IMAGE` and `_VERSION` variables:
  compose recreates the containers whose image changed and keeps the volumes.
- **Factory reset.** `factory/reset.sh --warden` (or `reset.bat --warden`) removes every volume, starts
  the stack, waits for readiness through the edge, and seeds it with `factory/seed_warden.py`: tenants
  `acme` and `globex`, each with a tenant administrator, an editor, a viewer, and a report publisher, a
  seeding credential, a CI credential (`Editor` on the `builds` container), a monitoring credential
  (`Viewer`), a custom role (`ReportPublisher`, given to the publisher on `reports`), the containers
  `reports`, `builds`, and `assets` with different data in each tenant, and some traffic. The credentials
  are printed once and written to `warden/seed/credentials.local.json`. The seed is safe to run again on its own (`python3 factory/seed_warden.py`); `--empty` skips it.
- **Observability.** With the `telemetry` profile, Grafana (http://127.0.0.1:3001) has a
  `PepperX.Warden` folder (Overview, Authentication, Authorization, Protocols, Backend, High
  availability), the `PepperX` folder for the nodes, and the `Switchboard` folders for the edge.
  Warden's metric names are listed in `src/PepperX.Warden.Core/Telemetry/WardenTelemetry.cs`.
- **Configuration.** `warden/README.md` describes `warden.json`, `node.json`, and `edge/sb.json`.

---

## Test dependencies

`compose.test.yaml` is not a deployment. It starts what the automated tests in `src/Test.Automated`
need: a throwaway PostgreSQL (`localhost:5433`, data in tmpfs) for the Durable-mode suites, and a pinned
Redis 8.12.1 (`localhost:6391`) that the RESP parity suites compare PepperX's replies against. The CI
workflow (`.github/workflows/tests.yaml`) starts the same two services.

```bash
docker compose -f docker/compose.test.yaml up -d
cd src/Test.Automated && dotnet run -- --suite <id>
```

Suites that need either one skip themselves when it is not running. `PEPPERX_TEST_DB_*` and
`PEPPERX_TEST_REDIS` point the tests elsewhere.

MySQL 8.4 (`127.0.0.1:3307`, `root` / `Test_Passw0rd`) and SQL Server 2022 (`127.0.0.1:14333`, `sa` /
`Test_Passw0rd`, `linux/amd64`, emulated on Apple silicon) are for Warden's database provider runs, with the
password the CI provider job uses. Warden's suites use SQLite unless a provider is named:

```bash
docker compose -f docker/compose.test.yaml up -d postgres mysql sqlserver
cd src/Test.Automated && dotnet run -- --provider mysql        # or postgresql, sqlserver
```

`PEPPERX_WARDEN_TEST_PROVIDER` selects the provider too, and `PEPPERX_WARDEN_TEST_MYSQL_*` and
`PEPPERX_WARDEN_TEST_SQLSERVER_*` (`HOST`, `PORT`, `USER`, `PASSWORD`) point the suites elsewhere
(`src/Test.Shared/Suites/Warden/WardenTestDatabase.cs`).
A named provider that is not running fails the run rather than falling back to SQLite. The CI provider job
runs every suite this way against PostgreSQL 16, MySQL 8.4, and SQL Server 2022 service containers.

---

## Configuration, operations, and security

- **Node settings:** [`config/README.md`](config/README.md), and
  [docs/OPERATIONS.md](../docs/OPERATIONS.md#configuration).
- **Scaling, rolling restarts, upgrades, backups, factory reset, troubleshooting:**
  [docs/OPERATIONS.md](../docs/OPERATIONS.md).
- **Security:** PepperX has no authentication of its own, and the passwords in `config/` and
  `switchboard/sb.json` are public. Change Switchboard's `AdminToken` and `SecretEncryptionKey`, the
  PostgreSQL passwords, and Grafana's admin password before exposing the stack, and add authentication
  in Switchboard (API keys or JWT) in front of the data plane. See [Security](../README.md#security).
