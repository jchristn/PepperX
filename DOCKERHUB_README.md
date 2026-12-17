<div align="center">

  <img src="https://raw.githubusercontent.com/jchristn/PepperX/main/assets/logo.png" alt="PepperX" width="150" height="150">

  # PepperX

  **An enterprise-grade multiprotocol key-value store. Object containers over S3, REST, WebSockets, MCP, and Redis RESP, from one namespace, with native Redis data types and searchable metadata.**

  [GitHub](https://github.com/jchristn/PepperX) · [Documentation](https://github.com/jchristn/PepperX/tree/main/docs) · [Changelog](https://github.com/jchristn/PepperX/blob/main/CHANGELOG.md) · [Discord](https://discord.gg/tRAN8HgvK5)

</div>

---

## Images

| Image | What it is | Ports |
|---|---|---|
| [`jchristn77/pepperx-server`](https://hub.docker.com/r/jchristn77/pepperx-server) | A PepperX node | REST 8000, S3 8001, WebSockets 8002, MCP 8003 (HTTP) and 8004 (TCP), RESP 6379 |
| [`jchristn77/pepperx-dashboard`](https://hub.docker.com/r/jchristn77/pepperx-dashboard) | The PepperX admin dashboard (React, served by nginx) | 80 |

The current release is **v0.3.0 (alpha)**, which adds object versioning, PepperX.Warden, and an S3 port that behaves
like Amazon S3 for everyday clients. The `v0.3.0` images were last republished on 2026-12-16; if you pulled them
before, pull again (a Warden before its nodes) and read the
[upgrade notes](https://github.com/jchristn/PepperX/blob/main/CHANGELOG.md#030---2026-12-13). The release is covered by
more than 7,000 backend test cases, by Redis parity scripts run against a real Redis 8.12.1, and by an S3 client
matrix (the AWS CLI, boto3, the AWS SDK for JavaScript v3, rclone, s3cmd, and the MinIO client), but it has not run in
production yet. Interfaces, the database schema, and
the on-disk format may change before 1.0, so pin a tag rather than using `latest`.

PepperX.Warden, the authentication and multi-tenancy layer, ships its own images,
[`jchristn77/pepperx-warden`](https://hub.docker.com/r/jchristn77/pepperx-warden) and
[`jchristn77/pepperx-warden-dashboard`](https://hub.docker.com/r/jchristn77/pepperx-warden-dashboard), from v0.3.0
(see [Two ways to deploy](#two-ways-to-deploy)).

---

## What it is

PepperX stores keys in containers and lets every client reach the same data over the protocol it already speaks. A
container is an S3 bucket and a RESP database at the same time, so a hash written with `HSET` reads as JSON over REST,
a file uploaded with `aws s3 cp` downloads over REST, and an LLM agent on MCP sees all of it. There is one copy and
nothing to synchronize.

Every key carries metadata you can search on and extend, in three forms:

| Form | Example | Searchable |
|---|---|:---:|
| **Labels** | `["invoice", "2026", "paid"]` | yes |
| **Tags** | `{"customer": "acme", "region": "us-west"}` | yes |
| **Object** | any JSON, arbitrarily nested | stored and returned |

Values are bytes or any of the Redis data types: hashes, lists, sets, sorted sets, streams with consumer groups,
geospatial indexes, HyperLogLog, bitmaps, JSON documents, Bloom and Cuckoo filters, Count-min sketches, Top-K,
t-digest, time series, and vector sets, with `FT.*` search over hashes and JSON documents.

| Protocol | Port | Use it for |
|---|---|---|
| **REST** | 8000 | The complete surface, with an OpenAPI document and Swagger UI at `/swagger` |
| **S3** | 8001 | Anything built on S3, with the AWS CLI and SDKs at their defaults: streamed downloads of any size, multipart upload, checksums, conditional requests, user metadata, presigned URLs and POST uploads, virtual-hosted addressing, and bucket versioning |
| **Redis RESP** | 6379 | Code that already speaks Redis: every core and Redis 8 type, transactions, pub/sub, blocking commands |
| **WebSockets** | 8002 | REST-equivalent operations over one connection, plus change notifications |
| **MCP** | 8003 (HTTP), 8004 (TCP) | Tool access for LLM agents, each tool with a full JSON Schema |

---

## Use cases

**One backend for many kinds of client.** An application on HTTP, a data pipeline on S3, a service on Redis, and an
agent on MCP can all read and write the same objects. Adding a protocol means pointing another client at the node.

**Redis data types that persist across nodes.** In Durable mode, every structured value is stored in PostgreSQL and
on disk, and works across nodes: a counter incremented from two nodes ends at the right value, and a `BLPOP` blocked
on one node is served by a push on another.

**Storage you can recover.** String payloads are written to immutable, self-describing extent files with a SHA-256
checksum, so the metadata database can be rebuilt from storage alone. Deletes drain in-flight reads before destroying
anything, and backups pin a point-in-time view without copying payloads.

**History you can roll back.** Turn on versioning for a container and an overwrite keeps the previous value, while a
delete leaves a marker instead of destroying anything. Old versions can be read, listed, and restored over S3 with
the AWS CLI's usual version commands, or over REST, WebSockets, and MCP, and retention settings expire them on a
schedule. See [VERSIONING.md](https://github.com/jchristn/PepperX/blob/main/docs/VERSIONING.md).

**A fast single-node cache.** Memory mode keeps everything in RAM on one node, with Redis's eviction policies and a
memory limit you can change without a restart.

PepperX runs Lua scripts and functions from v0.4.0
([SCRIPTING.md](https://github.com/jchristn/PepperX/blob/main/docs/SCRIPTING.md)). It is not all of Redis (no ACLs, modules, Cluster protocol, or replication) and not all of S3 (no bucket
policies or real ACLs, no KMS or customer-key encryption, no object lock, and no lifecycle rules beyond expiring old
versions and incomplete uploads). A request that asks for one of those is refused rather than quietly ignored. The
[README](https://github.com/jchristn/PepperX#what-it-is-not) lists the gaps.

---

## Architecture

Each node runs in one of two modes, chosen at startup with `PEPPERX_MODE`:

| | **Durable** (default) | **Memory** |
|---|---|---|
| Storage | PostgreSQL for metadata and structured values, extent files on disk for string payloads | Everything in RAM |
| Nodes | Any number of stateless nodes behind a load balancer | One |
| Survives a restart | Yes | No |
| Needs | PostgreSQL and a shared volume at `/app/data/extents` | Nothing |

In a cluster, nodes share the database and the extent volume, and need no leader election or resharding: add a node
behind the load balancer to add capacity. The repository's Docker stack puts two Durable nodes behind
[Switchboard](https://github.com/jchristn/switchboard), with PostgreSQL, the dashboard, and an OpenTelemetry stack
(collector, Prometheus, Tempo, Loki, Grafana with provisioned dashboards).

```
   your application ──> Switchboard ──> PepperX nodes ──> PostgreSQL
                                             └──────────> shared extent volume
```

---

## Security

> [!WARNING]
> **A PepperX node has no authentication.** Every REST, WebSocket, MCP, and RESP endpoint answers anyone who can
> reach the port, including deleting containers, `FLUSHALL`, restores, and reading the node's settings with their
> credentials. Never publish a node's ports to the internet or to a network you do not trust.

S3 is open by default too: unsigned requests and requests signed with any key are accepted. Set
`S3.AllowAnonymous` to false in the settings file to require a signature (Signature Version 4, or 2) made with the
node's one static key pair, in the `Authorization` header, a presigned URL, or a browser POST upload's policy; the
chunk and trailer signatures of streamed uploads are then checked too. RESP behaves like Redis's `default` user with no password.

Run a node on a private network behind your own application, which authenticates its users and decides what each
may do. For a platform that clients connect to directly with their own credentials, use PepperX.Warden.

---

## Two ways to deploy

| | **Backend service** (these images) | **Storage platform** (with PepperX.Warden) |
|---|---|---|
| Who connects | Your application's servers only | People, applications, and agents, each with a credential |
| Authentication | Your application's job | Sessions, access keys, signed requests, S3 Signature Version 4, RESP `AUTH` |
| Tenants and roles | Your application's job | Built in, enforced on every protocol, with an audit log |
| Network | Private only | Warden's ports may face clients, with TLS |
| How to run | `docker run`, or `docker/compose.yaml` from the repository | `docker/compose.warden.yaml` from the repository, with the `pepperx-warden` and `pepperx-warden-dashboard` images |

---

## Getting started

### One Memory-mode node

The quickest way to try PepperX. Start from the repository's Memory settings file, which binds every listener inside
the container (MCP's default, `localhost`, would not be reachable from outside it), and bind the ports to `127.0.0.1`
so only your own machine can reach them:

```bash
curl -O https://raw.githubusercontent.com/jchristn/PepperX/main/docker/config/memory.json
docker run -d --name pepperx \
  -p 127.0.0.1:8000:8000 -p 127.0.0.1:8001:8001 -p 127.0.0.1:8002:8002 \
  -p 127.0.0.1:8003:8003 -p 127.0.0.1:8004:8004 -p 127.0.0.1:6379:6379 \
  -v "$PWD/memory.json:/app/pepperx.json:ro" \
  jchristn77/pepperx-server:v0.3.0

curl http://127.0.0.1:8000/v1.0/api/health
# {"Status":"Healthy","Product":"PepperX","Version":"0.3.0","Mode":"Memory"}
```

Store an object with labels and tags, read it back, and find it by its metadata:

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/containers \
  -H 'Content-Type: application/json' -d '{"Name":"orders"}'

curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/orders/object?key=2026/order-1001.json' \
  -H 'Content-Type: application/json' \
  -H 'x-pepperx-labels: order,paid' \
  -H 'x-pepperx-tags: customer=acme&region=us-west' \
  -d '{"total":42.50}'

curl 'http://127.0.0.1:8000/v1.0/containers/orders/object?key=2026/order-1001.json'
# {"total":42.50}

curl -X POST http://127.0.0.1:8000/v1.0/objects/enumerate \
  -H 'Content-Type: application/json' -d '{"Labels":["paid"],"Tags":{"customer":"acme"}}'
```

The same container over S3 and Redis:

```bash
export AWS_ACCESS_KEY_ID=pepperx AWS_SECRET_ACCESS_KEY=pepperx AWS_DEFAULT_REGION=us-west-1
aws --endpoint-url http://127.0.0.1:8001 s3 ls s3://orders/ --recursive
aws --endpoint-url http://127.0.0.1:8001 s3api head-object --bucket orders --key 2026/order-1001.json --checksum-mode ENABLED

redis-cli -h 127.0.0.1 -p 6379 HSET session:42 user ada visits 1
curl 'http://127.0.0.1:8000/v1.0/containers/resp0/object?key=session:42'   # Redis database 0 is the container resp0
```

### The dashboard

```bash
docker run -d --name pepperx-dashboard -p 127.0.0.1:3000:80 \
  -e PEPPERX_SERVER_URL=http://127.0.0.1:8000 \
  jchristn77/pepperx-dashboard:v0.3.0
```

Open http://127.0.0.1:3000. `PEPPERX_SERVER_URL` is the node's REST address as your browser sees it. There is no
sign-in.

<img src="https://raw.githubusercontent.com/jchristn/PepperX/main/assets/screenshots/standard-objects.webp" alt="The PepperX dashboard's objects view" width="900">

### A Durable node with your own settings

A Durable node reads its settings from `/app/pepperx.json` and stores extents under `/app/data/extents`. Mount both,
and point it at your PostgreSQL:

```bash
docker run -d --name pepperx \
  -p 127.0.0.1:8000:8000 -p 127.0.0.1:8001:8001 -p 127.0.0.1:6379:6379 \
  -v "$PWD/pepperx.json:/app/pepperx.json" \
  -v pepperx-extents:/app/data/extents \
  -e PEPPERX_DB_HOSTNAME=postgres -e PEPPERX_DB_USERNAME=pepperx -e PEPPERX_DB_PASSWORD=change-me \
  jchristn77/pepperx-server:v0.3.0
```

Example settings files are in [`docker/config/`](https://github.com/jchristn/PepperX/tree/main/docker/config), and
every setting and environment variable is listed in
[OPERATIONS.md](https://github.com/jchristn/PepperX/blob/main/docs/OPERATIONS.md).

### The full stack

For a highly available cluster with PostgreSQL, Switchboard, the dashboard, and Grafana, clone the repository and use
its Compose files:

```bash
git clone https://github.com/jchristn/PepperX.git
cd PepperX/docker
docker compose up -d
```

[`docker/README.md`](https://github.com/jchristn/PepperX/blob/main/docker/README.md) covers every service, port,
credential, and variable, plus the Warden stack.

---

## Environment variables

The most common ones. Each overrides the matching value in the settings file.

| Variable | Purpose |
|---|---|
| `PEPPERX_MODE` | `Durable` (default) or `Memory` |
| `PEPPERX_NODE_ID` | This node's ID in a cluster |
| `PEPPERX_DB_HOSTNAME`, `PEPPERX_DB_PORT`, `PEPPERX_DB_DATABASE`, `PEPPERX_DB_USERNAME`, `PEPPERX_DB_PASSWORD` | PostgreSQL, in Durable mode |
| `PEPPERX_STORAGE_ROOT` | Where extent files are written |
| `PEPPERX_MEMORY_MAX_BYTES`, `PEPPERX_MEMORY_EVICTION_POLICY` | Memory mode's limit and eviction policy |
| `PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS` | How often version retention runs, in seconds (default 300) |
| `PEPPERX_REST_PORT`, `PEPPERX_S3_PORT`, `PEPPERX_WS_PORT`, `PEPPERX_MCP_HTTP_PORT`, `PEPPERX_MCP_TCP_PORT`, `PEPPERX_RESP_PORT` | Listener ports inside the container |
| `PEPPERX_S3_ALLOW_ANONYMOUS`, `PEPPERX_S3_STATIC_ACCESS_KEY`, `PEPPERX_S3_STATIC_SECRET_KEY` | `false` requires every S3 request to be signed with this key pair (default `true`, `pepperx`, `pepperx`). |
| `PEPPERX_S3_BEHIND_WARDEN` | `true` on a node whose S3 port only Warden reaches (default `false`). |
| `PEPPERX_S3_BASE_DOMAINS` | Host names under which S3 requests name the bucket in the host (virtual-hosted style), comma-separated; empty by default, which leaves path-style only |
| `PEPPERX_S3_CORS_ORIGINS` | Origins a browser page may call the S3 port from, comma-separated, or `*`; empty by default (no CORS) |
| `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM` | `CRC64NVME` (default) or `None`: the checksum stored for a write that carries none |
| `PEPPERX_S3_VERIFY_CHUNK_SIGNATURES` | `true` (default) verifies the chunk and trailer signatures of streamed uploads when `S3.AllowAnonymous` is false |
| `PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST` | `true` only if the extent volume is encrypted: accepts `x-amz-server-side-encryption: AES256` instead of refusing it |
| `PEPPERX_MAX_USER_METADATA_BYTES` | Largest total of an object's S3 user metadata (default 2048, at most 8192) |
| `PEPPERX_REST_TRUSTED_PROXIES`, `PEPPERX_S3_TRUSTED_PROXIES`, `PEPPERX_WS_TRUSTED_PROXIES`, `PEPPERX_MCP_HTTP_TRUSTED_PROXIES` | Proxies whose `X-Forwarded-For` is trusted, comma-separated addresses or CIDR ranges. Behind PepperX.Warden, browser POST uploads need `PEPPERX_S3_TRUSTED_PROXIES` to include Warden and `PEPPERX_S3_BEHIND_WARDEN=true` |
| `PEPPERX_TELEMETRY_ENABLED`, `PEPPERX_TELEMETRY_OTLP_ENDPOINT`, `PEPPERX_TELEMETRY_OTLP_PROTOCOL` | OpenTelemetry export |
| `PEPPERX_SETTINGS_FILE` | A settings file other than `/app/pepperx.json` |

---

## Clients

S3 and RESP mean the AWS SDKs and the Redis clients you already use work unchanged; StackExchange.Redis, redis-py,
ioredis, and `redis-benchmark` are run against PepperX by its test suites. First-party SDKs for C#, Python, and
JavaScript give typed REST and WebSocket clients: see
[sdk/](https://github.com/jchristn/PepperX/tree/main/sdk).

---

## License

MIT. See [LICENSE.md](https://github.com/jchristn/PepperX/blob/main/LICENSE.md).
