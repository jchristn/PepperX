# PepperX High Availability

A highly available PepperX deployment has two groups of processes. **Controllers** (`pepperx-server`) answer clients
and keep nothing of their own, so any of them can serve any request: put a load balancer in front, and losing one costs
capacity, not data. **Storage nodes** (`pepperx-storage`) hold the objects, each on its own disks. Every object is on
several of them, so losing one costs neither data nor availability. PostgreSQL holds the metadata. The API, the settings, and
the compose service call a controller a node.

This document describes the deployment in [`docker/compose.yaml`](../docker/compose.yaml): three controllers behind
[Switchboard](https://github.com/jchristn/switchboard) v7, and six storage nodes in three zones. It covers how each
protocol is balanced, what happens when something fails, what is shared across controllers and what stays on
one, and what to change for production. How objects are protected, and how disks are replaced, is in
[STORAGE.md](STORAGE.md). For day-to-day procedures (scaling, rolling restarts, upgrades) see
[OPERATIONS.md](OPERATIONS.md).

Memory mode is not covered here: a Memory-mode controller shares nothing and must run alone
([MEMORY_MODE.md](MEMORY_MODE.md)).

The same cluster can sit behind PepperX.Warden, which adds authentication, tenants, and access control. Warden
puts a tier of its own between Switchboard and the controllers, and that tier has its own failure rules: see
[Behind Warden](#behind-warden).

## Topology

```
             clients, browsers, operators
                           │
   8000 REST  8001 S3  8002 WS  8003 MCP  8004 MCP over TCP  6379 RESP     (data plane)
   2049 NFS (20048, 32803, 111 for NFSv3)  445 SMB                    (off by default)
   9000 Switchboard management   3000 / 3001 / 3002 web UIs           (management)
                           │
                  ┌────────┴────────┐
                  │   Switchboard   │
                  └────────┬────────┘
           ┌───────────────┼───────────────┐
     controller 1    controller 2 ...  controller N      stateless (compose service `node`)
           └───────┬───────┴───────┬───────┘
                   │               │  HTTP 8010, signed
              PostgreSQL     storage-1 ... storage-6     objects, three copies each, on their own disks
     metadata, coordination,   zones a, b, c
                     pub/sub
```

| Component | Role | What it keeps |
|---|---|---|
| **Controllers** | Serve REST, S3, WebSockets, MCP (HTTP and TCP), and RESP, and NFS and SMB when turned on. Place objects on storage nodes and repair them | Nothing. Connection state (a RESP `MULTI`, a subscription, an MCP session) lives on the controller holding the connection, and so do file writes that are not committed yet |
| **PostgreSQL** | Container and object metadata, data-type members, shard locations, protection policies, cluster membership, read leases, pub/sub fan-out (`LISTEN`/`NOTIFY`), and Switchboard's configuration in its own database | The authoritative metadata |
| **Storage nodes** | Keep object payloads and data-type snapshots as self-describing shard files, and check them regularly | One copy of some objects, on volumes that no other process mounts |
| **Switchboard** | One listener per PepperX port. Health checks, load balancing, failover, draining, PROXY protocol | Its configuration is in `sb.json` and its database |

Clients keep PepperX's own port layout and only change the host name, so SDKs, Redis clients, S3 tools,
and MCP clients need no other change.

## How each protocol is balanced

| Surface | Switchboard listener | Balancing | Notes |
|---|---|---|---|
| REST | `rest`, HTTP 8000 | Round robin per request | No body limit; 60-second idle timeout instead of a total timeout, so large uploads stream |
| S3 | `s3`, HTTP 8001 | Round robin per request | As REST. A multipart upload's parts may land on different controllers; that is fine, because parts are staged on the storage nodes |
| WebSockets | `ws`, HTTP 8002 | Round robin per connection | A connection stays on one controller; its subscriptions receive events from every controller |
| MCP over HTTP | `mcp`, HTTP 8003 | Round robin, with affinity learned from `MCP-Session-Id` | A session lives on the controller that issued it at `initialize`. Switchboard records which controller issued each session ID and sends that session's requests back to it |
| MCP over TCP | `mcp-tcp`, TCP 8004 | Least connections, per connection | No idle timeout |
| RESP | `resp`, TCP 6379 | Least connections, per connection | No idle timeout, so subscribers and `BLPOP` callers are not cut |
| NFS | `nfs`, `nfs-mount`, `nfs-lock`, `nfs-rpcbind`: TCP 2049, 20048, 32803, 111 | Hash of the client's address, per connection | A client that reconnects reaches the same controller. No idle timeout |
| SMB | `smb`, TCP 445 | Least connections, per connection | No idle timeout |

Balancing per connection is correct for the stateful protocols. A RESP connection's `SELECT`, `MULTI`,
`WATCH`, subscriptions, and blocked commands, and an MCP over TCP session, all stay on the controller the
connection reached, for the life of the connection.

### What is shared across controllers

These work the same whichever controller a client reaches:

- **Every read and write.** Metadata is in PostgreSQL and every controller reaches every storage node, so a
  write through one controller is visible at once through every other.
- **RESP pub/sub.** A `PUBLISH` on one controller reaches subscribers on every controller, through PostgreSQL
  `LISTEN`/`NOTIFY`.
- **`WATCH`** sees writes from every controller and every protocol.
- **Blocking commands** (`BLPOP`, `BRPOP`, `XREAD BLOCK`, and the others) wake for a push made on any
  controller.
- **Lua scripts and functions.** A script locks its keys against every controller. `EVALSHA` finds scripts, and `FCALL` finds
  libraries, that were loaded through another controller. `SCRIPT KILL` and `FUNCTION KILL` reach scripts on every controller.
- **Object notifications** over WebSockets fan out across controllers (`Notifications.ClusterFanout`).
- **Deletes** wait for reads in progress on every controller before the payload is destroyed, through read
  leases in the database (`Cluster.DeleteCoordinationMode` `Cluster`). Only reads that stream from the
  file take a lease. A read of at most `Cluster.LeaseFreeReadMaxBytes` (256 KiB), or a range that size,
  copies the bytes into memory before it answers and writes nothing to PostgreSQL. If a delete destroys
  the file first, the read looks the key up again and finds the newer value or nothing, as it does when
  a replace races it. Structured values never read their file, so they never take a lease.
- **The object cache** is per controller but never stale: a cached hit is checked against the database
  before it is served ([CACHING.md](CACHING.md)).
- **Analytics** are recorded by each controller into PostgreSQL and merged at query time, so the dashboard
  shows the whole cluster ([ANALYTICS.md](ANALYTICS.md#clusters)).

### What stays on one controller

- `CONFIG SET` changes the controller that received it only and is not saved. Use the settings file for
  lasting changes.
- `FUNCTION STATS` shows a function that runs on the controller that answers.
- The limits for scripts that run at once, and for their memory, count on each controller.
- `CLIENT LIST`, `CLIENT UNBLOCK`, and `CLIENT INFO` see the connections of one controller.
- `GET /v1.0/containers/{container}/cache` statistics are those of the controller that answered.
- MCP over HTTP sessions, as described above.

## Health checks and failover

Switchboard checks `GET /v1.0/api/health` on each controller every 2 seconds. Two failures in a row mark the
controller unhealthy, and two passes mark it healthy again. A controller's S3, WebSockets, MCP, and RESP instances
take their health from its REST check (`HealthFrom`), so a controller leaves and rejoins every surface
together.

When a controller stops:

| What | What happens |
|---|---|
| A new HTTP request | Goes to another controller. A request that could not connect to a controller at all is retried on another controller, whatever its method; an idempotent request is also retried after other failures (`MaxRetries` 1). Detection takes no health check: the failed connect fails over at once |
| An HTTP request in progress on the stopped controller | Fails if it is not idempotent and the controller had already received it. The client retries it |
| A WebSocket connection to that controller | Closes. The client reconnects, reaches another controller, and subscribes again |
| An MCP over HTTP session issued by that controller | Is lost. The client's next request fails, and it runs `initialize` again |
| A RESP or MCP over TCP connection to that controller | Closes. Redis clients and MCP clients reconnect, and Switchboard connects them to a healthy controller |
| A Lua script running on that controller | PostgreSQL undoes it. The client gets a connection error and sends it again |
| Data | Nothing is lost. Everything committed is in PostgreSQL and on storage nodes. Another controller takes over repairs and other storage jobs |
| Cluster state | The controller's read leases expire after `Cluster.ReadLeaseTtlSeconds` (30), so a delete waiting on a read the controller was serving goes ahead. After `Cluster.NodeDeadAfterSeconds` (60) with no heartbeat, `GET /v1.0/admin/nodes` lists it as dead until the janitor reaps it |

NFS and SMB connections move to another controller at once as well. What that means for locks is in the next section.

When the controller comes back, it passes two health checks (about 4 seconds) and takes traffic again.

A new controller works the same way: Switchboard resolves the compose service name `node` every 5 seconds,
adds one origin instance per address, and sends it traffic once it passes two health checks.

### When a storage node stops

Switchboard does not know about storage nodes. The controllers watch them and work around a missing one, and clients
notice little:

| When | What happens |
|---|---|
| At once | Reads continue with another copy. Writes go to other storage nodes. A request that was waiting for the one that stopped may take longer |
| After 15 seconds | It is `Suspect`, and nothing new is written to it. The storage health is `Degraded` |
| After 60 seconds | It is `Down` |
| 10 minutes later | Its data is rebuilt on the others, from the copies that are left. Before that, a restart costs no copying |
| When it returns | It is compared with the database, gets what it missed, and deletes what it no longer needs |

With the default policy a write needs two of three copies on disk. With three storage nodes, writes therefore stop when a second one
fails, with `503`, while reads go on from the last copy. With six, writes continue as long as two storage nodes are there, but an
object that had all three copies on the lost ones cannot be read until one returns. If more than half are down, automatic repair waits.
[STORAGE.md](STORAGE.md#when-something-fails) has the other cases: disks, full volumes, damaged files.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/storage/health'
```

### Scripts and job queues

A script commits as a whole or not at all, so a controller that dies in the middle of one leaves nothing behind. What the client
sees is a broken connection. It cannot know whether the script was committed just before, and the same is true for
`MULTI`. Clients such as ioredis send single commands again by themselves after they reconnect, but not a `MULTI` that was in progress.

For job queues this means:

- A job that was being added may or may not be there. Add it again with the same job ID.
- Workers keep their jobs if they reconnect before their locks expire (BullMQ: 30 seconds). Otherwise another worker runs the job
  again.
- A job that was being handed to a worker at that moment waits until its lock expires. BullMQ then starts it again, with its
  default settings within about a minute. A repeated job pauses for that long, because each run schedules the next.

This was tried with BullMQ: an order application with two worker processes, flows with children, delayed and repeated jobs,
retries, a rate limit, and progress events, through Switchboard on two controllers. In each of seven runs one controller
was restarted and both were killed in turn while jobs ran. All 4,200 jobs were completed, none of them twice.
[SCRIPTING.md](SCRIPTING.md#job-queues-on-pepperx) has the advice for applications.

## NFS and SMB

Switchboard has listeners for both protocols, whose ports are commented out in `compose.yaml` until you
[turn them on](FILES.md#turn-it-on).

**Balancing.** The NFS endpoints use Switchboard's `Hash` mode, which on a TCP endpoint is keyed by the client's address. Three things follow:

- Each of the four ports picks its controller by itself, so the MOUNT, lock, and rpcbind connections of an NFSv3 client may reach other
  controllers than its NFS connection. Filehandles and locks belong to the cluster, so this works.
- Clients that share one address, behind NAT or Docker Desktop, all reach one controller.
- When a controller is added or removed, some clients move at their next connection.

SMB uses `LeastConnections`, as RESP does. An SMB session is one long connection.

**Health.** The NFS and SMB origins follow an origin of their own, `pepperx-files`, which makes the same check as `pepperx-rest` and has
`MaxFailures` 0. Switchboard counts a refused connection as a failure of the origin whose health it follows, and ejects that one after five. If
the file protocols followed `pepperx-rest`, a client that tried port 2049 while NFS is off would take every controller out of REST too. Drain
`pepperx-files@<address>` together with `pepperx-rest@<address>`, as `docker/switchboard/rolling-restart.sh` does.

**When a controller stops,** its clients reconnect to another one within seconds, and nothing that was committed is lost.

- SMB clients lose their open files and open them again. Moving at once is right for them.
- NFSv4 clients lose their locks. A lock can be reclaimed only during the grace period, which begins 60 to 120 seconds after the failure with the
  default settings, and Switchboard 7.6 cannot hold a client back until then. In a test, a Linux client that held a lock got an I/O error
  5 seconds after its controller was killed, at its first write, while a program on the same client that held no lock went on.
- NFSv3 clients are told to take their locks again in the grace period. Until then another client is refused them.
- Where NFS locks must survive, put a proxy that waits in front of the NFS ports. [NFS.md](NFS.md#several-nodes-and-failover) has the times and
  a tested HAProxy configuration.

## PROXY protocol

At the TCP level, a controller sees Switchboard as the source of every RESP and MCP over TCP connection.
`CLIENT LIST`, per-client rate limits on MCP over TCP, and RESP analytics would then all show one client.
PROXY protocol v2 fixes this: Switchboard sends a short binary header with the real client address
before the first byte of data, and the controller uses that address.

PepperX's side, in the settings file or environment:

```json
"Resp": { "ProxyProtocol": { "Enabled": true, "TrustedProxies": [ "172.16.0.0/12" ], "HeaderTimeoutMs": 5000 } },
"Mcp":  { "ProxyProtocol": { "Enabled": true, "TrustedProxies": [ "172.16.0.0/12" ], "HeaderTimeoutMs": 5000 } }
```

```bash
PEPPERX_RESP_PROXY_PROTOCOL=true      PEPPERX_RESP_TRUSTED_PROXIES=172.16.0.0/12
PEPPERX_MCP_TCP_PROXY_PROTOCOL=true   PEPPERX_MCP_TCP_TRUSTED_PROXIES=172.16.0.0/12
```

Switchboard's side, on each TCP endpoint in `sb.json`: `"ProxyProtocol": "V2"`.

The header is honoured only from addresses in `TrustedProxies`, so a client cannot claim another
address. A trusted peer may still connect without a header, as a health check does. A malformed header,
or one that does not arrive within `HeaderTimeoutMs`, closes the connection. Turning it on in PepperX
first and in Switchboard second is safe in that order. The reverse order is not: a controller that does not
accept the header closes every connection that starts with one. PepperX v0.2.0 does not accept it, so
`docker/switchboard/sb.json` ships with `None` for RESP and MCP over TCP.

NFS needs it, because exports admit clients by address: `sb.json` sends the header on the NFS, MOUNT, and lock ports, and `compose.yaml` makes the
controllers accept it (`PEPPERX_NFS_PROXY_PROTOCOL`, `PEPPERX_NFS_TRUSTED_PROXIES`). rpcbind only tells port numbers and goes without. SMB on a controller
does not support the header: a share sees Switchboard's address, and its `ClientNetworks` must admit it. SMB through Warden does
([WARDEN_SMB.md](WARDEN_SMB.md#settings)).

The protocol details are in
[RESP_API.md](RESP_API.md#behind-a-tcp-load-balancer-proxy-protocol-v2).

HTTP surfaces do not need it: Switchboard adds `X-Forwarded-For` to proxied HTTP requests, and a controller uses
that header once it trusts the proxy (next section).

## Forwarded client addresses on HTTP

Behind an HTTP reverse proxy or load balancer, every REST, S3, WebSocket, and MCP over HTTP request comes from
the proxy's address, so request history and the client address on analytics slow requests would both
show the proxy. List the proxy's addresses and the controller takes the client's address from `X-Forwarded-For`
instead:

```json
"Rest":      { "TrustedProxies": [ "172.16.0.0/12" ] },
"S3":        { "TrustedProxies": [ "172.16.0.0/12" ] },
"Websocket": { "TrustedProxies": [ "172.16.0.0/12" ] },
"Mcp":       { "HttpTrustedProxies": [ "172.16.0.0/12" ] }
```

```bash
PEPPERX_REST_TRUSTED_PROXIES=172.16.0.0/12   PEPPERX_S3_TRUSTED_PROXIES=172.16.0.0/12
PEPPERX_WS_TRUSTED_PROXIES=172.16.0.0/12     PEPPERX_MCP_HTTP_TRUSTED_PROXIES=172.16.0.0/12
```

Each entry is an IPv4 or IPv6 address (`10.0.0.5`, `::1`) or a CIDR range (`172.16.0.0/12`, `fd00::/8`). The
environment variables take a comma-separated list. An entry that is neither stops the controller at startup with a
line naming the field. On MCP the setting is `HttpTrustedProxies`, because `Mcp.ProxyProtocol.TrustedProxies`
already covers the MCP over TCP listener.

How a controller picks the address:

- The header is read only when the request's peer address is in the list. From any other peer it is ignored,
  so a client that connects directly cannot claim another address.
- The controller reads `X-Forwarded-For` from right to left and takes the first entry that is not itself a trusted
  proxy. Entries to the left of it were written by the client and are not believed. If every entry is a trusted
  proxy, the left-most one is used.
- Reading stops at an entry that is not an IP address. An entry may carry a port (`203.0.113.7:4567`,
  `[2001:db8::7]:443`); the port is dropped.
- A trusted peer that sends no header keeps its own address.
- On WebSocket the address is read once, from the upgrade request, and kept for the connection.

The lists are empty by default. A controller with no `TrustedProxies` ignores `X-Forwarded-For` and records the peer
address. The plain stack (`docker/compose.yaml`) does not set them. The Warden stack's controllers
(`docker/warden/node.json`) trust the compose network's private ranges on every HTTP surface, so they record the
client addresses Warden forwards.

### The POST upload header

One header is honored only from a trusted proxy, and it is a privilege rather than an address. Warden checks a
browser POST upload's signature and policy itself, against the bucket name the client used, and then forwards the
form with `x-pepperx-post-policy-verified: true`. A controller with `S3.BehindWarden` true that receives that header from a
peer in `S3.TrustedProxies` skips its own evaluation of the policy's conditions (expiration, key prefix, size range, and the
rest), because the policy names Warden's frontend bucket, not the controller's. From any other peer, or with
`S3.BehindWarden` false (the default), the header is ignored and the controller evaluates the policy as usual. Listing a load
balancer in `S3.TrustedProxies` for client addresses therefore does not give it this privilege.

Warden removes a client's copy of the header before it forwards. Set `S3.BehindWarden` only on controllers whose S3 port
clients cannot reach except through Warden. The plain stack leaves it false, so the header has no effect there.

## Virtual-hosted-style S3 behind a load balancer

A controller answers virtual-hosted-style S3 requests (`photos.s3.example.com/2026/a.jpg`) for the base domains in
`S3.BaseDomains` ([S3_API.md](S3_API.md#virtual-hosted-style-addressing)). It finds the bucket in the request's
`Host` header and nowhere else: it does not read `X-Forwarded-Host`. Behind a load balancer that means four things.

- **Every controller gets the same `S3.BaseDomains`** (or `PEPPERX_S3_BASE_DOMAINS`). A controller without it treats the request
  as path-style and answers for the wrong bucket, so a mismatch shows up as intermittent `404`s.
- **The load balancer passes the client's `Host` unchanged.** Signatures cover `Host` too, so a proxy that rewrites it
  breaks virtual-hosted requests and, on a controller with `S3.AllowAnonymous` false, every signed request. Switchboard
  sends the origin's `hostname:port` by default; set `"PreserveHost": true` on the S3 endpoint, as both Docker stacks
  do (`pepperx-s3` in `docker/switchboard/sb.json`).
- **DNS** for `*.s3.example.com` (and `s3.example.com`, for path-style clients) points at the load balancer, not at a
  controller.
- **TLS** terminates at the load balancer with a certificate for `*.s3.example.com`, since a controller's S3 listener has
  none of its own.

Behind Warden, leave the controllers' `S3.BaseDomains` empty: Warden takes virtual-hosted requests on its own base domains
and forwards them to the controllers path-style ([WARDEN.md](WARDEN.md)).

## Single points of failure

The compose stack makes the PepperX tier highly available. It runs on one Docker host, so these are
still single:

| Component | In compose | For production |
|---|---|---|
| **PostgreSQL** | One container | A replicated PostgreSQL with automatic failover (a managed service, or Patroni with a virtual IP or a proxy in front). Point `Database.Hostname` at its writer endpoint. Requests made during a failover fail, and clients retry them |
| **Storage nodes** | Six containers on one host, so they stand in for six machines without being any | One storage node per machine, each with its own disks, in at least three zones, racks, or machines. Set `PEPPERX_STORAGE_NODE_HOST` to the machine. No shared file system is needed |
| **Switchboard** | One container, restarted automatically | Two or more instances on one Switchboard database, with the same `SecretEncryptionKey`, behind a virtual IP (keepalived), DNS, or a cloud TCP load balancer. Set `SharedState.Store` so instances share learned MCP session affinity. See Switchboard's `docs/HIGH_AVAILABILITY.md` |
| **The host** | One | Run controllers on several hosts. With no shared DNS name, list one origin per controller in `sb.json` instead of `ExpandAddresses` |

Losing the database is recoverable: the shard files are self-describing, and a rehydrate rebuilds the
metadata from them. Losing more storage nodes than the protection policy allows loses data, and no policy protects from
a deletion by mistake. Make backups as well ([BACKUPS.md](BACKUPS.md),
[OPERATIONS.md](OPERATIONS.md#backups)).

## Behind Warden

[`docker/compose.warden.yaml`](../docker/compose.warden.yaml) runs controllers and three storage nodes behind
[PepperX.Warden](WARDEN.md). The shape is three tiers instead of two: a vanilla Switchboard at the edge, two or more
Warden replicas behind it, and the controllers behind those. Controllers and storage nodes publish no port at all, so nothing reaches
them without passing Warden.

```
             clients, browsers, operators
                           │
   8000 to 8004 and 6379 (data plane)   9000 Warden management   9001 edge management
   2049 (20048, 32803, 111) NFS and 445 SMB, off by default
                           │
                  ┌────────┴────────┐
                  │ edge Switchboard│        L7 pass-through for HTTP; L4 with PROXY v2 for RESP, MCP over TCP, NFS
                  └────────┬────────┘
             ┌─────────────┴─────────────┐
         warden-1                     warden-2      authenticate, authorize, rewrite; each embeds Switchboard
             └─────────────┬─────────────┘
             ┌─────────────┴─────────────┐
       controller 1                 controller 2    PepperX, Durable mode, no published ports
             └─────────────┬─────────────┘
   PostgreSQL (databases pepperx, warden, edge)      storage-1, storage-2, storage-3
```

Warden replicas are interchangeable, for the same reason the controllers are: they keep nothing a peer cannot read. What
Warden needs to remember is in two places.

| State | Where | If it is lost |
|---|---|---|
| Identity, sessions, signed-request nonces, roles and grants, audit, request history, MCP session bindings, the container registry, leases, controller drains | Warden's database (`warden` on the stack's PostgreSQL) | Warden cannot authenticate anyone. Readiness fails and the edge stops sending traffic |
| Failed-login counters, learned MCP session routes, the authorization change channel, and the drain and container-name channels | `wx-system-state`, a reserved container on the controllers, reached over RESP | Warden keeps serving. Rate limits fall back to per-replica counters, each replica routes the MCP sessions it served itself from memory, and replicas pick up changes by polling the database (about every second for authorization, every 10 seconds for drains) |

The client's address survives both hops. The edge sends Warden a PROXY protocol v2 header on RESP and MCP over TCP
and `X-Forwarded-For` on HTTP; Warden sends the controllers the same (`backend.proxyProtocol`, on by default, for the TCP
surfaces), and the stack's controllers trust both from the compose network. On SMB, which has no such header, Warden's audit shows the edge's address.

Warden serves NFS and SMB itself, and calls the controllers' filesystem API for them. The edge balances its replicas as
[above](#nfs-and-smb): NFS by the client's address, SMB by the fewest connections, with `warden-files` as the health origin. Each replica sends its NFS
calls to one controller, and its SMB calls to one, until that one cannot be reached, because a file's writes and their commit must meet on the same
controller. For that, `backend.nodeHostname` has to resolve to the controllers' own addresses, as it does in compose, and not to one address that a
load balancer spreads. Otherwise list them in `backend.nodes`.

Every replica must also carry the same `Auth.TokenEncryptionKey` and `Auth.SecretEncryptionKey`. With different
keys, a token issued by one replica is refused by the other, and the failure looks random because the edge picks
the replica.

### Health checks at two levels

The edge checks each Warden replica's `GET /v1.0/api/ready` every 2 seconds, and the replica's five other PepperX origins and its management origin
follow that check (`HealthFrom`), as the controllers' do in the plain stack. Readiness is stricter than liveness on
purpose. A replica reports ready only when its database answers, at least one controller is healthy, its embedded
Switchboard is listening with a healthy controller for every enabled surface, and it is not shutting down. A replica that
cannot reach any controller therefore leaves the edge's rotation rather than answering `502` to everyone.

Each replica runs its own embedded Switchboard, which checks the controllers' `GET /v1.0/api/health` every
`Backend.HealthCheckIntervalMs` (2000 ms) and fails over between them exactly as the plain stack's Switchboard does.
Two replicas can briefly disagree about a controller that is flapping; each one acts on what it sees. While a controller that is
not drained fails its checks, the replica's `proxy` readiness check is degraded (and names the controller) but the replica
stays ready, because the other controllers still serve.

### Finding the controllers

By default a replica finds the controllers through one DNS name, `backend.nodeHostname` (`node` in compose): every address
the name resolves to is a controller, re-resolved every `backend.dnsRefreshSeconds`, and every controller uses the same ports. That
is what the compose stack does, and scaling the `node` service needs no Warden change.

Where there is no such name, list the controllers instead in `backend.nodes`, each with a `name`, a `hostname`, and,
where they differ from the `backend` defaults, its own ports ([WARDEN.md](WARDEN.md#a-static-controller-list)). Typical
cases are controllers on separate hosts or networks with no shared DNS name, a fixed inventory managed by configuration, and
several controllers on one host (the in-process test harness runs two Memory controllers on 127.0.0.1 this way). A listed controller
gets one origin per surface (`node-rest@node-1`, ...), takes its other surfaces' health from its REST check, is
balanced, failed over, and drained like an expanded controller, and is named by its `name` in the proxy API. Warden's own
calls to the controllers (container provisioning, the reconciler, `wx-system-state`) move to the next listed controller when one
cannot be reached. The list is static: adding or removing a controller is a settings change and a rolling restart of the
Warden replicas, where DNS discovery picks new controllers up within `dnsRefreshSeconds`.

Warden assigns no controller to a container or an object and keeps no placement or affinity for them (MCP over HTTP sessions
are the one exception: they are routed to the controller that issued them). Any controller may serve any request, which is
correct because Durable controllers share PostgreSQL and the storage nodes. Memory-mode controllers share nothing and must not be
put behind one Warden in production: a write served by one controller would be missing on the other.

### When something stops

| What stops | What happens |
|---|---|
| A controller | Each Warden replica fails over to the other controller, as in [Health checks and failover](#health-checks-and-failover). RESP, MCP over TCP, and WebSocket connections through that controller close and the clients reconnect. NFS and SMB connections stay open, and Warden goes on with another controller; SMB clients get an error for writes they had not flushed |
| A Warden replica | The edge sends new requests and connections to the other replica. Tokens, sessions, and grants keep working there, because they live in the database. Connections held by the stopped replica close, and clients reconnect |
| A Warden replica, shut down cleanly | It reports not ready, waits `Shutdown.ReadinessGraceMs` (5 s) for the edge to notice, then stops its listeners and hands its leases to a peer. Requests in flight finish |
| A storage node | Warden does not notice. The controllers use the other copies, as [above](#when-a-storage-node-stops). With three storage nodes there is no fourth to rebuild the third copy on, so it stays missing until the storage node returns |
| PostgreSQL | Every tier stops: the controllers lose their metadata and Warden loses its identity store. Readiness fails on every replica |
| The controller serving `wx-system-state` | Warden reconnects to another controller (any controller serves the container, since PepperX keeps data and pub/sub cluster-wide). Until then the `sharedstate` readiness check is degraded but ready |

Singleton jobs (pruning, the container reconciler) run on one replica at a time under a lease that is renewed every
10 seconds and taken over after 30. A replica that stalls stops acting before anyone else can take over, so two
replicas never run the reconciler at once.

MCP over HTTP sessions are bound to their principal in the database, so any replica can check them; how a session
is routed to its controller is described in [MCP_API.md](MCP_API.md#through-warden).

### Draining and rolling restarts

A controller is drained through Warden's management API (`POST /v1.0/proxy/nodes/{nodeId}/drain`, where `nodeId` is the
controller's address, or its `name` with `backend.nodes`; documented in
[WARDEN_REST_API.md](WARDEN_REST_API.md#proxy)), not through a Switchboard. The drain is written to Warden's database,
so every replica applies it with the same deadline (the drain start plus `shutdown.drainTimeoutMs`), at which each
replica's embedded Switchboard closes its WebSocket and TCP connections to the controller and moves its MCP session pins. A Warden replica is drained on the edge Switchboard instead. `docker/warden/rolling-restart.sh` does both,
one container at a time; [OPERATIONS.md](OPERATIONS.md#the-warden-stack) has the commands.

### Single points of failure in the Warden stack

Everything in [Single points of failure](#single-points-of-failure) still applies, with two changes. The edge is one
container, exactly like Switchboard in the plain stack, and the same remedy works: several edge instances on one
`edge` database behind a virtual IP or a cloud load balancer. PostgreSQL now carries three databases (`pepperx`,
`warden`, and `edge`), so its failover covers Warden too. Point `database.hostname` in `docker/warden/warden.json`
at the same writer endpoint as the controllers.

The failover drills for the object protocols on this stack have been run ([WARDEN.md](WARDEN.md#failover-drills)). They do not
cover NFS and SMB. Outside Docker, the `WardenBalance` test suite puts
two in-process controllers behind one Warden through `backend.nodes` and checks that requests are balanced across both
(counted in each controller's own request history), that reads right after a controller stops still succeed and later ones all
land on the other controller while readiness turns degraded, and that a drain moves new traffic off a controller. It runs Memory
controllers without load, so it covers Warden's routing, not the drills.

## Switchboard configuration

[`docker/switchboard/sb.json`](../docker/switchboard/sb.json) is the complete configuration. The choices
that matter for PepperX:

| Setting | Value | Why |
|---|---|---|
| `Origins[].Hostname` | `node` with `Connection.ExpandAddresses` and `DnsRefreshSeconds` 5 | One origin instance per replica of the compose service; scaling needs no change |
| `pepperx-rest` health check | `GET /v1.0/api/health` every 2000 ms, thresholds 2 and 2 | Answers only when the controller can serve |
| `HealthFrom` on the S3, WebSocket, MCP, and RESP origins | `pepperx-rest` | A controller's surfaces fail over and drain together |
| `HealthFrom` on the NFS and SMB origins | `pepperx-files`, with `MaxFailures` 0 | A protocol that is off does not take the controller out of the others ([above](#nfs-and-smb)) |
| `MaxParallelRequests` | 256 per instance | The default of 10 would queue S3 and REST traffic |
| `MaxRequestBodySize` (REST, S3) | `0` (no limit) | PepperX enforces `Storage.MaxObjectBytes` itself |
| `Timeouts.IdleTimeoutMs` (REST, S3) | 60000 | Large transfers are limited by inactivity, not total time |
| `MaxRetries` | 1 | Connect failures retry on another controller for every method |
| `OPTIONS` routes (REST, S3, MCP) | Proxied | PepperX answers its own CORS preflights (on S3, for the origins in `S3.CorsOrigins`); Switchboard's CORS policy stays off |
| MCP `Affinity` | Learned from the `MCP-Session-Id` response header, TTL 3600 s | Sessions stay on the issuing controller |
| TCP endpoints | `LeastConnections`, and `Hash` for the four NFS ones, `IdleTimeoutMs` 0, `DrainTimeoutMs` 300000 | Long-lived connections are never cut by Switchboard, and a drain waits up to 5 minutes for them |
| `dashboard`, `grafana`, `switchboard-ui` listeners | 3000, 3001, 3002 | The web UIs are reachable from outside, through Switchboard, with no other published port |

## Validation

The tests in this section ran before PepperX had separate storage nodes: the controllers shared one volume of extent
files then. They show how the controllers and Switchboard behave. They have not been repeated with storage nodes.

The stack was validated on 2026-12-08 with Switchboard v7.0.0 and a PepperX server built from `main`
(PROXY protocol support, and the S3 single-upload limit raised to `Storage.MaxObjectBytes`). It ran on
custom ports (18000-18004, 16379, 19000, 13000-13002) under its own project name, beside other stacks:

| Test | Result |
|---|---|
| `smoke.py smoke --s3-mib 256`: every surface, plus 256 MiB S3 single, S3 multipart, and REST uploads checked by SHA-256 | All passed |
| `smoke.py load` for 150 s while one controller was stopped for 30 s and started again, then the cluster was scaled from 2 to 3 controllers | 0 failures in about 11,600 operations on 8 surfaces |
| PROXY protocol v2 turned on in Switchboard; `smoke.py client-list` | `CLIENT LIST` showed the client's own address, not Switchboard's |
| `smoke.py load` for 240 s while the controller holding the most RESP connections was killed (`docker kill`) and started 40 s later, then `rolling-restart.sh` restarted all 3 controllers | 0 failed operations in about 18,000. MCP over TCP reconnected twice, each within 1 second, when its controller restarted; RESP clients reconnected without an error |
| MCP over TCP sessions under load for longer than 40 seconds | Stayed open (the test client answers the server's pings; see [MCP_API.md](MCP_API.md#keepalive-pings)) |
| Grafana through Switchboard | The `PepperX` folder and the four `Switchboard` folders provisioned, with metrics from both |

Durability and crash recovery were tested on 2026-12-16 with `docker/smoke/durability.py`: two controllers and PostgreSQL,
16 clients writing strings, counters, hashes, lists, `MULTI` transactions, and REST objects without pause, while
containers were killed with `SIGKILL`.

| Killed | Every client had a write acknowledged again after |
|---|---:|
| One controller | 1.0 s |
| PostgreSQL | 0.7 s |
| A controller and PostgreSQL together | 1.4 s |
| Both controllers and PostgreSQL | 1.4 s |

All 49,216 acknowledged writes were then read back from each controller, the container counters matched the objects, and no
client was stuck. Requests in flight during a kill fail with an error, and a client cannot know whether such a write
happened; it may be there. After the database was dropped and rebuilt from the extent files alone, all 24,086 keys held
the same values, and 11 writes whose clients had seen an error were there as well.

One limit: when a controller and PostgreSQL die at the same moment, the file of a write that was never acknowledged can stay
on disk without a row. It is harmless. Storage nodes have the same limit, and the storage health counts such files
([STORAGE.md](STORAGE.md#files-without-a-database-record)).

This kills processes, not power. The flushes that power loss depends on (each file, its directory, the PostgreSQL
commit) are made, but pulling the plug was not tested.

### Scaling controllers over one PostgreSQL

Throughput by controller count, 64 connections per controller, on one Mac (18 CPUs) that runs the controllers, PostgreSQL, and the
clients together:

| Workload | 1 controller | 2 controllers | 3 controllers | PostgreSQL CPU at 3 controllers |
|---|---:|---:|---:|---:|
| `SET` of new keys, 100 bytes | 3,152/s | 3,628/s | 3,453/s | 845% |
| `GET`, 100 bytes | 26,649/s | 32,516/s | 28,022/s | 939% |
| `HSET` | 7,493/s | 7,045/s | 6,408/s | 1,034% |
| `HGET` | 12,956/s | 19,771/s | 23,714/s | 1,062% |

PostgreSQL is the bottleneck: it uses 7 to 10 CPUs with one controller already, so on one machine more controllers buy
availability, not write throughput. Give PostgreSQL its own machine and fast disks first. Read replicas were
considered and not built: a replica lags, and a read that must see the last acknowledged write cannot use it. For
read-heavy work use the controllers' object cache ([CACHING.md](CACHING.md)).

## See also

- [SCRIPTING.md](SCRIPTING.md): Lua scripts and job queues
- [STORAGE.md](STORAGE.md): protection policies, failures, and the care of storage nodes
- [OPERATIONS.md](OPERATIONS.md): scaling, rolling restarts, upgrades, backups, monitoring
- [WARDEN.md](WARDEN.md): PepperX.Warden, the authenticating tier in front of the controllers
- [`docker/README.md`](../docker/README.md): the stack, its variables, and the smoke tests
- [CACHING.md](CACHING.md): the per-controller object cache and its coherence
- [`archive/HA_PLAN.md`](../archive/HA_PLAN.md): the evaluation and plan this deployment came from
