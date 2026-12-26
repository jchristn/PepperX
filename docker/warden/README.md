# Warden stack configuration

Files read by `docker/compose.warden.yaml`. The stack itself, its services, ports, and credentials are
described in [docker/README.md](../README.md#pepperxwarden), which also covers starting and stopping it, its
variables, profiles, factory reset, updates, backups, and troubleshooting.

| Path | Contents |
|---|---|
| `warden.json` | Warden settings, shared by every replica (mounted at `/app/warden.json`) |
| `node.json` | PepperX settings, shared by every controller: `config/node.json` with this stack's three storage nodes in `Storage.Distributed.Seeds`, plus trust for Warden on the compose network |
| `edge/sb.json` | The edge Switchboard: listeners, origins (the `warden` service), endpoints, TCP endpoints with PROXY v2 |
| `postgres-init/10-warden.sql` | Creates the `warden` and `edge` roles and databases on a fresh PostgreSQL volume |
| `grafana/dashboards.yaml` | Grafana dashboard providers for this stack: `PepperX.Warden`, `PepperX`, and the `Switchboard` folders |
| `bench/sb.json` | The vanilla Switchboard of the `bench` profile, for `bench/warden.sh` |
| `server/Dockerfile` | The `pepperx-warden` image |
| `dashboard/Dockerfile`, `dashboard/entrypoint.sh`, `dashboard/nginx.conf` | The `pepperx-warden-dashboard` image: nginx with `/health`, and `config.json` written at start from `WARDEN_MANAGEMENT_URL` and `WARDEN_DATA_URL` |
| `rolling-restart.sh` | Restarts every controller, then every Warden replica, one at a time with drains (see below) |

`seed/credentials.local.json` is written by `docker/factory/seed_warden.py` (run by `factory/reset.sh --warden`):
the seeded users' passwords and every seeded credential's access and secret key. It is git-ignored and readable
only by its owner.

## Updating

`docker/update.sh --warden` (`update.bat --warden` on Windows) is for registry images: it pulls them, then runs
`down` and `up -d`, keeping the volumes. A locally built stack (`WARDEN_VERSION=local`, see
[Warden images](../README.md#warden-images)) has nothing to pull: the pull fails with "pull access denied", and the script
stops before touching the stack and prints which images are local. Update a local build with the `docker build`
commands in [Warden images](../README.md#warden-images), then `docker compose -f compose.warden.yaml up -d` with the same image
variables.

## rolling-restart.sh

Restarts the stack's containers one at a time without failing requests that are not in flight:

```bash
./warden/rolling-restart.sh --dry-run        # show the drains, restarts, and undrains it would do
./warden/rolling-restart.sh                  # every node, then every Warden replica
./warden/rolling-restart.sh --nodes-only     # or --wardens-only
```

- The storage nodes are not restarted. Restart them one at a time, waiting for `Healthy` in between
  ([Storage nodes](../README.md#storage-nodes)).
- Each controller is drained through Warden's management API (`POST /v1.0/proxy/nodes/{address}/drain` with
  `WARDEN_ADMIN_API_KEY`). Every replica applies the drain within about 10 seconds; the script reads each replica's
  own view with `docker exec <replica> curl` until every one shows the controller draining with nothing in flight, restarts
  the container, waits for its healthcheck and for every replica to see it healthy again, and undrains it.
- Each Warden replica is drained on the edge (`POST /_sb/v1.0/origins/warden-rest@<address>/drain` with the edge
  admin token), restarted once the edge has nothing in flight to it, and undrained after an edge health check made
  after the restart passes. `warden-files@<address>` is drained and undrained with it, for NFS and SMB.
- It refuses to drain the last controller or replica in rotation unless `--force` is given. TCP sessions and WebSockets
  are closed at Warden's drain deadline (`Shutdown.DrainTimeoutMs`) or by the restart and reconnect elsewhere;
  `WAIT_TCP=1` waits for them too. The header of the script lists every environment variable.

It needs `docker`, `curl`, and `jq`. There is no `.bat` version; on Windows run it from Git Bash or WSL.

## warden.json

Defaults are documented in `src/PepperX.Warden.Server/Settings/`. What this file changes from them:

- Every listener binds `0.0.0.0` (the default is `127.0.0.1`, which a container cannot be reached on).
- The HTTP data-plane listeners trust `X-Forwarded-For` from the compose network (the edge). The RESP and MCP
  over TCP listeners require a PROXY v2 header from the compose network, and so do NFS and SMB (`dataPlane.nfs.proxyProtocol`, `dataPlane.smb.proxyProtocol`); the edge
  sends one.
- `database` is the stack's PostgreSQL, database `warden`, role `warden` / `warden`. `maxPoolSize` is 50 (the
  default is 100), so each replica opens at most 50 connections. The controllers (`node.json`, `Database.MaxPoolSize`
  100 each), the replicas, and the edge share one PostgreSQL, whose `max_connections` is raised to 600 in
  `compose.warden.yaml`; the comment there shows the sizing. Raise it when scaling past three controllers and three
  replicas.
- `security.allowSecretsWithoutTls` is `true`: passwords and credential secrets cross the edge and the compose
  network without TLS. Put TLS on the edge before the stack is reachable by anyone else.
- Every listener has `"ssl": false`. To terminate TLS on Warden itself instead of in front of the edge, set
  `ssl` to `true` on a listener and give it `pfxCertificateFile` (and `pfxCertificatePassword`), or
  `pemCertificateFile` and `pemPrivateKeyFile`, mounted into the container; a listener with `ssl` and no usable
  certificate stops startup. See [Listener TLS](../../docs/WARDEN.md#listener-tls).
- `requestHistory.retentionDays` is `60` (the default is 30), so the dashboard's "Last 60 days" has data, and
  `requestHistory.captureHealthChecks` is `false`: the edge's readiness probes and other `/v1.0/api/health` and
  `/v1.0/api/ready` requests are not recorded, on the management port or the REST data port.
  `audit.retentionDays` is 365.
- `logging.fileLogging` is `false`: logs go to the console, so `docker logs` shows them.
- `telemetry` exports metrics and traces. The endpoint comes from `WARDEN_OTLP_ENDPOINT`.
- There is no `bootstrap` section, so Warden's defaults apply: administrator `admin@pepperx` with password
  `password`, system tenant `default`, and the example container. Add the section before the first start to change
  them ([docs/WARDEN.md](../../docs/WARDEN.md#first-run)).

The file is mounted read-write: settings saved through the management API (`PUT /v1.0/settings`, or the dashboard's
Settings page) are written back to it, and some need a restart of every replica.

The keys are not in the file. Compose sets them from `docker/.env` through Warden's environment overrides:

| Variable in `.env` | Warden variable | Setting |
|---|---|---|
| `WARDEN_TOKEN_KEY` | `PEPPERX_WARDEN_AUTH_TOKEN_KEY` | `Auth.TokenEncryptionKey` |
| `WARDEN_SECRET_KEY` | `PEPPERX_WARDEN_AUTH_SECRET_KEY` | `Auth.SecretEncryptionKey` |
| `WARDEN_ADMIN_API_KEY` | `PEPPERX_WARDEN_ADMIN_API_KEY` | `Auth.AdminApiKeys` (one key) |
| `WARDEN_OTLP_ENDPOINT` | `PEPPERX_WARDEN_OTLP_ENDPOINT` | `Telemetry.OtlpEndpoint` |
| `WARDEN_NFS_ENABLED`, `WARDEN_SMB_ENABLED` | `PEPPERX_WARDEN_NFS_ENABLED`, `PEPPERX_WARDEN_SMB_ENABLED` | `DataPlane.Nfs.Enabled`, `DataPlane.Smb.Enabled` |
| `WARDEN_NFS_TLS_CERTIFICATE`, `WARDEN_NFS_TLS_KEY` | `PEPPERX_WARDEN_NFS_TLS_CERTIFICATE`, `PEPPERX_WARDEN_NFS_TLS_KEY` | The NFS server certificate and key. Put the files in `warden/certs` (git-ignored) and uncomment its volume |
| `WARDEN_FILES_HOSTNAMES` | `PEPPERX_WARDEN_NFS_SERVER_HOSTNAMES`, `PEPPERX_WARDEN_SMB_SERVER_HOSTNAMES` | The names clients connect to |

### Signing in

The dashboard (http://127.0.0.1:3000) has no API-key sign-in. Sign in with an email and password:

| Who | Email | Password | How to change it |
|---|---|---|---|
| System administrator | `admin@pepperx` | `password` | In the dashboard or the management API |
| Seeded users (`factory/reset.sh --warden`) | See [docker/README.md](../README.md#warden-credentials) | | |

**These are public development defaults. Change them in production**, before the stack is reachable by anyone
else.

The system administrator is Warden's built-in bootstrap default (`Bootstrap.AdministratorEmail` and
`Bootstrap.AdministratorPassword`); the stack does not override it. It is created once, in the shared `warden`
database, by whichever replica starts first, so the sign-in works whichever replica answers and after a replica is
recreated. Once it exists, only the dashboard or the management API changes its password. The system tenant's ID
is `default`.

On the first start the default tenant also gets an example container, `example`, holding `hello.txt`, which says
how to fetch it. One replica seeds it, once the controllers are healthy, and it is never created again once deleted. To
start without it, set `"exampleData": false` in the `bootstrap` section of `warden.json`, or
`PEPPERX_WARDEN_BOOTSTRAP_EXAMPLE_DATA=false` in the Warden service's environment, before the first start. See
[Example data](../../docs/WARDEN.md#example-data).

```bash
TOKEN=$(curl -s -X POST http://127.0.0.1:8000/v1.0/token -H "x-email: admin@pepperx" -H "x-password: password" | jq -r .token)
curl -H "Authorization: Bearer $TOKEN" -H "x-tenant-guid: default" "http://127.0.0.1:8000/v1.0/containers/example/object?key=hello.txt"
```

Other overrides Warden reads: `PEPPERX_WARDEN_DB_TYPE`, `_DB_SERVER`, `_DB_PORT`, `_DB_DATABASE`, `_DB_USERNAME`,
`_DB_PASSWORD`, `PEPPERX_WARDEN_NODE_HOSTNAME`, `PEPPERX_WARDEN_SCRIPTING_ENABLED`, and `PEPPERX_WARDEN_SETTINGS_FILE`.

## edge/sb.json

Built from `switchboard/sb.json` with these differences:

- Origins point at the `warden` service (`ExpandAddresses`, one instance per replica). `warden-rest` checks
  `/v1.0/api/ready` every 2 seconds; the other object protocols and the management API follow it (`HealthFrom`), so a
  replica that is not ready gets no traffic. NFS and SMB follow `warden-files`, which makes the same check and has `MaxFailures` 0, so that
  refused connections to a protocol that is off do not take a replica out of REST ([docs/HIGH_AVAILABILITY.md](../../docs/HIGH_AVAILABILITY.md#nfs-and-smb)).
- The endpoints in front of Warden (REST, S3, WebSockets, MCP over HTTP, and management) set
  `PreserveHost`, so Warden sees the `Host` the client sent. S3 and REST signatures sign `Host`; without
  it every signed request through the edge fails with a signature mismatch.
- The S3 endpoint copies the client's `Content-Type` into `X-Forwarded-Content-Type` (a request `HeaderRules`
  entry). Switchboard before 7.2.2 forwards a request without a body without its `Content-Type`, so a
  `CreateMultipartUpload`, an empty `PutObject`, or a `CopyObject` that replaces metadata, signed with
  `content-type`, failed authentication; Warden now checks such a request against the forwarded value. The controller
  still stores those objects as `application/octet-stream` until the edge runs Switchboard 7.2.2 or later
  ([S3_API.md](../../docs/S3_API.md#through-warden)).
- The same endpoints set `Timeouts.ConnectTimeoutMs` to 2000: a replica that dies without closing its
  connections costs a request 2 seconds and a retry on another replica, not a hang until the client gives up.
- The RESP and MCP over TCP origins set `MaxParallelRequests` to 10000. For a TCP origin it caps open
  connections per replica, and Switchboard's default of 10 refused the 21st RESP client of a two-replica stack.
- A `warden-management` listener on 9000 passes Warden's management API through; the edge's own management API
  moves to 9001.
- The RESP and MCP over TCP endpoints, like the NFS, MOUNT, lock, and SMB ones, send PROXY v2 (`"ProxyProtocol": "V2"`), so Warden sees each client's own
  address.
- Its database is `edge` (role `edge` / `edge`). `Telemetry.ServiceName` stays `switchboard`, so the provisioned
  Switchboard dashboards show the edge.

The edge admin token is `sbadmin` and its secret encryption key is the all-zero demo value, as in
`switchboard/sb.json`. Change both (`Management.AdminToken`, `Management.SecretEncryptionKey`).
