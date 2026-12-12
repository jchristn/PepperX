# PepperX SDKs

Client libraries for the PepperX native REST and WebSocket APIs. All three cover the same surface
and agree on the wire format: an object written by one reads back identically through the others,
including binary payloads, labels, tags, the freeform JSON metadata object, and structured values.

| Language | Package | Version | Clients | Docs |
|---|---|---|---|---|
| C# | `PepperX.Sdk` | 0.3.0 | `PepperXRestClient`, `PepperXWebsocketClient`, `WardenManagementClient` | [csharp/](csharp/README.md) |
| Python | `pepperx` | 0.3.0 | `PepperXClient`, `AsyncPepperXClient`, `AsyncPepperXWebsocketClient`, `WardenManagementClient`, `AsyncWardenManagementClient` | [python/](python/README.md) |
| JavaScript | `@joelchristner/pepperx-sdk` | 0.3.0 | `PepperXClient`, `PepperXWebsocketClient`, `WardenManagementClient` | [js/](js/README.md) |

Shared conventions across all three:

- Methods return typed objects, never raw response bodies.
- Server errors raise a typed error carrying the server's classification and HTTP status code.
- Reads of missing resources return null rather than raising.
- Label and tag filters use AND semantics.
- No credentials by default: PepperX itself is unauthenticated backend infrastructure. Behind
  PepperX.Warden, pass an authentication option (a fixed token, a managed session from email and password
  or from a credential, direct access keys, or signed requests matching Warden's signer); the WebSocket
  clients send the same credentials on the upgrade. `WardenManagementClient` covers Warden's management
  API. See "Authenticating through Warden" and "Managing Warden" in each SDK's README.
- Errors keep PepperX's codes and map Warden's through one table: `AuthorizationDenied` and
  `AuthorizationFailed` read as `NotAuthorized` at 401 and `Forbidden` otherwise, and a missing or
  unknown code falls back to the HTTP status.

## Data types

Since 0.2.0 every SDK covers the data-type surface, with the same names adjusted to each language's
conventions:

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Typed read, with member paging | `ReadValueAsync`, `ReadValuePagesAsync` | `read_value`, `read_value_pages` | `readValue`, `readValuePages` |
| Typed write | `WriteValueAsync` | `write_value` | `writeValue` |
| One command | `ExecuteCommandAsync` | `execute_command` | `executeCommand` |
| Transaction with watched keys | `ExecuteTransactionAsync` | `execute_transaction` | `executeTransaction` |
| Backups | `CreateBackupAsync` and friends | `create_backup` and friends | `createBackup` and friends |
| Server mode | `ServerModeAsync` | `server_mode` | `mode` |

- Each value type has a typed envelope class: hash, list, set, sorted set, stream, JSON document,
  Bloom filter, Cuckoo filter, Count-min sketch, Top-K, t-digest, time series, and vector set.
- Convenience wrappers cover the common commands of each family (hashes, lists, sets, sorted sets,
  streams, JSON, Bloom filters, time series, vector sets, and search) over REST and WebSockets alike.
- New typed errors: insufficient storage, not supported in mode, data loss confirmation required,
  invalid value envelope (with the JSON path of the problem), command error (with the Redis message
  verbatim), and command not allowed.
- Each SDK ships a data types walkthrough that runs against a node in either mode.

The memory statistics and top-keys calls (`GET /v1.0/admin/memory` and
`/v1.0/admin/memory/top-keys`) answer on either mode: a Durable node returns 200 with `Applicable`
false and no data, because Durable mode has no memory limit. Only changing memory settings
(`PUT /v1.0/admin/memory`) is refused on a Durable node, with 409 `NotSupportedInMode`. Each SDK
also reads and updates node settings (`GET` and `PUT /v1.0/admin/settings`), with typed `Memory`,
`StructuredValues`, and `RespDataTypes` blocks and the `AppliedLive` and `RestartRequired` lists.

The C# SDK targets `net10.0`, the Python SDK needs Python 3.9 or newer, and the JavaScript SDK needs
Node 18 or newer or a modern browser. See [DATA_TYPES.md](../docs/DATA_TYPES.md) for the envelope of each
type and the command interface, and [BACKUPS.md](../docs/BACKUPS.md) for backups.

## Analytics

Since 0.2.0 every SDK reads the node's built-in analytics (see [ANALYTICS.md](../docs/ANALYTICS.md)) over
REST and WebSockets, with the same names adjusted to each language:

| View | C# | Python | JavaScript |
|---|---|---|---|
| Series (requests, errors, latency, throughput) | `AnalyticsSeriesAsync` | `analytics_series` | `analyticsSeries` |
| Breakdown per group | `AnalyticsBreakdownAsync` | `analytics_breakdown` | `analyticsBreakdown` |
| Histogram | `AnalyticsHistogramAsync` | `analytics_histogram` | `analyticsHistogram` |
| Gauges | `AnalyticsGaugesAsync` | `analytics_gauges` | `analyticsGauges` |
| Live | `AnalyticsLiveAsync` | `analytics_live` | `analyticsLive` |
| Slow requests | `AnalyticsSlowRequestsAsync` | `analytics_slow_requests` | `analyticsSlowRequests` |
| Top keys | `AnalyticsTopKeysAsync` | `analytics_top_keys` | `analyticsTopKeys` |
| Catalog | `AnalyticsCatalogAsync` | `analytics_catalog` | `analyticsCatalog` |
| Reset (REST only) | `ResetAnalyticsAsync` | `reset_analytics` | `resetAnalytics` |

Each takes a query object (range or window, bucket, filters, grouping, top, latency measure, and
blocking), keys in analytics results expose their bytes (`KeyBytes`, `key_bytes`, `keyBytes`), and
the settings models carry the `Analytics` block and its flat update fields. The offline tests in each
SDK share the contract fixtures in [`fixtures/analytics/`](fixtures/analytics/).

## Versioning

Every SDK covers object versioning ([VERSIONING.md](../docs/VERSIONING.md)): a
container is `Unversioned`, `Enabled` (an overwrite keeps the previous version and a delete leaves a delete
marker), or `Suspended`, and once versioned it never returns to `Unversioned`.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Versioning state | `ReadContainerVersioningAsync`, `SetContainerVersioningAsync` | `read_container_versioning`, `set_container_versioning` | `getVersioning`, `setVersioning` |
| Retention | `ReadContainerRetentionAsync`, `SetContainerRetentionAsync` | `read_container_retention`, `set_container_retention` | `getRetention`, `setRetention` |
| One page of versions | `ListObjectVersionsAsync`, `EnumerateObjectVersionsAsync` | `list_versions`, `enumerate_versions` | `listVersions`, `enumerateVersions` |
| Every version, across pages | `AllObjectVersionsAsync` | `iterate_versions` | `allVersions` |
| Read, metadata, exists, metadata update for one version | `versionId` argument | `version_id=` | `{ versionId }` option |
| Delete with its result (marker, permanent delete) | `DeleteObjectWithResultAsync` | `delete_object_with_result` | `deleteObjectResult` |
| Restore a version | `RestoreObjectVersionAsync` | `restore_version` | `restoreVersion` |

The paging helpers follow `NextKeyMarker` and `NextVersionIdMarker`. A version ID is a 32-character string
or `"null"` for the null version. Without a version ID a missing object is still null or false; with one,
an unknown version raises the typed `NoSuchVersion` error and a delete marker's version ID raises
`MethodNotAllowed` on a read or a restore. Setting `Unversioned` on a versioned container raises
`InvalidVersioningTransition`. The REST delete result comes from the `x-pepperx-version-id` and
`x-pepperx-delete-marker` headers; the WebSocket one also reports `PromotedVersionId`. The WebSocket
clients can list the versions of one key. Behind PepperX.Warden a permanent delete needs `ObjectVersion:Delete`
(the `ObjectVersion` resource type, audited as `ObjectVersionDeleted`). Each SDK ships a versioning example:
`dotnet run --project csharp/src/Sdk.ConsoleApp -- versioning`, `python python/examples/versioning.py`, and
`node js/examples/versioning.mjs`.

## Running the SDK tests

Each SDK has unit tests that need no server, live tests against a running node, and Warden tests that
start their own node and Warden. The live tests use the same environment variables in all three SDKs:

| Variable | Effect |
|---|---|
| `PEPPERX_URL`, `PEPPERX_WS_URL` | The node under test. Default `http://127.0.0.1:8000` and `ws://127.0.0.1:8002/`. |
| `PEPPERX_TOKEN` | Send this bearer token (a Warden session token) on every live request. |
| `PEPPERX_EMAIL`, `PEPPERX_PASSWORD` | Sign in for a Warden session, refreshed as needed. Used when `PEPPERX_TOKEN` is unset. |
| `PEPPERX_ACCESS_KEY`, `PEPPERX_SECRET_KEY` | Send a Warden credential's keys directly. Used when neither of the above is set. |
| `PEPPERX_TENANT` | Tenant GUID sent with the credentials above (`x-tenant-guid`), for example `default`. |

Without credentials the live tests expect a bare, unauthenticated node; they first list containers and
skip, with the reason, when the server answers 401 or 403 (PepperX.Warden, or any authenticated
deployment), so a Warden stack on the default ports no longer makes them fail. With credentials every
live client in the suite applies them. Through Warden, node administration calls (statistics, nodes,
memory, settings) and the node's own health fields are not served to tenant users; the suites detect
that from the server (health response shape, or 403/404 on `GET /v1.0/admin/statistics`) and skip those
tests with the reason. Run them against a bare node. See the testing section of each SDK's README.

## Which client to use

Use the REST client by default. Use the WebSocket client when you are issuing many operations and
want to avoid per-request connection overhead. Requests are correlated by
identifier, so many can be in flight on one connection, and the connection also delivers change
notifications.

## S3, Redis, and MCP

PepperX also speaks three protocols that already have mature client ecosystems, so no PepperX-specific
SDK is provided for them. Use the standard clients:

| Protocol | C# | Python | JavaScript |
|---|---|---|---|
| S3 | `AWSSDK.S3` | `boto3` | `@aws-sdk/client-s3` |
| Redis RESP | `StackExchange.Redis` | `redis-py` | `ioredis`, `node-redis` |
| MCP | any MCP client | any MCP client | any MCP client |

Point them at the relevant PepperX port. For S3, use path-style addressing, or virtual-hosted style once the node
or Warden has a base domain (`S3.BaseDomains`). See
[S3_API.md](../docs/S3_API.md), [RESP_API.md](../docs/RESP_API.md), and [MCP_API.md](../docs/MCP_API.md).
