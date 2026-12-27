# Filesystem API

Since 0.7.0 every container is also a folder tree. A key such as `reports/2026/q1.csv` is the file `q1.csv` in the
folder `reports/2026`, and the same object is read and written over S3, REST, RESP, WebSockets, MCP, and this API. The
filesystem API addresses that tree by path and by object ID: resolve a path, list a folder by page, create and remove
names, rename a file or a whole folder without moving data, give a file a second name, read and write bytes at an offset,
and commit buffered writes. NFS and SMB on a node (later 0.7.0 items) use the same calls.

The routes live under `/v1.0/containers/{container}/fs` on the REST port (8000 by default), are listed in
`/openapi.json` under the **Files** tag, and have WebSocket and MCP forms (below). Both modes serve them, hard links
included.

## Contents

- [Concepts](#concepts)
- [Routes](#routes)
- [Resolve a path](#resolve-a-path)
- [Objects and attributes](#objects-and-attributes)
- [Listing a folder](#listing-a-folder)
- [Creating names](#creating-names)
- [Removing names](#removing-names)
- [Deleting folders and many files](#deleting-folders-and-many-files)
- [Downloading a zip](#downloading-a-zip)
- [Rename and link](#rename-and-link)
- [Reading and writing bytes](#reading-and-writing-bytes)
- [Snapshots](#snapshots)
- [Errors](#errors)
- [WebSockets](#websockets)
- [MCP](#mcp)
- [Through Warden](#through-warden)
- [Testing](#testing)

## Concepts

**Object IDs.** Every file, folder, link, and structured value has an object ID, a positive 64-bit number that does not
change when the object is renamed or rewritten. An ID that no longer names anything answers `404 StaleObject`; resolve
the path again. A file whose last name is removed while a client has it open keeps answering by its ID until the last open is closed:
it has an empty `Path` and a `LinkCount` of 0, its data can be read, written, locked, and committed and its `SizeBytes` changed, and
anything that needs a name (a link, a rename, other attributes) is `404 StaleObject`. The container's root folder is addressed as `root` (or its own ID, which `GET .../fs/resolve?path=`
returns).

**Paths.** A path is a key without a leading `/`: parts separated by `/`, none empty, none `.` or `..`, none longer than
255 bytes, no NUL byte. The empty path is the root. A name that is not valid UTF-8 travels as `NameBase64` or
`PathBase64`, as keys do elsewhere.

**Folders.** A folder exists when something is below it (an implicit folder) or when it was created (an explicit one,
stored as the zero-byte key `path/`). The API reports both the same way, and both have an object ID that stays when the folder is renamed. Giving an
implicit folder attributes makes it explicit; reading, listing, or addressing it does not. When a file protocol (this API, NFS, or
SMB) removes or renames away the last entry of an implicit folder, the folder stays and becomes explicit, so no file client loses the
folder it is in. When an object protocol (S3, REST objects, RESP, WebSockets, MCP) deletes the last key under an implicit folder, or
that key expires or is evicted, the folder goes with it. This is the same in Durable and Memory mode.

**Kinds.** `File`, `Directory`, `Symlink`, and `StructuredValue` (a hash, list, set, sorted set, stream, or JSON
document: listed and stat-able, but not readable or writable as bytes; use the object routes or RESP), and the special
files `Fifo`, `CharacterDevice`, `BlockDevice`, and `Socket`. A special file is a name with attributes, kept for archives
and clients that make them. It holds no data (`409 NotAFile`), and nothing passes through it. It is stored as an empty
object with the content type `inode/fifo`, `inode/chardevice; major=1; minor=3`, `inode/blockdevice; ...`, or
`inode/socket`, so an empty object written with one of these content types over another protocol is one too. NFS and SMB
clients see it as an empty file.

**Attributes.** `FileAttributes` carries `Mode` (an octal string such as `"0644"`), `Uid`, `Gid`, `LinkCount`,
`AccessedUtc`, `ModifiedUtc`, `ChangedUtc`, `BirthUtc`, `ChangeCounter`, and `DosAttributes`. A new name takes the
container's defaults (`DefaultUid`, `DefaultGid`, `DefaultFileMode`, `DefaultDirectoryMode`) unless the request gives
them. PepperX stores these attributes; it does not enforce permissions against them (Warden decides who may do what).

## Routes

All paths are relative to `/v1.0/containers/{container}/fs`. `{id}` is an object ID or `root`.

| Method | Path | Does | Success |
|---|---|---|---|
| `GET` | `/resolve?path=&pathBase64=&followSymlinks=` | Resolve a path to its entry and object | 200 `FileResolution` |
| `GET` | `/objects/{id}` | An object's attributes | 200 `FileObject` |
| `PATCH` | `/objects/{id}` | Change attributes, truncate, extend | 200 `FileObject` |
| `GET` | `/objects/{id}/entries` | List a folder (query string) | 200 page of `FileEntry` |
| `POST` | `/objects/{id}/entries/enumerate` | List a folder (query in the body) | 200 page of `FileEntry` |
| `POST` | `/objects/{id}/entries` | Create a file, folder, or link | 201 `FileEntry` (200 for an existing entry when not exclusive) |
| `DELETE` | `/objects/{id}/entries?name=&nameBase64=&expectKind=` | Remove a name | 204 |
| `POST` | `/delete` | Delete files, links, and folders with everything in them | 200 `FileDeleteStatus` when it has ended, 202 while it goes on |
| `GET` | `/delete/{jobId}` | How far a delete is | 200 `FileDeleteStatus` |
| `DELETE` | `/delete/{jobId}` | Stop a delete | 200 `FileDeleteStatus` |
| `POST` | `/zip` | Files and folders as one zip archive | 200 `application/zip` |
| `POST` | `/rename` | Rename or move a name | 200 `FileRenameResult` |
| `POST` | `/link` | Give a file another name | 201 `FileEntry` |
| `GET` | `/objects/{id}/data?offset=&count=` | Read bytes (or a `Range` header) | 200 bytes (206 with `Range`) |
| `PUT` | `/objects/{id}/data?offset=&stable=` | Write the raw body at an offset | 200 `FileWriteResult` |
| `POST` | `/objects/{id}/commit` | Commit buffered writes | 200 `FileCommitResponse` |

The `/state/*` routes (clients, locks, opens, grants, and `GET /state/grants?clientId=` for the grants held) are internal: Warden uses them to keep the NFS and SMB state it
hosts in the cluster's shared state, Warden refuses them to every tenant principal, and the SDKs do not offer them.
They are documented in `/openapi.json`.

Warden's NFS and SMB servers use `/v1.0/fs/state/instances/{instanceId}` (`PUT`, `DELETE`, `POST /renew`, `/nfs`, `/smb`), which is
internal in the same way:

- **An instance** is one NFS or SMB server outside the cluster. Its ID starts with `warden-`. The first `PUT` sets its secret; a later
  one must present the same secret. Each `PUT` answers a new token (header `x-pepperx-state-token`), and earlier tokens stop working.
- **Every change is checked with the token and the lease in one database transaction.** `412 PreconditionFailed` means another process
  took the instance over, or its lease ended. An instance can change only its own clients, opens, and locks.
- **A change carries a sequence number.** One that arrives after a later one changes nothing (`Outcome: Stale`).
- **When the lease ends,** SMB state is released. NFS state is held for reclaim in a grace period, as for a node that died. A `PUT` with
  the secret does the same at once.
- **Releases.** Warden asks `GET .../releases` for the opens and locks of its clients that an administrator
  [released](REST_API.md#open-files-and-locks) (a long poll), lets go of them, and answers with `POST .../releases`.

## Resolve a path

```
GET /v1.0/containers/photos/fs/resolve?path=reports/2026/q1.csv
```

```json
{
  "Path": "reports/2026/q1.csv",
  "ParentId": 4700,
  "Name": "q1.csv",
  "Object": { "ObjectId": 4711, "ContainerName": "photos", "Kind": "File", "SizeBytes": 1048576, "ETag": "\"c-7\"", "VersionId": "null", "FileAttributes": { "Mode": "0644", "Uid": 1000, "Gid": 1000, "LinkCount": 1, "ChangeCounter": 7 } }
}
```

`followSymlinks=true` follows links in every part of the path, the last included, up to `Files.MaxSymlinkDepth`
links (default 40); the default follows none, so a link answers as itself. A missing part is `404 NotFound` with `Context: { "ResolvedPath": "reports",
"MissingName": "2026" }`; a file in the middle of the path is `409 NotADirectory`.

## Objects and attributes

`GET /objects/{id}` answers the `FileObject`: `ObjectId`, `ContainerName`, `Path` (one of its names for a hard-linked
file; empty for the root), `Kind`, `SizeBytes`, `ContentType`, `ETag`, `VersionId`, `FileAttributes`, and `SymlinkTarget`
or `ValueType` where they apply. A folder also has `EntryCount`, the number of names directly in it, and a device has
`DeviceMajor` and `DeviceMinor`.

`PATCH /objects/{id}` changes any of `Mode`, `Uid`, `Gid`, `SizeBytes`, `AccessedUtc`, `ModifiedUtc`,
`ModifiedToServerTime`, and `DosAttributes`; a property left out keeps its value.

```json
{ "Mode": "0600", "SizeBytes": 0 }
```

- `Mode` is three or four octal digits in a string. A number (`644`) is refused with 400, because JSON would read it as
  decimal.
- `Uid` and `Gid` are 0 to 4294967294.
- `SizeBytes` truncates or extends a file; extending leaves a hole that reads as zeros. On a folder it is
  `409 IsADirectory`, on a link, structured value, or special file `409 NotAFile`. A truncate is a new version in a versioned container.
- Read-only fields (`ObjectId`, `LinkCount`, `ChangedUtc`, and the rest) and unknown fields are refused with 400.
- `If-Match: "<etag>"` changes nothing unless the ETag matches (`412 PreconditionFailed`).
- The container's root folder takes `Mode`, `Uid`, `Gid`, `AccessedUtc`, `ModifiedUtc`, and `DosAttributes` like any folder
  (`PATCH /objects/root`). Attributes nobody set are the container's defaults (default folder mode, owner, and group; the
  container's creation time).
- A folder's `ModifiedUtc`, `ChangedUtc`, and `ChangeCounter` move whenever this API, NFS, or SMB creates, links, renames,
  or removes a name directly in it. Object writes and deletes over REST, S3, and RESP do not move them.

## Listing a folder

```
GET /v1.0/containers/photos/fs/objects/root/entries?maxResults=100&includeAttributes=true
```

```json
{
  "Success": true,
  "MaxResults": 100,
  "ContinuationToken": "cTEuY3N2",
  "EndOfResults": false,
  "TotalRecords": 250,
  "RecordsRemaining": 150,
  "Objects": [ { "Name": "q1.csv", "Path": "reports/2026/q1.csv", "ObjectId": 4711, "Kind": "File", "Attributes": { "Mode": "0644", "SizeBytes": 1048576 } } ]
}
```

| Parameter | Default | Meaning |
|---|---|---|
| `maxResults` | 100 | Names per page, 1 to 1000 (larger values are clamped to 1000) |
| `continuationToken` | none | Token from the previous page; opaque |
| `skip` | 0 | Names to skip; not stable while the folder changes; not with a token |
| `prefix` | none | Only names that start with this |
| `ordering` | `KeyAscending` | The only order; any other value is 400 |
| `includeAttributes` | false | Add each entry's attributes, size, link target, value type, and device numbers, and a folder's `EntryCount` |

`POST .../entries/enumerate` takes the same fields in PascalCase in the body and answers the same page.

Order. A folder lists in the byte order of its names, in both modes. The token names the last entry returned, so paging
by token never repeats or skips an entry that was there throughout, whatever else is created or removed meanwhile.
`TotalRecords` counts the folder's names (those with the prefix, when one is given), and `RecordsRemaining` counts those
after the page. Both are counted for each page, and so is each folder's `EntryCount`: leave `includeAttributes` out when
you do not need it. Listing a file is `409 NotADirectory`.

## Creating names

`POST /objects/{id}/entries` creates below the folder `{id}`:

```json
{ "Path": "reports/2026", "Kind": "Directory", "CreateParents": true, "Mode": "0755" }
```

| Field | Meaning |
|---|---|
| `Name` or `NameBase64` | One name in the folder |
| `Path` or `PathBase64` | Several parts below the folder (instead of `Name`) |
| `CreateParents` | Make missing folders of `Path` (as `mkdir -p`); default false |
| `Kind` | `File` (an empty file), `Directory`, `Symlink`, `Fifo`, `CharacterDevice`, `BlockDevice`, or `Socket` |
| `SymlinkTarget` | The link's target, stored as given and not resolved, at most 4096 bytes (`413 TooLarge`); Symlink only |
| `DeviceMajor`, `DeviceMinor` | A device's numbers, 0 to 4294967295, default 0; devices only |
| `Mode`, `Uid`, `Gid` | Attributes; default from the container |
| `Exclusive` | Default true: an existing name is `409 AlreadyExists` with `Context.ObjectId`. False answers 200 with the existing entry when it has the same kind |

A name that cannot be a key is `400 InvalidKey` with the reason. In a case-insensitive container (`NameCase:
Insensitive`) every route of this API finds a name in any case and answers its stored spelling, and new names go into the
stored folder. Creating a name that differs from an existing one only in case is `409 NameCaseConflict`. The object routes,
S3, and RESP still need the exact key.

## Removing names

`DELETE /objects/{id}/entries?name=q1.csv` removes one name from the folder `{id}` (204). A folder must be empty
(`409 NotEmpty`, with `Context.EntryCount`). `expectKind=File` or `expectKind=Directory` refuses the other kind (`409 IsADirectory` or
`NotADirectory`), as `unlink` and `rmdir` do. In a versioned container the name keeps its history behind a delete marker.
Removing one name of a hard-linked file leaves the others.

## Deleting folders and many files

`POST /delete` deletes files, links, and folders with everything in them:

```json
{ "Entries": [ { "Path": "reports/2025" }, { "ParentId": 4700, "Name": "q1.csv", "ExpectKind": "File" } ] }
```

`Entries` names 1 to 1000 of them, each by `Path` (or `PathBase64`), or by its folder's `ParentId` and its `Name` (or `NameBase64`).
`ExpectKind` (`File` for anything but a folder, or `Directory`) leaves an entry that is of the other kind. The answer:

```json
{
  "JobId": "job_mz1m2b3c_Hq7Wn4KxR2d", "State": "Running", "CancelRequested": false, "Deleted": 18500, "Failed": 1,
  "Failures": [ { "Path": "reports/2025/open.xlsx", "Error": "ShareModeConflict", "Message": "..." } ],
  "Error": null, "CreatedUtc": "2026-12-26T10:00:00Z", "CompletedUtc": null
}
```

Every delete is a `FileDelete` [job](JOBS.md). The call waits up to 2 seconds for it. A small one has ended by then (`200`). A larger one
goes on by itself (`202`), whether or not the caller stays: read it with `GET /delete/{jobId}` until `State` is `Completed`, `Cancelled`,
or `Failed`. Names go in small transactions, so other work in the container goes on. If the controller stops, another one goes on from
where it was; `Deleted` may then be short by the names of the last moment. In Memory mode a delete ends with the process, as the data does.

What to expect:

- **It is not all or nothing.** Names go one after another, and readers see them go. `DELETE /delete/{jobId}` stops the delete within
  about a second: what is gone stays gone, the rest stays.
- **A name that cannot be deleted is left, and everything else goes.** `Failed` counts such names and `Failures` lists the first 100:
  `ShareModeConflict` (open in a client that does not share deletes), `NotFound` (an entry of the request that is not there),
  `NotADirectory` or `IsADirectory` (`ExpectKind`), `StaleObject` (see below), `NotEmpty`. A folder that stays only because something in
  it stays is not listed. So `Completed` with `Failed` above 0 means that something is left.
- **A malformed entry is `400`, and nothing is deleted.** So is the root folder. Overlapping entries count once.
- **Files written into a folder while it is deleted go too**, if the delete comes to them. It goes through a folder that is not empty at
  the end once more. If there is still something new in it, the folder stays with `NotEmpty`.
- **An entry of the request that is renamed or replaced after the call is left**, with `StaleObject`, also in the middle of a folder. A
  new folder that takes its name is not touched.
- **Links are deleted, not followed**, so nothing outside the folder goes. Another name of a hard-linked file stays.
- **In a versioned container** each file gets a delete marker and keeps its versions; `Deleted` counts names.
- **A file that a client has open** loses its name, and its content stays until the close, as with a single removal.
- The folder an entry was in stays, even when nothing is left in it.

## Downloading a zip

`POST /zip` takes the same `Entries` and answers one zip archive, written while it is sent: nothing is stored first, and any size works
(Zip64). An empty `Path` is the whole container.

```sh
curl -X POST "http://127.0.0.1:8000/v1.0/containers/shop/fs/zip" -H 'Content-Type: application/json' \
  -d '{"Entries":[{"Path":"reports/2026"}]}' -o 2026.zip
```

- Each entry is at the top of the archive under its own name, with everything below it, empty folders included. Two entries of the same
  name become `a.txt` and `a (2).txt`. Times, permission bits, and relative links that stay inside the archive are kept.
- **What an archive cannot hold is left out and listed in a file `NOT INCLUDED.txt` at its end**: links that are absolute or lead out of the
  archive, structured values, special files, and files a client has open without sharing reads.
- **Names are safe to unpack.** None is absolute or has a `..` part. Control characters, backslashes, and bytes that are not UTF-8 are
  written as `%XX`. If that makes two names equal, the later one ends in `~` and its object ID.
- An entry that is not there is `404`, and one of the other kind than `ExpectKind` `409`, before anything is sent. After that an error can
  only end the connection, so a client sees a broken download and never a short archive that looks complete.
- Files are read as they are saved when the archive comes to them. It is not a snapshot: for one moment in time, read a
  [snapshot](#snapshots) instead. Buffered writes that are not committed are not in it.
- The length is not known before the end (`Transfer-Encoding: chunked`). The zip is REST only.

## Rename and link

`POST /rename` renames or moves a name inside the container, by folder ID and name or by path:

```json
{ "SourcePath": "reports/2026", "TargetPath": "archive/2026", "Replace": false }
```

```json
{ "SourceParentId": 4700, "SourceName": "q1.csv", "TargetParentId": 4800, "TargetName": "q1.csv" }
```

A rename moves no data, and a folder moves with everything below it. The target's folder must exist. An existing target
is `409 AlreadyExists` unless `Replace` is true; then a file replaces a file and a folder replaces an empty folder.
Moving a folder below itself is `409 RenameCycle`. The answer gives `ObjectId`, `ParentId`, `Name`, `Path`, and
`ReplacedObjectId` when something was replaced.

`POST /link` gives a file another name, in both modes:

```json
{ "ObjectId": 4711, "TargetPath": "latest.csv" }
```

Folders cannot be linked (`409 IsADirectory`). A file has at most `Files.MaxLinkCount` names (default 65000); one more is
`409 TooManyLinks`. The new entry's `LinkCount` counts every name.

## Reading and writing bytes

**Read.** `GET /objects/{id}/data?offset=0&count=4096` answers the raw bytes (`application/octet-stream`) with:

| Header | Meaning |
|---|---|
| `x-pepperx-eof` | `true` when the read reached the end of the file |
| `ETag` | The committed content's ETag |
| `x-pepperx-change-counter` | The committed content's change counter |
| `x-pepperx-object-id` | The object ID |

The query form never fails at the end of a file: a read past the end is 200 with no bytes and `x-pepperx-eof: true`.
`count` defaults to and is at most 67108864 (64 MiB). The `Range: bytes=first-last` header form (and `bytes=-N` for the
last N bytes) answers 206 with `Content-Range`, and 416 when the range starts past the end. Holes read as zeros. A folder
is `409 IsADirectory`; a link, structured value, or special file `409 NotAFile`.

**Write.** `PUT /objects/{id}/data?offset=0&stable=true` writes the raw body at the offset. Writing past the end leaves a
hole. The body is at most 64 MiB (`413 TooLarge`).

- `stable=true` (the default) commits before answering.
- `stable=false` buffers the bytes on the controller that took the request until `POST .../commit` on the same
  controller, buffer pressure, or `Files.WriteBackMaxAgeMs`. Reads on that controller include the buffered bytes, and so does
  `SizeBytes` in every answer about the file (by path, by object ID, and in listings), before, during, and after the commit.
  Other controllers see both at commit. `ETag`, the change counter, and the times are those of the committed content. Behind a balancer that spreads requests across controllers, keep `stable=true`.
- `If-Match` refuses the write when the file's ETag differs (`412 PreconditionFailed`).

- While storage refuses commits, buffered writes stay in memory. When they pass `Files.WriteBackMaxBytes` and cannot be
  flushed, a write is `503 WriteBufferFull` with `Retry-After: 1`; nothing accepted is lost, and writes are taken again
  once the buffer drains.

**Share modes.** A file that an NFS or SMB client has open without sharing reads, writes, or deletes refuses them here too:
`409 ShareModeConflict` with `Context.Holder`. This covers reading and writing bytes, `SizeBytes`, removing, renaming, and
replacing, over REST, WebSockets, and MCP.

The object routes, S3, RESP, the command interface, and their WebSocket and MCP equivalents keep to share modes as well, for the
current version of a value of any type:

| Operation | Needs the open to share |
|---|---|
| Reading an object or a value | Reads |
| Writing, appending to, or replacing it, also as the target of a copy, a move, or a `STORE` | Writes |
| Deleting it, moving it away, taking it (`DEL`, `UNLINK`, `GETDEL`, `RENAME`), or removing its last member | Deletes |

| Interface | Refusal |
|---|---|
| Object routes, WebSockets, MCP | `409 ShareModeConflict`, with `Context.Holder` |
| `POST .../command` | `400 CommandError`; in `POST .../transaction`, that command's error |
| S3 | `409 OperationAborted` |
| RESP | `ERR '{key}' is open by ...` |

Not checked: metadata, tags, and expiry; asking whether something exists, its type, or its size (`HEAD`, `EXISTS`, `TYPE`, `TTL`,
listings); a version named by its version ID; expiry and lifecycle rules; and work on a whole container (flush, delete, restore,
rollback). An NFSv4 open can refuse reads and writes but not deletes, and a deleted file stays readable to the clients that have it
open. In Durable mode the check is part of the statements an operation runs anyway and takes no round trip of its own. Memory mode
checks before a command runs, so it can also refuse one that would have changed nothing.

The header `x-pepperx-fs-client` names a client of the `/state/*` routes whose own opens do not count; `*` is for a caller that checks
share modes itself when it opens files, as Warden's NFS server does. The filesystem, object, and command routes read it. Warden removes it from a tenant's requests. Share modes are cooperative, not access control.

The answer is a `FileWriteResult`: `ObjectId`, `Offset`, `BytesWritten`, `SizeBytes`, `Committed`, `WriteVerifier`,
`ChangeCounter`, and `VersionId`. `WriteVerifier` is also sent as `x-pepperx-write-verifier`.

**Commit.** `POST /objects/{id}/commit` commits this controller's buffered writes of the file as one change (one new
version in a versioned container) and answers `FileCommitResponse`. With nothing buffered it answers the current state.
A `WriteVerifier` that differs from the one your writes answered means the controller restarted and those writes were
lost; send them again.

## Snapshots

A [snapshot](SNAPSHOTS.md) can be read as the folders and files it holds. These routes are REST only and never write.

| Route | |
|---|---|
| `GET .../fs/objects/{id}/snapshots` | The snapshots that hold a live folder, newest first, as an array of `{ SnapshotId, Name, AsOfUtc, ExpiresUtc, Path }`. `Path` is the folder's path then; it differs when the folder was renamed since |
| `GET /v1.0/containers/{container}/snapshots/{snapshot}/fs/entry` | One file or folder: `NodeId`, `Name`, `Path`, `Kind`, `ObjectId`, and `Attributes` as they were, with a link's `SymlinkTarget` |
| `GET .../snapshots/{snapshot}/fs/entries` | A folder by page, in byte order: `maxResults` (1 to 1000, 100) and `continuationToken`. The page has no totals |
| `GET .../snapshots/{snapshot}/fs/data` | Bytes from `offset`, at most `count` (64 MiB), with `x-pepperx-eof` |

The last three name the file with one of:

- `path`: the path as it was then, empty for the root folder, or `pathBase64` for one that is not valid UTF-8.
- `node`: the `NodeId` of an entry, 36 hexadecimal characters that name it in this snapshot for good.

`ObjectId` is the live object the entry was taken of, the same for every name of a hard-linked file, and 0 for a folder that existed
only because of the names under it. Reading a snapshot changes no access time.

A path the snapshot does not hold is `404 NotFound`, a `NodeId` that names nothing `404 StaleObject`, a missing snapshot
`404 SnapshotNotFound`, and one that is not ready `409 SnapshotNotReady`.

```sh
curl "http://127.0.0.1:8000/v1.0/containers/shop/fs/objects/root/snapshots"
curl "http://127.0.0.1:8000/v1.0/containers/shop/snapshots/nightly/fs/entries?path=reports/2026"
curl "http://127.0.0.1:8000/v1.0/containers/shop/snapshots/nightly/fs/data?path=reports/2026/q1.csv&offset=0&count=4096"
```

## Errors

Every error answer is the usual `{ "Error", "Message", "StatusCode", "Context" }` body.

| Code | Status | When |
|---|---|---|
| `InvalidKey` | 400 | A name or path that cannot be a key, such as a part over 255 bytes, checked before any lookup |
| `BadRequest` | 400 | A malformed request, unknown field, or a number where `Mode` needs a string |
| `NotFound` | 404 | The container, or a part of the path (`Context.ResolvedPath`, `Context.MissingName`) |
| `StaleObject` | 404 | The object ID names nothing any more (`Context.ObjectId`) |
| `AlreadyExists` | 409 | The name exists (`Context.ObjectId`, `Context.Path`) |
| `NotADirectory` | 409 | A folder was expected, or a folder is renamed onto something else |
| `IsADirectory` | 409 | A folder where a file was expected, or something else is renamed onto a folder |
| `NotAFile` | 409 | Bytes asked of a link, structured value, or special file |
| `NotEmpty` | 409 | Removing or replacing a folder that has names (`Context.EntryCount`) |
| `TooManyLinks` | 409 | A file already has `Files.MaxLinkCount` names (`Context.MaxLinkCount`) |
| `RenameCycle` | 409 | Moving a folder below itself |
| `NameCaseConflict` | 409 | A name that differs only in case in a case-insensitive container |
| `ShareModeConflict` | 409 | Another client has the file open and does not share the access (`Context.Holder`) |
| `LockConflict` | 409 | The internal state routes |
| `PreconditionFailed` | 412 | `If-Match` does not match |
| `TooLarge` | 413 | A write body over 64 MiB, or a path over `Storage.MaxKeyBytes` (a folder's key counts its trailing `/`) |
| `WriteBufferFull` | 503 | The write-back buffer is full and cannot be flushed; retry (`Retry-After`) |

## WebSockets

Fourteen operations in `WsOperationEnum` mirror the routes. The envelope's `Container` names the container; object IDs and
names go in `Body`; `Result` is the REST body. Bytes travel as base64: in the request envelope's `DataBase64` for a
write, and in the response's `DataBase64` for a read. A read answers at most three quarters of
`Websocket.MaxMessageBytes`.

| Operation | Body | REST |
|---|---|---|
| `FileResolve` | `{ Path, PathBase64, FollowSymlinks }` | `GET .../fs/resolve` |
| `FileObjectRead` | `{ ObjectId }` | `GET .../fs/objects/{id}` |
| `FileAttributesUpdate` | `{ ObjectId, IfMatch, ...attributes }` | `PATCH .../fs/objects/{id}` |
| `FileEntryList` | `{ ObjectId, ...query }` | `POST .../entries/enumerate` |
| `FileEntryCreate` | `{ ObjectId, ...create fields }` | `POST .../entries` |
| `FileEntryDelete` | `{ ObjectId, Name, NameBase64, ExpectKind }` | `DELETE .../entries` |
| `FileDelete` | `{ Entries }` | `POST .../fs/delete` |
| `FileDeleteRead` | `{ JobId }` | `GET .../fs/delete/{jobId}` |
| `FileDeleteCancel` | `{ JobId }` | `DELETE .../fs/delete/{jobId}` |
| `FileRename` | the rename body | `POST .../fs/rename` |
| `FileLink` | the link body | `POST .../fs/link` |
| `FileDataRead` | `{ ObjectId, Offset, Count }` | `GET .../data` |
| `FileDataWrite` | `{ ObjectId, Offset, Stable, IfMatch }` and `DataBase64` | `PUT .../data` |
| `FileCommit` | `{ ObjectId }` | `POST .../commit` |

`ObjectId` may be `"root"`.

```json
{ "RequestId": "f1", "Operation": "FileDataRead", "Container": "shop", "Body": { "ObjectId": 4182, "Offset": 0, "Count": 4096 } }
```

```json
{ "RequestId": "f1", "Type": "Response", "Success": true, "StatusCode": 200, "Result": { "ObjectId": 4182, "Offset": 0, "BytesRead": 4096, "Eof": false }, "DataBase64": "aWQsc2t1LHF0eQox..." }
```

## MCP

Eight tools, by path: `pepperx_file_list` (a folder by page, with attributes by default), `pepperx_file_stat` (one
path's attributes), `pepperx_file_read` (bytes by offset and count, at most `Mcp.MaxInlineBytes`, as text when they are
UTF-8 and as `DataBase64` otherwise), `pepperx_file_write` (a small file, replacing it or writing at an offset, creating
folders with `createParents`), `pepperx_file_delete` (files and folders with everything in them), `pepperx_file_delete_read` and
`pepperx_file_delete_cancel` (how far a delete is, and stopping it), and `pepperx_key_renames` (the keys the 0.7.0 upgrade renamed). See
[MCP_API.md](MCP_API.md#file-tools).

## Through Warden

Warden classifies every route: resolve, stat, listing, reads, and the zip are `Read` on `Object`; creating a name and linking are
`Create`; writing bytes, commit, attributes, and rename are `Update`; removing a name is `Delete`, and so is starting, reading, or
stopping a delete. A rename with
`Replace: true` also needs `Delete`. The `/state/*` routes are system-only. Container names in bodies and answers are
rewritten for tenants as on every other route.

## Testing

`FsApiSuite` (T-FSAPI-01 to T-FSAPI-31), `FsApiRulesSuite` (T-FSRULE-01 to T-FSRULE-14), `FsApiWebsocketSuite` (T-FSWS-01 to T-FSWS-07), and `FsApiMcpSuite`
(T-FSMCP-01 to T-FSMCP-06), `FsDeleteSuite`, and `FsZipSuite` in `src/Test.Shared` run in Durable and Memory mode under all three runners. The Postman node
collection has a **Files** folder, and `tests/files/pjdfstest` runs pjdfstest through this API.
