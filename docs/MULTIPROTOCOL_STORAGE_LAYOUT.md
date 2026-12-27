# Multiprotocol storage layout

How PepperX stores what each protocol writes, how every protocol reads it back, and what protects it at each step. It is for operators,
developers, and reviewers. [STORAGE.md](STORAGE.md) explains storage nodes, policies, settings, and operations; this document follows
single writes down to their database rows and files.

**How it was checked.** The walkthroughs were run against a Durable node with three storage nodes and against a Memory node on
2026-12-25. The rows and byte counts shown were read from PostgreSQL and from the volumes afterwards. The script is in the repository:
[tests/files/storage-layout](../tests/files/storage-layout/README.md) repeats them and checks each fact. Where a statement comes from
a test or from the code instead, the text says so or links to it.

## Contents

- [1. The model in one page](#1-the-model-in-one-page)
- [2. Terms](#2-terms)
- [3. Where each piece of state lives](#3-where-each-piece-of-state-lives)
- [4. The model in detail](#4-the-model-in-detail)
- [5. How to read the walkthroughs](#5-how-to-read-the-walkthroughs)
- [6. Writes](#6-writes)
- [7. Reads](#7-reads)
- [8. Protection](#8-protection)
- [9. Worked example](#9-worked-example)
- [10. What each operation costs](#10-what-each-operation-costs)
- [Appendix: the design questions and their answers](#appendix-the-design-questions-and-their-answers)
- [See also](#see-also)

---

## 1. The model in one page

All protocols use one store. A file written over NFS and an object written over S3 are rows in the same tables and files on the same
storage nodes.

1. **An object has an ID.** A file, a folder, a symbolic link, or a structured value gets a number when it is created. Content,
   attributes, and locks belong to the number. A rename does not change it. It is the NFS file number and the SMB file ID.
2. **Names are a tree of entries.** An entry says "in folder P, the name N is object O". A hard link is a second entry for one object.
3. **Stored bytes never change.** They are in extents, which are written once. A whole write (S3 `PutObject`, RESP `SET`) makes one
   extent. A partial write (NFS and SMB `WRITE`, RESP `SETRANGE`) makes an extent with only the new bytes, and a new list of pieces that
   names it and the untouched ranges of older extents.
4. **PostgreSQL decides what is true.** A change is visible when its transaction commits. The storage nodes also keep enough to rebuild
   the database: a header in every extent, and manifest records for what a header cannot say.

| Form of the content | Written by | Where the bytes are |
|---|---|---|
| One extent | S3 `PutObject`, REST, WebSocket, MCP, RESP `SET`, creating an empty file or a folder | One extent, whose row is the object's row |
| Piece list | NFS and SMB writes and size changes, RESP `SETRANGE` and `APPEND` on larger strings, S3 multipart, copies within a container | The extents that the rows of `content_pieces` name |
| Inline | No protocol at present, see [4.3](#43-content-forms) | The object's row |

---

## 2. Terms

| Term | Meaning |
|---|---|
| Object ID | A 64-bit number from one PostgreSQL sequence. Unique in the cluster and never reused |
| Entry | A row of `entries`: container, parent folder, name, kind, object ID |
| Key | The name S3, REST, RESP, WebSocket, and MCP use: the names from the root, joined by `/` |
| Extent | An immutable string of bytes with a header, kept as shards on storage nodes |
| Row, or version row | A row of `extents` that is a version of an object. When the content is one extent, the same row describes both |
| Data extent | A row of `extents` in state `Piece`: bytes that pieces name, and no object by itself |
| Piece | A row of `content_pieces`: "bytes X to Y of this version are at offset A of that extent" |
| Hole | A range that no piece covers. It reads as zeros and has no row |
| Piece size | The longest piece, 4 MiB unless `Files.PieceBytes` or the container says otherwise |
| Shard | One file on a volume: a whole copy of an extent, or a data or parity part of it |
| Shard chunk | The part of a shard with a checksum of its own, 1 MiB (`ChunkBytes` of the policy). Not related to pieces |
| Change counter | A number per object that grows with every change |
| Write-back buffer | Memory of a controller that holds file writes that are not committed yet |
| Commit | The PostgreSQL transaction that makes a change visible |
| Manifest record, segment | A description of a change for a rebuild; a system extent that holds a batch of them |

---

## 3. Where each piece of state lives

```mermaid
flowchart LR
    subgraph PG["PostgreSQL: decides what is true"]
        direction TB
        ctr["containers<br/>root object ID, piece size, policy"]
        ent["entries<br/>folder and name to object ID"]
        ver["extents, version rows<br/>attributes, counter, form, size"]
        pcs["content_pieces"]
        dat["extents, state Piece"]
        shd["extent_shards<br/>volume and state of each shard"]
        mq["manifest_queue"]
        fsst["fs_opens, fs_locks and related tables"]
    end
    subgraph CM["Memory of each controller"]
        direction TB
        ec["entry cache"]
        wb["write-back buffer"]
        rc["object cache"]
    end
    subgraph SN["Storage nodes"]
        direction TB
        sf["shard files<br/>header, bytes, checksums"]
        ms["manifest segments"]
    end
    ent --> ver
    ver -->|"one extent"| shd
    ver -->|"piece list"| pcs
    pcs --> dat
    pcs -->|"older versions"| ver
    dat --> shd
    shd --> sf
    mq -->|"within seconds"| ms
    wb -->|"flush"| sf
    ec -.-> ent
    rc -.-> ver
```

| State | Durable mode | When it is lost |
|---|---|---|
| Containers, entries, rows, attributes, piece lists | PostgreSQL | With the database; a rebuild brings it back within the limits of [8.5](#85-manifest-records-and-a-rebuild) |
| Bytes of extents | Shards on storage nodes | When more shards are lost than the policy allows |
| Manifest records not in a segment yet | `manifest_queue` | With the database |
| Manifest segments | Storage nodes, under the container's own policy | As any extent |
| Opens, locks, share modes, delegations, leases | PostgreSQL | When the owner stops renewing its lease |
| File writes before their commit | Memory of one controller | When that controller stops, see [8.4](#84-what-is-durable-when-a-write-is-answered) |
| Fields of hashes, lists, and other structured values | PostgreSQL, with a copy on the storage nodes | With both |

In Memory mode all of it is in the memory of one process and goes with it.

---

## 4. The model in detail

### 4.1 Objects and object IDs

Object IDs come from the sequence `object_id_seq`. The root folder of a container has one too (`containers.root_object_id`). An
overwrite keeps the object ID of the key; a delete followed by a new write gets another one.

### 4.2 Version rows

A version of an object is a row of `extents`. These columns matter here:

| Column | Meaning |
|---|---|
| `id` | `ext_...`. For a row whose content is one extent it also names the shard files |
| `object_id`, `object_key` | The object, and its key. The entry tree is what resolves names; the stored key follows renames ([6.9](#69-rename-of-a-file-and-of-a-folder)) |
| `state` | See the diagram |
| `content_form` | 0 one extent, 1 inline, 2 piece list, 3 none |
| `size_bytes` | Length of the content, holes included |
| `md5`, `sha256` | Of the whole content, when it was written or copied whole |
| `etag` | Set for multipart uploads and restored content. For a plain whole write it is null and the MD5 is the entity tag |
| `file_extent_id` | Another row whose file this row shares ([8.6](#86-shared-extents-snapshots-versions-copies-and-backups)) |
| `change_counter`, `mode`, `uid`, `gid`, `nlink`, times | The attributes ([4.6](#46-attributes)) |

A change of content never edits a row. It adds a row and takes the old one out of `Active` in the same transaction. A change of
attributes alone edits the row.

```mermaid
stateDiagram-v2
    [*] --> Pending: write begins
    Pending --> Active: commit
    [*] --> Piece: data extent of a commit
    Active --> Noncurrent: replaced or deleted, versioned container
    Active --> Deleting: replaced or deleted
    Active --> Unlinked: last name removed while open
    Noncurrent --> Deleting: version deleted
    Unlinked --> Deleting: last close
    Deleting --> Retained: a piece, snapshot, or backup needs it
    Retained --> [*]: nothing needs it any more
    Deleting --> [*]: reclaimed
    Piece --> [*]: no piece names it any more
```

Two more states exist: `DeleteMarker` (a delete in a versioned container) and `Snapshot` (the storage copy of a structured value).

### 4.3 Content forms

- **One extent** is the result of a whole write of any size, an empty object, and an empty file or a folder made over a file protocol.
- **A piece list** is the result of every range write, also when the range is the whole file: 1,000 bytes written to a new file over NFS
  are a list with one piece.
- **Inline** content in the row can be read, and is checked, copied, and rebuilt like the others. No protocol writes it at present, so
  a small object is protected on the storage nodes like a large one. `Files.InlineMaxBytes` (4 KiB) has one visible effect today:
  RESP `SETRANGE` and `APPEND` rewrite strings up to that size whole.

**Entity tag.** It is the MD5 when the content was written whole. After a multipart upload it is the S3 multipart tag. For other piece
lists it is the object ID and the change counter of the write, each as 16 hexadecimal digits, and `-0`: for example
`00000000000001a60000000000000004-0` for object 422 and counter 4. The dash tells S3 clients that it is not an MD5.

### 4.4 Pieces

| Column of `content_pieces` | Meaning |
|---|---|
| `version_row_id`, `piece_index` | The version, and the place in its list. The pieces go when the version row goes (`CASCADE`) |
| `object_offset`, `length` | The bytes of the object |
| `extent_id`, `extent_offset` | Where they are. The database refuses to remove an extent that a piece names (`RESTRICT`) |
| `crc32c` | Checksum of the piece's bytes, or null |

All new bytes of one commit go to **one** extent, described by pieces of at most the piece size, each with a CRC-32C. A piece that is
cut by a later write, and a range of an extent that was written whole, have no CRC-32C, because calculating it would mean reading the
old bytes. The checksums of the shard files still cover them ([8.1](#81-checksums)). Neighboring pieces are not merged when they are
committed; compaction does that.

### 4.5 Extents and their files

Each shard file is `shards/<xx>/<extent id>.<shard index>.<generation>.pxs` on its volume:

| Part | Content |
|---|---|
| Preamble, 12 bytes | `PXSH`, format version, length of the head |
| Head, JSON | Extent and container ID, shard index and count, generation, policy, scheme, chunk size |
| Body | The bytes of the copy, or of the data or parity part |
| Checksums | A CRC-32C for each 1 MiB chunk of the body |
| Trailer, JSON | Size, SHA-256, and MD5 of the extent, and the **extent header** |
| Tail, 56 bytes | Lengths and a SHA-256, closed by `HSXP` |

The extent header names the key at the time of the write, the object ID, change counter, content type, labels, tags, and attributes. The header of a
data extent has the role `Piece`: a rebuild never makes an object of it, only a manifest record can place it.

A copy of a 1 MiB object is about 1,049,707 bytes: 361 before the body, 1,048,576 of body, 4 for its one checksum, and the
trailer and tail. The size varies by a byte or two with the time stamps in the JSON.

### 4.6 Attributes

Mode, owner, group, link count, four times, a change counter, and the DOS attributes are columns of the version row. An object written
over an object protocol gets mode 0644 and owner and group 0 (`Files.DefaultFileMode`, `Files.DefaultUid`, `Files.DefaultGid`). The root
folder has no row; its attributes are in `fs_root_attributes` once somebody changes them.

A replacement moves the change counter by two: the old row takes one step when it is replaced, and the new row the next. The
walkthroughs therefore show counters 1, 3, 5 or 2, 4, 6. NFS clients use the counter to see that a file changed.

### 4.7 Entries, folders, and listing order

An entry has a `parent_id`, a `name` of 1 to 255 bytes, a `kind` (1 file, 2 folder, 3 symbolic link, 4 structured value), and an
`object_id`. A unique index allows one live entry per name and folder. Observed after `PutObject` of `a/c`, `a0`, `a.txt`, and `a-b`, and
an NFS `MKDIR` of `made`:

| Parent | Name | Kind | Object |
|---|---|---|---|
| root | `a` | folder | O1 |
| root | `a-b` | file | O2 |
| root | `a.txt` | file | O3 |
| root | `a0` | file | O4 |
| root | `made` | folder | O5 |
| O1 | `c` | file | O6 |

S3 lists `a-b`, `a.txt`, `a/c`, `a0`, `made/`: byte order of the full keys. The column `sort_name`, which is the name with `/` added
for a folder, gives that order without sorting.

- **An implicit folder** exists because a key needed it, like `a` above. It has an entry and no row, is not a key of its own, and goes
  when an object protocol deletes the last key in it.
- **An explicit folder** was made by `MKDIR`, SMB, the filesystem API, or an empty object whose key ends in `/`. It has a row with the
  key `made/` and an empty extent, is listed, and stays until it is removed.
- When a file protocol removes the last name in an implicit folder, the folder stays and becomes explicit.

### 4.8 Finding an object by its name

A key is resolved one name at a time from the root. Each controller has an entry cache (`Files.EntryCacheEntries`); a miss is one query
that walks `entries` through its unique index. NFS and SMB name one thing in a known folder, which is one step.

### 4.9 Listing order

See [4.7](#47-entries-folders-and-listing-order).

### 4.10 Manifest records

A header describes an object that was written whole. For everything else, a record is added to `manifest_queue` in the transaction of the
change:

| Record | Written for | Content |
|---|---|---|
| `Object` | A piece list, a change of attributes, a new folder or empty file over a file protocol | The complete state: key, attributes, and all pieces |
| `Release` | An object that has records, when it is deleted or a whole write replaces its content | The object and the row that ended |
| `Purge` | An old row of such an object, when it is destroyed | The row and its counter |
| `Rename` | A file whose stored key changed | The object ID, the row, and the new key |
| `Links` | A change to the names of a file with several | All its names |

A whole write to a new key makes no record. A record is never a difference to an earlier one, so the last of each kind is enough.

Every controller moves queued records to **segments**, system extents of kind `ObjectManifest`, within
`Storage.StructuredSnapshotDelaySeconds` (5 seconds). After `Files.ManifestCheckpointEvery` (64) segments, a checkpoint describes the
whole container and the earlier segments are deleted.

### 4.11 What keeps an extent

An extent stays while a row needs it: a piece (`content_pieces`), a snapshot (`snapshot_entries`), a backup (`backup_extents`), a
multipart part (`multipart_parts.extent_id`), or a row that shares its file (`file_extent_id`). These are looked up when it matters.
There is no counter that could be wrong after a crash. An extent that a write or a rename replaced also stays while the manifest record of the
new content is queued ([8.5](#85-manifest-records-and-a-rebuild)). A capture of a snapshot or backup that is running keeps everything of its
container.

### 4.12 Compaction

Small writes leave many pieces. When nothing has written a file for `Files.WriteBackMaxAgeMs`, the compactor looks at each window of
the piece size. It rewrites a window that has more pieces than runs of data and whose pieces are smaller than 1 MiB on average. The
window becomes new pieces of one new extent; holes stay holes.

The commit applies only if the row it read is still current. It keeps the version, entity tag, times, and content, and moves the change
counter. It never touches old versions or snapshots. Each compaction is a `Compaction` [job](JOBS.md); the hourly `compaction-scan`
schedule finds files whose controller stopped before it compacted them.

An extent of which only a small part is still used is not rewritten for that reason alone. The unused bytes go when the last piece
that names the extent goes.

### 4.13 The write-back buffer

NFS `UNSTABLE` writes and SMB writes without write-through wait in the memory of the controller that took them, by object ID and offset.
A **flush** writes all waiting ranges of a file as one extent and commits them. It happens:

| Reason | The answer waits for it |
|---|---|
| NFS `COMMIT`, NFS `WRITE` with `FILE_SYNC` or `DATA_SYNC`, NFSv4 `CLOSE` | yes |
| SMB `FLUSH`, `CLOSE`, and writes with write-through (`FILE_WRITE_THROUGH`, or `WriteThroughAlways` of the share) | yes |
| The oldest waiting byte is older than `Files.WriteBackMaxAgeMs` (5 seconds) | no |
| The buffer holds more than `Files.WriteBackMaxBytes` (256 MiB) | new writes wait |

Until the flush, NFS and SMB clients of the same controller read the new bytes, and nobody else does. Two controllers that write one
file commit one after the other, each on top of what the other committed. For the same byte the later commit wins.

### 4.14 Memory mode

The same rules hold in process memory: objects, entries, piece lists, the write-back buffer, and compaction. The walkthroughs were
repeated there. `UNSTABLE` writes and SMB writes stay invisible to S3 until `COMMIT` and `FLUSH`, and every protocol reads back the same
bytes. There are no rows, shard files, manifest records, or policies, and a restart empties the node. Parts of a multipart upload are
copied together at completion.

### 4.15 Tables

```mermaid
erDiagram
    containers ||--o{ entries : "has names"
    entries }o--o| extents : "object_id"
    extents ||--o{ content_pieces : "version_row_id"
    content_pieces }o--|| extents : "extent_id"
    extents ||--o{ extent_shards : "stored as"
    snapshot_entries }o--o| extents : "holds"
    backup_extents }o--|| extents : "holds"
    multipart_parts }o--o| extents : "extent_id"
    extents }o--o| extents : "file_extent_id"
    containers ||--o{ manifest_queue : "waiting records"
```

---

## 5. How to read the walkthroughs

- **E1, E2** are extents with files of their own. **V1, V2** are rows whose content is a piece list, so they have no files. **O1, O2** are
  object IDs.
- The tables show the rows after the step. Rows being reclaimed are left out unless they matter.
- "E1 + 4096" in a piece means "from offset 4096 of E1".
- In the diagrams, "storage nodes" stands for all storage nodes that get a shard. The default policy makes three copies and answers a
  write when enough of them are on disk ([8.2](#82-the-policy-applies-to-every-extent)).
- Counters start at different numbers because creating a file over NFS also sets its attributes, which is a change of its own.

---

## 6. Writes

### 6.1 S3 PutObject

`PUT /bucket/reports/q4.pdf` with 1 MiB.

```mermaid
sequenceDiagram
    participant C as S3 client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: PUT reports/q4.pdf
    N->>P: Plan the shards of extent E1
    N->>S: Bytes of E1 as they arrive, three copies
    S-->>N: On disk
    N->>P: Commit row E1 and the entries reports and q4.pdf
    N-->>C: 200, entity tag is the MD5
```

| Row | Object | Key | State | Form | Size | Counter |
|---|---|---|---|---|---|---|
| E1 | O1 | `reports/q4.pdf` | Active | one extent | 1,048,576 | 1 |

Entries: (root, `reports`) is folder O2, and (O2, `q4.pdf`) is file O1. The folder is implicit and has no row. `extent_shards` has three
rows, one per copy, all `Durable`. There is no manifest record, because the header of E1 says everything.

**Overwrite.** A second `PutObject` adds row E2 with the same object ID and counter 3. E1 becomes `Deleting`, and then its row, shard
rows, and files go. A 2 KiB object and an empty object are stored the same way: one extent each, three shards.

### 6.2 S3 multipart upload

Parts of 5 MiB, 5 MiB, and 1 MiB.

```mermaid
sequenceDiagram
    participant C as S3 client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: CreateMultipartUpload
    loop each part
        C->>N: UploadPart
        N->>S: One data extent
        N->>P: Row in state Piece, row in multipart_parts with its checksums
        N-->>C: 200
    end
    C->>N: CompleteMultipartUpload
    N->>P: Commit version row and pieces, remove the part rows
    N-->>C: 200, entity tag ends in -3
```

| Version | Object | State | Form | Size | Counter | Entity tag |
|---|---|---|---|---|---|---|
| V1 | O1 | Active | piece list | 11,534,336 | 1 | `db6c8f0d889641e362b9db0b57187f91-3` |

| Piece | Bytes of the object | From | CRC-32C |
|---|---|---|---|
| 0 | 0, 4 MiB | E1 + 0 | yes |
| 1 | 4 MiB, 1 MiB | E1 + 4 MiB | yes |
| 2 | 5 MiB, 4 MiB | E2 + 0 | yes |
| 3 | 9 MiB, 1 MiB | E2 + 4 MiB | yes |
| 4 | 10 MiB, 1 MiB | E3 + 0 | yes |

Completion copies no bytes. An `Object` record with the five pieces is queued. A part made with `UploadPartCopy` is staged and copied
at completion instead ([STORAGE.md](STORAGE.md#file-data-path)).

### 6.3 REST, WebSocket, and MCP writes

3,000 bytes through each. All three use the path of S3 `PutObject`:

```mermaid
sequenceDiagram
    participant C as REST, WebSocket, or MCP client
    participant N as Controller
    participant S as Storage nodes
    participant P as PostgreSQL
    C->>N: PUT object, write message, or tool call
    N->>S: One extent
    S-->>N: On disk
    N->>P: Commit row and entry
    N-->>C: Answer
```

Each left one row in the form one extent, size 3,000, counter 1, with its MD5, and no manifest record.

### 6.4 RESP SET, SETRANGE, APPEND, and a hash

**`SET blob`** with 102,400 bytes makes one extent, E1, as in 6.1. **`SETRANGE blob 1000 HELLO`** then writes five bytes:

```mermaid
sequenceDiagram
    participant C as RESP client
    participant N as Controller
    participant S as Storage nodes
    participant P as PostgreSQL
    C->>N: SETRANGE blob 1000 HELLO
    N->>P: Read the current row
    N->>S: Extent E2, 5 bytes
    S-->>N: On disk
    N->>P: Commit V1 with three pieces, E1 leaves Active, queue an Object record
    N-->>C: 102400
```

| Piece of V1, counter 3 | Bytes | From | CRC-32C |
|---|---|---|---|
| 0 | 0, 1,000 | E1 + 0 | none |
| 1 | 1,000, 5 | E2 + 0 | yes |
| 2 | 1,005, 101,395 | E1 + 1,005 | none |

E1 is `Deleting` for a moment and then `Retained`, because pieces name it. **`APPEND blob tail`** adds piece 3, four bytes from a new
extent E3, and counter 5.

**Short strings.** `SET` and `APPEND` of a string of at most `Files.InlineMaxBytes` leave one extent: the value is written again whole
(size 11, counter 3, same object ID). The same holds for keys with an expiry or a metadata object, and inside `MULTI` and scripts
([STORAGE.md](STORAGE.md#file-data-path)).

**A hash.** `HSET user name Ada city London` makes a row with `value_type` 1, `member_count` 2, and `size_bytes` 17, and two rows in
`hash_fields`. The command is answered when these are committed.

```mermaid
sequenceDiagram
    participant C as RESP client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: HSET user name Ada city London
    N->>P: Commit row and two hash_fields rows
    N-->>C: 2
    Note over N,S: at most 5 seconds later by default
    N->>S: Extent in state Snapshot, the whole hash, 29 bytes
    N->>P: Commit its row
```

The header of that extent names the value it copies (`SourceExtentId`). A rebuild uses it, and reads never do.

### 6.5 NFS WRITE UNSTABLE, COMMIT, and FILE_SYNC

An NFSv3 client creates `data.bin`, sends four `UNSTABLE` writes of 16 KiB, and a `COMMIT`.

```mermaid
sequenceDiagram
    participant C as NFS client
    participant N as Controller
    participant S as Storage nodes
    participant P as PostgreSQL
    C->>N: CREATE data.bin
    N->>S: Empty extent E1
    N->>P: Commit row E1 and entry
    N-->>C: File handle
    loop four times
        C->>N: WRITE 16 KiB, UNSTABLE
        N-->>C: OK, UNSTABLE, write verifier
    end
    Note over N: 64 KiB wait in the buffer
    C->>N: COMMIT
    N->>S: Extent E2, 65,536 bytes
    S-->>N: On disk
    N->>P: Commit V1 with one piece, queue an Object record
    N-->>C: OK, write verifier
```

| After | Row | Counter | Pieces |
|---|---|---|---|
| `CREATE` | E1, one extent, size 0 | 2 | |
| Four writes | unchanged. NFS on this controller reads the new bytes, S3 does not see them | 2 | |
| `COMMIT` | V1, piece list, size 65,536 | 4 | 0, 65,536 from E2, with CRC-32C |

E2 has three copies of 66,567 bytes each. The queue has `Object` records for counters 2 and 4, and a `Purge` for the row that was
replaced.

**`FILE_SYNC`.** A write of 512 bytes at offset 4,096 is committed before its answer:

| Piece of V2, counter 6 | Bytes | From | CRC-32C |
|---|---|---|---|
| 0 | 0, 4,096 | E2 + 0 | none |
| 1 | 4,096, 512 | E3 + 0 | yes |
| 2 | 4,608, 60,928 | E2 + 4,608 | none |

The two parts of the old piece lost their checksum until compaction. `DATA_SYNC` is treated like `FILE_SYNC`. A `COMMIT` for a range
commits everything that waits for the file.

### 6.6 SMB WRITE, FLUSH, and CLOSE

A client creates `plan.docx`, writes 16 KiB, sends `FLUSH`, writes 32 KiB more, and closes.

```mermaid
sequenceDiagram
    participant C as SMB client
    participant N as Controller
    participant S as Storage nodes
    participant P as PostgreSQL
    C->>N: CREATE plan.docx
    N->>P: Commit row E1, size 0
    N-->>C: Handle
    C->>N: WRITE 16 KiB
    N-->>C: OK, the bytes are in memory
    C->>N: FLUSH
    N->>S: Extent E2, 16 KiB
    N->>P: Commit V1 with one piece
    N-->>C: OK
    C->>N: WRITE 32 KiB
    N-->>C: OK, the bytes are in memory
    C->>N: CLOSE
    N->>S: Extent E3, 32 KiB
    N->>P: Commit V2 with two pieces
    N-->>C: OK
```

| After | Row | Counter | Pieces |
|---|---|---|---|
| `CREATE`, `WRITE` | E1, one extent, size 0 | 1 | |
| `FLUSH` | V1, size 16,384 | 3 | 0, 16,384 from E2 |
| `WRITE`, `CLOSE` | V2, size 49,152 | 5 | 0, 16,384 from E2, and 16,384, 32,768 from E3 |

A write through a handle opened with `FILE_WRITE_THROUGH` was visible to S3 as soon as it was answered.

### 6.7 A small file that grows

1,000 bytes are written over NFS and committed, then 9,000 more.

```mermaid
sequenceDiagram
    participant C as NFS client
    participant N as Controller
    participant S as Storage nodes
    participant P as PostgreSQL
    C->>N: WRITE 1,000 bytes, COMMIT
    N->>S: Extent E1
    N->>P: Commit V1, one piece
    C->>N: WRITE 9,000 bytes at 1,000, COMMIT
    N->>S: Extent E2
    N->>P: Commit V2, two pieces
```

V1 (counter 4) has the piece 0, 1,000 from E1. V2 (counter 6) keeps it and adds 1,000, 9,000 from E2. Nothing is stored inline, and
passing 4 KiB changes nothing: no byte is written twice.

### 6.8 Truncate and a hole

`disk.img` is one extent of 65,536 bytes, written over S3.

```mermaid
sequenceDiagram
    participant C as NFS client
    participant N as Controller
    participant S as Storage nodes
    participant P as PostgreSQL
    C->>N: SETATTR size 40,000
    N->>P: Commit V1, one piece over E1
    C->>N: SETATTR size 100,000
    N->>P: Commit V2, same piece, larger size
    C->>N: WRITE 3 bytes at 200,000, FILE_SYNC
    N->>S: Extent E2, 3 bytes
    N->>P: Commit V3, two pieces
```

| Row | Size | Counter | Pieces |
|---|---|---|---|
| V1 | 40,000 | 3 | 0, 40,000 from E1 |
| V2 | 100,000 | 5 | 0, 40,000 from E1 |
| V3 | 200,003 | 9 | 0, 40,000 from E1, and 200,000, 3 from E2 |

Bytes 40,000 to 199,999 read as zeros, never as the old content. A size change commits at once and drops waiting writes beyond the new
end. Between V2 and V3 the walkthrough repeated the truncate to 100,000 to show that, which is why the counter moves by four. E1 stays
whole on disk while a piece names it.

Clients cannot punch a hole into existing data at present: NFSv4.2 `DEALLOCATE` is answered `NFS4ERR_NOTSUPP`, and SMB
`FSCTL_SET_ZERO_DATA` is refused.

### 6.9 Rename of a file and of a folder

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    C->>N: RENAME drafts to final
    N->>P: One transaction: change the folder's entry, add a Rename job
    N-->>C: OK, every protocol sees the new names
    Note over N,P: in the background
    N->>P: Job: write the new keys into the rows below, in batches
```

- **A file.** `a.txt` to `b.txt`: its entry changes, and the row takes the key `b.txt` in the same transaction. Row, extent, and
  counter stay. A `Rename` record is queued.
- **A folder** with three files. Only the entry (root, `drafts`) becomes (root, `final`), with the same object ID O2. The entries of
  the files name O2 as their parent, so they do not change. The rows of the files keep their stored key `drafts/0.txt` until the
  `Rename` job has written `final/0.txt`. [STORAGE.md](STORAGE.md#folder-renames-and-rename-jobs) says who waits for the job (few do).

No rename writes an extent.

### 6.10 Hard link

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    C->>N: LINK one to two
    N->>P: Add entry two for O1, nlink 2, queue a Links record
    N-->>C: OK
    C->>N: S3 PutObject two
    N->>P: Commit a new row for O1
    N-->>C: 200, both names read the new bytes
    C->>N: REMOVE one
    N->>P: Remove the entry, the row takes key two, nlink 1
    N-->>C: OK
```

There is one row for both names. Its stored key is one of them, and when that name is removed the row takes another. The `Links`
record holds both names.

### 6.11 CopyObject and server-side copy

`source` is one extent E1 of 204,800 bytes.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: S3 CopyObject or SMB copychunk
    alt same container
        N->>P: Commit a row with one piece over E1
    else another container
        N->>S: Read E1, write a new extent
        N->>P: Commit a row for it
    end
    N-->>C: OK
```

| Row | Object | Counter | Pieces | Entity tag |
|---|---|---|---|---|
| `s3-copy` | O2 | 1 | 0, 204,800 from E1 | The MD5 of the source |
| `smb-copy` | O3 | 3 | 0, 204,800 from E1 | Object ID and counter |

A write to a copy leaves the source as it is. After a delete of the source, E1 is `Retained` for the copies. `CopyObject` copies the
bytes also within a container when it has to calculate a checksum over them ([STORAGE.md](STORAGE.md#file-data-path)).

NFSv4.2 `COPY` and `CLONE` are answered `NFS4ERR_NOTSUPP` ([NFS.md](NFS.md)). The Linux client then copies by reading and writing, and
`cp --reflink=always` fails.

### 6.12 Delete

The name and the row's `Active` state go in one transaction, and the answer follows. The rows and files of the extents are removed after
that, when nothing needs them ([8.7](#87-when-bytes-are-removed)). In a versioned container a delete adds a `DeleteMarker` and frees
nothing.

#### 6.12.1 Delete while a client has the file open

```mermaid
sequenceDiagram
    participant A as SMB client with a handle
    participant B as S3 client
    participant N as Controller
    participant P as PostgreSQL
    B->>N: DELETE held
    N->>P: Remove the name, row to Unlinked, add a row to fs_deferred_deletes
    N-->>B: 204
    A->>N: READ through the handle
    N-->>A: The content
    A->>N: CLOSE
    N->>P: Free the object
```

After the delete, S3 answers 404 and the handle still reads. The last close frees the object. When the controller that has the handle
stops, a `DeferredDelete` job frees it after the lease.

---

## 7. Reads

Every read finds the version row, then opens its content the same way for every protocol:

```mermaid
flowchart LR
    r["Read of a range"] --> n["Name to object ID to version row"]
    n --> f{"Form"}
    f -->|"one extent"| e["Read the range from one shard set"]
    f -->|"piece list"| p["Each piece that meets the range, in order"]
    f -->|"inline"| i["From the row"]
    p --> h["Holes are zeros"]
    p --> e
```

A file of 307,200 bytes, written over S3 and then changed in three places, had seven pieces over four extents. All reads below returned
the same bytes.

### 7.1 S3 and REST

A whole `GetObject` reads the seven pieces in order. A `Range` that crosses three of them reads only those parts. REST does the same.
`ListObjectsV2` reads entries and rows and no storage. With a delimiter, folders are common prefixes. HTTP reads can also be answered
by the object cache, which checks the row in PostgreSQL before each hit.

### 7.2 RESP

`GET` and `GETRANGE` return the same bytes from the same pieces. Structured values are read from their tables.

### 7.3 NFS READ and READDIR

`READ` lays the waiting writes of this controller over the committed content. `READDIRPLUS` gives name, size, and the object ID as
the file number. Its cookie is the number of the entry, so a listing can go on after names were removed.

### 7.4 SMB READ and QUERY_DIRECTORY

`READ` is as for NFS. `QUERY_DIRECTORY` gives the size and the object ID as the file ID.

### 7.5 Holes

A range without a piece is filled with zeros by the controller and costs no storage request.

### 7.6 A fragmented file before and after compaction

A file of 1 MiB received 20 separate `FILE_SYNC` writes.

| | Pieces | Extents | Counter | Entity tag |
|---|---|---|---|---|
| Before | 40 | 21 | 41 | `00000000000001cd0000000000000029-0` |
| After | 1 | 1 | 43 | the same |

A whole read before compaction makes 40 storage requests, one after another, and one after it. Content, version, and times stay the
same. The new piece has a CRC-32C again. The 20 small extents went at the next `extent-cleanup`, and the original extent after them.

### 7.7 Reads during a concurrent write

```mermaid
sequenceDiagram
    participant R as Reader
    participant N as Controller
    participant W as Writer
    R->>N: GET, starts reading E1
    W->>N: PUT the same key
    N-->>W: 200, the current row is E2, E1 is Deleting
    R->>N: goes on reading
    N-->>R: The rest of E1
    Note over N: then E1 is removed
```

A read gets one version from beginning to end. A read that starts after the commit gets the new one. With
`Cluster.DeleteCoordinationMode` `Cluster`, a read of more than `Cluster.LeaseFreeReadMaxBytes` (256 KiB) has a row in
`extent_read_leases`, which holds the files back on every controller. With `Local`, a lock in the process does that.

Object protocol reads do not wait for file clients: they return the last committed content of a file that is being written.

### 7.8 Reads of a snapshot and of an old version

One SMB open, two edits with a `FLUSH` each, and a close, on a 102,400-byte object in a versioned container:

| Row | State | Pieces |
|---|---|---|
| E1 | Noncurrent | one extent |
| V1 | Active | 0, 3 from E2; 3, 47 from E1; 50, 3 from E3; 53, 102,347 from E1 |

One save adds one version, whatever the number of flushes. A read with the old version ID opens E1. A read from a snapshot finds the row
in `snapshot_entries` and opens it like any other ([9](#9-worked-example), step 5).

---

## 8. Protection

### 8.1 Checksums

| Checksum | Over | Made | Checked |
|---|---|---|---|
| CRC-32C of each shard chunk | 1 MiB of a shard | When the shard is written | At every read of the chunk, by scrub, and by repair |
| SHA-256 of the shard's metadata | Head, checksums, trailer | When the shard is written | When the shard is opened, and by scrub |
| SHA-256 and MD5 of the extent | All bytes of the extent | While the bytes arrive | Kept in the row and the trailer. Whole-content values are what S3 clients compare |
| CRC-32C of a piece | The bytes of one piece | At the commit | When a read or compaction takes the whole piece |

Scrub runs on the storage nodes, which know shards and not pieces. A read of a part of a piece, or of a piece without a CRC-32C, is
covered by the chunk checksums. When a shard is wrong, the read goes on with another one, so the client gets the right bytes.

### 8.2 The policy applies to every extent

A policy belongs to a container and covers every extent in it: whole objects, data extents of small edits, parts, storage copies of
structured values, and manifest segments. Observed with erasure coding 2+1:

| Extent | Kept as |
|---|---|
| E1, 3,145,728 bytes | 2 data shards and 1 parity shard: files of 2,098,293, 2,098,293, and 1,049,713 bytes |
| E2, 10,000 bytes, a small edit of the same file | 2 whole copies, files of 11,040 bytes |
| Manifest segment | Copies, under the same policy |

An extent below `SmallObjectReplicationBelowBytes` (1 MiB) is copied, with one copy more than there are parity shards, so it survives the
same number of losses. With the default of three copies, a write is answered when two are on disk (`MinWriteShards`).

### 8.3 Scrub and repair

Every storage node reads all its shards once in `Scrub.IntervalHours` (168) and reports what is wrong. Reads report damage at once.
Repair writes a new shard from the good ones, as the next generation of the shard, and the old file goes. Details are in
[STORAGE.md](STORAGE.md#integrity-checks).

### 8.4 What is durable when a write is answered

"Durable" means on the disks of enough storage nodes and committed in PostgreSQL.

| Write | Durable when answered | A crash of the controller before that can lose |
|---|---|---|
| S3, REST, WebSocket, MCP, RESP strings | yes | The request, which was not answered |
| Hash, list, and other structured commands | In PostgreSQL. The storage copy follows within seconds | The request |
| NFS `WRITE` `UNSTABLE` | no | The bytes. The client sees a new write verifier and sends them again |
| NFS `COMMIT`, `WRITE` with `FILE_SYNC` or `DATA_SYNC` | yes | The request |
| SMB `WRITE` | no | Up to `Files.WriteBackMaxAgeMs` of answered writes. SMB clients do not send them again |
| SMB `FLUSH`, `CLOSE`, write-through | yes | The request |

PostgreSQL has to be set up for durability itself, with `synchronous_commit` on and a standby if the loss of its machine matters.

### 8.5 Manifest records and a rebuild

When the database is lost, `POST /v1.0/admin/rehydrate` with `Rebuild` fills an empty one from the storage nodes. It reads the extent
headers and then the manifest segments. For each object the newer of the two, by change counter, wins. After a real loss in
the test setup, whole files, edited files, hard links, files in a renamed folder, and old versions came back with content, object IDs, and
times, and a deleted file stayed deleted.

**What can be missing.** Records that were still in the queue: changes of about the last 5 seconds
(`Storage.StructuredSnapshotDelaySeconds`), longer when the storage nodes could not be written. A file changed in that time comes back
with its content before the change. This is so because the extents of the earlier content are marked as replaced only after the record
that replaces them is in a segment, and they are not removed before that, also when a write or a copy replaced all of the content.

**A file saved under another name.** Many editors and `rsync` write a temporary file and rename it over the old one. The new file is
another object, so the old one has no record that says it was replaced. In the transaction of the rename, `manifest_waits` gets a row
that names the old version, the new object, and the transaction that queued the record. The old extents stay until that record and the last
queued record of the new content are in segments. If the database is lost before that, the old file comes back under its name.
A write or a copy that replaces content adds such a row too. It also covers extents that were written for another file, which a copy names and
which was deleted since. A plain delete adds none, and ends the wait for the file that it deletes. The rows of a container go when it is deleted.

**Known limit.** A structured value, such as a hash, that is replaced by renaming a string or a file over it does not wait. Its storage
copy is removed at once.

| Written | Comes back from |
|---|---|
| Whole object | Its header, complete as soon as the write was answered |
| Piece list, attributes, names, folders | The last record in a segment |
| Structured value | Its last storage copy |
| Snapshot | Its own manifest, which has the pieces of every file in it. The report names what could not be given back |
| Locks, opens, waiting writes | Never. Clients open and lock again |

### 8.6 Shared extents: snapshots, versions, copies, and backups

| Holder | What it holds |
|---|---|
| Snapshot | `snapshot_entries` names the version row. Nothing is copied. When the live file changes, that row becomes `Retained` |
| Old version | The row stays, as `Noncurrent`, with its pieces |
| Copy in the same container | A piece names the extent of the source |
| Backup in the catalog | `backup_extents` names each extent. Exports are copies ([BACKUPS.md](BACKUPS.md)) |
| Restore in place of an object that was one extent | The new row shares the file of the snapshot (`file_extent_id`) and has no shards of its own |
| Restore in place of a piece list | A new extent with the content, copied ([9](#9-worked-example), step 7) |
| Clone of a container, copy to another container | Nothing. They are full copies |

One extent can serve many holders, so losing it affects all of them. Snapshots and versions protect against changes and deletes. Copies
and erasure coding protect against losing disks.

### 8.7 When bytes are removed

```mermaid
flowchart TB
    a["A row leaves Active, or a piece list goes"] --> b{"Does a piece, snapshot, backup,<br/>part, or shared file need the extent?"}
    b -->|"yes"| c["Keep it: Retained or Piece"]
    c --> d["extent-cleanup looks again later"]
    d --> b
    b -->|"no"| w{"Is a manifest record of what<br/>replaced it still queued?"}
    w -->|"yes"| d
    w -->|"no"| e["Wait for readers"]
    e --> f["Remove the row and tell the storage nodes"]
    f --> g["Shard files are deleted"]
```

The question about the queue is answered by `manifest_waits` ([8.5](#85-manifest-records-and-a-rebuild)). The database adds a last guard: a foreign key refuses to remove an
extent that a piece names. A storage node that is down gets its deletes when it returns.

### 8.8 Failure scenarios

"Observed" means it was made to happen on the running node for this document.

| What happens | Result | Shown by |
|---|---|---|
| **Controller stops** with `UNSTABLE` data | Observed: committed bytes stay, waiting bytes are gone, and the write verifier is another one | Suite `FsData`. [tests/files/failover](../tests/files/failover/README.md) for locks and clients of two controllers |
| **Controller stops in the middle of a write** | The write was not answered. Its row is `Pending` or absent, no reader sees it, and its shards are cleaned up | Suites `DistributedStorage`, `ShardGarbage` |
| **A storage node stops**, three copies | Observed: reads and writes go on. A write is answered with two shards `Durable` and one `Missing`; the third was written a second after the node came back | `Repair` cases `Degraded`, `LostCopies`, `Returned` |
| **One copy is damaged** | Observed: every read is right. The damage is found when a read uses that copy, or by scrub | `Repair` case `Corrupt`, `StorageNode` case `Scrub` |
| **Two of three copies are damaged** | Observed: every read is right, and both copies were replaced within a second of the read that found them | `DistributedStorage` case `Damage` |
| **More shards lost than the policy allows** | The object cannot be read, `503`, and the health lists it. Other objects go on. A file with a piece in that extent is affected in that piece | `Repair` case `Lost` |
| **Power fails during a write** on a storage node | A shard counts only when it was flushed. Half a file is not taken for a shard | `ShardJournal` cases `PowerFailure`, `Torn` |
| **The database is lost** | Observed: rebuilt as in [8.5](#85-manifest-records-and-a-rebuild) | Suites `ManifestRehydration`, `LinkManifest`, `DistributedRehydration` |
| **A file is deleted while open** | Observed: the handle goes on reading | Suite `FsUnlink` |
| **A source of a copy is deleted** | Observed: the copy goes on reading | Suite `ContentReference` |

---

## 9. Worked example

One file, `plan.txt`, 6 MiB, through its life. O1 is its object ID all the time.

```mermaid
sequenceDiagram
    participant NFS as NFS client
    participant SMB as SMB client
    participant S3 as S3 client
    participant N as Controller
    NFS->>N: 1. 24 UNSTABLE writes, COMMIT
    SMB->>N: 2. WRITE 4 KiB at 1 MiB, CLOSE
    S3->>N: 3. GetObject
    S3->>N: 4. Snapshot over REST
    NFS->>N: 5. Eight FILE_SYNC writes of 4 KiB
    Note over N: 6. Compaction
    S3->>N: 7. Restore the key from the snapshot over REST
```

**1. Written over NFS.** One commit, one extent of 6 MiB. The pieces are cut at the piece size.

| Row | State | Counter | Pieces |
|---|---|---|---|
| V1 | Active | 4 | 0, 4,194,304 from E1 + 0; 4,194,304, 2,097,152 from E1 + 4,194,304 |
| E1 | Piece | | 6,291,456 bytes |

Protected by: three copies of E1, the row in PostgreSQL, and a few seconds later the `Object` record in a segment.

**2. Edited over SMB.** 4,096 bytes at offset 1,048,576.

| Row | State | Counter | Pieces |
|---|---|---|---|
| V2 | Active | 6 | 0, 1,048,576 from E1 + 0 |
| | | | 1,048,576, 4,096 from E2 + 0 |
| | | | 1,052,672, 3,141,632 from E1 + 1,052,672 |
| | | | 4,194,304, 2,097,152 from E1 + 4,194,304 |
| E1, E2 | Piece | | 6,291,456 and 4,096 bytes |

V1 is removed. The edit wrote 4 KiB. From E1, 4 KiB are no longer used and stay on disk.

**3. Read over S3.** `GetObject` returns the four pieces as one body. The entity tag ends in `0000000000000006-0`, the counter of V2.

**4. Snapshot.** `snapshot_entries` gets a row that names V2. No extent is written.

**5. Overwritten in part over NFS.** Eight writes of 4,096 bytes, with gaps of 4,096, from offset 2,097,152.

| Row | State | Counter | Pieces |
|---|---|---|---|
| V3 | Active | 22 | 20 pieces over E1 to E10 |
| V2 | Retained, held by the snapshot | 7 | The four pieces of step 2 |
| E1 to E10 | Piece | | 6,291,456 bytes, and nine of 4,096 |

E3 to E10 are the new writes. The snapshot reads the content of step 2.

**6. Compacted.** The first window of 4 MiB had 19 pieces, so it was written again. The second had one piece and stays.

| Row | State | Counter | Pieces |
|---|---|---|---|
| V4 | Active | 24 | 0, 4,194,304 from E11 + 0; 4,194,304, 2,097,152 from E1 + 4,194,304 |
| V2 | Retained | 7 | The four pieces of step 2 |
| E1, E2, E11 | Piece | | 6,291,456, 4,096, and 4,194,304 bytes |

E3 to E10 are removed. E1 and E2 stay for the snapshot, and E1 also for the second window. The entity tag is still that of counter 22,
because the content did not change.

**7. Restored from the snapshot.** The answer is `{"KeysRestored": 1, "BytesRestored": 6291456, "Succeeded": true}`.

| Row | State | Form | Counter | Entity tag |
|---|---|---|---|---|
| E12 | Active | one extent, 6,291,456 bytes | 26 | That of step 2, ends in `0000000000000006-0` |
| V2 | Retained | piece list | 7 | the same |
| E1, E2 | Piece | | | |

The content was copied into one new extent. V4 and E11 are removed. V2, E1, and E2 go when the snapshot is deleted.

---

## 10. What each operation costs

Bytes are per copy; multiply by the copies of the policy, or by (data + parity) / data.

| Operation | Bytes written to storage | Rows in PostgreSQL |
|---|---|---|
| Whole write of N bytes | N | One version row, one shard row per shard, the entries that are missing |
| Commit of N changed bytes in a file with K pieces | N | One version row, one data extent row, its shard rows, about K + 2 pieces, one manifest record |
| Truncate, growth, copy within a container | 0 | One version row and its pieces, one manifest record |
| Rename of a file | 0 | One entry, one row, one manifest record |
| Rename of a folder with M files | 0 | One entry at once, M rows in the background |
| Hard link | 0 | One entry, one manifest record |
| Snapshot | 0, except storage copies of structured values and its manifest | One row per object |
| Compaction of a window | At most the piece size | As a commit |

Every commit writes the whole piece list again, so many small commits to one large file cost more each until compaction. Buffered writes
avoid that: 24 `UNSTABLE` writes and one `COMMIT` in the example were one commit.

---

## Appendix: the design questions and their answers

The first draft of this document asked 29 questions (OQ1 to OQ29), which [archive/FILE_PROTOCOLS_PLAN.md](../archive/FILE_PROTOCOLS_PLAN.md) and
comments in the code refer to. This is what was built.

| | Question | Built |
|---|---|---|
| OQ1 | Name of the piece size setting | `Files.PieceBytes`, and `PieceBytes` of a container |
| OQ2 | ID of the root folder | One per container, from the object ID sequence |
| OQ3 | Keep `object_key` | Kept, and kept true: a rename writes it, at once or by a job |
| OQ4 | A state for data extents | `Piece` |
| OQ5 | A new row for every content change | Yes, with its own piece list |
| OQ6 | Entity tag of a piece list | Object ID and change counter, 16 hexadecimal digits each, and `-0` |
| OQ7 | Piece boundaries and checksums | As proposed, except that neighboring pieces are not merged at a commit |
| OQ8 | Inline content for every object | Not in use: the form exists, and no protocol writes it |
| OQ9 | Fields of the extent header | Object ID, role, and attributes were added. The change counter is the field `Version`, which older headers have too |
| OQ10 | Implicit and explicit folders | As proposed ([4.7](#47-entries-folders-and-listing-order)) |
| OQ11 | Manifest records | Queue and segments as proposed. Records hold the complete state, and a checkpoint is made per container after 64 segments |
| OQ12 | When to compact | More pieces than runs of data, and an average below 1 MiB. How much of an extent is used is not looked at |
| OQ13 | When file writes become visible | At the latest at `COMMIT`, `FLUSH`, or close, and earlier when age or pressure flushes them |
| OQ14 | Write sessions and versions | One version from open to close; for NFSv3, until 5 seconds without a write |
| OQ15 | Delete markers, renames, and links with versions | See [VERSIONING.md](VERSIONING.md) |
| OQ16 | Sharing between containers | None: copies between containers write bytes |
| OQ17 | Multipart parts | Data extents, except in Memory mode and for `UploadPartCopy` |
| OQ18 | NFS stability | `DATA_SYNC` is `FILE_SYNC`; `COMMIT` covers the whole file |
| OQ19 | SMB `CLOSE` | Commits before it answers |
| OQ20 | Truncate | Commits at once and drops waiting writes beyond the end |
| OQ21 | How `CopyObject` shares | With a piece over the source's extent. The MD5 is kept |
| OQ22 | Checksum of inline content | Not in use, see OQ8 |
| OQ23 | Joining reads of nearby pieces | Not built: each piece is one storage request |
| OQ24 | NFS `READDIR` cookie | The number of the entry |
| OQ25 | Do object reads recall delegations | No. They return committed content |
| OQ26 | Where piece checksums are checked | In the controller, when a whole piece is read |
| OQ27 | Folders and links in snapshots | Recorded, see [SNAPSHOTS.md](SNAPSHOTS.md) |
| OQ28 | Clones | Full copies |
| OQ29 | Is a file stored alike over NFS and S3 | No. S3 makes one extent as the row itself. A file protocol makes a piece list, with one extent for each flush |

---

## See also

- [ARCHITECTURE.md](ARCHITECTURE.md): the parts of a deployment and how requests flow
- [STORAGE.md](STORAGE.md): storage nodes, policies, repair, settings, and the file data path
- [NFS.md](NFS.md), [SMB.md](SMB.md), [S3_API.md](S3_API.md), [RESP_API.md](RESP_API.md): the protocols
- [SNAPSHOTS.md](SNAPSHOTS.md), [VERSIONING.md](VERSIONING.md), [BACKUPS.md](BACKUPS.md): what holds extents
- [JOBS.md](JOBS.md): compaction, rename, and the schedules
- [tests/files/storage-layout](../tests/files/storage-layout/README.md): the script that repeats the walkthroughs
