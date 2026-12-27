# PepperX Analytics

PepperX records every request it serves, on every protocol, into small per-minute rollups and keeps
them in four tiers so you can look back an hour, a day, a week, or a month. The dashboard's
**Analytics** page draws them; the same data is available over REST, WebSockets, MCP, and the three
SDKs. Analytics needs no telemetry stack: a single Memory controller with nothing else running has it.

What you get:

- Requests, errors, and throughput per protocol and per operation (a REST route, an S3 operation, a
  RESP command, a WebSocket operation, an MCP tool).
- Latency split into time to first byte and total time, with p50, p95, p99, p99.9, average, and
  maximum.
- Request and response size distributions.
- Gauges sampled over time: connections, multipart uploads, capacity, container and object counts,
  keyspace and cache counters.
- Hot spots: top containers, the most requested keys, slow requests, and client names.

Analytics is on by default (`Analytics.Enabled`), and keys are captured by default
(`Analytics.CaptureKeys`); both can be turned off. Request history keeps its own routes and storage
and is the first tab of the Analytics page.

This document describes PepperX 0.7.0, which is alpha software.

---

## Contents

- [What is recorded](#what-is-recorded)
- [Time to first byte, per protocol](#time-to-first-byte-per-protocol)
- [Tiers, retention, and resolution](#tiers-retention-and-resolution)
- [Percentiles and their accuracy](#percentiles-and-their-accuracy)
- [Gauges](#gauges)
- [Memory mode and Durable mode](#memory-mode-and-durable-mode)
- [Clusters](#clusters)
- [Privacy](#privacy)
- [Settings](#settings)
- [REST API](#rest-api)
- [WebSockets and MCP](#websockets-and-mcp)
- [SDKs](#sdks)
- [Analytics and Grafana](#analytics-and-grafana)
- [Request history](#request-history)
- [Overhead](#overhead)
- [Troubleshooting](#troubleshooting)

---

## What is recorded

Each request produces one record: protocol, operation, status class, container (when known), start
time, first-byte time, end time, bytes in, and bytes out. Records are not stored one by one. They are
added to per-minute accumulators keyed by protocol, operation, and status class, which hold counts,
byte totals, and histograms of time to first byte, total time, request size, and response size. A
second, smaller accumulator per container and protocol holds counts, errors, bytes, and total time.

**Protocols:** `Rest`, `S3`, `Resp`, `Websocket`, `McpHttp`, `McpTcp`, `Nfs`, `Smb`.

**Operations** come from fixed tables, so their number stays small:

| Protocol | Operation name | Example |
|---|---|---|
| REST | Method and route template | `GET /v1.0/containers/{container}/object` |
| S3 | S3 operation | `ObjectRead`, `UploadPart` |
| RESP | Command name, with subcommands as Redis's `commandstats` writes them; `(unknown)` for anything not in the command table | `HGET`, `CONFIG\|GET` |
| WebSockets | Operation name | `ObjectWrite`, `Command` |
| MCP | Tool name | `pepperx_object_read` |
| NFS | Procedure or operation, the same for every version: `GETATTR`, `LOOKUP`, `READ`, `WRITE`, `COMMIT`, `CREATE`, `REMOVE`, `RENAME`, `READDIR`, `SETATTR`, `OPEN`, `CLOSE`, `LOCK`, `LOCKT`, `LOCKU`, ... | `READ` |
| SMB | Command: `TREE_CONNECT`, `CREATE`, `CLOSE`, `READ`, `WRITE`, `FLUSH`, `QUERY_INFO`, `SET_INFO`, `QUERY_DIRECTORY`, `LOCK`, `IOCTL`; `DELETE` for a file or folder removed on close | `CREATE` |

NFS and SMB record what reaches PepperX: OpenNFS and OpenCIFS answer some requests themselves (session setup, NFSv4
`SEQUENCE`, SMB `NEGOTIATE`), and an SMB lock refused because another SMB client holds the range never leaves OpenCIFS. The
libraries' own metrics have those; see [`TELEMETRY.md`](TELEMETRY.md#nfs-and-smb). An SMB `LOCK` is timed as its write to
the shared state store.

**Status classes** (NFS and SMB map their errors to the HTTP column: a missing file is 404, a refused caller 403, a lock or
share conflict 409, an unexpected error 500; an NFS `LOOKUP` that finds no name is an answer, so it is a success):

| Class | HTTP (REST, S3) | RESP | WebSockets, MCP |
|---|---|---|---|
| `Success` | Below 400 | Any reply that is not an error, including nil | No error |
| `ClientError` | 400 to 499 | Any error reply not listed below (`WRONGTYPE`, `ERR syntax error`, ...) | The mapped `StatusCode` is 400 to 499 |
| `ServerError` | 500 and up, including `503 SlowDown` and `507` | `-OOM`, and replies built from an unexpected server exception | 500 and up, or an unexpected exception |

A `404` on an object read is a client error, as in HTTP. The Errors tab can hide `404`s.

**Conditional reads.** An S3 `GetObject` or `HeadObject` answered `304 Not Modified` (a matching `If-None-Match` or
an unmodified `If-Modified-Since`, see [`S3_API.md`](S3_API.md#conditional-reads)) is a success with no error kind,
and counts with `pepperx.status=ok` in the `pepperx.s3.operations` telemetry metric. One answered
`412 PreconditionFailed` is a client error with the error kind `PreconditionFailed`, and a conditional write that lost
a race, `409 ConditionalRequestConflict`, a client error with that error kind. All three appear in the status code
distribution (`groupBy=statusCode`) as `304`, `412`, and `409`, which is where a `304` is told apart from other
successes: the stored status classes stay `Success`, `ClientError`, and `ServerError`. The telemetry counter
`pepperx.s3.requests` gives `304` its own class, `not_modified`, and `pepperx.s3.conditional_requests` counts every
conditional outcome (see S3 outcomes in [`TELEMETRY.md`](TELEMETRY.md)). REST `GET` and `HEAD` of an object answer
the same conditions
([`REST_API.md`](REST_API.md#conditional-reads)) and are recorded the same way: a `304` is a success, a `412` a
client error with the error kind `PreconditionFailed`.

**Part reads.** An S3 `GetObject` or `HeadObject` with `partNumber` (see
[`S3_API.md`](S3_API.md#reading-by-part)) is recorded as `ObjectReadPart` or `ObjectExistsPart`. A part answered
`206` is a success; a part number past the object's last part is `416`, a client error with the error kind
`InvalidPartNumber`.

**Integrity and refusals.** A checksum or `Content-MD5` that does not match the body is a client error with the error
kind `BadDigest`; a malformed one is `InvalidRequest` (a flexible checksum) or `InvalidDigest` (`Content-MD5`). A
request refused for a header PepperX cannot honor is a client error (or `501`, a server error by status) with its
error kind: `InvalidStorageClass`, `NotImplemented` (SSE-C, KMS, `AES256` on a controller that does not attest to
encryption at rest, object lock, website redirect), `InvalidArgument` (an unknown encryption method),
`AccessControlListNotSupported` (an ACL header), or `AccessDenied` (an expected bucket owner that does not match). Analytics do not say
which checksum algorithm or header family was involved; the `pepperx.s3.checksums` and `pepperx.s3.refused_headers`
telemetry counters do.

**Versioning operations.** Object versioning (see [`S3_API.md`](S3_API.md) and [`REST_API.md`](REST_API.md))
adds these operation names. Version-aware reads, writes, and deletes (a `versionId` on an object route, an S3
`?versionId=`) keep the name of the operation they modify (`ObjectRead`, `GET /v1.0/containers/{container}/object`).

| Protocol | Operations |
|---|---|
| S3 | `GetBucketVersioning`, `PutBucketVersioning`, `ListObjectVersions`, `GetBucketLifecycleConfiguration`, `PutBucketLifecycleConfiguration`, `DeleteBucketLifecycle` |
| REST | `GET` and `PUT /v1.0/containers/{container}/versioning`, `GET` and `PUT /v1.0/containers/{container}/retention`, `GET /v1.0/containers/{container}/versions`, `POST /v1.0/containers/{container}/versions/enumerate`, `POST /v1.0/containers/{container}/object/restore` |
| WebSockets | `ContainerVersioningRead`, `ContainerVersioningUpdate`, `ContainerRetentionRead`, `ContainerRetentionUpdate`, `ObjectVersionList`, `ObjectVersionRestore` |
| MCP | `pepperx_container_set_versioning`, `pepperx_container_set_retention`, `pepperx_object_versions`, `pepperx_object_restore_version` |

The S3 error kinds they add are `NoSuchVersion` (no such version of the key), `MethodNotAllowed` (a `GET` or
`HEAD` of a delete marker by version ID), and `IllegalVersioningConfigurationException` (a versioned bucket cannot
return to unversioned). REST, WebSockets, and MCP answer the same cases with `NoSuchVersion` (404),
`MethodNotAllowed` (405), and `InvalidVersioningTransition` (400). REST records the `Error` of its JSON error body as
the error kind (`groupBy=errorKind&protocol=rest`), so these appear there; WebSockets and MCP have no error-kind
breakdown, so they appear only as client errors and in the status code distribution.

**ACL and ownership operations.** S3 also records `GetBucketAcl`, `PutBucketAcl`, `GetObjectAcl`, `PutObjectAcl`,
`GetBucketOwnershipControls`, and `PutBucketOwnershipControls` ([`S3_API.md`](S3_API.md#acls-and-object-ownership)),
with the error kind `AccessControlListNotSupported` for an ACL a bucket refuses. The same refusal on `PutObject`,
`CopyObject`, `CreateMultipartUpload`, or `CreateBucket` happens before the operation runs; it is recorded under the
operation's own name (`ObjectWrite`, `ObjectCopy`, `CreateMultipartUpload`, `BucketWrite`) with the error kind
`AccessControlListNotSupported`. Any request refused before its operation runs is recorded under the name the
operation would have had, and an operation PepperX does not implement under S3Server's request type
(`BucketDeleteAcl`). `PostObject` (browser POST uploads) is recorded under that name.

**Not recorded:**

- Request and response bodies and headers. Analytics never stores either.
- Paths matching `Analytics.ExcludePaths`. The default, `["/v1.0/admin/analytics*"]`, keeps the
  Analytics page from measuring itself. Request history still captures those paths.
- `OPTIONS` requests.
- Pub/sub messages, keyspace notifications, and WebSocket event deliveries. They are pushes, not
  requests. `SUBSCRIBE` and the WebSocket `Subscribe` operation themselves are counted.
- MCP requests that Voltaic refuses before the tool handler runs (schema validation failures).

**Blocking commands are counted but kept out of latency.** RESP commands in the `@blocking` category
(`BLPOP`, `BRPOP`, `XREAD BLOCK`, `WAIT`, and the rest) include the time they spent waiting, which is
not latency. By default (`excludeBlocking=true`) they count toward requests and errors but not toward
latency percentiles. Pass `excludeBlocking=false` to include them.

---

## Time to first byte, per protocol

Every request has three timestamps, all taken on the server with `Stopwatch.GetTimestamp()`. Time to
first byte (TTFB) runs from the start to the first byte; total time runs from the start to the end.

| Protocol | Start | First byte | End | Bytes in / out |
|---|---|---|---|---|
| REST | Request line and headers parsed | Status line and headers handed to the socket | The handler's send has returned | `Content-Length` of the request / bytes of the response |
| S3 | Same as REST | Same as REST | Same as REST; this includes sending the object body on a GET | Same as REST |
| RESP | The command was parsed off the socket | The reply was appended to the connection's output buffer | The flush that carried the reply was handed to the socket; commands pipelined into one flush share its end time | Argument bytes / reply bytes |
| WebSockets | The message arrived | The response was serialized and the send began | The send returned | Message length / UTF-8 bytes sent |
| MCP (HTTP and TCP) | The request was received, or the tool handler started when the request cannot be matched | The tool handler finished | The response was sent, when it can be matched to the call | Request and response sizes when the transport reports them |

What this means in practice:

- **RESP and WebSockets have no headers**, so "first byte" means "the reply is ready to send". With
  RESP pipelining, the gap between TTFB and total is the time to fill and flush the batch.
- **MCP cannot observe a first byte separately.** The MCP library serializes the reply after the
  handler returns, so TTFB is handler completion. When the send cannot be matched to the call, total
  time equals TTFB and the breakdown row says `TotalMeasured: false`. When sizes are not reported,
  they are 0 and the row says `BytesMeasured: false`.
- **Nothing includes the network or the client.** These are server-side durations. A client will
  always see more.

---

## Tiers, retention, and resolution

A flusher drains the recorder every `Analytics.FlushIntervalSeconds` (default 15) and adds what it
drained to the open bucket of all four tiers at once, so a minute bucket and the hour bucket that
contains it can never disagree.

| Tier | Serves | Points per range | Default retention | Setting |
|---|---|---|---|---|
| 1 minute (`Minute`) | `range=hour`, and custom windows under 6 hours | 60 | 26 hours | `Analytics.MinuteRetentionHours` (1 to 168) |
| 15 minutes (`QuarterHour`) | `range=day` | 96 | 8 days | `Analytics.QuarterHourRetentionDays` (1 to 90) |
| 60 minutes (`Hour`) | `range=week` | 168 | 35 days | `Analytics.HourRetentionDays` (1 to 400) |
| 360 minutes (`SixHour`) | `range=month`, and longer custom windows | 120 | 90 days | `Analytics.SixHourRetentionDays` (1 to 3,650) |

- **Buckets are aligned to UTC.** A six-hour bucket starts at 00:00, 06:00, 12:00, or 18:00 UTC. The
  `FromUtc` and `ToUtc` in a response are the aligned bounds.
- **Past a month.** `range` stops at `month`. For longer windows send `fromUtc` and `toUtc`; the
  dashboards' "Last 90 days" sends the last 90 days with `bucketMinutes=360`.
- **A custom window** (`fromUtc` and `toUtc`) gets the smallest bucket of 1, 15, 60, or 360 minutes
  that gives at most 360 points, raised to the next tier when the window starts before the finer
  tier's retention. `bucketMinutes` overrides the choice; a window that would return more than 1,000
  points is refused with `400`.
- **Every bucket is present.** An empty bucket comes back as zeros, so a chart needs no gap filling.
  The last bucket carries `Open: true` while it is still filling.
- **`Partial: true`** means some data may be missing: a live controller's last flush is older than two flush
  intervals, or the window starts before the tier's retention.
- **The data lags by at most one flush interval.** The open bucket is read from the recorder, so a
  request shows up within `FlushIntervalSeconds`.

---

## Percentiles and their accuracy

Latency is kept as a log-linear histogram over microseconds: 16 sub-buckets per power of two, linear
below 16 microseconds, capped at 2^37 microseconds (about 38 hours), 560 buckets in all. Reported
percentiles use the midpoint of the bucket they fall in, so a percentile is within 3.2% of the exact
value (at most 1/32 relative error). The average and the maximum are exact: the histogram keeps an
exact sum and maximum beside the buckets.

Merging two histograms adds their buckets, so merging minutes into an hour, or controllers into a cluster,
gives exactly the histogram of all the requests together. A p99 over a week is the p99 of that week's
requests, not an average of daily p99s.

Request and response sizes use power-of-two buckets from 0 to 2^40 bytes. Size percentiles
(`RequestBytesP95`, `ResponseBytesP95`) are within a factor of two; size averages are exact.

The `histogram` route returns the distribution itself, which shows what percentiles hide, such as a
fast path and a slow path in one operation.

---

## Gauges

A sampler reads existing counters every `Analytics.SampleIntervalSeconds` (default 60) and folds each
reading into the open bucket of every tier as last, minimum, maximum, sum, and count. Nothing new runs
on a request path.

| Gauge | Dimension | Scope | Mode |
|---|---|---|---|
| `Connections` | protocol | controller | both |
| `ConnectionsPeak`, `ConnectionsOpened`, `ConnectionsClosed` | protocol | controller | both; counted on connect and disconnect, so the peak is exact |
| `WebsocketSubscriptions` | | controller | both |
| `MultipartUploadsActive`, `MultipartStagedBytes` | container | cluster | both |
| `MultipartInitiated`, `MultipartCompleted`, `MultipartAborted`, `MultipartExpired` | | controller | both |
| `ContainerCount`, `ObjectCount` | | cluster | both |
| `ContainerObjects`, `ContainerBytes` | container (top `MaxContainers` by bytes, the rest as `(other)`) | cluster | both |
| `ContainerNoncurrentVersions`, `ContainerNoncurrentBytes`, `ContainerDeleteMarkers` | container (the same top `MaxContainers`); sampled only for containers that hold noncurrent versions or delete markers, with one zero reading after the last one goes | cluster | both |
| `KeysByType` | value type | cluster | both |
| `DiskTotalBytes`, `DiskFreeBytes`: what clients can store under the default protection policy, over all storage nodes | | cluster | Durable |
| `DatabaseBytes` | | cluster | Durable |
| `MemoryLimitBytes`, `MemoryUsedBytes`, `MemoryRssBytes` | | controller | Memory |
| `KeyspaceHits`, `KeyspaceMisses`, `EvictedKeys`, `ExpiredKeys`, `ExpiredFields`, `OomRejections` | | controller | Memory; stored as the change per interval |
| `CacheHits`, `CacheMisses`, `CacheEvictions` | container | controller | Durable; stored as the change per interval |
| `ExpirySwept`, `ExpiredOnRead` | | controller | both; stored as the change per interval |

A gauge point with `SampleCount: 0` had no reading in that bucket. That is a gap, not a zero, and the
dashboard draws it as one.

Capacity gauges carry a `Projection`: a least-squares growth rate over the window
(`GrowthBytesPerDay`) and the date the volume or limit would fill (`ProjectedFullUtc`), which is null
when usage is flat or shrinking.

---

## Memory mode and Durable mode

| | Memory mode | Durable mode |
|---|---|---|
| Where rollups live | Process memory (`MemoryAnalyticsStore`) | PostgreSQL tables, one row set per controller |
| Bound | `Analytics.MemoryMaxBytes`, default 64 MiB (1 MiB to 4 GiB) | Retention only |
| When the bound is reached | The oldest 1-minute buckets go first, then 15-minute, then hour, then six-hour, so long ranges survive longest | Not applicable |
| Counted against `MaxMemoryBytes` | No. Analytics can never cause an eviction or an `OOM` refusal | Not applicable |
| Reported as | `AnalyticsBytes` and `AnalyticsMaxBytes` in `GET /v1.0/admin/memory`, beside the request-history counts; `StoredBytes` and `MaxBytes` in the catalog | `StoredBytes` in the catalog |
| Restart | Lost, like the data | Kept. A controller reads back its own open buckets on start, so a restart mid-hour neither drops nor double counts |
| Pruning | By the bound and by retention | The `analytics-retention` schedule deletes each tier's buckets past its retention, and slow requests past `SlowRequestRetentionDays` |

Sizing in Memory mode: 50 active series at about 350 bytes a row is about 27 MB for 26 hours of
1-minute buckets, and the coarser tiers add under 10 MB. The default 64 MiB covers a typical controller.
`StoredBytes` against `MaxBytes` in the catalog shows how close a controller is.

The Durable tables (`analytics_rollups`, `analytics_container_rollups`, `analytics_samples`,
`analytics_dimension_counts`, `analytics_slow_requests`, `analytics_top_keys`) are part of database
migration 7.

---

## Clusters

In Durable mode every controller writes only its own rows, and a query reads every controller's rows and merges
them. Because histograms merge exactly, the cluster p99 is the p99 of every request on every controller.

- `node=<id>` limits a query to one controller; `groupBy=node` splits it per controller, which is the quickest way
  to see whether two controllers behind a load balancer behave alike.
- Each response lists `Nodes`: every controller that contributed, with `LastFlushUtc` (its newest 1-minute
  bucket) and `IsAlive` (from the cluster heartbeat). A dead controller's data stays in the results until
  its buckets age out.
- **Cluster-scope gauges** (database size, container and object counts, multipart uploads) are
  sampled by one controller only: the live controller with the lowest id. If it stops, the next takes over within
  one heartbeat interval.
- **Disk gauges are for the whole cluster**: what clients can store over all storage nodes, after copies or parity. They are
  not kept per controller, so the capacity tab shows one series.
- The `live` route reports this controller's connection counts read now, plus the other controllers' latest
  samples. It makes no call to other controllers.

Memory mode is a single node, so none of this applies there.

---

## Privacy

Analytics stores no request or response bodies and no headers.

**Keys are captured by default** (`Analytics.CaptureKeys`, default `true`). Captured keys appear in
three places: top keys, slow requests, and the multipart uploads of the `live` route. Turning
`CaptureKeys` off removes keys from every analytics output and stops storing them; the top-keys route
then answers `Applicable: false` with no keys. Keys can be customer data (user ids, email addresses
in key names), so decide deliberately on controllers that hold such data.

- Top keys are counted on a sample: one request in `Analytics.KeySampleRate` (default 100) is fed to a
  Space-Saving sketch per container that tracks `Analytics.TopKeysPerContainer` keys (default 32).
  `EstimatedCount` is scaled by the sample rate, and `ErrorBound` is the most it can overstate the
  true count.
- Keys follow the binary key rule of the other JSON outputs: a text key is in `Key`; a key that is not
  valid text has `Key: null` and its bytes in `KeyBase64`. The empty key is `"Key": ""`.
- **Client names** (RESP `CLIENT SETINFO lib-name`, the product token of an HTTP `User-Agent`, the MCP
  client name) are captured while `Analytics.CaptureClients` is on (default `true`).

`DELETE /v1.0/admin/analytics?confirm=true` removes everything analytics has stored, including keys.

---

## Settings

All settings are in the `Analytics` block of `pepperx.json`. Most apply at once.

| Setting | Default | Range | Applies |
|---|---|---|---|
| `Enabled` | `true` | | At once |
| `FlushIntervalSeconds` | `15` | 5 to 60 | At once |
| `SampleIntervalSeconds` | `60` | 10 to 3,600 | At once |
| `MinuteRetentionHours` | `26` | 1 to 168 | Next prune |
| `QuarterHourRetentionDays` | `8` | 1 to 90 | Next prune |
| `HourRetentionDays` | `35` | 1 to 400 | Next prune |
| `SixHourRetentionDays` | `90` | 1 to 3,650 | Next prune |
| `MemoryMaxBytes` | `67108864` (64 MiB) | 1 MiB to 4 GiB | At once; Memory mode only |
| `MaxSeries` | `2000` | 100 to 100,000 | New series only |
| `MaxContainers` | `500` | 10 to 100,000 | New containers only |
| `RecorderStripes` | `0` (one per core, at most 8) | 0, or 1 to 64 rounded to a power of two | Next start |
| `ExcludePaths` | `["/v1.0/admin/analytics*"]` | Path globs, as `RequestHistory.ExcludeBodyPaths` | At once |
| `SlowRequestThresholdMs` | `100` | 1 to 600,000 | At once |
| `SlowRequestMaxPerMinute` | `60` | 0 to 10,000 (0 turns slow requests off) | At once |
| `SlowRequestRetentionDays` | `7` | 1 to 90; Memory mode keeps at most 1,000 entries | At once |
| `CaptureKeys` | `true` | | At once |
| `KeySampleRate` | `100` (one in 100) | 1 to 1,000,000 | At once |
| `TopKeysPerContainer` | `32` | 8 to 1,024 | At once |
| `CaptureClients` | `true` | | At once |

```json
{
  "Analytics": {
    "Enabled": true,
    "CaptureKeys": false,
    "SlowRequestThresholdMs": 250
  }
}
```

**On a running controller** use `PUT /v1.0/admin/settings` with the flat names (`AnalyticsEnabled`,
`AnalyticsFlushIntervalSeconds`, ... `AnalyticsCaptureClients`). The response names what applied
(`Analytics.CaptureKeys` in `AppliedLive`) and what waits for a restart (`Analytics.RecorderStripes` in
`RestartRequired`). `GET /v1.0/admin/settings` returns the block as `Analytics`.

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/admin/settings \
  -H 'Content-Type: application/json' \
  -d '{ "AnalyticsCaptureKeys": false, "AnalyticsSlowRequestThresholdMs": 250 }'
```

**Environment override:** `PEPPERX_ANALYTICS_ENABLED=false` turns recording off at start, whatever
the file says.

Turning `Enabled` off stops recording at once. The routes keep answering from what is stored, and the
catalog reports `Enabled: false`.

---

## REST API

Every route is under `/v1.0/admin/analytics`, answers in both modes, and uses PascalCase JSON like the
rest of the API. The OpenAPI document (`/openapi.json`) lists them under the **Analytics** tag. As with
everything else in PepperX, there is no authentication.

| Route | Returns |
|---|---|
| `GET /v1.0/admin/analytics/series` | A time series of requests, errors, latency, or throughput |
| `GET /v1.0/admin/analytics/breakdown` | Totals per group |
| `GET /v1.0/admin/analytics/histogram` | A latency or size distribution |
| `GET /v1.0/admin/analytics/gauges` | Sampled gauges over time |
| `GET /v1.0/admin/analytics/live` | Connections, clients, uploads, and capacity now |
| `GET /v1.0/admin/analytics/slow-requests` | Recent slow requests |
| `GET /v1.0/admin/analytics/top-keys` | The most requested keys |
| `GET /v1.0/admin/analytics/catalog` | What analytics holds, and its settings |
| `DELETE /v1.0/admin/analytics?confirm=true` | Clears analytics |

### Common parameters

| Parameter | Values | Notes |
|---|---|---|
| `range` | `hour`, `day`, `week`, `month` | Default `day`. Picks the tier |
| `fromUtc`, `toUtc` | ISO-8601 | A custom window instead of `range`; both together with `range` is `400` |
| `bucketMinutes` | `1`, `15`, `60`, `360` | Override the bucket, checked against the window and retention |
| `protocol` | `Rest`, `S3`, `Resp`, `Websocket`, `McpHttp`, `McpTcp`, `Nfs`, `Smb` | Comma-separated |
| `operation` | Operation names | Comma-separated; case-insensitive for RESP commands |
| `container` | Container name | |
| `containers` | Container names, comma-separated, at most 1000 | Only these containers; see [Restricting to a set of containers](#restricting-to-a-set-of-containers) |
| `node` | Controller id | Durable mode |
| `statusClass` | `Success`, `ClientError`, `ServerError` | |
| `excludeStatus` | Status codes from 400 to 599, comma-separated | Left out before aggregation, so charts and totals agree; for example `excludeStatus=404` |
| `groupBy` | `none`, `protocol`, `operation`, `container`, `node`, `statusClass`, `commandFamily`, `statusCode`, `client`, `errorKind`, `scriptCommand` | `commandFamily` groups RESP commands by data type (`@string`, `@hash`, ...); `errorKind` groups by RESP error prefix (`WRONGTYPE`), S3 error code (`NoSuchKey`), and the `Error` of a REST error body (`PreconditionFailed`). Gauges take their own set (see below) |
| `top` | 1 to 50, default 8 | Groups past `top` (by request count) merge into `(other)`, so groups always add up to the total |
| `latency` | `ttfb`, `total` | Default `total` |
| `excludeBlocking` | `true`, `false` | Default `true` |

The `slow-requests` and `top-keys` routes take the `protocol`, `operation`, `container`, and `node`
filters. The `gauges` route takes only `container` and `node`; `protocol` or `operation` there is a
`400` (group by protocol instead).

### Restricting to a set of containers

`containers` restricts a view to a list of containers in one call: up to 1000 names, comma-separated
on REST, or an array (or a comma-joined string) over WebSockets and MCP. More than 1000 names is a
`400`. A name that matches no container is skipped, so a list of unknown names returns an empty
view rather than an error. With `container` as well, both apply.

| View | What `containers` restricts |
|---|---|
| `series`, `breakdown`, `histogram` | Counts, bytes, and total time come from the per-container rollups of those containers |
| `gauges` | The per-container gauges (`MultipartUploadsActive`, `MultipartStagedBytes`, `ContainerObjects`, `ContainerBytes`, `CacheHits`, `CacheMisses`, `CacheEvictions`); controller and cluster gauges are unchanged |
| `slow-requests` | Entries against those containers; `limit` counts only them |
| `top-keys` | Keys of those containers |
| `live` | The multipart upload list and `MultipartUploadCount`; connections and capacity are controller-wide |
| `catalog` | `Containers` lists only those containers; the other fields are unchanged |

Per-container rollups keep counts per protocol, not per operation or status code, so with
`containers` the `operation` filter (except on `slow-requests`), `excludeStatus`, `groupBy` of
`operation`, `commandFamily`, `statusClass`, `statusCode`, `client`, `errorKind`, or `scriptCommand`, and a histogram
`measure` other than `total` are refused with `400`. `breakdown` therefore needs `groupBy` of
`protocol`, `container`, or `node` with `containers`. A list that matches no existing container is
the exception: the answer is empty whatever else the query asks, which is what a gateway scoping a
tenant with no containers yet (Warden) sends. The single `container` filter has the same limits
(except `excludeStatus`): the `operation` filter, those groupings, and a histogram `measure` other
than `total` are a `400` rather than a controller-wide answer. In Durable mode the filter is applied in the
SQL that reads the rollups.

Both dashboards follow these rules. With a container scope (the container filter in the PepperX
dashboard, or a tenant selected in the PepperX.Warden dashboard, which sends the tenant's containers
on every query), the charts that need controller-wide figures (RESP command families, the "by API" tables,
the size and first-byte histograms, the status code, error kind, and client tables, and the "hide 404"
toggle) say "Not kept per container" without asking the controller.

Through Warden, analytics is narrowed to the caller's permitted containers. A caller with tenant-level
analytics read in a tenant that has no containers gets the controller's empty answer (`200`), not a `403`;
`403` is for a caller without that permission, or one naming only containers it cannot read.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/breakdown?range=day&groupBy=container&containers=orders,users'
```

Every response from the windowed routes (`series`, `breakdown`, `histogram`, `gauges`,
`slow-requests`, `top-keys`, `catalog`) also carries:

```json
{
  "Mode": "Durable",
  "FromUtc": "2026-12-05T11:00:00Z",
  "ToUtc": "2026-12-06T11:00:00Z",
  "BucketSeconds": 900,
  "BucketMinutes": 15,
  "Resolution": "QuarterHour",
  "Partial": false,
  "Nodes": [
    { "Id": "node-a", "NodeId": "node-a", "Name": "host-a", "LastFlushUtc": "2026-12-06T10:59:00Z",
      "Live": true, "IsAlive": true }
  ]
}
```

`BucketSeconds` is the bucket width; `BucketMinutes` is the same width in minutes, kept for clients
written against the first draft. In `Nodes`, `Id` and `NodeId` are the same value, as are `Live` and
`IsAlive`. The `live` route is not windowed: it carries `Mode`, `Nodes`, and `AsOfUtc` instead.

### `GET /v1.0/admin/analytics/series`

`metric` is `requests`, `errors`, `latency`, or `throughput`.

```bash
# Requests per protocol over the last hour
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/series?metric=requests&range=hour&groupBy=protocol'

# p50 to p99.9 time to first byte of RESP GET over the last week
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/series?metric=latency&range=week&latency=ttfb&protocol=Resp&operation=GET'

# A custom window
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/series?metric=errors&fromUtc=2026-12-06T08:00:00Z&toUtc=2026-12-06T10:00:00Z'
```

```json
{
  "Metric": "Requests",
  "Latency": "Total",
  "GroupBy": "Protocol",
  "Totals": {
    "Count": 12345, "ErrorRate": 0.0123, "PeakRequestsPerSecond": 41.5,
    "PeakBucketStartUtc": "2026-12-06T10:58:00Z", "BytesIn": 1048576, "BytesOut": 8388608,
    "TtfbAverageMs": 0.42, "TtfbP50Ms": 0.31, "TtfbP95Ms": 1.12, "TtfbP99Ms": 2.4, "TtfbP999Ms": 9.8,
    "TotalAverageMs": 0.55, "TotalP50Ms": 0.4, "TotalP95Ms": 1.5, "TotalP99Ms": 3.1, "TotalP999Ms": 12.6,
    "TotalMaxMs": 48.2
  },
  "Series": [
    {
      "Name": "Resp", "Value": "Resp", "Protocol": "Resp", "Operation": null, "ContainerId": null,
      "ContainerName": null, "NodeId": null, "StatusClass": null,
      "TotalMeasured": true, "BytesMeasured": true,
      "Points": [
        { "BucketStartUtc": "2026-12-06T10:58:00Z", "Count": 2400, "SuccessCount": 2390,
          "ClientErrorCount": 10, "ServerErrorCount": 0, "ErrorRate": 0.0042, "RequestsPerSecond": 40,
          "BytesIn": 40960, "BytesOut": 163840, "BytesInPerSecond": 682.67, "BytesOutPerSecond": 2730.67,
          "Open": false }
      ]
    }
  ]
}
```

Fields of a series are set only when the request grouped by them; `Value` is the group's value as
text. Every point has `AverageMs`, `P50Ms`, `P95Ms`, `P99Ms`, `P999Ms`, and `MaxMs`; they are filled
with `metric=latency` (null when `Count` is 0) and null otherwise. The last point has `Open: true`
while its bucket is still filling.

### `GET /v1.0/admin/analytics/breakdown`

Totals per group. `groupBy` defaults to `operation`; `orderBy` is `count` (default), `errors`,
`errorRate`, `p99`, or `bytes`; `limit` caps the rows (default 50). Rows past `limit` are dropped, not
merged into `(other)`, so `SharePercent` (of `TotalCount`) adds up to 100 only when no row was cut.

```bash
# The slowest operations of the day
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/breakdown?groupBy=operation&orderBy=p99&range=day'

# Status codes and RESP error kinds
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/breakdown?groupBy=statusCode&range=day'
```

```json
{
  "GroupBy": "Operation",
  "OrderBy": "P99",
  "TotalCount": 12345,
  "Rows": [
    {
      "Value": "GET", "Protocol": "Resp", "Operation": "GET", "ContainerId": null, "ContainerName": null,
      "NodeId": null, "StatusClass": null,
      "Count": 8000, "SharePercent": 64.8, "SuccessCount": 8000, "ClientErrorCount": 0,
      "ServerErrorCount": 0, "ErrorRate": 0,
      "BytesIn": 120000, "BytesOut": 900000,
      "RequestBytesAverage": 15, "RequestBytesP95": 16, "ResponseBytesAverage": 112.5, "ResponseBytesP95": 256,
      "Ttfb": { "AverageMs": 0.21, "P50Ms": 0.18, "P95Ms": 0.5, "P99Ms": 0.9, "P999Ms": 2.0, "MaxMs": 7.5 },
      "Total": { "AverageMs": 0.3, "P50Ms": 0.25, "P95Ms": 0.7, "P99Ms": 1.3, "P999Ms": 3.1, "MaxMs": 9.0 },
      "TotalMeasured": true, "BytesMeasured": true
    }
  ]
}
```

`groupBy=statusCode` (HTTP status codes), `groupBy=errorKind` (RESP error prefixes such as
`WRONGTYPE` and S3 error codes such as `NoSuchKey`), and `groupBy=client` fill `Value`, `Count`,
`SharePercent`, and the success and error counts; the byte and latency fields are zero or null. They
keep at most 64 status values and 32 clients per bucket.

### `GET /v1.0/admin/analytics/histogram`

`measure` is `ttfb`, `total`, `requestBytes`, or `responseBytes`. At most 120 bins; adjacent empty
bins are merged. `Unit` is `ms` or `bytes`.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/histogram?measure=total&protocol=Rest&range=day'
```

```json
{
  "Measure": "Total", "Unit": "ms", "Count": 1003,
  "Bins": [
    { "LowerBound": 0.256, "UpperBound": 0.272, "Count": 900 },
    { "LowerBound": 0.272, "UpperBound": 4.096, "Count": 0 },
    { "LowerBound": 4.096, "UpperBound": 4.352, "Count": 100 }
  ]
}
```

### `GET /v1.0/admin/analytics/gauges`

`metric` is one or more gauge names, comma-separated and matched case-insensitively (see
[Gauges](#gauges)); `groupBy` is `none`, `protocol`, `container`, `node`, or `valueType`. The
`container` filter narrows only the gauges with a container dimension (`MultipartUploadsActive`,
`MultipartStagedBytes`, `ContainerObjects`, `ContainerBytes`, `ContainerNoncurrentVersions`,
`ContainerNoncurrentBytes`, `ContainerDeleteMarkers`, `CacheHits`, `CacheMisses`, `CacheEvictions`); the others
ignore it.

```bash
# Connections per protocol over the last hour
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/gauges?metric=Connections,ConnectionsPeak&groupBy=protocol&range=hour'

# Database growth over the month, with a projection
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/gauges?metric=DatabaseBytes&range=month'
```

```json
{
  "Series": [
    {
      "Metric": "DatabaseBytes", "Dimension": "", "ContainerId": null, "ContainerName": null,
      "NodeId": null,
      "Projection": { "Metric": "DatabaseBytes", "GrowthBytesPerDay": 10485760.5,
        "ProjectedFullUtc": "2027-03-01T00:00:00Z", "Confidence": 0.93 },
      "Points": [
        { "BucketStartUtc": "2026-12-06T00:00:00Z", "Last": 536870912, "Min": 530000000,
          "Max": 536870912, "Average": 533000000, "Sum": 191880000000, "SampleCount": 360 }
      ]
    }
  ],
  "Projection": { "Metric": "DatabaseBytes", "GrowthBytesPerDay": 10485760.5,
    "ProjectedFullUtc": "2027-03-01T00:00:00Z", "Confidence": 0.93 }
}
```

`Sum` is the total of the readings in the bucket, which is what a counter gauge (the ones stored as the
change per interval) adds up to. The projection is one object for the response (`Confidence` is the
fit, 0 to 1), repeated on the capacity series. A series with a container dimension carries
`ContainerId` and `ContainerName`, and `Dimension` is the container name.

### `GET /v1.0/admin/analytics/live`

The present, read now rather than from rollups. `maxUploads` caps the upload list: 1 to 100, default 20; a larger value is clamped to 100.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/live'
```

```json
{
  "Mode": "Durable",
  "Nodes": [ { "Id": "node-a", "NodeId": "node-a", "Name": "host-a", "LastFlushUtc": "2026-12-06T10:59:00Z", "Live": true, "IsAlive": true } ],
  "AsOfUtc": "2026-12-06T11:00:12.345Z",
  "Connections": [ { "Protocol": "Resp", "NodeId": "node-a", "Current": 12, "PeakLastHour": 20 } ],
  "WebsocketSubscriptions": 3,
  "RespClients": [ { "Client": "redis-py", "Connections": 8, "CommandsPerSecond": 120.5 } ],
  "MultipartUploads": [
    { "UploadId": "upl_1", "ContainerName": "media", "Key": "videos/a.mp4",
      "InitiatedUtc": "2026-12-06T09:00:00Z", "ExpiresUtc": "2026-12-07T09:00:00Z",
      "PartCount": 3, "StagedBytes": 15728640 }
  ],
  "MultipartUploadCount": 1,
  "Capacity": {
    "DiskTotalBytes": 1099511627776, "DiskFreeBytes": 549755813888, "DatabaseBytes": 536870912,
    "MemoryLimitBytes": null, "MemoryUsedBytes": null,
    "LogicalBytes": 10737418240, "ContainerCount": 4, "ObjectCount": 120000
  },
  "RequestHistoryBytes": null,
  "AnalyticsBytes": null
}
```

The disk and database fields are null on a Memory controller, and the memory fields, `RequestHistoryBytes`,
and `AnalyticsBytes` are null on a Durable controller. `Connections` lists every protocol, including those
with no connection. A RESP client that never sent `CLIENT SETINFO lib-name` is grouped as `unknown`.

### `GET /v1.0/admin/analytics/slow-requests`

Requests whose total time reached `Analytics.SlowRequestThresholdMs`, newest first, at most
`SlowRequestMaxPerMinute` per minute. `limit` defaults to 100.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/slow-requests?limit=20'
```

```json
{
  "ThresholdMs": 100,
  "Entries": [
    { "Id": "slw_1", "NodeId": "node-a", "CreatedUtc": "2026-12-06T10:15:02.123Z", "Protocol": "Rest",
      "Operation": "GET /v1.0/containers/{container}/object", "ContainerId": "ctr_1",
      "ContainerName": "media", "Key": "videos/a.mp4", "StatusClass": "Success", "StatusCode": 200,
      "TtfbMs": 3.2, "TotalMs": 412.7, "BytesIn": 0, "BytesOut": 15728640, "Client": "curl" }
  ]
}
```

### `GET /v1.0/admin/analytics/top-keys`

The most requested keys, optionally in one `container`; `limit` defaults to 20.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/top-keys?container=cache&range=hour'
```

```json
{
  "Applicable": true,
  "SampleRate": 100,
  "Keys": [
    { "ContainerId": "ctr_2", "ContainerName": "cache", "Key": "session:42", "EstimatedCount": 5300, "ErrorBound": 100 },
    { "ContainerId": "ctr_2", "ContainerName": "cache", "Key": null, "KeyBase64": "/wA=", "EstimatedCount": 1200, "ErrorBound": 100 }
  ]
}
```

With `CaptureKeys` off: `{ "Applicable": false, "SampleRate": 100, "Keys": [] }`. Here and in the
`live` and `slow-requests` routes, `KeyBase64` appears only for a key that is not valid text.

### `GET /v1.0/admin/analytics/catalog`

Everything a client needs to build filters: whether recording is on, the protocols, operations, and
containers seen in the window, the controllers, the tiers with their retention and oldest bucket, the bytes
stored, the Memory-mode bound (`MaxBytes`, null in Durable mode), the number of series and how many
went to `(other)`, and the settings.

```bash
curl 'http://127.0.0.1:8000/v1.0/admin/analytics/catalog?range=day'
```

```json
{
  "Enabled": true,
  "CaptureKeys": true,
  "Protocols": [ "Rest", "S3", "Resp", "Websocket", "McpHttp", "McpTcp", "Nfs", "Smb" ],
  "Operations": [ { "Protocol": "Resp", "Operation": "GET", "Count": 8000, "Blocking": false, "CommandFamily": "@string" } ],
  "Containers": [ { "Id": "ctr_2", "Name": "cache" }, { "Id": "ctr_1", "Name": "media" } ],
  "Tiers": [
    { "BucketMinutes": 1, "BucketSeconds": 60, "Resolution": "Minute", "RetentionHours": 26, "OldestBucketUtc": "2026-12-05T09:00:00Z" },
    { "BucketMinutes": 15, "BucketSeconds": 900, "Resolution": "QuarterHour", "RetentionHours": 192, "OldestBucketUtc": "2026-11-28T11:00:00Z" },
    { "BucketMinutes": 60, "BucketSeconds": 3600, "Resolution": "Hour", "RetentionHours": 840, "OldestBucketUtc": null },
    { "BucketMinutes": 360, "BucketSeconds": 21600, "Resolution": "SixHour", "RetentionHours": 2160, "OldestBucketUtc": null }
  ],
  "StoredBytes": 2097152,
  "MaxBytes": 67108864,
  "SeriesCount": 48,
  "Series": 48,
  "OverflowedSeries": 0,
  "Settings": { "Enabled": true, "CaptureKeys": true, "CaptureClients": true, "MemoryMaxBytes": 67108864 }
}
```

(`Settings` is the whole `Analytics` block; the example shows four of its fields. `Series` repeats
`SeriesCount` for clients written against the first draft. The window fields are present too.)

### `DELETE /v1.0/admin/analytics?confirm=true`

Clears every tier, slow request, and top key: on every controller in Durable mode, on this controller in Memory
mode. The minute in progress is discarded as well, including requests that arrive after the reset in
that same minute; counting starts again at the next minute. Without `confirm=true` the server answers
`400` (`"Error": "BadRequest"`) and deletes nothing.

```bash
curl -X DELETE 'http://127.0.0.1:8000/v1.0/admin/analytics?confirm=true'
```

```json
{ "DeletedRows": 4821 }
```

### Errors

Errors use the standard body (`Error`, `Message`, `StatusCode`). A `400 BadRequest` names the
parameter at fault:

- `range` together with `fromUtc` or `toUtc`;
- a window and bucket that would return more than 1,000 points;
- an unknown `metric`, `measure`, `groupBy`, `orderBy`, protocol, status class, or gauge name;
- `bucketMinutes` that is not 1, 15, 60, or 360, or that the window and retention cannot serve;
- `top` outside 1 to 50, or an `excludeStatus` code outside 400 to 599;
- a `container` that does not exist;
- more than 1000 `containers`, or `container` or `containers` with a filter, grouping, or measure that
  per-container rollups cannot answer (see
  [Restricting to a set of containers](#restricting-to-a-set-of-containers));
- `protocol` or `operation` on the `gauges` route, or a `groupBy` the route does not take (`valueType`
  outside `gauges`);
- `DELETE` without `confirm=true`.

---

## WebSockets and MCP

**WebSockets:** one operation, `Analytics`. The body has `View` (`Series`, `Breakdown`, `Histogram`,
`Gauges`, `Live`, `SlowRequests`, `TopKeys`, or `Catalog`) and the REST query parameters as
PascalCase fields with the same values. The `Result` is the REST response body of that view. Reset is
REST only.

```json
{ "RequestId": "a1", "Operation": "Analytics",
  "Body": { "View": "Series", "Metric": "latency", "Range": "day", "Latency": "ttfb", "Protocol": "Resp" } }
```

**MCP:** one read-only tool, `pepperx_analytics`, with `view` and the same arguments in camelCase
(`range`, `fromUtc`, `toUtc`, `bucketMinutes`, `protocol`, `operation`, `container`, `containers`
(an array of names), `node`, `statusClass`, `excludeStatus`, `groupBy`, `top`, `latency`, `excludeBlocking`, `metric`, `orderBy`,
`limit`, `measure`, `maxUploads`). Its description explains each view, the ranges, what time to first byte means per
protocol, and that keys appear only with `CaptureKeys`, so an agent can use it from `tools/list`
alone. There is no reset tool.

```json
{ "name": "pepperx_analytics", "arguments": { "view": "breakdown", "groupBy": "operation", "orderBy": "p99", "range": "day" } }
```

See [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md#analytics) and [`MCP_API.md`](MCP_API.md#analytics).

---

## SDKs

| | C# | Python | JavaScript |
|---|---|---|---|
| Series | `AnalyticsSeriesAsync` | `analytics_series` | `analyticsSeries` |
| Breakdown | `AnalyticsBreakdownAsync` | `analytics_breakdown` | `analyticsBreakdown` |
| Histogram | `AnalyticsHistogramAsync` | `analytics_histogram` | `analyticsHistogram` |
| Gauges | `AnalyticsGaugesAsync` | `analytics_gauges` | `analyticsGauges` |
| Live | `AnalyticsLiveAsync` | `analytics_live` | `analyticsLive` |
| Slow requests | `AnalyticsSlowRequestsAsync` | `analytics_slow_requests` | `analyticsSlowRequests` |
| Top keys | `AnalyticsTopKeysAsync` | `analytics_top_keys` | `analyticsTopKeys` |
| Catalog | `AnalyticsCatalogAsync` | `analytics_catalog` | `analyticsCatalog` |
| Reset (REST only) | `ResetAnalyticsAsync(confirm)` | `reset_analytics(confirm)` | `resetAnalytics(confirm)` |

The reads exist on both the REST and the WebSocket clients. Each takes an optional query (range or
window, bucket, filters, excluded status codes, grouping, top, latency measure, blocking) plus the
view's own parameters.
Key-bearing models expose the key as bytes (`KeyBytes`, `key_bytes`, `keyBytes`). See the SDK READMEs
under [`sdk/`](../sdk/README.md).

---

## Analytics and Grafana

They do different jobs and are meant to be used together.

- **Prometheus and Grafana** ([`TELEMETRY.md`](TELEMETRY.md)) are fleet tooling: cumulative
  instruments scraped every few seconds, retention under Prometheus's control, alerting, and
  correlation with traces and logs.
- **Analytics** is built in. It works with no telemetry stack, splits latency into first byte and
  total, has per-container and per-key views that Prometheus cannot hold without a cardinality
  explosion, and sits next to request history. No Grafana dashboard reads analytics data, and
  Prometheus gains no per-container or per-key labels.

**They agree on counts.** Analytics counts the same requests as `pepperx_http_server_requests`,
`pepperx_s3_requests`, `pepperx_resp_commands`, `pepperx_ws_operations`, and
`pepperx_mcp_tool_calls`, with the same error split, except for the paths in
`Analytics.ExcludePaths` and `OPTIONS` requests. On S3, compare against `pepperx_s3_requests`:
`pepperx_s3_operations` counts only operations that ran, so it misses requests refused before that (a refused
header, a bad `Content-MD5`), which analytics records.

**They differ on durations, by definition.** The Prometheus durations measure processing only:

| Protocol | Prometheus duration | Analytics TTFB | Analytics total |
|---|---|---|---|
| REST | `pepperx_http_server_request_duration`: routing to the end of the handler | Until the status line and headers are on the socket | Until the handler's send returned |
| S3 | `pepperx_s3_operation_duration`: the operation callback only; a GET's body send is not timed | Until headers are on the socket | Including the body send |
| RESP | `pepperx_resp_command_duration`: command execution only | Includes queue wait; until the reply is buffered | Until the flush carrying the reply |
| WebSockets | `pepperx_ws_operation_duration`: dispatch only | Includes serialization | Includes the send |
| MCP | `pepperx_mcp_tool_duration`: the tool handler | Handler completion (the same moment) | Until the response was sent, when matched |

So a Prometheus duration is at most the analytics TTFB for the same request, and the analytics total
is never shorter than either. Large differences point at queueing, serialization, or slow sends.

Analytics adds instruments about itself (see [`TELEMETRY.md`](TELEMETRY.md#analytics-recorder)):
`pepperx.analytics.series`, `pepperx.analytics.recorder.bytes`, `pepperx.analytics.stored.bytes`,
`pepperx.analytics.flushes`, `pepperx.analytics.flush.duration`, and `pepperx.analytics.overflow`, with
an **Analytics recorder** row on the `PepperX - Overview` dashboard. It adds no per-request instrument.

---

## Request history

Request history is unchanged in what it records and where: REST requests only, each one with its
headers and truncated bodies, under `/v1.0/api/request-history` with its own retention
(`RequestHistory.*`). It answers "what exactly did that request send and receive". Analytics answers
"how much, how fast, and how often" for every protocol.

In the dashboard, Request History moved into Analytics as its first tab. The old `/requests` address
redirects to `/analytics/requests` with its query string, so existing links keep working.

---

## Overhead

Recording is built to cost close to nothing:

- A protocol resolves its series handle once per operation; recording then updates striped counters
  with interlocked adds. Steady-state recording allocates nothing.
- With `Analytics.Enabled` off, recording is one volatile read and a return.
- The budget for RESP in Memory mode, the most sensitive path, is under 50 ns per command and no extra
  bytes allocated per operation.
- Recording is on by default (`Analytics.Enabled` defaults to `true`).
- In Durable mode a flush writes one transaction per controller, about 3,200 small row upserts a minute at
  200 active series. Raise `FlushIntervalSeconds` to write less often.

Measured allocation in Memory mode, in bytes per operation with analytics off and on: get-set-small
3,319 and 3,320, pipeline-16 6,972 and 6,973, hash-session 3,571 and 3,560, rest-command 54,941 and
54,955. Analytics adds no allocation per operation. Throughput with analytics on and off was not
measured on an idle machine for this release, so this document makes no throughput claim.

---

## Troubleshooting

**The charts are empty.** Check the catalog: `Enabled` must be `true`. Then check that the traffic
you expect is not excluded by `ExcludePaths`, and that the window is not older than the tier's
retention (`Partial: true`, or `OldestBucketUtc` later than your window).

**The last minute looks low.** The open bucket is still filling (`Open: true`); it completes at the
end of its minute.

**`Partial: true` in Durable mode.** A controller has not flushed for more than two flush intervals. The
`Nodes` list shows which one (`LastFlushUtc`, `IsAlive`). A controller that stopped keeps its past rows.

**Series named `(other)`.** Groups past `top` merge into `(other)` by design. If `OverflowedSeries` in
the catalog is above zero, `MaxSeries` or `MaxContainers` was reached and new series went to
`(other)`; raise the limit.

**Top keys says `Applicable: false`.** `Analytics.CaptureKeys` is off.

**A blocking command's latency is missing.** `BLPOP` and the other `@blocking` commands are excluded
from latency by default; pass `excludeBlocking=false`.

**Analytics in Memory mode was reset.** Analytics in Memory mode is lost on restart, like the data.
When `StoredBytes` reaches `MaxBytes`, the oldest 1-minute buckets are dropped first; raise
`Analytics.MemoryMaxBytes` to keep more.

**Numbers differ from Grafana.** Counts should match; durations differ by definition. See
[Analytics and Grafana](#analytics-and-grafana).

---

## See also

- [`REST_API.md`](REST_API.md#analytics): the REST routes in the API reference
- [`TELEMETRY.md`](TELEMETRY.md): Prometheus, Grafana, and the recorder's own instruments
- [`MEMORY_MODE.md`](MEMORY_MODE.md): Memory mode, where analytics memory is kept apart from data
- [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md) and [`MCP_API.md`](MCP_API.md): the other two entry points
- [`dashboard/README.md`](../dashboard/README.md): the Analytics page
