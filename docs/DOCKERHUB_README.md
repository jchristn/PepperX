<div align="center">
  <img src="https://raw.githubusercontent.com/jchristn/PepperX/main/assets/logo.png" alt="PepperX" width="140" height="140">
</div>

# PepperX

> **Alpha, v0.6.0.** Interfaces, the database schema, and on-disk formats may change between releases.

A key-value store with native Redis data types and searchable metadata, reachable over five protocols
at once: REST, S3, Redis RESP, WebSockets, and MCP. From v0.7.0 containers can also be mounted as network drives over
NFS and SMB, once turned on ([FILES.md](https://github.com/jchristn/PepperX/blob/main/docs/FILES.md)). Values are strings or any Redis
type: hashes, lists, sets, sorted sets, streams, geospatial indexes, HyperLogLog, JSON documents,
Bloom and Cuckoo filters, Count-min sketches, Top-K, t-digest, time series, and vector sets, plus the
Query Engine (`FT.*`). RESP adds transactions, pub/sub, keyspace notifications, blocking commands, and, from v0.4.0,
[Lua scripts and functions](https://github.com/jchristn/PepperX/blob/main/docs/SCRIPTING.md);
REST, WebSockets, and MCP read and write every type as JSON. A container can keep the history of its
objects with versioning, which follows Amazon S3's model on S3 and works the same way on the other
protocols ([VERSIONING.md](https://github.com/jchristn/PepperX/blob/main/docs/VERSIONING.md)), and from v0.6.0 a
container can be snapshotted at one instant, read in place, rolled back, and cloned
([SNAPSHOTS.md](https://github.com/jchristn/PepperX/blob/main/docs/SNAPSHOTS.md)).

The S3 port is built for the AWS CLI and SDKs at their default settings: downloads stream at any size, `Content-MD5`
and the flexible checksums are verified and returned, conditional reads and writes work, objects keep `x-amz-meta-*`
user metadata and their content headers, and presigned URLs, browser POST uploads, and virtual-hosted addressing are
supported ([S3_API.md](https://github.com/jchristn/PepperX/blob/main/docs/S3_API.md)). If you run an
earlier version, read [Converting the storage of 0.4.0 or earlier](#converting-the-storage-of-040-or-earlier) before you pull.

The server image runs in one of two modes:

| | Durable mode | Memory mode |
|---|---|---|
| Storage | PostgreSQL, plus files on a volume or on separate storage nodes | Process memory only |
| Processes | One, or any number of controllers and storage nodes | One |
| Persistence | Full | **None: data is lost when the container stops** |
| Limits | Disk and PostgreSQL | A memory limit with Redis's eviction policies |

⚠️ **PepperX is unauthenticated by design.** It is backend infrastructure meant to run inside a
trusted network behind a service that performs its own access control. Do not publish these ports to
the internet.

- Source and full documentation: https://github.com/jchristn/PepperX
- License: MIT

---

## Images

| Image | Contents |
|---|---|
| `jchristn77/pepperx-server` | The server, in either mode. One that uses storage nodes is called a controller |
| `jchristn77/pepperx-storage` | A storage node, which keeps objects for several controllers ([its page](https://hub.docker.com/r/jchristn77/pepperx-storage)) |
| `jchristn77/pepperx-dashboard` | React admin dashboard (static, served by nginx) |
| `jchristn77/pepperx-warden` | PepperX.Warden: authentication, tenants, and access control in front of the controllers ([below](#pepperxwarden)) |
| `jchristn77/pepperx-warden-dashboard` | The Warden dashboard (static, served by nginx) |

Tags: `v0.6.0` for a pinned version, `latest` for the newest build. Pin the version in anything you
depend on: this is alpha software, and `latest` will move under you.

All five images are multi-architecture: `linux/amd64` and `linux/arm64/v8`, so they run on Intel/AMD
servers and on ARM (Apple silicon, Graviton, Raspberry Pi) without a platform override.

---

## Quick start: Durable mode

Durable mode needs PostgreSQL for metadata and data-type members, and a volume for objects. One server keeps
them itself, as one copy.

```yaml
# compose.yaml
name: pepperx

services:
  postgres:
    image: postgres:17
    environment:
      POSTGRES_USER: pepperx
      POSTGRES_PASSWORD: pepperx
      POSTGRES_DB: pepperx
    volumes:
      - postgres-data:/var/lib/postgresql/data
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U pepperx -d pepperx"]
      interval: 5s
      retries: 20

  pepperx:
    image: jchristn77/pepperx-server:v0.6.0
    depends_on:
      postgres: { condition: service_healthy }
    ports:
      - "8000:8000"   # REST
      - "8001:8001"   # S3
      - "8002:8002"   # WebSockets
      - "8003:8003"   # MCP over HTTP
      - "8004:8004"   # MCP over TCP
      - "6379:6379"   # Redis RESP
    volumes:
      - ./single.json:/app/pepperx.json:ro
      - storage-data:/app/data/storage

  dashboard:
    image: jchristn77/pepperx-dashboard:v0.6.0
    environment:
      # Pre-filled on the connect screen. Resolved by the browser, not the container.
      PEPPERX_SERVER_URL: http://127.0.0.1:8000
    ports:
      - "3000:80"

volumes:
  postgres-data:
  storage-data:
```

```bash
curl -O https://raw.githubusercontent.com/jchristn/PepperX/main/docker/config/single.json   # Database.Hostname is already "postgres"
docker compose up -d
```

Then open http://127.0.0.1:3000 and connect the dashboard to `http://127.0.0.1:8000`.

For several controllers behind a load balancer, with failover, and for data on several machines, use the scale-out stack in the
repository's [`docker/`](https://github.com/jchristn/PepperX/tree/main/docker) directory (controllers
behind Switchboard, and storage nodes) and read
[High availability](https://github.com/jchristn/PepperX/blob/main/docs/HIGH_AVAILABILITY.md) and
[Storage](https://github.com/jchristn/PepperX/blob/main/docs/STORAGE.md).
[Architecture](https://github.com/jchristn/PepperX/blob/main/docs/ARCHITECTURE.md) has the diagrams.

## Quick start: Memory mode

Memory mode needs no PostgreSQL and no volume. Start from the Memory settings file and give the
container a memory limit; by default PepperX keeps its data under 75% of the memory .NET may use,
which follows the container's limit.

```yaml
# compose.yaml
name: pepperx-memory

services:
  pepperx:
    image: jchristn77/pepperx-server:v0.6.0
    mem_limit: 2g
    environment:
      PEPPERX_MODE: Memory
      PEPPERX_MEMORY_EVICTION_POLICY: allkeys-lru   # or noeviction (the default), allkeys-lfu, ...
    ports:
      - "8000:8000"
      - "8001:8001"
      - "8002:8002"
      - "8003:8003"
      - "8004:8004"
      - "6379:6379"
    volumes:
      - ./memory.json:/app/pepperx.json:ro

  dashboard:
    image: jchristn77/pepperx-dashboard:v0.6.0
    environment:
      PEPPERX_SERVER_URL: http://127.0.0.1:8000
    ports:
      - "3000:80"
```

```bash
curl -O https://raw.githubusercontent.com/jchristn/PepperX/main/docker/config/memory.json
docker compose up -d
```

**A Memory-mode controller is a single node.** Two of them behind a load balancer are two unrelated
datasets. Restarting, recreating, or upgrading the container discards everything in it, and backups and
rehydration are refused.

---

## Configuration

The server reads `pepperx.json` from its working directory (`/app`). Mount yours:

```yaml
volumes:
  - /etc/pepperx/production.json:/app/pepperx.json:ro
```

Configuration is file-based: the settings are nested and typed, and flattening them into dozens of
variables would make a full configuration harder to read. Start from the
[file for one Durable controller](https://raw.githubusercontent.com/jchristn/PepperX/main/docker/config/single.json), the
[file for controllers with storage nodes](https://raw.githubusercontent.com/jchristn/PepperX/main/docker/config/node.json), or the
[Memory file](https://raw.githubusercontent.com/jchristn/PepperX/main/docker/config/memory.json).

The settings you must change for a container deployment:

| Setting | Why |
|---|---|
| `Database.Hostname` | Durable mode: point at your PostgreSQL service name, not `localhost` |
| `Mcp.Hostname` | Set to `"*"`; the default `127.0.0.1` binds loopback and is unreachable from outside the container |

A few environment variables override the file at startup:

| Variable | Effect |
|---|---|
| `PEPPERX_MODE` | `Memory` or `Durable`; sets `Storage.Driver` and `Database.Type` together |
| `PEPPERX_STORAGE_VOLUMES` | `Storage.Distributed.InProcessStorageNode.Volumes`: where a controller without separate storage nodes keeps its data |
| `PEPPERX_STORAGE_SEEDS`, `PEPPERX_STORAGE_CLUSTER_KEY` | `Storage.Distributed.Seeds` and `ClusterKey`: the storage nodes to use, and the key they share with the controllers |
| `PEPPERX_MEMORY_MAX_BYTES` | `Storage.Memory.MaxMemoryBytes`; `0` means 75% of available memory |
| `PEPPERX_MEMORY_EVICTION_POLICY` | One of Redis's eight policy names |
| `PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS` | `Storage.VersionRetentionSweepIntervalSeconds`: how often version retention runs (default 300) |
| `PEPPERX_MAX_USER_METADATA_BYTES` | `Storage.MaxUserMetadataBytes`: largest total of an object's user metadata (default 2048, at most 8192) |
| `PEPPERX_NFS_ENABLED`, `PEPPERX_SMB_ENABLED` | `Nfs.Enabled`, `Smb.Enabled` (from v0.7.0): `true` turns NFS or SMB on (default `false`). Publish the ports too |
| `PEPPERX_SMB_ACCOUNT_KEY` | `Smb.AccountKey` (from v0.7.0): encrypts the stored SMB passwords, 32 bytes in base64, the same on every controller. Without it a generated key is kept in the database |
| `PEPPERX_S3_ALLOW_ANONYMOUS`, `PEPPERX_S3_STATIC_ACCESS_KEY`, `PEPPERX_S3_STATIC_SECRET_KEY` | `false` requires every S3 request to be signed with this key pair (default `true`, `pepperx`, `pepperx`). |
| `PEPPERX_S3_BEHIND_WARDEN` | `S3.BehindWarden`: `true` on a controller whose S3 port only Warden reaches (default `false`). |
| `PEPPERX_S3_BASE_DOMAINS` | `S3.BaseDomains`, comma-separated: host names under which requests are virtual-hosted style (default empty: path-style only) |
| `PEPPERX_S3_CORS_ORIGINS` | `S3.CorsOrigins`, comma-separated origins, or `*`, that browser pages may call the S3 port from (default empty: no CORS) |
| `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM` | `S3.DefaultChecksumAlgorithm`: `CRC64NVME` (default) or `None`, the checksum stored for a write that sends none |
| `PEPPERX_S3_VERIFY_CHUNK_SIGNATURES` | `S3.VerifyChunkSignatures`: `true` (default) checks streamed uploads' chunk and trailer signatures when `S3.AllowAnonymous` is false |
| `PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST` | `S3.AttestEncryptionAtRest`: `true` only when the volumes of the storage nodes are encrypted; then `x-amz-server-side-encryption: AES256` is accepted instead of refused |
| `PEPPERX_RESP_SCRIPTING_*` | `Resp.Scripting.*` (from v0.4.0): `PEPPERX_RESP_SCRIPTING_ENABLED` (default `true`) runs [Lua scripts](https://github.com/jchristn/PepperX/blob/main/docs/SCRIPTING.md) over RESP; `_ALLOW_ON_COMMAND_INTERFACE` and `_ALLOW_ON_MCP` (both `false`) also over REST and WebSockets, and over MCP; `_FUNCTION_DIRECTORY` names a directory of libraries for Memory mode; the others are limits |
| `PEPPERX_REST_TRUSTED_PROXIES`, `PEPPERX_S3_TRUSTED_PROXIES`, `PEPPERX_WS_TRUSTED_PROXIES`, `PEPPERX_MCP_HTTP_TRUSTED_PROXIES` | Proxies whose `X-Forwarded-For` is trusted (addresses or CIDR ranges). Behind Warden, browser POST uploads need `S3.TrustedProxies` to include Warden and `PEPPERX_S3_BEHIND_WARDEN=true` |
| `PEPPERX_TELEMETRY_ENABLED`, `PEPPERX_TELEMETRY_OTLP_ENDPOINT`, `PEPPERX_TELEMETRY_OTLP_PROTOCOL` | OpenTelemetry export |

The mode is the pair `Storage.Driver` and `Database.Type`: `Memory` with `Memory`, or `Distributed` with
`Postgresql`. Any other pair stops the controller at startup with one line naming the fix. Most settings
are read once at startup; the memory limit, eviction policy, keyspace notification flags, and a few
others change live through `PUT /v1.0/admin/settings` or RESP `CONFIG SET`.

### Dashboard

The dashboard image takes one variable:

| Variable | Default | Notes |
|---|---|---|
| `PEPPERX_SERVER_URL` | `http://127.0.0.1:8000` | Pre-filled on the connect screen |

A static bundle cannot read environment variables, so the container writes this into `config.json`
in the web root at startup and the app fetches it before rendering. That keeps one image usable
against any controller.

The browser resolves this address, not the container, so a compose service name like
`http://node1:8000` will not work. The address must also be the controller's REST port (8000), not the
RESP port (6379) that also appears in `docker ps` for the same container.

---

## Volumes

| Path | Contents |
|---|---|
| `/app/data/storage` | Durable mode without separate storage nodes: object payloads and structured-value snapshots. **Mount a volume.** |
| `/app/pepperx.json` | Settings file, mounted read-only |

Without a volume on `/app/data/storage`, removing the container destroys every object while the metadata database keeps describing
them. A controller that uses separate storage nodes needs no volume: they have their own. Memory mode writes nothing to disk.

---

## Ports

| Port | Protocol |
|---|---|
| 8000 | REST (plus Swagger UI at `/swagger`) |
| 8001 | S3 (buckets, objects, tags, multipart upload, checksums, conditional requests, user metadata, presigned URLs and POST uploads, versioning, and the lifecycle rules for old versions and incomplete uploads; other S3 operations answer `501 NotImplemented`, and headers asking for encryption, object lock, or a storage class PepperX does not have are refused) |
| 8002 | WebSockets |
| 8003 | MCP over Streamable HTTP |
| 8004 | MCP over TCP JSON-RPC |
| 6379 | Redis RESP |
| 2049; 20048, 32803, and 111 for NFSv3 | NFS (from v0.7.0, off by default) |
| 445 | SMB (from v0.7.0, off by default) |

All are configurable in `pepperx.json`; these are the defaults.

---

## Converting the storage of 0.4.0 or earlier

Up to 0.4.0, Durable controllers shared one volume of extent files at `/app/data/extents`. Servers with storage nodes do not read it, and do not start on a
database that points to it. Change your compose file as in [the quick start](#quick-start-durable-mode), with `storage-data` and the new settings file, and
leave the volume `extent-data` where it is. Then stop PepperX, wait a minute, and convert with the new image:

```bash
docker compose stop pepperx
mkdir -p conversion && chmod 777 conversion      # lists of damaged files are written here
docker compose run --rm -v pepperx_extent-data:/old/extents -v "$PWD/conversion":/old \
  -e PEPPERX_STORAGE_ROOT=/old/extents pepperx convert-storage
docker compose up -d
```

The command shows what it will do and asks first. The old files stay until you delete them. Read
[Converting the storage](https://github.com/jchristn/PepperX/blob/main/docs/OPERATIONS.md#converting-the-storage-of-040-or-earlier) before you start.

## Upgrading to 0.4.0

Copy the PostgreSQL and extent volumes (there is no downgrade), stop every Durable controller, then start every controller on `v0.4.0`. The first
one applies the schema migrations that the database lacks: 11 to 13 (Lua scripts and function libraries), and 14 to 17 if it has not been
opened by the `v0.3.0` images of 2026-12-18. You can upgrade from 0.2.0 directly; migrations 8 to 10 then run as well, and the notes on
0.3.0 below apply too. Do not start an older image on the database afterwards. Memory mode needs no migration. Let applications use scripts only when every controller runs `v0.4.0`. See
[Upgrading to 0.4.0](https://github.com/jchristn/PepperX/blob/main/docs/OPERATIONS.md#upgrading-to-040).

## Upgrading to 0.3.0, or from its first images

Stop every Durable controller, then start every controller on `v0.3.0`; do not run different images against the same
database. The first controller to start applies schema migrations 8 (object versioning), 9 (object
attributes: user metadata, content headers, checksums, part layout), 10 (container counters), and 14 to 17 (the change log of search, and values whose last change missed their file; 11 to 13 belong to 0.4.0). From 0.1.x the same steps apply, and the first
controller runs migration 7 as well. Copy the PostgreSQL and extent volumes first: there is no downgrade. See
[Upgrading a Durable stack](https://github.com/jchristn/PepperX/blob/main/docker/README.md#upgrading-a-durable-stack-to-030).

If you pulled `v0.3.0` before the publication of 2026-12-18, pull it again and stop every Durable controller before you start one on the new
images. They fix rebuilds from files, large flushes, and search, and run migrations 14 to 17. Do not start an older image on the
database afterwards.

If you pulled it before the publication of 2026-12-17, pull it again: it fixes security faults in PepperX.Warden, and controllers that
could stop answering. If your images are from 2026-12-16 or before, restart every Durable controller together, because they may lack
migration 10 and the fix for Durable controllers that crashed under their first load. Behind Warden, upgrade Warden before its controllers or together
with them, and set `PEPPERX_S3_BEHIND_WARDEN=true` on every controller. If you pulled it before 2026-12-13, restart every
Durable controller together. The new image runs migration 9; a controller left on the old image that changes an object's tags or metadata
drops the object's new fields. A few S3 answers changed on purpose (`DeleteObject` of a missing key is `204`, headers
PepperX cannot honor are refused, uploads get a CRC64NVME checksum by default, ACLs other than the owner's are
`400`); the [CHANGELOG](https://github.com/jchristn/PepperX/blob/main/CHANGELOG.md#030---2026-12-13) lists them.
Memory mode needs no migration.

---

## Single node, or beside another stack

One Durable controller is a fully supported deployment: it has no redundancy, but nothing else changes, and
growing to several controllers
and storage nodes later needs no copying. The repository's
[`docker/compose.yaml`](https://github.com/jchristn/PepperX/blob/main/docker/compose.yaml) reads its
published ports, image version, and OTLP endpoint from
[`docker/.env`](https://github.com/jchristn/PepperX/blob/main/docker/.env), takes the controller
count from `PEPPERX_NODES` (3 by default), and puts the bundled observability stack behind the `telemetry`
profile. Use
[`docker/compose.single.yaml`](https://github.com/jchristn/PepperX/blob/main/docker/compose.single.yaml) for a single node, and set `COMPOSE_PROFILES=` with `PEPPERX_OTLP_ENDPOINT` pointing at
a collector you already run (for example `http://host.docker.internal:4317`) to leave the bundled stack out. See
[Running beside another stack](https://github.com/jchristn/PepperX/blob/main/docker/README.md#running-beside-another-stack).
[`docker/compose.memory.yaml`](https://github.com/jchristn/PepperX/blob/main/docker/compose.memory.yaml)
runs a Memory controller on different ports, so both modes can run on one host.

---

## Scaling out

Durable controllers are stateless and coordinate through PostgreSQL. To add one, start another container with the same database, storage nodes, and
cluster key: no leader election. More than one controller needs separate
[storage nodes](https://hub.docker.com/r/jchristn77/pepperx-storage), because a controller that keeps the data itself must be the only one. Put a load balancer in front and they are interchangeable. Data-type
commands are atomic across controllers, and transactions, pub/sub, keyspace notifications, and blocking
commands work cluster-wide.

Deletes coordinate cluster-wide: an extent is tombstoned, in-flight read leases on every controller drain,
and only then is the payload destroyed, so a read that has begun always completes.

Memory mode does not scale out.

---

## Health

```
GET /v1.0/api/health
```

The image declares a `HEALTHCHECK` against this endpoint. The reply includes the controller's `Mode`
(`Durable` or `Memory`). It reports process liveness only and does not probe PostgreSQL or storage,
so use `GET /v1.0/admin/stats` when you need to know whether the controller's dependencies are reachable.

---

## Security

There is no authentication anywhere in PepperX. Every endpoint is reachable by anyone who can reach
the port, including container deletion, `FLUSHALL`, and restores.

The S3 static credentials are not a security control by default: they exist because most S3 clients
refuse to send an unsigned request, and with `S3.AllowAnonymous` true (the default) no signature is checked. Set it
to `false` and the controller verifies every request against that one credential pair: header signatures, presigned
URLs, browser POST policies, and the chunk and trailer signatures of streamed uploads. That is still one shared key,
not per-user access control.

Bind these ports to a private network and put an authenticated service in front: your own, or
[PepperX.Warden](#pepperxwarden).

---

## PepperX.Warden

`jchristn77/pepperx-warden` is the piece the security note above asks for. It takes over every port a PepperX
deployment exposes (REST, S3, WebSockets, MCP over HTTP and TCP, and RESP), authenticates every request, pins it to
one tenant, checks it against that tenant's roles, and rewrites container names so tenants never see each other's
data. The controllers behind it are the ordinary `pepperx-server` image in Durable mode, with no ports published.

> **Available from v0.3.0.** Run Warden and its controllers on the same version. The controllers need v0.3.0 or
> later: earlier ones lack the changes Warden needs.

Run it with the repository's `docker/compose.warden.yaml`, which wires an edge Switchboard, two Warden replicas,
two controllers, and PostgreSQL together. The image itself is small to describe:

| | |
|---|---|
| Ports | `9000` management API, `8000` REST, `8001` S3, `8002` WebSockets, `8003` MCP over HTTP, `8004` MCP over TCP, `6379` RESP; from v0.7.0, when turned on, `2049` NFS (with `20048`, `32803`, and `111` for NFSv3) and `445` SMB |
| Settings | `/app/warden.json`; written with defaults and fresh keys on first start when missing |
| Data and logs | `/app/data` (SQLite, and the bootstrap password file when Warden generates one) and `/app/logs` |
| User | Non-root (`warden`) |
| Health | `HEALTHCHECK` on `GET /v1.0/api/health` (port 9000); use `GET /v1.0/api/ready` in a load balancer |

The settings that matter most can come from the environment:

| Variable | Setting |
|---|---|
| `PEPPERX_WARDEN_AUTH_TOKEN_KEY`, `PEPPERX_WARDEN_AUTH_SECRET_KEY` | Token and credential-secret encryption keys, base64 of 32 bytes. Every replica needs the same two |
| `PEPPERX_WARDEN_ADMIN_API_KEY` | One administrator API key (`x-api-key`, management port only) |
| `PEPPERX_WARDEN_DB_TYPE`, `_DB_SERVER`, `_DB_PORT`, `_DB_DATABASE`, `_DB_USERNAME`, `_DB_PASSWORD` | Warden's own database: SQLite, MySQL, PostgreSQL, or SQL Server. Use a server database for more than one replica |
| `PEPPERX_WARDEN_NODE_HOSTNAME` | The controllers, by a host name that resolves to every controller (`node` by default) |
| `PEPPERX_WARDEN_S3_BASE_DOMAINS` | Base domains shared by every tenant for virtual-hosted S3 requests, comma-separated (a tenant's own `s3BaseDomain` is set on the tenant) |
| `PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED` | `false` refuses browser POST uploads (default `true`) |
| `PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES` | `false` checks only the seed signature of a streamed upload instead of every chunk and trailer (default `true`) |
| `PEPPERX_WARDEN_SCRIPTING_ENABLED` | `true` allows Lua scripts and functions over RESP, REST, and WebSockets (default `false`). REST and WebSockets also need `AllowOnCommandInterface` on the controller |
| `PEPPERX_WARDEN_SCRIPTING_MAX_CONCURRENT_PER_TENANT`, `_MAX_DURATION_MS`, `_AUDIT_FUNCTION_SOURCE`, `_ALLOW_LOG` | Limits and auditing for scripts (defaults `4`, `5000`, `false`, `false`) |
| `PEPPERX_WARDEN_OTLP_ENDPOINT` | OTLP collector for metrics and traces |
| `PEPPERX_WARDEN_BOOTSTRAP_EMAIL`, `PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` | The first administrator, created on first start (default `admin@pepperx` / `password`) |
| `PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA` | `false` to skip the example container (`example`, holding `hello.txt`) that the first start puts in the default tenant, `default` (default `true`) |

The default administrator is `admin@pepperx` with password `password`, public development defaults that must be
changed in production; Warden logs a warning when it creates the administrator with them. With
`PEPPERX_WARDEN_BOOTSTRAP_PASSWORD` set to an empty value, Warden instead generates a password on first start and
writes it to `/app/data/bootstrap-admin.txt`; the log says where and never prints it. Passwords and secret keys are refused over plain HTTP unless
`security.allowSecretsWithoutTls` is set, so put TLS in front or keep the network private.

`jchristn77/pepperx-warden-dashboard` serves the Warden dashboard. It reads `WARDEN_MANAGEMENT_URL` and
`WARDEN_DATA_URL` at start (the addresses the browser should use for the management API and the REST data port),
and `WARDEN_S3_URL` (Warden's S3 port as clients reach it, default `http://127.0.0.1:8001`, for the Connect page's
snippets), `WARDEN_NFS_PUBLIC_PORT` and `WARDEN_SMB_PUBLIC_PORT` (the ports clients reach NFS and SMB on; empty shows Warden's own), and answers `/health` for probes.

Neither image is published as native AOT; both are multi-architecture like the others.

---

## Documentation

- [README](https://github.com/jchristn/PepperX#readme)
- [Data types](https://github.com/jchristn/PepperX/blob/main/docs/DATA_TYPES.md) ·
  [Search](https://github.com/jchristn/PepperX/blob/main/docs/SEARCH.md) ·
  [Memory mode](https://github.com/jchristn/PepperX/blob/main/docs/MEMORY_MODE.md) ·
  [Backups](https://github.com/jchristn/PepperX/blob/main/docs/BACKUPS.md) ·
  [Snapshots](https://github.com/jchristn/PepperX/blob/main/docs/SNAPSHOTS.md) ·
  [Telemetry](https://github.com/jchristn/PepperX/blob/main/docs/TELEMETRY.md)
- [REST API](https://github.com/jchristn/PepperX/blob/main/docs/REST_API.md) ·
  [S3](https://github.com/jchristn/PepperX/blob/main/docs/S3_API.md) ·
  [RESP](https://github.com/jchristn/PepperX/blob/main/docs/RESP_API.md) ·
  [WebSockets](https://github.com/jchristn/PepperX/blob/main/docs/WEBSOCKETS_API.md) ·
  [MCP](https://github.com/jchristn/PepperX/blob/main/docs/MCP_API.md)
- [Docker](https://github.com/jchristn/PepperX/blob/main/docker/README.md)
- [PepperX.Warden](https://github.com/jchristn/PepperX/blob/main/docs/WARDEN.md) ·
  [Warden management API](https://github.com/jchristn/PepperX/blob/main/docs/WARDEN_REST_API.md)
- [SDKs](https://github.com/jchristn/PepperX/blob/main/sdk/README.md) for C#, Python, and JavaScript
- [Changelog](https://github.com/jchristn/PepperX/blob/main/CHANGELOG.md)
