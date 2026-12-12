# PepperX JavaScript SDK

Typed TypeScript client for [PepperX](../../README.md). Two clients ship in the package:

- **`PepperXClient`**: the native REST surface, built on the platform `fetch` API (no `axios`).
- **`PepperXWebsocketClient`**: the same operations over one persistent connection, with many
  requests in flight at once, plus push notifications when objects change.

Both cover objects and containers, native Redis data types (typed values, the command interface,
and transactions), backups, and the server mode. See [Data types](#data-types).

Every method returns a typed object. Server errors throw `PepperXError` (or a subclass such as
`CommandError`), which carries the server's `ApiError` classification and HTTP status code, so you
branch on values rather than parsing message text.

PepperX is unauthenticated by design. It is backend infrastructure, and access control belongs to
the application in front of it. Against a bare node there are no credentials to configure; to reach
PepperX through PepperX.Warden, see [Authenticating through Warden](#authenticating-through-warden).

## Install

```bash
npm install @joelchristner/pepperx-sdk
```

Requires Node 18 or newer (for the built-in `fetch`), or any modern browser.

## Quickstart

```ts
import { PepperXClient } from '@joelchristner/pepperx-sdk';

const client = new PepperXClient('http://127.0.0.1:8000');

await client.createContainer('photos');

const written = await client.writeObject(
  'photos',
  '2026/07/cat.jpg',                       // keys may contain slashes
  new Uint8Array(await file.arrayBuffer()),
  {
    contentType: 'image/jpeg',
    labels: ['animal', 'cute'],
    tags: { team: 'mammals' },
    metadataObject: { camera: 'X100V', iso: 400 },   // freeform JSON metadata
  },
);

const read = await client.readObject('photos', '2026/07/cat.jpg');
console.log(read!.data.length, 'bytes, sha256', read!.sha256);
console.log(read!.etag, read!.lastModifiedUtc);       // the validators S3 reports too
```

A REST read also returns the object's `etag` (quoted, the value S3 reports) and `lastModifiedUtc`; the node honors
`If-Match`, `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` on its object routes (`docs/REST_API.md`,
Conditional reads), and a failed `If-Match` is a `PepperXError` with `errorType` `PreconditionFailed` (412).

### Searching by labels and tags

Both filters use AND semantics: every label listed must be present, and every tag key must be
present with the given value.

```ts
const found = await client.enumerateObjects('photos', {
  labels: ['animal'],
  tags: { team: 'mammals' },
  maxResults: 50,
});

console.log(found.totalRecords, 'matches,', found.recordsRemaining, 'remaining');
for (const item of found.objects) {
  console.log(item.key, item.sizeBytes, item.labels);
}
```

`client.search({ ... })` runs the same query across every container; set `containers` to narrow it.

### Streaming

Reading returns a `ReadableStream`, so large objects never have to be held in memory:

```ts
const stream = await client.openObject('backups', 'archive.tar');
const reader = stream!.getReader();
for (;;) {
  const { done, value } = await reader.read();
  if (done) break;
  process(value);
}
```

Passing a `ReadableStream` to `writeObject` sends chunked transfer-encoding, which the server
materializes before storing. Passing a `Uint8Array`, `Blob`, or string declares a length and streams
straight through to storage.

### Handling errors

```ts
import { PepperXError } from '@joelchristner/pepperx-sdk';

try {
  await client.createContainer('photos');
} catch (error) {
  if (error instanceof PepperXError && error.errorType === 'Conflict') {
    // Already exists.
  } else {
    throw error;
  }
}
```

Through PepperX.Warden, a refusal carries one of Warden's codes instead of PepperX's, and `errorType` classifies it:
`AuthenticationFailed` is `NotAuthorized`, `AuthorizationDenied` is `Forbidden` (`NotAuthorized` at status 401),
`TenantRequired` is `BadRequest`, and so on (`WARDEN_ERROR_TYPES`). A code the SDK does not know is classified by the
HTTP status (`errorTypeForStatus`); `classifyError(code, status)` does both.

Reads of missing resources resolve to `null` rather than throwing: `readContainer`, `readObject`,
`readObjectMetadata`, `openObject`, and `updateExpiry`.

### Object expiry

Any object can carry an absolute UTC expiry. Expired objects disappear immediately from reads,
existence checks, and listings, even before the server's background sweeper deletes them. Set at
most one of `ttlSeconds`, `expiresUtc`, or `noExpiry` on a write:

```ts
const written = await client.writeObject('sessions', 'abc', bytes, { ttlSeconds: 600 });
console.log(written.expiresUtc);                       // Date, about ten minutes from now

await client.writeObject('sessions', 'def', bytes, { expiresUtc: new Date('2026-12-31T23:59:59Z') });

const metadata = await client.readObjectMetadata('sessions', 'abc');
console.log(metadata!.expiresUtc);                     // also on readObject(...).expiresUtc
```

A plain overwrite replaces the expiry; a metadata update keeps it. Change an existing object's
expiry with `updateExpiry`, optionally guarded by a condition (`Always`, `IfNoExpiry`,
`IfHasExpiry`, `IfGreater`, `IfLess`; no expiry counts as infinitely far away):

```ts
// Extend only, never shorten.
const result = await client.updateExpiry('sessions', 'abc', { ttlSeconds: 3600, condition: 'IfGreater' });
if (result === null) {
  // The object does not exist or has already expired; it cannot be revived.
} else if (!result.applied) {
  // The condition was not met; result.expiresUtc is unchanged.
}

await client.updateExpiry('sessions', 'abc');                   // clear: never expires
await client.updateExpiry('sessions', 'abc', { ttlSeconds: 0 }); // expire now
```

A container can apply a default time-to-live to every write that specifies no expiry
(`noExpiry: true` opts a write out):

```ts
await client.createContainer('cache', undefined, { defaultTtlSeconds: 3600 });
await client.setContainerDefaultTtl('cache', 300);   // change it
await client.setContainerDefaultTtl('cache', null);  // clear it
```

## Data types

PepperX stores native Redis data types next to plain objects: hashes, lists, sets, sorted sets,
streams, JSON documents, Bloom and Cuckoo filters, Count-min sketches, Top-K, t-digest, time series,
and vector sets. Both clients reach them in two ways: as a typed value envelope you read and write
whole, and through the command interface, which runs one Redis command at a time.

### Reading and writing values

`readValue` returns a `ValueReadResult`. For a structured value, `value` is a typed class
(`HashValue`, `ListValue`, `SetValue`, `SortedSetValue`, `StreamValue`, `JsonValue`,
`BloomFilterValue`, `CuckooFilterValue`, `CountMinSketchValue`, `TopKValue`, `TDigestValue`,
`TimeSeriesValue`, or `VectorSetValue`); for a string, `data` holds its bytes. `readValueAs` checks
the type for you and throws a `TypeError` when the key holds something else.

```ts
import { HashValue, SortedSetValue } from '@joelchristner/pepperx-sdk';

await client.writeValue('app', 'session:42', new HashValue({ fields: { user: 'ada', cart: '3' } }), {
  ttlSeconds: 1800,
  labels: ['session'],
});

const session = await client.readValueAs('app', 'session:42', 'Hash');
console.log(session?.fields.user, session?.count);

await client.writeValue('app', 'podium', new SortedSetValue({
  entries: [{ member: 'gold', score: 1 }, { member: 'silver', score: 2 }],
}));
```

Writing an envelope replaces whatever the key held, of any type, the way `SET` does in Redis. An
envelope with no members deletes the key, and the write result then has `deleted` set. A plain
`writeObject` always stores a string, even when the payload is JSON.

Large values page: `readValue(container, key, { offset, count })` returns one page, with
`memberCount` always the total, and `readValuePages` walks the whole value:

```ts
for await (const page of client.readValuePages('app', 'big-hash', 1000)) {
  const hash = page.value as HashValue;
  // ...
}
```

Notes on the envelope classes:

- When any member is not valid UTF-8, the envelope's `encoding` is `Base64` and every string in it
  is base64; `value.decodeText(text)` returns the bytes.
- Sorted-set scores may be `Infinity` and `-Infinity`; they travel as `"inf"` and `"-inf"`.
- Stream entries keep a flat `fields` list because Redis allows repeated field names;
  `entry.fieldMap()` gives a map.
- Sketches (Bloom, Cuckoo, Count-min, Top-K, t-digest) are opaque. Their `data` is base64 of the
  sketch, `parameters` and `info` are informational, and writing one back copies it exactly.
- Every read reports a `version`, also present on metadata and write results. Use it to watch a key
  in a transaction.

### The command interface

`executeCommand(container, key, command, ...args)` runs one Redis command and returns a
`CommandReply`. The key goes in its own argument, never in `args`; pass `null` for keyless commands
such as `FT.SEARCH` or `XREADGROUP`. The container is created if it does not exist.

```ts
await client.executeCommand('app', 'visits', 'INCRBY', 5);
const reply = await client.executeCommand('app', 'session:42', 'HGETALL');
for (const [field, value] of reply.asMap()) console.log(field, value.asString());
```

`CommandReply` helpers: `asInteger`, `asDouble` (including `inf`, `-inf`, and `nan`), `asString`,
`asBytes`, `asBoolean`, `asArray`, `asMap` (from an object, a list of pairs, or a flat list), and
`isNull`. Binary replies arrive base64 with `replyEncoding` set; the helpers decode them. A
`Uint8Array` argument switches the whole command to base64 arguments for you; you can also call
`executeCommandRequest` with `argumentEncoding: 'Base64'` and base64 strings.

Blocking, pub/sub, connection, server, scripting, and transaction-control commands are refused with
`CommandNotAllowedError`.

### Convenience wrappers

Each wrapper is a thin call to the command interface and exists on both clients:

| Family | Methods |
|---|---|
| Strings and keys | `increment`, `keyType` |
| Hashes | `hashSet`, `hashGet`, `hashGetAll`, `hashDelete`, `hashIncrementBy` |
| Lists | `listPush`, `listPop`, `listRange`, `listLength` |
| Sets | `setAdd`, `setRemove`, `setMembers`, `setIsMember` |
| Sorted sets | `sortedSetAdd`, `sortedSetIncrementBy`, `sortedSetScore`, `sortedSetRange`, `sortedSetRank` |
| Streams | `streamAdd`, `streamRange`, `streamLength`, `streamCreateGroup`, `streamReadGroup`, `streamAck` |
| JSON | `jsonSet`, `jsonGet` |
| Bloom filters | `bloomReserve`, `bloomAdd`, `bloomExists` |
| Time series | `timeSeriesCreate`, `timeSeriesAdd`, `timeSeriesRange` |
| Vector sets | `vectorAdd`, `vectorSimilar` |
| Query Engine | `searchIndex`, `aggregateIndex`, `listIndexes`, `indexInfo` (raw replies), `searchIndexInfo` (typed) |

```ts
await client.sortedSetAdd('game', 'leaderboard', { ada: 120, grace: 99.5 });
const top = await client.sortedSetRange('game', 'leaderboard', 0, 9, true);

await client.streamCreateGroup('app', 'events', 'workers');
await client.streamAdd('app', 'events', { kind: 'signup', user: 'ada' });
const batch = await client.streamReadGroup('app', 'events', 'workers', 'worker-1', 10);
await client.streamAck('app', 'events', 'workers', ...batch.map((e) => e.id));

await client.vectorAdd('app', 'docs', 'doc:1', [0.9, 0.1, 0.0], { topic: 'cats' });
const similar = await client.vectorSimilar('app', 'docs', [1, 0, 0], 5);
```

The Query Engine wrappers are named `searchIndex` and `aggregateIndex` because `search` already
searches objects by key, label, and tag.

`searchIndexInfo` runs `FT.INFO` and returns a `SearchIndexInfo`: the index name, key type and
prefixes, document and term counts, `indexing` and `percentIndexed` for background indexing, and the
schema as `SearchIndexAttribute` entries (identifier, attribute name, type, keyed `options` such as
`WEIGHT` or `SEPARATOR`, and value-less `flags` such as `SORTABLE` or `NOSTEM`). Every other field
stays in `fields` under Redis's name. On the REST client, `readIndexInfo` reads the same report from
`GET /v1.0/containers/{container}/indexes/{name}` and resolves null for a missing index.

```ts
const info = await client.searchIndexInfo('app', 'idx:products');
const ready = !info.indexing;
const sortable = info.attribute('price')?.sortable ?? false;
```

### Binary keys and the empty key

A key is a byte string, as in Redis. Every method that takes a key accepts a `string` (sent as
UTF-8) or a `Uint8Array` (sent as exact bytes); the type is `ObjectKey`. The empty key `""` is a
valid key on the command interface.

```ts
const raw = new Uint8Array([0xff, 0x00, 0x61]);
await client.executeCommand('app', raw, 'SET', 'binary');   // KeyBase64 on the wire
await client.executeCommand('app', '', 'SET', 'empty');     // "Key": "", the empty key
await client.executeCommand('app', null, 'FT._LIST');       // null or omitted: keyless

await client.writeObject('app', raw, 'payload');            // ?keyBase64=/wBh
const meta = await client.readObjectMetadata('app', raw);
```

How keys travel:

- A `string` key goes in `Key` (JSON) or `?key=` (REST). A string holding a lone surrogate has no
  UTF-8 form and is refused with a `TypeError`; pass such a key as bytes.
- A `Uint8Array` key always goes in `KeyBase64` (standard base64), on the REST object routes and
  `/command` as `?keyBase64=`, in the WebSocket envelope, in transaction commands, and in `watch`
  entries, even when its bytes are valid UTF-8. An empty `Uint8Array` is sent as `"Key": ""`.
- `""` and an empty `Uint8Array` are the empty key; `null` and `undefined` mean no key. The SDK
  never drops `""`.
- A `Uint8Array` among a command's `arguments` (a `RENAME` destination, for example) makes the SDK
  send every argument as base64 with `ArgumentEncoding: "Base64"`.

Reading keys back: every model that names a key (`ObjectMetadata`, `ObjectWriteResult`,
`ObjectExpiryResult`, `ObjectEvent`, `TopKeyEntry`, `ValueReadResult`) has `key` and `keyBytes`.
When the server sends a key that is not valid UTF-8, `key` is null and `keyBytes` holds the bytes
(the server sends `Key: null` with `KeyBase64`). For a text key both are set, and for the empty key
`key` is `""`. Time series envelopes have `sourceKey`/`sourceKeyBytes` and, on each rule,
`destinationKey`/`destinationKeyBytes`; `SearchIndexInfo` has `prefixes` and `prefixBytes`.

```ts
const page = await client.enumerateObjects('app');
for (const o of page.objects) {
  console.log(formatKey(o));                       // redis-cli form: "\xff\x00a", or ""
  await client.deleteObject('app', keyOf(o));       // keyOf gives the string, or the bytes
}
```

Helpers: `formatKey` (redis-cli quoted form for display), `keyOf` (the key to pass back),
`keyToBytes`, `keyBytesToText` (null when not valid UTF-8), `isTextKey`, `isEmptyKey`, `readKey`,
`keyToWire`, `keyToQuery`, and `EMPTY_KEY_MESSAGE`.

Where the empty key works: the command interface (`executeCommand`, `executeCommandRequest`,
`executeTransaction`, the convenience wrappers) over REST and WebSockets. The object methods
(`writeObject`, `readObject`, `readObjectMetadata`, `updateExpiry`, `deleteObject`, `readValue`,
`writeValue`, and their WebSocket forms) cannot address it: the server answers 400 with
"The empty key is reachable only over RESP and the command interface." and the SDK raises a
`PepperXError` carrying that message. Listings still return the empty key, as `key: ""`.

Over the command interface, replies that hold keys (`SCAN`, `KEYS`, `FT.SEARCH` ids) arrive base64
when any key in them is binary; read them with `asBytes()`.

### Transactions

`executeTransaction` runs commands atomically, as `MULTI`/`EXEC`. With `watch`, it runs only if
every watched key still has the version you read (0 means the key did not exist); otherwise
`executed` is false and `replies` is null.

```ts
const before = await client.readValue('shop', 'stock:42');
const result = await client.executeTransaction('shop', {
  watch: [{ key: 'stock:42', version: before!.version }],
  commands: [
    { key: 'stock:42', command: 'DECRBY', arguments: [1] },
    { key: 'orders', command: 'RPUSH', arguments: ['order-981'] },
  ],
});
if (!result.executed) {
  // Someone else changed the stock; read again and retry.
}
```

A command that fails at run time (for example `WRONGTYPE`) is reported in place, with
`reply.isError` and `reply.errorMessage`, and later commands still run, as in Redis. A command that
does not parse discards the whole transaction with a `CommandError` starting `EXECABORT`.

### Backups

Backups reference the extents of every object at one point in time, so no payload is copied.

```ts
const backup = await client.createBackup({ name: 'nightly', container: 'app' });
const page = await client.listBackups(100, null, 'app');
await client.restoreBackup(backup.id, { targetContainer: 'app-restored' });
await client.deleteBackup(backup.id);
```

`createBackup(request, true)` on the REST client returns at once with the backup in state
`Creating`; poll `readBackup` to follow it. A Memory-mode node refuses backups with
`NotSupportedInModeError`.

### Server mode and memory

A node runs in `Durable` mode (PostgreSQL and extent files, persistent) or `Memory` mode (held in
memory, lost when the process stops). `mode()` and `healthInfo()` report it, and `statistics()`
includes it along with a `memory` section on a Memory-mode node.

```ts
if ((await client.mode()) === 'Memory') {
  const memory = await client.memoryStatistics();
  const top = await client.topKeys(20);
}
```

`memoryStatistics` and `topKeys` call `GET /v1.0/admin/memory` and `/v1.0/admin/memory/top-keys`,
and the WebSocket client's `memoryStatistics` uses the `Memory` operation. A Durable node answers
them without an error: the result has `applicable: false`, zero counters, and no keys, because
Durable mode has no memory limit. Check `applicable` before reading the numbers. Restarting a
Memory-mode node discards its data, so `restart()` there throws `DataLossConfirmationRequiredError`
unless you pass `restart(true)`. `topKeys(count, container, valueType)` filters by value type, and the
WebSocket client has `topKeys` too (the `MemoryTopKeys` operation).

`updateMemory` changes a Memory-mode node's limit, eviction policy, or sampling at once, as Redis
`CONFIG SET` does (REST `PUT /v1.0/admin/memory`, WebSocket `MemoryUpdate`). A Durable node throws
`NotSupportedInModeError`.

```ts
const after = await client.updateMemory({ evictionPolicy: 'allkeys-lru' });
```

### Settings

`readSettings()` returns the node's settings, including the `memory`, `structuredValues`, and
`respDataTypes` blocks. `updateSettings()` applies a partial update and saves it to the node's
settings file; only the fields you set are sent. The result lists what took effect at once in
`appliedLive` and what waits for the next start in `restartRequired` (both by settings-file path,
such as `Storage.Memory.EvictionPolicy`). `warnings` carries only the data-loss notice of a mode
switch. `mode` is the mode in the settings file, which can differ from the running mode until the
node restarts.

```ts
const updated = await client.updateSettings({ respNotifyKeyspaceEvents: 'KEA', memoryLockStripes: 8192 });
console.log(updated.appliedLive, updated.restartRequired);
```

`statistics()` also reports `keysByType` and a `snapshots` section (structured-value snapshot lag and
counters; `applicable` is false on a Memory-mode node).

### Errors for data types

| Error class | `errorType` | Status | When |
|---|---|---|---|
| `InsufficientStorageError` | `InsufficientStorage` | 507 | Memory mode is full and nothing can be evicted |
| `NotSupportedInModeError` | `NotSupportedInMode` | 409 | Backups or rehydrate in Memory mode; changing memory settings (`PUT /v1.0/admin/memory`) in Durable mode |
| `DataLossConfirmationRequiredError` | `DataLossConfirmationRequired` | 409 | Restarting a Memory-mode node without confirmation |
| `InvalidValueEnvelopeError` | `InvalidValueEnvelope` | 400 | A malformed envelope; `jsonPath` names the element, for example `$.Value[0].Score` |
| `CommandError` | `CommandError` | 400 | Redis returned an error; `redisMessage` is its text verbatim |
| `CommandNotAllowedError` | `CommandNotAllowed` | 400 | The command is not allowed on the command interface |

Every one extends `PepperXError`, so existing `catch` blocks keep working.

## Versioning

A container can keep every version of its objects, as an Amazon S3 bucket does. It is `Unversioned` (the default),
`Enabled` (an overwrite keeps the previous version, now *noncurrent*, and a delete leaves a *delete marker*), or
`Suspended` (new writes get version `null`). Once versioned it can never return to `Unversioned`. Structured values
keep every version too: each command that changes a hash, list, or other Redis type keeps a copy of the value as it
was, and reading one of those versions by ID returns its JSON envelope, as a read of the current value does.

```ts
await client.setVersioning('docs', 'Enabled');                  // getVersioning reads it back

const first = await client.writeObject('docs', 'report.txt', 'draft');
const second = await client.writeObject('docs', 'report.txt', 'final');
// first.versionId and second.versionId: 32-character version IDs ("null" in an unversioned container)

// One page, newest first within a key; or follow the markers with versionPages / allVersions.
const page = await client.listVersions('docs', { prefix: 'report', maxResults: 100 });
for await (const version of client.allVersions('docs', { prefix: 'report' })) {
  console.log(version.versionId, version.isLatest, version.isDeleteMarker);
}

// Read, check, or inspect an old version.
const old = await client.readObject('docs', 'report.txt', { versionId: first.versionId });
const meta = await client.readObjectMetadata('docs', 'report.txt', { versionId: first.versionId });

// A delete without versionId leaves a delete marker: the key reads as absent.
const deleted = await client.deleteObjectResult('docs', 'report.txt');
// deleted.deleteMarkerCreated === true, deleted.versionId is the marker's

// Undelete by removing the marker, or restore any version as a new current version.
await client.deleteObject('docs', 'report.txt', { versionId: deleted!.versionId! });
const restored = await client.restoreVersion('docs', 'report.txt', first.versionId);

// Retention: replaces all three values; an omitted number is cleared.
await client.setRetention('docs', { noncurrentVersionExpirationDays: 30, newerNoncurrentVersions: 5 });
```

| Method | Route |
|---|---|
| `getVersioning(container)`, `setVersioning(container, state)` | `GET`/`PUT .../versioning` |
| `getRetention(container)`, `setRetention(container, settings)` | `GET`/`PUT .../retention` |
| `listVersions(container, query)`, `enumerateVersions(container, query)` | `GET .../versions`, `POST .../versions/enumerate` |
| `versionPages(container, query)`, `allVersions(container, query)` | Every page or every version, following `nextKeyMarker` and `nextVersionIdMarker` |
| `readObject`, `openObject`, `readObjectMetadata`, `objectExists`, `deleteObject` with `{ versionId }` | The object routes with `versionId` |
| `updateObjectMetadata` with `versionId` | Applies only when it names the current version |
| `deleteObjectResult(container, key, { versionId })` | `DELETE .../object`, reporting `versionId`, `isDeleteMarker`, and `deleteMarkerCreated` |
| `restoreVersion(container, key, versionId)` | `POST .../object/restore` |
| `createBackup({ includeVersions: true })` | Backs up noncurrent versions and delete markers too |

Writes report `versionId`; reads report it from `x-pepperx-version-id`; object metadata carries `versionId`,
`isLatest`, `isDeleteMarker`, `versionSequence`, and `noncurrentSinceUtc`. The container record carries
`versioningState`, the three retention settings, and `noncurrentVersionCount`, `noncurrentBytes`, and
`deleteMarkerCount`.

A read of a missing object still resolves `null`; with a `versionId`, an unknown version throws
`NoSuchVersionError` (404). Reading or restoring a delete marker by its version ID throws `MethodNotAllowedError` (405),
and `objectExists` resolves false for it. Asking for `Unversioned` after versioning throws
`InvalidVersioningTransitionError` (400). All three extend `PepperXError`.

The WebSocket client has the same methods (`ContainerVersioningRead`, `ContainerVersioningUpdate`,
`ContainerRetentionRead`, `ContainerRetentionUpdate`, `ObjectVersionList`, `ObjectVersionRestore`, and `VersionId` on
`ObjectRead`, `ObjectReadMetadata`, and `ObjectDelete`). Its `listVersions(container, query, key)` takes an optional key
to list only that key's versions, and its `deleteObjectResult` also reports `promotedVersionId`.

Through PepperX.Warden, permanently deleting a version or a delete marker needs `ObjectVersion:Delete` (resource type
`objectVersion`); reading and listing versions need `Object:Read`. Warden audits such deletes as
`objectVersionDeleted`.

See `examples/versioning.mjs` for a narrated walkthrough.

## WebSockets

Browsers supply a `WebSocket` global; on Node, pass an implementation such as [`ws`](https://www.npmjs.com/package/ws):

```ts
import WebSocket from 'ws';
import { PepperXWebsocketClient } from '@joelchristner/pepperx-sdk';

const client = new PepperXWebsocketClient('ws://127.0.0.1:8002/', { WebSocketImpl: WebSocket });
await client.connect();

await client.createContainer('events');
await client.writeObject('events', 'e-1', new TextEncoder().encode('payload'));

// Concurrent calls on one connection are correlated by request id.
await Promise.all(Array.from({ length: 16 }, () => client.health()));

await client.close();
```

The WebSocket client supports the same expiry options on `writeObject` and `createContainer`, plus
`updateExpiry`. `readObjectResult` returns the payload together with its expiry.

### Change notifications

Subscribe a connection to object changes and receive them as listener callbacks. Event types are
`Written`, `MetadataUpdated`, `Deleted`, `ExpiryChanged`, `Expired`, and `Modified` (a command
changed a structured value in place; `event.command` names it, for example `hset`, and
`event.valueType` and `event.version` describe the result). Every filter field is optional, including
`valueTypes`, which limits events to keys of the listed value types.

```ts
const stop = client.onNotification(({ subscriptionId, event }) => {
  console.log(event.eventType, event.containerName, event.key, event.expiresUtc);
});

client.onOverflow(({ droppedEvents }) => {
  // This connection fell behind and events were dropped; resynchronize, for example by re-listing.
});

const subscriptionId = await client.subscribe({
  containers: ['events'],
  keyPrefix: 'logs/',
  eventTypes: ['Written', 'Deleted'],
});

// ...

await client.unsubscribe(subscriptionId);  // or unsubscribe() to end every subscription
stop();                                    // remove the listener
```

Delivery is at-most-once with no replay, events fan out from every node in a cluster, and
subscriptions end when the connection closes. The subscribe reply always arrives before that
subscription's first event. Errors thrown by a listener are swallowed so they cannot disrupt the
connection.

## Analytics

The node's built-in analytics (see [ANALYTICS.md](../../docs/ANALYTICS.md)): request counts, errors,
throughput, and latency split into time to first byte and total, for every protocol, plus gauges,
slow requests, and top keys. `PepperXClient` has `analyticsSeries`, `analyticsBreakdown`,
`analyticsHistogram`, `analyticsGauges`, `analyticsLive`, `analyticsSlowRequests`,
`analyticsTopKeys`, `analyticsCatalog`, and `resetAnalytics(confirm)`. `PepperXWebsocketClient` has
the same reads through the `Analytics` operation; reset is REST only.

Each read takes an optional `AnalyticsQuery`: `range` (`'hour'`, `'day'`, `'week'`, `'month'`) or
`fromUtc` and `toUtc`, `bucketMinutes`, filters (`protocols`, `operations`, `container`, `node`,
`statusClass`, `excludeStatus`), `groupBy`, `top`, `latency` (`'ttfb'` or `'total'`), and `excludeBlocking`. Every
windowed response carries `mode`, `fromUtc`, `toUtc`, `bucketMinutes`, `resolution`, `partial`, and
`nodes`.

Watch your traffic:

```ts
import { PepperXClient } from '@joelchristner/pepperx-sdk';

const client = new PepperXClient('http://127.0.0.1:8000');

// Requests per protocol over the last hour, one point per minute
const requests = await client.analyticsSeries('requests', { range: 'hour', groupBy: 'protocol' });
console.log(`${requests.totals.count} requests, peak ${requests.totals.peakRequestsPerSecond}/s`);
for (const series of requests.series) {
  console.log(series.name, series.points.reduce((sum, p) => sum + p.count, 0));
}

// The slowest operations of the day by p99 time to first byte
const slowest = await client.analyticsBreakdown('operation', { range: 'day' }, 'p99', 5);
for (const row of slowest.rows) {
  console.log(row.protocol, row.operation, row.ttfb?.p99Ms, 'ms to first byte');
}

// Hot keys; applicable is false when Analytics.CaptureKeys is off
const hot = await client.analyticsTopKeys(undefined, 10);
for (const key of hot.keys) {
  console.log(key.containerName, key.key ?? key.keyBase64, key.estimatedCount);
}
```

Top keys, slow requests, and the live upload list carry `key` and `keyBase64` (a key that is not
valid text has `key: null`), and `keyBytes` holds the key's bytes either way. Enum values the SDK
does not know read as `null`. The settings block is `ServerSettings.analytics`, and
`updateSettings` takes the flat fields `analyticsEnabled` through `analyticsCaptureClients`:

```ts
const updated = await client.updateSettings({ analyticsCaptureKeys: false });
console.log(updated.appliedLive); // ['Analytics.CaptureKeys']
```

## Authenticating through Warden

PepperX.Warden adds authentication, roles, and tenants in front of PepperX. A client sends no
credentials unless you ask it to; pass `auth` to turn it on:

```ts
// A user session: signs in with POST /v1.0/token and refreshes before the token expires.
const client = new PepperXClient('http://127.0.0.1:8000', {
  auth: { email: 'ada@example.com', password, tenantId },
});

// Other modes.
{ token, tenantId }                                  // fixed bearer token (useXTokenHeader for x-token)
{ accessKey, secretKey, exchange: true }             // credential exchanged for a session
{ accessKey, secretKey, tenantId }                   // x-access-key and x-secret-key
{ accessKey, secretKey, tenantId, sign: true }       // HMAC-SHA256 signed requests

// The WebSocket client can share the REST client's session. With `ws`, credentials travel as
// upgrade headers; in a browser set tokenInQuery to send the token as access_token instead.
const ws = new PepperXWebsocketClient('ws://127.0.0.1:8002/', { WebSocketImpl: WebSocket, auth: client.authenticator! });
```

`tenantId` is sent as `x-tenant-guid`. Token helpers call Warden's token routes directly:
`issueToken`, `issueCredentialToken`, `refreshToken`, `revokeToken`, `validateToken`,
`tokenDetails`, `whoAmI`, and `logout`. `signatureHeaders` and `canonicalForUrl` expose the signing
function on its own; it matches Warden's signer byte for byte (checked against
`sdk/fixtures/auth/signing-vectors.json`, which Warden's test suite generates).

## Managing Warden

`WardenManagementClient` covers Warden's management API, which listens on its own port (9000 by
default). Sign in with any `auth` option above, or pass an administrator API key (`x-api-key`, accepted
on the management port only). `auth` and `apiKey` are mutually exclusive.

```ts
import { WardenManagementClient } from '@joelchristner/pepperx-sdk';

// The bootstrap administrator: no tenantId. Token routes go to the management URL. admin@pepperx / password
// are Warden's public development defaults: change the password in production.
const warden = new WardenManagementClient('http://127.0.0.1:9000', {
  auth: { email: 'admin@pepperx', password: 'password' },
});
// Or: new WardenManagementClient('http://127.0.0.1:9000', { apiKey: process.env.WARDEN_ADMIN_KEY });

await warden.health();                   // no credentials needed; ready() also returns its body on 503
const me = await warden.whoAmI();        // principalType, isAdmin, isTenantAdmin, roles, permissions
```

System collections hang off the client (`accounts`, `administrators`, `tenants`, `audit`,
`requestHistory`); everything inside a tenant hangs off `tenant(id)`:

```ts
const tenant = await warden.tenants.create({ name: 'acme' });
const acme = warden.tenant(tenant.id);

const user = await acme.users.create({ email: 'ada@acme.test', password: 'S3cret-pass!' });
await acme.userRoleAssignments.create({ userId: user.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
await acme.users.update(user.id, { firstName: 'Ada' });   // fields left out keep their values
await acme.users.read('usr_missing');                      // null when missing (or in another tenant)
```

The tenant scope has `users`, `credentials`, `sessions`, `roles` (with `builtIn()` and `clone()`),
`permissions`, `rolePermissionMaps`, `userRoleAssignments`, `userRoleMaps`,
`credentialScopeAssignments`, `audit`, and `containers` (with `adopt`, `release`, and
`setRespIndex`). The client also has `containerFindings()`, `getSettings()`, `updateSettings()`, and
`restart()`. Node status and drain (`/v1.0/proxy/...`) are not wrapped yet; call them over HTTP as
`docs/WARDEN_REST_API.md` shows.

### Paging

Every collection has `list(query)` (`GET` with query parameters), `enumerate(query)`
(`POST .../enumerate` with a JSON body), and `all(query)`, an async iterator that follows
`continuationToken` until the last page:

```ts
const page = await acme.users.list({ maxResults: 2 });
const next = await acme.users.list({ maxResults: 2, continuationToken: page.continuationToken ?? undefined });
for await (const u of acme.users.all({ maxResults: 100, ordering: 'createdAscending' })) console.log(u.email);
```

### Credentials

Creating or rotating a credential returns its secret key once; afterwards only `secretKeyLast4` is
readable. A credential's rights are the intersection of its owner's rights and its own scope
assignments, so it needs both:

```ts
const { credential, secretKey } = await acme.credentials.create({ userId: user.id, name: 'ci', authMode: 'hybrid' });
await acme.credentialScopeAssignments.create({ credentialId: credential.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });

const data = new PepperXClient('http://127.0.0.1:8000', {
  auth: { accessKey: credential.accessKey, secretKey, tenantId: tenant.id, sign: true },
});
const rotated = await acme.credentials.rotate(credential.id);   // the old secret stops working
```

### Nukes

`tenants.nuke` deletes a tenant with its containers on the node, users, credentials, sessions, roles,
assignments, request history, and audit records. It requires the tenant ID again as an explicit
confirmation (never filled in for you) and is for system administrators only. `users.nuke` deletes a
user with its credentials, sessions, and assignments.

```ts
const result = await warden.tenants.nuke(tenant.id, tenant.id);   // WardenTenantNukeResult
await acme.users.nuke(user.id);                                   // WardenUserNukeResult
```

When containers remain, the tenant nuke throws a `WardenError` with code `TenantNukeIncomplete`;
`error.tenantNukeResult` says what was deleted and what remains.

Only system administrators (an administrator, an API key, or a user with `isAdmin`) may grant
`isAdmin` or nuke tenants. `isTenantAdmin` may be granted by system administrators or by the tenant's
own `isTenantAdmin` users, who may also nuke other users of their tenant (not themselves and not
`isAdmin` users). The `TenantAdmin` role alone is not enough for either, and a tenant administrator's
credential is not a tenant administrator.

### Errors

Failures throw `WardenError`, a `PepperXError` subclass with `code` (Warden's error code, such as
`AuthorizationDenied`, `Protected`, or `ConfirmationRequired`), `statusCode`, `errorType` (from the
status: `BadRequest`, `NotAuthorized`, `Forbidden`, `NotFound`, `Conflict`, and so on), `requestId`,
`traceId`, and `details`.

```ts
try {
  await acme.users.nuke(user.id);
} catch (error) {
  if (error instanceof WardenError && error.errorType === 'Forbidden') console.log(error.code, error.requestId);
  else throw error;
}
```

## Other protocols

PepperX also speaks S3, Redis RESP, and MCP. Those surfaces are best consumed with their standard
clients (the AWS SDK for JavaScript, `ioredis` or `node-redis`, and any MCP client) rather than
through this SDK. See the protocol references in the [repository root](../../README.md).

## Development

```bash
npm install
npm run build          # emits dist/ with .d.ts declarations
npm run lint           # type-check without emitting
npm run typecheck      # type-check the sources and tests, including test/types.check.ts

export PEPPERX_URL=http://127.0.0.1:8000
export PEPPERX_WS_URL=ws://127.0.0.1:8002/

npm test                        # unit tests always; live tests skip when no node is reachable (or it needs auth)
node examples/console.mjs       # narrated end-to-end walkthrough
node examples/datatypes.mjs     # data types walkthrough: leaderboard, session, queue, transaction, ...
node examples/versioning.mjs    # versioning walkthrough: overwrite, list, read old, delete, undelete, restore
```

Run the live tests once against a Durable node and once against a Memory node; tests that only apply
to one mode skip on the other. The binary-key and empty-key live tests (`test/keys.live.test.ts`) also
need a server with binary key support and run only with `PEPPERX_M24=1`. The versioning live tests
(`test/versioning.live.test.ts`) need a node with the versioning engine and run only with `PEPPERX_VERSIONING=1`.

The live tests run only when the node answers and serves data-plane requests: before running them the
suite (`test/live.ts`) lists containers with the configured credentials (none by default). When the server answers 401 or
403, as PepperX.Warden does without credentials, the live tests skip with that reason (for example "the
server at http://127.0.0.1:8000 requires authentication") instead of failing. Point `PEPPERX_URL` and
`PEPPERX_WS_URL` at a bare node, or set credentials to run them through Warden:

| Variable | Effect |
|---|---|
| `PEPPERX_URL`, `PEPPERX_WS_URL` | The node under test. Default `http://127.0.0.1:8000` and `ws://127.0.0.1:8002/`. |
| `PEPPERX_TOKEN` | Send this bearer token (a Warden session token) on every live request. |
| `PEPPERX_EMAIL`, `PEPPERX_PASSWORD` | Sign in for a Warden session, refreshed as needed. Used when `PEPPERX_TOKEN` is unset. |
| `PEPPERX_ACCESS_KEY`, `PEPPERX_SECRET_KEY` | Send a Warden credential's keys directly. Used when neither of the above is set. |
| `PEPPERX_TENANT` | Tenant GUID sent with the credentials above (`x-tenant-guid`), for example `default`. |

Through Warden, use a tenant administrator (or a user with equivalent roles) in the tenant named by
`PEPPERX_TENANT`. Node administration calls (statistics, nodes, memory, settings) and the node's own
health fields are not served to tenant users on Warden's data plane. The suite detects that from the
server (health without the node's `Status`, or 403/404 on `GET /v1.0/admin/statistics`) and skips the
node-admin tests with that reason; run them against a bare node.

The Warden suite (`test/warden.live.test.ts`) starts its own Memory-mode PepperX node and Warden on
free ports on 127.0.0.1 (SQLite, temporary directories) and stops them afterwards. It needs `dotnet`
on PATH and skips otherwise. It builds `src/PepperX.Server` and `src/PepperX.Warden.Server` first;
these variables change that:

| Variable | Effect |
| --- | --- |
| `PEPPERX_WARDEN_TESTS=0` | Skip the Warden suite. |
| `PEPPERX_WARDEN_SKIP_BUILD=1` | Use the existing Debug builds without running `dotnet build`. |
| `PEPPERX_NODE_DLL`, `PEPPERX_WARDEN_DLL` | Run these assemblies instead of the Debug builds. |
