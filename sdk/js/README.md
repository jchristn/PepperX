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
the application in front of it. Against a bare controller there are no credentials to configure; to reach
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

A REST read also returns the object's `etag` (quoted, the value S3 reports) and `lastModifiedUtc`, which
[conditional reads](#conditional-reads) and [conditional writes](#conditional-writes) compare against.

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

Errors with their own meaning have their own classes, all extending `PepperXError`: for example
`PreconditionFailedError` (412) and `ConditionalWriteConflictError` (409) for [conditional writes](#conditional-writes),
and `NoSuchVersionError` for [versions](#versioning).

Through PepperX.Warden, a refusal carries one of Warden's codes instead of PepperX's, and `errorType` classifies it:
`AuthenticationFailed` is `NotAuthorized`, `AuthorizationDenied` is `Forbidden` (`NotAuthorized` at status 401),
`TenantRequired` is `BadRequest`, and so on (`WARDEN_ERROR_TYPES`). A code the SDK does not know is classified by the
HTTP status (`errorTypeForStatus`); `classifyError(code, status)` does both.

Reads of missing resources resolve to `null` rather than throwing: `readContainer`, `readObject`,
`readObjectMetadata`, `openObject`, and `updateExpiry`.

### User metadata and content headers

A string object also carries the per-object fields S3 calls `x-amz-meta-*` and the standard content headers. They
belong to the object, not to a protocol: what S3 writes, the SDK reads, and the other way round.

```ts
await client.writeObject('reports', '2026/q4.pdf', bytes, {
  contentType: 'application/pdf',
  userMetadata: { owner: 'ada', mtime: '1765530000' },   // S3 x-amz-meta-owner, x-amz-meta-mtime
  contentDisposition: 'attachment; filename="q4.pdf"',
  contentLanguage: 'en-US',
  cacheControl: 'max-age=3600',
  expiresHeader: 'Thu, 31 Dec 2026 23:59:59 GMT',        // the Expires header text, not the object's expiry
});

const read = await client.readObject('reports', '2026/q4.pdf');
console.log(read!.userMetadata.owner, read!.contentDisposition, read!.cacheControl, read!.expiresHeader);

const meta = await client.readObjectMetadata('reports', '2026/q4.pdf');
console.log(meta!.userMetadata, meta!.contentEncoding);
console.log(meta!.checksumAlgorithm, meta!.checksumValue, meta!.checksumType);   // Crc64Nvme ... FullObject
console.log(meta!.partCount, meta!.etag);   // set for an S3 multipart object: 2, "30dcfd...-2"
```

| Option (write) | Read back (`ObjectReadResult` and `ObjectMetadata`) |
|---|---|
| `userMetadata` | `userMetadata` (names lowercase; `{}` when none) |
| `contentDisposition`, `contentEncoding`, `contentLanguage`, `cacheControl` | The same fields (null when unset) |
| `expiresHeader` | `expiresHeader`, the stored `Expires` text. The object's expiry stays `expiresUtc` |
| (computed by the controller) | `checksumAlgorithm` (`Crc32`, `Crc32c`, `Crc64Nvme`, `Sha1`, `Sha256`), `checksumValue` (base64; a composite one ends `-N`), `checksumType` (`FullObject` or `Composite`), and `partCount`, on `ObjectMetadata` |

- **Raw `PUT` or JSON.** `writeObject` sends the fields as headers on its raw `PUT` (`x-pepperx-user-<name>`,
  `Content-Disposition`, and so on). A header value must be US-ASCII, so when any user metadata value or content header
  holds anything else (`café`), the SDK sends the write as JSON `POST /object` instead, with the payload in base64; the
  payload (a stream too) is then buffered in memory, and the value survives exactly.
- **Non-ASCII on REST reads.** The controller sends a user metadata value that is not printable US-ASCII RFC 2047 encoded
  (`=?UTF-8?B?...?=`), and the client decodes it, so a REST `readObject` returns it exactly, as
  `readObjectMetadata` and the WebSocket client do. A content header that is not US-ASCII arrives encoded the same
  way and is returned as sent.
- **Per write, per version.** Every write sets them from that write alone, so an overwrite without them leaves none;
  metadata and expiry updates keep them. Each version keeps its own: a read or metadata read with `versionId` returns
  that version's, and `restoreVersion` carries them to the new current version.
- **Strings only.** A structured value takes none of them: `WriteValueOptions` leaves them out, and the server refuses
  them on an envelope write with `400 BadRequest`.
- **`Content-Encoding` labels the bytes.** PepperX stores the bytes as sent and does not decode them. `fetch` does:
  a REST read of an object stored with `Content-Encoding: gzip`, `deflate`, or `br` returns the decoded bytes (and fails
  with a `TypeError` when the bytes do not match the label), and neither Node's `fetch` nor the browser's can be told
  not to. To get such an object's bytes exactly as stored, read it with `PepperXWebsocketClient`, or pass a `fetch`
  that does not decode (`options.fetch`). Any other label, `identity` for one, reads back byte for byte.

### Conditional writes

`writeObject` and `writeValue` take `ifNoneMatch: '*'` (create only) and `ifMatch` (compare and swap, against the
ETag a read returned; `'*'` matches any current value). They are sent as `If-None-Match` and `If-Match`, checked
against the key's current value and again, atomically, when the write commits:

```ts
import { ConditionalWriteConflictError, PreconditionFailedError } from '@joelchristner/pepperx-sdk';

// A lock: only one caller creates the key.
try {
  await client.writeObject('jobs', 'lock', 'worker-1', { ifNoneMatch: '*' });
} catch (error) {
  if (error instanceof PreconditionFailedError) console.log('someone else holds the lock');
  else throw error;
}

// Compare and swap: write only if nobody changed the object since we read it.
const current = await client.readObject('app', 'counter');
try {
  await client.writeObject('app', 'counter', String(Number(new TextDecoder().decode(current!.data)) + 1), {
    ifMatch: current!.etag!,
  });
} catch (error) {
  if (error instanceof PreconditionFailedError || error instanceof ConditionalWriteConflictError) {
    // Changed under us (412), or another write committed between the check and ours (409): read again and retry.
  } else {
    throw error;
  }
}
```

| Outcome | Result |
|---|---|
| The condition holds | The write result, as usual |
| It does not | `PreconditionFailedError` (412, `errorType` `PreconditionFailed`) |
| `ifMatch` and the key has no current value | `PepperXError` with `errorType` `NotFound` (404); nothing was written |
| Another write committed between the check and this one | `ConditionalWriteConflictError` (409, `errorType` `Conflict`): read again and retry |

Both errors extend `PepperXError`. A 409 on a write without a condition (for example `noOverwrite` on an existing key)
stays a plain `PepperXError` with `errorType` `Conflict`. The SDK refuses locally, with a `TypeError`, an `ifNoneMatch`
other than `'*'` (the server only accepts `*`, and answers `501` otherwise) and a condition together with
`noOverwrite` (the server would ignore the condition). ETags compare with or without quotes; the SDK sends what you
pass. The WebSocket client takes no conditions.

### Conditional reads

`readObject` takes `ifNoneMatch`, `ifModifiedSince`, `ifMatch`, and `ifUnmodifiedSince` next to `versionId`, sent as
the HTTP headers (dates as HTTP dates, UTC), and evaluated as S3 `GetObject` does:

```ts
const cached = await client.readObject('photos', 'cat.jpg');

const fresh = await client.readObject('photos', 'cat.jpg', { ifNoneMatch: cached!.etag! });
if (fresh!.notModified) {
  // 304: keep the cached copy. data is empty; etag, lastModifiedUtc, and versionId are filled.
}

await client.readObject('photos', 'cat.jpg', { ifModifiedSince: cached!.lastModifiedUtc! });   // notModified too
await client.readObject('photos', 'cat.jpg', { ifMatch: '"0123..."' });   // throws PreconditionFailedError (412)
```

A `304 Not Modified` is never `null` and never an error: the result has `notModified` true. Every other read has
`notModified` false. A failed `ifMatch` or `ifUnmodifiedSince` throws `PreconditionFailedError`; a missing key still
resolves `null` whatever the conditions. WebSocket reads take no conditions.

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

Blocking, pub/sub, connection, server, and transaction-control commands are refused with
`CommandNotAllowedError`.

### Lua scripts

```ts
const reply = await client.eval('app', "return redis.call('incrby', KEYS[1], ARGV[1])", ['visits'], [5]);
console.log(reply.asInteger());
```

`eval` sends the SHA-1 of the script and, when the controller does not know it, the source. `evalSha` sends only the SHA-1 (from
`scriptSha1`); an unknown script throws a `CommandError` whose `isNoScript` is true. `fcall` calls a function of a library loaded
over RESP. All three take `{ readOnly: true }` for the `_RO` commands. In a browser page that is not a secure context there is no SHA-1,
so `eval` always sends the source.

The controller refuses scripts with `CommandNotAllowedError` unless its setting `Resp.Scripting.AllowOnCommandInterface` is on. See
[REST_API.md](../../docs/REST_API.md#lua-scripts).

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
| Lua scripts | `eval`, `evalSha`, `fcall` |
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

Keys must be file paths (F15), so the server refuses the empty key on every protocol. On the
command interface (`executeCommand`, `executeCommandRequest`, `executeTransaction`, the convenience
wrappers) `""` still names it, distinct from a keyless command, and a command that writes it fails
with `InvalidKey`. The object methods (`writeObject`, `readObject`, `readObjectMetadata`,
`updateExpiry`, `deleteObject`, `readValue`, `writeValue`, and their WebSocket forms) get a 400 with
"Keys must be file paths, so the empty key is refused on every protocol." and the SDK raises a
`PepperXError` carrying that message.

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
`Creating`; poll `readBackup` to follow it. A Memory-mode controller refuses backups with
`NotSupportedInModeError`.

### Snapshots and clones

A snapshot is a read-only view of one container at one instant: every object, noncurrent version, and delete marker.
Snapshots work in Durable and Memory modes; on a Durable node a snapshot holds objects by reference, so no payload is
copied.

```ts
const snap = await client.createSnapshot('app', { name: 'before-migration', retentionDays: 7 });
const page = await client.listSnapshots('app', { maxResults: 100 });
const objects = await client.listSnapshotObjects('app', 'before-migration', { prefix: 'users/' });
const old = await client.readSnapshotObject('app', 'before-migration', 'users/42');

// The same as folders and files, as NFS shows them in .snapshot and SMB as previous versions.
const holding = await client.listFolderSnapshots('app', 'root'); // or a folder's object ID; newest first
const folder = await client.listSnapshotFiles('app', 'before-migration', 'users', { maxResults: 100 });
const file = await client.readSnapshotFile('app', 'before-migration', 'users/42'); // by path, or { nodeId }
const bytes = await client.readSnapshotFileData('app', 'before-migration', 'users/42', 0, 4096);

// See what a rollback would change first. Nothing is written.
const look = await client.previewSnapshotRollback('app', 'before-migration');
console.log(look.keysRestored, 'to restore,', look.keysDeleted, 'to delete', look.changes);

// Undo everything since the snapshot; a safety snapshot is taken first so this can be undone too.
const rolled = await client.rollbackSnapshot('app', 'before-migration');
// A large rollback can outlast the client's timeout; the server finishes it all the same, so do not send it again.
if (!rolled.succeeded) console.warn(`${rolled.failed} keys failed`, rolled.warnings);
// Or bring back a few keys into another container (name keys, keysBase64, or prefix, or pass all: true).
await client.restoreSnapshot('app', 'before-migration', { keys: ['users/42'], targetContainer: 'app-restored' });

// A clone is a new, writable container: a full copy of a snapshot, or of the container now.
await client.cloneSnapshot('app', 'before-migration', { name: 'app-test' });
await client.cloneContainer('app', { name: 'app-dev' });
try {
  const clone = await client.waitForClone('app-dev', { pollMs: 1000, timeoutMs: 30 * 60 * 1000 });
  console.log(`${clone.containerName} is ready (${clone.percentComplete}%)`);
} catch (e) {
  if (e instanceof CloneFailedError) console.error('copy failed:', e.cloneError); // delete the partial container
  else if (e instanceof CloneWaitTimeoutError) console.error(e.message); // the copy keeps running
  else throw e;
}

await client.putSnapshotSchedule('app', 'nightly', { cron: '0 2 * * *', keepDaily: 7 });
// What a change of the keep rules would delete; saves nothing.
const plan = await client.previewSnapshotSchedule('app', 'nightly', { cron: '0 2 * * *', keepDaily: 2 });
await client.deleteSnapshot('app', 'before-migration');
```

A snapshot is named by its name or its `snp_` identifier under the container it was taken of; `readSnapshotById`,
`deleteSnapshotById`, and `listAllSnapshots` work across containers. `readSnapshotSpace` shows the bytes only snapshots
hold, and `readLineage` what a container was cloned from and its clones. `cloneSnapshot` and `cloneContainer` resolve
at once with the clone `Copying` unless `wait` is true. `waitForClone` polls `readClone` (every second and for up to 30
minutes by default; `timeoutMs: Infinity` for no limit) and resolves with the record once it is `Ready`. It throws
`CloneFailedError` (`clone` holds the record and `cloneError` the reason; delete the partial container) when the copy
failed, `CloneWaitTimeoutError` (with `container` and the last `clone`) when the time is up (the copy keeps running),
and a `NotFound` `PepperXError` when the container is not a clone. `wait: true` is bounded by the HTTP timeout; a failed
copy then answers 409 `CloneFailed`, thrown as `CloneFailedError` with the record from the error's `Context`. Clone
records carry `percentComplete` (0 to 100).

Rollback and restore resolve even when some keys failed: check `succeeded` (true only when `failed` is 0). A restore
must name `keys`, `keysBase64`, or `prefix`, or set `all: true`; the server refuses an empty request (including the
default `{}`) with 400, and to make the container match the snapshot you roll back instead. `read...` methods resolve
to null and `delete...` methods to false when the thing does not exist. Failures carry the error codes
`SnapshotNotFound`, `SnapshotNotReady`, `SnapshotLimitReached`, `SnapshotsDisabled`, `CloneInProgress`, `CloneFailed`
(409), `CaptureTimeout` (503 with `Retry-After`: writers did not pause within `Snapshots.MaxCaptureStallMs`; retry),
and `ClusterUpgradeRequired` (409: an older node refuses the operation) in `errorType`.

Subscriptions can name the event types `SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`,
`CloneReady`, and `CloneFailed`. These events carry `snapshotId` (also in `key`, for older clients) and the snapshot's
name in `reason`; on a clone event `containerName` is the clone. `sizeBytes` is the snapshot's total bytes on
`SnapshotCreated` and the bytes copied on `CloneReady` and `CloneFailed`. An event type the SDK does not know arrives
as its string; it is never dropped.

The WebSocket client has `createSnapshot`, `listSnapshots`, `readSnapshot`, `listSnapshotObjects`, and
`readSnapshotObject`; the other calls are on the REST client.

### Server mode and memory

A controller runs in `Durable` mode (PostgreSQL and storage nodes, persistent) or `Memory` mode (held in
memory, lost when the process stops). `mode()` and `healthInfo()` report it, and `statistics()`
includes it along with a `memory` section on a Memory-mode controller.

```ts
if ((await client.mode()) === 'Memory') {
  const memory = await client.memoryStatistics();
  const top = await client.topKeys(20);
}
```

`memoryStatistics` and `topKeys` call `GET /v1.0/admin/memory` and `/v1.0/admin/memory/top-keys`,
and the WebSocket client's `memoryStatistics` uses the `Memory` operation. A Durable controller answers
them without an error: the result has `applicable: false`, zero counters, and no keys, because
Durable mode has no memory limit. Check `applicable` before reading the numbers. Restarting a
Memory-mode controller discards its data, so `restart()` there throws `DataLossConfirmationRequiredError`
unless you pass `restart(true)`. `topKeys(count, container, valueType)` filters by value type, and the
WebSocket client has `topKeys` too (the `MemoryTopKeys` operation).

`updateMemory` changes a Memory-mode controller's limit, eviction policy, or sampling at once, as Redis
`CONFIG SET` does (REST `PUT /v1.0/admin/memory`, WebSocket `MemoryUpdate`). A Durable controller throws
`NotSupportedInModeError`.

```ts
const after = await client.updateMemory({ evictionPolicy: 'allkeys-lru' });
```

### Settings

`readSettings()` returns the controller's settings, including the `memory`, `structuredValues`, and
`respDataTypes` blocks. `updateSettings()` applies a partial update and saves it to the controller's
settings file; only the fields you set are sent. The result lists what took effect at once in
`appliedLive` and what waits for the next start in `restartRequired` (both by settings-file path,
such as `Storage.Memory.EvictionPolicy`). `warnings` carries only the data-loss notice of a mode
switch. `mode` is the mode in the settings file, which can differ from the running mode until the
controller restarts.

```ts
const updated = await client.updateSettings({ respNotifyKeyspaceEvents: 'KEA', memoryLockStripes: 8192 });
console.log(updated.appliedLive, updated.restartRequired);
```

#### For the whole cluster

`updateClusterSettings()` gives settings one value for every controller, also for those that start later. `cluster` in the
result says what became of the change on each. `readClusterSettings()` returns the same `ClusterSettings` later; its
`settings` are keyed by the server's names (`DistributedRepairConcurrency`). `releaseClusterSetting()` takes that name or the field name
(`distributedRepairConcurrency`), lets each controller have its own value again, and resolves `null` when the setting was not
set for the cluster. Until then `updateSettings()` with another value throws a `PepperXError` with `errorType` `Conflict`;
`ServerSettings.setForCluster` lists the names. A Memory-mode controller throws `NotSupportedInModeError`. A state that the SDK
does not know is passed through as its string.

```ts
const result = await client.updateClusterSettings({ distributedRepairConcurrency: 8 });
for (const c of result.cluster!.controllers) console.log(c.hostname, c.state, c.error);

const cluster = await client.readClusterSettings();
console.log(cluster.revision, cluster.settings.DistributedRepairConcurrency);

await client.releaseClusterSetting('distributedRepairConcurrency');
```

`statistics()` also reports `keysByType` and a `snapshots` section (structured-value snapshot lag and
counters; `applicable` is false on a Memory-mode controller).

### Errors for data types

| Error class | `errorType` | Status | When |
|---|---|---|---|
| `InsufficientStorageError` | `InsufficientStorage` | 507 | Memory mode is full and nothing can be evicted, or no volume has room |
| `StorageUnavailableError` | `StorageUnavailable` | 503 | Too few storage nodes can be reached to read or write the object now. Try again later |
| `PolicyUnsatisfiableError` | `PolicyUnsatisfiable` | 409 | A protection policy needs more failure domains than there are; `policyName`, `failureDomainLevel`, `requiredDomains`, and `availableDomains` say what is missing |
| `NotSupportedInModeError` | `NotSupportedInMode` | 409 | Backups, rehydrate, or a storage change in Memory mode; changing memory settings (`PUT /v1.0/admin/memory`) in Durable mode |
| `DataLossConfirmationRequiredError` | `DataLossConfirmationRequired` | 409 | Restarting a Memory-mode controller, retiring a storage node or volume whose data is not rebuilt, or purging orphan shards, without confirmation |
| `InvalidValueEnvelopeError` | `InvalidValueEnvelope` | 400 | A malformed envelope; `jsonPath` names the element, for example `$.Value[0].Score` |
| `CommandError` | `CommandError` | 400 | Redis returned an error; `redisMessage` is its text verbatim |
| `CommandNotAllowedError` | `CommandNotAllowed` | 400 | The command is not allowed on the command interface, or it is a script and the controller does not allow scripts there |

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

## Storage administration

Both clients manage where object bytes live: the cluster's controllers and storage nodes, volumes, protection policies, storage
jobs, and rebalance plans. [REST_API.md](../../docs/REST_API.md#storage) explains each of them. In Memory mode the reads work and every
change throws `NotSupportedInModeError`.

```ts
const health = await client.storageHealth();
console.log(`${health.status}: ${health.summary}`);

for await (const node of client.allStorageNodes()) console.log(node.hostname, node.state);

const drain = await client.drainStorageNode('stn_mz1k4c2a_Qh7Tn2LxV9d');
const done = await client.waitForStorageJob(drain.id, { onProgress: (job) => console.log(`${job.progress}%`) });
console.log(done.state === 'Completed' ? 'drained' : `stopped: ${done.error}`);
```

`waitForStorageJob` asks every two seconds unless you give `pollIntervalMs`, and resolves to the finished job whatever its state, so
check `state`. After `timeoutMs`, when you give one, it rejects with an `Error` named `TimeoutError`.

`enumerate...` methods return one page and take a query. `allStorageNodes`, `allStorageVolumes`, `allStorageJobs`,
`allJobs`, `allRebalanceMoves`, `allUnreadableObjects`, and `allOrphanShards` read every page.

Every background job, whatever its kind (`Backup`, `Clone`, `ContainerDelete`, `Rename`, and the others of `GET /v1.0/admin/jobs/kinds`), is read through the jobs routes under `/v1.0/admin/jobs` (global administrators only).
`listJobs` sends a `JobQuery` (`kind`, `state`, `container`, `tenantId`, `parentJobId`, `scheduleId`, and the paging fields) in the
query string, `enumerateJobs` sends it as a body, and `allJobs` reads every page. `readJob` reads one (null when there is none),
`cancelJob` cancels one (409 `Conflict` when its kind cannot be cancelled or it has ended), and `retryJob` queues a `Failed` one
again (409 `Conflict` for any other state). `readJobSummary` returns `pending`, `failed`, `lagSeconds`, and the same for each kind;
`listJobKinds` lists the kind registry. `listJobSchedules`, `readJobSchedule`, `updateJobSchedule` (`enabled`, `intervalSeconds` or
`cron`, or `reset` alone), and `runJobSchedule` manage the schedules by identifier or name; `listLivenessLoops` lists the liveness
loops of the controller. The WebSocket client has the same methods.

```ts
const summary = await client.readJobSummary();
if (summary.failed > 0) {
  for await (const job of client.allJobs({ state: 'Failed' })) await client.retryJob(job.id);
}
await client.updateJobSchedule('expiry-sweep', { intervalSeconds: 600 });
const run = await client.runJobSchedule('expiry-sweep');
```

```ts
for await (const volume of client.allStorageVolumes({ minFillPercent: 80, fullestFirst: true })) {
  console.log(volume.path, `${volume.fillPercent}%`);
}
```

A protection policy says how a container's objects are kept safe. Give a container one when you create it, or later:

```ts
import { PolicyUnsatisfiableError } from '@joelchristner/pepperx-sdk';

try {
  const policy = await client.createProtectionPolicy({
    name: 'archive',
    scheme: 'ErasureCoding',
    dataShards: 4,
    parityShards: 2,
  });
  await client.createContainer('scans', undefined, { protectionPolicyId: policy.id });
  const protection = await client.setContainerProtection('reports', { policyId: policy.id, reprotect: true });
  if (protection.reprotectJobId) await client.waitForStorageJob(protection.reprotectJobId);
} catch (error) {
  if (!(error instanceof PolicyUnsatisfiableError)) throw error;
  console.log(error.message);
  console.log(`needs ${error.requiredDomains}, has ${error.availableDomains}`);
}
```

A rebalance plan moves nothing until you execute it:

```ts
let plan = await client.createRebalancePlan(5);
while (plan.state === 'Planning') {
  await new Promise((resolve) => setTimeout(resolve, 1000));
  plan = (await client.readRebalancePlan(plan.id))!;
}
if (plan.state === 'Ready' && plan.totalMoves > 0) await client.executeRebalancePlan(plan.id);
```

Two calls can lose data and need a confirmation: `retireStorageNode` and `retireStorageVolume` (`{ confirmDataLoss: true }`) when
shards on them were not rebuilt elsewhere, and `purgeOrphanShards` (`confirm: true`). Without it they throw
`DataLossConfirmationRequiredError`. After a database restore, rehydrate before you purge.

`read...` methods resolve to null and `deleteProtectionPolicy` to false for an ID that does not exist; the others throw.

## Key renames and file-path errors

From 0.7.0 every key must also be a file path. The 0.7.0 migration renames the keys that cannot be (an empty part, a leading `/`, a
`.` or `..` part, a NUL byte, a part over 255 bytes, a file and folder clash, or a taken target) and records each rename.
`PepperXClient` lists the records ([Key renames](../../docs/REST_API.md#key-renames)); a Memory-mode node lists none:

```ts
const page = await client.enumerateKeyRenames({ container: 'shop', rule: 'NulByte' });
for await (const rename of client.allKeyRenames({ container: 'shop' })) {
  console.log(rename.oldKey ?? `base64:${rename.oldKeyBase64}`, '->', rename.newKey, rename.rule);
}
const csv = await client.exportKeyRenamesCsv({ container: 'shop' }); // header row first, unpaged
```

`exportKeyRenamesCsv` applies `container`, `rule`, `createdAfterUtc`, and `createdBeforeUtc` and ignores paging.

The file-path errors throw subclasses of `PepperXError`: `InvalidKeyError` (400; `key`, `reason`, and `part` from the error's
`Context`), `AlreadyExistsError`, `NotADirectoryError`, `IsADirectoryError`, `NotAFileError`, `RenameCycleError`, and
`NameCaseConflictError` (409 each).

## Files

The node filesystem API (`/v1.0/containers/{container}/fs`) works on the same objects as the other protocols, by path and by
object ID: resolve a path, list a folder by page, create, remove, rename, and link names, read and write bytes by range, and
commit buffered writes. `PepperXClient` and `PepperXWebsocketClient` have the same methods. The root folder's ID is `'root'`;
a name or path given as a `Uint8Array` is sent as base64 (`NameBase64`, `PathBase64`).

```ts
await client.createDirectories('shop', 'reports/2026');
await client.writeFileByPath('shop', 'reports/2026/q1.csv', 'id,sku,qty\n1,A-7,3\n');

const found = await client.resolvePath('shop', 'reports/2026/q1.csv'); // null when missing
if (found) {
  const { objectId } = found.object;
  await client.writeFile('shop', objectId, found.object.sizeBytes, '2,B-1,9\n'); // stable: true by default
  const part = await client.readFile('shop', objectId, 0, 4096); // { data, eof, etag, ... }, null for a stale ID
  await client.updateFileAttributes('shop', objectId, { mode: '0640' }, part?.etag);
}

for await (const entry of client.allEntries('shop', found!.parentId, { includeAttributes: true })) {
  console.log(entry.name, entry.kind, entry.attributes?.sizeBytes);
}

await client.renamePath('shop', 'reports/2026', 'archive/2026');
await client.removeEntry('shop', 'root', 'old.txt', 'File'); // false when it did not exist

const archive = await client.openZip('shop', ['archive/2026']); // a ReadableStream, REST only
const started = await client.deleteFiles('shop', ['archive/2026']); // folders with everything in them, up to 1000 entries
const ended = await client.waitForFileDelete('shop', started.jobId); // a large delete goes on after the call
console.log(ended.deleted, ended.failures); // what was left, and why
```

`enumerateEntries` returns one page; `allEntries` follows `continuationToken`. `createEntry` takes `name` or `path`, `kind`
(`File`, `Directory`, `Symlink`), `mode` as an octal string, and `exclusive` (default true). `rename` and `link` take folder IDs
and names, or paths. `writeFile(container, id, offset, data, { stable: false })` buffers the write on the controller that took
it; call `commitFile` on the same controller. Keep `stable: true` behind a balancer that spreads requests.
`readFileByPath` follows links; `resolvePath` follows them only with `{ followSymlinks: true }`.

`resolvePath`, `readFileObject`, `readFile`, and `readFileByPath` resolve null for a 404, `removeEntry` resolves false, and
other failures throw: `StaleObjectError` (404, the ID names nothing; resolve the path again), `AlreadyExistsError` (with
`objectId`), `NotADirectoryError`, `IsADirectoryError`, `NotAFileError`, `RenameCycleError`, `NameCaseConflictError`,
`LockConflictError` (with `holder`), `ShareModeConflictError`, `TooManyLinksError` (409 each), `InvalidKeyError` (400), and
`WriteBufferFullError` (503; retry after `retryAfter` seconds). A folder that is not empty is a `PepperXError` with
`errorType` `NotEmpty`.

## NFS exports

`PepperXClient` manages the controller's NFS exports (`/v1.0/admin/nfs/exports`, see the NFS exports section of
[docs/REST_API.md](../../docs/REST_API.md)). An export publishes a folder of a container, the root by default, to clients in
the given networks, which mount `host:/{name}`. The export holds the folder's object ID, so it follows a later rename.

```ts
import { nfsExportToRequest } from '@joelchristner/pepperx-sdk';

let entry = await client.createNfsExport({
  name: 'shop',
  containerName: 'shop',
  path: '', // the container root
  clientNetworks: ['10.0.4.0/24'],
  squash: 'Root', // the default; 'None' and 'All' are the others
});
for (const warning of entry.warnings ?? []) console.log(warning); // for example, NFS is off

const page = await client.enumerateNfsExports({ containerName: 'shop' });
for await (const each of client.allNfsExports({ prefix: 'shop' })) console.log(each.name);

const current = await client.readNfsExport(entry.id); // null when missing
entry = await client.updateNfsExport(entry.id, { ...nfsExportToRequest(current!), readOnly: true }); // full replace
const deleted = await client.deleteNfsExport(entry.id); // false when it did not exist
```

| Method | Route |
|---|---|
| `createNfsExport(request)` | `POST /v1.0/admin/nfs/exports`; the answer carries `warnings` |
| `enumerateNfsExports(query)`, `allNfsExports(query)` | `POST .../enumerate` (`maxResults`, `skip`, `continuationToken`, `containerName`, `prefix`); ordered by name |
| `readNfsExport(id)` | `GET .../{id}`; null on 404 |
| `updateNfsExport(id, request)` | `PUT .../{id}`, a full replace; start from `nfsExportToRequest(entry)` |
| `deleteNfsExport(id)` | `DELETE .../{id}`; false on 404 |

Every field of `NfsExportRequest` is sent, the defaults filled in: `path` `''`, `readOnly` false, `squash` `'Root'`,
`anonymousUid` and `anonymousGid` 65534 (0 to 4294967294, `NFS_MAX_ID`; outside that the call throws `RangeError`), `requireTls`
false. `warnings` (create and update only, otherwise null) says when NFS is off on the controller, when `0.0.0.0/0` or `::/0`
lets any address mount, and when `squash` is `'None'`. `lastClientAddress` and `lastClientUtc` are the last client that
mounted. Errors: an empty or invalid field is a `PepperXError` with `errorType` `BadRequest` (400; the body's `Context.Field`
names it), a missing container or folder `NotFound` (404), a taken name or `requireTls` without an `Nfs.Tls` certificate
`Conflict` (409), and a `path` that names a file `NotADirectoryError` (409).

### NFS settings

`ServerSettings.nfs` is the `Nfs` block of the settings: hostname, ports, versions, `tls`, grace period, limits, and
`proxyProtocol`. It never holds the file handle secret, which is set only in the controller's environment
(`PEPPERX_NFS_FILE_HANDLE_SECRET`). `protocols` lists `NFS` with scheme `nfs`. `updateSettings` takes the fields below.
`nfsGracePeriodSeconds`, `nfsSnapshotDirectory`, and `nfsServerHostnames` apply at once, the others at the next start; an empty string clears a
TLS file.

`nfsEnabled`, `nfsHostname`, `nfsPort`, `nfsMountPort`, `nfsLockManagerPort`, `nfsRpcBindPort`, `nfsNsmPort`,
`nfsEnableNsmUdp`, `nfsServerHostnames`, `nfsEnableV3`, `nfsEnableV40`, `nfsEnableV41`, `nfsEnableV42`,
`nfsTlsPemCertificateFile`, `nfsTlsPemPrivateKeyFile`, `nfsTlsRequired`, `nfsGracePeriodSeconds`,
`nfsSnapshotDirectory`, `nfsProxyProtocolEnabled`, `nfsTrustedProxies`, `nfsProxyProtocolHeaderTimeoutMs`,
`nfsMaxConnections`, `nfsMaxIoBytes`.

`ServerSettings.files` is the `Files` block ([docs/STORAGE.md](../../docs/STORAGE.md#files-settings)), changed with the fields below.
`filesRenameWorkers` and `filesDeferredDeleteWorkers` apply at the next start, the others at once. The two modes are numbers, not octal strings:
0644 is `0o644`.

`filesPieceBytes`, `filesInlineMaxBytes`, `filesManifestCheckpointEvery`, `filesDefaultFileMode`,
`filesDefaultDirectoryMode`, `filesDefaultUid`, `filesDefaultGid`, `filesFeatureCheckIntervalSeconds`,
`filesEntryCacheEntries`, `filesWriteBackMaxBytes`, `filesWriteBackMaxAgeMs`, `filesCompactionMaxBytesPerSecond`,
`filesLockLeaseSeconds`, `filesRenameBatchKeys`, `filesRenameWorkers`, `filesDeferredDeleteIntervalSeconds`,
`filesDeferredDeleteBatchSize`, `filesDeferredDeleteWorkers`, `filesMaxSymlinkDepth`, `filesMaxLinkCount`,
`filesEnforceModeBits`.

## File sharing

SMB shares and SMB accounts of the controller (`/v1.0/admin/smb/shares` and `/v1.0/admin/smb/accounts`, see
[docs/SMB.md](../../docs/SMB.md)). They work whether or not `Smb.Enabled` is set; a change reaches this controller's listener at
once. Shares are addressed by ID (`shr_...`), accounts by name, ignoring case. `PepperXClient` and `PepperXWebsocketClient` have
the same methods.

```ts
await client.createSmbAccount({ name: 'alice', uid: 1000, gid: 1000, groups: [2000], password: 'correct horse battery' });

const share = await client.createSmbShare({
  name: 'shop',
  containerName: 'shop',
  path: '', // the container root; a folder follows renames
  clientNetworks: ['10.0.4.0/24'],
  accounts: ['alice'], // left out or null: every account
  encryption: 'Required',
});
for (const warning of share.warnings ?? []) console.warn(warning); // SMB off, guests off, Memory mode

const { password } = await client.generateSmbAccountPassword('alice'); // shown this once
await client.setSmbAccountPassword('alice', 'another long password');

for await (const item of client.allSmbShares({ container: 'shop' })) {
  console.log(item.name, item.path, item.lastClientAddress);
}
```

| Method | Does |
|---|---|
| `createSmbShare(request)`, `updateSmbShare(id, request)` | Create a share; replace the whole share (a field left out takes its default) |
| `enumerateSmbShares(query)`, `allSmbShares(query)` | One page, or every share; filters `container`, `prefix`; ordered by name |
| `readSmbShare(id)`, `deleteSmbShare(id)` | null and false on 404; deleting leaves the files |
| `createSmbAccount(request)`, `updateSmbAccount(name, request)` | Create an account; replace `uid`, `gid`, and `groups` (the password stays; `password` is refused) |
| `enumerateSmbAccounts(query)`, `allSmbAccounts(query)` | One page, or every account; filters `source` (`'Api'`, `'Settings'`), `prefix` |
| `readSmbAccount(name)`, `deleteSmbAccount(name)` | null and false on 404 |
| `setSmbAccountPassword(name, password)`, `generateSmbAccountPassword(name)` | `{ name, password, passwordSetUtc }`; `password` is null unless generated |

Neither the password nor its NT one-way function value is ever returned: an account shows `hasPassword` and
`passwordSetUtc`. Accounts from `Smb.Accounts` list with `source` `'Settings'`; changing or deleting one throws a `PepperXError`
with 409 `Conflict`. A `path` that names a file throws `NotADirectoryError`. Over WebSockets the methods are the `SmbShare*` and
`SmbAccount*` operations with the share ID or account name in `Key`.

`ServerSettings.smb` is the `Smb` block of the settings (never the account key), and `protocols` lists `SMB` with scheme `smb`.
`updateSettings` takes `smbEnabled`, `smbPort`, `smbMinDialect`, `smbMaxDialect`, `smbServerName`, and `smbMaxConnections` (at
the next start) and `smbAllowGuest`, `smbPreviousVersions`, `smbGuestUid`, `smbGuestGid`, `smbMaxCredits`, and
`smbMinAccountPasswordLength` (live).

## Open files and locks

The files that NFS and SMB clients have open and the byte ranges they have locked (`/v1.0/admin/files/holds`), on every
controller and on Warden's file servers. Release what a client left behind when it is gone for good: nothing checks that it
is, and a client that is still there loses its lock or open file without being asked.

```ts
for await (const hold of client.allFileHolds({ kind: 'Lock', containers: ['shop'] })) {
  console.log(hold.path, 'locked by', hold.clientName, 'since', hold.sinceUtc, hold.id);
}

const result = await client.releaseFileHolds({ id: holdId, reason: 'build-07 was replaced' });
for (const item of result.items) console.log(item.hold.path, item.outcome, item.message);

await client.releaseFileHolds({ clientId });   // everything it holds; containers limits it
```

| Method | Purpose |
|---|---|
| `enumerateFileHolds(query)`, `allFileHolds(query)` | One page, or all; filters `kind`, `protocol`, `clientId`, `nodeId`, `containers`; the oldest first |
| `releaseFileHolds(request)` | `{ released, pending, failed, items }`; exactly one of `id` and `clientId`; throws on 404 |

A release takes up to about 10 seconds when another controller or a Warden serves the client, so do not set `timeoutMs`
lower. An item that is still `Pending` then is released by that server when it can. Over WebSockets the methods are the
`FileHoldEnumerate` and `FileHoldRelease` operations. Offsets and lengths of a lock above 2^53 are rounded.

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

`updateObjectMetadata` changes labels, tags, the metadata object (or clears it with `clearObject`), and file
attributes through the `ObjectUpdateMetadata` operation, with the same `UpdateMetadataOptions` and
`ObjectWriteResult` as the REST client; the payload is kept. The key may be a string or a `Uint8Array` (sent as
`KeyBase64`), and `versionId` addresses one version: a noncurrent version takes labels and tags only, and
`fileAttributes` are refused with a version ID.

```js
const updated = await client.updateObjectMetadata('events', 'e-1', { labels: ['processed'], tags: { stage: 'done' } });
```

[User metadata and content headers](#user-metadata-and-content-headers) travel in the `ObjectWrite` body
(`UserMetadata`, `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl`, `ExpiresHeader`), so any
text survives, non-ASCII too, and `readObjectResult` and `readObjectMetadata` return them exactly. `readObject` and
`readObjectResult` return the bytes as stored, whatever their `Content-Encoding`. WebSocket writes take no conditions:
`writeObject` and `writeValue` throw a `TypeError` when `ifMatch` or `ifNoneMatch` is set, rather than send the write
unguarded; use the REST client for a conditional write. WebSocket reads take no conditions either. The SDK has no MCP
client; MCP tools carry the same fields (see `docs/MCP_API.md`).

### Change notifications

Subscribe a connection to object changes and receive them as listener callbacks. Event types are
`Written`, `MetadataUpdated`, `Deleted`, `ExpiryChanged`, `Expired`, and `Modified` (a command
changed a structured value in place; `event.command` names it, for example `hset`, and
`event.valueType` and `event.version` describe the result), and for a container's snapshots and clones
`SnapshotCreated`, `SnapshotDeleted`, `SnapshotRolledBack`, `CloneCreated`, `CloneReady`, and `CloneFailed`, and
`Renamed`: one event per rename, also for a folder with everything under it, with `key` the new key and `previousKey`
the old one (a folder's keys end in `/`; `previousKeyBytes` holds the bytes, also when the old key is not valid UTF-8).
A rename that replaced a target also sends `Deleted` for the target. `objectId` is the object's ID, which a rename does not
change (null when it is not known). Every filter field is optional, including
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

Delivery is at-most-once with no replay, events fan out from every controller in a cluster, and
subscriptions end when the connection closes. The subscribe reply always arrives before that
subscription's first event. Errors thrown by a listener are swallowed so they cannot disrupt the
connection.

## Analytics

The controller's built-in analytics (see [ANALYTICS.md](../../docs/ANALYTICS.md)): request counts, errors,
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
`credentialScopeAssignments`, `audit`, `containers` (with `adopt`, `release`,
`setRespIndex`, and `setFileAccess`), `protectionPolicies`, `fileProtocols`, and `kerberosRealms` (see
[NFS file protocols](#nfs-file-protocols)). The client also has `containerFindings()`, `getSettings()`, `updateSettings()`, and
`restart()`. Controller status and drain (`/v1.0/proxy/...`) are not wrapped yet; call them over HTTP as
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

`tenants.nuke` deletes a tenant with its containers on the controller, users, credentials, sessions, roles,
assignments, request history, and audit records. It requires the tenant ID again as an explicit
confirmation (never filled in for you) and is for system administrators only. `users.nuke` deletes a
user with its credentials, sessions, and assignments.

```ts
const result = await warden.tenants.nuke(tenant.id, tenant.id);   // WardenTenantNukeResult
await acme.users.nuke(user.id);                                   // WardenUserNukeResult
```

When containers remain, the tenant nuke throws a `WardenError` with code `TenantNukeIncomplete`;
`error.tenantNukeResult` says what was deleted and what remains.

### S3 settings and audit filters

The S3 data plane's settings (`dataPlane.s3Protocol`) have typed methods; the whole section applies live:

```ts
const s3 = await warden.getS3ProtocolSettings();
// { regions: ['us-west-1'], service: 's3', clockSkewSeconds: 900, maxPresignedExpirySeconds: 604800,
//   listBufferLimitBytes, errorBufferLimitBytes, deleteObjectsBodyLimitBytes, baseDomains: [...], postObjectEnabled }

const result = await warden.updateS3ProtocolSettings({ baseDomains: ['s3.example.com'], postObjectEnabled: false });
console.log(result.appliedLive, result.restartRequired, result.warnings, result.persisted);

try {
  await warden.updateS3ProtocolSettings({ baseDomains: ['bad domain!'] });
} catch (error) {
  // WardenError 400 InvalidSettings; error.fieldErrors[0].field is 'DataPlane.S3Protocol.BaseDomains'
  if (!(error instanceof WardenError) || error.code !== 'InvalidSettings') throw error;
}

console.log(await warden.getOverriddenFields());   // settings environment variables override, if any
```

`updateS3ProtocolSettings` sends only the fields you set. `getSettings` and `updateSettings` still take and return the
whole settings object as raw JSON. A tenant's own S3 and REST base domains are `s3BaseDomain` and `restBaseDomain` on
the tenant.

The audit lists (`list` with query parameters, `enumerate` with a body, tenant or system-wide) filter by `protocol`,
`requestType` (exact: an S3 `PutObject` or `PostObject` is `ObjectWrite`, `CreateBucket` is `ContainerCreate`), and
`statusCode`, beside the existing filters (`sessionId` too):

```ts
const page = await acme.audit.list({ protocol: 'S3', requestType: 'ContainerCreate', statusCode: 200 });
const denied = await acme.audit.enumerate({ protocol: 's3', requestType: 'ObjectWrite', statusCode: 403 });
```

Records carry the protocol camelCase (`s3`); the filter takes either case. A non-numeric `statusCode` is a `400`.
Warden audits security events, not every request: an S3 bucket created or deleted through Warden is audited
(`containerProvisioned`, `containerDeleted`), and so is a denied `PutObject`, but a successful one is not.

Only system administrators (an administrator, an API key, or a user with `isAdmin`) may grant
`isAdmin` or nuke tenants. `isTenantAdmin` may be granted by system administrators or by the tenant's
own `isTenantAdmin` users, who may also nuke other users of their tenant (not themselves and not
`isAdmin` users). The `TenantAdmin` role alone is not enough for either, and a tenant administrator's
credential is not a tenant administrator.

### NFS file protocols

A tenant offers NFS only when it turns it on with mutual TLS, Kerberos, or both (AUTH_SYS alone is never accepted),
and only with methods the system allows (`system.allowedNfsMethods`):

```ts
const protocols = await acme.fileProtocols.get();   // { tenantId, nfs: { enabled, tls, kerberos, ... }, system }
await acme.fileProtocols.update({ nfs: { enabled: true, tls: 'allowed', kerberos: 'allowed', kerberosMinimumFlavor: 'krb5i' } });

// Mutual TLS: register the client's certificate (never its private key) on a credential.
const certificates = acme.credentials.certificates(credential.id);
const certificate = await certificates.create({ certificatePem, name: 'build-host' });
await certificates.update(certificate.id, { active: false });   // only name and active change
for await (const c of certificates.all()) console.log(c.thumbprint, c.notAfterUtc);

// Kerberos: register the realm, upload its service keytab, and map principals to users.
const realm = await acme.kerberosRealms.create({ realm: 'CORP.EXAMPLE', kdcs: ['kdc.corp.example'], mappingRule: 'explicit' });
await acme.kerberosRealms.uploadKeytab(realm.id, readFileSync('nfs.keytab'));   // bytes, sent as keytabBase64
// or: await acme.kerberosRealms.uploadKeytabBase64(realm.id, base64Text);
await acme.kerberosRealms.principals(realm.id).create({ principal: 'alice', userId: user.id });
await acme.kerberosRealms.removeKeytab(realm.id);
```

Users and credentials carry `posixUid` and `posixGid` (allocated on create; set them on create or update with
values from 1000 to 2147483646, not 65534). System administrators read and change the `files` and `dataPlane.nfs`
settings with `getFilesSettings()`, `updateFilesSettings()`, `getNfsSettings()`, and `updateNfsSettings()`; the
`files` section applies live, and `dataPlane.nfs` needs a restart except for `serverHostnames`. Audit records use the
`nfs` protocol and the `clientCertificate` and `kerberos` auth schemes for NFS, and the file-protocol event types
(`fileProtocolsUpdated`, `clientCertificateRegistered`, `kerberosRealmCreated`, `posixIdsChanged`, and so on).

### SMB through Warden

A tenant offers SMB when it turns it on with access keys, SMB passwords, Kerberos, or any of them together. A client signs in with an access key and
its secret key, or with a user's ID and the SMB password an administrator set. With
Kerberos it presents a ticket of a realm the tenant registered, whose keytab holds the `cifs/<host>@REALM` key.

```ts
await admin.updateSmbSettings({ enabled: true, serverHostnames: ['files.example.com'] });   // needs a restart
await acme.fileProtocols.update({ smb: { enabled: true, accessKey: true, password: true, encryption: 'preferred' } });
const updated = await acme.users.setSmbPassword(user.id, smbPassword);   // 12 to 256 characters, not the login password
await acme.users.removeSmbPassword(user.id);
```

The SMB password is never returned; `smbPasswordSetUtc` on the user says when it was set. Changing or removing it ends the
SMB sessions made with it. `updateFilesSettings({ allowedSmbMethods })` limits what tenants may turn on. Audit records use
the `smb` protocol and the `ntlmAccessKey` and `ntlmSmbPassword` auth schemes.

### Containers over NFS and SMB

Every container is offered over the file protocols its tenant offers. `containers.setFileAccess` withdraws one from NFS or SMB, or lets every
NFS and SMB client only read it, administrators included; clients that are connected follow. It never grants anything, and
REST and S3 are not affected. It needs Update on the container and is audited as `containerFileAccessUpdated`. `fileProtocols.getConnect` returns what
connecting needs (the methods in force, host names, ports, encryption) to anyone of the tenant.

```ts
const media = await acme.containers.setFileAccess(containerId, { smb: false, readOnly: true });   // nfs keeps its value
const connect = await acme.fileProtocols.getConnect();
console.log(media.fileAccess?.smb, connect.nfs.enabled, connect.nfs.port);
```

### Open files and locks through Warden

`acme.fileProtocols.holds` lists and releases what NFS and SMB clients hold in the tenant's containers, by their names in
the tenant. It needs Admin on Tenant. `release` is meant for a client that is known to be gone, as
[above](#open-files-and-locks), and is audited as `fileHoldsReleased`.

```ts
for await (const hold of acme.fileProtocols.holds.all({ protocol: 'smb' })) console.log(hold.container, hold.path);
await acme.fileProtocols.holds.release({ clientId, reason: 'laptop lost' });
```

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

## Using S3

This SDK does not wrap S3: use the AWS SDK for JavaScript (`@aws-sdk/client-s3`) against PepperX's S3 port. The
objects are the same ones the REST and WebSocket clients see, with the same user metadata, content headers, and
checksums (see [docs/S3_API.md](../../docs/S3_API.md)). `examples/s3.mjs` is a runnable walkthrough, tested with
`@aws-sdk/client-s3` and `@aws-sdk/s3-request-presigner` 3.1189.0 against a controller and through Warden:

```ts
import { GetObjectCommand, PutObjectCommand, S3Client } from '@aws-sdk/client-s3';
import { getSignedUrl } from '@aws-sdk/s3-request-presigner';

const s3 = new S3Client({
  endpoint: 'http://127.0.0.1:8001',      // a node's S3 port, or Warden's S3 data plane
  region: 'us-west-1',                    // the region PepperX and Warden accept by default
  forcePathStyle: true,                   // or false for virtual-hosted requests (below)
  credentials: { accessKeyId, secretAccessKey },   // a Warden credential through Warden; anything on an anonymous node
});

await s3.send(new PutObjectCommand({
  Bucket: 'reports', Key: 'q4.txt', Body: 'numbers',
  Metadata: { owner: 'ada' }, ContentDisposition: 'attachment', ChecksumAlgorithm: 'SHA256',
}));

// A lock: the second taker gets 412 PreconditionFailed.
await s3.send(new PutObjectCommand({ Bucket: 'reports', Key: 'lock', Body: 'worker-1', IfNoneMatch: '*' }));

// A conditional read surfaces 304 as an error: treat it as "not modified".
try {
  await s3.send(new GetObjectCommand({ Bucket: 'reports', Key: 'q4.txt', IfNoneMatch: etag }));
} catch (error) {
  if (error.$metadata?.httpStatusCode !== 304) throw error;
}

const url = await getSignedUrl(s3, new GetObjectCommand({ Bucket: 'reports', Key: 'q4.txt' }), { expiresIn: 300 });
```

The tested configuration:

- **Endpoint and region.** A controller's S3 port (8001 by default) or Warden's S3 data plane, region `us-west-1`. A controller
  accepts any credentials by default (`S3.AllowAnonymous`); through Warden use a credential's access key and secret.
  The credential needs a `TenantAdmin` (or other data-plane) credential scope assignment and an owner with a matching
  role assignment, as for the REST data plane ([Credentials](#credentials)); `CreateBucket` through Warden provisions a
  container for the credential's tenant.
- **Addressing.** Path-style (`forcePathStyle: true`) is tested against a controller and through Warden. Virtual-hosted
  (`forcePathStyle: false`, bucket in the host name) needs a base domain and an endpoint on it: `S3.BaseDomains` on a
  controller, or Warden's `dataPlane.s3Protocol.baseDomains` or a tenant's `s3BaseDomain` (`docs/S3_API.md`). It is tested
  through Warden, with base domain `s3.localhost` and endpoint `http://s3.localhost:<port>` (`*.localhost` resolves to
  127.0.0.1).
- **Checksums.** `@aws-sdk/client-s3` adds a CRC32 checksum to uploads by default; PepperX verifies it and stores it,
  and the example's SHA256 (`ChecksumAlgorithm`) is verified and stored the same way. `GetObject` and `HeadObject` with
  `ChecksumMode: 'ENABLED'` return it, and the AWS SDK validates it on `GetObject`. `readObjectMetadata` reports the
  same checksum as `checksumAlgorithm` and `checksumValue`.
- **Conditional writes as a lock.** `IfNoneMatch: '*'` creates only (a second taker gets `412`), and `IfMatch: etag`
  is compare and swap (a stale ETag gets `412`), as over REST.
- **Conditional reads.** `GetObject` with `IfNoneMatch` answers `304`, which the AWS SDK raises as an error with
  `$metadata.httpStatusCode` 304.
- **Presigned URLs.** `getSignedUrl` (SigV4) URLs work with a plain `fetch`, against a controller and through Warden.

Run it against a controller (and, with `PEPPERX_URL`, read the S3-written object through the REST client too; build the SDK
first):

```bash
npm run build
PEPPERX_S3_URL=http://127.0.0.1:8001 PEPPERX_URL=http://127.0.0.1:8000 node examples/s3.mjs   # or npm run example:s3
```

Through Warden set `PEPPERX_S3_URL` to Warden's S3 port, `PEPPERX_S3_ACCESS_KEY` and `PEPPERX_S3_SECRET_KEY` to a
credential's keys, and for the REST step `PEPPERX_URL`, `PEPPERX_ACCESS_KEY`, `PEPPERX_SECRET_KEY`, and
`PEPPERX_TENANT`. `PEPPERX_S3_ADDRESSING=virtual` switches to virtual-hosted requests.

## Other protocols

PepperX also speaks Redis RESP and MCP. Those surfaces are best consumed with their standard clients (`ioredis` or
`node-redis`, and any MCP client) rather than through this SDK, which has no RESP or MCP client. See the protocol
references in the [repository root](../../README.md).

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
node examples/s3.mjs            # the AWS SDK against PepperX S3: metadata, checksums, a lock, 304, presigned URL
```

Run the live tests once against a Durable controller and once against a Memory controller; tests that only apply
to one mode skip on the other. The binary-key and empty-key live tests (`test/keys.live.test.ts`) also
need a server with binary key support and run only with `PEPPERX_M24=1`. The versioning live tests
(`test/versioning.live.test.ts`) need a controller with the versioning engine and run only with `PEPPERX_VERSIONING=1`.
The storage live tests (`test/storage.live.test.ts`) run with the others, except the drain test: it runs only with
`PEPPERX_STORAGE_CLUSTER=1`, against a Durable controller with at least four storage nodes whose data may be lost.

The live tests run only when the controller answers and serves data-plane requests: before running them the
suite (`test/live.ts`) lists containers with the configured credentials (none by default). When the server answers 401 or
403, as PepperX.Warden does without credentials, the live tests skip with that reason (for example "the
server at http://127.0.0.1:8000 requires authentication") instead of failing. Point `PEPPERX_URL` and
`PEPPERX_WS_URL` at a bare controller, or set credentials to run them through Warden:

| Variable | Effect |
|---|---|
| `PEPPERX_URL`, `PEPPERX_WS_URL` | The controller under test. Default `http://127.0.0.1:8000` and `ws://127.0.0.1:8002/`. |
| `PEPPERX_TOKEN` | Send this bearer token (a Warden session token) on every live request. |
| `PEPPERX_EMAIL`, `PEPPERX_PASSWORD` | Sign in for a Warden session, refreshed as needed. Used when `PEPPERX_TOKEN` is unset. |
| `PEPPERX_ACCESS_KEY`, `PEPPERX_SECRET_KEY` | Send a Warden credential's keys directly. Used when neither of the above is set. |
| `PEPPERX_TENANT` | Tenant GUID sent with the credentials above (`x-tenant-guid`), for example `default`. |
| `PEPPERX_S3_URL` | The S3 endpoint for `test/s3.live.test.ts` and `examples/s3.mjs`. Default `http://127.0.0.1:8001`. The test skips, saying why, when it does not answer. |
| `PEPPERX_S3_ACCESS_KEY`, `PEPPERX_S3_SECRET_KEY` | The S3 credential. Default `PEPPERX_ACCESS_KEY` and `PEPPERX_SECRET_KEY` when set, else a placeholder (an anonymous controller accepts any). |
| `PEPPERX_S3_REGION` | The S3 region. Default `us-west-1`. |
| `PEPPERX_S3_ADDRESSING` | `path` (default) or `virtual` (the bucket in the host name; needs a base domain). |

The object attribute and conditional request live tests (`test/attributes.live.test.ts`) run with the other live
tests; their per-version case also needs `PEPPERX_VERSIONING=1`. When the controller also answers over REST, the S3 live test
reads the S3-written object through the REST client as the example's last step.

Through Warden, use a tenant administrator (or a user with equivalent roles) in the tenant named by
`PEPPERX_TENANT`. Controller administration calls (statistics, nodes, memory, settings) and the controller's own
health fields are not served to tenant users on Warden's data plane. The suite detects that from the
server (health without the controller's `Status`, or 403/404 on `GET /v1.0/admin/statistics`) and skips the
controller-admin tests with that reason; run them against a bare controller.

The Warden suites (`test/warden.live.test.ts`, `test/warden.websocket.live.test.ts`, and `test/warden.s3.live.test.ts`)
start their own Memory-mode PepperX controller and Warden on free ports on 127.0.0.1 (SQLite, temporary directories) and
stop them afterwards, with REST, WebSockets, and S3 enabled on both and Warden's S3 base domain set to
`s3.localhost`. The S3 suite provisions a tenant user with the `TenantAdmin` role and a `Hybrid` credential scoped to
`TenantAdmin`, runs `examples/s3.mjs` through Warden path-style and virtual-hosted, checks the S3 audit filters, and
reads and changes the S3 settings (restoring them). They need `dotnet` on PATH and skip otherwise. They build
`src/PepperX.Server` and `src/PepperX.Warden.Server` first; these variables change that:

| Variable | Effect |
| --- | --- |
| `PEPPERX_WARDEN_TESTS=0` | Skip the Warden suite. |
| `PEPPERX_WARDEN_SKIP_BUILD=1` | Use the existing Debug builds without running `dotnet build`. |
| `PEPPERX_NODE_DLL`, `PEPPERX_WARDEN_DLL` | Run these assemblies instead of the Debug builds. |
