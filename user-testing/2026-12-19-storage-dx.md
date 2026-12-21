# Simulated user testing: developer experience of the storage backend, 2026-12-19

Item ST28 of `archive/STORAGE_BACKEND_PLAN.md`. A developer who knows none of the code does the DX tasks of `design/storage/DX.md` from
the shipped documents alone, then provokes the documented errors and judges each message. The diagrams of ST29.6 are checked as well.

## Summary

- **Every task can be completed from the documents**, with each client that was tried. The examples run as they are written.
- **Findings:** 0 Blocker, 6 Major, 20 Minor. All Major and 15 Minor findings are fixed; see [Fixes](#fixes). The text below
  describes what was found, before the fixes.
- **Most messages are good.** The refusals of the storage administration API say what is wrong, with numbers, and what to do. The weak
  places are startup failures, misspelled names, and JSON values of the wrong type.
- **Diagrams:** all 9 Mermaid blocks render. Services, ports, and volumes agree with the compose files, with one omission (DX-26).

| ID | Severity | Surface | What |
|---|---|---|---|
| DX-01 | Major | REST | Misspelled members are ignored, also where that deletes more than was asked |
| DX-02 | Major | Storage node | Volume, port, and certificate failures end with a stack trace and code 1, not with the documented line and code 2 |
| DX-03 | Major | Controller | A settings file that does not parse ends in an unhandled exception without the name of the file |
| DX-04 | Major | Controller | A single controller that lost its volume is told that another controller is running |
| DX-05 | Major | REST, nodes | `LastError` of a storage node that is `Down` is never updated, so a wrong key looks like a refused connection |
| DX-06 | Major | REST, policies | The advice to set `Volatile` cannot be followed for a policy that does not exist yet |
| DX-07 to DX-26 | Minor | Several | See [Minor](#minor) |

## Setup

- macOS (arm64), .NET SDK 10.0.403, Node.js 24.21, Python 3.14.8, newman 6. Commit `92049c35`, exported with `git archive` and built in
  Release. `753ad9c3` came during the test. It changes nothing in `src`, `sdk`, `docs`, `postman`, or `README.md`, so the line numbers hold
  for both. Its compose files are the ones compared with the diagrams.
- Two controllers and up to six storage nodes as processes on 127.0.0.1, with databases of their own in PostgreSQL. No compose stack was
  started, and no speed was measured.
- Source was read only after something had gone wrong, to find the line to change.
- Time stuck is given where it was noted. Everything else was passed within the same step and was not timed.

## Tasks

| Task | curl | C# | JavaScript | Python | Other |
|---|---|---|---|---|---|
| 1. Is the cluster healthy, what is repaired, when does repair start | Pass | Pass | Pass, also WebSocket | Pass, also the async client | MCP, Postman: pass |
| 2. Drain, wait, undrain, retire; policy, protection, reprotect, rebalance | Pass | Pass, without retire | Pass, without retire | Pass, without retire | Postman: pass |
| 3. One node from database settings only, then grow to separate storage nodes and a second controller | Pass | | | | |
| 4. Storage questions through MCP | | | | | Pass, after DX-15 (stuck 1 to 2 minutes) |
| 5. Talk to a storage node directly: sign, write, read, verify, delete | Pass, in bash and zsh | | | Pass | Postman: pass |

Details:

- **One node** was up in about a second with only the database configured. Growing it by the steps of `docs/STORAGE.md` kept its ID and its 33
  shards, and an object from before was readable. Raising the default policy to three copies rewrote everything in about 8 seconds.
- **Drain** of a nearly empty storage node takes 40 to 50 seconds. Most of that time it shows `Progress` 100 and `Running`. This is documented.
- **Key rotation** by the steps of `docs/STORAGE.md`: pass. `ClusterKeyMatch` went from `Previous` to `Current`, and health stayed `Healthy`.
- **Postman** through newman: storage node collection 18 requests and 33 assertions, folder Storage of the main collection 77 requests and
  123 assertions, no failure.

## Major

### DX-01: Misspelled members are ignored, also where that deletes more than was asked

- **Tried.** `POST /v1.0/admin/storage/orphans/purge` with `{"StorageNode":"<id of host-3>","OlderThanHours":48,"Confirm":true}`. The member is
  called `StorageNodeId`.
- **Expected.** `400` that names `StorageNode`. **Happened.** `200`, and the purge ran on **every** storage node. A file on host-1 was deleted
  for good. Reproduced.
- **Also.**
  - `PUT /v1.0/containers/{container}/protection` with `policyId` or a misspelled name, or with an empty body, answers `200` and moves the container
    to the default policy.
  - `Copys` in a new policy and `DistributedRepairConcurency` in the settings answer success and do nothing.
  - `GET /v1.0/admin/storage/nodes?zoen=a` returns all storage nodes, although `docs/REST_API.md:2201` says that filters which do not apply
    are refused, "not ignored". The storage node API refuses unknown parameters.
  - A WebSocket message without `Operation` (`Op` was sent) answers `200` with the name and version of the server.
- **Change.** Refuse unknown members on the storage routes and the settings with `400 StorageNode: unknown member; use StorageNodeId, ...`.
  `src/PepperX.Core/Scripting/Host/ScriptContext.cs:49` does this already with `UnmappedMemberHandling`. Bodies are read at
  `src/PepperX.Server/Serialization/PepperXWatsonSerializer.cs:39`, and the storage routes bind at
  `src/PepperX.Server/Api/Rest/StorageRoutes.cs:82`, `:107`, and `:205`. Start with the purge.
- **Severity.** Nearest to a Blocker of all findings: the deletion is final. Major, because only files without a database row are affected, and
  only after a confirmation.

### DX-02: A storage node that cannot use a volume, port, or certificate does not say so

- **Tried.** A volume without write permission, a volume path that is a file or cannot be created, a damaged `volume.json`, a PFX file that cannot be
  read, and a port in use.
- **Expected.** `docs/STORAGE.md:688`: code 2, and the reason after `PepperX storage node cannot start:`.
- **Happened.** Code 1, nothing on standard error, and a stack trace in the log. The text is that of the framework (`Access to the path ... is
  denied`, `ASN1 corrupted data`, `Address already in use`), without the setting or a remedy. A volume without permission is the likeliest first
  mistake in a container.
- **Change.** `src/PepperX.StorageNode.Server/Bootstrapper.cs:62` handles only `InvalidOperationException`. Handle `IOException`,
  `UnauthorizedAccessException`, `InvalidDataException`, `CryptographicException`, and `SocketException` too, and name the volume, port, or file and
  its setting, for example: `Volume '/data/volume1' is not writable for user 1654. Change its owner, or PEPPERX_STORAGE_NODE_VOLUMES.`

### DX-03: A settings file that does not parse stops the controller with an unhandled exception

- **Tried.** `pepperx.json` with `"Driver": "Tape"`, with a string for `Seeds`, and with a missing brace.
- **Expected.** `docs/OPERATIONS.md:126`: "a line naming the field and the fix".
- **Happened.** `Unhandled exception` and a stack trace. The file is never named, and for `Driver` the setting is not either. The storage node
  handles the same mistake well and names its file.
- **Change.** `src/PepperX.Server/Bootstrapper.cs:58` catches only `ArgumentException` around `SettingsManager.Load()` (line 56). Catch
  `JsonException` too, and print the file, the path in it, and the allowed values.

### DX-04: A single controller that lost its volume is told that another controller is running

- **Tried.** One controller with its storage node in-process. Stop it, move its data directory away, and start it again at once.
- **Expected.** The message that the volume has no label and that its disk may not be mounted.
- **Happened.** `in-process storage node '...' of another controller is also running on this database. More than one controller needs separate
  storage nodes: start pepperx-storage and set Storage.Distributed.Seeds`. There is no other controller, and the advice leads away from the
  missing disk. A start after a minute gave the right message.
- **Change.** `src/PepperX.Core/Storage/Distributed/StorageCluster.cs:336` takes a heartbeat younger than `StorageNodeSuspectAfterSeconds` for a
  second controller, and the check of the label (line 343) comes after it. If the volume has no label, say both: the volume may not be mounted, or
  another controller is running.

### DX-05: `LastError` is frozen while a storage node is `Down`

- **Tried.** Stop a storage node until it is `Down`. Start it with a wrong cluster key.
- **Expected.** `docs/STORAGE.md:604`: the controller "shows why in their `LastError`".
- **Happened.** `LastError` stayed `does not answer: Connection refused` for the 50 seconds that were watched, while the storage node answered
  `401`. The log of the controller had the right reason every 5 seconds. If the storage node was still `Healthy` when the key became wrong,
  `LastError` is right, so it depends on how long the restart took.
- **Change.** `src/PepperX.Core/Database/Postgresql/Implementations/PostgresqlStorageClusterMethods.cs:164` writes `last_error` only when the
  health changes (`WHERE c.old <> c.health`, line 161). Update it from the latest observation also when the health stays the same.

### DX-06: The advice to set `Volatile` cannot be followed

- **Tried.** Four storage nodes on disks and two in RAM, and a new policy with five copies. Answer: `409 PolicyUnsatisfiable`, "could place every
  copy in RAM ... or set Volatile to true on the container if losing its data is acceptable."
- **Expected.** To follow the advice. **Happened.** A policy has no container yet. After a container was marked `Volatile`, creating the
  policy failed with the same message, and so did raising the copies of a policy that only this container uses. Storage nodes in RAM can never
  count toward a new policy. The text is also not right: with five copies and two storage nodes in RAM, at most two copies could be there.
- **Change.** `src/PepperX.Core/Services/ProtectionPolicyService.cs:132` and `:174` check every policy as if its container were not volatile.
  Let the policy be created when all hosts together suffice, and check at the assignment (line 256), which is done already. Otherwise drop
  the advice in `RequireFits` (line 339) and document the limit at `docs/STORAGE.md:196`.

## Minor

| ID | Surface | Finding | Proposed change |
|---|---|---|---|
| DX-07 | Storage node | A shard that ends early (empty body, cut off, or no end frame) answers `500` with an HTML page, and nothing is logged above debug level. `docs/STORAGE_NODE_API.md:560` promises `400 InvalidFrame` | `src/PepperX.StorageNode.Core/Format/ShardFrameReader.cs:39` and `:52`: turn `EndOfStreamException` into `InvalidFrame`. `StorageNodeServer.cs:122` takes it for a controller that has gone away |
| DX-08 | Storage node | Bytes after the end frame, `ShardCount` 0, and `ChunkBytes` 1024 in the head are accepted with `201` | Refuse them with `InvalidFrame`, or document that they are not checked |
| DX-09 | Controller | Refusals while the cluster starts (seeds missing, volume without label, CA file not found, wrong database password) are logged as `fatal error` with a stack trace. Standard error is empty, though `design/storage/DX.md:723` wants both. The CA file is reported without its setting | `src/PepperX.Server/Bootstrapper.cs:113`: one line on standard error, and the stack trace at debug level |
| DX-10 | REST | A value of the wrong type or enum gives the text of the parser: `String value 'Raid' is not valid for enum type ProtectionSchemeEnum`, `could not be converted to System.Nullable`1[System.Int32]` | `{field} must be one of {values}`, as `design/storage/DX.md` asks |
| DX-11 | REST | `docs/STORAGE.md:200` marks a container with `{"Volatile":true}`. If it had a policy, that resets it to the default, because `PUT` replaces. Only `docs/REST_API.md:2464` says so | Say it on the page, and add `PolicyId` to the example |
| DX-12 | REST, MCP | A `ContinuationToken` that is not valid returns a page of jobs with `200` (the first page, or an empty one). Policies answer `400` | Same `400` for jobs and the other lists |
| DX-13 | REST | Wording: `MinWriteShards: 2 is out of range; use 3 to 3`, `only 1 are healthy`, `on another zone` | `src/PepperX.Core/Services/ProtectionPolicyService.cs:335` and `:350` |
| DX-14 | REST | Apostrophes in messages arrive as `\u0027`, which is hard to read with curl. The documents show them plain | Use a relaxed JSON encoder for errors |
| DX-15 | MCP | From source on macOS the MCP listener binds `localhost`, which was `[::1]` only, so the documented `http://127.0.0.1:8003/mcp` is refused. Older than this work, and explained under "Binding" in `docs/MCP_API.md` | `src/PepperX.Core/Settings/McpSettings.cs:132`: default `127.0.0.1`. There is no variable for it |
| DX-16 | REST | An unconfirmed purge with nothing to delete says `0 file(s) (0 bytes) ... would be deleted for good` | `src/PepperX.Core/Services/StorageJobService.cs:156`: say that there is nothing to purge |
| DX-17 | REST | Cancelling a drain that is already cancelled advises to stop it with undrain. `404` for a job or plan does not name the route that lists them; storage nodes, volumes, and policies do | `StorageJobService.cs:111`, `src/PepperX.Core/Exceptions/RebalancePlanNotFoundException.cs:15` |
| DX-18 | Both processes | A key of enough characters that contains spaces is refused with `must be 32 to 512 characters` | Say that spaces are not allowed. `src/PepperX.StorageNode.Server/Settings/StorageNodeSettingsManager.cs:129` and `:131`, and the same check of the controller |
| DX-19 | Both processes | Values out of range in a file are changed without a word (`RepairConcurrency` 1000 becomes 256, port 99999), misspelled settings and variables are ignored, and a zone of 65 characters is accepted although the limit is 64 | Log a warning for each. `src/PepperX.Core/Settings/DistributedStorageSettings.cs:130` |
| DX-20 | Controller | Memory mode with `Seeds` set starts and ignores them. `design/storage/DX.md:815` says that they must be empty | Refuse, or warn |
| DX-21 | Settings | `DistributedSeeds: []` on a cluster with separate storage nodes is accepted, and the next start is refused. `DistributedScrubIntervalHours` is reported as applied although it has no effect there | Refuse or warn in the answer |
| DX-22 | Settings | Any change over the API also writes values that came from variables, with the cluster key and the database password, into `pepperx.json` in clear text. This is not documented | Do not write values that came from variables, or document it in `docs/OPERATIONS.md` |
| DX-23 | Python SDK | `sdk/python/README.md:682` gives `confirm=True` as an argument of `purge_orphan_shards`. The method takes an `OrphanPurgeRequest` | Write `purge_orphan_shards(OrphanPurgeRequest(older_than_hours=48, confirm=True))` |
| DX-24 | All protocols | A failed read names the extent and not the object: `Cannot read extent 'ext_...'`. `design/storage/DX.md:688` asks for the key and container | `src/PepperX.Core/Storage/Distributed/ExtentShardReader.cs:194` |
| DX-25 | RESP | The error of a failed write starts with `ERR` and has no code, so a client cannot tell that it may try again. S3 says only "Please try again" | Document the text in `docs/RESP_API.md`, or use a prefix such as `TRYAGAIN` |
| DX-26 | Diagrams | `docs/ARCHITECTURE.md:146`: the diagram of the single node leaves out the telemetry services, their volumes, and Grafana on 3021. The text calls telemetry "the same as in the Memory stack", but this stack publishes only Grafana's port | Draw the telemetry profile, or say which ports are not published |

Questions, not findings: policy names that differ only in case can exist side by side. A controller that was stopped cleanly stays healthy in the
cluster list for up to a minute. Storage nodes on one machine show the same host name unless `FailureDomain.Host` is set.

## Errors

Good: it says what is wrong and what to do, or the remedy is plain. Fair: understandable, with something missing. Poor: misleading or unusable.

### Storage administration

| Provoked | Answer | Verdict |
|---|---|---|
| Unknown storage node, volume, or policy | `404`, names the route that lists them | Good |
| Unknown job or plan | `404` | Fair, DX-17 |
| Number out of range (copies, shards, hours, tolerance, percent) | `400`, `Copies: 9 is out of range; use 1 to 8.` | Good, but DX-13 |
| Field of the other scheme, missing shards, `IsDefault` false, `Reprotect` on create | `400` | Good |
| Wrong enum or type in JSON | `400` | Poor, DX-10 |
| Misspelled member or query parameter | `200` | Poor, DX-01 |
| Wrong value in a query (state, kind, role, date, ordering, prefix, token of a policy list) | `400` | Good |
| `ContinuationToken` of jobs not valid | `200` | Poor, DX-12 |
| Name taken, policy in use, deleting the default | `409` | Good |
| Policy needs more hosts | `409 PolicyUnsatisfiable`, with numbers and `Context` | Good |
| Policy needs storage nodes in RAM | `409 PolicyUnsatisfiable` | Poor, DX-06 |
| Drain that would leave too few hosts, for a storage node and a volume | `409 PolicyUnsatisfiable`, "would leave 2 hosts, and policy 'default' needs 3" | Good |
| Retire while healthy or draining | `409 Conflict`, "Drain it and wait for Drained" | Good |
| Retire while down, with shards not rebuilt | `409 DataLossConfirmationRequired`, with shards, extents, and bytes that would be lost | Good |
| Drain or undrain after retiring | `409 Conflict`, how to add it as a new one | Good |
| Cancel a repair, retry a running or completed job | `409 Conflict` | Good |
| Cancel a drain | `409 Conflict`, names undrain | Good while it runs, DX-17 afterward |
| Execute a plan that is being made, or a second plan; retry without failed moves | `409 Conflict` | Good |
| Purge without `Confirm`, or with fewer than 24 hours | `409`, `400` | Good, but DX-16 |
| Any change in Memory mode | `409 NotSupportedInMode`; reads work | Good |
| WebSocket: no `Key`, unknown ID, unknown operation, value out of range | `400`, `404`, `400`, `400` | Good |

### Reads, writes, and health

| Provoked | Answer | Verdict |
|---|---|---|
| Write with three of four storage nodes down: REST, WebSocket, MCP | `503 StorageUnavailable`, "needs 2 hosts ... only 1 is available. Nothing was stored", `Retry-After: 5` on REST | Good |
| The same over S3 | `503 ServiceUnavailable` | Good |
| The same over RESP | `-ERR Cannot write: ...` | Fair, DX-25 |
| The same in the JavaScript SDK, REST and WebSocket | `StorageUnavailableError`, 503 | Good |
| Read with no copy reachable: REST, S3 | `503`, `Retry-After: 5` on REST | Fair, DX-24 |
| Health with one, and with three, of four storage nodes down | `Degraded`, `AtRisk`, `Unavailable`, with a summary, the start of repair, and why it waits | Good |
| Wrong cluster key | `LastError` | Good, or poor when the storage node was down, DX-05 |

### Settings and start

| Provoked | Answer | Verdict |
|---|---|---|
| Settings API: ranges, a seed that is not valid, down before suspect | `400` | Good |
| Controller: number, boolean, seeds, short key, mode, or driver `Disk` in variables or file | One line, stops | Good |
| Controller: key with spaces | One line, stops | Fair, DX-18 |
| Controller: file that does not parse | Unhandled exception | Poor, DX-03 |
| Controller: seeds missing with separate storage nodes, volume without label | Good text inside a stack trace | Fair, DX-09 |
| Controller: volume lost, started again at once | Wrong cause | Poor, DX-04 |
| Controller: CA file not found, wrong database password | Text of the framework | Poor, DX-09 |
| Storage node: key missing or short, port, backend, clock, or reserved space in variables; TLS without a file | One line, code 2 | Good |
| Storage node: label and ID differ, volume missing, volume in use, volumes disagree, settings file broken | One line | Good |
| Storage node: volume without permission or damaged label, certificate, port in use | Stack trace, code 1 | Poor, DX-02 |

### Storage node API

| Provoked | Answer | Verdict |
|---|---|---|
| Each of the five headers missing, clock, date, signature, nonce short or used again, body hash, `UNSIGNED-PAYLOAD` on a `POST` | `401 NotAuthorized`, one text for each | Good |
| Request for another storage node | `409 WrongStorageNode` | Good |
| Protocol 2.0 | `409 ProtocolMismatch` | Good |
| Shard exists | `409 Conflict`, "Compare it with HEAD, or write a higher generation" | Good |
| Frames out of order, unknown type, head not valid | `400 InvalidFrame`, with the number of the frame and the right order | Good |
| Chunk does not match its CRC32C | `400 ChecksumMismatch` | Good |
| Body ends early | `500`, HTML | Poor, DX-07 |
| Head and path differ, volume, `deferFlush`, `firstChunk`, `skip`, token, or list of shards not valid | `400 BadRequest` | Good |
| Shard index 300, generation 0 | `400`, "The path names no shard" | Fair: the ranges are not given |
| Content type | `415 UnsupportedMediaType` | Good |
| Range after the end | `416 RangeNotSatisfiable` | Good |
| Missing shard, unknown route or method | `404 NotFound` | Good |
| Damaged shard | `500 ShardCorrupt` framed; raw, the connection ends early, as documented; a finding in the status | Good |
| Too many requests | `429`, `Retry-After: 1`, names the setting | Good |
| Memory full | `507 InsufficientStorage`, names the setting | Good |
| Volume not writable | `503 VolumeReadOnly`, and the reason in the status | Good |

## Diagrams

`docs/ARCHITECTURE.md` against the compose files of `753ad9c3`. The 9 Mermaid blocks (one in `README.md`, seven in `docs/ARCHITECTURE.md`, one in
`docs/STORAGE.md`) were rendered with `@mermaid-js/mermaid-cli` 12.2.0, without an error.

| Diagram | Compared with | Result |
|---|---|---|
| Memory | `compose.memory.yaml` | Agrees. The published telemetry ports (4327, 4328, 9091, 3201, 3101) are in the text below it, and are right |
| Durable, single node | `compose.single.yaml` | Controller, PostgreSQL, dashboard, ports, and volumes agree. Telemetry is missing, DX-26 |
| Durable, scale-out | `compose.yaml` | Agrees: six storage nodes in zones a, b, and c as set, 8010, every published port, databases, and volumes |
| Durable behind Warden | `compose.warden.yaml` | Agrees. Prometheus and Tempo on 127.0.0.1 and the `bench` profile are only in the text |
| Memory behind Warden | No compose file | Says so |
| `README.md`, `docs/STORAGE.md` | `compose.yaml` | Agree as outlines |

Nothing is drawn that a compose file does not have. In the pictures, one dotted arrow of each of the two large diagrams came out solid (collector to Tempo,
and in the Warden diagram also the second Warden to the collector). The source has them dotted, so that is the renderer.

## Not covered

- The WebSocket clients of the C# and Python SDKs, and retiring through an SDK.
- `StorageUnavailable` in the C# and Python SDKs; a read without any copy over WebSocket, MCP, and RESP. Controller 1 answered from its cache, and the
  RESP check had no mapped container.
- `503 InventoryNotReady`, cancelling a reprotect or a plan while it runs, a second purge while one runs, and retiring a volume.
- The converter for existing data, the OpenAPI document, and Warden.
- The compose stacks were read, not started.

## Fixes

Made on the same day, and checked by the suites StorageAdmin, StorageNode, StorageCluster, and ModeSettings, and by starting processes with
each fault.

| Finding | Now |
|---|---|
| DX-01 | Unknown members and query parameters of the storage routes are `400` and the known ones are named. So are unknown settings, except names that `GET` answers. `PUT .../protection` needs a body, and a WebSocket message needs `Operation` |
| DX-02 | One line that names the volume, the port, or the certificate with its setting, and code 2 |
| DX-03 | One line with the file, the path in it, and the line; code 2. It does not list the values that are allowed |
| DX-04 | A volume without a label is reported first when the database has extents, and the text names both possible causes |
| DX-05 | `LastError` is the latest reason. The check also showed that a storage node attached directly lost its reason; fixed too |
| DX-06 | A policy that needs storage nodes in RAM can be created. It is checked when it becomes the default and when a container gets it |
| DX-07, DX-10, DX-11, DX-12, DX-13, DX-16, DX-17, DX-18 | As proposed |
| DX-09 | One line on standard error. The stack trace is logged at debug level for failures that explain themselves. The CA file is named with its setting |
| DX-20 | A warning in the log |
| DX-21 | Emptying `DistributedSeeds` is refused while separate storage nodes are in use. The answer for `DistributedScrubIntervalHours` is unchanged |
| DX-22, DX-23, DX-25, DX-26 | Documented |

Fixed later, as the maintainer decided on 2026-12-19:

| Finding | What was done |
|---|---|
| DX-08 | `400 InvalidFrame`, and nothing is stored. Shards that are on a volume already are still read |
| DX-14 | All REST answers, also of storage nodes and PepperX.Warden, carry apostrophes and letters outside ASCII as they are. Emoji stay escaped |
| DX-15 | `Mcp.Hostname` is `127.0.0.1` by default, and `PEPPERX_MCP_HOSTNAME` sets it |
| DX-19 | One warning in the log for each name that is not a setting and each number out of range, with the value that is used. Variables that are misspelled are still ignored |
| DX-24 | `Cannot read object 'a.jpg' in container 'photos': ...`. RESP leaves the container out, because a client behind PepperX.Warden knows it by another name. S3 keeps Amazon's kind of message. The ID of the extent is in the log |

They were open before for these reasons:

- **DX-08.** Storage nodes do not check bytes after the end frame, or the sizes in the head. Only a controller with the cluster key can send them.
- **DX-14.** The JSON encoder belongs to the serialization library that all responses use.
- **DX-15.** Older than this work. `docs/MCP_API.md` explains it.
- **DX-19.** Settings files are not checked for misspelled names or for values that are moved into range.
- **DX-24.** The storage layer does not know the key of the object it reads, so the message would have to be completed above it.
