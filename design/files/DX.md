# File protocols: developer experience design

Work item FP21 of `archive/FILE_PROTOCOLS_PLAN.md`: the contract for everything a developer or operator writes against for NFS
and SMB. Build it literally. Where this file and the plan disagree, this file holds, and the difference is listed in
[Changes to the plan](#changes-to-the-plan). Choices the plan does not make are marked **Proposed**; each needs the
maintainer's nod in FP21.4.

UX and DX design by an agent reviewer, 2026-12-23. The reviewer did not design the storage model and wrote the
[DX tasks](#dx-tasks) against this design before any of it exists. Nothing here is built; responses are designed
examples, not captures. Names were checked against `docs/REST_API.md`, `docs/WEBSOCKETS_API.md`, `docs/WARDEN.md`, the
settings classes in `src/PepperX.Core/Settings` and `src/PepperX.Warden.Server/Settings`, `ApiErrorEnum`,
`WsOperationEnum`, the MCP tool registry in `McpProtocolHandler.cs`, the Warden management routes and models, the three
SDKs, and both Postman collections, at `feature/v0.7.0` 2f28a936. `design/files/UX.md` uses these names.

## Contents

- [Conventions](#conventions)
- [Names](#names)
- [Containers](#containers)
- [File attributes on the object surfaces](#file-attributes-on-the-object-surfaces)
- [Node filesystem API](#node-filesystem-api)
- [Protocol state routes (Warden only)](#protocol-state-routes-warden-only)
- [NFS exports, SMB shares, SMB accounts](#nfs-exports-smb-shares-smb-accounts)
- [Key renames](#key-renames)
- [Settings: controller](#settings-controller)
- [Warden management API](#warden-management-api)
- [Warden data plane](#warden-data-plane)
- [Settings: Warden](#settings-warden)
- [Errors](#errors)
- [Log lines](#log-lines)
- [WebSocket operations](#websocket-operations)
- [MCP tools](#mcp-tools)
- [SDKs](#sdks)
- [Postman](#postman)
- [DX tasks](#dx-tasks)
- [Findings](#findings)
- [Naming review](#naming-review)
- [Changes to the plan](#changes-to-the-plan)

## Conventions

**Node routes** follow `docs/REST_API.md`: JSON properties are PascalCase, query parameters camelCase, enums travel by
name, timestamps are UTC ISO 8601 ending in `Utc`, byte counts end in `Bytes`, and a response may omit a property whose
value is null. Errors keep the body `{ Error, Message, StatusCode, Context }`. Lists return `EnumerationResult<T>`, whose
records are in `Objects` whatever they are (directory entries too), and every list has `GET /{collection}` and
`POST /{collection}/enumerate` with the same answer.

**Warden management routes** follow `docs/WARDEN_REST_API.md`: camelCase JSON, `{tenantGuid}` in paths, collections
created with `PUT` on the collection, errors `{ error, message, requestId, traceId, details }`.

**Object IDs are numbers.** An object ID is a 64-bit integer from a sequence, never reused (FP1.1). JSON carries it as a
number. **Proposed**: the sequence's maximum is 2^53 - 1, so JavaScript reads every ID exactly; the migration and the
sequence definition enforce it. The root folder of every container has ID `1`, and `root` is accepted in its place in a
path (`/fs/objects/root/entries`).

**Names travel in the query string or the body, never in a path segment**, for the reason REST_API.md gives for keys: a
name may hold any byte but `/` and NUL. Every name field has a `Base64` twin (`Name` and `NameBase64`, `?name=` and
`?nameBase64=`) for names that are not valid UTF-8, with the same rules as `Key` and `KeyBase64`. Paths (`?path=`,
`Path`) are keys without a leading slash: `reports/2026/q1.csv`. The empty path is the root.

**Permissions are octal strings.** `Mode` is `"0644"`: three or four octal digits, permission and special bits only
(setuid `4000`, setgid `2000`, sticky `1000`); the file type is `Kind`, never part of `Mode`. A number is refused with
`400`, because `644` and `0644` would mean different things in JSON.

**Times** have 100-nanosecond precision (seven fractional digits). NFS nanoseconds are truncated to that.

**Behind Warden** the same node routes are reached through Warden's REST data plane, with the tenant's container
names; see [Warden data plane](#warden-data-plane).

## Names

| Thing | Model (C# server and SDK) | JSON | Enum values |
|---|---|---|---|
| A file, folder, link, or structured value | `FileObject` | `ObjectId`, `Kind`, ... | `FileKindEnum`: `File`, `Directory`, `Symlink`, `StructuredValue` |
| Its attributes, wherever they appear | `FileAttributes` | `FileAttributes` | |
| One name in a folder | `FileEntry` | `Name`, `ObjectId`, `Kind`, `Attributes` | |
| Name case of a container | | `NameCase` | `NameCaseEnum`: `Sensitive`, `Insensitive` |
| Windows attributes | | `DosAttributes` (array) | `DosAttributeEnum`: `ReadOnly`, `Hidden`, `System`, `Archive` |
| NFS export | `NfsExport`, `NfsExportRequest` | | `NfsSquashEnum`: `None`, `Root`, `All` |
| SMB share | `SmbShare`, `SmbShareRequest` | | `SmbGuestAccessEnum`: `None`, `ReadOnly`, `ReadWrite`; `SmbEncryptionEnum`: `Off`, `Preferred`, `Required` |
| SMB account (node) | `SmbAccount`, `SmbAccountRequest` | | `SmbAccountSourceEnum`: `Api`, `Settings` |
| Renamed key | `KeyRename` | | `KeyRenameRuleEnum`: `EmptySegment`, `LeadingSlash`, `DotSegment`, `NulByte`, `LongComponent`, `FileDirectoryClash`, `TargetTaken` |
| Tenant policy (Warden) | `TenantFileProtocols` | `nfs`, `smb`, `offered` | `NfsMutualTlsModeEnum`: `Off`, `Allowed`, `Required`; `KerberosFlavorEnum`: `Off`, `Krb5`, `Krb5i`, `Krb5p` |
| Kerberos realm (Warden) | `KerberosRealm`, `KerberosRealmRequest`, `KerberosPrincipalMap` | | `PrincipalMappingEnum`: `EmailLocalPart`, `Exact`, `ExplicitOnly` |
| Client certificate (Warden) | `ClientCertificate`, `ClientCertificateRequest` | | |

ID prefixes follow the existing K-sortable form (`ctr_`, `stn_`, `pol_`): `nfx_` NFS export, `shr_` SMB share, `kre_` key
rename; Warden `krb_` realm, `kpm_` principal map, `ccr_` client certificate. SMB accounts are addressed by name, because
that is what clients type and what shares list.

## Containers

`PUT /v1.0/containers` takes three new fields. Existing containers report `ChunkBytes` 4194304 and `NameCase`
`Sensitive`.

| Field | Type | Default | Notes |
|---|---|---|---|
| `ChunkBytes` | long | `Files.DefaultChunkBytes` | 1 MiB to 64 MiB, a power of two (**Proposed**: powers of two keep piece arithmetic exact and the dashboard's choice to seven values). `400` otherwise. Fixed at creation (F3) |
| `NameCase` | enum | `Sensitive` | `Sensitive` or `Insensitive` (case-preserving). Fixed at creation (F14) |
| `FileDefaults` | object | from `Files.*` | `{ Uid, Gid, FileMode, DirectoryMode }`, applied to objects written without attributes. Change later with the route below |

```bash
curl -X PUT "$PX/v1.0/containers" -H 'Content-Type: application/json' \
  -d '{"Name":"shop","ChunkBytes":8388608,"NameCase":"Insensitive","FileDefaults":{"Uid":1000,"Gid":1000,"FileMode":"0664","DirectoryMode":"0775"}}'
```

The container record gains:

```json
{
  "Name": "shop",
  "ChunkBytes": 8388608,
  "NameCase": "Insensitive",
  "FileDefaults": { "Uid": 1000, "Gid": 1000, "FileMode": "0664", "DirectoryMode": "0775" },
  "KeyRenameCount": 0
}
```

**`PUT /v1.0/containers/{container}/file-defaults`** (**Proposed**) replaces `FileDefaults` and answers with the
container. It changes nothing already stored. `ChunkBytes` and `NameCase` have no update route; a `PUT /v1.0/containers`
for an existing name is `409 Conflict` as today.

## File attributes on the object surfaces

Every object has file attributes (FP1.6, FP4.7). They are called **file attributes** everywhere, because REST_API.md
already uses "object attributes" for user metadata and content headers.

**Per object, not per version (Proposed).** Mode, owner, group, link count, Windows attributes, and the change counter
belong to the object ID; changing them never adds a version. Size and `ModifiedUtc` are recorded with each version, so
reading an old version reports its own size and modification time and the object's current permissions. The plan does
not say which; this is what NFS and SMB clients expect (`chmod` is not a save), and it keeps `UpdateMetadataAsync`'s rule
that metadata changes make no version.

**Writes keep them.** An overwrite over S3, REST, RESP, WebSockets, or MCP keeps mode, owner, group, and Windows
attributes, and sets `ModifiedUtc` and `ChangedUtc`. This differs from user metadata, which a write replaces; the
difference is stated in REST_API.md beside the user metadata rule. A new key gets the container's `FileDefaults`.

### The `FileAttributes` block

```json
{
  "ObjectId": 4182,
  "Kind": "File",
  "Mode": "0644",
  "Uid": 1000,
  "Gid": 1000,
  "LinkCount": 1,
  "AccessedUtc": "2026-12-23T10:14:02.1183327Z",
  "ModifiedUtc": "2026-12-23T10:14:02.1183327Z",
  "ChangedUtc": "2026-12-23T10:14:02.1183327Z",
  "BirthUtc": "2026-12-22T08:00:11.0000000Z",
  "ChangeCounter": 43,
  "DosAttributes": ["Archive"]
}
```

`AccessedUtc` is updated lazily (**Proposed**: at most once a day per object, the `relatime` rule), because writing a row
on every read would be the regression FP17 measures against.

### REST

| Route | Change |
|---|---|
| `GET .../object/metadata`, every listing and search result | `FileAttributes` block added |
| `PUT .../object/metadata` | Accepts `FileAttributes` with any of `Mode`, `Uid`, `Gid`, `AccessedUtc`, `ModifiedUtc`, `DosAttributes`; the others are read-only (`400` names the field) |
| `POST .../object` (JSON write) | Accepts `FileAttributes` as above for a new key; on an existing key it changes them too |
| Raw `PUT .../object` | Request headers `x-pepperx-file-mode`, `x-pepperx-file-uid`, `x-pepperx-file-gid`, `x-pepperx-file-mtime` (ISO 8601) |
| `GET` and `HEAD .../object` | Response headers `x-pepperx-object-id`, `x-pepperx-file-mode`, `x-pepperx-file-uid`, `x-pepperx-file-gid`, `x-pepperx-file-mtime`, `x-pepperx-change-counter`; listed in `Access-Control-Expose-Headers` |

```bash
curl -X PUT "$PX/v1.0/containers/shop/object/metadata?key=reports/2026/q1.csv" \
  -H 'Content-Type: application/json' -d '{"FileAttributes":{"Mode":"0640","Gid":2000}}'
```

### S3

| Operation | Change |
|---|---|
| `HeadObject`, `GetObject` | The same `x-pepperx-file-*`, `x-pepperx-object-id`, and `x-pepperx-change-counter` response headers. SDKs expose them as raw headers (boto3 `ResponseMetadata.HTTPHeaders`) |
| `PutObject`, `CreateMultipartUpload`, `CopyObject` | The same request headers set them. `CopyObject` makes a new object (new ID) and copies mode and Windows attributes; owner and group are the request's headers, else the destination's defaults, else (through Warden) the caller's uid and gid |
| `PutObject` of a key ending in `/` with an empty body | Creates the folder, as S3 consoles and `aws s3api put-object --key dir/` do. With a body it is `400 InvalidObjectName` (F15) |
| Any write of a key that is not a path | `400 InvalidObjectName`, message as in [Errors](#errors) |
| `ListObjectsV2`, `ListObjectVersions` | Unchanged; no attributes |

**Proposed:** `S3.MapClientFileMetadata` (default `false`). When `true`, `x-amz-meta-mode`, `x-amz-meta-uid`,
`x-amz-meta-gid`, and `x-amz-meta-mtime` (the names s3fs and rclone write) also set the file attributes, and are still
kept as user metadata. Off by default because those are the user's names.

### WebSockets and MCP

`ObjectReadMetadata` and every listing return `FileAttributes` in `Result`; `ObjectUpdateMetadata` and `ObjectWrite`
accept it in `Body`. `pepperx_object_read_metadata` returns it, and `pepperx_object_update_metadata` gains an optional
`fileAttributes` argument with the same writable fields (camelCase, as every MCP argument).

RESP is unchanged: string commands work on any file (F12), and attributes are not visible over RESP.

## Node filesystem API

Base: `/v1.0/containers/{container}/fs`. Examples use `PX=http://127.0.0.1:8000`.

| Route | Purpose |
|---|---|
| `GET /fs/resolve?path=` | Resolve a path to its entry and object |
| `GET /fs/objects/{id}` | Attributes |
| `PATCH /fs/objects/{id}` | Set attributes, truncate, extend |
| `GET /fs/objects/{id}/entries`, `POST .../entries/enumerate` | List a folder |
| `POST /fs/objects/{id}/entries` | Create a file, folder, or link |
| `DELETE /fs/objects/{id}/entries?name=` | Remove a name |
| `POST /fs/delete`, `GET` and `DELETE /fs/delete/{jobId}` | Delete files and folders with everything in them; how far it is; stop (FP28) |
| `POST /fs/zip` | Files and folders as one zip archive (FP28) |
| `POST /fs/rename` | Rename or move, with replace |
| `POST /fs/link` | Add a hard link |
| `GET /fs/objects/{id}/data` | Read bytes |
| `PUT /fs/objects/{id}/data?offset=&stable=` | Write bytes at an offset |
| `POST /fs/objects/{id}/commit` | Commit buffered writes |
| `/fs/state/...` | [Protocol state](#protocol-state-routes-warden-only), Warden only |

### The `FileObject`

```json
{
  "ObjectId": 4182,
  "ContainerName": "shop",
  "Kind": "File",
  "SizeBytes": 18634,
  "ContentType": "text/csv",
  "ETag": "\"c-43\"",
  "VersionId": "null",
  "FileAttributes": { "ObjectId": 4182, "Kind": "File", "Mode": "0644", "Uid": 1000, "Gid": 1000, "LinkCount": 1,
    "AccessedUtc": "2026-12-23T10:14:02.1183327Z", "ModifiedUtc": "2026-12-23T10:14:02.1183327Z",
    "ChangedUtc": "2026-12-23T10:14:02.1183327Z", "BirthUtc": "2026-12-22T08:00:11.0000000Z",
    "ChangeCounter": 43, "DosAttributes": ["Archive"] }
}
```

A folder adds `EntryCount`, counted when it is read. It is not kept in the namespace transaction: a stored count would make every
create and remove in one folder wait for the same row, and a large folder is where many clients create at once. A link adds `SymlinkTarget`.
A structured value adds `ValueType` (`Hash`, `Stream`, ...); its `SizeBytes` is the length of its serialized form. The
ETag is the content hash for single-piece objects and `"c-{ChangeCounter}"` otherwise (plan, Every protocol on one model).

### `GET /fs/resolve?path=`

```bash
curl "$PX/v1.0/containers/shop/fs/resolve?path=reports/2026/q1.csv"
```

```json
{ "Path": "reports/2026/q1.csv", "ParentId": 77, "Name": "q1.csv", "Object": { "ObjectId": 4182, "Kind": "File", "SizeBytes": 18634 } }
```

`followSymlinks=true` follows links in every component, including the last, up to `Files.MaxSymlinkDepth` (**Proposed**,
40); the default follows none, as `lstat` does. `pathBase64=` takes the path bytes. A missing component is
`404 NotFound` with `Context` `{ "ResolvedPath": "reports", "MissingName": "2026" }`; a file in the middle is
`409 NotADirectory` with the same `Context`.

### `GET /fs/objects/{id}` and `PATCH /fs/objects/{id}`

`GET` answers with the `FileObject`; an ID that no longer exists is `404 StaleObject`.

`PATCH` takes any of `Mode`, `Uid`, `Gid`, `SizeBytes` (truncate or extend with a hole), `AccessedUtc`, `ModifiedUtc`,
`ModifiedToServerTime` (bool, NFS `SET_TO_SERVER_TIME`), and `DosAttributes`. `If-Match` with the ETag makes it
conditional (`412 PreconditionFailed`). It answers with the new `FileObject`.

```bash
curl -X PATCH "$PX/v1.0/containers/shop/fs/objects/4182" -H 'Content-Type: application/json' \
  -H 'If-Match: "c-43"' -d '{"SizeBytes":0,"Mode":"0600"}'
```

A truncate is a new version when the container is versioned (it is a content change, F16). Setting `SizeBytes` on a
folder is `409 IsADirectory`; on a structured value, `409 NotAFile`.

### `GET /fs/objects/{id}/entries` and `POST .../entries/enumerate`

```bash
curl "$PX/v1.0/containers/shop/fs/objects/77/entries?maxResults=2&includeAttributes=true"
```

```json
{
  "Success": true,
  "MaxResults": 2,
  "TotalRecords": 5,
  "RecordsRemaining": 3,
  "ContinuationToken": "bjpxMS1zdW1tYXJ5LnBkZg",
  "EndOfResults": false,
  "Objects": [
    { "Name": "drafts", "ObjectId": 90, "Kind": "Directory", "Attributes": { "Mode": "0755", "Uid": 1000, "Gid": 1000, "EntryCount": 12, "ModifiedUtc": "2026-12-23T08:01:00.0000000Z" } },
    { "Name": "q1-summary.pdf", "ObjectId": 4180, "Kind": "File", "Attributes": { "SizeBytes": 2516582, "Mode": "0644", "Uid": 1000, "Gid": 1000, "ModifiedUtc": "2026-12-23T10:11:40.0000000Z" } }
  ]
}
```

Entries come in unsigned byte order of `Name`, which is the only ordering (`Ordering` other than `KeyAscending` is
`400`). `ContinuationToken` is opaque and names the last entry returned, so a page is stable under concurrent creates
and deletes; `Skip` is accepted for parity and documented as unstable. `Prefix` filters names. `TotalRecords` is the
folder's `EntryCount`, or with `Prefix` the number of matching names. `MaxResults` is clamped to 1 to 1000.
`includeAttributes` (`IncludeAttributes` in the body) adds `Attributes`, a `FileAttributes` block plus `SizeBytes`,
`EntryCount`, `SymlinkTarget`, and `ValueType` where they apply. Listing a file is `409 NotADirectory`.

### `POST /fs/objects/{id}/entries`

```bash
curl -X POST "$PX/v1.0/containers/shop/fs/objects/root/entries" -H 'Content-Type: application/json' \
  -d '{"Path":"reports/2026/drafts","Kind":"Directory","CreateParents":true,"Mode":"0750"}'
```

| Field | Notes |
|---|---|
| `Name` or `NameBase64` | One component |
| `Path` or `PathBase64` | **Proposed**: several components below `{id}`, in place of `Name`; needs `CreateParents: true` when a parent is missing |
| `CreateParents` | **Proposed**: create missing folders with the container's `DirectoryMode` (`mkdir -p`) |
| `Kind` | `File` (empty, inline), `Directory`, or `Symlink` |
| `SymlinkTarget` | Required for `Symlink`; any text, stored as given, not resolved |
| `Mode`, `Uid`, `Gid` | Default from `FileDefaults`. Through Warden, `Uid` and `Gid` are the caller's, whatever is sent |
| `Exclusive` | Default `true`: an existing name is `409 AlreadyExists`. `false` answers `200` with the existing entry when it has the same `Kind` (NFS `CREATE` UNCHECKED, SMB `FILE_OPEN_IF`) |

`201` with the new `FileEntry` and its `Attributes`. `409 AlreadyExists` carries `Context.ObjectId` of the existing
entry. In a case-insensitive container, a name that differs only in case from an existing one is `409 NameCaseConflict`.

### `DELETE /fs/objects/{id}/entries?name=`

```bash
curl -X DELETE "$PX/v1.0/containers/shop/fs/objects/77/entries?name=q1.csv"
```

`204`. `expectKind=File` or `expectKind=Directory` makes it refuse the other kind (`409 IsADirectory` or
`NotADirectory`), which NFSv3 `REMOVE` and `RMDIR` need. A folder must be empty (`409 NotEmpty`, `Context.EntryCount`). In a
versioned container the name keeps a delete-marker entry and the answer carries `x-pepperx-version-id`. An object that
loses its last name while a file client holds it open keeps its content until the open ends (plan, Namespace
operations).

### `POST /fs/rename`

```bash
curl -X POST "$PX/v1.0/containers/shop/fs/rename" -H 'Content-Type: application/json' \
  -d '{"SourceParentId":1,"SourceName":"reports","TargetParentId":1,"TargetName":"archive","Replace":false}'
```

```json
{ "ObjectId": 77, "ParentId": 1, "Name": "archive", "ReplacedObjectId": null }
```

**Proposed** path form: `{ "SourcePath": "reports", "TargetPath": "archive/2026-reports" }`. `Replace: true` replaces a
file with a file, or an empty folder with a folder (`409 NotEmpty` otherwise, `IsADirectory` or `NotADirectory` for a
kind mismatch). Moving a folder below itself is `409 RenameCycle`. Renaming across containers is `400 BadRequest`
("Rename stays inside one container; copy with S3 CopyObject or server-side copy instead."). A name held open by an SMB
client that denies delete is `409 ShareModeConflict`. In a case-insensitive container, renaming `report.txt` to
`Report.txt` is allowed and changes the spelling.

### `POST /fs/link`

```json
{ "ObjectId": 4182, "TargetParentId": 9, "TargetName": "q1-copy.csv" }
```

`201` with the new `FileEntry`; `LinkCount` is now 2. Folders cannot be linked (`409 IsADirectory`). More than
`Files.MaxLinkCount` (**Proposed**, 65000) is `409 TooManyLinks`.

### `GET /fs/objects/{id}/data`

Two forms. The query form never fails at the end of a file, which is what file clients want:

```bash
curl -s -D - "$PX/v1.0/containers/shop/fs/objects/4182/data?offset=16384&count=8192" -o part.bin
```

`200` with up to `count` bytes; `x-pepperx-eof: true` when the read reached the end; `ETag` and
`x-pepperx-change-counter`. Holes read as zeros. The `Range` header form (`Range: bytes=16384-24575`) answers `206` as
REST object reads do, and `416` past the end. On the controller that buffered them, reads include writes not yet
committed (NFS read-your-writes); every other controller and every object protocol sees them at commit (F16). A folder is
`409 IsADirectory`. A structured value reads its serialized form.

### `PUT /fs/objects/{id}/data?offset=&stable=`

```bash
curl -X PUT "$PX/v1.0/containers/shop/fs/objects/4182/data?offset=8192&stable=true" \
  -H 'Content-Type: application/octet-stream' --data-binary @chunk.bin
```

```json
{ "ObjectId": 4182, "Offset": 8192, "BytesWritten": 4096, "SizeBytes": 12288, "Committed": true, "WriteVerifier": "6f1c0a9e5b2d4c37", "ChangeCounter": 44, "VersionId": "null" }
```

| Parameter | Notes |
|---|---|
| `offset` | Required. Past the end leaves a hole |
| `stable` | **Default `true` (Proposed)**: the write is committed before the answer (`FILE_SYNC`). `false` buffers it in this controller's write-back buffer (`UNSTABLE`) and answers `Committed: false`; commit with the route below **on the same controller** |
| `If-Match` | Optional ETag condition |

The body is at most `Files.MaxRangeWriteBytes` (**Proposed**, 64 MiB; `413 TooLarge` above). A write to a structured value
is `409 NotAFile`; to a folder, `409 IsADirectory`. A full write-back buffer is `503 WriteBufferFull` with `Retry-After`.

`stable` defaults to `true` because the write-back buffer is per controller: behind a balancer that spreads requests, a
`stable=false` write and its commit can reach different controllers, and the commit would not flush the write. Warden
keeps each NFS and SMB connection on one controller, so it uses `stable=false`.

### `POST /fs/objects/{id}/commit`

```json
{ "ObjectId": 4182, "Committed": true, "WriteVerifier": "6f1c0a9e5b2d4c37", "ChangeCounter": 45, "VersionId": "3HL4kqtJlcpXroDTDmJ+rmSpXd3dIbrHY" }
```

Flushes this controller's buffered writes for the object as one commit (one new version in a versioned container,
F16). Nothing buffered: `Committed: true` with the current values. A `WriteVerifier` that differs from the one a client
saw on its writes means the controller restarted and those writes are lost; resend them (NFS's own rule).

## Protocol state routes (Warden only)

Warden hosts OpenNFS and OpenCIFS, so its opens, locks, and caching grants must be in the same cluster-wide state as a
node's (F11). The plan's `GET/POST/DELETE /fs/locks` covers locks only. **Proposed**: one family under
`/v1.0/containers/{container}/fs/state`, documented in REST_API.md as internal, refused to tenants by Warden's scope map,
and kept out of the SDKs.

| Route | Body or answer |
|---|---|
| `POST .../state/clients` | `{ ClientId, Owner, Protocol, LeaseSeconds }` registers a client record; answers with `ExpiresUtc` |
| `POST .../state/clients/{clientId}/renew` | Renews every lease of the client |
| `POST .../state/locks` | `{ ObjectId, ClientId, Owner, Offset, Length, Type: "Read"/"Write" }`; `201`, or `409 LockConflict` with `Context.Holder` `{ ClientId, Owner, Offset, Length, NodeId }` |
| `DELETE .../state/locks/{lockId}` | Release |
| `POST .../state/opens` | `{ ObjectId, ClientId, Access, Deny }`; `409 ShareModeConflict` |
| `POST .../state/grants` | Delegation or lease: `{ ObjectId, ClientId, Kind: "ReadDelegation"/"WriteDelegation"/"Lease", LeaseState }`; `409` when any node holds conflicting state |
| `GET .../state/grants?clientId=` | Outstanding grants |

Recalls reach Warden as WebSocket events (`Subscribe` with `"Events": ["FileGrantRecall"]`, **Proposed**), so a
node-side S3 write recalls a Warden-held delegation before it proceeds (FP13.2). This needs FP5 and FP13 to confirm
before FP9 starts.

## NFS exports, SMB shares, SMB accounts

### NFS exports: `/v1.0/admin/nfs/exports`

`GET` and `POST .../enumerate` list (filters `container`, `prefix` on the name); `POST` creates; `GET`, `PUT`, and
`DELETE .../{id}` read, replace, and delete.

```bash
curl -X POST "$PX/v1.0/admin/nfs/exports" -H 'Content-Type: application/json' \
  -d '{"Name":"shop","ContainerName":"shop","Path":"","ClientNetworks":["10.0.4.0/24"],"ReadOnly":false,"Squash":"Root"}'
```

```json
{
  "Id": "nfx_mz9k2a1b_T4qLw8ZpX2c",
  "Name": "shop",
  "ContainerName": "shop",
  "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey",
  "Path": "",
  "ClientNetworks": ["10.0.4.0/24"],
  "ReadOnly": false,
  "Squash": "Root",
  "AnonymousUid": 65534,
  "AnonymousGid": 65534,
  "RequireTls": false,
  "LastClientAddress": null,
  "LastClientUtc": null,
  "CreatedUtc": "2026-12-23T10:20:00.0000000Z",
  "LastUpdateUtc": "2026-12-23T10:20:00.0000000Z",
  "Warnings": ["NFS is off on this controller (Nfs.Enabled is false). The export is saved; clients can mount it after Nfs.Enabled is set to true and the controller restarts."]
}
```

| Field | Rules |
|---|---|
| `Name` | 1 to 64 of letters, digits, `.`, `_`, `-`, with `/` between parts; unique on the controller (`409 Conflict`). Clients mount `host:/{Name}` |
| `ContainerName` | Must exist (`404 NotFound`) |
| `Path` | A folder in the container, `""` for the root. Missing: `404 NotFound`; a file: `409 NotADirectory`. Exports follow a later rename of that folder, because they hold its object ID |
| `ClientNetworks` | 1 to 64 CIDR ranges, IPv4 or IPv6. Empty or invalid: `400 BadRequest`, `Context.Field`. `0.0.0.0/0` or `::/0` adds a warning to `Warnings` |
| `ReadOnly` | Default `false` |
| `Squash` | `Root` (default), `All`, or `None` |
| `AnonymousUid`, `AnonymousGid` | 0 to 4294967294, default 65534 |
| `RequireTls` | Default `false`. `true` with no `Nfs.Tls` certificate is `409 Conflict` ("Export 'shop' requires TLS, but Nfs.Tls has no certificate. Set Nfs.Tls.PemCertificateFile and Nfs.Tls.PemPrivateKeyFile first.") |

`Warnings` appears on create and update only. `LastClientAddress` and `LastClientUtc` (**Proposed**, read-only) are
the last client that mounted, from analytics, for the Connect page. Deleting a container deletes its exports and shares and logs each
(**Proposed**; refusing would block every container delete on a forgotten export).

### SMB shares: `/v1.0/admin/smb/shares`

Same verbs and filters.

```json
{
  "Id": "shr_mz9k3c4d_Hq2Lm9XvB7e",
  "Name": "shop",
  "ContainerName": "shop",
  "Path": "",
  "ClientNetworks": ["10.0.4.0/24"],
  "ReadOnly": false,
  "Accounts": ["alice", "bob"],
  "GuestAccess": "None",
  "Encryption": "Preferred",
  "LastClientAddress": "10.0.4.17",
  "LastClientUtc": "2026-12-23T10:40:00.0000000Z",
  "CreatedUtc": "2026-12-23T10:21:00.0000000Z",
  "LastUpdateUtc": "2026-12-23T10:21:00.0000000Z"
}
```

| Field | Rules |
|---|---|
| `Name` | 1 to 80 characters, none of `\ / : * ? " < > |` or control characters, not ending in `.` or space, not ending in `$`; unique ignoring case |
| `Accounts` | `null` (default): every account. A list: only those, each must exist (`404 NotFound` names it); an empty list is `400` |
| `GuestAccess` | `None` (default), `ReadOnly`, `ReadWrite`. Saved even when `Smb.AllowGuest` is false, with a warning |
| `Encryption` | `Preferred` (default), `Required` (refuses 2.x dialects for this share), `Off` |

### SMB accounts: `/v1.0/admin/smb/accounts` (Proposed)

`GET`, `POST .../enumerate`, `POST`, `GET`, `PUT`, and `DELETE .../{name}`, and `PUT .../{name}/password`.

```bash
curl -X POST "$PX/v1.0/admin/smb/accounts" -H 'Content-Type: application/json' \
  -d '{"Name":"alice","Uid":1000,"Gid":1000,"Groups":[2000],"Password":"correct horse battery"}'
```

```json
{ "Name": "alice", "Uid": 1000, "Gid": 1000, "Groups": [2000], "HasPassword": true, "PasswordSetUtc": "2026-12-23T10:22:00.0000000Z", "Source": "Api", "CreatedUtc": "2026-12-23T10:22:00.0000000Z" }
```

```bash
curl -X PUT "$PX/v1.0/admin/smb/accounts/alice/password" -H 'Content-Type: application/json' -d '{"Generate":true}'
```

```json
{ "Name": "alice", "Password": "q7Vt-mN4c-Zr8w-Kd2p", "PasswordSetUtc": "2026-12-23T10:23:00.0000000Z" }
```

`Password` is in the answer only when it was generated. Names are 1 to 32 of letters, digits, `.`, `_`, `-`, unique
ignoring case. Passwords are at least `Smb.MinAccountPasswordLength` (**Proposed**, 12) characters. The server keeps the
NT one-way function value, which is password-equivalent for NTLM, in the database beside the other node records, never
the password, and never returns either. Accounts from `Smb.Accounts` list with `Source: "Settings"`; changing or
deleting one is `409 Conflict` ("Account 'backup' is defined in Smb.Accounts. Change it in pepperx.json or the
environment and restart.").

## Key renames

`GET /v1.0/admin/key-renames` and `POST /v1.0/admin/key-renames/enumerate`, filters `container`, `rule`,
`createdAfterUtc`, `createdBeforeUtc`, ordered by container then old key.

```bash
curl "$PX/v1.0/admin/key-renames?container=shop&maxResults=100"
```

```json
{
  "Success": true,
  "TotalRecords": 3,
  "EndOfResults": true,
  "Objects": [
    { "Id": "kre_mz8a0b1c_Pw3Er5Ty7Ui", "ContainerName": "shop", "ContainerId": "ctr_mry4fbo6_4XrvQxXgOey", "ObjectId": 5120, "OldKey": "logs//2026/a.txt", "NewKey": "logs/_/2026/a.txt", "Rule": "EmptySegment", "RenamedUtc": "2026-12-21T04:00:12.0000000Z" },
    { "Id": "kre_mz8a0b1d_Qx4Fr6Uy8Vi", "ContainerName": "shop", "ObjectId": 5121, "OldKey": null, "OldKeyBase64": "Y2ZnAC94", "NewKey": "cfg%00/x", "Rule": "NulByte", "RenamedUtc": "2026-12-21T04:00:12.0000000Z" }
  ]
}
```

`Accept: text/csv` answers every matching row as CSV (`container,old_key,old_key_base64,new_key,rule,renamed_utc`),
streamed, unpaged. Rules beyond the plan's four (**Proposed**): `LeadingSlash` (`/a` becomes `_/a`, the empty-segment
rule applied to the first segment), and `TargetTaken` (the renamed key already existed, so `~` and the first 8 hex digits of
the old key's SHA-256 are added before the extension: `a/_~3f2a9c1b/b`). A key whose only fault is a trailing `/` with no
content becomes a folder and is not recorded.

**Before upgrading.** `pepperx check-keys [--container NAME] [--format text|csv] [--settings FILE]` prints what the
migration would rename and changes nothing. It must run against a 0.6.x database, so it ships either in a 0.6.x patch
release or as a mode of the 0.7.0 binary that reads the old schema (see [Changes to the plan](#changes-to-the-plan)).
Exit code 0 when nothing would be renamed, 3 when something would.

## Settings: controller

`pepperx.json` gains `Nfs`, `Smb`, and `Files`, beside `Resp` and `Snapshots`. Each property is validated and clamped
like the existing ones, is in `GET /v1.0/admin/settings`, and has a flat name for `PUT /v1.0/admin/settings` (the
existing convention: `RespNotifyKeyspaceEvents` for `Resp.NotifyKeyspaceEvents`). Environment overrides follow
`PEPPERX_RESP_PORT` and `PEPPERX_RESP_PROXY_PROTOCOL`.

| Setting | Flat name | Environment | Default | Range | Applies |
|---|---|---|---|---|---|
| `Nfs.Enabled` | `NfsEnabled` | `PEPPERX_NFS_ENABLED` | false | | Restart |
| `Nfs.Hostname` | `NfsHostname` | `PEPPERX_NFS_HOSTNAME` | `*` | as `Rest.Hostname` | Restart |
| `Nfs.Port` | `NfsPort` | `PEPPERX_NFS_PORT` | 2049 | 1 to 65535 | Restart |
| `Nfs.MountPort` | `NfsMountPort` | `PEPPERX_NFS_MOUNT_PORT` | 20048 | 1 to 65535 | Restart |
| `Nfs.LockManagerPort` (**Proposed**) | `NfsLockManagerPort` | `PEPPERX_NFS_LOCK_MANAGER_PORT` | 32803 | 1 to 65535 | Restart |
| `Nfs.PortmapperEnabled`, `Nfs.PortmapperPort` (**Proposed**) | `NfsPortmapperEnabled`, `NfsPortmapperPort` | `PEPPERX_NFS_PORTMAPPER_ENABLED`, `_PORT` | false, 111 | | Restart |
| `Nfs.EnableV3`, `EnableV40`, `EnableV41`, `EnableV42` | `NfsEnableV3`, ... | `PEPPERX_NFS_VERSIONS` (`3,4.0,4.1,4.2`) | all true | at least one | Restart |
| `Nfs.FileHandleSecret` | (none: not settable over the API) | `PEPPERX_NFS_FILE_HANDLE_SECRET` | generated, stored in cluster settings | 32 bytes, base64 | Restart |
| `Nfs.Tls.PemCertificateFile`, `Nfs.Tls.PemPrivateKeyFile` | `NfsTlsPemCertificateFile`, `NfsTlsPemPrivateKeyFile` | `PEPPERX_NFS_TLS_CERTIFICATE_FILE`, `PEPPERX_NFS_TLS_PRIVATE_KEY_FILE` | null | readable files | Restart |
| `Nfs.Tls.Required` | `NfsTlsRequired` | `PEPPERX_NFS_TLS_REQUIRED` | false | needs a certificate | Restart |
| `Nfs.GracePeriodSeconds` | `NfsGracePeriodSeconds` | | 90 | 15 to 600 | Live |
| `Nfs.ProxyProtocol` | `NfsProxyProtocolEnabled`, `NfsTrustedProxies`, `NfsProxyProtocolHeaderTimeoutMs` | `PEPPERX_NFS_PROXY_PROTOCOL`, `PEPPERX_NFS_TRUSTED_PROXIES` | `ProxyProtocolSettings`, off | as `Resp.ProxyProtocol` | Restart |
| `Smb.Enabled` | `SmbEnabled` | `PEPPERX_SMB_ENABLED` | false | | Restart |
| `Smb.Hostname` | | `PEPPERX_SMB_HOSTNAME` | `*` | | Restart |
| `Smb.Port` | `SmbPort` | `PEPPERX_SMB_PORT` | 445 | 1 to 65535 | Restart |
| `Smb.MinDialect`, `Smb.MaxDialect` | `SmbMinDialect`, `SmbMaxDialect` | `PEPPERX_SMB_MIN_DIALECT`, `_MAX_DIALECT` | `2.0.2`, `3.1.1` | `2.0.2`, `2.1`, `3.0`, `3.0.2`, `3.1.1`; min at most max | Restart |
| `Smb.ServerName` (**Proposed**) | `SmbServerName` | `PEPPERX_SMB_SERVER_NAME` | host name, upper case, 15 characters | NetBIOS rules | Restart |
| `Smb.AllowGuest`, `GuestUid`, `GuestGid` | `SmbAllowGuest`, `SmbGuestUid`, `SmbGuestGid` | `PEPPERX_SMB_ALLOW_GUEST` | false, 65534, 65534 | uid and gid 0 to 4294967294 | Live |
| `Smb.Accounts` | (none) | `PEPPERX_SMB_ACCOUNTS` (`alice:1000:1000,bob:1001:1001`) and `PEPPERX_SMB_ACCOUNT_PASSWORD_<NAME>` | `[]` | | Live (read on change of the file; the environment at start) |
| `Smb.MinAccountPasswordLength` (**Proposed**) | `SmbMinAccountPasswordLength` | | 12 | 8 to 128 | Live |
| `Smb.ProxyProtocol` | `SmbProxyProtocolEnabled`, `SmbTrustedProxies` | `PEPPERX_SMB_PROXY_PROTOCOL`, `PEPPERX_SMB_TRUSTED_PROXIES` | off | | Restart |
| `Files.DefaultChunkBytes` | `FilesDefaultChunkBytes` | `PEPPERX_FILES_DEFAULT_CHUNK_BYTES` | 4194304 | 1 MiB to 64 MiB, power of two (rounded down, with a warning) | Live (new containers) |
| `Files.InlineMaxBytes` | `FilesInlineMaxBytes` | | 4096 | 0 to 65536 | Live (new writes) |
| `Files.CompactionMaxBytesPerSecond` | `FilesCompactionMaxBytesPerSecond` | | 67108864 | 0 (off) to 4 GiB | Live |
| `Files.ManifestCheckpointEvery` | `FilesManifestCheckpointEvery` | | 64 | 1 to 4096 | Live |
| `Files.DefaultFileMode`, `Files.DefaultDirectoryMode` | `FilesDefaultFileMode`, `FilesDefaultDirectoryMode` | | `"0644"`, `"0755"` | octal strings | Live (new objects) |
| `Files.DefaultUid`, `Files.DefaultGid` | `FilesDefaultUid`, `FilesDefaultGid` | | 0, 0 | 0 to 4294967294 | Live (new objects) |
| `Files.WriteBackMaxBytes` | `FilesWriteBackMaxBytes` | `PEPPERX_FILES_WRITE_BACK_MAX_BYTES` | 268435456 | 16 MiB to 16 GiB | Live |
| `Files.WriteBackMaxAgeMs` | `FilesWriteBackMaxAgeMs` | | 5000 | 100 to 60000 | Live |
| `Files.MaxRangeWriteBytes` (**Proposed**) | `FilesMaxRangeWriteBytes` | | 67108864 | 1 MiB to 1 GiB | Live |
| `Files.LockLeaseSeconds` | `FilesLockLeaseSeconds` | | 90 | 15 to 600 | Live |
| `Files.RecallTimeoutSeconds` | `FilesRecallTimeoutSeconds` | | 15 | 1 to 90 | Live |
| `Files.EnableDelegations`, `Files.EnableLeases` | `FilesEnableDelegations`, `FilesEnableLeases` | | true, true | | Live |
| `Files.EnforceModeBits` | `FilesEnforceModeBits` | `PEPPERX_FILES_ENFORCE_MODE_BITS` | true | | Live |
| `Files.EntryCacheMaxEntries` (**Proposed**) | `FilesEntryCacheMaxEntries` | | 1000000 | 0 (off) to 100,000,000 | Restart |
| `Files.MaxSymlinkDepth` (**Proposed**) | `FilesMaxSymlinkDepth` | | 40 | 1 to 255 | Live |
| `Files.MaxLinkCount` (**Proposed**) | `FilesMaxLinkCount` | | 65000 | 2 to 4294967294 | Live |
| `S3.MapClientFileMetadata` (**Proposed**) | `S3MapClientFileMetadata` | `PEPPERX_S3_MAP_CLIENT_FILE_METADATA` | false | | Live |

`GET /v1.0/admin/settings` lists the new listeners in `Protocols`, which the Connect page reads:

```json
[
  { "Name": "NFS", "Scheme": "nfs", "Hostname": "*", "Port": 2049, "Enabled": true },
  { "Name": "MOUNT", "Scheme": "nfs", "Hostname": "*", "Port": 20048, "Enabled": true },
  { "Name": "SMB", "Scheme": "smb", "Hostname": "*", "Port": 445, "Enabled": true }
]
```

Startup refusals (the controller exits with code 1, nothing changed):

| Condition | Message |
|---|---|
| A new port equals another listener's | `Nfs.Port 6379 is already used by Resp.Port. Choose another port for one of them.` |
| `Nfs.Tls.Required` without a certificate | `Nfs.Tls.Required is true, but Nfs.Tls.PemCertificateFile is not set. Set the certificate and key files, or set Nfs.Tls.Required to false.` |
| Certificate file unreadable | `Cannot read Nfs.Tls.PemCertificateFile '/certs/nfs.pem': {reason}.` |
| `PEPPERX_NFS_FILE_HANDLE_SECRET` not 32 bytes | `PEPPERX_NFS_FILE_HANDLE_SECRET must be 32 bytes in base64 (44 characters); it is {n} bytes. Generate one with: openssl rand -base64 32` |
| All NFS versions off | `Nfs.Enabled is true, but every NFS version is off. Enable at least one of Nfs.EnableV3, EnableV40, EnableV41, EnableV42.` |
| Port below 1024 without the right to bind | `Cannot listen on port 445: permission denied. Run with CAP_NET_BIND_SERVICE (compose files add it), or choose a port above 1023.` |
| `Smb.MinDialect` above `MaxDialect` | `Smb.MinDialect 3.1.1 is above Smb.MaxDialect 3.0. Set the lowest version at or below the highest.` |
| A `Smb.Accounts` entry with no password in the environment | `Smb.Accounts lists 'backup', but PEPPERX_SMB_ACCOUNT_PASSWORD_BACKUP is not set. Set it, or remove the account.` |

## Warden management API

All under `/v1.0/tenants/{tenantGuid}`, camelCase. Who may call each is in [Warden scope](#warden-scope).

### `GET` and `PUT .../file-protocols`

```json
{
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "nfs": { "enabled": true, "mutualTls": "Required", "kerberos": "Krb5i" },
  "smb": { "enabled": true, "ntlmAccessKey": true, "ntlmSmbPassword": false, "kerberos": false, "encryption": "Preferred" },
  "offered": { "nfs": ["MutualTls", "Krb5", "Krb5i", "Krb5p"], "smb": ["NtlmAccessKey", "NtlmSmbPassword"] },
  "lastChangedUtc": "2026-12-23T09:00:00.000Z",
  "lastChangedBy": "admin@acme.example"
}
```

`PUT` takes `nfs` and `smb`; `tenantId`, `offered`, and `lastChanged*` are ignored. A new tenant answers with both
protocols disabled and every method off. `nfs.kerberos` is the minimum flavor accepted (`Krb5i` accepts krb5i and
krb5p). Refusals: `400 FileProtocolMethodNotOffered` (`details: { protocol, method }`) for a method outside `offered`;
`400 NoFileProtocolMethod` for a protocol enabled with every method off. Audit: `FileProtocolsChanged` with before and
after. When a system administrator removes a method from `files.allowedNfsMethods`, tenants that used it lose it at once
and their next `GET` shows it off.

### `GET .../file-protocols/connect`

Readable by every principal of the tenant, for the Connect page. Built with FP29.4, without what no page uses yet: the
certificate authority, the realms, the mount port, the NFS versions, and `you`.

```json
{
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "nfs": { "enabled": true, "listening": true, "tls": "required", "kerberos": "allowed", "kerberosFlavors": ["krb5i", "krb5p"], "hostnames": ["warden.example"], "port": 2049 },
  "smb": { "enabled": true, "listening": true, "accessKey": true, "password": false, "kerberos": false, "encryption": "preferred", "hostnames": ["warden.example"], "port": 445, "minDialect": "2.0.2" }
}
```

The methods are those in force: the tenant's choices within what the system allows. Empty `hostnames` mean Warden's own.

### Kerberos realms: `.../kerberos-realms`

A collection like users: `GET` list, `POST .../enumerate`, `PUT` create, `GET`, `PUT`, `DELETE .../{realmGuid}`.

```json
{
  "id": "krb_mz9l0a1b_Rk2Mn4Pq6St",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "realm": "CORP.EXAMPLE",
  "kdcs": ["kdc1.corp.example:88", "kdc2.corp.example"],
  "mapping": "EmailLocalPart",
  "emailDomain": "corp.example",
  "keytab": {
    "uploadedUtc": "2026-12-18T11:00:00.000Z",
    "principals": [
      { "principal": "nfs/warden.example@CORP.EXAMPLE", "kvno": 3, "encryptionTypes": ["aes256-cts-hmac-sha1-96", "aes128-cts-hmac-sha1-96"] },
      { "principal": "cifs/warden.example@CORP.EXAMPLE", "kvno": 3, "encryptionTypes": ["aes256-cts-hmac-sha1-96"] }
    ],
    "missingServicePrincipals": ["nfs/warden-2.example@CORP.EXAMPLE"]
  },
  "createdUtc": "2026-12-18T10:58:00.000Z",
  "lastUpdateUtc": "2026-12-18T11:00:00.000Z"
}
```

`realm` is upper case letters, digits, `.` and `-`, and belongs to one tenant across Warden (`409 KerberosRealmTaken`).
`mapping`: `EmailLocalPart` (the principal's first part plus `@` plus `emailDomain` is the user's e-mail), `Exact` (the
principal, lower-cased, is the e-mail), or `ExplicitOnly`. Explicit maps always win.

**`PUT .../kerberos-realms/{realmGuid}/keytab`** takes the keytab as the raw body (`application/octet-stream`, at most
`files.maxKeytabBytes`) and answers with the realm. It is stored encrypted with `auth.secretEncryptionKey`, like
credential secrets, and never returned. Refusals: `400 KeytabInvalid`, `413 TooLarge`, `400 KeytabNoUsableKeys`
("The keytab has no nfs/ or cifs/ key for CORP.EXAMPLE."). Keys for other realms in the file are ignored and not stored.
`DELETE .../keytab` removes it. Audit: `KeytabUploaded`.

```bash
curl -X PUT "$WARDEN/v1.0/tenants/$T/kerberos-realms/$R/keytab" -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/octet-stream' --data-binary @warden.keytab
```

**`.../kerberos-realms/{realmGuid}/principal-maps`** is a collection of `{ id, principal, userId }`; a principal outside
the realm is `400`, a user of another tenant `404`. Audit: `PrincipalMapChanged`.

**`POST .../kerberos-realms/{realmGuid}/test`** with `{ "principal": "alice@CORP.EXAMPLE" }`:

```json
{ "principal": "alice@CORP.EXAMPLE", "matched": true, "how": "Rule", "userId": "usr_mxgodfiq_0RBmoxlnfur", "email": "alice@corp.example", "uid": 20017, "gid": 20000 }
```

### Client certificates

`.../credentials/{credentialGuid}/certificates`: `GET` list, `PUT` create, `GET`, `PUT` (name and `active` only),
`DELETE .../{certificateGuid}`. `GET .../client-certificates` and `POST .../client-certificates/enumerate` list the
whole tenant, filters `credentialId`, `active`, `expiresBeforeUtc`.

```bash
curl -X PUT "$WARDEN/v1.0/tenants/$T/credentials/$C/certificates" -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' --data @- <<EOF
{"name":"ci-runner-3","certificatePem":$(jq -Rs . < client.crt)}
EOF
```

```json
{
  "id": "ccr_mz9m1c2d_Lp3Nq5Rs7Tu",
  "tenantId": "ten_mxgodfhy_CXurpQqrgZ9",
  "credentialId": "crd_mxgodfnk_NFhLuIpqjM5",
  "name": "ci-runner-3",
  "subject": "CN=ci-runner-3",
  "issuer": "CN=ci-runner-3",
  "thumbprintSha256": "9F3A6C21D0E84B7798A1C35F2E6B90D4417C3A8E5B21F06D9C7E4A1B3D5F80C1",
  "notBeforeUtc": "2026-12-23T00:00:00.000Z",
  "notAfterUtc": "2027-12-23T00:00:00.000Z",
  "active": true,
  "lastUsedUtc": null,
  "createdUtc": "2026-12-23T10:30:00.000Z"
}
```

A certificate is matched by its SHA-256 thumbprint (pinning; the issuer is not checked). Refusals:
`400 CertificateContainsPrivateKey` (the body held `PRIVATE KEY`; the message says it was not stored),
`400 InvalidCertificate`, `400 CertificateExpired`, `409 CertificateAlreadyRegistered` (`details.credentialId`, only when
the caller may read that credential), `409 CertificateLimitReached` (`files.maxCertificatesPerCredential`). Revoking
(`active: false`) or deleting closes NFS connections that use it. Audit: `ClientCertificateRegistered`,
`ClientCertificateRevoked`.

### SMB passwords

`PUT .../users/{userGuid}/smb-password` with `{ "password": "..." }` or `{ "generate": true }`:

```json
{ "userId": "usr_mxgodfiq_0RBmoxlnfur", "smbUserName": "ten_mxgodfhy_CXurpQqrgZ9\\alice@acme.example", "password": "Hc7q-Wm2v-Xr9k-Lt4n", "setUtc": "2026-12-23T10:35:00.000Z" }
```

`password` is in the answer only when generated. `DELETE .../users/{userGuid}/smb-password` clears it (`204`).
Refusals: `400 SmbPasswordTooShort` (`details.minimumLength`), `409 FileProtocolMethodNotOffered` when the tenant does not
allow SMB passwords. Stored as the NT one-way function value encrypted with `auth.secretEncryptionKey`; the sign-in
password stays PBKDF2. Audit: `SmbPasswordSet`, `SmbPasswordCleared`.

**SMB user names (Proposed).** NTLM authenticates before the client names a share, so the user name must say which
tenant. For an access key the user name is the access key (unique across Warden) and the domain is ignored. For an SMB
password it is the e-mail with the tenant ID as the domain: `ten_mxgodfhy_CXurpQqrgZ9\alice@acme.example`. Users and the
connect answer carry it as `smbUserName`.

### Users and credentials

`User` gains `uid`, `gid`, `hasSmbPassword`, `smbPasswordSetUtc`, `smbUserName`. `Credential` gains `uid`, `gid`,
`certificateCount`. `uid` and `gid` are allocated per tenant from `files.firstUid` and `files.firstGid` at creation
(and for existing rows by the migration, FP9.3); a tenant administrator may change them in `PUT .../users/{id}`, unique
within the tenant (`409 UidTaken`).

### Container file access

`PUT .../containers/{containerId}/file-access`; the registry entry (`GET .../containers/{containerId}`) carries it as `fileAccess`. Beside the existing `.../resp-index`:

```json
{ "nfs": true, "smb": true, "readOnly": false }
```

Fields left out keep their values. Defaults are all true except `readOnly`. Audit: `ContainerFileAccessUpdated`.

### Warden scope

| Route | Allowed |
|---|---|
| `GET .../file-protocols` | Any principal of the tenant |
| `PUT .../file-protocols`, realms, keytabs, principal maps, test | `Tenant:Update` (tenant administrator), system administrators |
| `GET .../file-protocols/connect` | Any principal of the tenant |
| Certificates of a credential | `Credential:Update`, or the credential itself, or the user that owns it |
| `GET .../client-certificates` | `Credential:Read` |
| `PUT`, `DELETE .../users/{u}/smb-password` | `User:Update`, or the user itself |
| `.../containers/{id}/file-access` | `Container:Update` to change; `Container:Read` to read the entry |

`ProtocolEnum` gains `Nfs` and `Smb`. `AuditEventTypeEnum` gains, at its end: `FileProtocolsChanged`,
`KerberosRealmCreated`, `KerberosRealmUpdated`, `KerberosRealmDeleted`, `KeytabUploaded`, `PrincipalMapChanged`,
`ClientCertificateRegistered`, `ClientCertificateRevoked`, `SmbPasswordSet`, `SmbPasswordCleared`,
`ContainerFileAccessUpdated`. A data-plane denial is `AuthorizationDenied` with `protocol` Nfs or Smb, `requestType` the
operation (`NFS WRITE`, `SMB SET_INFO`), and the path in the resource field.

## Warden data plane

- **NFS and SMB listeners** terminate in Warden (plan, Warden frontends). An NFS or SMB operation maps to the same
  `OperationScope` as its REST counterpart below, so a role means the same thing on every protocol.
- **The node filesystem API through Warden's REST port.** The SDKs' file methods work against Warden with a session
  or a signed request, as object methods do. `OperationScopeMap` rows, so `WardenCoverageSuite` passes:

| Route | Scope |
|---|---|
| `GET .../fs/resolve`, `GET .../fs/objects/{id}`, `GET`/`POST .../entries[/enumerate]`, `GET .../data` | `Read` on `Object` |
| `POST .../entries` | `Create` on `Object` |
| `PATCH .../fs/objects/{id}`, `PUT .../data`, `POST .../commit`, `POST .../fs/rename` | `Update` on `Object` (rename with `Replace` also needs `Delete`) |
| `POST .../fs/link` | `Create` on `Object` |
| `POST .../fs/zip` | `Read` on `Object` |
| `DELETE .../entries`, `POST .../fs/delete`, `GET` and `DELETE .../fs/delete/{jobId}` | `Delete` on `Object` |
| `.../fs/state/...` | Denied to every tenant principal (internal) |
| `/v1.0/admin/nfs/...`, `/v1.0/admin/smb/...` | System administrators only, as other node admin routes |
| `/v1.0/admin/key-renames` | System administrators; a tenant's `?container=` for its own containers with `Container:Read`, names rewritten |

- **Ownership.** Through Warden, `Uid` and `Gid` on create are the caller's; a `PATCH` that changes `Uid` or `Gid` needs
  `Admin` on `Object` (**Proposed**), since `chown` to another principal's ID is giving files away.
- **`FileHandleSecret`.** Warden builds NFS filehandles, so every Warden replica shares
  `dataPlane.nfsProtocol.fileHandleSecret`. The node's `Nfs.FileHandleSecret` is separate and unused behind Warden.

## Settings: Warden

`warden.json` (camelCase). Listeners reuse `ListenerSettings`, as `dataPlane.resp` does.

| Setting | Environment | Default | Notes |
|---|---|---|---|
| `dataPlane.nfs` (`enabled`, `hostname`, `port`, `acceptProxyProtocol`, `trustedProxies`) | `PEPPERX_WARDEN_NFS_ENABLED`, `PEPPERX_WARDEN_NFS_PORT` | false, 2049 | `ssl` must stay false: NFS upgrades to TLS inside RPC. `true` is a startup refusal that says so |
| `dataPlane.nfsProtocol.mountPort` | `PEPPERX_WARDEN_NFS_MOUNT_PORT` | 20048 | |
| `dataPlane.nfsProtocol.enableV3`, `enableV40`, `enableV41`, `enableV42` | `PEPPERX_WARDEN_NFS_VERSIONS` | true | |
| `dataPlane.nfsProtocol.pemCertificateFile`, `pemPrivateKeyFile` | `PEPPERX_WARDEN_NFS_TLS_CERTIFICATE_FILE`, `_PRIVATE_KEY_FILE` | null | Required when `dataPlane.nfs.enabled` (F4: never AUTH_SYS alone, so TLS or Kerberos; a certificate is needed for mutual TLS) |
| `dataPlane.nfsProtocol.fileHandleSecret` | `PEPPERX_WARDEN_NFS_FILE_HANDLE_SECRET` | none | Required when NFS is on; shared by every replica; redacted in `GET /v1.0/settings` |
| `dataPlane.nfsProtocol.gracePeriodSeconds` | | 90 | 15 to 600 |
| `dataPlane.smb` (`ListenerSettings`) | `PEPPERX_WARDEN_SMB_ENABLED`, `PEPPERX_WARDEN_SMB_PORT` | false, 445 | |
| `dataPlane.smbProtocol.minDialect`, `maxDialect` | `PEPPERX_WARDEN_SMB_MIN_DIALECT` | `2.0.2`, `3.1.1` | The system floor; F5 |
| `dataPlane.smbProtocol.serverName` | | from the first service host name | NetBIOS name |
| `files.allowedNfsMethods` | `PEPPERX_WARDEN_FILES_ALLOWED_NFS_METHODS` | `["MutualTls","Krb5","Krb5i","Krb5p"]` | What tenants may choose |
| `files.allowedSmbMethods` | `PEPPERX_WARDEN_FILES_ALLOWED_SMB_METHODS` | `["NtlmAccessKey","NtlmSmbPassword","Kerberos"]` | Without `Kerberos` the listener does not offer it to any client |
| `files.enforceModeBits` | | false | F10 |
| `files.serviceHostNames` | `PEPPERX_WARDEN_FILES_SERVICE_HOST_NAMES` | `[]` | Host names clients use; Kerberos keytabs are checked against them; the first is shown on Connect. Empty with NFS or SMB on is a startup warning |
| `files.firstUid`, `files.firstGid` | | 20000, 20000 | Start of per-tenant allocation; 1000 to 4294967294 |
| `files.minSmbPasswordLength` | | 12 | 8 to 128 |
| `files.maxCertificatesPerCredential` | | 10 | 1 to 100 |
| `files.maxKeytabBytes` | | 65536 | 1 KiB to 1 MiB |

## Errors

### Node: new `ApiErrorEnum` values

Appended at the end of `ApiErrorEnum`, after `ClusterUpgradeRequired`, in this order. Each SDK's error map gains them.
`{x}` is a value. Messages say what to do.

| `Error` | HTTP | Message |
|---|---|---|
| `InvalidKey` | 400 | `Key '{key}' cannot be a file path: {reason}.` with `{reason}` one of: `it has an empty part between two slashes; write 'a/b' or name the part`; `it starts with '/'; keys are relative, write 'a/b'`; `a part is '.' or '..'`; `it contains a NUL byte`; `part '{part}' is {n} bytes, over the 255-byte limit`; `'{path}' is a folder, so it cannot also be a file` (or the reverse); `a key ending in '/' is a folder and cannot hold content`. `Context`: `{ Key, Reason, Part }` |
| `AlreadyExists` | 409 | `'{name}' already exists in '{folder}' (object {id}). {advice}`, where the advice names what the request can do: `Choose another name, or pass Exclusive: false to use the one that is there.`, `Choose another name, or pass Replace: true to rename over it.`, or `Choose another name, or remove that one first.` |
| `NotADirectory` | 409 | `'{path}' is a file, so nothing can be inside it.` |
| `IsADirectory` | 409 | `'{path}' is a folder, not a file. List what is in it, or name a file.` |
| `NotAFile` | 409 | `'{path}' is a structured value, which cannot be read or written as a file. Use RESP or the value routes.` (or `is a link; resolve it with followSymlinks=true first`) |
| `NotEmpty` (existing) | 409 | `Folder '{path}' is not empty ({n} entries). Remove what is in it first, or delete the folder with everything in it (POST .../fs/delete).` |
| `RenameCycle` | 409 | `Cannot move '{source}' into '{target}', which is inside it.` |
| `NameCaseConflict` | 409 | `'{name}' differs only in case from a name that exists in its folder. The container treats them as the same name. Use the spelling that is there, or another name.` |
| `LockConflict` | 409 | `Bytes {offset} to {end} of '{path}' are locked by {protocol} client {client}. Retry after the lock is released.` `Context.Holder` |
| `ShareModeConflict` | 409 | `'{path}' is open by {protocol} client {client}, which does not allow {access}. Retry after it is closed.` |
| `TooManyLinks` | 409 | `'{path}' already has {max} names, the most a file can have (Files.MaxLinkCount). Remove one first.` |
| `StaleObject` | 404 | `Object {id} no longer exists in container '{container}'. Resolve the path again.` |
| `WriteBufferFull` | 503, `Retry-After: 1` | `The write-back buffer of this controller is full (Files.WriteBackMaxBytes). Retry; writes are draining to storage.` |

`NotFound` covers a missing path (`'{path}' was not found in container '{container}'. '{resolved}' exists; it has no
entry '{missing}'.`), export (`NFS export '{id}' was not found. GET /v1.0/admin/nfs/exports lists them.`), share,
account, and container. `BadRequest` covers malformed `Mode` (`Mode must be three or four octal digits in a string,
such as "0644"; got {value}.`), CIDR (`'{value}' in ClientNetworks is not an address range. Write it as 10.0.4.0/24 or
fd00::/64.`), and `ChunkBytes` (`ChunkBytes must be a power of two from 1048576 (1 MiB) to 67108864 (64 MiB); got {n}.`).

### The same errors on other protocols

| Node error | S3 | RESP | WebSockets, MCP |
|---|---|---|---|
| `InvalidKey` | `400 InvalidObjectName`, the same message (`S3ErrorMapper` gains the line) | `ERR invalid key '{key}': {reason}` | Same `Error` and message; MCP returns it as the tool error text |
| `NameCaseConflict` | `409 OperationAborted` with the message (**Proposed**; S3 has no closer code) | `ERR {message}` | Same |
| `ShareModeConflict` | `409 OperationAborted` with the message | `ERR {message}` | Same; also on the object routes, for a read, write, or delete the open does not share |
| `LockConflict` | Not raised: object writes wait for recalls (FP13.2), and byte-range locks are advisory for object protocols (**Proposed**; mandatory SMB locks would make S3 writes fail unpredictably) | Not raised | Raised only by the filesystem operations |
| `WriteBufferFull` | `503 SlowDown` | `ERR` with the message | Same |

NFS and SMB clients see protocol status codes; FP7 and FP8 map each error: `InvalidKey` to `NFS4ERR_INVAL` or
`NFS4ERR_NAMETOOLONG` and `STATUS_OBJECT_NAME_INVALID`; `AlreadyExists` to `NFS4ERR_EXIST` and
`STATUS_OBJECT_NAME_COLLISION`; `NotEmpty` to `NFS4ERR_NOTEMPTY` and `STATUS_DIRECTORY_NOT_EMPTY`; `StaleObject` to
`NFS4ERR_STALE` and `STATUS_FILE_CLOSED`; `LockConflict` to `NFS4ERR_DENIED` and `STATUS_LOCK_NOT_GRANTED`;
`ShareModeConflict` to `NFS4ERR_SHARE_DENIED` and `STATUS_SHARING_VIOLATION`; a Warden denial to `NFS4ERR_ACCESS` and
`STATUS_ACCESS_DENIED`.

### Warden

| `error` | HTTP | Message |
|---|---|---|
| `FileProtocolMethodNotOffered` | 400 or 409 | `This Warden does not offer {method} for {protocol}. A system administrator can allow it in files.allowed{Protocol}Methods.` |
| `NoFileProtocolMethod` | 400 | `{protocol} is enabled with no sign-in method. Allow at least one method, or set {protocol}.enabled to false.` |
| `KerberosRealmTaken` | 409 | `Realm {realm} is already registered. A realm belongs to one tenant.` |
| `KeytabInvalid` | 400 | `The body is not a keytab (version 0x0502 expected). Export it with ktutil or ktpass.` |
| `KeytabNoUsableKeys` | 400 | `The keytab has no nfs/ or cifs/ key for {realm}. Add keys for the host names in files.serviceHostNames.` |
| `CertificateContainsPrivateKey` | 400 | `The certificate text contains a private key, and nothing was stored. Send only the certificate; keep the private key on the client.` |
| `InvalidCertificate` | 400 | `certificatePem is not one PEM X.509 certificate: {reason}.` |
| `CertificateExpired` | 400 | `The certificate expired on {date}. Create a new one.` |
| `CertificateAlreadyRegistered` | 409 | `This certificate is already registered to credential {credentialId}. A certificate belongs to one credential.` |
| `CertificateLimitReached` | 409 | `Credential {credentialId} already has {max} certificates (files.maxCertificatesPerCredential). Revoke one first.` |
| `SmbPasswordTooShort` | 400 | `The SMB password must be at least {min} characters.` |
| `UidTaken` | 409 | `uid {uid} is already used by {principal} in this tenant.` |

## Log lines

New lines, at the severity shown, with the existing structured fields. Paths and client addresses appear in logs (not
in metric labels).

| Severity | Line |
|---|---|
| Info | `NFS listening on {host}:{port} (versions {list}, TLS {off/available/required}); MOUNT on {mountPort}` |
| Info | `SMB listening on {host}:{port} (dialects {min} to {max}, guest {on/off}, {n} accounts)` |
| Warn | `NFS mount of /{export} refused for {client}: not in client networks {list}` |
| Warn | `NFS mount of /{name} refused for {client}: no such export` |
| Warn | `SMB session from {client} refused: {reason}` (`unknown account`, `wrong password`, `guest access off`, `dialect {d} below Smb.MinDialect`) |
| Info | `Write verifier for this controller is {verifier} (boot {bootId})` |
| Warn | `Write-back buffer at {percent}% of Files.WriteBackMaxBytes; writes are being throttled` |
| Info | `Recalled {kind} on object {id} in {container} for {reason} in {ms} ms` |
| Warn | `Revoked {kind} on object {id} after Files.RecallTimeoutSeconds ({s} s): client {client} did not return it` |
| Info | `Migration renamed {n} keys in {containers} containers; GET /v1.0/admin/key-renames lists them` |

## WebSocket operations

Appended to `WsOperationEnum` after `RebalanceMoveList`. The envelope's `Container` names the container; IDs and names
go in `Body`. Bytes travel in `DataBase64` (WebSocket messages are JSON), bounded by `Websocket.MaxMessageBytes`.
`Result` is the REST body.

| Operation | Body | REST |
|---|---|---|
| `FileResolve` | `{ Path, PathBase64, FollowSymlinks }` | `GET .../fs/resolve` |
| `FileObjectRead` | `{ ObjectId }` | `GET .../fs/objects/{id}` |
| `FileAttributesUpdate` | `{ ObjectId, IfMatch, ...attributes }` | `PATCH .../fs/objects/{id}` |
| `FileEntryList` | `{ ObjectId, ...query, IncludeAttributes }` | `POST .../entries/enumerate` |
| `FileEntryCreate` | `{ ObjectId, ...create fields }` | `POST .../entries` |
| `FileEntryDelete` | `{ ObjectId, Name, NameBase64, ExpectKind }` | `DELETE .../entries` |
| `FileDelete`, `FileDeleteRead`, `FileDeleteCancel` | `{ Entries }`; `{ JobId }` | `POST .../fs/delete`, `GET` and `DELETE .../fs/delete/{jobId}` |
| `FileRename` | rename body | `POST .../fs/rename` |
| `FileLink` | link body | `POST .../fs/link` |
| `FileDataRead` | `{ ObjectId, Offset, Count }`; the bytes come back in the response's `DataBase64` with `Eof` | `GET .../data?offset=&count=` |
| `FileDataWrite` | `{ ObjectId, Offset, Stable }` and the envelope's `DataBase64` | `PUT .../data` |
| `FileCommit` | `{ ObjectId }` | `POST .../commit` |
| `NfsExportList`, `NfsExportCreate`, `NfsExportRead`, `NfsExportUpdate`, `NfsExportDelete` | query, request, `{ Id }` | `/v1.0/admin/nfs/exports` |
| `SmbShareList`, `SmbShareCreate`, `SmbShareRead`, `SmbShareUpdate`, `SmbShareDelete` | the same | `/v1.0/admin/smb/shares` |
| `SmbAccountList`, `SmbAccountCreate`, `SmbAccountRead`, `SmbAccountUpdate`, `SmbAccountDelete`, `SmbAccountSetPassword` | the same, `{ Name }` | `/v1.0/admin/smb/accounts` |
| `KeyRenameList` | query, `{ Container, Rule }` | `/v1.0/admin/key-renames` |

```json
{ "RequestId": "f1", "Operation": "FileDataRead", "Container": "shop", "Body": { "ObjectId": 4182, "Offset": 0, "Count": 4096 } }
```

```json
{ "RequestId": "f1", "Type": "Response", "Success": true, "StatusCode": 200, "Result": { "ObjectId": 4182, "Offset": 0, "BytesRead": 4096, "Eof": false }, "DataBase64": "aWQsc2t1LHF0eQox..." }
```

The `Subscribe` event stream gains nothing for tenants. Object events already fire for every committed change whatever
protocol made it (FP4.4); a folder rename emits one event for the folder with `Kind: "Directory"` and the old and new
keys.

## MCP tools

Five tools, read-mostly; nothing renames or removes (agents have `pepperx_object_delete` already). Arguments are
camelCase; results are the REST bodies. Paths, not object IDs, because an agent reasons in paths.

```json
[
  {
    "name": "pepperx_file_list",
    "description": "List one folder of a container as NFS and SMB clients see it: folders and files by name, with size, modification time, owner, and permissions when includeAttributes is true. path is relative to the container root ('' for the root, 'reports/2026' for a folder). Page with continuationToken until endOfResults. Use it to explore a container's folder tree; use pepperx_object_enumerate to search keys across folders.",
    "inputSchema": {
      "type": "object",
      "properties": {
        "container": { "type": "string", "description": "Container name." },
        "path": { "type": "string", "description": "Folder path relative to the root; '' or omitted for the root." },
        "prefix": { "type": "string", "description": "Only names that start with this." },
        "includeAttributes": { "type": "boolean", "description": "Add size, times, owner, and permissions to each entry. Defaults to true." },
        "maxResults": { "type": "integer", "description": "Maximum entries to return (1-1000). Defaults to 100." },
        "continuationToken": { "type": "string", "description": "ContinuationToken from the previous page, to fetch the next one." }
      },
      "required": ["container"],
      "additionalProperties": false
    }
  },
  {
    "name": "pepperx_file_stat",
    "description": "Read the file attributes of one path: kind (File, Directory, Symlink, StructuredValue), size, permissions as an octal string such as 0644, owner and group IDs, times, link count, Windows attributes, and the object ID. Links are not followed unless followSymlinks is true.",
    "inputSchema": {
      "type": "object",
      "properties": {
        "container": { "type": "string", "description": "Container name." },
        "path": { "type": "string", "description": "Path relative to the container root." },
        "followSymlinks": { "type": "boolean", "description": "Follow links in the path. Defaults to false." }
      },
      "required": ["container", "path"],
      "additionalProperties": false
    }
  },
  {
    "name": "pepperx_file_read",
    "description": "Read bytes of a file by path, from offset for count bytes (at most Mcp.MaxInlineBytes). Returns text when the bytes are valid UTF-8 and encoding is 'auto' or 'text', otherwise dataBase64, plus eof true when the read reached the end. Read a large file in pieces by raising offset. A folder is an error; list it with pepperx_file_list.",
    "inputSchema": {
      "type": "object",
      "properties": {
        "container": { "type": "string", "description": "Container name." },
        "path": { "type": "string", "description": "File path relative to the container root." },
        "offset": { "type": "integer", "description": "First byte to read. Defaults to 0." },
        "count": { "type": "integer", "description": "Bytes to read. Defaults to and is capped at Mcp.MaxInlineBytes." },
        "encoding": { "type": "string", "enum": ["auto", "text", "base64"], "description": "auto returns text for UTF-8 and base64 otherwise. Defaults to auto." }
      },
      "required": ["container", "path"],
      "additionalProperties": false
    }
  },
  {
    "name": "pepperx_file_write",
    "description": "Write a small file by path (at most Mcp.MaxInlineBytes), creating missing folders when createParents is true. Without offset it replaces the whole file; with offset it writes those bytes into the file at that position and keeps the rest. Give text or dataBase64, not both. The write is committed before the answer. Refuses a path that is a folder or a structured value. Returns the file's attributes.",
    "inputSchema": {
      "type": "object",
      "properties": {
        "container": { "type": "string", "description": "Container name." },
        "path": { "type": "string", "description": "File path relative to the container root." },
        "text": { "type": "string", "description": "Content as UTF-8 text." },
        "dataBase64": { "type": "string", "description": "Content as base64, for bytes that are not text." },
        "offset": { "type": "integer", "description": "Write at this byte position instead of replacing the file." },
        "createParents": { "type": "boolean", "description": "Create missing folders on the way. Defaults to false." },
        "mode": { "type": "string", "description": "Permissions for a new file as an octal string such as 0644. Defaults to the container's." }
      },
      "required": ["container", "path"],
      "additionalProperties": false
    }
  },
  {
    "name": "pepperx_key_renames",
    "description": "List keys the 0.7.0 upgrade renamed so that every key is a valid file path (empty parts, '.' or '..' parts, NUL bytes, parts over 255 bytes, a key that was both a file and a folder). Each row has the container, oldKey, newKey, and rule. Use it when a client reports 404 for a key that used to exist.",
    "inputSchema": {
      "type": "object",
      "properties": {
        "container": { "type": "string", "description": "Only this container." },
        "maxResults": { "type": "integer", "description": "Maximum results to return (1-1000). Defaults to 100." },
        "continuationToken": { "type": "string", "description": "ContinuationToken from the previous page, to fetch the next one." }
      },
      "required": [],
      "additionalProperties": false
    }
  }
]
```

`docs/MCP_API.md` states the new tool count. Through Warden, the scope map classifies `pepperx_file_list`,
`pepperx_file_stat`, and `pepperx_file_read` as `Read` on `Object`, `pepperx_file_write` as `Create` or `Update` on
`Object`, and `pepperx_key_renames` as for the REST route.

## SDKs

The REST and WebSocket clients get the same methods. C# REST methods go in `PepperXRestClient.Files.cs`, WebSocket ones
in `PepperXWebsocketClient.Files.cs`; Python's `AsyncPepperXClient` mirrors `PepperXClient`; JavaScript adds
`src/files.ts`. Every C# async method ends with `CancellationToken token = default`.

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Resolve a path | `ResolvePathAsync(container, path, followSymlinks = false)` returns `FileResolution?` (null on 404) | `resolve_path(container, path, follow_symlinks=False)` | `resolvePath(container, path, { followSymlinks })` |
| Attributes | `ReadFileObjectAsync(container, objectId)`, `UpdateFileAttributesAsync(container, objectId, FileAttributesUpdate, ifMatch)` | `read_file_object`, `update_file_attributes` | `readFileObject`, `updateFileAttributes` |
| List a folder | `EnumerateEntriesAsync(container, folderId, FileEntryQuery?)`, `AllEntriesAsync(container, folderId, query)` (`IAsyncEnumerable<FileEntry>`) | `enumerate_entries`, `iterate_entries` | `enumerateEntries`, `allEntries` (async generator) |
| Create | `CreateEntryAsync(container, parentId, FileEntryCreateRequest)`, `CreateDirectoriesAsync(container, path)` | `create_entry`, `create_directories` | `createEntry`, `createDirectories` |
| Remove | `RemoveEntryAsync(container, parentId, name, FileKindEnum? expectKind)` returns `bool` (false on 404) | `remove_entry` | `removeEntry` |
| Delete many, zip | `DeleteFilesAsync(container, entries)`, `ReadFileDeleteAsync`, `CancelFileDeleteAsync`, `WaitForFileDeleteAsync`; `OpenZipAsync(container, entries)` returns a `Stream` | `delete_files`, `read_file_delete`, `cancel_file_delete`, `wait_for_file_delete`, `iterate_zip` | `deleteFiles`, `readFileDelete`, `cancelFileDelete`, `waitForFileDelete`, `openZip` |
| Rename, link | `RenameAsync(container, FileRenameRequest)`, `RenamePathAsync(container, sourcePath, targetPath, replace)`, `LinkAsync(container, FileLinkRequest)` | `rename`, `rename_path`, `link` | `rename`, `renamePath`, `link` |
| Read bytes | `ReadFileAsync(container, objectId, offset, count)` returns `FileReadResult` (`Data`, `Eof`, `ETag`); `OpenFileAsync(container, objectId)` returns a seekable read-only `Stream` | `read_file` returns `FileReadResult`; `open_file` returns a file-like object | `readFile` returns `{ data: Uint8Array, eof, etag }` |
| Write bytes | `WriteFileAsync(container, objectId, offset, data, stable = true)`, `CommitFileAsync(container, objectId)` | `write_file(..., stable=True)`, `commit_file` | `writeFile(..., { stable: true })`, `commitFile` |
| Path helpers | `WriteFileByPathAsync(container, path, data, createParents)`, `ReadFileByPathAsync(container, path, offset, count)` | `write_file_by_path`, `read_file_by_path` | `writeFileByPath`, `readFileByPath` |
| Exports | `CreateNfsExportAsync`, `EnumerateNfsExportsAsync`, `ReadNfsExportAsync`, `UpdateNfsExportAsync`, `DeleteNfsExportAsync` | `create_nfs_export`, ... | `createNfsExport`, ... |
| Shares, accounts | the same five for `SmbShare` and `SmbAccount`; `SetSmbAccountPasswordAsync(name, password)`, `GenerateSmbAccountPasswordAsync(name)` | `..._smb_share`, `..._smb_account`, `set_smb_account_password`, `generate_smb_account_password` | `...SmbShare`, `...SmbAccount`, `setSmbAccountPassword`, `generateSmbAccountPassword` |
| Key renames | `EnumerateKeyRenamesAsync(KeyRenameQuery?)`, `AllKeyRenamesAsync` | `enumerate_key_renames`, `iterate_key_renames` | `enumerateKeyRenames`, `allKeyRenames` |
| Container | `ContainerCreateRequest` gains `ChunkBytes`, `NameCase`, `FileDefaults`; `SetContainerFileDefaultsAsync(name, FileDefaults)` | `create_container(..., chunk_bytes=, name_case=, file_defaults=)`, `set_container_file_defaults` | `createContainer(name, tags, { chunkBytes, nameCase, fileDefaults })`, `setContainerFileDefaults` |
| Object metadata | `ObjectMetadata.FileAttributes`; `UpdateMetadataRequest.FileAttributes` | `ObjectMetadata.file_attributes` | `ObjectMetadata.fileAttributes` |

Warden (`WardenTenantScope`, Python `WardenTenantScope`, JavaScript `client.tenant(id)`):

| Capability | C# | Python | JavaScript |
|---|---|---|---|
| Policy | `FileProtocols.ReadAsync()`, `FileProtocols.UpdateAsync(request)`, `FileProtocols.ConnectAsync()` | `file_protocols.read()`, `.update()`, `.connect()` | `fileProtocols.read()`, `.update()`, `.connect()` |
| Realms | `KerberosRealms` collection plus `UploadKeytabAsync(realmId, bytes)`, `DeleteKeytabAsync(realmId)`, `TestPrincipalAsync(realmId, principal)`, `PrincipalMaps(realmId)` collection | `kerberos_realms` with `upload_keytab`, `delete_keytab`, `test_principal`, `principal_maps(realm_id)` | `kerberosRealms` with `uploadKeytab`, `deleteKeytab`, `testPrincipal`, `principalMaps(realmId)` |
| Certificates | `Credentials.Certificates(credentialId)` collection; `ClientCertificates` list | `credentials.certificates(credential_id)`; `client_certificates` | `credentials.certificates(credentialId)`; `clientCertificates` |
| SMB password | `Users.SetSmbPasswordAsync(userId, password)`, `Users.GenerateSmbPasswordAsync(userId)`, `Users.ClearSmbPasswordAsync(userId)` | `users.set_smb_password`, `generate_smb_password`, `clear_smb_password` | `users.setSmbPassword`, `generateSmbPassword`, `clearSmbPassword` |
| File access | `Containers.SetFileAccessAsync(containerId, request)`; `FileAccess` of the entry | `containers.set_file_access`; `file_access` | `containers.setFileAccess`; `fileAccess` |

Rules:

- `Read*` and `Resolve*` return null (`None`, `null`) for a 404; `Remove*` and `Delete*` return false. Other calls raise.
- C# enums end in `Enum`. Python enums drop the suffix with `UPPER_SNAKE` members (`FileKind.DIRECTORY`). JavaScript
  uses string unions and camelCase properties, and maps `Mode` to `mode: string`.
- Object IDs are `long` in C#, `int` in Python, `number` in JavaScript (safe, see Conventions).
- New exceptions, named after the codes: C# `InvalidKeyException`, `AlreadyExistsException`, `NotADirectoryException`,
  `IsADirectoryException`, `NotAFileException`, `RenameCycleException`, `NameCaseConflictException`,
  `LockConflictException` (with `Holder`), `ShareModeConflictException`, `TooManyLinksException`,
  `StaleObjectException`, `WriteBufferFullException` (with `RetryAfter`). Python and JavaScript use the `Error` suffix.
  Python's `IsADirectoryError` and `NotADirectoryError` subclass both the SDK's `PepperXError` and the built-in
  exceptions of the same names, so `except IsADirectoryError` works either way.
- The every-page methods follow `ContinuationToken`.
- Python `read_file` and JavaScript `readFile` take `offset` and `count`; C# overloads take `long offset, int count`.

## Postman

Node collection, under REST: a **Files** folder (resolve, read attributes, list with paging in three requests by
continuation token, create folder with parents, create file, write at an offset with `stable=false`, commit, read by
offset, rename a folder, link, set attributes, truncate, remove, and the errors `AlreadyExists`, `NotEmpty`,
`RenameCycle`, `InvalidKey` provoked on purpose), and a **File sharing** folder (exports, shares, accounts, key renames,
CSV). Environment gains `fsObjectId`, `fsFolderId`, `nfsExportId`, `smbShareId`. The S3 folder gains a `PutObject` with
`x-pepperx-file-mode` and a `HeadObject` that shows the headers, and the `InvalidObjectName` refusal.

Warden collection: **File protocols** (read, update, connect, refusal for a method not offered), **Kerberos** (create,
upload keytab from a file, principal map, test), **Client certificates** (register, list tenant-wide, revoke, the private
key refusal), and **SMB passwords** (set, generate, clear). Environment gains `realmId`, `certificateId`.

## DX tasks

The plan's four DX tasks, written against this design before anything exists. Each is complete enough to compile and
run once FP6 ships. Friction found while writing them is in [Findings](#findings).

### Task 1: create a tree, write and read by range, rename a folder, list with paging

**curl**

```bash
PX=http://127.0.0.1:8000
curl -s -X PUT "$PX/v1.0/containers" -H 'Content-Type: application/json' -d '{"Name":"dxfiles"}'

# mkdir -p reports/2026
DIR=$(curl -s -X POST "$PX/v1.0/containers/dxfiles/fs/objects/root/entries" -H 'Content-Type: application/json' \
  -d '{"Path":"reports/2026","Kind":"Directory","CreateParents":true}' | jq .ObjectId)

FILE=$(curl -s -X POST "$PX/v1.0/containers/dxfiles/fs/objects/$DIR/entries" -H 'Content-Type: application/json' \
  -d '{"Name":"q1.csv","Kind":"File"}' | jq .ObjectId)

printf 'id,sku,qty\n' | curl -s -X PUT "$PX/v1.0/containers/dxfiles/fs/objects/$FILE/data?offset=0" --data-binary @-
printf '1,A-100,3\n'  | curl -s -X PUT "$PX/v1.0/containers/dxfiles/fs/objects/$FILE/data?offset=11" --data-binary @-
curl -s "$PX/v1.0/containers/dxfiles/fs/objects/$FILE/data?offset=11&count=9"      # 1,A-100,3

curl -s -X POST "$PX/v1.0/containers/dxfiles/fs/rename" -H 'Content-Type: application/json' \
  -d '{"SourcePath":"reports","TargetPath":"archive"}'

TOKEN=
while :; do
  PAGE=$(curl -s "$PX/v1.0/containers/dxfiles/fs/objects/$DIR/entries?maxResults=2${TOKEN:+&continuationToken=$TOKEN}")
  echo "$PAGE" | jq -r '.Objects[].Name'
  [ "$(echo "$PAGE" | jq .EndOfResults)" = true ] && break
  TOKEN=$(echo "$PAGE" | jq -r .ContinuationToken)
done
curl -s "$PX/v1.0/containers/dxfiles/object?key=archive/2026/q1.csv"               # the same bytes over REST
```

**C#**

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using PepperX.Sdk;
using PepperX.Sdk.Models;

PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000");
await client.CreateContainerAsync("dxfiles");

FileObject folder = await client.CreateDirectoriesAsync("dxfiles", "reports/2026");
FileEntry file = await client.CreateEntryAsync("dxfiles", folder.ObjectId,
    new FileEntryCreateRequest { Name = "q1.csv", Kind = FileKindEnum.File });

await client.WriteFileAsync("dxfiles", file.ObjectId, 0, Encoding.UTF8.GetBytes("id,sku,qty\n"));
await client.WriteFileAsync("dxfiles", file.ObjectId, 11, Encoding.UTF8.GetBytes("1,A-100,3\n"));
FileReadResult part = await client.ReadFileAsync("dxfiles", file.ObjectId, 11, 9);
Console.WriteLine(Encoding.UTF8.GetString(part.Data));   // 1,A-100,3

await client.RenamePathAsync("dxfiles", "reports", "archive");

await foreach (FileEntry entry in client.AllEntriesAsync("dxfiles", folder.ObjectId, new FileEntryQuery { MaxResults = 2 }))
{
    Console.WriteLine(entry.Name);
}

ObjectReadResult? viaRest = await client.ReadObjectAsync("dxfiles", "archive/2026/q1.csv");
```

**Python**

```python
from pepperx import PepperXClient
from pepperx.models import FileEntryCreateRequest, FileEntryQuery, FileKind

with PepperXClient("http://127.0.0.1:8000") as client:
    client.create_container("dxfiles")

    folder = client.create_directories("dxfiles", "reports/2026")
    file = client.create_entry("dxfiles", folder.object_id, FileEntryCreateRequest(name="q1.csv", kind=FileKind.FILE))

    client.write_file("dxfiles", file.object_id, 0, b"id,sku,qty\n")
    client.write_file("dxfiles", file.object_id, 11, b"1,A-100,3\n")
    print(client.read_file("dxfiles", file.object_id, offset=11, count=9).data)   # b'1,A-100,3'

    client.rename_path("dxfiles", "reports", "archive")

    for entry in client.iterate_entries("dxfiles", folder.object_id, FileEntryQuery(max_results=2)):
        print(entry.name)

    print(client.read_object("dxfiles", "archive/2026/q1.csv").data)
```

**JavaScript**

```js
import { PepperXClient } from '@joelchristner/pepperx-sdk';

const client = new PepperXClient('http://127.0.0.1:8000');
const text = new TextEncoder();
await client.createContainer('dxfiles');

const folder = await client.createDirectories('dxfiles', 'reports/2026');
const file = await client.createEntry('dxfiles', folder.objectId, { name: 'q1.csv', kind: 'File' });

await client.writeFile('dxfiles', file.objectId, 0, text.encode('id,sku,qty\n'));
await client.writeFile('dxfiles', file.objectId, 11, text.encode('1,A-100,3\n'));
const part = await client.readFile('dxfiles', file.objectId, { offset: 11, count: 9 });
console.log(new TextDecoder().decode(part.data));   // 1,A-100,3

await client.renamePath('dxfiles', 'reports', 'archive');

for await (const entry of client.allEntries('dxfiles', folder.objectId, { maxResults: 2 })) {
  console.log(entry.name);
}
```

### Task 2: host OpenNFS and OpenCIFS in a small program

This task is the libraries' DX, not PepperX's, and L1, L4, and L6 already shipped in 0.3.0. The sketch names the seams
the libraries export today (`INfsFileSystem`, `NfsCallerContext`, `INfsStateStore`, `IOpenCifsFileSystem`,
`IOpenCifsCredentialResolver`, `OpenNfsServerApplication`, `OpenCifsServer`); FP23 writes it in full from each
library's README and records friction in the libraries' repositories.

```csharp
// A credential resolver that serves one account from memory: the shape PepperX's node accounts and Warden take.
public sealed class OneAccountResolver : IOpenCifsCredentialResolver
{
    public ValueTask<OpenCifsServerCredential?> ResolveAsync(OpenCifsServerCredentialRequest request, CancellationToken cancellationToken = default)
    {
        // Return the NT one-way function value for "alice", or null to decline. No plaintext password reaches the library.
        throw new NotImplementedException("FP23 writes this against OpenCIFS 0.3.0's README.");
    }
}
```

Finding for the libraries: `INfsFileSystem` is path-based (`GetPathInfoAsync`, `RenamePathAsync`) with object identity
as an optional capability (`INfsObjectIdentity`). PepperX's namespace is by ID, so FP7 must implement the capability, or
a rename on another node invalidates paths held by the NFS layer. Recorded for FP7.

### Task 3: configure NFS and SMB on a node from the settings reference, behind Switchboard

`pepperx.json`:

```json
{
  "Nfs": {
    "Enabled": true,
    "Port": 2049,
    "MountPort": 20048,
    "EnableV3": true,
    "ProxyProtocol": { "Enabled": true, "TrustedProxies": ["10.0.9.0/24"] }
  },
  "Smb": {
    "Enabled": true,
    "Port": 445,
    "MinDialect": "3.0",
    "AllowGuest": false,
    "Accounts": [ { "Name": "backup", "Uid": 0, "Gid": 0 } ],
    "ProxyProtocol": { "Enabled": true, "TrustedProxies": ["10.0.9.0/24"] }
  },
  "Files": { "EnforceModeBits": true }
}
```

Compose, with the secret from the environment:

```yaml
services:
  pepperx:
    environment:
      PEPPERX_SMB_ACCOUNT_PASSWORD_BACKUP: ${BACKUP_SMB_PASSWORD}
    cap_add: [NET_BIND_SERVICE]
    ports: ["2049:2049", "20048:20048", "445:445"]
```

Then create the export and share over REST (as in [NFS exports](#nfs-exports-v10adminnfsexports)) and read
`GET /v1.0/admin/settings` to check that `Protocols` lists NFS, MOUNT, and SMB as enabled. Switchboard's TCP listeners
use source-address hash for 2049 and 20048 and least connections for 445 (FP18.1), with PROXY protocol v2 toward the
controllers.

### Task 4: read a file through MCP

```json
{ "jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": { "name": "pepperx_file_list", "arguments": { "container": "dxfiles", "path": "archive/2026" } } }
```

```json
{ "jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": { "name": "pepperx_file_read", "arguments": { "container": "dxfiles", "path": "archive/2026/q1.csv", "encoding": "text" } } }
```

The second answers `{ "text": "id,sku,qty\n1,A-100,3\n", "eof": true, "sizeBytes": 21 }` inside the tool result.

## Findings

Friction met while writing the tasks against the plan's API, and what this design did about it.

| # | Friction | Resolution here |
|---|---|---|
| D1 | The plan's API is by object ID only. `mkdir -p` was four calls with a resolve between each, and every task began by resolving. | `Path` with `CreateParents` on create, the path form of rename, and SDK path helpers (**Proposed**). IDs stay the primary form, because NFS and SMB work by handle. |
| D2 | `DELETE /fs/objects/{id}/entries/{name}` puts a name in a path segment; names may hold `%`, `?`, and bytes that are not UTF-8. | `?name=` and `?nameBase64=`, as keys already travel. |
| D3 | `Range` reads answer 416 at the end of a file, so a read loop needs a size check first. | The `offset` and `count` query form with `x-pepperx-eof`; SDKs use it. |
| D4 | `stable=false` and commit can reach two controllers behind a balancer, and the commit does not flush the other's buffer. | `stable` defaults to `true` on REST; the docs say when `false` is safe. |
| D5 | "Attributes" already means user metadata and content headers in REST_API.md. | "File attributes", `FileAttributes`, `x-pepperx-file-*`. |
| D6 | `Mode` as a JSON number invited `644` meaning decimal 644. | Octal strings everywhere, numbers refused. |
| D7 | `/fs/locks` cannot carry opens, share reservations, client records, delegations, and leases, which F11 puts in PostgreSQL for Warden too. | `/fs/state/*`, internal, Warden only (**Proposed**). |
| D8 | NTLM authenticates before the share is named, so an SMB password user cannot be found without the tenant. | `smbUserName` with the tenant ID as domain (**Proposed**). |
| D9 | Export and share records named their container `Container`; every other record says `ContainerName`. | `ContainerName` and `ContainerId`. |
| D10 | Python users catch the built-in `IsADirectoryError`. | The SDK error subclasses it. |
| D11 | Zero-byte `PutObject` of `dir/` (what S3 consoles do) would be refused by F15's "writing content to it is refused". | Empty body creates the folder; content is refused. |

## Naming review

Each new name against the nearest existing one.

| New | Existing it follows | Notes |
|---|---|---|
| `/v1.0/containers/{container}/fs/...` | `/v1.0/containers/{container}/snapshots` | Parameter is `{container}`, not the plan's `{name}` |
| `/v1.0/admin/nfs/exports`, `/v1.0/admin/smb/shares`, `/v1.0/admin/key-renames` | `/v1.0/admin/storage/policies` | Kebab-case path words, as `snapshot-space` and `resp-index` |
| `ChunkBytes`, `MaxRangeWriteBytes` | `MaxObjectBytes`, `MaxKeyBytes` | Byte counts end in `Bytes` |
| `NameCase` (`Sensitive`, `Insensitive`) | `VersioningState` | Enum by name. `CaseInsensitive` (bool) exists on `EnumerationQuery` for matching, which is a different thing; a container field named `CaseInsensitive` would have been confused with it |
| `FileAttributes`, `x-pepperx-file-*` | `UserMetadata`, `x-pepperx-user-*` | Distinct from "object attributes" (D5) |
| `x-pepperx-object-id` | `x-pepperx-extent-id`, `x-pepperx-object` | `x-pepperx-object` already carries the metadata object; `-id` keeps them apart, and the docs list both |
| `ModifiedUtc`, `AccessedUtc`, `ChangedUtc`, `BirthUtc` | `CreatedUtc`, `LastUpdateUtc` | `Utc` suffix. `BirthUtc` rather than `CreatedUtc`, because `CreatedUtc` on object metadata is the version's creation time |
| `LinkCount`, `ChangeCounter` | | Plain words over `Nlink` and `Change` |
| `ContainerName`, `ContainerId` on exports and shares | `ObjectMetadata.ContainerName` | D9 |
| `FileKindEnum.StructuredValue` | `ValueTypeEnum` | `Kind` says what it is in the tree; `ValueType` stays the data type |
| `Nfs`, `Smb`, `Files` settings sections | `Resp`, `Snapshots`, `Backups` | Protocol sections singular like `Resp`; `Files` plural like `Snapshots` |
| `Nfs.ProxyProtocol` (`ProxyProtocolSettings`) | `Resp.ProxyProtocol`, `Mcp.ProxyProtocol` | The plan's "`Nfs.ProxyProtocol` off" is this object, not a bool |
| `Nfs.Tls.PemCertificateFile`, `PemPrivateKeyFile`, `Required` | Warden `ListenerSettings.PemCertificateFile`, `PemPrivateKeyFile` | The node has no TLS listener precedent; Warden's names are reused |
| Flat names `NfsEnabled`, `FilesWriteBackMaxBytes` | `RespNotifyKeyspaceEvents`, `ScriptingMaxDurationMs` | Section name prefix, as every flat name |
| `PEPPERX_NFS_PORT`, `PEPPERX_NFS_PROXY_PROTOCOL`, `PEPPERX_NFS_TRUSTED_PROXIES` | `PEPPERX_RESP_PORT`, `PEPPERX_RESP_PROXY_PROTOCOL`, `PEPPERX_RESP_TRUSTED_PROXIES` | |
| `PEPPERX_WARDEN_NFS_PORT`, `PEPPERX_WARDEN_FILES_ALLOWED_NFS_METHODS` | `PEPPERX_WARDEN_S3_BASE_DOMAINS` | |
| `dataPlane.nfs`, `dataPlane.nfsProtocol` | `dataPlane.resp`, `dataPlane.restProtocol` | Listener and protocol settings split as for REST and MCP |
| `/v1.0/tenants/{tenantGuid}/file-protocols` | `/v1.0/tenants/{tenantGuid}/protection-policies` | The plan wrote `{tenant}` |
| `.../kerberos-realms`, `.../principal-maps` | `.../rolepermissionmaps` | Kebab-case, as the newer `protection-policies`; the older run-together form is not copied |
| `.../users/{userGuid}/smb-password` | `.../credentials/{credentialGuid}/rotate` | A sub-resource of the user |
| WebSocket `FileEntryList`, `NfsExportCreate` | `SnapshotObjectList`, `ProtectionPolicyCreate` | Noun then verb |
| MCP `pepperx_file_list`, `pepperx_file_read` | `pepperx_object_read`, `pepperx_snapshot_list` | `file`, not `fs`, as the other tools spell out their nouns |
| SDK `EnumerateEntriesAsync`, `AllEntriesAsync` | `EnumerateContainersAsync`, `AllStorageNodesAsync` | |
| `InvalidKey` | S3 `InvalidObjectName` | REST says key where S3 says object name |
| `NotEmpty` | `NotEmpty` (container delete) | Reused, not a new `DirectoryNotEmpty` |

## Changes to the plan

Each is to be folded into `archive/FILE_PROTOCOLS_PLAN.md` in FP21.4, striking out what it replaces.

1. **Node filesystem API table.** `{name}` becomes `{container}`; `DELETE .../entries/{name}` becomes `?name=`; add the
   path forms of create and rename, `CreateParents`, the `offset` and `count` read form, `stable` defaulting to `true`;
   replace `GET/POST/DELETE /fs/locks` with the internal `/fs/state/*` family.
2. **Settings table.** `Nfs.ProxyProtocol` is a `ProxyProtocolSettings` object; `Nfs.Tls` has `PemCertificateFile`,
   `PemPrivateKeyFile`, `Required`; add the **Proposed** settings in [Settings: controller](#settings-controller)
   (`Nfs.LockManagerPort`, `Nfs.Portmapper*`, `Smb.ServerName`, `Smb.MinAccountPasswordLength`,
   `Files.MaxRangeWriteBytes`, `Files.EntryCacheMaxEntries`, `Files.MaxSymlinkDepth`, `Files.MaxLinkCount`,
   `S3.MapClientFileMetadata`). Every bounded cache and list needs a setting (`Files.EntryCacheMaxEntries`, by the
   no-unbounded-collections rule).
3. **Warden settings.** `DataPlane.Nfs` and `DataPlane.Smb` are `ListenerSettings`, with protocol settings in
   `dataPlane.nfsProtocol` and `smbProtocol`; `Files.*` in `warden.json` is camelCase `files.*` and gains
   `serviceHostNames`, `firstUid`, `firstGid`, `minSmbPasswordLength`, `maxCertificatesPerCredential`, `maxKeytabBytes`.
4. **`FileHandleSecret` (Current state).** "Every node behind Warden shares `FileHandleSecret`" should read "every Warden
   replica shares `dataPlane.nfsProtocol.fileHandleSecret`, and every controller shares `Nfs.FileHandleSecret`":
   Warden builds the filehandles its clients hold.
5. **F20 rules are incomplete.** Add: a leading `/` (the empty-segment rule), a renamed key that collides with an
   existing one (`TargetTaken`), and zero-byte keys ending in `/` (they become folders, unrecorded). F15 should say a
   zero-byte write of a key ending in `/` creates the folder.
6. **`pepperx check-keys` under 0.6.x** does not exist. Either ship it in a 0.6.x patch, or make it a 0.7.0 command that
   reads a 0.6 database without migrating it. The rollout text should name which.
7. **File attributes are per object** (mode, owner, group, Windows attributes, change counter), with size and
   modification time per version, and changing them makes no version. The plan does not say.
8. **The empty key.** RESP allows `""`; F15 makes it invalid (an empty segment), and F20 would rename it to `_`. The plan
   should say so explicitly, because REST_API.md documents the empty key as reachable over RESP.
9. **Keys that are not UTF-8** are fine over NFS (names are bytes) and cannot be named over SMB (UTF-16). **Proposed**:
   SMB lists them with invalid bytes as `%XX` and they are read-only over SMB; the plan should decide.
10. **Tenant routes the plan does not list**: `file-protocols/connect`, `kerberos-realms` (with keytab, principal maps,
    test), certificate registration routes, `client-certificates`, `smb-password`, and container `file-access`. FP9.2,
    FP9.2a, FP9.2b, FP10.2a, and FP10.2c should name them.
11. **SMB user name format** for SMB passwords (D8) belongs in the method table.
12. **Kerberos flavors**: one minimum flavor setting replaces "each flavor separately, with a minimum flavor".
13. **NFSv3 through Warden and on nodes** needs NLM on a known port and, for most clients, rpcbind. The plan lists
    neither; OpenNFS's support for both is to be checked before FP7.4.
14. **Warden REST data plane** must classify the `/fs/` routes (FP9.4 covers only NFS and SMB operations), deny
    `/fs/state/*` to tenants, and force `Uid` and `Gid` on create; `chown` needs `Admin` on `Object` (**Proposed**).
15. **Object IDs** are capped at 2^53 - 1 so JavaScript reads them exactly (FP1.1).
16. **Locks are advisory to object protocols** (**Proposed**): an S3 or REST write never fails with a lock conflict; it
    waits for recalls (FP13.2) and proceeds. The plan says recalls happen but not whether byte-range locks block S3.
17. **FP6 depends on FP21**, which this pass completes; FP6.5's MCP tools are the five above, including the key-renames
    tool, which the plan does not list.
