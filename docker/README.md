# Docker

Ready-to-run PepperX deployments. PepperX can be deployed two ways
([README: Two ways to deploy](../README.md#two-ways-to-deploy)), and this directory has a stack for each:

| File | Deployment | What it runs |
|---|---|---|
| `compose.yaml` | **(B) without Warden** | **Highly available, Durable mode.** Switchboard v7 in front of two or more PepperX nodes, PostgreSQL, the PepperX dashboard, the Switchboard dashboard, and the observability stack. Only Switchboard publishes ports. No authentication. |
| `compose.memory.yaml` | **(B) without Warden** | One Memory-mode node and the dashboard, with optional observability. Keeps everything in process memory and persists nothing. No authentication. |
| `compose.warden.yaml` | **(A) with Warden** | **PepperX.Warden: authentication, RBAC, and multitenancy.** An edge Switchboard in front of two Warden replicas in front of two PepperX nodes, with PostgreSQL, the Warden dashboard, and the observability stack. See [PepperX.Warden](#pepperxwarden). |
| `compose.test.yaml` | | PostgreSQL, MySQL, SQL Server, and a reference Redis for the automated test suites. Not a deployment. |

Quick start, from this directory:

```bash
docker compose up -d                          # (B) highly available, no authentication
docker compose -f compose.memory.yaml up -d   # (B) one Memory-mode node, no authentication
docker compose -f compose.warden.yaml up -d   # (A) behind Warden
```

`compose.yaml` and `compose.warden.yaml` publish the same host ports, so run one of them at a time, or move one
([Running beside another stack](#running-beside-another-stack)). The Memory stack uses its own ports and runs
beside either.

> [!WARNING]
> **The stacks without Warden have no authentication.** Anyone who can reach their ports can read and delete
> everything. Keep them on a private network that only your application can reach. Every credential in every stack
> here is a public development default; change them before a stack is reachable by anyone else.

---

## Contents

- [Prerequisites](#prerequisites)
- [Layout](#layout)
- [The highly available stack (without Warden)](#the-highly-available-stack)
- [Memory mode (without Warden)](#memory-mode)
- [PepperX.Warden (with Warden)](#pepperxwarden)
- [Variables (`.env`)](#variables-env) and [Profiles](#profiles)
- [Running a local build](#running-a-local-build)
- [Factory reset and seed data](#factory-reset-and-seed-data)
- [Updating](#updating)
- [Data volumes and backups](#data-volumes-and-backups)
- [Smoke and load tests](#smoke-and-load-tests)
- [Troubleshooting](#troubleshooting)
- [Test dependencies](#test-dependencies)
- [Configuration, operations, and security](#configuration-operations-and-security)

---

## Prerequisites

- **Docker** with Compose v2 (`docker compose`, not `docker-compose`). Docker Desktop on macOS and Windows, or
  Docker Engine with the Compose plugin on Linux.
- **Memory.** About 4 GB free for the highly available stack with telemetry, 6 GB for the Warden stack with
  telemetry, and the Memory stack's container limit (`PEPPERX_MEMORY_LIMIT`, 2 GB) plus about 1 GB for it.
- **Free host ports.** 8000 to 8004, 6379, 9000, 3000 to 3002 for `compose.yaml`; the same plus 9001, and 9090 and
  3200 on 127.0.0.1, for `compose.warden.yaml`; 8100 to 8104, 6381, and 3010 (plus 3011, 3101, 3201, 4327, 4328,
  and 9091 with telemetry) for `compose.memory.yaml`. Every port can be moved in [`.env`](#variables-env).
- **For the scripts:** `bash` (Git Bash or WSL on Windows for the `.sh` scripts; `.bat` twins exist for
  `factory/reset` and `update`), `curl`, and `python3` for seeding. `warden/rolling-restart.sh` also needs `jq`.
- **Images.** All three stacks pull published images and work from a bare copy of `docker/`. The source tree is
  needed only to build your own ([Running a local build](#running-a-local-build), [Warden images](#warden-images)).
- **Clients for trying things:** the AWS CLI for S3, `redis-cli` for RESP.

---

## Layout

| Path | Contents |
|---|---|
| `compose.yaml` | The highly available stack ([The highly available stack](#the-highly-available-stack)) |
| `compose.memory.yaml` | The single-node Memory-mode stack ([Memory mode](#memory-mode)) |
| `compose.warden.yaml` | The Warden stack ([PepperX.Warden](#pepperxwarden)) |
| `compose.test.yaml` | Test dependencies ([Test dependencies](#test-dependencies)) |
| `.env` | Every variable the stacks read, with its default ([Variables](#variables-env)) |
| `config/` | PepperX settings files: `node.json` (shared by every Durable node) and `memory.json` ([config/README.md](config/README.md)) |
| `switchboard/sb.json` | Switchboard settings for `compose.yaml`: listeners, origins, endpoints, TCP endpoints, telemetry |
| `switchboard/rolling-restart.sh` | Restarts every node of `compose.yaml`, one at a time, through Switchboard's drain API |
| `postgres-init/` | Creates Switchboard's role and database in `compose.yaml`'s PostgreSQL on a fresh volume |
| `warden/` | The Warden stack's settings: `warden.json`, `node.json`, `edge/sb.json`, `postgres-init/`, `grafana/`, `bench/`, the image Dockerfiles, and `rolling-restart.sh` ([warden/README.md](warden/README.md)) |
| `server/Dockerfile`, `dashboard/Dockerfile` | The PepperX server and dashboard images |
| `otel-collector/`, `prometheus/`, `tempo/`, `loki/`, `grafana/` | The observability stack. Grafana has a `PepperX` folder and four `Switchboard` folders, plus a `PepperX.Warden` folder in the Warden stack |
| `factory/` | `reset.sh` and `reset.bat` (factory reset), `seed.py` (sample data for PepperX), `seed_warden.py` (sample tenants for Warden) |
| `smoke/` | Smoke and load tests for the highly available stack and, with `--warden`, the Warden stack |
| `update.sh`, `update.bat` | Pull the latest registry images and restart, keeping data (not for local builds) |

---

## The highly available stack

`compose.yaml`: deployment (B), PepperX as an unauthenticated backend service, highly available.

```bash
cd docker
docker compose up -d                 # start (pulls the images the first time)
docker compose ps                    # every container and its health
curl http://127.0.0.1:8000/v1.0/api/health
docker compose stop                  # stop, keeping containers and data
docker compose down                  # stop and remove the containers, keeping the volumes (the data)
docker compose down -v               # stop and delete everything, data included
```

### Topology

```
             your application (or clients on a trusted network)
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
  REST health check. Requests are spread across the nodes, and when a node stops, Switchboard sends its traffic to
  the others ([docs/HIGH_AVAILABILITY.md](../docs/HIGH_AVAILABILITY.md)).
- **Nothing else publishes a port.** PostgreSQL, the nodes, and the telemetry containers are reachable
  only on the compose network.

```bash
docker compose up -d --scale node=3                          # a third node
SB=http://127.0.0.1:9000 ./switchboard/rolling-restart.sh    # restart every node without failed requests
```

### Services and ports

Host ports are the defaults in `.env`. Every one of them is a Switchboard listener.

| Container | Image | Host port(s), through Switchboard | Inside the network | What it is |
|---|---|---|---|---|
| `pepperx-switchboard` | `jchristn77/switchboard:v7.6.1` | all of those below | | Load balancer and the only published container |
| `pepperx-node-<n>` | `jchristn77/pepperx-server:v0.4.0` | `8000` REST (Swagger UI at `/swagger`), `8001` S3, `8002` WebSockets, `8003` MCP over HTTP (`/mcp`), `8004` MCP over TCP, `6379` RESP | `node:8000` to `node:8004`, `node:6379` | PepperX nodes (`PEPPERX_NODES`, 2 by default) |
| `pepperx-switchboard` | | `9000` management API | `switchboard:9000` | Switchboard's management API (`/_sb/v1.0/`) |
| `pepperx-dashboard` | `jchristn77/pepperx-dashboard:v0.4.0` | `3000` | `dashboard:80` | PepperX dashboard (connect it to `http://127.0.0.1:8000`) |
| `pepperx-grafana` | `grafana/grafana:11.4.0` | `3001` | `grafana:3000` | Grafana (`telemetry` profile) |
| `pepperx-switchboard-ui` | `jchristn77/switchboard-ui:v7.6.1` | `3002` | `switchboard-ui:80` | Switchboard dashboard (sign in to `http://127.0.0.1:9000`) |
| `pepperx-postgres` | `postgres:17` | none | `postgres:5432` | Databases `pepperx` and `switchboard`; `max_connections` 600 |
| `pepperx-otel-collector` | `otel/opentelemetry-collector-contrib:0.115.1` | none | `otel-collector:4317` (gRPC), `:4318` (HTTP) | OTLP collector (`telemetry`) |
| `pepperx-prometheus` | `prom/prometheus:v3.1.0` | none | `prometheus:9090` | Metrics, kept 15 days (`telemetry`) |
| `pepperx-tempo` | `grafana/tempo:2.7.0` | none | `tempo:3200` | Traces (`telemetry`) |
| `pepperx-loki` | `grafana/loki:3.3.2` | none | `loki:3100` | Logs (`telemetry`) |

### Credentials

**Every credential here is a public default.** Change them before the stack is reachable by anyone
else; see [Security](../docs/OPERATIONS.md#security). PepperX itself has none.

| What | Where you use it | Credential | Where to change it |
|---|---|---|---|
| PepperX REST, WebSockets, MCP, RESP, and the dashboard (http://127.0.0.1:3000) | | None: PepperX has no authentication. Connect the dashboard to `http://127.0.0.1:8000` | Put your application, or Warden, in front |
| S3 (`http://127.0.0.1:8001`) | AWS CLI and SDKs | Access key `pepperx`, secret key `pepperx`, region `us-west-1`. The nodes run with `S3.AllowAnonymous` true: anonymous requests are accepted and no signature is checked. To turn authentication on, set `AllowAnonymous` false and change `StaticAccessKey` and `StaticSecretKey` in `config/node.json` (or set `PEPPERX_S3_ALLOW_ANONYMOUS`, `PEPPERX_S3_STATIC_ACCESS_KEY`, and `PEPPERX_S3_STATIC_SECRET_KEY` on the nodes) and restart. `CorsOrigins` (or `PEPPERX_S3_CORS_ORIGINS`) lists the browser origins allowed to call S3 | `config/node.json`, `S3` |
| Switchboard dashboard (http://127.0.0.1:3002), password sign-in | Server URL `http://127.0.0.1:9000` | `admin@switchboard` (or `admin`) / `password` | Switchboard's database, on first start. Change it on the **Users** page |
| Switchboard dashboard, token sign-in, and the management API | `Authorization: Bearer sbadmin` on `http://127.0.0.1:9000/_sb/v1.0/...` | `sbadmin` | `switchboard/sb.json`, `Management.AdminToken` |
| Switchboard secret encryption | Encrypts secrets Switchboard stores in its database | All-zero key | `switchboard/sb.json`, `Management.SecretEncryptionKey` |
| Grafana (http://127.0.0.1:3001) | Sign-in | `admin` / `admin` | `compose.yaml`, `GF_SECURITY_ADMIN_USER` and `GF_SECURITY_ADMIN_PASSWORD` |
| PostgreSQL, PepperX database | `docker exec -it pepperx-postgres psql -U pepperx` | `pepperx` / `pepperx`, database `pepperx` | `compose.yaml` (`POSTGRES_*`) and `config/node.json` (`Database`), together |
| PostgreSQL, Switchboard database | `docker exec -it pepperx-postgres psql -U switchboard -d switchboard` | `switchboard` / `switchboard`, database `switchboard` | `postgres-init/10-switchboard.sql` and `switchboard/sb.json` (`Database`), together |

### Images

| Service | Image |
|---|---|
| `node` | `jchristn77/pepperx-server:v0.4.0` (`PEPPERX_SERVER_IMAGE`:`PEPPERX_VERSION`) |
| `dashboard` | `jchristn77/pepperx-dashboard:v0.4.0` (`PEPPERX_DASHBOARD_IMAGE`:`PEPPERX_VERSION`) |
| `switchboard` | `jchristn77/switchboard:v7.6.1` (`SWITCHBOARD_IMAGE`:`SWITCHBOARD_VERSION`) |
| `switchboard-ui` | `jchristn77/switchboard-ui:v7.6.1` (`SWITCHBOARD_UI_IMAGE`:`SWITCHBOARD_VERSION`) |

The stack pulls published images, so this directory works from a bare checkout of just `docker/`. To run your own
build, see [Running a local build](#running-a-local-build).

### PROXY protocol

RESP and MCP over TCP are proxied at the TCP level. Their origins in `switchboard/sb.json` set
`MaxParallelRequests` to 10000: for a TCP origin it caps the open connections per node, and Switchboard's
default of 10 refused the 21st RESP client of a two-node stack.

Without help, a node would see Switchboard's address as every client's address. Switchboard can send a PROXY
protocol v2 header with the client's real address, and PepperX can accept it. The nodes are already configured to
accept it from the compose network (`PEPPERX_PROXY_PROTOCOL`, `PEPPERX_TRUSTED_PROXIES`).

To turn it on, set `"ProxyProtocol": "V2"` on the `pepperx-resp` and `pepperx-mcp-tcp` TCP endpoints in
`switchboard/sb.json` and restart Switchboard. `CLIENT LIST` then shows each client's own address.
**This needs a PepperX server of version 0.3.0 or later.** A v0.2.0 node closes connections that start with
the header, so leave it at `None` until the image is upgraded.

---

## Memory mode

`compose.memory.yaml`: deployment (B) with one Memory-mode node, every value in the node's process memory, no
PostgreSQL and no extent volume. See [docs/MEMORY_MODE.md](../docs/MEMORY_MODE.md).

```bash
docker compose -f compose.memory.yaml up -d      # start
docker compose -f compose.memory.yaml ps
docker compose -f compose.memory.yaml down       # stop; the data is gone
```

**A Memory-mode node does not persist data**, and **it is single node by design**. Restarting the node container
empties it. A Memory node shares nothing, so two of them behind a load balancer would be two unrelated datasets.
That is why this stack has no Switchboard, and each container publishes its own ports, on every host interface.

| Container | Host port | What it is | Credentials |
|---|---|---|---|
| `pepperx-memory-node` | `8100` REST, `8101` S3, `8102` WebSockets, `8103` MCP over HTTP, `8104` MCP over TCP, `6381` RESP | The node | S3 `pepperx` / `pepperx` (`config/memory.json`); otherwise none |
| `pepperx-memory-dashboard` | `3010` | PepperX dashboard (connect to `http://127.0.0.1:8100`) | None |
| `pepperx-memory-grafana` | `3011` | Grafana (`telemetry`) | `admin` / `admin` |
| `pepperx-memory-otel-collector` | `4327` (gRPC), `4328` (HTTP) | OTLP collector (`telemetry`) | None |
| `pepperx-memory-prometheus`, `-tempo`, `-loki` | `9091`, `3201`, `3101` | Metrics, traces, logs (`telemetry`) | None |

```bash
redis-cli -h 127.0.0.1 -p 6381 SET greeting hello
curl 'http://127.0.0.1:8100/v1.0/containers/resp0/object?key=greeting'
```

| Variable | Default | Meaning |
|---|---|---|
| `PEPPERX_MEMORY_LIMIT` | `2g` | The node container's memory limit |
| `PEPPERX_MEMORY_MAX_BYTES` | `0` | `Storage.Memory.MaxMemoryBytes`; `0` = 75% of what the .NET runtime may use (about 1.1 GiB with `2g`) |
| `PEPPERX_MEMORY_EVICTION_POLICY` | `noeviction` | Redis's policy names |
| `PEPPERX_MEMORY_PROJECT_NAME` | `pepperx-memory` | Compose project |
| `PEPPERX_MEMORY_VERSION` | empty, so `PEPPERX_VERSION` | Image tag; Memory mode needs 0.2.0 or later |
| `PEPPERX_MEMORY_OTLP_ENDPOINT` | `http://otel-collector:4317` | The Memory stack's own collector |
| `PEPPERX_MEMORY_REST_PORT`, `_S3_PORT`, `_WS_PORT`, `_MCP_HTTP_PORT`, `_MCP_TCP_PORT`, `_RESP_PORT` | `8100` to `8104`, `6381` | |
| `PEPPERX_MEMORY_DASHBOARD_PORT`, `PEPPERX_MEMORY_DASHBOARD_SERVER_URL` | `3010`, `http://127.0.0.1:8100` | |
| `PEPPERX_MEMORY_OTLP_GRPC_PORT`, `_OTLP_HTTP_PORT`, `_PROMETHEUS_PORT`, `_GRAFANA_PORT`, `_LOKI_PORT`, `_TEMPO_PORT` | `4327`, `4328`, `9091`, `3011`, `3101`, `3201` | `telemetry` profile |

The node's settings file, `config/memory.json`, is mounted read-write so the dashboard's Settings page can save
changes. The Memory stack uses its own project name and ports, so it runs beside the highly available stack or the
Warden stack with no edits.

---

## PepperX.Warden

`compose.warden.yaml`: deployment (A), PepperX as a standalone multi-protocol storage platform. Every request is
authenticated, scoped to one tenant, authorized, and accounted for, on every protocol. PepperX itself is unchanged
and still has no authentication: `compose.yaml` and `compose.memory.yaml` keep working exactly as before. Warden
ships as container images and compose files only; there are no native installers. [docs/WARDEN.md](../docs/WARDEN.md)
describes Warden itself.

> **New in 0.3.0.** All six data planes, the management API, and the dashboard work, and the stack starts,
> seeds, and reports ready. The failover drills have been run: [results](../docs/WARDEN.md#failover-drills).

### Warden images

The stack pulls `jchristn77/pepperx-warden`, `jchristn77/pepperx-warden-dashboard`, and `jchristn77/pepperx-server`
at `WARDEN_VERSION` and `WARDEN_NODE_VERSION` (`v0.3.0`, the first release with Warden; the nodes need 0.3.0 or
later). To run your own build instead, build the images from this repository and point the stack at them:

```bash
# from the repository root
docker build -f docker/warden/server/Dockerfile -t pepperx-warden:local .
docker build -f docker/warden/dashboard/Dockerfile -t pepperx-warden-dashboard:local .
docker build -f docker/server/Dockerfile -t pepperx-server:local .

cd docker
export WARDEN_IMAGE=pepperx-warden WARDEN_DASHBOARD_IMAGE=pepperx-warden-dashboard WARDEN_VERSION=local \
  WARDEN_NODE_IMAGE=pepperx-server WARDEN_NODE_VERSION=local
```

Keep those variables set (or put them in `.env`) for every later `docker compose -f compose.warden.yaml` command,
`factory/reset.sh --warden` included; without them compose uses the registry images. `build-warden.sh` and
`build-warden.bat` in the repository root build and push the multi-architecture `jchristn77/pepperx-warden` image;
`build-warden-dashboard.*` builds `jchristn77/pepperx-warden-dashboard`. `build-all.*` builds both, with the
PepperX images.

### Starting and stopping

```bash
cd docker
docker compose -f compose.warden.yaml up -d
docker compose -f compose.warden.yaml ps            # every container should become healthy
curl http://127.0.0.1:8000/v1.0/api/ready           # 200 {"ready":true,...} through the edge
docker compose -f compose.warden.yaml stop          # stop, keeping containers and data
docker compose -f compose.warden.yaml down          # remove the containers, keeping the volumes
docker compose -f compose.warden.yaml down -v       # delete everything: tenants, users, audit, objects
```

The first start takes up to a minute: PostgreSQL, then the nodes, then the replicas (each waits for a healthy
node), then the edge. `factory/reset.sh --warden` does the same from scratch and waits for readiness for you
([Factory reset and seed data](#factory-reset-and-seed-data)).

### Signing in

Open the Warden dashboard at http://127.0.0.1:3000 and sign in as **`admin@pepperx`** with **`password`**, Warden's
built-in bootstrap system administrator. The protected system tenant's ID is **`default`**. On the first start
Warden also puts an example container, `example`, in that tenant, holding `hello.txt`, which says how to fetch it.
The dashboard has no administrator-API-key sign-in; the key is for the management API and scripts.

```bash
TOKEN=$(curl -s -X POST http://127.0.0.1:9000/v1.0/token \
  -H "x-email: admin@pepperx" -H "x-password: password" | jq -r .token)
curl -H "Authorization: Bearer $TOKEN" -H "x-tenant-guid: default" \
  "http://127.0.0.1:8000/v1.0/containers/example/object?key=hello.txt"
```

The administrator is created once, in the shared `warden` database, by whichever replica starts first, so the
sign-in works whichever replica answers and after replicas are recreated. Change the password in the dashboard or
the management API; that is the only way once the administrator exists. To start without the example container,
set `"exampleData": false` in the `bootstrap` section of `warden/warden.json` before the first start
([warden/README.md](warden/README.md#signing-in)). `factory/seed_warden.py` prints this sign-in and checks that it
works.

A database created by an earlier build of Warden keeps its administrator (`admin@pepperx.warden`, with a generated
password) and its system tenant `ten_default`; run `factory/reset.sh --warden` to get the current defaults.

The README's [deployment (A) walkthrough](../README.md#a-pepperx-as-a-standalone-storage-platform-with-pepperxwarden)
continues from here: create a tenant, a user, and a credential, then use it over REST, S3, RESP, and MCP.

### Warden topology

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

- **The edge** is the vanilla Switchboard image and the only container that publishes ports (Prometheus and Tempo
  aside). It resolves the service name `warden` into one origin per replica and checks each replica's
  `/v1.0/api/ready` every 2 seconds; a replica that is not ready (no database, no healthy node, or draining) gets
  no traffic on any surface. RESP and MCP over TCP carry each client's address to Warden in a PROXY v2 header.
- **Warden** runs `WARDEN_REPLICAS` replicas (2). Each one serves the management API on 9000 and the six
  data planes through an embedded Switchboard, whose origins are the `node` service. Replicas share the
  token and secret keys, the database, and a shared state container (`wx-system-state`) on the nodes for
  rate limits, MCP session routes, and cache invalidation. Singleton jobs (pruning, the reconciler, the example
  data) run on whichever replica holds the database lease.
- **The nodes** (`WARDEN_NODES`, 2) publish nothing: in this stack PepperX is reachable only through
  Warden. They trust forwarded addresses and PROXY v2 headers from the compose network
  (`warden/node.json`).

### Warden services and ports

Host ports are the defaults in `.env`. Every port but Prometheus's and Tempo's is an edge listener.

| Container | Image | Host port(s) | Inside the network | What it is |
|---|---|---|---|---|
| `pepperx-warden-edge` | `jchristn77/switchboard:v7.6.1` | all of those below, except Prometheus and Tempo | `edge:9001` (its management API) | The edge, and the published entry point |
| `pepperx-warden-warden-<n>` | `jchristn77/pepperx-warden` (`WARDEN_VERSION`) | `8000` REST, `8001` S3, `8002` WebSockets, `8003` MCP over HTTP, `8004` MCP over TCP, `6379` RESP, `9000` Warden management API | `warden:8000` to `warden:8004`, `warden:6379`, `warden:9000` | Warden replicas (`WARDEN_REPLICAS`) |
| `pepperx-warden-node-<n>` | `jchristn77/pepperx-server` (`WARDEN_NODE_VERSION`) | none | `node:8000` to `node:8004`, `node:6379` | PepperX nodes (`WARDEN_NODES`) |
| `pepperx-warden-edge` | | `9001` edge management API | `edge:9001` | Switchboard's management API (`/_sb/v1.0/`) |
| `pepperx-warden-dashboard` | `jchristn77/pepperx-warden-dashboard` (`WARDEN_VERSION`) | `3000` | `warden-dashboard:80` | Warden dashboard |
| `pepperx-warden-grafana` | `grafana/grafana:11.4.0` | `3001` | `grafana:3000` | Grafana (`telemetry` profile) |
| `pepperx-warden-edge-ui` | `jchristn77/switchboard-ui:v7.6.1` | `3002` | `edge-ui:80` | The edge's dashboard (sign in to `http://127.0.0.1:9001`) |
| `pepperx-warden-postgres` | `postgres:17` | none | `postgres:5432` | Databases `pepperx`, `warden`, and `edge`; `max_connections` 600 |
| `pepperx-warden-prometheus` | `prom/prometheus:v3.1.0` | `127.0.0.1:9090`, directly (not through the edge) | `prometheus:9090` | Metrics, kept 15 days (`telemetry` profile), linked from the dashboard's Home |
| `pepperx-warden-tempo` | `grafana/tempo:2.7.0` | `127.0.0.1:3200`, directly (not through the edge) | `tempo:3200` | Traces (`telemetry` profile); its HTTP API, linked from the dashboard's Home |
| `pepperx-warden-otel-collector`, `-loki` | as in `compose.yaml` | none | as in `compose.yaml` | Observability (`telemetry` profile) |

### Warden credentials

**Every credential here is a public default.** Change them before the stack is reachable by anyone
else.

| What | Where you use it | Credential | Where to change it |
|---|---|---|---|
| Warden system administrator | Dashboard sign-in (http://127.0.0.1:3000) and `POST /v1.0/token` on the management API or the REST port | `admin@pepperx` / `password` (Warden's built-in default) | In the dashboard or the management API. Before the first start, `bootstrap.administratorEmail` and `bootstrap.administratorPassword` in `warden/warden.json` (or `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD`; empty generates one into `bootstrap.passwordFile`) |
| Warden administrator API key | `x-api-key: <key>` on the management API (`http://127.0.0.1:9000`) only; acts as a system administrator | `pepperx-warden-dev-admin-key-not-for-production` | `WARDEN_ADMIN_API_KEY` in `.env` (empty for none) |
| Warden token key | Encrypts and signs every session token; shared by every replica | base64 of `dev-token-key-not-for-production` | `WARDEN_TOKEN_KEY` (`openssl rand -base64 32`). Changing it signs everyone out |
| Warden secret key | Encrypts stored credential secrets | base64 of `dev-secretkey-not-for-production` | `WARDEN_SECRET_KEY`. Stored secrets need the old key: rotate, do not just replace |
| Seeded users (`factory/reset.sh --warden`) | Dashboard sign-in with the tenant's ID, in tenant `acme` or `globex`: `admin@` (tenant administrator, badged Tenant admin), `editor@` (`Editor`, badged Operator), `viewer@` (`Viewer` only, badged Viewer), and `publisher@` (`Viewer`, plus the custom `ReportPublisher` role on `reports`, badged Operator because it may write objects), each `@acme.example` and `@globex.example` | `acme-password-not-for-production`, `globex-password-not-for-production` | Through the management API or the Warden dashboard, or `--empty` to seed nothing |
| Seeded credentials | `x-access-key` and `x-secret-key`, S3, RESP `AUTH` | Generated at seeding, in `warden/seed/credentials.local.json` (git-ignored, readable only by its owner) | Rotate through the management API; re-running `factory/seed_warden.py` keeps working secrets in the file |
| PostgreSQL, Warden database | `docker exec -it pepperx-warden-postgres psql -U warden -d warden` | `warden` / `warden` | `warden/postgres-init/10-warden.sql` and `warden/warden.json` (`database`), together |
| PostgreSQL, PepperX database | `docker exec -it pepperx-warden-postgres psql -U pepperx` | `pepperx` / `pepperx` | `compose.warden.yaml` (`POSTGRES_*`) and `warden/node.json` (`Database`), together |
| PostgreSQL, edge database | `docker exec -it pepperx-warden-postgres psql -U edge -d edge` | `edge` / `edge` | `warden/postgres-init/10-warden.sql` and `warden/edge/sb.json` (`Database`), together |
| Edge management API and dashboard (http://127.0.0.1:3002) | `Authorization: Bearer sbadmin` on `http://127.0.0.1:9001/_sb/v1.0/...`; dashboard password sign-in `admin` / `password` | `sbadmin` | `warden/edge/sb.json`, `Management.AdminToken`; the password on the dashboard's **Users** page |
| Edge secret encryption | Encrypts secrets the edge stores | All-zero key | `warden/edge/sb.json`, `Management.SecretEncryptionKey` |
| Grafana (http://127.0.0.1:3001) | Sign-in | `admin` / `admin` | `compose.warden.yaml`, `GF_SECURITY_ADMIN_USER` and `GF_SECURITY_ADMIN_PASSWORD` |
| Node S3 static keys | Not reachable from outside: nodes publish no port | `pepperx` / `pepperx` | `warden/node.json`, `S3` |

`warden/warden.json` also sets `security.allowSecretsWithoutTls`: passwords and secrets cross the edge
without TLS. Put TLS on the edge's listeners, or on Warden's own (each listener takes a PFX file or a PEM
certificate and key; see [docs/WARDEN.md](../docs/WARDEN.md)), before using real credentials.

### Warden variables

| Variable | Default | Notes |
|---|---|---|
| `WARDEN_PROJECT_NAME` | `pepperx-warden` | Compose project and network name; prefixes containers and volumes |
| `WARDEN_REPLICAS`, `WARDEN_NODES` | `2`, `2` | `--scale warden=N --scale node=M` changes them at run time |
| `WARDEN_VERSION` | `v0.3.0` | Tag of `pepperx-warden` and `pepperx-warden-dashboard` (`local` for a local build) |
| `WARDEN_IMAGE`, `WARDEN_DASHBOARD_IMAGE` | `jchristn77/pepperx-warden`, `jchristn77/pepperx-warden-dashboard` | Image repositories, for running a local build |
| `WARDEN_NODE_IMAGE`, `WARDEN_NODE_VERSION` | `jchristn77/pepperx-server`, `v0.3.0` | The nodes behind Warden; they need a server of version 0.3.0 or later ([Warden images](#warden-images)) |
| `WARDEN_TOKEN_KEY`, `WARDEN_SECRET_KEY` | development keys | Base64 of 32 bytes each; see the credentials above |
| `WARDEN_ADMIN_API_KEY` | `pepperx-warden-dev-admin-key-not-for-production` | Sent as `x-api-key` on the management API. Empty for none |
| `WARDEN_OTLP_ENDPOINT` | `http://otel-collector:4317` | Where Warden sends metrics and traces; empty turns export off |
| `WARDEN_REST_PORT`, `WARDEN_S3_PORT`, `WARDEN_WS_PORT`, `WARDEN_MCP_HTTP_PORT`, `WARDEN_MCP_TCP_PORT`, `WARDEN_RESP_PORT` | `8000` to `8004`, `6379` | The edge's data-plane listeners |
| `WARDEN_MANAGEMENT_PORT`, `WARDEN_EDGE_MANAGEMENT_PORT` | `9000`, `9001` | Warden's management API; the edge's own |
| `WARDEN_DASHBOARD_PORT`, `WARDEN_GRAFANA_PORT`, `WARDEN_EDGE_UI_PORT` | `3000`, `3001`, `3002` | The web UIs, through the edge |
| `WARDEN_PROMETHEUS_PORT`, `WARDEN_TEMPO_PORT` | `9090`, `3200` | Prometheus and Tempo on 127.0.0.1 (`telemetry` profile); the dashboard's Home links to them |
| `WARDEN_DASHBOARD_MANAGEMENT_URL`, `WARDEN_DASHBOARD_DATA_URL` | `http://127.0.0.1:9000`, `http://127.0.0.1:8000` | The management API and REST data port as the browser reaches them; keep them in step with `WARDEN_MANAGEMENT_PORT` and `WARDEN_REST_PORT` |

The Warden stack also reads `COMPOSE_PROFILES`, `SWITCHBOARD_*`, and the `PEPPERX_TELEMETRY_ENABLED` and
`PEPPERX_OTLP_*` node telemetry variables. Warden's own settings (`warden/warden.json`, and which `PEPPERX_WARDEN_*`
variables compose sets from `.env`) are in [warden/README.md](warden/README.md#wardenjson). Notable differences from
Warden's code defaults: request history is kept **60 days** (`requestHistory.retentionDays`; the code default is
30), each replica's database pool is 50 connections (`database.maxPoolSize`), and health and readiness probes are
not recorded in request history (`requestHistory.captureHealthChecks` false).

### Operations

```bash
docker compose -f compose.warden.yaml ps                                  # health of every container
curl http://127.0.0.1:8000/v1.0/api/ready                                 # readiness through the edge
curl http://127.0.0.1:9000/v1.0/api/health                                # liveness of a replica
docker compose -f compose.warden.yaml logs -f warden                      # every replica's log
docker compose -f compose.warden.yaml up -d --scale warden=3 --scale node=3
./update.sh --warden                                                      # pull registry images, restart, keep data
./warden/rolling-restart.sh                                               # restart nodes, then replicas, with drains
./factory/reset.sh --warden                                               # delete everything, restart, and seed
```

- **Readiness and draining.** `GET /v1.0/api/ready` on a replica's 8000 or 9000 answers 503 while the
  replica has no database or no healthy node, and for `shutdown.readinessGraceMs` (5 seconds) after a
  stop signal, so the edge moves traffic away before the replica stops. Compose's healthcheck uses the
  same URL. Losing the shared state container only marks the check `degraded`; the replica stays ready.
- **Restarting a replica** (`docker restart pepperx-warden-warden-1`) drops only what it was serving at
  that moment; the edge already sends new requests to the other replica. The service's `stop_grace_period` (45 s)
  covers the readiness grace and the session drain (`shutdown.drainTimeoutMs`, 30 s), so `docker stop` does not
  kill a replica the edge still routes to. `warden/rolling-restart.sh` restarts every node (drained through
  Warden's `/v1.0/proxy/nodes/{address}/drain`) and then every replica (drained on the edge), one at a time;
  `--dry-run` shows the steps first ([warden/README.md](warden/README.md#rolling-restartsh)).
- **Scaling.** Each added node or replica adds database connections (100 per node, 50 per replica). PostgreSQL's
  `max_connections` is 600 in `compose.warden.yaml`, which leaves room for a third node and a third replica; raise
  it before scaling further.
- **Observability.** With the `telemetry` profile, Grafana (http://127.0.0.1:3001) has a
  `PepperX.Warden` folder (Overview, Authentication, Authorization, Protocols, Backend, High
  availability), the `PepperX` folder for the nodes, and the `Switchboard` folders for the edge.
  Warden's metric names are listed in `src/PepperX.Warden.Core/Telemetry/WardenTelemetry.cs`.
- **Configuration.** [warden/README.md](warden/README.md) describes `warden.json`, `node.json`, and `edge/sb.json`.

---

## Variables (`.env`)

Compose reads `docker/.env` automatically. A variable set in the shell, or in a file passed with
`--env-file`, overrides it. Only the host side of each port mapping changes; inside the network every
service keeps its fixed port, so `config/`, `switchboard/sb.json`, and `warden/` never change with `.env`.
The Memory stack's variables are in [Memory mode](#memory-mode), the Warden stack's in
[Warden variables](#warden-variables).

| Variable | Default | Notes |
|---|---|---|
| `COMPOSE_PROFILES` | `telemetry` | Which optional services start ([Profiles](#profiles)). Empty for none |
| `PEPPERX_PROJECT_NAME` | `pepperx` | Compose project of `compose.yaml`; prefixes containers, volumes, and the network |
| `PEPPERX_NODES` | `2` | Node replicas. `--scale node=N` changes it at run time |
| `PEPPERX_VERSION` | `v0.4.0` | Tag of `pepperx-server` and `pepperx-dashboard` |
| `PEPPERX_SERVER_IMAGE`, `PEPPERX_DASHBOARD_IMAGE` | `jchristn77/pepperx-server`, `jchristn77/pepperx-dashboard` | Image repositories, for running a local build |
| `SWITCHBOARD_VERSION` | `v7.6.1` | Tag of `switchboard` and `switchboard-ui` (both stacks) |
| `SWITCHBOARD_IMAGE`, `SWITCHBOARD_UI_IMAGE` | `jchristn77/switchboard`, `jchristn77/switchboard-ui` | |
| `PEPPERX_PROXY_PROTOCOL` | `true` | Nodes accept a PROXY protocol v2 header on RESP and MCP over TCP |
| `PEPPERX_TRUSTED_PROXIES` | `172.16.0.0/12,192.168.0.0/16,10.0.0.0/8` | Addresses allowed to send the header |
| `PEPPERX_TELEMETRY_ENABLED` | `true` | Whether nodes export OTLP (also the Warden stack's nodes) |
| `PEPPERX_OTLP_ENDPOINT` | `http://otel-collector:4317` | Where nodes send metrics, traces, and logs |
| `PEPPERX_OTLP_PROTOCOL` | `grpc` | `grpc` (4317) or `http/protobuf` (4318) |
| `PEPPERX_REST_PORT`, `PEPPERX_S3_PORT`, `PEPPERX_WS_PORT`, `PEPPERX_MCP_HTTP_PORT`, `PEPPERX_MCP_TCP_PORT`, `PEPPERX_RESP_PORT` | `8000` to `8004`, `6379` | Switchboard's data-plane listeners |
| `PEPPERX_MANAGEMENT_PORT` | `9000` | Switchboard management API |
| `PEPPERX_DASHBOARD_PORT`, `PEPPERX_GRAFANA_PORT`, `PEPPERX_SWITCHBOARD_UI_PORT` | `3000`, `3001`, `3002` | The three web UIs, through Switchboard |
| `PEPPERX_DASHBOARD_SERVER_URL` | `http://127.0.0.1:8000` | Pre-filled on the dashboard's connect screen; keep in step with `PEPPERX_REST_PORT` |
| `PEPPERX_MEMORY_*` | see [Memory mode](#memory-mode) | Only `compose.memory.yaml` reads these |
| `WARDEN_*` | see [Warden variables](#warden-variables) | Only `compose.warden.yaml` reads these |

Lua script settings have no variable here. They are in `Resp.Scripting` of `config/node.json` and `config/memory.json`
([config/README.md](config/README.md#lua-scripts)). Scripts are on by default over RESP and need no setting. To set
`PEPPERX_RESP_SCRIPTING_*` instead, add the variables to `environment` of the `node` service.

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

Copy the other values from `.env` into the file: `--env-file` replaces `.env` rather than adding to it. The Warden
stack moves the same way with `WARDEN_PROJECT_NAME` and the `WARDEN_*_PORT` variables (keep
`WARDEN_DASHBOARD_MANAGEMENT_URL` and `WARDEN_DASHBOARD_DATA_URL` in step).

To send telemetry to a collector another stack already runs, leave out the `telemetry` profile and
set `PEPPERX_OTLP_ENDPOINT=http://host.docker.internal:4317` (compose maps `host.docker.internal` to
the host on Linux too). Change `Telemetry.Otlp.Endpoint` in `switchboard/sb.json` (or `warden/edge/sb.json`, and
`WARDEN_OTLP_ENDPOINT`) to match.

---

## Profiles

Optional services are grouped in compose profiles, chosen with `COMPOSE_PROFILES` in `.env` (comma-separated) or
`--profile` on the command line.

| Profile | Stacks | Starts |
|---|---|---|
| `telemetry` (on by default) | all three | otel-collector, Prometheus, Tempo, Loki, and Grafana, with the dashboards provisioned. In `compose.yaml` only Grafana is published (3001, through Switchboard); in the Warden stack Grafana is on 3001 through the edge and Prometheus (`127.0.0.1:9090`) and Tempo (`127.0.0.1:3200`) are published on the loopback address for the dashboard's links; the Memory stack publishes each on its own port |
| `bench` | `compose.warden.yaml` | A vanilla Switchboard in front of the same nodes and a .NET harness container, for `bench/warden.sh` (Warden's overhead benchmark). Neither publishes a port; the script starts and removes them ([bench/README.md](../bench/README.md)) |

Without `telemetry`, the nodes and Warden still try to export to `PEPPERX_OTLP_ENDPOINT` and
`WARDEN_OTLP_ENDPOINT`: point them at your collector, or set `PEPPERX_TELEMETRY_ENABLED=false` and
`WARDEN_OTLP_ENDPOINT=` to turn export off.

```bash
COMPOSE_PROFILES= docker compose up -d                  # no telemetry
docker compose -f compose.warden.yaml --profile telemetry up -d
```

---

## Running a local build

```bash
# from the repository root
docker build -f docker/server/Dockerfile -t pepperx-server:local .
docker build -f docker/dashboard/Dockerfile -t pepperx-dashboard:local .
cd docker
PEPPERX_SERVER_IMAGE=pepperx-server PEPPERX_DASHBOARD_IMAGE=pepperx-dashboard \
  PEPPERX_VERSION=local docker compose up -d
```

For the Memory stack, the same `PEPPERX_SERVER_IMAGE` and `PEPPERX_DASHBOARD_IMAGE`, with
`PEPPERX_MEMORY_VERSION=local`. For the Warden stack, see [Warden images](#warden-images).

`build-all.sh` and `build-all.bat` (and `build-server.*`, `build-dashboard.*`, `build-warden.*`, and
`build-warden-dashboard.*`) in the repository root build multi-architecture images (`linux/amd64`,
`linux/arm64/v8`) on Docker Build Cloud and push them to Docker Hub; they take the version tag as their argument
(`./build-all.sh v0.4.0`).

To update a local build, run the same `docker build` commands again, then the same `docker compose up -d`:
compose recreates the containers whose image changed and keeps the volumes. `update.sh` is for registry images
([Updating](#updating)).

---

## Factory reset and seed data

`factory/reset.sh` (`reset.bat` on Windows) destroys a stack with `down -v` (its database, extents, and telemetry
history), starts it again, waits until it answers, and seeds sample data. **It deletes every object in the
deployment**; it is for development and demos.

| Command | Stack | Seeds |
|---|---|---|
| `./factory/reset.sh` | `compose.yaml` | `factory/seed.py`: containers, objects of every type, and traffic, through the REST port |
| `./factory/reset.sh --memory` | `compose.memory.yaml` | The same, on the Memory node (port 8100) |
| `./factory/reset.sh --warden` | `compose.warden.yaml` | `factory/seed_warden.py`, through Warden's management API and REST port (below) |
| any of the above with `--empty` | | Nothing: the stack comes back empty (the Warden stack still gets its first-run `example` container) |

`--memory` and `--warden` cannot be combined. The script reads the stack's ports from `.env` (or the environment),
so a stack moved to other ports is reset and seeded on the ports it uses. Run it from `docker/` or anywhere else;
it finds its own directory.

**The Warden seed** creates tenants `acme` and `globex`, each with a tenant administrator, an editor, a viewer, and a
report publisher, a seeding credential (`TenantAdmin`), a CI credential (`Editor` on the `builds` container), a
monitoring credential (`Viewer`), a custom role (`ReportPublisher`, given to the publisher on `reports`), the
containers `reports`, `builds`, and `assets` with different data in each tenant, and some traffic. The users and
their passwords are in [Warden credentials](#warden-credentials). The credentials' access and secret keys are
printed once and written to `warden/seed/credentials.local.json` (git-ignored, readable only by its owner), which
`smoke.py --warden` reads. The seed is safe to run again on its own (`python3 factory/seed_warden.py`): it reuses
existing records and rotates any credential whose secret the file lacks.

---

## Updating

`update.sh` (`update.bat` on Windows) pulls the latest images for the tags in `.env` and restarts the stack on them.
Volumes survive, so stored objects, tenants, and users are kept.

```bash
./update.sh             # compose.yaml: down, pull, up -d
./update.sh --warden    # compose.warden.yaml: pull, then down and up -d (a failed pull changes nothing)
```

To move to a new release, change `PEPPERX_VERSION` (and `WARDEN_VERSION`, `WARDEN_NODE_VERSION`) in `.env` first,
and read the release's CHANGELOG entry. The rolling-restart scripts do not move a node to a new image: they use
`docker restart`, which keeps the container's image. A release with no schema change can be applied while the stack
serves by recreating the nodes (`docker compose pull node`, then `docker compose up -d --no-deps node`); see
[docs/OPERATIONS.md](../docs/OPERATIONS.md#upgrading).

`update.sh` is for registry images. A stack running images you built yourself (for example `WARDEN_VERSION=local`)
has nothing to pull: the pull fails with "pull access denied", and the script names the local images and stops.
For `compose.yaml` it has already run `down`, so start the stack again with `docker compose up -d`; with `--warden`
it stops before touching the stack. Update a local build as in [Running a local build](#running-a-local-build).

### Upgrading a Durable stack to 0.4.0

0.4.0 adds Lua scripts and the schema migrations 11 to 16; the 0.3.0 images of 2026-12-18 already have 14 to 16. Stop every node of an
older 0.3.0 image before the first 0.4.0 node starts: the migration can fail with `deadlock detected` while an older node writes, and an
older node removes rows that search in the newer ones needs. Use the commands under
[0.3.0](#upgrading-a-durable-stack-to-030) with `PEPPERX_VERSION=v0.4.0`: copy the volumes, stop every node, start one, then the
rest. The last query should list versions 11 to 16. Let applications use scripts only when every node runs 0.4.0
([docs/OPERATIONS.md](../docs/OPERATIONS.md#upgrading-to-040)).

### Upgrading a Durable stack to 0.3.0

0.3.0 changes the database schema six times: migration 8 (object versioning), migration 9 (object attributes: each
object's S3 user metadata, content headers, checksum, and multipart part layout), migration 10 (container counter
slots), and migrations 14 to 17 (the change log of search, and values whose last change missed their file). 11 to 13 belong to 0.4.0 and are missing on purpose. All run on the
first 0.3.0 node to start. Stop every node first and do not run older and 0.3.0 nodes against one
database at the same time. Copy both volumes first; there is no downgrade.

```bash
cd docker
docker compose down                          # keeps the volumes
# set PEPPERX_VERSION=v0.3.0 in .env
docker compose pull
docker compose up -d --wait --scale node=1   # one node applies the migrations
docker compose up -d --wait                  # then the rest
docker exec pepperx-postgres psql -U pepperx -d pepperx -c 'SELECT version, description FROM schema_migrations ORDER BY version'
```

`update.sh` does the same in one step but starts every node at once. That is safe: the nodes take turns at the migrations
under a database lock (`v0.3.0` images published before 2026-12-16 do not, so pull first). The Warden stack's
nodes follow the same steps with `docker compose -f compose.warden.yaml`, `WARDEN_NODE_VERSION`, and the `pepperx-warden-postgres` container.

**If you installed 0.3.0 before 2026-12-13.** The `v0.3.0` images were first published on 2026-12-11 with migration
8 only, and republished on 2026-12-13 with migration 9. The tag is the same, so `docker compose pull` fetches the new
images without any change to `.env`, but a node keeps running the old image until it is recreated. Upgrade every node
before clients rely on the new fields: a node still on the 2026-12-11 image starts against the migrated database, and
when it updates an object's tags or metadata it writes the object back without them. The check above should list
versions 9 and 10.

**If you installed 0.3.0 before the end of 2026-12-16.** The images were republished twice on 2026-12-16 under the same
tag. The second publication adds migration 10 and fixes Durable nodes that crashed under their first load. Stop every
node, pull, and recreate them all: an older node running beside the new ones reports wrong object counts. The check
above should list version 10. In the Warden stack, upgrade Warden before its nodes or together with them, and
make sure `warden/node.json` has `"BehindWarden": true` in its `S3` section.

**If you installed 0.3.0 before 2026-12-18.** The images of 2026-12-18 add migrations 14 to 17 under the same tag. Run
`docker compose down` before you start them: a new node that starts while an older one writes can exit with `deadlock
detected`. Do not start an older image on the database afterwards. The check above should list versions 10 and 14 to 17.

The Memory stack has no database and needs no migration; its node starts empty on the new image, as on every
restart. [docs/OPERATIONS.md](../docs/OPERATIONS.md#upgrading-to-030) has the details.

### Upgrading a Durable stack to 0.2.0

0.2.0 changed the database schema. Stop every node before starting 0.2.0 nodes against the database, and do not
run 0.1.x and 0.2.0 nodes against one database at the same time: set `PEPPERX_VERSION` and run `./update.sh`, which
stops the whole stack first. [docs/OPERATIONS.md](../docs/OPERATIONS.md#upgrading) has the details.

---

## Data volumes and backups

| Stack | Volumes (prefixed with the project name, for example `pepperx_extent-data`) | What they hold |
|---|---|---|
| `compose.yaml` | `postgres-data`, `extent-data`, `switchboard-logs`, `prometheus-data`, `tempo-data`, `loki-data`, `grafana-data` | PostgreSQL (`pepperx` and `switchboard`), every node's extents, Switchboard's logs, and the telemetry history |
| `compose.memory.yaml` | `prometheus-data`, `tempo-data`, `loki-data`, `grafana-data` | Telemetry history only. The node keeps nothing on disk |
| `compose.warden.yaml` | `postgres-data`, `extent-data`, `edge-logs`, `prometheus-data`, `tempo-data`, `loki-data`, `grafana-data` (and `bench-nuget`, `bench-build` for the `bench` profile) | PostgreSQL (`pepperx`, `warden`, and `edge`), the nodes' extents, the edge's logs, and the telemetry history |

`docker compose down` keeps the volumes; `down -v` (and `factory/reset.sh`) deletes them. The data that matters is
in `extent-data` (object payloads and data-type snapshots) and `postgres-data` (metadata, and in the Warden stack,
every tenant, user, credential, role, audit record, and the container mapping).

**PepperX backups** (`POST /v1.0/backups`, the dashboard's Backups tab) are point-in-time records in the database
that reference extents. They recover from mistakes, such as a deleted container, but live on the same volumes, so
they do not protect against losing one. Memory mode refuses them. Through Warden, a tenant backs up and restores
only its own containers. See [docs/BACKUPS.md](../docs/BACKUPS.md).

**Volume copies** protect against losing a disk or a host. Stop writes, then copy both stores. For `compose.yaml`:

```bash
cd docker
docker compose stop node
docker exec pepperx-postgres pg_dump -U pepperx -d pepperx -Fc > pepperx-metadata.dump
docker run --rm -v pepperx_extent-data:/data:ro -v "$PWD":/out alpine tar czf /out/pepperx-extents.tgz -C /data .
docker compose start node
```

For the Warden stack, also dump Warden's database, which holds every tenant and credential:

```bash
docker compose -f compose.warden.yaml stop warden node
docker exec pepperx-warden-postgres pg_dump -U pepperx -d pepperx -Fc > pepperx-metadata.dump
docker exec pepperx-warden-postgres pg_dump -U warden -d warden -Fc > warden.dump
docker run --rm -v pepperx-warden_extent-data:/data:ro -v "$PWD":/out alpine tar czf /out/pepperx-extents.tgz -C /data .
docker compose -f compose.warden.yaml start node warden
```

Keep `WARDEN_SECRET_KEY` with the Warden dump: stored credential secrets cannot be read without it. The extent store
matters most: from it alone, a rehydrate rebuilds PepperX's database; the database dump alone cannot bring back
payloads. [docs/OPERATIONS.md](../docs/OPERATIONS.md#backups) covers restores and rehydration.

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
- **`load`:** keeps every surface busy and reports failures per surface, with the time of each. Use it while you
  stop a node, scale, or run `switchboard/rolling-restart.sh`.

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
  PostgreSQL. The per-surface counts and a per-drill summary show what failed and for how long.
- The four wrong-secret checks count as failed sign-ins. Warden refuses every sign-in from an address
  after 10 failures in 5 minutes (the administrator API key too), so run the breach checks at most
  twice in five minutes from one machine.

---

## Troubleshooting

| Symptom | Stack | Likely cause | What to do |
|---|---|---|---|
| `Bind for 0.0.0.0:8000 failed: port is already allocated` | any | Another stack (often the other of `compose.yaml` and `compose.warden.yaml`) or a local process holds the port | Stop the other stack, or move this one ([Running beside another stack](#running-beside-another-stack)) |
| `502` from Switchboard or the edge on every request | `compose.yaml`, Warden | No healthy node (or, in the Warden stack, no ready replica) | `docker compose ps`, then `docker compose logs node` (and `logs warden`) |
| Reads `404` intermittently behind the load balancer | `compose.yaml` | Nodes on different extent stores | Mount the same `extent-data` volume on every node (the stack does) |
| A node exits at startup with a settings error | any | An invalid or contradictory setting in `config/*.json` or `warden/node.json` | The log line names the field and the fix |
| The dashboard's connect screen cannot reach the server | `compose.yaml`, Memory | `PEPPERX_DASHBOARD_SERVER_URL` is not reachable from the browser | Use the REST address the browser can reach (`http://127.0.0.1:8000`, or `:8100` for Memory) |
| `pull access denied for pepperx-warden` | Warden | `WARDEN_IMAGE` and `WARDEN_VERSION` name a local build that was never built, or `update.sh` was run on a local build | Build the images ([Warden images](#warden-images)) and keep the `WARDEN_*IMAGE` and `_VERSION` variables set, or unset them to use the published images |
| `curl http://127.0.0.1:8000/v1.0/api/ready` answers `503` | Warden | The replica has no database, no healthy node yet, or is draining; the first start takes up to a minute | Wait; then `docker compose -f compose.warden.yaml logs warden`. The body lists each check |
| Readiness reports `0 of N nodes healthy` | Warden | The replicas cannot reach the nodes at `backend.nodeHostname` | `docker compose -f compose.warden.yaml logs node`, then check the host name and ports in `warden/warden.json` |
| `admin@pepperx` / `password` is refused | Warden | The database predates the current defaults (its administrator is `admin@pepperx.warden`), or the password was changed | `./factory/reset.sh --warden` for a fresh database, or use the changed password |
| `401 NotAuthorized` to a valid token, on some requests or after a restart | Warden | The replicas have different `WARDEN_TOKEN_KEY` values, or the key changed | Give every replica the same key; keep the old one in `auth.previousTokenEncryptionKeys` while rotating |
| `429 TooManyRequests` on sign-in | Warden | 10 failed sign-ins in 5 minutes from one address, email, or access key | Wait for `Retry-After`; check the audit log for what failed |
| `400` on a data-plane request from an administrator, `TenantRequired` | Warden | Administrators must name the tenant on the data plane | Send `x-tenant-guid: <tenant ID>` (`default` for the system tenant) |
| Every password sign-in answers `400` | Warden, changed settings | `x-password` and `x-secret-key` are refused without TLS | Put TLS on the edge or Warden's listeners, or set `security.allowSecretsWithoutTls` (the stack sets it) |
| `404 NotFound` from Warden for a route PepperX has | Warden | The method or path matches no PepperX route Warden knows, or the container belongs to another tenant | Check the path against [REST_API.md](../docs/REST_API.md); container names are per tenant |
| `501 NotImplemented` on S3 | any | An S3 operation PepperX does not implement (bucket policies, website, replication, encryption configuration, object lock) | See [S3_API.md](../docs/S3_API.md) |
| S3 `SignatureDoesNotMatch` through the Warden stack | Warden | A client signing for another host or region, or a modified `edge/sb.json` without `PreserveHost` | Use the endpoint the client signs for, region `us-west-1`, and path-style addressing (virtual-hosted style needs `PEPPERX_WARDEN_S3_BASE_DOMAINS` and wildcard DNS; see [S3_API.md](../docs/S3_API.md#virtual-hosted-style-addressing)) |
| PostgreSQL `53300: too many clients` (a node answers `500`) | `compose.yaml`, Warden | Nodes and replicas times their pool sizes exceed `max_connections` (600) | Raise `max_connections` in the compose file, or lower `Database.MaxPoolSize` and `database.maxPoolSize` |
| An MCP over HTTP client gets "session not found" | any | Its session's node was restarted | The client runs `initialize` again; MCP SDKs do this |

More in [docs/OPERATIONS.md](../docs/OPERATIONS.md#troubleshooting).

---

## Test dependencies

`compose.test.yaml` is not a deployment. It starts what the automated tests in `src/Test.Automated`
need: a throwaway PostgreSQL (`127.0.0.1:5433`, data in tmpfs) for the Durable-mode suites, and a pinned
Redis 8.12.1 (`127.0.0.1:6391`) that the RESP parity suites compare PepperX's replies against. The PostgreSQL data lives in tmpfs, so it is limited to
about half of Docker's memory; each test run drops databases that earlier runs left behind (nothing connected and
more than 12 hours old), so crashed runs do not fill it up.

| Container | Image | Host port | Credentials |
|---|---|---|---|
| `pepperx-test-postgres` | `postgres:17` | `5433` | `pepperx_test` / `pepperx_test`, database `pepperx_test` |
| `pepperx-test-redis` | `redis:8.12.1` | `6391` | none |
| `pepperx-test-mysql` | `mysql:8.4` | `3307` | `root` / `Test_Passw0rd` |
| `pepperx-test-sqlserver` | `mcr.microsoft.com/mssql/server:2022-latest` | `14333` | `sa` / `Test_Passw0rd` |

```bash
docker compose -f docker/compose.test.yaml up -d
cd src/Test.Automated && dotnet run -- --suite <id>
```

Suites that need either one skip themselves when it is not running. `PEPPERX_TEST_DB_*` and
`PEPPERX_TEST_REDIS` point the tests elsewhere.

MySQL 8.4 and SQL Server 2022 (`linux/amd64`, emulated on Apple silicon) are for Warden's database provider runs,
with the password `Test_Passw0rd`. Warden's suites use SQLite unless a provider is named:

```bash
docker compose -f docker/compose.test.yaml up -d postgres mysql sqlserver
cd src/Test.Automated && dotnet run -- --provider mysql        # or postgresql, sqlserver
```

`PEPPERX_WARDEN_TEST_PROVIDER` selects the provider too, and `PEPPERX_WARDEN_TEST_MYSQL_*` and
`PEPPERX_WARDEN_TEST_SQLSERVER_*` (`HOST`, `PORT`, `USER`, `PASSWORD`) point the suites elsewhere
(`src/Test.Shared/Suites/Warden/WardenTestDatabase.cs`).
A named provider that is not running fails the run rather than falling back to SQLite.

---

## Configuration, operations, and security

- **Node settings:** [`config/README.md`](config/README.md), and
  [docs/OPERATIONS.md](../docs/OPERATIONS.md#configuration).
- **Warden settings:** [`warden/README.md`](warden/README.md) and [docs/WARDEN.md](../docs/WARDEN.md).
- **Scaling, rolling restarts, upgrades, backups, factory reset, troubleshooting:**
  [docs/OPERATIONS.md](../docs/OPERATIONS.md).
- **Security:** PepperX has no authentication of its own, and every password in `config/`, `switchboard/sb.json`,
  `warden/`, and `.env` is public. Without Warden, keep the stack on a private network behind your application, and
  change Switchboard's `AdminToken` and `SecretEncryptionKey`, the PostgreSQL passwords, and Grafana's admin password
  before anyone else can reach it. With Warden, also change the administrator password, the administrator API key,
  and the token and secret keys, and terminate TLS. See [Security](../README.md#security).
