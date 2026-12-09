# Warden stack configuration

Files read by `docker/compose.warden.yaml`. The stack itself, its services, ports, and credentials are
described in [docker/README.md](../README.md#pepperxwarden).

| Path | Contents |
|---|---|
| `warden.json` | Warden settings, shared by every replica (mounted at `/app/warden.json`) |
| `node.json` | PepperX settings, shared by every node: `config/node.json` plus trust for Warden on the compose network |
| `edge/sb.json` | The edge Switchboard: listeners, origins (the `warden` service), endpoints, TCP endpoints with PROXY v2 |
| `postgres-init/10-warden.sql` | Creates the `warden` and `edge` roles and databases on a fresh PostgreSQL volume |
| `grafana/dashboards.yaml` | Grafana dashboard providers for this stack: `PepperX.Warden`, `PepperX`, and the `Switchboard` folders |
| `server/Dockerfile` | The `pepperx-warden` image |

Pending (WARDEN_PLAN.md): `seed/` and `docker/factory/seed_warden.py` (W17.6, needs the management API, W15),
`dashboard/Dockerfile` (W16), and `rolling-restart.sh` (W14.6, needs Warden's drain API, W15).

## warden.json

Defaults are documented in `src/PepperX.Warden.Server/Settings/`. What this file changes from them:

- Every listener binds `0.0.0.0` (the default is `127.0.0.1`, which a container cannot be reached on).
- The HTTP data-plane listeners trust `X-Forwarded-For` from the compose network (the edge). The RESP and MCP
  over TCP listeners require a PROXY v2 header from the compose network; the edge sends one.
- `database` is the stack's PostgreSQL, database `warden`, role `warden` / `warden`.
- `security.allowSecretsWithoutTls` is `true`: passwords and credential secrets cross the edge and the compose
  network without TLS. Put TLS on the edge before the stack is reachable by anyone else.
- `logging.fileLogging` is `false`: logs go to the console, so `docker logs` shows them.
- `telemetry` exports metrics and traces. The endpoint comes from `WARDEN_OTLP_ENDPOINT`.

The keys are not in the file. Compose sets them from `docker/.env` through Warden's environment overrides:

| Variable in `.env` | Warden variable | Setting |
|---|---|---|
| `WARDEN_TOKEN_KEY` | `PEPPERX_WARDEN_AUTH_TOKEN_KEY` | `Auth.TokenEncryptionKey` |
| `WARDEN_SECRET_KEY` | `PEPPERX_WARDEN_AUTH_SECRET_KEY` | `Auth.SecretEncryptionKey` |
| `WARDEN_ADMIN_API_KEY` | `PEPPERX_WARDEN_ADMIN_API_KEY` | `Auth.AdminApiKeys` (one key) |
| `WARDEN_OTLP_ENDPOINT` | `PEPPERX_WARDEN_OTLP_ENDPOINT` | `Telemetry.OtlpEndpoint` |

Other overrides Warden reads: `PEPPERX_WARDEN_DB_TYPE`, `_DB_SERVER`, `_DB_PORT`, `_DB_DATABASE`, `_DB_USERNAME`,
`_DB_PASSWORD`, `PEPPERX_WARDEN_NODE_HOSTNAME`, and `PEPPERX_WARDEN_SETTINGS_FILE`.

## edge/sb.json

Built from `switchboard/sb.json` with these differences:

- Origins point at the `warden` service (`ExpandAddresses`, one instance per replica). `warden-rest` checks
  `/v1.0/api/ready` every 2 seconds; every other Warden origin follows it (`HealthFrom`), so a replica that is
  not ready, or is draining, gets no traffic on any surface.
- A `warden-management` listener on 9000 passes Warden's management API through; the edge's own management API
  moves to 9001.
- The RESP and MCP over TCP endpoints send PROXY v2 (`"ProxyProtocol": "V2"`), so Warden sees each client's own
  address.
- Its database is `edge` (role `edge` / `edge`). `Telemetry.ServiceName` stays `switchboard`, so the provisioned
  Switchboard dashboards show the edge.

The edge admin token is `sbadmin` and its secret encryption key is the all-zero demo value, as in
`switchboard/sb.json`. Change both (`Management.AdminToken`, `Management.SecretEncryptionKey`).
