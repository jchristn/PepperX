# HA_PLAN.md: PepperX behind Switchboard

Status: **done** (2026-12-08). Archived. The deployment this plan led to is `docker/compose.yaml`
(PepperX nodes behind Switchboard v7.0.0), documented in
[`docs/HIGH_AVAILABILITY.md`](../docs/HIGH_AVAILABILITY.md) and [`docs/OPERATIONS.md`](../docs/OPERATIONS.md).

How it ended:

- Switchboard v7 shipped what H-07 waited for (E1 listeners per port, E2 TCP proxy, E3 learned MCP
  affinity, E4 DNS expansion, E5 PROXY v2 for TCP, E6 drain, E10 labels, E12, E13). Option A (one port,
  path rules) was never built; the stack uses one Switchboard listener per PepperX port.
- H-08's PepperX work is done: PROXY protocol v2 on RESP and MCP over TCP (`Resp.ProxyProtocol`,
  `Mcp.ProxyProtocol`, through RedisRespServer 0.3.0 and Voltaic 2.5.0); the S3 single `PutObject` limit
  is `Storage.MaxObjectBytes` instead of S3Server's 128 MiB default; and the "busy MCP over TCP connection
  closed after about 40 seconds" was the test client not answering the server's keepalive pings, which
  MCP requires. The client was fixed and the behavior documented (`docs/MCP_API.md`, "Keepalive pings").
- The stack, `sb.json`, the smoke tests, and the rolling-restart script were adapted from Switchboard's
  `Docker/pepperx-ha/` into `docker/`. Only Switchboard publishes ports; the PepperX dashboard, the
  Switchboard dashboard, and Grafana are served through it.
- Validated with failover, scaling, and rolling restarts under load: see
  `docs/HIGH_AVAILABILITY.md`, "Validation".

The rest of this document is the evaluation as written, for its findings and decisions.

---

## 1. Current state

`docker/compose.yaml` has **no load balancer**. With the `cluster` profile it runs two stateless nodes,
`node1` and `node2`. They share PostgreSQL and the `extent-data` volume, and each publishes its own ports to
the host:

| Surface | Protocol | node1 | node2 |
|---|---|---|---|
| REST | HTTP | 8000 | 8010 |
| S3 | HTTP | 8001 | 8011 |
| WebSockets | HTTP upgrade | 8002 | 8012 |
| MCP (Streamable HTTP) | HTTP + SSE | 8003 | 8013 |
| MCP (TCP JSON-RPC) | raw TCP | 8004 | 8014 |
| RESP | raw TCP | 6379 | 6380 |

