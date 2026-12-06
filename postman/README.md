# Postman collection

About two hundred requests covering the PepperX REST API and its S3 surface, grouped by concern.
Every request has `pm.test` assertions, so the whole collection runs clean in
[Newman](https://github.com/postmanlabs/newman), and every request carries a description of the
behavior worth knowing: why object keys are a query parameter, why deletes wait, why `null` and
`ClearObject` mean different things, how a structured value differs from a string.

## Import

1. Postman, **Import**, then select both files:
   - `PepperX.postman_collection.json`
   - `PepperX.postman_environment.json`
2. Select the **PepperX (local)** environment.
3. Run **REST > Health > Server info** first. It confirms the endpoint is a PepperX node and records
   the node's mode (`Durable` or `Memory`) in `serverMode`, which later requests use to pick their
   expectations.

## Variables

| Variable | Default | Notes |
|---|---|---|
| `baseUrl` | `http://localhost:8000` | REST endpoint of the node under test (Durable or Memory mode) |
| `memoryBaseUrl` | `http://localhost:8100` | REST endpoint of a Memory-mode node (`docker/compose.memory.yaml` publishes it on 8100). Used by the **Memory mode** folder and the backup refusal. Empty: use `baseUrl` when it is a Memory node, otherwise skip those requests. |
| `s3BaseUrl` | `http://localhost:8001` | S3 endpoint of the node under test |
| `container` | `telemetry` | Container used throughout. Use a throwaway name: the run deletes it. |
| `objectKey` | `metrics/cpu.json` | Object key. URL-encode reserved characters. |
| `serverMode` | *(set by Server info)* | `Durable` or `Memory`. Set it yourself to force the expectations. |
| `allowRestart` | `false` | `true` lets **Memory mode > Restart with confirmation** end the Memory node process |
| `requestId` | *(captured)* | A request-history record id, captured by **Request history > List requests** |

Upload ids, part ETags, backup ids, key versions, and sketch envelopes are captured into collection
variables by the requests that produce them, so nothing needs pasting by hand.

## Folders

**REST** runs in this order: Health, Containers, Objects, Search, Data types, Redis 8 types and
search, Backups, Admin, Request history, Multipart, Memory mode, Cleanup. The destructive deletes live
in **Cleanup** at the end (which also empties the container with `FLUSHDB` through the command
interface), so running straight through does not delete what later folders depend on.

- **Data types**: write and read the JSON envelope of each core type (hash, list, set, sorted set,
  stream, and a geo key), member paging with `offset` and `count`, enumeration and search by value
  type, the empty-envelope delete, malformed envelopes (`400 InvalidValueEnvelope`), `/command` for
  every family (strings, bits, HyperLogLog, keys, hashes with field expiry, lists, sets, sorted sets,
  geo, streams with consumer groups), command errors (`CommandError`, `CommandNotAllowed`), and
  `/transaction` committing, aborted by a watched version, and discarded with `EXECABORT`.
- **Redis 8 types and search**: JSON, Bloom, Cuckoo, Count-min, Top-K, t-digest, time series, and
  vector sets, each written and read as an envelope (the opaque sketches are created with commands,
  read, and written back to a copy that must answer the same way); keyless commands (`JSON.MGET`,
  `TS.MGET`, `FT.*`) without `?key=`; `FT.CREATE`, `FT.SEARCH`, `FT.AGGREGATE`, and `GET /indexes`.
  Until the Query Engine is integrated on the node, `FT.*` answers `ERR unknown command` and
  `/indexes` is a 404; those tests accept exactly that and log it.
- **Backups**: create (sync and async), list, read, restore into a new container, delete, and the
  `409 NotSupportedInMode` refusal on a Memory node. On a Memory `baseUrl` the requests that need a
  backup id are skipped.
- **Memory mode**: health and stats mode, memory statistics and top keys, a live eviction policy
  and limit change (the folder restores the values it read), a `507 InsufficientStorage` write over
  a 16 MiB limit, cache `Applicable: false`, rehydrate refused, and restart with and without
  `confirmDataLoss`. It runs against `memoryBaseUrl`; it changes that node's settings file.

The **S3** folder mirrors the S3-compatible surface (`{{s3BaseUrl}}`): Buckets, Objects, Multipart,
then its own Cleanup.

Data types and Redis 8 types and search each start with **Create container (when missing)**, so
they also run on their own. Backups reads values Data types wrote, so run Data types first.

## Newman

`tests/newman.sh` (and `tests\newman.bat` on Windows) runs the collection against nodes that are
already running and exits non-zero on any failure. It uses `newman` from `PATH`, or `npx newman@6`.

```bash
# A Durable node, plus a Memory node for the Memory mode folder
tests/newman.sh http://localhost:8000 --memory-endpoint http://localhost:8100

# A Memory node alone: Durable-only requests are skipped, the Memory mode folder runs against it
tests/newman.sh http://localhost:8100

# One folder
tests/newman.sh http://localhost:8000 --folder "Data types"
```

The script derives the S3 endpoint from the REST port (+1) unless `--s3-endpoint` is given, and
creates a throwaway container named `newman-<time>-<pid>` unless `--container` is given. Anything
after `--` goes to Newman unchanged, for example `-- --reporters cli,json`.

## A warning worth repeating

PepperX has no authentication. Every request in this collection works against any node you can
reach, including the ones marked DESTRUCTIVE. There is no confirmation step and no undo.

## Staying current

The live contract is always `{{baseUrl}}/openapi.json`, with Swagger UI at `{{baseUrl}}/swagger`. If
this collection and the OpenAPI document ever disagree, the document is authoritative: it is
generated by the server from the same route definitions it serves.
