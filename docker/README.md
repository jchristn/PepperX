# Docker

Ready-to-run PepperX deployments.

| File | What it runs |
|---|---|
| `compose.yaml` | **Highly available, Durable mode.** Switchboard v7 in front of two or more PepperX nodes, PostgreSQL, the PepperX dashboard, the Switchboard dashboard, and the observability stack. Only Switchboard publishes ports. |
| `compose.memory.yaml` | One Memory-mode node and the dashboard, with optional observability. Keeps everything in process memory and persists nothing. |
| `compose.test.yaml` | PostgreSQL and a reference Redis for the automated test suite. Not a deployment. |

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
| `compose.test.yaml` | Test dependencies ([Test dependencies](#test-dependencies)) |
| `.env` | Every variable both stacks read, with its default |
| `config/` | PepperX settings files: `node.json` (shared by every Durable node) and `memory.json` |
| `switchboard/sb.json` | Switchboard settings: listeners, origins, endpoints, TCP endpoints, telemetry |
| `switchboard/rolling-restart.sh` | Restarts every node, one at a time, through Switchboard's drain API |
| `postgres-init/` | Creates Switchboard's role and database in the shared PostgreSQL on a fresh volume |
| `smoke/` | Smoke and load tests for the highly available stack |
| `server/Dockerfile`, `dashboard/Dockerfile` | The PepperX images |
| `otel-collector/`, `prometheus/`, `tempo/`, `loki/`, `grafana/` | The observability stack. Grafana has a `PepperX` folder and four `Switchboard` folders |
| `factory/` | Reset-and-seed scripts |
| `update.sh`, `update.bat` | Pull the latest images and restart, keeping data |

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

### Test dependencies (`compose.test.yaml`)

| Container | Image | Host port | Credentials |
|---|---|---|---|
| `pepperx-test-postgres` | `postgres:17` | `5433` | `pepperx_test` / `pepperx_test`, database `pepperx_test` |
| `pepperx-test-redis` | `redis:8.12.1` | `6391` | none |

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

RESP and MCP over TCP are proxied at the TCP level. Without help, a node would see Switchboard's address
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
