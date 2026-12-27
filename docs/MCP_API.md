# PepperX MCP API

PepperX is an MCP server, so an LLM agent can store, search, and retrieve objects, and run Redis
data-type commands, as tool calls without anyone writing an integration. Built on
[Voltaic](https://www.nuget.org/packages/Voltaic).

This document describes PepperX 0.6.0, which is alpha software.

Two transports, both serving the same 70 tools:

| Transport | Default | Endpoint |
|---|---|---|
| Streamable HTTP | port **8003** (`Mcp.HttpPort`) | `http://127.0.0.1:8003/mcp` (a session per `initialize`; also served at `/rpc`, events at `/events`) |
| TCP JSON-RPC | port **8004** (`Mcp.TcpPort`) | JSON-RPC framed with a `Content-Length: N\r\n\r\n` header, as in LSP, or newline-delimited JSON; see [Over TCP](#over-tcp) |

---

## Contents

- [Binding](#binding)
- [Connecting](#connecting) ([over TCP](#over-tcp), [keepalive pings](#keepalive-pings))
- [Tools](#tools)
- [Structured values](#structured-values)
- [Commands and transactions](#commands-and-transactions)
- [Backups](#backups)
- [Snapshots](#snapshots-1)
- [Versioning](#versioning)
- [Memory mode](#memory-mode)
- [Analytics](#analytics)
- [Storage](#storage-1)
- [Jobs](#jobs-1)
- [File tools](#file-tools)
- [Arguments and results](#arguments-and-results)
- [Limits](#limits)
- [Errors](#errors)
- [Through Warden](#through-warden)

---

## Binding

`Mcp.Hostname` defaults to `127.0.0.1`, which binds loopback only. That is the right default for a
developer machine and the wrong one for a container: the port is published but nothing outside can
reach the listener.

Set it to `*` to bind all interfaces, in the settings file or with the environment variable `PEPPERX_MCP_HOSTNAME`:

```json
"Mcp": { "Enabled": true, "Hostname": "*", "HttpPort": 8003, "TcpPort": 8004 }
```

The shipped Docker configuration already does this. On Windows, binding all interfaces needs a
`netsh http add urlacl` reservation or an elevated process, which is why loopback stays the default.

The HTTP listener is built on `HttpListener`, which matches a request's `Host` header against the
bound name. With `*` any `Host` is accepted; with a specific hostname the `Host` header must name it
(another name gets `404`), as for the WebSocket listener. With the default, a request must therefore address
the controller as `127.0.0.1`, as the examples in this file do, and not as `localhost`. A settings file that was written by 0.4.0 or
earlier contains `"Hostname": "localhost"` and keeps it, so change it there. The TCP transport has no `Host` header; it binds every
interface with `*` and loopback otherwise.

### Behind a TCP load balancer (PROXY protocol v2)

Behind a TCP load balancer, every MCP over TCP connection comes from the load balancer, so the per-address rate
limits would treat all clients as one. A load balancer that sends a PROXY protocol v2 header can carry the
client's real address. It is off by default and applies to the TCP transport only:

```json
"Mcp": { "ProxyProtocol": { "Enabled": true, "TrustedProxies": [ "172.16.0.0/12" ], "HeaderTimeoutMs": 5000 } }
```

`PEPPERX_MCP_TCP_PROXY_PROTOCOL` and `PEPPERX_MCP_TCP_TRUSTED_PROXIES` set the same values. The header is honoured
only from an address in `TrustedProxies`; a trusted address may connect without one; a malformed or incomplete
header closes the connection. See the RESP API's
[Behind a TCP load balancer](RESP_API.md#behind-a-tcp-load-balancer-proxy-protocol-v2) for the full rules.

### Behind an HTTP reverse proxy

Behind an HTTP reverse proxy or load balancer, every MCP over HTTP request comes from the proxy's address.
`Mcp.HttpTrustedProxies` lists the proxies (addresses or CIDR ranges); a request from one of them may name the
client in `X-Forwarded-For`, and that address is the client analytics records and the one the per-client
rate limits and session caps count. The header is
ignored from any other peer. It is empty by default, and `PEPPERX_MCP_HTTP_TRUSTED_PROXIES` sets it as a
comma-separated list:

```json
"Mcp": { "HttpTrustedProxies": [ "172.16.0.0/12" ] }
```

The setting is `HttpTrustedProxies` rather than `TrustedProxies` because `Mcp.ProxyProtocol.TrustedProxies`
already covers the TCP transport. See
[Forwarded client addresses on HTTP](HIGH_AVAILABILITY.md#forwarded-client-addresses-on-http) for how the address
is picked.

---

## Connecting

### Claude Code / Claude Desktop

```bash
claude mcp add --transport http pepperx http://127.0.0.1:8003/mcp
```

Or in an MCP client configuration file:

```json
{
  "mcpServers": {
    "pepperx": {
      "type": "http",
      "url": "http://127.0.0.1:8003/mcp"
    }
  }
}
```

### By hand

MCP is JSON-RPC 2.0. Initialize first: the reply carries an `MCP-Session-Id` header, and every later
request must send it back (a request without it gets `400` "Missing MCP-Session-Id header").

```bash
curl -s -D headers.txt http://127.0.0.1:8003/mcp \
  -H 'Content-Type: application/json' \
  -H 'Accept: application/json, text/event-stream' \
  -d '{
    "jsonrpc": "2.0", "id": 1, "method": "initialize",
    "params": {
      "protocolVersion": "2025-03-26",
      "capabilities": {},
      "clientInfo": { "name": "probe", "version": "1.0" }
    }
  }'
```

The `Accept` header must include both `application/json` and `text/event-stream`; Streamable HTTP may
answer either way and a request that accepts only one is rejected with `406`. An `MCP-Session-Id` the controller
does not know gets `404`, so the client starts a new session. Any path other than `/mcp`, `/rpc`, and
`/events` is `404`.

List and call, with the session id from the `initialize` reply:

```bash
SESSION=$(grep -i '^mcp-session-id:' headers.txt | cut -d' ' -f2 | tr -d '\r')

curl -s http://127.0.0.1:8003/mcp \
  -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -H "MCP-Session-Id: $SESSION" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'

curl -s http://127.0.0.1:8003/mcp \
  -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -H "MCP-Session-Id: $SESSION" \
  -d '{
    "jsonrpc": "2.0", "id": 3, "method": "tools/call",
    "params": {
      "name": "pepperx_object_write",
      "arguments": {
        "container": "telemetry",
        "key": "notes/summary.txt",
        "dataBase64": "aGVsbG8gZnJvbSBNQ1A=",
        "contentType": "text/plain",
        "labels": ["note"],
        "tags": { "source": "agent" }
      }
    }
  }'
```

### Protocol revisions

The HTTP transport serves every published MCP revision: the handshake-era `2024-11-05` through
`2025-11-25`, and the stateless `2026-07-28`. Clients such as Claude Code 2.1.x open with
`server/discover`, pick `2026-07-28`, and call tools with no `initialize` and no session. That path
needs no configuration. `initialize` always negotiates a handshake-era revision (at most `2025-11-25`),
even when a client asks for `2026-07-28`, because that revision has no handshake.

Stateless requests must carry `MCP-Protocol-Version`, plus an `Mcp-Method` header that matches the body
(and `Mcp-Name` for `tools/call`), and `params._meta` must name the revision
(`io.modelcontextprotocol/protocolVersion`) and the client's capabilities
(`io.modelcontextprotocol/clientCapabilities`); without them the request gets `-32602`. Conforming
clients, Claude Code among them, send all of these. A missing or mismatched header returns HTTP 400
with error `-32020`. An unknown revision returns `-32022` with the list of supported revisions.

**Capabilities.** `initialize` and `server/discover` advertise one capability, `tools`, because tools
are all PepperX serves. The `prompts/*`, `resources/*`, `completion/complete`, and `logging/setLevel`
methods answer `-32601` (method not found), as any method outside the declared capabilities does.

### Over TCP

The TCP transport takes two framings. The first message on a connection picks one, every reply uses it, and a
message in the other framing later on the same connection closes the connection:

- A `Content-Length: N\r\n\r\n` header before each message, as in LSP. Replies carry `Content-Length` and
  `Content-Type: application/json; charset=utf-8`.
- Newline-delimited JSON: one message per line.

```text
Content-Length: 152\r\n\r\n{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"probe","version":"1.0"}}}
```

The connection is the session: there is no `MCP-Session-Id`. Send `initialize`, wait for its reply, then send
`notifications/initialized` and the rest. A request other than `ping` that arrives before `initialize` has
completed is answered `-32600` ("send initialize first"). Requests on one connection run concurrently, so
replies may arrive out of order; match them by `id`.

### Keepalive pings

On MCP over TCP, the server sends a `ping` request to each client that completed `initialize` every
30 seconds, and closes the connection when a ping is not answered within 10 seconds (MCP treats a ping
timeout as a connection failure). A client must answer `{"jsonrpc":"2.0","id":<the ping's id>,"result":{}}`
even while it is waiting for the reply to one of its own requests: the ping can arrive between its
request and the reply. MCP SDKs do this for you. A hand-written client that reads only the reply it is
waiting for, and drops everything else, is closed about 40 seconds after `initialize`, however busy it is.
The smoke test in [`docker/smoke/smoke.py`](../docker/smoke/smoke.py) shows the loop.

---

## Tools

### Containers

| Tool | Required | Notes |
|---|---|---|
| `pepperx_container_create` | `name` | Optional `tags`, `defaultTtlSeconds`. Returns the container |
| `pepperx_container_read` | `container` | Returns the container, including `VersioningState`, the retention settings, and the version counters; a missing one is a tool error (`Container not found.`) |
| `pepperx_container_list` | | Optional `prefix` (container name), `names` (up to 1000 exact container names; only the existing ones come back, and more than 1000 is a tool error), `maxResults` (default 100), `continuationToken`. Returns one page of containers |
| `pepperx_container_enumerate` | | Same as list. Filters containers by name only; label and tag filters are refused |
| `pepperx_container_update_tags` | `container`, `tags` | Replaces the whole tag map |
| `pepperx_container_set_default_ttl` | `container` | `defaultTtlSeconds`; omit or `null` to clear. Applies to later writes that give no expiry, structured values included |
| `pepperx_container_set_versioning` | `container`, `state` | `state` is `Enabled` or `Suspended`. Returns `{ "State": ... }`. See [Versioning](#versioning) |
| `pepperx_container_set_retention` | `container` | `noncurrentVersionExpirationDays` (1 to 36500 or `null`), `newerNoncurrentVersions` (1 to 100 or `null`), `expiredObjectDeleteMarkerCleanup`. Replaces all three; returns the stored values |
| `pepperx_container_delete` | `container` | `force: true` deletes its objects too; without it a container that holds objects fails with `NotEmpty`. Returns `{ "Deleted": true }` |

### Objects

| Tool | Required | Notes |
|---|---|---|
| `pepperx_object_write` | `container`; `key` or `keyBase64` | A string from `dataBase64` and `contentType`, or a structured value from `value` (with optional `valueType`); plus `labels`, `tags`, `object`, `noOverwrite`, and at most one of `ttlSeconds`, `expiresUtc`, `noExpiry`. A string also takes `userMetadata` (the entries S3 returns as `x-amz-meta-*`) and `contentDisposition`, `contentEncoding`, `contentLanguage`, `cacheControl`, and `expiresHeader` (the `Expires` header, not the object's expiry); a structured value refuses them ([object attributes](#object-attributes)). The result of a string write includes `FileAttributes` |
| `pepperx_object_read` | `container`; `key` or `keyBase64` | A string returns its bytes as `DataBase64`, its `Etag` (the value S3 reports) and `FileAttributes` (object ID, mode, owner, group, link count, times, change counter), and its `UserMetadata` and content headers when set; a structured value returns its envelope in `Value`. `offset` and `count` page a structured value. `versionId` reads one version |
| `pepperx_object_read_metadata` | `container`; `key` or `keyBase64` | Metadata only, no payload. Includes `ValueType`, `Version`, `VersionId`, `IsLatest`, `IsDeleteMarker`, and for a string `FileAttributes`, and when set `UserMetadata`, `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl`, `ExpiresHeader`, `ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType`, and `PartCount`. `versionId` describes one version |
| `pepperx_object_update_metadata` | `container`; `key` or `keyBase64` | `labels`, `tags`, `object`. `versionId` updates one version: a noncurrent version takes `labels` and `tags` only |
| `pepperx_object_exists` | `container`; `key` or `keyBase64` | Returns `{ "Exists": true }` or `false` |
| `pepperx_object_delete` | `container`; `key` or `keyBase64` | Returns `{ Deleted, VersionId, IsDeleteMarker, DeleteMarkerCreated, DeleteMarkerVersionId, PromotedVersionId }`; a missing object is a tool error. In a versioned container it leaves a delete marker; `versionId` removes one version permanently |
| `pepperx_object_set_expiry` | `container`; `key` or `keyBase64` | `ttlSeconds` or `expiresUtc` to set (zero, negative, or past expires now), neither to clear; `condition`: `Always`, `IfNoExpiry`, `IfHasExpiry`, `IfGreater`, `IfLess` |
| `pepperx_object_versions` | `container` | One page of versions and delete markers: `key` or `keyBase64` (only that key), or `prefix` and `delimiter`; `keyMarker`, `versionIdMarker`, `maxResults` (1 to 1000) |
| `pepperx_object_restore_version` | `container`, `versionId`; `key` or `keyBase64` | Copies the version to a new current version. Returns `{ Key, SourceVersionId, VersionId }` |
| `pepperx_object_enumerate` | `container` | `prefix`, `labelsFilter`, `tagsFilter`, `maxResults`, `continuationToken`. One page of object metadata |

Every object tool that takes `key` also takes `keyBase64`, the key bytes in base64 (standard or URL-safe
alphabet), for a key that is not valid UTF-8; with both, they must name the same bytes. The schemas
require only `container` and declare `key` and `keyBase64` as string or `null`; a call with neither is a
tool error (`key or keyBase64 is required.`). The object tools refuse the empty key `""` with a tool error
(`Keys must be file paths, so the empty key is refused on every protocol.`); since 0.7.0 (F15)
`pepperx_command` refuses a write to it too, as RESP does. See
[binary keys and the empty key](#binary-keys-and-the-empty-key).

### Object attributes

User metadata and content headers are the per-object fields S3 clients set with `x-amz-meta-*` and
`Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`, and `Expires`. They
are the same fields over S3, REST, WebSockets, and MCP ([REST](REST_API.md#object-attributes-user-metadata-and-content-headers)):

```json
{ "container": "reports", "key": "2026/q4.csv", "dataBase64": "YSxiCjEsMgo=", "contentType": "text/csv",
  "userMetadata": { "source": "billing" }, "contentDisposition": "attachment; filename=\"q4.csv\"" }
```

Strings only: a structured value with any of them is a tool error, and nothing is written. Names are
stored lowercase, the `pepperx-` prefix is reserved, and user metadata is at most
`Storage.MaxUserMetadataBytes` (default 2048) bytes of names and values. Each version keeps its own,
and `pepperx_object_update_metadata` keeps them. A string write stores a full-object CRC64NVME of its
bytes, as an S3 `PutObject` does (`S3.DefaultChecksumAlgorithm`; `None` turns it off); the part layout
(`PartCount`) is set only by a multipart upload, over S3 or REST. Both are read from
`pepperx_object_read_metadata`. Over the limit is a `TooLarge` tool error; a reserved, malformed, or repeated
name, or a value with a control character, is a tool error with the message only.

### Data types

| Tool | Required | Notes |
|---|---|---|
| `pepperx_command` | `container`, `command` | One data-type command on one key: `key` (or `keyBase64`), `arguments`, `argumentEncoding` |
| `pepperx_transaction` | `container`, `commands` | Several commands atomically, like `MULTI`/`EXEC`, with optional `watch` |

### Search and admin

| Tool | Required | Notes |
|---|---|---|
| `pepperx_search` | | `containers`, `prefix`, `labelsFilter`, `tagsFilter`, `maxResults`, `continuationToken` |
| `pepperx_stats` | | Aggregate statistics, including `Mode`, `KeysByType`, and the `Memory`, `Snapshots`, and `Backups` sections |
| `pepperx_nodes` | | Controllers and liveness |

### Backups

| Tool | Required | Notes |
|---|---|---|
| `pepperx_backup_create` | | `name`, `container` (omit for all containers), `retentionDays`, `includeVersions` (keep every version and delete marker). Waits for the backup to complete |
| `pepperx_backup_list` | | `container`, `containers` (an array of at most 1000 names: only backups of those containers; more is a tool error), `maxResults` (1 to 1000, default 100), `continuationToken`. Newest first |
| `pepperx_backup_read` | `backupId` | State and progress |
| `pepperx_backup_delete` | `backupId` | Extents only this backup kept are reclaimed |
| `pepperx_backup_restore` | `backupId` | `targetContainer`, `sourceContainer`, `clearTarget` |

### Snapshots

| Tool | Required | Notes |
|---|---|---|
| `pepperx_snapshot_create` | `container` | `name` (1 to 128 letters, digits, `.`, `_`, or `-`, unique in the container; default `snap-<time>`), `description`, `retentionDays`, `expiresUtc` (ISO 8601; not with `retentionDays`). Returns the ready snapshot |
| `pepperx_snapshot_list` | | `container` (only that container's snapshots, including a deleted container's; omit for every container), `containers` (only these containers, at most 1000 names), `kind` (`Manual`, `Scheduled`, `Implicit`, `Safety`), `maxResults` (1 to 1000, default 100; outside that range is a tool error), `continuationToken`. Newest first |
| `pepperx_snapshot_read` | `container`, `snapshot` | State, instant (`AsOfUtc`), object and version counts, expiry, and exclusive bytes |
| `pepperx_snapshot_object_list` | `container`, `snapshot` | `prefix`, `includeVersions` (noncurrent versions and delete markers too; default `false`), `maxResults` (1 to 1000, default 100), `continuationToken`. Key order |
| `pepperx_snapshot_object_read` | `container`, `snapshot` | `key` or `keyBase64` (one is needed), `versionId`, `offset` and `count` (structured values) |
| `pepperx_snapshot_delete` | `container`, `snapshot` | Returns `{ Deleted: true }`. Payloads only this snapshot held are reclaimed |
| `pepperx_snapshot_restore` | `container`, `snapshot` | What to restore: `keys` or `keysBase64` (together at most 1000), `prefix`, or `all: true`. `targetContainer` (created when missing; omit for the snapshot's own container), `overwrite` (default `true`). Returns the counts; check `Succeeded` |
| `pepperx_snapshot_space` | `container` | `LiveBytes`, `SnapshotExclusiveBytes`, `SharedBytes`, `SnapshotCount` |
| `pepperx_snapshot_schedule_list` | `container` | `maxResults` (1 to 1000, default 100; outside that range is a tool error), `continuationToken`. By name |
| `pepperx_snapshot_schedule_read` | `container`, `schedule` | `schedule` is the schedule's name or `sch_` identifier |
| `pepperx_clone_create` | `container`, `name` | `snapshot` (clone that snapshot; omit to clone the container as it is now), `keepSnapshot` (without `snapshot`: keep the implicit snapshot; default `false`), `wait` (return once the copy has finished; default `false`). Returns the clone record |
| `pepperx_clone_read` | `container` | The clone record of a container made by a clone: `State` (`Copying`, `Ready`, `Failed`), progress, `Error`. A tool error (`NotFound`) for a container that is not a clone |
| `pepperx_container_lineage` | `container` | `{ ContainerName, ClonedFrom, Clones }` |

### Memory mode

| Tool | Required | Notes |
|---|---|---|
| `pepperx_memory_stats` | | The memory report; `Applicable: false` on a Durable controller |
| `pepperx_memory_top_keys` | | `count` (1 to 1000, default 20), `container`, `valueType`. Largest keys first |
| `pepperx_memory_update` | | `maxMemoryBytes`, `evictionPolicy`, `evictionSampleSize`. Refused on a Durable controller |

### Analytics

| Tool | Required | Notes |
|---|---|---|
| `pepperx_analytics` | `view` | Read-only. `view` is `series`, `breakdown`, `histogram`, `gauges`, `live`, `slowRequests`, `topKeys`, or `catalog`; the other arguments mirror the REST query parameters. See [Analytics](#analytics) |

### Storage

All four are read-only. See [Storage](#storage-1).

| Tool | Required | Notes |
|---|---|---|
| `pepperx_storage_health` | | No arguments. Is stored data safe: `Status` and a one-sentence `Summary`, with the numbers behind them |
| `pepperx_cluster` | | `role` (`Controller`, `StorageNode`), `maxResults`, `skip`, `continuationToken`. Controllers and storage nodes |
| `pepperx_storage_policy_list` | | `maxResults`, `skip`, `continuationToken`. Protection policies |
| `pepperx_storage_job_list` | | `kind` (`Repair`, `Drain`, `Reprotect`, `Rebalance`, `OrphanPurge`), `state` (`Queued`, `Running`, `Completed`, `Failed`, `Cancelled`), `maxResults`, `skip`, `continuationToken`. Newest first |

### Jobs

Background jobs of every kind, their schedules, and the controller's hosted loops. Four of them change things: `pepperx_job_cancel`,
`pepperx_job_retry`, `pepperx_job_schedule_update`, and `pepperx_job_schedule_run`. See [Jobs](#jobs-1).

| Tool | Required | Notes |
|---|---|---|
| `pepperx_job_list` | | `kind` (one of `pepperx_job_kinds`), `state` (`Queued`, `Running`, `Completed`, `Failed`, `Cancelled`), `container` (name), `parentJobId`, `scheduleId`, `maxResults`, `skip`, `continuationToken`. Newest first: open jobs, and finished ones for `Jobs.RetentionHours` |
| `pepperx_job_get` | `id` | One job: state, progress, payload, lease, `Error` |
| `pepperx_job_cancel` | `id` | Returns the job. A tool error (`Conflict`) for a kind that cannot be cancelled (`Rename` or `BackupDelete`, for example) or a job already `Completed` or `Cancelled` |
| `pepperx_job_retry` | `id` | Queues a `Failed` job again from its last committed batch and returns it. A tool error (`Conflict`) for a job that is not `Failed` |
| `pepperx_job_summary` | | No arguments. `Pending`, `Failed`, and `LagSeconds` (age of the oldest open job), and the same per kind |
| `pepperx_job_kinds` | | No arguments. The registry: each kind's unit, whether it can be cancelled or retried, its concurrency here, and `Storage` |
| `pepperx_job_schedule_list` | | No arguments. Every [schedule](JOBS.md#schedules): interval or cron, next and last run, and the last result |
| `pepperx_job_schedule_update` | `schedule` | `schedule` is the schedule's name or `jsc_` identifier. `enabled`, `intervalSeconds` (1 to 2592000), `cron` (five fields, UTC), `reset` (alone: back to the defaults its settings give). Give at least one; not `intervalSeconds` with `cron`. Returns the schedule |
| `pepperx_job_schedule_run` | `schedule` | Fires the schedule now (its next run stays) and returns the job it enqueued, or the run still open |
| `pepperx_liveness_list` | | No arguments. This controller's hosted loops that are not jobs (`jobs.scheduler`, `jobs.monitor`, `files.handle-lease`, ...): `State` (`Healthy`, `Degraded`, `Stalled`, `Stopped`), `SecondsSinceTick`, `LastError` |

### Files

By path, as an agent reasons in paths. See [File tools](#file-tools).

| Tool | Required | Notes |
|---|---|---|
| `pepperx_file_list` | `container` | `path` (a folder; `''` or omitted for the root), `prefix`, `includeAttributes` (default `true`), `maxResults` (1 to 1000, default 100), `continuationToken`. One folder, one page, in name byte order; a folder's attributes carry `EntryCount` |
| `pepperx_file_stat` | `container`, `path` | `followSymlinks` (default `false`). Kind, size, mode, owner, times, link count, object ID |
| `pepperx_file_read` | `container`, `path` | `offset` (default 0), `count` (default and at most `Mcp.MaxInlineBytes`), `encoding` (`auto`, `text`, `base64`; default `auto`). `Text` or `DataBase64`, plus `Eof` |
| `pepperx_file_write` | `container`, `path` | `text` or `dataBase64` (one of them, at most `Mcp.MaxInlineBytes`; `text: ""` writes an empty file), `offset` (write into the file instead of replacing it), `createParents`, `mode`. Committed before the answer; returns the file's attributes |
| `pepperx_file_delete` | `container`, `paths` | 1 to 1000 paths; a folder goes with everything in it. Answers when the delete has ended, or after 2 seconds with `State` `Running` and a `JobId`. `Failures` lists what was left and why |
| `pepperx_file_delete_read` | `container`, `jobId` | How far a delete is |
| `pepperx_file_delete_cancel` | `container`, `jobId` | Stops a delete; what is gone stays gone |
| `pepperx_file_hold_list` | | `kind` (`Open`, `Lock`), `protocol` (`Nfs`, `Smb`), `clientId`, `container`, `maxResults`, `continuationToken`. The files NFS and SMB clients have open and the ranges they have locked, the oldest first |
| `pepperx_file_hold_release` | `id` or `clientId` | `reason`. Releases one of them, or everything a client holds. Only for a client that is known to be gone: see [Open files and locks](REST_API.md#open-files-and-locks) |
| `pepperx_key_renames` | | `container`, `maxResults`, `continuationToken`. The keys the 0.7.0 upgrade renamed |

Objects carry `ExpiresUtc` in write results and metadata when they have an expiry, and an expired
object is reported as not found by every tool at once, as on the other protocols. See
[`REST_API.md`](REST_API.md#expiry) for the full expiry semantics.

`tools/list` returns exactly these 70 tools. `ping` is an MCP protocol method, not a tool, and answers
with an empty result (`{}`) on the handshake-era revisions; `2026-07-28` removed `ping`, so a stateless
`ping` gets `-32601`. Tools are invoked only through `tools/call`; sending a tool name as the
JSON-RPC method returns `-32601`.

Every tool publishes a full JSON Schema with per-argument descriptions, and the descriptions of the
data-type, stats, and memory tools explain the data types and the controller's mode (Durable or Memory), so
an agent can learn how to call them from `tools/list` alone. Prefer `pepperx_object_read_metadata`
over `pepperx_object_read` when you only need to know what an object is; it avoids pulling the payload
into the context window.

There are no tools for search indexes. Create, query, and drop them with `FT.*` commands through
`pepperx_command`; see [`SEARCH.md`](SEARCH.md).

---

## Structured values

Hashes, lists, sets, sorted sets, streams, JSON documents, the probabilistic types, time series, and
vector sets are read and written as their JSON envelope. The format and its rules are in
[`DATA_TYPES.md`](DATA_TYPES.md#envelopes-by-type).

### Reading

`pepperx_object_read` on a structured key returns:

```json
{
  "Key": "user:1",
  "ExtentId": "ext_...",
  "ValueType": "Hash",
  "Version": 7,
  "MemberCount": 2,
  "Truncated": false,
  "ExpiresUtc": null,
  "ContentType": "application/vnd.pepperx.value+json",
  "Value": { "Type": "Hash", "Encoding": "Utf8", "Count": 2, "Value": { "name": "Ada", "visits": "42" } }
}
```

`offset` and `count` page through the members. When the envelope is larger than `Mcp.MaxInlineBytes`
the call fails with a message giving the envelope size and member count, so the agent can read it a
page at a time. A string read returns `Key`, `ExtentId`, `SizeBytes`, `Sha256`, `ContentType`,
`ValueType` (`String`), `Version`, `VersionId`, `UserMetadata`, the five content header fields
(`ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl`, `ExpiresHeader`; `null`
when unset), and `DataBase64`. See
[`DATA_TYPES.md`](DATA_TYPES.md#reading-a-structured-value).

### Writing

`pepperx_object_write` with `value` writes a structured value, replacing whatever the key held, the
way Redis `SET` does. `value` can be the whole envelope as `pepperx_object_read` returned it:

```json
{ "container": "app", "key": "user:1",
  "value": { "Type": "Hash", "Value": { "name": "Ada", "visits": "42" } } }
```

or, with `valueType`, only its inner value:

```json
{ "container": "app", "key": "queue", "valueType": "List", "value": ["job-1", "job-2"] }
```

The `valueType` argument accepts `Hash`, `List`, `Set`, `SortedSet`, `Stream`, and `Json`. To write a
probabilistic type, time series, or vector set, send its whole envelope as `value` and leave
`valueType` out. The result is the write response with `ValueType`, `Version`, and `MemberCount`; an
envelope with no members deletes the key and the result has `Deleted: true`. Any write with
`dataBase64` stores a string, whatever its `contentType`. See
[`DATA_TYPES.md`](DATA_TYPES.md#writing-a-structured-value).

To change part of a structured value, use `pepperx_command` (`HSET`, `RPUSH`, `ZADD`, `JSON.SET`, ...)
instead of rewriting it.

---

## Commands and transactions

`pepperx_command` runs one command against one key, atomically, through the same engine RESP uses.
The container is created if it does not exist.

```json
{ "container": "app", "key": "user:1", "command": "HINCRBY", "arguments": ["visits", 1] }
```

returns `{ "Reply": 43 }`. The key goes in `key`, never in `arguments`, which hold the command's
remaining arguments in Redis order as JSON strings or numbers. Extra keys of multi-key commands
(`SMOVE`, `LMOVE`, `RENAME`, `ZUNIONSTORE`) are arguments and must be in the same container. Keyless
commands (`KEYS`, `SCAN`, `DBSIZE`, `RANDOMKEY`, `FLUSHDB`, `FT.*`, `TS.MGET`, `TS.MRANGE`,
`TS.MREVRANGE`, `TS.QUERYINDEX`) omit `key`. A subcommand is part of `command` (`"XGROUP CREATE"`).
With `"argumentEncoding": "Base64"`, every string argument is base64 of the bytes to send. A reply
holding bytes that are not UTF-8 adds `"ReplyEncoding": "Base64"`. The reply mapping is the table in
[`DATA_TYPES.md`](DATA_TYPES.md#reply-mapping).

`pepperx_transaction` runs several commands atomically and isolated:

```json
{ "container": "shop",
  "watch": [ { "key": "stock:42", "version": 17 } ],
  "commands": [
    { "key": "stock:42", "command": "DECRBY", "arguments": [1] },
    { "key": "orders", "command": "RPUSH", "arguments": ["order-981"] } ] }
```

It returns `{ "Executed": true, "Replies": [6, 12] }`, or `{ "Executed": false, "Replies": null }`
when a watched key changed and nothing ran. `version` comes from `pepperx_object_read` or
`pepperx_object_read_metadata`; `0` means the key did not exist. A runtime error in one command
appears in its place as `{ "Error": "..." }` and the others still run, as in Redis; a command that
does not parse cancels the whole transaction (`EXECABORT`). See
[`DATA_TYPES.md`](DATA_TYPES.md#transactions).

Blocking commands (`BLPOP` and the rest, and `XREAD`/`XREADGROUP` with `BLOCK`), pub/sub, connection,
server, and `MULTI`/`EXEC`/`WATCH` are refused with `CommandNotAllowed`.

Lua scripts and functions (`EVAL`, `EVALSHA`, `FCALL`, and their `_RO` forms) are refused too, unless the controller's
`Resp.Scripting.AllowOnMcp` is `true`. It is `false` by default and separate from the setting for REST and WebSockets: with it
on, an agent can write and run code against the stored data. Leave `key` out of a script call and put the script, the
number of keys, the keys, and the other arguments in `arguments`. The rest is as [on REST](REST_API.md#lua-scripts).
PepperX.Warden refuses scripts over MCP, whatever the controller allows.

### Binary keys and the empty key

Keys are byte strings, as in Redis, and follow the REST rules
([binary keys](REST_API.md#binary-keys-and-the-empty-key)):

- A key that is not valid UTF-8 goes in `keyBase64` instead of `key`, on the object tools, on
  `pepperx_command`, and in each `watch` and `commands` entry of `pepperx_transaction`. `key` and
  `keyBase64` that name different keys, or `keyBase64` that is not valid base64, fail with a tool error.
- Results that carry such a key have `Key` null and `KeyBase64` with its bytes.
- `"key": ""` on `pepperx_command` and `pepperx_transaction` names the empty key; an absent or null
  `key` means a keyless command. Keys must be file paths (F15), so a command that writes the empty key
  is refused (`InvalidKey`), and the object tools refuse `""` with a tool error.

```json
{ "container": "app", "keyBase64": "dXNlcjr/AA==", "command": "GET" }
```

---

## Backups

The backup tools are the MCP form of the backup routes; [`BACKUPS.md`](BACKUPS.md) explains what a
backup holds and what restoring does.

- `pepperx_backup_create` returns the completed backup record: `Id`, `Name`, `Scope`,
  `ContainerId`, `ContainerName`, `State` (`Creating`, `Completed`, `Failed`), `NodeId`,
  `CreatedUtc`, `CompletedUtc`, `ExpiresUtc`, `ObjectCount`, `TotalBytes`, `ExtentCount`,
  `PlannedObjects`, `ProcessedObjects`, `Progress`, `ExportLocation`, `Error`, and `LastUpdateUtc`.
  `retentionDays: 0` keeps it until deleted; omitted, `Backups.RetentionDays` applies.
- `pepperx_backup_restore` restores into the original containers, or into `targetContainer`
  (created when missing). For a backup of all containers holding several containers, `sourceContainer` picks
  one. `clearTarget: true` deletes every object in each restored container first. The result is
  `{ BackupId, ObjectsRestored, StructuredRestored, ExpiredSkipped, Failed, BytesRestored,
  Registered, Containers, Warnings, DurationMs }`.

A Memory-mode controller refuses every backup tool with a `NotSupportedInMode` error.

---

## Snapshots

The snapshot tools take, list, read, and delete snapshots, read a snapshot's objects in place, and restore objects
from one; the clone tools copy a snapshot or a container into a new container and read its progress and a container's
lineage; and the space and schedule tools read what snapshots take and what takes them. They are the MCP form of the
REST [snapshot routes](REST_API.md#snapshots-and-clones). `snapshot` is a snapshot's name or its `snp_` identifier,
under the container it was taken of.

Delete and restore are here because the backup tools have them (`pepperx_backup_delete`, `pepperx_backup_restore`).
Rollback and the schedule changes (`PUT` and `DELETE .../snapshot-schedules/{s}`) have no backup equivalent and stay
REST operations, so an agent cannot roll a container back or change what is kept through MCP.

- `pepperx_snapshot_create` waits for the capture and returns the snapshot record: `Id`, `ContainerId`,
  `ContainerName`, `Name`, `Description`, `State` (`Capturing`, `Ready`, `Failed`, `Deleting`), `Kind`,
  `NodeId`, `AsOfUtc`, `CompletedUtc`, `ExpiresUtc`, `ObjectCount`, `VersionCount`, `TotalBytes`,
  `ExclusiveBytes`, `ExclusiveBytesUtc`, `ScheduleId`, `CaptureStallMs`, `Error`, `CreatedUtc`, and
  `LastUpdateUtc`. With neither `retentionDays` nor `expiresUtc` it is kept until deleted.
- `pepperx_snapshot_object_list` returns a page of object records (`Key`, `SizeBytes`, `ValueType`, `Labels`,
  `Tags`, `ExpiresUtc`, `Version`, `VersionId`, `State`, `IsDeleteMarker`, and the rest of the record the REST
  listing returns). Objects whose expiry has passed are left out.
- `pepperx_snapshot_object_read` returns, for a string, `{ Key, SnapshotId, SizeBytes, Sha256, ContentType,
  ValueType, Version, VersionId, DataBase64 }`; a string larger than `Mcp.MaxInlineBytes` is a tool error (read
  it over REST). A structured value comes back as its envelope, as for `pepperx_object_read`. A `versionId` that
  names a delete marker is a tool error.

- `pepperx_snapshot_restore` restores nothing unless told what: name `keys`, `keysBase64`, or `prefix`, or set
  `all: true` to restore every object. It returns `{ SnapshotId, TargetContainer, KeysRestored, BytesRestored,
  NotFound, Skipped, ExpiredSkipped, Failed, Succeeded, Warnings, DurationMs }`.
- `pepperx_clone_create` returns the clone record (`ContainerName`, `SourceContainerName`, `SourceSnapshotId`,
  `ImplicitSnapshot`, `State`, `TotalObjects`, `CopiedObjects`, `PercentComplete`, `Error`, ...). Without `wait` it
  returns while `State` is `Copying`; poll `pepperx_clone_read` until it is `Ready` or `Failed`. With `wait`, a copy that
  fails is a `CloneFailed` tool error. A `name` that exists is a `Conflict` tool error.

An unknown snapshot fails with `SnapshotNotFound`, one that is not ready with `SnapshotNotReady`. Error messages are
the REST ones without the REST route some of them end with. Snapshots work in Memory mode too; they are lost when the
node restarts.

---

## Versioning

The versioning tools are the MCP form of the REST [versioning](REST_API.md#versioning) routes. A
container is `Unversioned` (the default; every object is version `null`), `Enabled` (an overwrite keeps
the previous version and a delete leaves a delete marker), or `Suspended`. Once versioned it cannot
return to `Unversioned`; `pepperx_container_set_versioning` accepts only `Enabled` and `Suspended`.
The model is described in [`VERSIONING.md`](VERSIONING.md).

| Task | Call |
|---|---|
| Turn versioning on | `pepperx_container_set_versioning` `{ "container": "docs", "state": "Enabled" }` |
| See a key's history | `pepperx_object_versions` `{ "container": "docs", "key": "report.txt" }` |
| Read an old version | `pepperx_object_read` `{ "container": "docs", "key": "report.txt", "versionId": "0mj2..." }` |
| Undo an overwrite or a delete | `pepperx_object_restore_version` `{ "container": "docs", "key": "report.txt", "versionId": "0mj2..." }` |
| Remove one version for good | `pepperx_object_delete` with `versionId` |
| Keep 30 days of history | `pepperx_container_set_retention` `{ "container": "docs", "noncurrentVersionExpirationDays": 30 }` |

`pepperx_object_versions` returns `Prefix`, `Delimiter`, `KeyMarker`, `VersionIdMarker`,
`NextKeyMarker`, `NextVersionIdMarker`, `MaxResults`, `IsTruncated`, `CommonPrefixes`, and `Versions`,
newest first within a key; each version has `Key`, `VersionId`, `IsLatest`, `IsDeleteMarker`,
`SizeBytes`, `Etag`, `Sha256`, `ContentType`, `ValueType`, `VersionSequence`, `CreatedUtc`, and
`NoncurrentSinceUtc`. For the next
page pass `NextKeyMarker` and `NextVersionIdMarker` as `keyMarker` and `versionIdMarker`.

Structured values keep every version as strings do ([how](VERSIONING.md#structured-values-keep-every-version)).
`pepperx_object_read` with the `versionId` of a structured version returns `ValueType` and its envelope in
`Value`, exactly as a read of the current value does, and `pepperx_object_restore_version` makes it current again.

`versionId` is a version ID from a listing or a write result, or `"null"` for the null version. An
unknown one is a `NoSuchVersion` error; a delete marker's version ID on `pepperx_object_read` or
`pepperx_object_restore_version` is a `MethodNotAllowed` error, as it has no content.

---

## Memory mode

`pepperx_memory_stats` returns the memory report of a Memory-mode controller: `MaxMemoryBytes`,
`UsedBytes`, `EntryBytes`, `StagedBytes`, `UsedMemoryRssBytes`, `BytesByType`, `KeysByType`,
`EvictionPolicy`, `EvictionSampleSize`, `MaxObjectBytes`, the active-expiry settings, `LockStripes`,
per-container `Containers`, request-history counts, and the eviction, expiry, out-of-memory, and
keyspace hit and miss counters. `pepperx_memory_top_keys` returns `{ Applicable, Mode, KeysScanned,
Keys }`, each key with `Container`, `Key`, `ValueType`, `AccountedBytes`, `MemberCount`, `ExpiresUtc`,
and `IdleSeconds`.

`pepperx_memory_update` changes the limit (`maxMemoryBytes`: `0` for 75% of available memory, or 16
MiB to 1 TiB), the policy (`evictionPolicy`: `noeviction`, `allkeys-lru`, `allkeys-lfu`,
`allkeys-random`, `volatile-lru`, `volatile-lfu`, `volatile-random`, `volatile-ttl`), or the sample
size (`evictionSampleSize`, 1 to 64) at once, saves the change to the settings file, and returns the
memory report. The active-expiry settings are not exposed here; change them over REST or WebSockets.

On a Durable controller the two reports return `Applicable: false` and `pepperx_memory_update` fails with
`NotSupportedInMode`. See [`MEMORY_MODE.md`](MEMORY_MODE.md#configuration).

---

## Analytics

`pepperx_analytics` reads the controller's built-in analytics: request counts, errors, throughput, latency
(time to first byte and total), gauges, slow requests, and top keys, for every protocol. Its
`Result` is the body the matching REST route returns
(`GET /v1.0/admin/analytics/{view}`); what the fields mean is in [`ANALYTICS.md`](ANALYTICS.md).

| Argument | Views | Notes |
|---|---|---|
| `view` | | Required. `series`, `breakdown`, `histogram`, `gauges`, `live`, `slowRequests`, `topKeys`, `catalog` |
| `range` | windowed views | `hour`, `day` (default), `week`, `month` |
| `fromUtc`, `toUtc` | windowed views | A custom window instead of `range` |
| `bucketMinutes` | windowed views | 1, 15, 60, or 360 |
| `protocol` | windowed views | `Rest`, `S3`, `Resp`, `Websocket`, `McpHttp`, `McpTcp`, `Nfs`, `Smb`, comma-separated |
| `operation`, `container`, `node`, `statusClass` | windowed views | Filters |
| `excludeStatus` | windowed views | Status codes to leave out, comma-separated (`404`) |
| `containers` | every view | Only these containers: an array of at most 1000 names (more is a `BadRequest` tool error); names that match no container are skipped, so a list of unknown names answers empty. `live` narrows its upload list and `catalog` its container list. Some groupings and filters cannot be combined with it; see [`ANALYTICS.md`](ANALYTICS.md#restricting-to-a-set-of-containers) |
| `groupBy`, `top` | `series`, `breakdown`, `gauges` | `groupBy`: `none`, `protocol`, `operation`, `container`, `node`, `statusClass`, `commandFamily`, `statusCode`, `client`, `errorKind`, `scriptCommand`, or (gauges) `valueType`. Groups past `top` (1 to 50, default 8) merge into `(other)` |
| `latency`, `excludeBlocking` | `series`, `breakdown` | `ttfb` or `total` (default); blocking RESP commands are left out of latency by default |
| `metric` | `series`, `gauges` | `requests`, `errors`, `latency`, `throughput`; or gauge names for `gauges` |
| `orderBy`, `limit` | `breakdown`, `slowRequests`, `topKeys` | `orderBy` (breakdown): `count`, `errors`, `errorRate`, `p99`, `bytes`. `limit`: 1 to 1000 rows |
| `measure` | `histogram` | `ttfb`, `total`, `requestBytes`, `responseBytes` |
| `maxUploads` | `live` | 1 to 100, default 20 |

```json
{ "name": "pepperx_analytics", "arguments": { "view": "breakdown", "groupBy": "operation", "orderBy": "p99", "range": "day" } }
```

The schema has `additionalProperties: false`, and the description explains each view, the ranges,
what time to first byte means on each protocol, and that keys appear only while
`Analytics.CaptureKeys` is on, so an agent can use the tool from `tools/list` alone. There is no reset
tool; clearing analytics is REST only. MCP calls are themselves recorded, as protocol `McpHttp` or
`McpTcp` with the tool name as the operation.

---

## Storage

Four tools let an agent see how safe the stored data is, and why. None of them changes anything: draining, retiring, policies, purging,
and rebalancing are done over [REST](REST_API.md#storage) or [WebSockets](WEBSOCKETS_API.md#storage-administration).

Start with `pepperx_storage_health`. `Status` is `Healthy`, `Degraded`, `AtRisk`, or `Unavailable`, and `Summary` explains it in one sentence
to pass on as it is. When it is not `Healthy`, `pepperx_cluster` with `role` `StorageNode` shows which storage node is down, and
`pepperx_storage_job_list` with `state` `Running` shows whether repair is moving.

```json
{ "name": "pepperx_storage_job_list", "arguments": { "kind": "Repair", "state": "Running", "maxResults": 20 } }
```

The results have the shapes of [`REST_API.md`](REST_API.md#storage), one page at a time as described under [Paging](#paging). All four
work on a Memory-mode controller too and describe its one in-process storage node.

---

## Jobs

Ten tools show and steer background jobs of every kind: `Rename` (a folder rename's rewrite of the stored keys under it), `DeferredDelete`
(an object unlinked while open, freed once no handle holds it), backups, restores, clones, deletes, compaction, cleanup, and retention
([every kind](JOBS.md#kinds)), and the storage kinds (`Repair`, `Drain`, `Reprotect`, `Rebalance`, `OrphanPurge`). They are the MCP form of the REST [jobs](REST_API.md#jobs) routes, with the
same results, and work in Durable and Memory mode (a Memory-mode controller renames synchronously, so it has no `Rename` jobs).

Start with `pepperx_job_summary`. `Pending` counts open jobs, `LagSeconds` is the age of the oldest, and a `Failed` count above zero means
a job stopped after repeated errors; `pepperx_job_list` with `state` `Failed` shows its `Error`, and `pepperx_job_retry` queues it again.
A folder rename moves the folder at once and leaves a `Rename` job behind: names are correct on every protocol while it runs, so an open
job is not a fault ([STORAGE.md](STORAGE.md#folder-renames-and-rename-jobs)).

```json
{ "name": "pepperx_job_list", "arguments": { "kind": "Rename", "state": "Failed" } }
{ "name": "pepperx_job_retry", "arguments": { "id": "job_mxw2b7q1_Hc0uT4mZp2s" } }
```

Schedules enqueue recurring jobs once for the cluster. `pepperx_job_schedule_update` changes one by name or `jsc_` identifier:
`intervalSeconds` and `cron` replace each other, and `reset` alone returns it to its settings.

```json
{ "name": "pepperx_job_schedule_update", "arguments": { "schedule": "expiry-sweep", "cron": "30 2 * * *" } }
{ "name": "pepperx_job_schedule_run", "arguments": { "schedule": "expiry-sweep" } }
```

An unknown job or schedule is a tool error (`NotFound`). A cancel of a kind that cannot be cancelled or of a finished job, and a retry
of a job that is not `Failed`, are tool errors (`Conflict`); a storage job follows the [storage job](REST_API.md#storage-jobs) rules. A bad
filter, cron expression, or interval is a tool error (`BadRequest`). `pepperx_liveness_list` answers for the controller that serves the
call.

---

## File tools

Every container is also a folder tree ([FILESYSTEM_API.md](FILESYSTEM_API.md)), and these tools walk it by path:
`pepperx_file_list` for one folder at a time, `pepperx_file_stat` for one path, `pepperx_file_read` for bytes,
`pepperx_file_write` for small files, and `pepperx_file_delete` for files and whole folders. Nothing renames.

```json
{ "name": "pepperx_file_list", "arguments": { "container": "shop", "path": "reports/2026", "maxResults": 50 } }
{ "name": "pepperx_file_read", "arguments": { "container": "shop", "path": "reports/2026/q1.csv", "offset": 0, "count": 4096 } }
{ "name": "pepperx_file_write", "arguments": { "container": "shop", "path": "notes/todo.txt", "text": "buy milk", "createParents": true } }
{ "name": "pepperx_file_delete", "arguments": { "container": "shop", "paths": ["reports/2025", "notes/old.txt"] } }
```

`pepperx_file_read` follows links and answers `Text` when the bytes are valid UTF-8 (with `encoding` `auto` or `text`) and
`DataBase64` otherwise, with `Eof` true when the read reached the end; read a larger file in pieces by raising `offset`. A
folder or a structured value is a tool error. `pepperx_file_write` without `offset` replaces the whole file; with
`offset` it writes those bytes into the file and keeps the rest. A missing folder is a tool error unless `createParents`
is true. `pepperx_file_delete` asks nothing before it deletes a folder with its content;
[Deleting folders and many files](FILESYSTEM_API.md#deleting-folders-and-many-files) says what a caller sees while it runs, when it is
stopped, and when a name cannot be deleted. `pepperx_key_renames` answers the rows of [`GET /v1.0/admin/key-renames`](REST_API.md#key-renames); Memory
mode lists none.

---

## Arguments and results

### Argument names are camelCase

The published schemas declare camelCase (`dataBase64`, `labelsFilter`, `noOverwrite`, `valueType`)
and arguments are validated against them. An argument the schema does not declare (a typo, the
wrong casing, or a filter the tool does not support) is rejected before the tool runs, with a tool
error (`isError: true`) naming the argument (`... has unexpected property 'labelsFilter'`), so the
model can read the message and correct the call. A missing required argument, a value of the wrong
type, and a non-string tag value are rejected the same way. Either way the call fails instead of
running with part of its input ignored.

This follows MCP 2025-11-25 and 2026-07-28, the newest revisions the server negotiates, which list
input validation errors among tool execution errors. It applies whatever revision a session
negotiated (2025-06-18 and earlier listed invalid arguments as protocol errors).

### Filters are conjunctive

`labelsFilter: ["metric","cpu"]` matches objects carrying both labels, and `tagsFilter` requires
every listed pair to match. There is no "any of"; issue separate calls and merge if you need it.

### Paging

The enumerate, list, and search tools return one page at a time. When `EndOfResults` is `false`,
pass the returned `ContinuationToken` back as `continuationToken`, with the same filters, to fetch the
next page. Enumeration results carry `ValueType` for every key; the MCP tools have no value-type
filter (REST and WebSockets do).

### Results are structured

Tool results carry the same JSON shapes the REST API returns, with PascalCase property names and
enums as their names (`"ValueType": "Hash"`), so [`REST_API.md`](REST_API.md) documents the fields.
`pepperx_object_read` additionally returns `DataBase64` for a string, or `Value` for a structured
value. The result is a text content block holding the JSON; sessions on `2025-06-18` or later also get it
as `structuredContent`.

---

## Limits

`Mcp.MaxInlineBytes` (8 MiB by default, 1 KiB to 64 MiB) caps what `pepperx_object_read` will return,
for a string payload and for a structured value's envelope. A larger string returns a tool error
(`Object exceeds the MCP inline limit; read it via the REST API.`); a larger envelope returns a tool error
giving its size and member count and asking you to page it with `offset` and `count`. Base64 or JSON of
tens of megabytes would fill an agent's context window long before it strained the server.

`Mcp.MaxInlineBytes` does not apply to writes: `pepperx_object_write` accepts a payload larger than it
(and the object then cannot be read back over MCP). A string write is capped by `Storage.MaxObjectBytes`
(its user metadata by `Storage.MaxUserMetadataBytes`), and a structured write by
`Storage.MaxStructuredWriteBytes`.

---

## Errors

Tool failures come back as MCP tool errors (a result with `isError: true` and a text explanation),
not as JSON-RPC protocol errors:

```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "result": {
    "content": [{ "type": "text", "text": "Object not found." }],
    "isError": true
  }
}
```

An agent should see a failed tool call as something it can react to and retry differently, not as a
transport fault. Genuine protocol problems do return JSON-RPC errors: an unknown method (a tool name sent
as the method included) is `-32601`, an unknown tool or `tools/call` without a `name` is `-32602`, and a
request before `initialize` on a handshake-era session is `-32600`. Arguments that violate a tool's schema
are tool errors, as described under [Argument names are camelCase](#argument-names-are-camelcase).

When the failure carries a PepperX error code, the text starts with it, as `<Error>: <message>`
(`NotFound: Container 'zzz' was not found.`); some failures carry only the message (`Object not found.`,
`Container not found.`). Beyond `NotFound`, `Conflict`, and `TooLarge`, the codes an agent is likely to meet:

| Code | When |
|---|---|
| `CommandError` | A command returned a Redis error; the message is the Redis text (`CommandError: WRONGTYPE Operation against a key holding the wrong kind of value`), or a transaction was cancelled with `EXECABORT` |
| `CommandNotAllowed` | The command cannot run through `pepperx_command` or `pepperx_transaction` |
| `InvalidValueEnvelope` | A structured write's envelope is malformed; the message names the problem and its JSON path |
| `StorageUnavailable` | Too few storage nodes could be reached to read the data, or to write it safely. Try again later |
| `InsufficientStorage` | No volume has room for the write; or, in Memory mode, the write would exceed the memory limit and nothing can be evicted |
| `NotSupportedInMode` | A backup tool on a Memory-mode controller, or `pepperx_memory_update` on a Durable controller |
| `InvalidVersioningTransition` | A versioned container was asked to return to `Unversioned` |
| `NoSuchVersion` | The key has no version with the `versionId` given |
| `MethodNotAllowed` | `versionId` names a delete marker, which has no content |
| `InvalidKey` | The key cannot be a file path (an empty part, a leading `/`, a `.` or `..` part, a NUL byte, a part over 255 bytes, a folder that is a file or the reverse, or content under a key ending in `/`); the message says why. See [File-path errors](REST_API.md#file-path-errors) |
| `NameCaseConflict` | A case-insensitive container already holds a name that differs only in case |

An envelope larger than `Storage.MaxStructuredWriteBytes`, or user metadata over
`Storage.MaxUserMetadataBytes`, fails with `TooLarge`. The empty key on an object tool, `key` and
`keyBase64` naming different keys, invalid `keyBase64`, and user metadata or content headers on a
structured value are tool errors with the message only (no code prefix).

---

## Through Warden

PepperX.Warden ([`WARDEN.md`](WARDEN.md)) serves the HTTP transport on its MCP data port (8003 by default), in
front of the PepperX controllers, for many tenants at once. The paths (`POST /mcp`, `GET /mcp`, `DELETE /mcp`,
`POST /rpc`, `GET /events`), the tools, their arguments, and their results are the ones in this file. Any other
path is refused (`403`). MCP over TCP is covered in [MCP over TCP through Warden](#mcp-over-tcp-through-warden)
below. What changes:

**Every request is authenticated.** Send a session token (`Authorization: Bearer ...` or `x-token`, from
`POST /v1.0/token` on Warden's REST port), or a credential's `x-access-key` with `x-secret-key` (TLS only unless
`security.allowSecretsWithoutTls` is set), on every request, including `initialize` and the event stream. A request
without them is `401` with `WWW-Authenticate: Bearer` and JSON-RPC error `-32040`. Credential headers are removed
before the request reaches a controller. A system administrator calling tenant tools sends `x-tenant-guid` (for
example `default`, the tenant Warden creates on first run, whose `example` container holds `hello.txt`).

```json
{
  "mcpServers": {
    "pepperx": {
      "type": "http",
      "url": "http://warden.example:8003/mcp",
      "headers": { "Authorization": "Bearer <token>" }
    }
  }
}
```

**Sessions belong to whoever opened them.** The `MCP-Session-Id` a controller issues at `initialize` is bound to your
principal and tenant (table `mcpsessions`, shared by every Warden replica). Presenting it as anyone else, from
another tenant, or after it lapsed is `404` with `-32001`, so the client starts a new session; the attempt is
audited. A binding lives `dataPlane.mcpProtocol.sessionTtlSeconds` (3600) without use and is removed by
`DELETE /mcp`. The stateless `2026-07-28` revision needs no session: each request stands alone.

**Container names are your tenant's own.** Tenant A's `images` and tenant B's `images` are different containers;
neither tenant can name, list, search, back up, or see analytics for the other's. `container` arguments (and
`containers`, `sourceContainer`, `targetContainer`) are rewritten to the controller's names, and results, the JSON text
block, `structuredContent`, and error messages are rewritten back. Container `Id` and object `ContainerId` values are Warden's (`wct_...`).
Results of `pepperx_command`, `pepperx_transaction`, and `pepperx_object_read` are your data and pass as stored;
only their errors are rewritten.

**Every tool call is authorized.** Each tool needs a permission on the container it names: `pepperx_object_read`
needs `Object:Read`, `pepperx_object_write` needs `Object:Update`, `pepperx_container_create` needs
`Container:Create`, the file tools `pepperx_file_list`, `pepperx_file_stat`, and `pepperx_file_read` need
`Object:Read`, `pepperx_file_write` needs `Object:Update`, and `pepperx_file_delete`, `pepperx_file_delete_read`, and
`pepperx_file_delete_cancel` need `Object:Delete`, `pepperx_key_renames`, `pepperx_file_hold_list`, and
`pepperx_file_hold_release` are for system administrators, and
so on. `pepperx_command` and `pepperx_transaction` are classified from their arguments,
command by command, with PepperX's command catalog (`GET` needs `Object:Read`, `SET` needs `Object:Update`, `DEL`
needs `Object:Delete`); a command Warden does not know is refused. A command write to a container that does not
exist creates it, as on PepperX. A denial is JSON-RPC error `-32041` whose `data` is Warden's authorization failure
body (the operation, the resource, and the reason), with an audit record. A container your tenant does not have is a
tool error (`NotFound: The container does not exist.`). Warden needs `tools/call` to carry both `name` and an
`arguments` object (`{}` when the tool takes none); without either it is `-32602`.

**`tools/list` shows only what you could call.** Tools no grant of yours could ever permit are removed, and the
system administrator tools (`pepperx_stats`, `pepperx_nodes`, `pepperx_memory_*`, `pepperx_cluster`,
`pepperx_storage_*`, `pepperx_job_*`, `pepperx_liveness_list`) appear only for system administrators. A principal with no role sees an empty list.

**Lists and searches are narrowed.** `pepperx_container_list` and `pepperx_container_enumerate` are answered by
Warden from its own records (counts and sizes come from the controller) and show only containers you can read; they take
`prefix`, `names`, `maxResults`, and `continuationToken`. `pepperx_container_create` and `pepperx_container_delete`
go through Warden's container namespace. `pepperx_search` searches only the containers you can read: no
`containers` means all of them, and a search that selects none (none named are readable, or you can read none) is
`-32041`. `pepperx_analytics` takes `container` and `containers` the same way, with one difference: when you name
none and can read none (a tenant with no containers yet), a caller with the tenant's `Analytics:Read` gets the
controller's empty answer rather than `-32041`. Naming only containers you cannot read is still `-32041`, and an unknown
`view` is `-32041`. Because Warden always sends the controller a container filter, the per-container limits of
[`containers`](ANALYTICS.md#restricting-to-a-set-of-containers) apply: `breakdown` needs `groupBy` of `protocol`,
`container`, or `node` (its default, `operation`, is a `BadRequest` tool error). The controller-wide views (`gauges`,
`live`, `catalog`) are for system administrators. `pepperx_backup_list` takes `container` and `containers` and shows
only backups of containers you can read backups for, and the backup tools by ID check the backup's container. The
snapshot and clone tools follow the rules of their REST routes ([WARDEN.md](WARDEN.md#snapshots-and-clones)):
`pepperx_clone_create` creates the new container in your tenant, and `pepperx_snapshot_restore` creates a
`targetContainer` that does not exist there.

**Unknown methods and tools are refused.** Warden forwards `initialize`, `ping`, `server/discover`, `tools/list`,
`tools/call` for PepperX's tools, and the `notifications/initialized` and `notifications/cancelled` notifications.
Any other method (`prompts/list`, `warden/authenticate` on HTTP) is `-32601`, an unknown tool is `-32602`, a
malformed message is `-32600`, and a body that is not JSON is `400` with `-32700`; each refusal is audited. A path
other than the five above is `403` with `-32041`. On the stateless revision, `Mcp-Method` and `Mcp-Name` must
match the body (`-32600` otherwise).

**Batches** (revisions before `2025-06-18`) are checked message by message: the messages Warden allows go to the
controller together, and the reply array holds the controller's replies and Warden's refusals, one per request, in any order.

**Event streams.** `GET /mcp` (and `GET /events`) open only with your own session. Each server-sent event is
rewritten like a result, and an event that names a container you cannot read is dropped.

**Limits.** A JSON-RPC body is at most `dataPlane.mcpProtocol.decisionBodyLimitBytes` (16 MiB by default, up to
128 MiB; over it is `413` with `-32043`) and must carry a `Content-Length` (`411` otherwise). Because
`pepperx_object_write` sends the payload in base64, that bounds MCP writes through Warden at about three quarters of
the limit (12 MiB by default). Bodies being inspected count against `dataPlane.hookBufferBudgetBytes` (1 GiB); a body
that does not fit while it is spent is `503` with `Retry-After: 1`. A reply is
held to rewrite it up to `dataPlane.mcpProtocol.responseBufferLimitBytes` (32 MiB by default, up to 128 MiB); a larger
one is `502` rather than
relayed unrewritten. A reply the controller sends as a server-sent event stream (a tool call that outlasts the controller's
keep-alive interval, or one that reports progress) is relayed as a stream: each reply event is rewritten like a JSON
reply, keep-alive comments and progress notifications pass, and Warden's own replies to the rest of a batch arrive
as the last events. One event is at most the same limit. Keep PepperX's `Mcp.MaxInlineBytes` under a
third of that limit, since an object read carries the payload twice.

**Affinity.** Warden learns which controller issued a session from the `MCP-Session-Id` response header and sends the
session's requests there for `dataPlane.mcpProtocol.affinityTtlSeconds` (300) after its last use. With
`sharedState.enabled` (the default), the learned route is kept in the `wx-system-state` container, so every replica
routes the session to the same controller and a session can move between replicas freely; its binding is in the shared
database. Each replica restarts the route's lifetime at most once every quarter of it. Without shared state, each
replica learns on its own. Affinity is routing, not access control (bindings decide who may use a session), so it
fails open: while the store is unreachable, a replica keeps routing the sessions it served itself from memory and
balances the rest, and a session sent to a controller that does not hold it answers `404` (`-32001`) so the client starts
a new one. A replica that briefly sees the session's controller as unhealthy balances that request but keeps the route. When a session ends (`DELETE /mcp`), its binding lapses, or Warden cannot bind it, Warden forgets its route on every replica sharing the store.

**CORS.** Warden answers `OPTIONS` preflights itself and applies its management port's CORS policy
(`management.corsOrigins`, read live) to the preflight, to every answer it builds itself, and to every reply it
forwards from a controller, whose own CORS headers are replaced: `*` allows any origin, a listed origin is echoed back with
`Vary: Origin`, and any other origin gets no CORS headers. `MCP-Session-Id` and `WWW-Authenticate` are exposed to
scripts.

| Code | HTTP | When |
|---|---|---|
| `-32001` | 404 | The session is unknown, lapsed, or not yours |
| `-32040` | 401 | Authentication is missing or failed |
| `-32041` | 200 | The operation is not permitted; `data` is the authorization failure body |
| `-32042` | 200 or 400 | A system administrator must name the tenant with `x-tenant-guid` |
| `-32043` | 413, 411 | The body is too large, or has no `Content-Length` |
| `-32601`, `-32602`, `-32600`, `-32700` | 200 or 400 | Unknown method, unknown tool or bad arguments, invalid message, not JSON |

### MCP over TCP through Warden

Warden also serves the TCP transport on its MCP over TCP port (8004 by default). The framing is PepperX's: a
`Content-Length: N\r\n\r\n` header before each message, or newline-delimited JSON, chosen by the first byte the
client sends (`{` or `[` starts newline-delimited JSON) and used for every reply. Only `Content-Length` and
`Content-Type` headers are accepted, so anything else (an HTTP request, for example) closes the connection.
Everything above about tenants, container names, authorization, `tools/list`, lists, searches, refusals, and
batches applies message by message. What differs:

**Authenticate first.** TCP has no headers, so the first request must be `warden/authenticate`, which Warden answers
itself. Send a session token, or a credential's access and secret key (TLS only unless
`security.allowSecretsWithoutTls` is set). A system administrator names a tenant with `tenantGuid`. Email and
password are not accepted, and any other parameter is refused (`-32602`).

```json
{"jsonrpc":"2.0","id":1,"method":"warden/authenticate","params":{"token":"<token>"}}
{"jsonrpc":"2.0","id":1,"method":"warden/authenticate","params":{"accessKey":"<access key>","secretKey":"<secret key>"}}
```

The reply is `{"authenticated":true,"tenantGuid":"...","principalType":"credential","isAdmin":false}`. A failure is
`-32040` with `data.status` (`401`, `400`, or `429` with `data.retryAfterSeconds`) and is audited; the connection stays
open for another attempt. Before authenticating, every other request is `-32040` and notifications are dropped;
nothing reaches a controller. `warden/authenticate` cannot be batched, and once a connection has authenticated it cannot
change principal (`-32600`): open a new connection. A connection that has not authenticated within 30 seconds is
closed.

**One connection, one controller session.** After authenticating, Warden opens one connection to a controller (with a PROXY v2
header, so the controller sees the client's address), and the client sends `initialize` and the rest as usual. The
connection is the session: there is no `MCP-Session-Id`. Request IDs must be unique among requests still in flight
(`-32600` otherwise).

**Keepalive pings pass through.** The controller's `ping` requests reach the client and the client's answers reach the
controller, so [Keepalive pings](#keepalive-pings) apply unchanged. A notification from the controller that names a container you
cannot read is dropped.

**Batches** come back as one array: the controller's replies and Warden's refusals together.

**Revocation.** When your session token is revoked, your user or credential is disabled or deleted, or your tenant
is disabled, Warden writes `{"jsonrpc":"2.0","id":null,"error":{"code":-32040,"message":"Warden closed the
connection: its session or credential is no longer valid."}}` and closes the connection.

**Limits.** A message is at most `dataPlane.mcpProtocol.decisionBodyLimitBytes` (16 MiB by default; over it is `-32043` with a
`null` ID and the connection closes), and a controller message at most `dataPlane.mcpProtocol.responseBufferLimitBytes`
(32 MiB; over it is `-32603` and the connection closes). Each connection is one request history entry, with its
message and denial counts.

---

## See also

- [`REST_API.md`](REST_API.md): result shapes and the complete surface
- [`DATA_TYPES.md`](DATA_TYPES.md): envelopes, the command interface, and reply mapping
- [`BACKUPS.md`](BACKUPS.md) · [`MEMORY_MODE.md`](MEMORY_MODE.md) · [`SEARCH.md`](SEARCH.md)
- [`S3_API.md`](S3_API.md) · [`RESP_API.md`](RESP_API.md) · [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md)