Clients pick a node by picking a port. The dashboard connects straight to node1 (`http://127.0.0.1:8000`).
The `nginx` in the dashboard image only serves the SPA. `compose.memory.yaml` is single node by design:
Memory nodes share nothing, so they must never sit behind a load balancer. `docker/README.md` ("Why two
nodes") assumes there is a load balancer in front of the nodes but does not provide one.

## 2. Goal

Add an HA variant, `docker/compose.switchboard.yaml`. In it:

- Switchboard fronts the PepperX nodes: health checks, failover, and load balancing.
- The Switchboard dashboard (`switchboard-ui`) runs alongside the PepperX dashboard.
- Switchboard shares PepperX's PostgreSQL container, in its own database.
- Switchboard shares the existing telemetry stack: otel-collector, Prometheus, Tempo, Loki, and Grafana.

## 3. Findings

### 3.1 What fits as-is

- **Database.** Switchboard v6 supports SQLite and PostgreSQL. Use a separate `switchboard` database and
  role inside `pepperx-postgres`, created by a `docker-entrypoint-initdb.d` script. That script only runs on
  a fresh volume, so document how to create them on an existing volume.
- **Switchboard itself can be made HA.** `ConfigurationReloadService` polls the database every 3 s and
  merges configuration created in the database over the `sb.json` baseline. Several Switchboard instances on
  one database therefore stay in sync. Set the same `AffinityCookieSecret` and `SecretEncryptionKey` on
  every instance.
- **Telemetry.** Switchboard exports metrics, traces, and logs over OTLP/gRPC to `otel-collector:4317`, the
  same collector PepperX uses. Logs can go over OTLP, so the `filelog` receiver in Switchboard's own
  collector config is not needed. Every Switchboard metric is prefixed `switchboard_`. Its Grafana
  dashboards (`Docker/telemetry/grafana/dashboards/switchboard/`) can be provisioned as a second folder.
  W3C `traceparent` is passed to origins, so PepperX spans can continue Switchboard's traces.
- **Health checks.** Origin health checks can target `/v1.0/api/health`.
- **S3 signatures survive the Host rewrite.** Switchboard rewrites `Host` to the origin's
  `hostname:port`, which would normally break SigV4. PepperX accepts signatures without verifying them
  (`S3_API.md` → Authentication), so this is not a problem today. It becomes one if PepperX ever verifies
  SigV4; see §5, item E12.
- **HttpListener Host binding.** The docker node configs bind `"Hostname": "*"`, so the rewritten `Host` is
  accepted. A node bound to a specific hostname would return `404` (`MCP_API.md`).
- **WebSockets and MCP Streamable HTTP.** Switchboard proxies WebSocket upgrades, SSE, and chunked
  responses.

### 3.2 Constraints

1. **One HTTP listener, and no routing by port.** `Webserver` has a single `Port`, and `HostMatcher` drops
   the port before matching. PepperX's four HTTP surfaces must therefore share one entry port, or each needs
   its own Switchboard container (§4.1).
2. **No Layer 4.** Switchboard's README lists "Layer 4 (TCP/UDP) proxying" under *What It Doesn't Do*.
   RESP (6379) and MCP TCP (8004) cannot go through it.
3. **MCP session affinity.** A node issues `MCP-Session-Id` at `initialize`. Hashing that ID does not send
   later requests back to the issuing node. If PepperX keeps MCP sessions in node memory (**to verify**),
   the MCP route needs affinity that sends a session back to the same node. With today's features that
   means `ClientIp` affinity, and in compose every client comes from the same host, so all MCP traffic would
   go to one node. It still fails over, but it is not load-balanced.
4. **Defaults sized for APIs, not object storage.** Each endpoint's `MaxRequestBodySize` and `TimeoutMs`
   (60 s by default) must be raised for the S3 and REST routes. Use `Timeouts.IdleTimeoutMs` rather than a
   total timeout for large transfers. Retries must not apply to streamed, non-idempotent uploads.
5. **Request history writes to the shared Postgres.** `RequestHistory` writes one row per proxied request.
   On the same server as PepperX's metadata that adds write load. Turn it down or off for load tests.
6. **Possibly duplicated HTTP metrics.** If PepperX's HTTP server is also Watson, both services emit
   `http.server.request.duration`, and PepperX's HTTP dashboard would need a `service_name` filter.
   (**To verify.**)
7. **No virtual IP in compose.** Compose has no shared VIP, so two Switchboard instances still means two
   entry URLs. Realistic options: a single Switchboard set to restart automatically, or active and standby
   Switchboard instances on different ports.

## 4. Design options

### 4.1 Routing PepperX's HTTP surfaces through one listener

| Option | How | Trade-off |
|---|---|---|
| **A. One entry port, path and header rules** (recommended until E1 exists) | `/v1.0/*` → REST; `/mcp`, `/rpc`, `/events` → MCP HTTP; `/` with an `Upgrade: websocket` header → WS; catch-all → S3 (path-style) | Clients switch to one URL. S3 buckets named `v1.0`, `mcp`, `rpc`, or `events` are hidden behind the other routes. |
| B. One Switchboard container per surface | Four `sb.json` baselines, one endpoint each | Settings-file endpoints appear to be persisted, so with a shared database each instance would likely load every other instance's routes. That needs separate databases, which undoes the shared dashboard. Not recommended. |
| C. Host-based (`rest.localhost`, `s3.localhost`, …) | `Hosts` on each endpoint | Not every client resolves `*.localhost` (some SDKs, Windows). Fragile for a local stack. |

### 4.2 RESP and MCP TCP

| Option | Trade-off |
|---|---|
| **Stay direct to each node** (as today) | No failover for these two protocols. Clients list both nodes. |
| Add a small HAProxy just for 6379 and 8004 | Works today, but adds a second proxy with separate config and telemetry. |
| **Switchboard gains a TCP proxy (E2)** | Preferred long term. See §5. |

**Would a plain TCP proxy be enough? Yes.** PepperX's RESP layer already works across nodes. In Durable
mode, pub/sub fans out through PostgreSQL `LISTEN`/`NOTIFY`, and `WATCH` sees writes from every node and
protocol. Blocking commands wake across nodes, with fairness per node. All connection state (`SELECT`,
`MULTI`, subscriptions, blocked clients, the MCP TCP session) stays on whichever node the connection reached,
and an L4 proxy keeps a connection on one node for its whole life. Load balancing per connection plus
failover at connect time is therefore correct. A node failure drops its open connections, and clients
reconnect, as Redis clients already do.

What the TCP proxy needs:

- Least-connections or round-robin selection, applied once per connection.
- Health taken from the same node's HTTP check (`/v1.0/api/health`), not only a TCP connect.
- Idle timeout off or very long for these listeners, so pub/sub subscribers and `BLPOP` callers are not cut.
- TCP keepalive on both legs, and correct half-close handling.
- Connection draining on origin removal, for rolling restarts.
- Optional PROXY protocol v2 to the origin. PepperX would need to accept it (§5, item E5). Otherwise
  `CLIENT LIST` and PepperX's request history show Switchboard's address as the client.

Things that stay per node either way: `CONFIG SET` is not durable or shared, and `CLIENT KILL`, `CLIENT
UNBLOCK`, and `CLIENT LIST` act on one node. Document these, as `RESP_API.md` already does.

### 4.3 Proposed topology (option A, today's Switchboard)

```
                 host :8080 (HTTP: REST, S3, WS, MCP-HTTP)
                        │
                 ┌──────┴──────┐
                 │ switchboard │──OTLP──► otel-collector ─► Prometheus / Tempo / Loki ─► Grafana :3001
                 └──────┬──────┘
           ┌────────────┴────────────┐
        node1:8000-8003           node2:8000-8003
        (6379/8004 direct)        (6380/8014 direct)
                 │                         │
                 └──── postgres (pepperx + switchboard DBs), extent-data ────┘

  switchboard-ui :3002 ──► switchboard management API (/_sb/v1.0/)
  pepperx dashboard :3000 ──► switchboard :8080 (instead of node1 directly)
```

Ports: Switchboard listens on **8080**, since 8000 belongs to node1. `switchboard-ui` runs on **3002**,
since 3000 belongs to the PepperX dashboard and 3001 to Grafana.

## 5. Switchboard enhancements that would help as a PepperX ADC

Ordered by value to PepperX.

| # | Enhancement | Why PepperX needs it |
|---|---|---|
| E1 | **Multiple listeners, with endpoints bound to a listener** | Removes the path-routing workaround (§4.1 A). PepperX keeps its port layout, and existing clients and SDKs only change the hostname. Most important change. |
| E2 | **L4 TCP stream proxy**: per-connection balancing, connect-time failover, health borrowed from an HTTP check on the same origin, configurable or no idle timeout, keepalive, half-close, draining, telemetry (`switchboard_tcp_*`) | Covers RESP and MCP TCP, so one ADC handles every PepperX surface (§4.2). |
| E3 | **Affinity learned from a response header**: record `MCP-Session-Id` → origin from the `initialize` response and route later requests by it, with a TTL, shared across instances through the database or a PepperX/Redis store | Correct, load-balanced MCP Streamable HTTP without `ClientIp` pinning (§3.2 item 3). Useful for any server-issued session token. |
| E4 | **Expand origins from DNS** (one origin per A/AAAA record of a name, re-resolved periodically) | `docker compose up --scale node=N` would just work, without listing node1 and node2. Lighter than full service discovery. |
| E5 | **PROXY protocol v2 to origins** (TCP and HTTP) | Real client addresses in PepperX's `CLIENT LIST`, request history, and logs. Needs matching support in PepperX. |
| E6 | **Origin drain and maintenance through the API**, scriptable for rolling restarts | Lets an operator take a PepperX node out of rotation without dropping traffic, then restart it: the rolling-restart story `docker/README.md` promises. |
| E7 | **Profiles for large bodies and long streams**: unlimited `MaxRequestBodySize`, idle-only timeouts, no retries for streamed non-idempotent bodies, and no body buffering | Safe S3 and REST transfers of large objects and multipart uploads by default, without tuning each endpoint. |
| E8 | **Health checks against the PepperX cluster**: optionally treat an origin as down when PepperX reports it dead (`pepperx_nodes`, `NodeDeadAfterSeconds`), or check `/v1.0/api/health` content | Keeps Switchboard's view of health consistent with PepperX's own cluster membership. |
| E9 | **Distributed rate limits** using PepperX (RESP or Memory mode) as the shared counter store | Switchboard already uses PepperX as a response-cache store, so this reuses that integration. Rate limits then hold across Switchboard instances (today they are per instance). |
| E10 | **Origin labels in telemetry** (for example `node_id`) | Links Switchboard origin panels to PepperX node panels in Grafana. |
| E11 | **S3 virtual-host → path-style rewrite** (`bucket.s3.example` → `/bucket/...`) | Lets S3 clients that default to virtual-host addressing work without configuration. |
| E12 | **Option to keep the client's Host header** (send it to the origin unchanged) | Needed if PepperX ever verifies SigV4 or binds listeners to specific hostnames (§3.1). |
| E13 | **Active/standby for Switchboard itself** (a keepalived-style VIP sidecar, or documented guidance) | Removes the single point of failure at the load balancer outside compose (§3.2 item 7). |

Not recommended: Switchboard's response cache in front of PepperX. PepperX already caches per container,
and a second cache layer would add coherence problems.

## 6. Open questions

- [x] Are PepperX MCP Streamable HTTP sessions held in node memory or shared? **In node memory.** Solved by
      Switchboard's affinity learned from `MCP-Session-Id` (E3), which load-balances sessions and keeps each on
      its node.
- [x] Is `http.server.request.duration` duplicated (constraint 6)? **No.** PepperX's metrics are prefixed
      `pepperx_` and Switchboard's `switchboard_`, so the two sets do not collide in Prometheus.
- [x] Do settings-file endpoints get written into the shared Switchboard database (§4.1 B)? Moot: option B
      was not built. v7 reports them with `Source` `SettingsFile`.
- [x] Do PepperX responses leak a node's host through absolute URLs or `Location`? Not observed: S3 multipart
      (create, parts, complete, read back) and every other smoke test pass through Switchboard.
- [x] One Switchboard, or active and standby? **One** in compose, restarted automatically; several
      instances behind a virtual IP or a cloud load balancer for production (`docs/HIGH_AVAILABILITY.md`).
- [x] Should the PepperX dashboard default to the Switchboard URL? **Yes**: `http://127.0.0.1:8000` is
      Switchboard's REST listener.

## 7. Task list (option A, no Switchboard changes)

- [x] H-01 `docker/postgres-init/10-switchboard.sql`: create the `switchboard` role and database; mount it
      into `docker-entrypoint-initdb.d`. Document the manual steps for an existing volume.
- [x] H-02 `docker/switchboard/sb.json`: Postgres database; telemetry to `otel-collector:4317`;
      `Webserver.Port` 8000 inside the container, published on 8080; origins `node1`/`node2` at 8000-8003;
      endpoints per §4.1 A with health check `/v1.0/api/health`, raised body limits and timeouts, WS
      idle timeout, and MCP `ClientIp` affinity.
- [x] H-03 `docker/compose.switchboard.yaml`: postgres, node1, node2, switchboard, switchboard-ui (3002),
      the PepperX dashboard pointed at `http://127.0.0.1:8080`, and the telemetry profile unchanged.
      Variables in `.env` (`PEPPERX_SWITCHBOARD_PORT`, `PEPPERX_SWITCHBOARD_UI_PORT`,
      `SWITCHBOARD_VERSION`).
- [x] H-04 Grafana: provision Switchboard's dashboards into a `Switchboard` folder next to PepperX's.
      Check that Switchboard's dashboard queries match the labels PepperX's collector produces.
- [x] H-05 Smoke tests through 8080: REST CRUD, S3 put/get (single and multipart, ≥1 GiB), WS round trip,
      MCP initialize → tools/call, then `docker stop pepperx-node1` mid-run and confirm failover.
- [x] H-06 `docker/README.md`: new section for the HA variant, the port map, and the RESP and MCP TCP
      caveats (direct per node until E2).
- [x] H-07 Re-evaluate once Switchboard ships E1 and E2. Then move to listeners per port and route every
      surface through Switchboard.
- [x] H-08 Coordinate with Switchboard v7 (its `V7_PLAN.md` R3 and P1.5). v7 ships what H-07 waits for:
      E1 (one listener per port, endpoints bound to listeners), E2 (TCP proxy with least connections, connect-time
      failover, no idle timeout, keepalive, half-close, drain), E3 (affinity learned from `MCP-Session-Id`),
      E4 (origins expanded from DNS), E6 (origin drain through the API), E10 (origin labels), E12 (`PreserveHost`),
      E13 (readiness and graceful shutdown), `HealthFrom` (a node's S3, WS, MCP, and RESP origins follow its REST
      health check), and E5 for TCP only: `ProxyProtocol` `V2` on a TCP endpoint sends the binary PROXY v2
      header (TCP4/TCP6, TLV `0xE0` with the listener `Id`) before the first byte. HTTP origins get the client
      address from `X-Forwarded-For` / `Forwarded` (PROXY on HTTP origins is deferred in v7, its D28).
      The compose file and `sb.json` live in the Switchboard repository at `Docker/pepperx-ha/` (`compose.yaml`,
      `sb.json`, `smoke/smoke.py` for H-05, `rolling-restart.sh`, `README.md`): two Durable nodes, Switchboard on
      8000-8004 and 6379 with management on 9000, shared PostgreSQL, and the telemetry stack. Copy them into
      `docker/compose.switchboard.yaml` and `docker/switchboard/` here, replacing H-02 and H-03.
      PepperX work this needs:
      - [x] Accept PROXY protocol v2 on the RESP and MCP TCP listeners (E5), behind a setting that is off by
            default, with trusted source addresses; then `CLIENT LIST`, request history, and logs show the real
            client. Today a node closes a RESP connection that starts with the v2 header at once (Switchboard
            R3, 2026-12-08), so Switchboard runs with `ProxyProtocol` `None` and `CLIENT LIST` shows Switchboard's
            address for every client. Once accepted, set `ProxyProtocol` `V2` on
            `pepperx-resp` and `pepperx-mcp-tcp` and re-run Switchboard's R3 `CLIENT LIST` check.
      - [x] S3 single `PutObject` is capped at 128 MiB (S3Server's default `MaxPutObjectSize`, not set in
            `S3ProtocolHandler`); H-05's "single ≥ 1 GiB" needs it raised (for example to `Storage.MaxObjectBytes`).
      - [x] A busy MCP over TCP connection is closed by the node after about 40 seconds (an idle one stays open),
            with or without Switchboard. Find out why (Voltaic `McpTcpServer`) and keep busy sessions open.
