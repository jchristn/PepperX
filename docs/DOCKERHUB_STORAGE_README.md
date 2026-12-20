<div align="center">
  <img src="https://raw.githubusercontent.com/jchristn/PepperX/main/assets/logo.png" alt="PepperX" width="140" height="140">
</div>

# PepperX storage node

> **Alpha.** Interfaces and on-disk formats may change between releases. Pin a version, and use the same one for this image and for
> `jchristn77/pepperx-server`.

PepperX is a key-value store with native Redis data types and searchable metadata, reachable over REST, S3, Redis RESP, WebSockets, and
MCP. The image `jchristn77/pepperx-storage` is the part that keeps the bytes. A storage node writes copies, or erasure-coded pieces, of objects to
its own disks and gives them back to the PepperX servers, which are called controllers.

You need it when one PepperX server is not enough: to survive the loss of a disk or a machine, to run several controllers, or to store more
than one machine holds. For a single node, or for Memory mode, the [server image](https://hub.docker.com/r/jchristn77/pepperx-server) is all you need.

- Source and full documentation: https://github.com/jchristn/PepperX
- [How storage works](https://github.com/jchristn/PepperX/blob/main/docs/STORAGE.md): protection policies, failures, operations, sizing
- License: MIT

---

## What it does

```
   clients ──> controllers (pepperx-server) ──> PostgreSQL: metadata, where each piece is
                    │
                    │  HTTP 8010, signed with the cluster key
                    ▼
   storage node      storage node      storage node      (this image)
   own disks         own disks         own disks
```

- **Copies and erasure coding.** Three copies on three storage nodes by default. Policies such as 4+2 erasure coding can be set for each container.
- **No shared volume.** Every storage node has disks of its own. Storage nodes do not talk to each other or to PostgreSQL.
- **Durable before the answer.** A write is flushed to disk before the storage node confirms it.
- **Data that is checked.** Each chunk has a checksum that is verified on every read, and all files are checked once a week. Controllers repair
  what is damaged from the other copies.
- **Files that describe themselves.** The metadata database can be rebuilt from the storage nodes alone.

Clients never connect to a storage node. Its API is internal, and everything that you ask about storage goes through a controller.

---

## Getting started

One controller, three storage nodes, and PostgreSQL on one machine, to try it out:

```yaml
# compose.yaml
name: pepperx-try

x-storage: &storage
  image: jchristn77/pepperx-storage:${PEPPERX_VERSION:?set the version to run}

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

  storage-1:
    <<: *storage
    environment:
      PEPPERX_STORAGE_NODE_CLUSTER_KEY: ${CLUSTER_KEY:?set it to the output of openssl rand -hex 32}
      PEPPERX_STORAGE_NODE_HOST: storage-1
    volumes:
      - storage-1:/data/volume1

  storage-2:
    <<: *storage
    environment:
      PEPPERX_STORAGE_NODE_CLUSTER_KEY: ${CLUSTER_KEY}
      PEPPERX_STORAGE_NODE_HOST: storage-2
    volumes:
      - storage-2:/data/volume1

  storage-3:
    <<: *storage
    environment:
      PEPPERX_STORAGE_NODE_CLUSTER_KEY: ${CLUSTER_KEY}
      PEPPERX_STORAGE_NODE_HOST: storage-3
    volumes:
      - storage-3:/data/volume1

  controller:
    image: jchristn77/pepperx-server:${PEPPERX_VERSION}
    depends_on:
      postgres: { condition: service_healthy }
    environment:
      PEPPERX_DB_HOSTNAME: postgres
      PEPPERX_STORAGE_SEEDS: storage-1,storage-2,storage-3
      PEPPERX_STORAGE_CLUSTER_KEY: ${CLUSTER_KEY}
    ports:
      - "127.0.0.1:8000:8000"   # REST
      - "127.0.0.1:8001:8001"   # S3
      - "127.0.0.1:6379:6379"   # Redis RESP

volumes:
  postgres-data:
  storage-1:
  storage-2:
  storage-3:
```

```bash
echo "CLUSTER_KEY=$(openssl rand -hex 32)" >> .env
echo "PEPPERX_VERSION=<the release you want>" >> .env
docker compose up -d

curl -X PUT http://127.0.0.1:8000/v1.0/containers -H 'Content-Type: application/json' -d '{"Name":"orders"}'
curl -X PUT 'http://127.0.0.1:8000/v1.0/containers/orders/object?key=order-1001.json' -d '{"total":42.50}'
curl http://127.0.0.1:8000/v1.0/admin/storage/health
```

Then stop one, and read the object again:

```bash
docker compose stop storage-2
curl 'http://127.0.0.1:8000/v1.0/containers/orders/object?key=order-1001.json'
```

Here `PEPPERX_STORAGE_NODE_HOST` pretends that each container is a machine. In earnest, put each storage node on a machine of its own and set the
variable to the name of that machine. Two storage nodes with the same value never get two copies of one object.

The repository's [`docker/`](https://github.com/jchristn/PepperX/tree/main/docker) directory has a complete stack with a load balancer, several controllers, six storage
nodes, dashboards, and telemetry.

---

## Configuration

| Variable | Default | Meaning |
|---|---|---|
| `PEPPERX_STORAGE_NODE_CLUSTER_KEY` | none, required | The key that controllers sign with. 32 to 512 printable ASCII characters, the same on every controller and storage node |
| `PEPPERX_STORAGE_NODE_PREVIOUS_CLUSTER_KEY` | none | Also accepted, while you change the key |
| `PEPPERX_STORAGE_NODE_VOLUMES` | `/data/volume1` | Directories for data, separated by commas. One for each disk |
| `PEPPERX_STORAGE_NODE_HOST` | the container's name | The physical machine. Copies of an object go to different ones |
| `PEPPERX_STORAGE_NODE_ZONE`, `PEPPERX_STORAGE_NODE_RACK` | `default` | Where the machine is |
| `PEPPERX_STORAGE_NODE_PORT` | `8010` | The port to listen on |
| `PEPPERX_STORAGE_NODE_SSL`, `PEPPERX_STORAGE_NODE_PFX_CERTIFICATE_FILE`, `PEPPERX_STORAGE_NODE_PFX_CERTIFICATE_PASSWORD` | off | TLS between controllers and this storage node |
| `PEPPERX_STORAGE_NODE_RESERVED_BYTES` | 1 GiB | Space that stays free on each volume |
| `PEPPERX_STORAGE_NODE_TELEMETRY_ENABLED`, `PEPPERX_STORAGE_NODE_TELEMETRY_OTLP_ENDPOINT` | off | OpenTelemetry export |
| `PEPPERX_STORAGE_NODE_SETTINGS_FILE` | `pepperx-storage.json` in `/app` | A settings file instead of variables |

The [full list](https://github.com/jchristn/PepperX/blob/main/docs/STORAGE.md#settings) has the remaining ones, with their ranges.

| | |
|---|---|
| Port | `8010`, for controllers only |
| Data | `/data/volume1`. **Mount a volume.** Without one, the data goes with the container |
| User | Not root (`pepperx`). A directory that you mount from the host must be writable for it |
| Health | `HEALTHCHECK` on `GET /v1.0/api/health`. It uses plain HTTP, so replace it when you turn on TLS |
| Exit code 2 | The settings or volumes cannot be used. The log says why |

A volume belongs to one storage node. Its identity is in the file `volume.json` on the volume, so a container can be replaced, or moved to another machine,
together with its volumes. Never start two containers on one volume, and never start one on a copy of another's.

---

## Looking after it

**Restart or upgrade** one storage node at a time, and wait until `GET /v1.0/admin/storage/health` on a controller says `Healthy`. Clients notice nothing.

**Take one out of use** with `POST /v1.0/admin/storage/nodes/{storageNodeId}/drain` on a controller. Remove the container when its data has been moved and you have retired it.
The steps are in [Operations](https://github.com/jchristn/PepperX/blob/main/docs/STORAGE.md#operations).

**If one is lost**, its data is rebuilt on the others after ten minutes, when there are enough of them.

---

## Security

Every request, except the health check, has to be signed with the cluster key. Whoever has the key can read and delete all data, so treat it like a root password, and let
only controllers reach port 8010. Requests and data are not encrypted unless you turn on TLS, and files are stored as they are: encrypt the disks if you need that. The
[threat model](https://github.com/jchristn/PepperX/blob/main/docs/STORAGE.md#threat-model) has the details.
