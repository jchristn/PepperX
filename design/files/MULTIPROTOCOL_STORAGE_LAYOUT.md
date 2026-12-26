# PepperX multiprotocol storage layout

**Status: target design, first draft (2026-12-23).** This document describes how PepperX will store, read back, and
protect data once [FILE_PROTOCOLS_PLAN.md](../../FILE_PROTOCOLS_PLAN.md) items FP1 to FP4 ship. It is plan item FP26.
Nothing in it is built yet, except where a sentence says "today". It lives in `design/files/` until the code it
describes ships; then it moves to `docs/MULTIPROTOCOL_STORAGE_LAYOUT.md` and is kept true to the code at every
milestone, like `docs/ARCHITECTURE.md`. FP0.3 reviews it.

It is written for everyone who touches PepperX storage: operators who need to know what survives what, developers who
build the model, and reviewers who have to find what is wrong with it. The order follows that: concepts and diagrams
first, then walkthroughs of every write and read at the level of rows and extents, then data protection and failure
scenarios, then one worked example end to end.

Where the plan does not say how something works, this draft chooses the simplest design consistent with it and marks
the choice with **Open for FP0.3 review:** and a number. Every such choice is collected in [Open questions](#open-questions).

Terms that already exist (controller, storage node, volume, extent, shard, protection policy) mean what
[docs/STORAGE.md](../../docs/STORAGE.md) says they mean. Snapshots, backups, and versions are described in
[docs/SNAPSHOTS.md](../../docs/SNAPSHOTS.md), [docs/BACKUPS.md](../../docs/BACKUPS.md), and
[docs/VERSIONING.md](../../docs/VERSIONING.md); this document covers only what changes for them.

---

## Contents

- [1. The model in one page](#1-the-model-in-one-page)
- [2. Terms](#2-terms)
- [3. Where each piece of state lives](#3-where-each-piece-of-state-lives)
- [4. The model in detail](#4-the-model-in-detail)
  - [4.1 Objects and object IDs](#41-objects-and-object-ids)
  - [4.2 Version rows](#42-version-rows)
  - [4.3 Content forms: inline, single extent, piece list](#43-content-forms-inline-single-extent-piece-list)
  - [4.4 Pieces](#44-pieces)
  - [4.5 Extents and their headers](#45-extents-and-their-headers)
  - [4.6 Attributes](#46-attributes)
  - [4.7 The entry tree](#47-the-entry-tree)
  - [4.8 Path resolution](#48-path-resolution)
  - [4.9 Listing order](#49-listing-order)
  - [4.10 Manifest records and checkpoints](#410-manifest-records-and-checkpoints)
  - [4.11 Reference accounting](#411-reference-accounting)
  - [4.12 Compaction](#412-compaction)
  - [4.13 The write-back buffer](#413-the-write-back-buffer)
  - [4.14 Memory mode](#414-memory-mode)
  - [4.15 Schema summary](#415-schema-summary)
- [5. How the walkthroughs are written](#5-how-the-walkthroughs-are-written)
- [6. Writes](#6-writes)
  - [6.1 S3 PutObject](#61-s3-putobject)
  - [6.2 S3 multipart upload and completion](#62-s3-multipart-upload-and-completion)
  - [6.3 REST, WebSocket, and MCP writes](#63-rest-websocket-and-mcp-writes)
  - [6.4 RESP SET, SETRANGE, APPEND, and a hash](#64-resp-set-setrange-append-and-a-hash)
  - [6.5 NFS WRITE UNSTABLE, COMMIT, and FILE_SYNC](#65-nfs-write-unstable-commit-and-file_sync)
  - [6.6 SMB WRITE, FLUSH, and close](#66-smb-write-flush-and-close)
  - [6.7 A small inline file that grows past the limit](#67-a-small-inline-file-that-grows-past-the-limit)
  - [6.8 Truncate and a hole](#68-truncate-and-a-hole)
  - [6.9 Rename of a file and of a directory](#69-rename-of-a-file-and-of-a-directory)
  - [6.10 Hard link](#610-hard-link)
  - [6.11 CopyObject and server-side copy](#611-copyobject-and-server-side-copy)
  - [6.12 Delete](#612-delete)
    - [6.12.1 Unlink while open (as built)](#6121-unlink-while-open-as-built)
- [7. Reads](#7-reads)
  - [7.1 Whole and ranged reads over S3 and REST](#71-whole-and-ranged-reads-over-s3-and-rest)
  - [7.2 RESP GET and GETRANGE](#72-resp-get-and-getrange)
  - [7.3 NFS READ and READDIR](#73-nfs-read-and-readdir)
  - [7.4 SMB READ and QUERY_DIRECTORY](#74-smb-read-and-query_directory)
  - [7.5 S3 ListObjectsV2 with and without a delimiter](#75-s3-listobjectsv2-with-and-without-a-delimiter)
  - [7.6 A fragmented file before and after compaction](#76-a-fragmented-file-before-and-after-compaction)
  - [7.7 Reads during a concurrent write](#77-reads-during-a-concurrent-write)
  - [7.8 Reads of a snapshot and of an old version](#78-reads-of-a-snapshot-and-of-an-old-version)
- [8. Data protection](#8-data-protection)
  - [8.1 Checksums and where they are verified](#81-checksums-and-where-they-are-verified)
  - [8.2 Protection policies on every extent](#82-protection-policies-on-every-extent)
  - [8.3 Scrub and repair](#83-scrub-and-repair)
  - [8.4 What is durable at each acknowledgment](#84-what-is-durable-at-each-acknowledgment)
  - [8.5 Manifest records and rehydration](#85-manifest-records-and-rehydration)
  - [8.6 Snapshots, versions, clones, and backups as shared references](#86-snapshots-versions-clones-and-backups-as-shared-references)
  - [8.7 Reclaim safety](#87-reclaim-safety)
  - [8.8 Failure scenarios](#88-failure-scenarios)
- [9. Worked example: one file through every protocol](#9-worked-example-one-file-through-every-protocol)
- [10. What costs what](#10-what-costs-what)
- [Open questions](#open-questions)
- [See also](#see-also)

---

## 1. The model in one page

PepperX has one way to store content, whatever protocol wrote it and whatever protocol reads it. A file written over NFS
and an object written over S3 are the same kind of thing, stored in the same tables and the same extents.

Four ideas carry the whole design.

1. **Objects are identified by an ID, never by a name.** Every object (a file, a directory, a symlink, a structured
   value) gets an object ID when it is created. Content, attributes, versions, labels, tags, and locks hang off it. The
   ID survives renames and is never reused. It is the NFS fileid and the SMB file ID.
2. **Names are a tree of entries.** An entry is one row: "in directory P, the name N refers to object O". A key such as
   `a/b/c.txt` is the chain of entries `a`, `b`, `c.txt` from the container's root. No row stores the full key, so a
   rename of a file or of a directory with a million files beneath it changes one row.
3. **Content is a list of pieces over immutable extents.** A piece says "bytes X to Y of this object are bytes A to B
   of that extent". A whole-object write (S3 `PutObject`, RESP `SET`) writes one extent, as today. A partial write
   (NFS `WRITE`, SMB `WRITE`, RESP `SETRANGE`) writes only the new bytes as a new extent and commits a new piece list
   that points at them and at the untouched ranges of the old extents. Extents are never changed in place.
4. **PostgreSQL is authoritative, and storage nodes can rebuild it.** Every read and write resolves through
   PostgreSQL. Storage nodes keep every extent with a self-describing header, and manifest records of every change
   that a header cannot describe, so a lost database can be rebuilt, with a documented bound on what the rebuild loses.

Three content forms keep the common cases as cheap as they are today:

| Form | Used when | The bytes are in |
|---|---|---|
| Inline | The content is at most `Files.InlineMaxBytes` (4 KiB) | The object's database row |
| Single extent | The content is exactly one whole extent, written whole | That one extent, named by the row as today |
| Piece list | Anything else | Several extents, named by piece rows |

An object written before 0.7.0 is in the single-extent form, so no data moves on upgrade.

---

## 2. Terms

| Term | Meaning |
|---|---|
| Object | A file, directory, symlink, or structured value. Identified by its object ID |
| Object ID | A 64-bit integer allocated from one PostgreSQL sequence when the object is created. Never reused, never changed |
| Entry | One row of the entry tree: `(container_id, parent_id, name) -> object_id`, with a kind. A hard link is a second entry for the same object |
| Key | The S3, REST, RESP, WebSocket, and MCP name of an object: the names of its entries from the root, joined by `/`. Built, never stored in a row |
| Version row | One row of the `extents` table that is a version of an object: its attributes, its content form, and its content. Today every row of `extents` is one |
| Data extent | An extent that holds bytes some piece list points at but is not itself a version of any object: the output of a partial write, an uploaded part, or compaction. A row of `extents` in state `Piece` |
| Extent | An immutable stored byte string with a self-describing header, kept as shards on storage nodes. Both a single-extent version row and a data extent name one |
| Shard | One file on a volume: a whole copy of an extent, or one data or parity shard of it |
| Shard chunk | The unit of a shard that carries its own CRC32C: the protection policy's `ChunkBytes`, 1 MiB by default |
| Piece | One row of `content_pieces`: a byte range of an extent placed at an offset of an object version |
| Piece list | The ordered pieces of one version row. Gaps between pieces are holes and read as zeros |
| Piece size | `Files.DefaultChunkBytes`, chosen per container at creation (4 MiB by default). New extents are described by pieces of at most this length, and compaction works in windows of this length |
| Inline content | Bytes stored in the version row's `inline_content` column |
| Change counter | A per-object integer incremented by every data or metadata change; the NFSv4 change attribute and, for piece lists, the ETag source |
| Manifest record | A description of one committed change, written to the storage nodes so that a rebuild can reproduce it |
| Checkpoint | A manifest record that describes an object completely, so a rebuild does not need its earlier records |
| Manifest segment | A system extent holding a batch of manifest records for one container |
| Write-back buffer | Per-controller memory holding NFS and SMB writes that are acknowledged but not yet committed |
| Commit | The PostgreSQL transaction that makes a change visible. Nothing is visible before it, everything is after it |
| Reference | A row that keeps an extent from being reclaimed: a piece, a snapshot entry, a backup, a multipart part, a row sharing a file |

**Two meanings of "chunk".** The protection policy's `ChunkBytes` (1 MiB) is the checksum unit inside a shard. The
plan's `Files.DefaultChunkBytes` (4 MiB) is the piece size. They are unrelated. This document says "shard chunk" and
"piece size" to keep them apart. **Open for FP0.3 review (OQ1):** rename the setting to `Files.PieceBytes` before it ships,
so the two never meet in one sentence of an error message or a dashboard.

---

## 3. Where each piece of state lives

```mermaid
flowchart LR
    subgraph PG["PostgreSQL: authoritative"]
        direction TB
        ctr["containers<br/>root_object_id, piece size, name case,<br/>policy, versioning"]
        ent["entries<br/>(parent_id, name) to object_id, kind"]
        ver["extents: version rows<br/>object_id, attributes, change counter,<br/>content form, inline bytes"]
        pcs["content_pieces<br/>version row, range, extent, CRC32C"]
        dat["extents: data extents<br/>state Piece"]
        shd["extent_shards<br/>where every shard is"]
        refs["references<br/>snapshot_entries, backup_extents,<br/>multipart_parts, file_extent_id"]
        mq["manifest_queue<br/>changes not yet in a segment"]
        fsst["fs_locks, fs_share_reservations,<br/>fs_opens, caching grants"]
    end
    subgraph CM["Controller memory: per controller"]
        direction TB
        ec["entry cache<br/>(parent_id, name) to object_id"]
        wb["write-back buffer<br/>dirty ranges by object ID"]
        rc["read cache<br/>by extent ID and range"]
        wv["NFS write verifier<br/>boot instance ID"]
    end
    subgraph SN["Storage nodes"]
        direction TB
        sf["shard files<br/>extent header and payload,<br/>CRC32C per shard chunk, SHA-256"]
        ms["manifest segments<br/>system extents"]
        om["container manifests, snapshot manifests,<br/>backup exports"]
    end
    ent --> ver
    ver -->|"single extent"| shd
    ver --> pcs
    pcs --> dat
    pcs -->|"ranges of earlier versions"| ver
    dat --> shd
    shd --> sf
    mq -->|"manifest writer, within seconds"| ms
    ec -.->|"invalidated by ObjectEventBus"| ent
    wb -->|"flush, then commit"| sf
    rc -.->|"keyed by immutable extent ID, never stale"| sf
```

| State | Durable mode | Memory mode | Lost when |
|---|---|---|---|
| Containers, entries, version rows, attributes, piece lists, inline content | PostgreSQL | Process memory | Durable: PostgreSQL is lost; then rebuilt, see [8.5](#85-manifest-records-and-rehydration) |
| Extent bytes (single extents, data extents, parts) | Shards on storage nodes, under the container's protection policy | Process memory | More shards are lost than the policy tolerates |
| Where each shard is | `extent_shards` in PostgreSQL | Not needed | Rebuilt from the storage nodes' inventories |
| Manifest records not yet written | `manifest_queue` in PostgreSQL | Not kept | PostgreSQL is lost before the writer runs |
| Manifest segments | System extents on storage nodes, default policy | Not kept | As any extent |
| Locks, share reservations, opens, delegations, leases | PostgreSQL, with a lease per owning controller | Process memory | Released after the owner stops renewing; clients reclaim in the grace period |
| Write-back buffer | Controller memory | Process memory | The controller stops. NFS clients resend; SMB data written since the last flush is lost, see [8.4](#84-what-is-durable-at-each-acknowledgment) |
| Entry cache, read cache | Controller memory | Process memory | Nothing is lost: both are rebuilt from PostgreSQL and the extents |
| Structured values | PostgreSQL member rows, snapshot extents | Process memory | Unchanged from today |

---

## 4. The model in detail

### 4.1 Objects and object IDs

An object ID is a `bigint` from the PostgreSQL sequence `object_id_seq`, allocated when the object is created and never
reused, even after the object is deleted. Every version row carries it. An object written before 0.7.0 gets one in the
migration, together with default attributes; no data moves.

The container's root directory is an object too. **Open for FP0.3 review (OQ2):** the plan says "the container root has a
fixed ID". This draft reads that as fixed for the life of the container: the root's ID is allocated from the same
sequence when the container is created and stored in `containers.root_object_id`. Object IDs are then unique across
the whole node cluster, which keeps every index and every reference a single column. A constant root ID (the same
number in every container) would make object IDs unique only per container.

NFS filehandles are derived from the container ID and the object ID and signed with `Nfs.FileHandleSecret`, so they
stay valid across controllers, restarts, and renames. The SMB file ID is the object ID.

### 4.2 Version rows

Version rows stay in the `extents` table, the table every object version is in today. FP1.1 adds columns; it does not
add a second table, so every existing query, index, trigger, and reference keeps working on the same rows.

| Column | Today | Target |
|---|---|---|
| `id` | Extent ID (`ext_...`), also the shard location | Unchanged. A version row in inline or piece-list form has an `ext_` ID but no file of its own |
| `container_id` | Container | Unchanged |
| `object_key` | The full key; unique among `Active` rows | No longer the identity, see OQ3 |
| `object_id` | | New. The object this row is a version of |
| `state` | `Active`, `Pending`, `Deleting`, `Retained`, `Snapshot`, `Noncurrent`, `DeleteMarker` | Adds `Piece` for data extents (OQ4) |
| `value_type` | String or a structured type | Adds `Directory` and `Symlink` |
| `content_form` | | New: `Extent`, `Inline`, `Pieces`, or `None` (directories) |
| `size_bytes` | Payload size | Logical size of the content, holes included |
| `sha256`, `md5` | Of the payload | Of the whole content when known: set by whole writes and copies, cleared by partial writes |
| `etag` | Multipart ETag | Unchanged |
| `storage_location`, `file_extent_id` | The file, or the row whose file this row shares | Unchanged, used by the single-extent form |
| `inline_content` | | New, `bytea`, at most `Files.InlineMaxBytes` |
| `mode`, `uid`, `gid`, `nlink`, `atime_utc`, `mtime_utc`, `ctime_utc`, `birth_utc`, `change_counter`, `dos_attributes` | | New. See [4.6](#46-attributes) |
| `version_id`, `version_seq`, `is_delete_marker`, `noncurrent_since_utc` | Versioning | Unchanged |

The unique index on the key, `ux_extents_active_key (container_id, object_key) WHERE state = 'Active'`, is replaced by
`ux_extents_active_object (object_id) WHERE state = 'Active'`: an object has at most one current version row.

**Open for FP0.3 review (OQ3):** the plan says no object row stores its full key, and FP3.1 drops the key as the
object's identity. This draft keeps the `object_key` column but stops treating it as meaningful: it holds the key the
row was written under, for diagnostics only, and nothing resolves through it. Dropping the column instead is cleaner but
touches the search change-log triggers, `ix_extents_scan`, and every query that selects it. Either choice is
consistent with the plan; the review should pick one.

As built: the column stays and stays meaningful. A rename gives the moved object's own rows their new key in its
transaction, and the stored keys under a moved folder are rewritten by a rename job, with readers covered meanwhile
([6.9](#69-rename-of-a-file-and-of-a-directory), F25).

**Every commit that changes content writes a new version row.** A commit never edits the piece list or inline bytes of
an existing row. It inserts a replacement row for the same object, with the new content, and moves the old row out of
`Active` in the same transaction: to `Noncurrent` when the commit starts a new version in a versioned container, and
otherwise to `Deleting`, where the reclaimer keeps it as `Retained` if a snapshot, backup, or another piece still
references it. This is exactly what an overwrite does today, and it is what keeps snapshots, backups, and in-flight
readers correct without any new mechanism. The cost is that a commit copies the object's piece rows: a commit to an
object with 200 pieces inserts about 200 rows. Compaction keeps piece counts low. **Open for FP0.3 review (OQ5):** the
alternative, editing piece rows in place when no snapshot, backup, or capture references the row, saves those inserts
but needs its own reader protection. This draft takes copy-on-write everywhere because it reuses what exists.

Attribute-only changes (`chmod`, `chown`, `touch`, `nlink`, labels, tags) update the current version row in place, as
`UpdateMetadataAsync` does for metadata today. Snapshot entries and backup exports copy metadata at capture, so an
in-place attribute change never alters them.

### 4.3 Content forms: inline, single extent, piece list

```mermaid
flowchart TB
    start(["A commit produces new content"])
    q1{"Size at most<br/>Files.InlineMaxBytes?"}
    q2{"Exactly one whole extent<br/>from offset 0, no holes?"}
    inline["Inline<br/>bytes in inline_content<br/>no extent, no piece rows"]
    single["Single extent<br/>storage_location or file_extent_id<br/>no piece rows"]
    pieces["Piece list<br/>content_pieces rows"]
    start --> q1
    q1 -->|"yes"| inline
    q1 -->|"no"| q2
    q2 -->|"yes"| single
    q2 -->|"no"| pieces
```

| Form | ETag | Whole-content SHA-256 and MD5 | Reads | Protected by |
|---|---|---|---|---|
| Inline | MD5 of the content | Yes | From the row; no storage request | PostgreSQL only, see OQ8 |
| Single extent | MD5, or the multipart ETag | Yes | One extent, as today | The container's protection policy |
| Piece list | The multipart ETag if the object was assembled by one, else the MD5 if it is known, else the change-counter ETag | Only if the whole content was written or copied at once | One storage request per run of pieces from the same extent | The policy, on every extent a piece names |

The rule is applied at every commit, so content can move between forms:

- An inline file that grows past 4 KiB is written out as one extent holding the whole content and becomes single extent
  ([6.7](#67-a-small-inline-file-that-grows-past-the-limit)).
- A single-extent file that is partially written becomes a piece list whose first pieces point at the old extent
  ([6.5](#65-nfs-write-unstable-commit-and-file_sync)).
- A piece-list file truncated to 4 KiB or less becomes inline again: the commit reads the remaining bytes (at most
  4 KiB) and stores them in the row.
- A piece-list file rewritten whole (an S3 `PutObject`, a RESP `SET`, a file-protocol flush that covers every byte)
  becomes single extent.

**The change-counter ETag.** S3 and HTTP clients need an ETag that changes whenever the content does. For a piece list
without a known MD5, it is computed, not stored: the object ID and the change counter, each as 16 hex digits, followed by
`-0`, for example `"00000000000003ea0000000000000005-0"`. The dash tells S3 clients not to treat it as an MD5, as they do
for multipart ETags. **Open for FP0.3 review (OQ6):** the format. Compaction does not change content, so it does not
change the change counter or the ETag.

Structured values (hashes, lists, sets, sorted sets, streams, JSON documents) keep their own form: member rows in
PostgreSQL, snapshot extents for rebuilds. Their version rows get an object ID, attributes, and an entry, and nothing
else changes (F12).

### 4.4 Pieces

```sql
CREATE TABLE content_pieces (
    version_row_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
    piece_index    integer     NOT NULL,
    object_offset  bigint      NOT NULL,
    length         bigint      NOT NULL,
    extent_id      varchar(64) NOT NULL REFERENCES extents(id) ON DELETE RESTRICT,
    extent_offset  bigint      NOT NULL,
    crc32c         integer,
    PRIMARY KEY (version_row_id, piece_index)
);
CREATE UNIQUE INDEX ux_content_pieces_offset ON content_pieces (version_row_id, object_offset);
CREATE INDEX ix_content_pieces_extent ON content_pieces (extent_id);
```

- Pieces are ordered by `object_offset` and never overlap. A gap between two pieces, or between the last piece and
  `size_bytes`, is a hole and reads as zeros.
- `extent_id` names any row of `extents` that has a file: a data extent (state `Piece`), or the row of an earlier
  version whose single extent still holds the untouched bytes (that row is then `Retained`, held by the piece).
- `ON DELETE CASCADE` from the version row: destroying a version row drops its pieces, which may release extents in turn.
- `ON DELETE RESTRICT` to the extent: the database refuses to drop an extent a piece still names, whatever the
  application does.
- `ix_content_pieces_extent` serves the reference check; `ux_content_pieces_offset` serves ranged reads, which fetch
  only the pieces that overlap the range.

**Piece boundaries and checksums.**

- A new extent (a flush, a `SETRANGE`, an uploaded part, a compaction window) is described by pieces of at most the piece
  size, and each gets a CRC32C computed as its bytes arrive, before they reach a storage node.
- When an object in the single-extent form is first partially written, its old extent is split only where the new bytes
  land: a 5 GiB file with 4 KiB written in the middle becomes three pieces, not 1,280. Those pieces have no CRC32C of their
  own (`crc32c` is null), because computing one would mean reading the old bytes. The old extent's SHA-256 and shard
  chunk CRCs still protect them.
- A piece that a later write splits or a truncate trims loses its CRC32C for the same reason, until compaction rewrites it.

**Open for FP0.3 review (OQ7):** CRC32C as the piece checksum (hardware accelerated, the same algorithm the shards use),
minimal splitting on first materialization, and null checksums on split pieces. The plan describes whole-object
writes as covered "in `Files.DefaultChunkBytes` ranges"; this draft keeps that as the logical view and stores rows
only where content differs, because the rows would carry no information the extent does not.

### 4.5 Extents and their headers

Extents keep the PXE1 format: a prefix, a JSON `ExtentHeader`, the payload, a SHA-256 of the payload, and a closing
magic. Storage nodes keep them as shards with a CRC32C per shard chunk, a SHA-256 of each shard body, and a checksum of
the shard's metadata (`ShardFile`), exactly as today.

`ExtentHeader` gains four additive fields, so headers written before 0.7.0 still read:

| Field | Meaning |
|---|---|
| `ObjectId` | The object this extent was written for |
| `Role` | `Object` for a single-extent version (the default, and what every older header means) or `Piece` for a data extent |
| `ChangeCounter` | The object's change counter at the commit that wrote this extent |
| `Posix` | Mode, uid, gid, and times at that commit |

The header's existing `Key` stays: it is the key the extent was written under, used only by a rebuild as a fallback for an
object that has no manifest record ([8.5](#85-manifest-records-and-rehydration)). After a rename it is stale, and that
is expected: a rename never rewrites an extent.

A data extent's header has `Role` `Piece`, its container, its object ID, and the object offset its bytes were written
at. A rebuild never turns a `Piece` extent into an object by itself; only a manifest record can place it. A controller
older than 0.7.0 would read a `Piece` header as an ordinary string, which is why multi-piece content stays off until
every controller and storage node understands it (FP1.7).

**Open for FP0.3 review (OQ9):** the header fields, and keeping `Key` as the key at write.

### 4.6 Attributes

Every object has POSIX attributes on its current version row:

| Attribute | Set by | Default for objects written without attributes (S3, REST, RESP, WebSockets, MCP) |
|---|---|---|
| `mode` | `chmod`, NFS `SETATTR`, SMB (read-only bit) | `Files.DefaultFileMode` 0644, `Files.DefaultDirectoryMode` 0755 |
| `uid`, `gid` | `chown`, Warden identity on create | `Files.DefaultUid`, `Files.DefaultGid` (0, 0) |
| `nlink` | Entries pointing at the object | 1 (directories: 2 plus subdirectories) |
| `atime_utc`, `mtime_utc`, `ctime_utc`, `birth_utc` | Reads (if enabled), writes, attribute changes, creation | All equal to the write time |
| `change_counter` | Every data or metadata change | 1 at creation |
| `dos_attributes` | SMB | Archive |

The attributes are readable and settable on the object surfaces too (FP1.6, FP4.7). A directory is an object with these
attributes and `content_form` `None`. A symlink is an object whose inline content is its target.

The container's root folder has an object ID (`containers.root_object_id`) but no version row: its key would be empty, which
F15 refuses. Its attributes live in `fs_root_attributes (container_id PK, mode, uid, gid, dos_attributes, accessed_utc,
modified_utc, changed_utc, change_counter)` (FP3.12, migration 32), a row created the first time they change; a null column
is the container's default (default folder mode, owner, and group; the container's creation time). Creating, linking,
removing, or renaming a name directly in the root sets its `modified_utc` and `changed_utc` and counts a change, as for any
folder, so NFS and SMB clients revalidate a cached listing of the root. Memory mode keeps the same fields on the container.
Snapshots, clones, backups, and a rebuild from the storage nodes do not carry them yet: a restored or rebuilt root has its
defaults.

### 4.7 The entry tree

```sql
CREATE TABLE entries (
    entry_id       bigint      PRIMARY KEY DEFAULT nextval('entry_id_seq'),
    container_id   varchar(64) NOT NULL,
    parent_id      bigint      NOT NULL,        -- object ID of the directory, or the container's root_object_id
    name           bytea       NOT NULL,        -- one path component, 1 to 255 bytes, no '/' and no NUL
    kind           smallint    NOT NULL,        -- 1 File, 2 Directory, 3 Symlink, 4 Structured
    is_marker      boolean     NOT NULL DEFAULT false,  -- a marker entry a versioned container leaves (6.12)
    object_id      bigint      NOT NULL,
    sort_name      bytea       GENERATED ALWAYS AS (CASE WHEN kind = 2 THEN name || '\x2f'::bytea ELSE name END) STORED,
    folded_name    bytea,                       -- case-insensitive containers only (F14)
    symlink_target bytea,                       -- kind 3 only
    created_utc    timestamptz NOT NULL DEFAULT now(),
    CHECK (kind BETWEEN 1 AND 4)
);
CREATE UNIQUE INDEX ux_entries_live   ON entries (container_id, parent_id, name) WHERE NOT is_marker;
CREATE UNIQUE INDEX ux_entries_marker ON entries (container_id, parent_id, name, (kind = 2)) WHERE is_marker;
CREATE INDEX        ix_entries_order  ON entries (container_id, parent_id, sort_name);
CREATE INDEX        ix_entries_object ON entries (object_id, entry_id);
CREATE UNIQUE INDEX ux_entries_folded ON entries (container_id, parent_id, folded_name) WHERE folded_name IS NOT NULL AND NOT is_marker;
```

The kind numbers are `PostgresqlNamespaceSchema.KindFile` (1), `KindDirectory` (2), `KindSymlink` (3), and
`KindStructured` (4). A delete marker is not a kind: it is the `is_marker` flag on an entry of the kind the name had,
because the keys `a` and `a/` are different S3 keys and each can have a history under the same name.

- One name in one directory refers to one object. Two entries for the same object are a hard link; `nlink` counts them.
  A directory has exactly one entry.
- `sort_name` is the name with `/` appended for a directory, which gives listings S3 byte order ([4.9](#49-listing-order)).
  A name can never contain `/`, so the appended byte can never collide.
- `ix_entries_object` finds an object's entries: to build its key for an event, to count links, and to walk a
  directory's ancestors in the rename cycle check.
- A case-insensitive container fills `folded_name` and its unique index refuses two names that differ only in case, on
  every protocol (F14).
- `entry_id` is the NFS `READDIR` cookie ([7.3](#73-nfs-read-and-readdir)).
- Marker entries (`is_marker` true) are what a versioned container leaves under a name that was deleted
  ([6.12](#612-delete)). They are never listed as live names and never block a new live name.

**Implicit and explicit directories.** Writing `a/b/c.txt` over S3 when `a` does not exist creates the directories `a`
and `a/b` as objects with entries, because a file needs a parent. S3 clients do not expect those directories to appear
as objects of their own, and they do not today: a listing of a bucket filled by an S3 sync client shows only the files.
So a directory created that way has an entry but no `extents` row of its own (no key `dir/`), and never appears as a
key in an object listing; it is removed again when an object-protocol delete leaves it empty, as S3 "folders" vanish. A directory created by `mkdir`, by SMB, by
the filesystem API, or by an S3 `PutObject` of a zero-byte key ending in `/` is explicit: it is listed as `dir/` with
size 0, as such keys are today, and it stays until it is removed. When a file protocol removes the last entry of an
implicit directory, the directory becomes explicit instead of vanishing, so a file client never sees its directory
disappear from under it (built in both modes, FP19). **Open for FP0.3 review (OQ10):** the explicit flag, and where implicit directories go away.
Without something like it, either listings of buckets filled by S3 clients change (every parent directory appears as a key) or empty
directories created over NFS are invisible over S3.

### 4.8 Path resolution

A key is resolved one component at a time from the root.

**Warm:** each controller keeps an entry cache keyed by `(container_id, parent_id, name)`. A hit costs a dictionary
lookup per component. The cache is invalidated through `ObjectEventBus` whenever an entry changes on any controller.

**Cold:** one query resolves the whole path, one indexed probe of `ux_entries_live` per component:

```sql
WITH RECURSIVE walk (depth, object_id, kind) AS (
    SELECT 0, c.root_object_id, 2::smallint FROM containers c WHERE c.id = @cid
  UNION ALL
    SELECT w.depth + 1, e.object_id, e.kind
    FROM walk w
    JOIN entries e ON e.container_id = @cid AND e.parent_id = w.object_id AND e.name = (@parts::bytea[])[w.depth + 1]
        AND NOT e.is_marker
    WHERE w.depth < cardinality(@parts::bytea[])
)
SELECT w.depth, w.object_id, w.kind, v.*
FROM walk w LEFT JOIN extents v ON v.object_id = w.object_id AND v.state = 'Active'
ORDER BY w.depth DESC LIMIT 1;
```

A result whose depth is less than the number of components is a miss (`404 NoSuchKey`), and the deepest directory found
is returned for creates. The query also returns the current version row, so a cold S3 `GetObject` is one query, as it is
today, but a recursive one. H-F8 measures the difference on keys 1, 8, and 32 components deep.

NFS and SMB never resolve whole paths: `LOOKUP`, `OPEN`, and `CREATE` name one component in a known directory, which is
one cache lookup or one probe.

### 4.9 Listing order

S3 lists keys in byte order of the full key. The entry tree gives that order with one rule: **siblings sort by name,
except that a directory sorts as its name followed by `/`**. The `sort_name` column is exactly that.

Why the rule is needed: `/` is byte `0x2F`, and some bytes that may appear in names sort before it (`-` is `0x2D`, `.` is
`0x2E`). Take a root with the directory `a` (holding `c`) and the files `a-b`, `a.txt`, and `a0`:

| Sibling | Sorts as | Bytes after `a` |
|---|---|---|
| file `a-b` | `a-b` | `2D` |
| file `a.txt` | `a.txt` | `2E` |
| directory `a` | `a/` | `2F` |
| file `a0` | `a0` | `30` |

A depth-first walk in that order yields `a-b`, `a.txt`, `a/c`, `a0`, which is the byte order of the full keys. Sorting the
directory as plain `a` would yield `a/c` first, which is wrong.

### 4.10 Manifest records and checkpoints

PostgreSQL holds every object row, its attributes, and its piece list. The storage nodes must hold enough to rebuild
them. For a single-extent object written whole, the extent header already says everything, as it does today. For
everything else, a manifest record says it.

**What writes a record.** Every commit except a whole write in the single-extent form, whose header is its record:

| Change | Record carries |
|---|---|
| A piece-list commit (partial write, truncate, hole, copy, compaction) | The object's attributes, its entries as `(parent_id, name)`, and the changed pieces |
| An inline commit | The attributes, the entries, and the inline bytes |
| Create, mkdir, symlink, hard link, rename, remove | The entries changed, and the attributes |
| A current file row takes another key in its container (rename, move, RESP `RENAME`, a rename job's rewrite) | A `Rename` record: object ID, container, version row, change counter, and the new key in base64; one per object and transaction, queued by trigger `trg_extents_manifest_rename` |
| Setattr | The attributes |
| Delete of the last entry | A tombstone, so a rebuild does not bring the object back |

Every `Files.ManifestCheckpointEvery` (64) records of an object, and when a file is closed, the record is a checkpoint
instead: the object's full description (attributes, every entry, the whole piece list or inline content). A rebuild
needs only an object's last checkpoint and the records after it.

**How records reach the storage nodes.** The commit inserts the record into `manifest_queue` in the same transaction, so a
record exists exactly when the change does. A manifest writer on every controller drains the queue per container into
**manifest segments**: system extents (`system_extents.kind = 'ObjectManifest'`, scope the container ID, name the segment
number) under the default protection policy, written within `Storage.StructuredSnapshotDelaySeconds` (5 s) of the
commit. Deleting the queue rows and recording the segment happen in one transaction after the segment is durable. If a
controller dies first, another controller's writer drains the rows; this is how dirty structured values are handled
today.

**Retiring segments.** A segment can be deleted once every object it mentions has a checkpoint in a later segment, or has
been deleted. To keep the number of segments bounded, the writer forces checkpoints of the objects that hold the oldest
segments, oldest first.

**What it costs.** One extra row insert per commit (not per whole write); one segment write per container per few seconds
of activity, amortized over every change in it; and the inline bytes of small files are written twice, once to
PostgreSQL and once to a segment.

**Open for FP0.3 review (OQ11):** the queue table, segments as the unit of storage, reusing
`Storage.StructuredSnapshotDelaySeconds` as the bound, records for namespace and attribute changes (the plan names only
piece-list changes, but without them a rebuild undoes every rename), and forced checkpoints for retirement.

As built (FP3.12), a rebuild gives each object the key of its last `Rename` record and counts it in
`RehydrationReport.ManifestRenamesApplied`, beside `ManifestVersionsRestored`. An object whose recorded key another object
holds keeps its key and is reported as drift.

As built (FP4.10), a `Links` record carries every name of an object that has, or had, more than one. It is queued by deferred
triggers in the transaction that changes the names, under a lock per object that is held to the commit, so the last record of an
object always has all of its names. A checkpoint has one for each hard-linked file, and an `Object` record for each file whose key
changed. A rebuild reads the records twice: before the scan of the extent headers, for the key each version row has now, and after
it. New segments are numbered above those in storage after a rebuild.

### 4.11 Reference accounting

An extent is reclaimed only when nothing references it. Today the reference check is the predicate in
`ExtentReferenceQueries.Referenced`: a backup lists the extent (`backup_extents`), a snapshot holds it
(`snapshot_entries`), a restored row shares its file (`extents.file_extent_id`), or a capture of its container is
running. Each is an indexed `EXISTS`, never a stored count, so nothing can drift after a crash.

The target adds two terms:

```sql
OR EXISTS (SELECT 1 FROM content_pieces pr WHERE pr.extent_id = @id)
OR EXISTS (SELECT 1 FROM multipart_parts mr WHERE mr.extent_id = @id)
```

and the capture term covers data extents too, because they carry their container ID.

Everything else stays: a row is reclaimed under its row lock (`FOR UPDATE`); an extent no longer live but referenced is
kept as `Retained`; destroying a row drops its own references (pieces by `CASCADE`), and the extents those released are
reclaimed in turn, in the same pass (the reclaimer's chain); shards are released by the `pepperx_extents_gone` trigger in
the transaction that deletes the row; files are destroyed after read leases drain. A data extent in state `Piece` is
treated exactly like a `Retained` row: invisible to reads and listings, kept while referenced, reclaimed by the
janitor's retained scan when its last reference goes.

**Open for FP0.3 review (OQ4):** a new state `Piece` for data extents. Reusing `Retained` would work with no change to
the reclaimer, but would make "retained" mean two things in the storage health and in support conversations.

### 4.12 Compaction

Many small writes leave many small pieces over many extents. A read then makes many storage requests, and extents that
are only partly referenced keep their dead bytes. The compactor fixes both, in the background, within
`Files.CompactionMaxBytesPerSecond` (64 MiB/s per controller).

- **What it rewrites.** It works on the current version of an object, in windows of the piece size aligned to the start
  of the object (`[0, 4 MiB)`, `[4 MiB, 8 MiB)`, and so on). A window covered by more than two pieces is rewritten as one
  new extent holding that window's data (one extent per contiguous run if the window has holes; holes stay holes). A
  window is also rewritten when the extents its pieces name are less than half referenced across all their referrers,
  which is what frees the dead bytes a truncate or an overwrite leaves in a large extent.
- **When.** A commit that leaves an object over either threshold queues it. The compactor takes objects that have had no
  commit for `Files.WriteBackMaxAgeMs`, so it does not fight an active writer.
- **How it commits.** It reads the windows and writes the new extents without holding any lock, then takes the object's
  advisory lock, checks that the change counter is the one it read, and commits a replacement version row with the new
  piece list, the same `version_id`, and the same change counter. If the counter moved, it discards its extents (they are
  reclaimed as abandoned intents) and tries again later.
- **What it never does.** Change content, change the ETag, create a version, or touch a noncurrent version or a
  snapshot. A snapshot that holds the pre-compaction version row keeps its extents, so compacting a snapshotted file
  temporarily holds both layouts.

The cost is write amplification: folding a 4 KiB edit into a 4 MiB window writes 4 MiB. That is the price of reading the
window from one extent afterwards. **Open for FP0.3 review (OQ12):** the window rule, the two thresholds, and the queue.
FP2's acceptance ("1 GiB written in 4 KiB sequential writes costs at most 1.05 GiB of extent writes after compaction")
holds for buffered writes, which coalesce in the write-back buffer; 4 KiB `FILE_SYNC` writes each become an extent and
are rewritten once by compaction, about 2 GiB in all.

### 4.13 The write-back buffer

NFS `WRITE` with `UNSTABLE` and SMB `WRITE` without write-through land in a per-controller buffer keyed by object ID and
offset. Overlapping writes to the same range replace each other in memory. The buffer is bounded by
`Files.WriteBackMaxBytes` (256 MiB) per controller.

A **flush** writes an object's dirty ranges as one new extent (pieces cut at the piece size, each with its CRC32C) and
commits, in one transaction under the object's advisory lock, a replacement version row whose piece list is the current
committed list with the flushed ranges laid over it, plus the new size, times, and change counter. If the dirty ranges
cover every byte of the file, the extent is written as the new version row itself, in the single-extent form, so a file
written start to finish over NFS is stored exactly as the same bytes written by S3 `PutObject`. **Open for FP0.3 review
(OQ29):** that holds only when the whole file fits in one flush; a file larger than `Files.WriteBackMaxBytes`, or written
more slowly than `Files.WriteBackMaxAgeMs`, lands as several extents, and `ProtocolParitySuite` should say so.

A flush happens:

| Trigger | Waits for the flush before replying |
|---|---|
| NFS `COMMIT` | Yes |
| NFS `WRITE` with `FILE_SYNC` or `DATA_SYNC` | Yes |
| SMB `FLUSH`; SMB `WRITE` with write-through | Yes |
| SMB `CLOSE`; NFSv4 `CLOSE` | Yes |
| The buffer is over `Files.WriteBackMaxBytes` | No reply is waiting; writers are slowed until it is under |
| An object's oldest dirty byte is older than `Files.WriteBackMaxAgeMs` (5 s) | No reply is waiting |

**Visibility.** F16 says file-protocol writes become visible to the object protocols at NFS `COMMIT` or close and SMB
`FLUSH` or close. The plan's file data path also says every flush commits, including the pressure and age flushes. This
draft follows the data path: every flush commits, so a write becomes visible **at the latest** at `COMMIT`, `FLUSH`, or
close, and earlier when the buffer forces a flush. Keeping pressure flushes invisible would need staged, uncommitted
extents with their own janitor rules, and would give SMB writes no durability at all until the client flushes.
**Open for FP0.3 review (OQ13):** F16 read as an upper bound.

**Versions.** In a versioned container, one save should add one version (F16), not one per flush. A **write session**
starts with the first flush of an object that has no session and ends when the last NFSv4 open or SMB handle on it closes,
or, for NFSv3 (which has no open or close), after `Files.WriteBackMaxAgeMs` with no write. The first commit of a session
creates a new version (the old row becomes `Noncurrent`); later commits in the session replace the current row with the
same `version_id` (the replaced row becomes `Deleting`, or `Retained` if referenced). **Open for FP0.3 review (OQ14):**
the session rule.

**Two controllers, one object.** Their buffers are independent. Commits serialize on the object's advisory lock, and
each re-reads the committed piece list under the lock and lays its own ranges over it, so the later commit wins where
ranges overlap and no acknowledged byte of either is lost. Byte-range locks and delegations (FP5, FP13) are what
applications use to avoid overlapping writes in the first place.

**Read-your-writes.** An NFS or SMB read on the controller that holds dirty data for the object overlays it on the
committed content. A read on any other controller, and every object-protocol read, sees only committed content.

### 4.14 Memory mode

Memory nodes (F6) hold the same structures in process memory: entries, version rows with attributes and content forms,
piece lists over in-memory extents, under the container gate and key stripes, counted against
`Storage.Memory.MaxMemoryBytes`. The write-back buffer, flushes, compaction, and reference accounting work the same way.
There is no manifest queue, no manifest segment, and no rebuild: a restart empties the node, as it does today. Locks and
caching grants are in memory on the one node.

### 4.15 Schema summary

```mermaid
erDiagram
    containers ||--o{ entries : "root_object_id, parent_id"
    entries }o--|| extents : "object_id (current version row)"
    extents ||--o{ content_pieces : "version_row_id, CASCADE"
    content_pieces }o--|| extents : "extent_id, RESTRICT"
    extents ||--o{ extent_shards : "shards"
    snapshot_entries }o--o| extents : "extent_id, RESTRICT"
    backup_extents }o--|| extents : "extent_id, RESTRICT"
    multipart_parts }o--o| extents : "extent_id, RESTRICT"
    extents }o--o| extents : "file_extent_id, RESTRICT"
    containers ||--o{ manifest_queue : "pending records"
```

| Table | New or changed | Purpose |
|---|---|---|
| `containers` | `root_object_id`, `piece_bytes`, `name_case` | Root of the entry tree; F3 and F14, fixed at creation |
| `extents` | Columns in [4.2](#42-version-rows); state `Piece`; value types `Directory`, `Symlink` | Version rows and data extents |
| `entries` | New | The namespace |
| `content_pieces` | New | Piece lists |
| `manifest_queue` | New | Records not yet in a segment |
| `multipart_parts` | `extent_id`, `piece_crc32c integer[]` | A part is an extent a completion can reference |
| `snapshot_entries` | Rows for directories and for every hard-link name | Snapshots capture the tree |
| `key_renames` | New (F20) | Keys renamed by the 0.7.0 migration |
| `storage_jobs` (generic columns), `job_schedules`, `fs_rename_prefixes` | Changed and new (F27, F25, migration 29) | Jobs of every kind (folder rename jobs that rewrite stored keys under a moved folder among them), recurring schedules, and the old prefixes readers check until a container's rename jobs are done ([6.9](#69-rename-of-a-file-and-of-a-directory)) |
| `fs_locks`, `fs_share_reservations`, `fs_opens`, caching grants | New (FP5, FP13) | File protocol state |
| `object_id_seq`, `entry_id_seq` | New sequences | Never reset; a rebuild sets them past the highest value it restores |

---

## 5. How the walkthroughs are written

Each walkthrough has a sequence diagram and a table of the rows and extents each step produces. The participants are:

| Participant | Is |
|---|---|
| C | The client |
| N | The controller that serves the client |
| B | N's write-back buffer |
| P | PostgreSQL |
| S | The storage nodes holding the extent's shards (three copies by default) |

Rows are shown with the columns that matter for the step. IDs are written short in tables and given in full once:

| Short | Full | What |
|---|---|---|
| `ctr_P` | `ctr_mz3a0a00_Pj7Rk2Lw9Qd` | Container `projects`, unversioned, default policy (3 copies, shard chunk 1 MiB), piece size 4 MiB, inline limit 4 KiB, case-sensitive |
| root | object 1000 | `containers.root_object_id` of `projects` |

Every extent written to storage nodes means: an intent row in state `Pending` is inserted first, naming where the
shards will go; each chosen storage node writes a temporary file, renames it into place, and flushes it; and the commit
turns the intent into its final state. That is today's write protocol and the walkthroughs do not repeat it. Sizes are
in bytes; 1 MiB is 1,048,576 and 4 MiB is 4,194,304.

---

## 6. Writes

### 6.1 S3 PutObject

`PUT /projects/reports/q4.pdf` with 1,048,576 bytes, in a container where `reports` does not exist yet.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: PUT /projects/reports/q4.pdf (1 MiB)
    N->>N: Validate the key as a path (F15)
    N->>P: Resolve "reports" (entry cache miss: one query). Not found
    N->>P: Intent row ext_q, Pending, with shard locations
    par Each chosen storage node
        N->>S: Shard bytes as they arrive (header: Role Object, Key, ObjectId 2002)
        S-->>N: Stored and flushed
    end
    N->>P: BEGIN. Advisory lock on root. Create directory 2001 "reports" (implicit) with its entry and record.<br/>Entry (2001, "q4.pdf") to 2002. Promote ext_q to Active, object 2002, form Extent. COMMIT
    P-->>N: Committed
    N-->>C: 200, ETag = MD5
    N->>N: Publish Written, drop cached entries
```

| Step | Rows and extents |
|---|---|
| Intent | `extents` `ext_mz3a1a10_Qf4Rp8Lt2Wn` (`ext_q`): `Pending`, container `ctr_P` |
| Shards | Three shard files of `ext_q`, each with the PXE1 header (`Role` `Object`, `ObjectId` 2002, `Key` `reports/q4.pdf`, `ChangeCounter` 1, POSIX defaults), 1,048,576 payload bytes, one shard chunk with its CRC32C |
| Commit | `extents` row for directory 2001: `Active`, `value_type` `Directory`, `content_form` `None`, mode 0755. `entries` (root, `reports`, Directory, 2001; implicit: no key `reports/`). `entries` (2001, `q4.pdf`, File, 2002). `ext_q` becomes `Active`, `object_id` 2002, `content_form` `Extent`, `size_bytes` 1,048,576, `md5`, `sha256`, mode 0644. `manifest_queue`: one record for directory 2001 |
| Not written | No piece rows. No manifest record for 2002: its extent header is its record |

That is today's write with two additions: the directory rows the first key in `reports` needs, and the entry. A second
object in `reports` adds only its entry. An overwrite of `reports/q4.pdf` resolves to object 2002, writes a new extent as
a new version row for 2002, and moves `ext_q` to `Deleting` (or `Noncurrent` in a versioned container); the entry does not
change.

**A small object.** `PUT /projects/reports/readme.txt` with 2,048 bytes is at most `Files.InlineMaxBytes`, so no
storage node is involved:

| Step | Rows |
|---|---|
| Commit | `extents` `ext_mz3a1a20_Rd3Mx5Vb8Ke`: `Active`, object 2003, `content_form` `Inline`, `inline_content` 2,048 bytes, `md5`, `sha256`, empty `storage_location`. `entries` (2001, `readme.txt`, File, 2003). `manifest_queue`: a record with the 2,048 bytes |

**Open for FP0.3 review (OQ8):** inline content applies to every object, as the plan says, and that changes two things
for small S3, REST, and RESP objects that are worth deciding on purpose:

- **Protection.** An inline object is protected by PostgreSQL's durability (its WAL, its replicas, its backups), not by
  the container's protection policy. Three copies on three storage nodes become however many copies of the database
  exist. A container with `Volatile` storage would make its small objects more durable than its large ones.
- **Rebuild.** Today a rebuild from storage nodes restores every acknowledged string, because the extent header is written
  before the reply. An inline object is restored only from its manifest record, which reaches the storage nodes within
  `Storage.StructuredSnapshotDelaySeconds`. A database lost in that window loses the newest small objects.

In exchange, a small write makes no storage request at all, which is faster than today. The alternatives are to accept
and document both (this draft's choice), to make inline content a container setting that object-only containers can turn
off, or to inline only writes that come through the file data path.

### 6.2 S3 multipart upload and completion

`media/talk.mp4` in three parts of 8,388,608, 8,388,608, and 3,145,728 bytes (19,922,944 in all). `media` exists as
directory 2100.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: CreateMultipartUpload
    N->>P: multipart_uploads row (key, content type, metadata)
    N-->>C: UploadId
    loop Each part (any controller)
        C->>N: UploadPart n
        N->>P: Intent row for the part extent
        N->>S: Shards (header: Role Piece), CRC32C per 4 MiB computed on the way
        N->>P: Part extent becomes Piece, multipart_parts row names it, with its piece CRCs
        N-->>C: ETag of the part
    end
    C->>N: CompleteMultipartUpload (parts 1, 2, 3)
    N->>P: BEGIN. Validate parts. Version row for object 2101, form Pieces.<br/>content_pieces from the parts, extent_parts layout, entry (2100, "talk.mp4").<br/>Delete multipart rows. Record. COMMIT
    N-->>C: 200, ETag "...-3"
    N->>N: Unlisted parts lost their last reference: reclaimed
```

| Step | Rows and extents |
|---|---|
| Create | `multipart_uploads` `mpu_mz3a2b00_Up7Lq2Rn5Ts` with the key string, as today |
| Part 1 | Data extent `ext_mz3a2b01_Mp1Kw4Ty8Hd` (`ext_p1`): `Piece`, 8,388,608 bytes. `multipart_parts` (part 1, `extent_id` `ext_p1`, `piece_crc32c` {c1a, c1b}) |
| Part 2 | `ext_mz3a2b02_Mp2Lx5Uz9Je` (`ext_p2`): `Piece`, 8,388,608 bytes, CRCs {c2a, c2b} |
| Part 3 | `ext_mz3a2b03_Mp3My6Va1Kf` (`ext_p3`): `Piece`, 3,145,728 bytes, CRC {c3a} |
| Complete | Version row `ext_mz3a2b10_Mv4Nz7Wb2Lg`: `Active`, object 2101, `content_form` `Pieces`, `size_bytes` 19,922,944, `etag` `"<md5 of the part MD5s>-3"`, no whole-content MD5. `extent_parts` rows 1 to 3 as today. `content_pieces`, below. `entries` (2100, `talk.mp4`, File, 2101). `manifest_queue`: a checkpoint for 2101. The `multipart_uploads` and `multipart_parts` rows are deleted |

| `piece_index` | `object_offset` | `length` | `extent_id` | `extent_offset` | `crc32c` |
|---|---|---|---|---|---|
| 0 | 0 | 4,194,304 | `ext_p1` | 0 | c1a |
| 1 | 4,194,304 | 4,194,304 | `ext_p1` | 4,194,304 | c1b |
| 2 | 8,388,608 | 4,194,304 | `ext_p2` | 0 | c2a |
| 3 | 12,582,912 | 4,194,304 | `ext_p2` | 4,194,304 | c2b |
| 4 | 16,777,216 | 3,145,728 | `ext_p3` | 0 | c3a |

**What changes from today.** Today a part is a system extent, not a row of `extents`, and completion reads every part and
writes the whole object again as one new extent (`MultipartUploadService.CompleteAsync` through `ConcatReadStream`),
then deletes the parts. In the target, a part is a data extent from the moment it is uploaded, so completion copies no
bytes: a 5 GiB upload completes in one transaction. A part uploaded twice under the same number replaces the earlier
`multipart_parts` row, and the earlier extent, no longer referenced, is reclaimed. An aborted or expired upload deletes
its rows, and its part extents are reclaimed the same way. The cost moves to reads: the object is read from one extent
per part instead of one extent, which is one more storage request every 5 MiB or more. **Open for FP0.3 review (OQ17):**
parts as `extents` rows in state `Piece`, referenced by `multipart_parts.extent_id`, with their piece CRCs on the part row.

### 6.3 REST, WebSocket, and MCP writes

A REST `PUT /v1.0/containers/projects/object?key=reports/q4.pdf`, a WebSocket object write, and the MCP write tool all
call `ObjectWriteService.WriteAsync`, the same service S3 `PutObject` calls. They produce exactly the rows and extents of
[6.1](#61-s3-putobject): inline at 4 KiB or less, single extent above. WebSocket and MCP carry the payload inside the
message and decode it on the controller; the stored result is identical.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: REST PUT, WebSocket write, or MCP write
    N->>N: Decode the payload (WebSocket, MCP), validate the key (F15)
    N->>N: ObjectWriteService.WriteAsync, as for S3
    alt At most 4 KiB
        N->>P: Version row with inline content, entries, record. COMMIT
    else Larger
        N->>P: Intent
        N->>S: Shards
        N->>P: Version row Active, entries. COMMIT
    end
    N-->>C: Response with ETag, version, and attributes
```

The node filesystem API (FP6) is the one REST surface with partial writes: `PUT /v1.0/containers/projects/fs/objects/2002/data?offset=4096&stable=false`
goes into the write-back buffer like an NFS `UNSTABLE` write, `stable=true` like `FILE_SYNC`, and
`POST .../fs/objects/2002/commit` like NFS `COMMIT`. Warden's NFS and SMB frontends use these routes, so a file written
through Warden lands in exactly the rows a node-local NFS client produces.

### 6.4 RESP SET, SETRANGE, APPEND, and a hash

The key `log:today` in the RESP database mapped to `projects`.

```mermaid
sequenceDiagram
    participant C as RESP client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: SET log:today (10,000 bytes)
    N->>P: Intent
    N->>S: Shards of ext_s
    N->>P: Engine transaction: version row ext_s Active, object 2201, entry. COMMIT
    N-->>C: OK
    C->>N: SETRANGE log:today 4096 "ABCD"
    N->>P: Intent
    N->>S: Shards of ext_r (4 bytes)
    N->>P: Engine transaction: lock 2201, replacement version row with pieces, ext_s held by them. Record. COMMIT
    N-->>C: (integer) 10000
    C->>N: APPEND log:today "tail!"
    N->>S: Shards of ext_a (5 bytes), after its intent
    N->>P: Replacement row with one more piece. Record. COMMIT
    N-->>C: (integer) 10005
```

| Step | Rows and extents |
|---|---|
| `SET` | `ext_mz3a3c01_Rs1Pa8Kd3Wq` (`ext_s`): `Active`, object 2201, single extent, 10,000 bytes. `entries` (root, `log:today`, File, 2201) |
| `SETRANGE` | Data extent `ext_mz3a3c02_Rr2Qb9Le4Xr` (`ext_r`): `Piece`, 4 bytes. Version row `ext_mz3a3c03_Rv3Rc1Mf5Ys` (`v_r`): `Active`, `Pieces`, 10,000 bytes, pieces below. `ext_s` moves to `Deleting` and the reclaimer keeps it as `Retained`, because `v_r`'s pieces name it. Record |
| `APPEND` | Data extent `ext_mz3a3c04_Ra4Sd2Ng6Zt` (`ext_a`): 5 bytes. Version row `ext_mz3a3c05_Rv5Te3Ph7At` (`v_a`): 10,005 bytes, the pieces of `v_r` plus one. `v_r` is destroyed (nothing references it) and its pieces with it; `ext_r` and `ext_s` stay, named by `v_a`. Record |

Pieces of `v_a`:

| `piece_index` | `object_offset` | `length` | `extent_id` | `extent_offset` | `crc32c` |
|---|---|---|---|---|---|
| 0 | 0 | 4,096 | `ext_s` | 0 | null |
| 1 | 4,096 | 4 | `ext_r` | 0 | set |
| 2 | 4,100 | 5,900 | `ext_s` | 4,100 | null |
| 3 | 10,000 | 5 | `ext_a` | 0 | set |

Today `SETRANGE` and `APPEND` read the whole string and rewrite it. Here they write only the new bytes, as the plan
requires, but "only the new bytes" still costs an extent: an intent row, a header of about 1 KiB, and one shard file per
copy, for 4 bytes. Many tiny `SETRANGE` or `APPEND` commands on one key therefore cost more storage requests than they
save bytes, until compaction folds them (this key's first 4 MiB window has four pieces, so it is queued). A string that
is at most 4 KiB after the command is simply rewritten inline.

`GETRANGE`, `STRLEN`, and `GET` read through the pieces ([7.2](#72-resp-get-and-getrange)). RESP `RENAME` changes one
entry row ([6.9](#69-rename-of-a-file-and-of-a-directory)) instead of rewriting the string, as it does today.

**A hash.** `HSET user:1 name ada` creates object 2202 with an entry of kind `Structured` and a version row of
`value_type` `Hash`, with its members in the member tables, exactly as today; the snapshot writer writes its snapshot
extent (with `ObjectId` in the header) within `Storage.StructuredSnapshotDelaySeconds`. Nothing about structured values
uses pieces (F12). Over NFS and SMB the hash is listed as a read-only file whose content is its serialized form.

### 6.5 NFS WRITE UNSTABLE, COMMIT, and FILE_SYNC

`build/out.log` is object 3002, a single extent `ext_mz3a4d01_No1Ua4Qj8Bu` (`ext_o`) of 2,097,152 bytes. A Linux client,
kept on controller A by source-address affinity, appends 98,304 bytes in three `UNSTABLE` writes and commits, then
overwrites the first 4 KiB with `FILE_SYNC`.

```mermaid
sequenceDiagram
    participant C as Linux client
    participant N as Controller A
    participant B as Write-back buffer
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: WRITE 3002 off 2,097,152 len 32,768 UNSTABLE
    N->>B: Dirty range
    N-->>C: OK, UNSTABLE, verifier VA
    C->>N: WRITE off 2,129,920 len 32,768 UNSTABLE
    N->>B: Dirty range
    N-->>C: OK, UNSTABLE, VA
    C->>N: WRITE off 2,162,688 len 32,768 UNSTABLE
    N->>B: Dirty range
    N-->>C: OK, UNSTABLE, VA
    C->>N: COMMIT 3002
    N->>B: Take dirty ranges: one run of 98,304 bytes
    N->>P: Intent ext_n
    N->>S: Shards of ext_n (Role Piece)
    N->>P: BEGIN. Lock 3002. Replacement row v_n over the committed list. Record. COMMIT
    N-->>C: OK, verifier VA
    C->>N: WRITE off 0 len 4,096 FILE_SYNC
    N->>P: Intent ext_f
    N->>S: Shards of ext_f
    N->>P: BEGIN. Lock 3002. Replacement row v_f. Record. COMMIT
    N-->>C: OK, FILE_SYNC
```

| Step | Rows and extents |
|---|---|
| Three `WRITE`s | Nothing in PostgreSQL or on storage nodes. 98,304 bytes in controller A's buffer |
| `COMMIT` | Data extent `ext_mz3a4d02_Nn2Vb5Rk9Cv` (`ext_n`): `Piece`, 98,304 bytes, one piece with its CRC32C. Version row `ext_mz3a4d03_Nv3Wc6Sl1Dw` (`v_n`): `Active`, object 3002, 2,195,456 bytes, mtime, change counter 7 to 8. `ext_o` moves to `Deleting` and is kept as `Retained`. Record (a delta: attributes and the new piece) |
| `FILE_SYNC` | Data extent `ext_mz3a4d04_Nf4Xd7Tm2Ex` (`ext_f`): 4,096 bytes. Version row `ext_mz3a4d05_Nw5Ye8Un3Fy` (`v_f`). `v_n` is destroyed and its pieces with it. Record |

| Version | Pieces (`object_offset`, `length`, extent, `extent_offset`) |
|---|---|
| `v_n` | (0, 2,097,152, `ext_o`, 0); (2,097,152, 98,304, `ext_n`, 0) |
| `v_f` | (0, 4,096, `ext_f`, 0); (4,096, 2,093,056, `ext_o`, 4,096); (2,097,152, 98,304, `ext_n`, 0) |

`DATA_SYNC` is handled like `FILE_SYNC`: the commit always includes the size and times, so there is nothing cheaper to
do. A `COMMIT` of a byte range flushes all of the object's dirty data, which NFS allows. **Open for FP0.3 review (OQ18):**
both simplifications.

**If controller A stops** after the second `WRITE` and before the `COMMIT`, the two writes are lost from its buffer. The
client's next request reaches controller B (the Switchboard source hash moves it), whose verifier VB differs from VA; the
client sees the change in the `COMMIT` reply, resends every write it has not seen committed, and commits again. That is
how NFS is designed to survive a server restart. Nothing reached PostgreSQL, so nothing needs cleaning up.

### 6.6 SMB WRITE, FLUSH, and close

`docs\spec.bin` is object 3101, a single extent `ext_mz3a5e01_Sd1Zf9Vo4Gz` (`ext_d`) of 1,048,576 bytes. A Windows
client on controller B opens it, writes 65,536 bytes at offset 524,288, flushes, and closes.

```mermaid
sequenceDiagram
    participant C as Windows client
    participant N as Controller B
    participant B as Write-back buffer
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: CREATE docs\spec.bin (open existing, read and write, lease RWH)
    N->>P: Share reservation and open, grant the lease if nothing conflicts on any controller (F11)
    N-->>C: File ID 3101, lease granted
    C->>N: WRITE 65,536 at 524,288
    N->>B: Dirty range
    N-->>C: STATUS_SUCCESS
    C->>N: FLUSH
    N->>P: Intent ext_w
    N->>S: Shards of ext_w
    N->>P: BEGIN. Lock 3101. Replacement row v_w. Record. COMMIT
    N-->>C: STATUS_SUCCESS
    C->>N: CLOSE
    N->>B: Nothing dirty
    N->>P: Drop the open and share reservation, release the lease, end the write session, checkpoint record
    N-->>C: STATUS_SUCCESS
```

| Step | Rows and extents |
|---|---|
| `CREATE` | `fs_opens` and `fs_share_reservations` rows for controller B; the lease in the caching-grant table |
| `WRITE` | 65,536 bytes in controller B's buffer only |
| `FLUSH` | Data extent `ext_mz3a5e02_Sw2Ag1Wp5Ha` (`ext_w`), 65,536 bytes. Version row `ext_mz3a5e03_Sv3Bh2Xq6Ib` (`v_w`) with pieces (0, 524,288, `ext_d`, 0); (524,288, 65,536, `ext_w`, 0); (589,824, 458,752, `ext_d`, 589,824). `ext_d` kept as `Retained` |
| `CLOSE` | Open, reservation, and lease rows deleted. A checkpoint record for 3101 |

A `WRITE` with `SMB2_WRITEFLAG_WRITE_THROUGH` flushes before it replies, as `FILE_SYNC` does. `CLOSE` flushes whatever is
still dirty before it replies, so close is a durability point too. **Open for FP0.3 review (OQ19):** synchronous flush on
`CLOSE` (it makes closing a large dirty file as slow as flushing it).

With a read-write-handle lease, Windows caches writes in its own memory and sends them on `FLUSH`, on close, or when the
lease is broken. An S3 `PUT`, an NFS open for write on controller A, or a rename by any client breaks the lease first
(FP13), so the client's cached writes reach the buffer and are committed before the conflicting operation proceeds.

**Saves by rename.** Many Windows applications save by writing a temporary file, renaming the original to a backup name,
renaming the temporary file to the original name, and deleting the backup. Each rename is one entry row
([6.9](#69-rename-of-a-file-and-of-a-directory)), so this is cheap, but after such a save `docs\spec.bin` names a new
object with a new object ID. In a versioned container the key's history then belongs to two objects; see OQ15.

### 6.7 A small inline file that grows past the limit

```mermaid
sequenceDiagram
    participant C as Linux client
    participant N as Controller
    participant B as Write-back buffer
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: CREATE notes.txt
    N->>P: Object 3201, inline 0 bytes, entry, record. COMMIT
    C->>N: WRITE 3,000 at 0 UNSTABLE, COMMIT
    N->>B: Dirty range, then take it
    N->>P: Replacement row, inline 3,000 bytes, record. COMMIT
    C->>N: WRITE 2,000 at 3,000 UNSTABLE, COMMIT
    N->>N: 5,000 bytes exceed the 4,096 inline limit
    N->>P: Intent ext_g
    N->>S: Shards of ext_g: the 3,000 inline bytes and the 2,000 new ones (Role Object)
    N->>P: ext_g becomes the Active version row, single extent. COMMIT
```

| Step | Rows and extents |
|---|---|
| `CREATE` | `ext_mz3a6f01_Ni1Ci3Yr7Jc`: `Active`, object 3201, `Inline`, 0 bytes. `entries` (root, `notes.txt`, File, 3201). Record |
| First commit | `ext_mz3a6f02_Ni2Dj4Zs8Kd`: `Inline`, 3,000 bytes. The previous row is destroyed. Record with the 3,000 bytes |
| Second commit | `ext_mz3a6f03_Ng3Ek5At9Le` (`ext_g`): `Active`, single extent, 5,000 bytes, MD5 and SHA-256 of all 5,000. The inline row is destroyed. No record: the header carries the change counter, which is higher than any record's |

Growing past the limit rewrites the inline bytes once (here 3,000 bytes), and never again: from then on the file is an
extent like any other, and later writes add pieces. A file that shrinks to 4 KiB or less comes back inline at its next
commit.

### 6.8 Truncate and a hole

`data.bin` is object 3301, a single extent `ext_mz3a7g01_Tt1Fl6Bu1Mf` (`ext_t`) of 12,582,912 bytes.

```mermaid
sequenceDiagram
    participant C as Linux client
    participant N as Controller
    participant B as Write-back buffer
    participant P as PostgreSQL
    C->>N: SETATTR size 5,242,880
    N->>B: Drop dirty data past the new end
    N->>P: Replacement row: one piece over ext_t, size 5,242,880. Record. COMMIT
    N-->>C: OK
    C->>N: SETATTR size 20,971,520
    N->>P: Replacement row: same piece, size 20,971,520. COMMIT
    C->>N: WRITE 4,096 at 16,777,216, COMMIT
    N->>P: Replacement row: a second piece over ext_h. COMMIT
    C->>N: SEEK 3301 from 6,291,456 for DATA
    N->>P: Read pieces
    N-->>C: 16,777,216
    C->>N: DEALLOCATE 0, 1,048,576
    N->>P: Replacement row: the first piece trimmed. COMMIT
```

| Step | Version row | Pieces (`object_offset`, `length`, extent, `extent_offset`) | Holes |
|---|---|---|---|
| Start | `ext_t` | none (single extent) | none |
| Truncate to 5 MiB | `ext_mz3a7g02_Tv1Gm7Cv2Ng` | (0, 5,242,880, `ext_t`, 0) | none |
| Extend to 20 MiB | `ext_mz3a7g03_Tv2Hn8Dw3Oh` | the same | [5,242,880, 20,971,520) |
| Write at 16 MiB | `ext_mz3a7g05_Tv3Io9Ex4Pi`, with data extent `ext_mz3a7g04_Th2Jp1Fy5Qj` (`ext_h`, 4,096 bytes) | (0, 5,242,880, `ext_t`, 0); (16,777,216, 4,096, `ext_h`, 0) | [5,242,880, 16,777,216) and [16,781,312, 20,971,520) |
| Deallocate the first 1 MiB | `ext_mz3a7g06_Tv4Kq2Gz6Rk` | (1,048,576, 4,194,304, `ext_t`, 1,048,576); (16,777,216, 4,096, `ext_h`, 0) | [0, 1,048,576), [5,242,880, 16,777,216), [16,781,312, 20,971,520) |

- Truncate is a `SETATTR` and commits at once; NFS expects the new size to hold when the reply arrives. Buffered dirty
  data past the new end is dropped. **Open for FP0.3 review (OQ20):** immediate commit and dropping buffered data.
- A hole is the absence of a piece. Extending a file writes nothing. NFSv4.2 `SEEK` answers from the pieces, and
  `DEALLOCATE` removes or trims pieces. `ALLOCATE` records nothing, because PepperX does not reserve space ahead of a
  write; it only extends the size when the range ends past it.
- Truncating to 0 bytes makes the content inline and empty, and releases every extent.

**Space is freed per extent, never per range.** After the truncate, `ext_t` is still 12 MiB on every storage node,
though only 5 MiB of it is referenced, and after the deallocate only 4 MiB. The compactor's utilization rule
([4.12](#412-compaction)) rewrites the referenced 4 MiB into new extents (the windows [0, 4 MiB) and [4 MiB, 8 MiB)) once
the file is idle, and `ext_t` is then reclaimed. Until then, `df` on a client shows the logical size and the storage
health shows the 12 MiB.

### 6.9 Rename of a file and of a directory

**A file.** NFS `RENAME` of `docs/a.txt` (directory 1001, object 4001) to `archive/b.txt` (directory 1005).

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    C->>N: RENAME (1001, "a.txt") to (1005, "b.txt")
    N->>P: BEGIN. Advisory locks on 1001, 1005, 4001, ascending
    N->>P: Is there an entry (1005, "b.txt")? If so, lock its object and remove the entry (replace)
    N->>P: UPDATE entries SET parent_id = 1005, name = 'b.txt' WHERE entry_id = 88412
    N->>P: ctime and change counter of 4001, mtime of 1001 and 1005, record. COMMIT
    N-->>C: OK
    N->>N: Publish Renamed (docs/a.txt to archive/b.txt), every controller drops both cached entries
```

| Row | Before | After |
|---|---|---|
| `entries` 88412 | (1001, `a.txt`, File, 4001) | (1005, `b.txt`, File, 4001) |
| Version row of 4001 | ctime t0, change counter 3 | ctime t1, change counter 4 |
| Version rows of 1001 and 1005 | | mtime and ctime t1 |
| Content, extents, versions, labels, tags, locks of 4001 | | Unchanged |

If `archive/b.txt` existed, its entry is removed in the same transaction and its object loses a link; when that was its
last link and no client holds it open, its version row moves to `Deleting`, as a delete would. SMB rename
(`FileRenameInformation` with `ReplaceIfExists`) and RESP `RENAME` produce the same rows.

**A directory.** Renaming `docs/2025` (object 4100, with 100,000 files beneath it) to `archive/2025`:

1. Lock 1001, 1005, and 4100 in ascending order.
2. **Cycle check:** walk the ancestors of the destination directory through `ix_entries_object` (1005, then the root).
   None is 4100, so the move is allowed. Moving `docs` into `docs/2025/q1` would find `docs` among the destination's
   ancestors and be refused (`EINVAL` over NFS, `STATUS_INVALID_PARAMETER` over SMB). The walk is bounded by the depth
   of the tree.
3. Update the one entry of 4100. Adjust `nlink` of 1001 and 1005 (a directory counts its subdirectories).
4. Commit, and publish one `Renamed` event for the directory (FP4.4): an event per descendant would be 100,000 events.

The 100,000 descendants' entries are not touched. Every protocol sees the new paths at once: a `ListObjectsV2` of
`docs/2025/` is empty and one of `archive/2025/` lists everything, from the moment of the commit. This is H-F5's one-row
rename. What the descendants still carry is their stored key, and the next part is about that.

**Stored keys under a moved folder (F25, FP3.10).** Version rows kept the `object_key` column (OQ3 in [4.2](#42-version-rows)
was settled that way), and range readers, the search change log, and the expiry and time series queries select by it. FP3.6
rewrote the stored keys of every descendant in the rename's transaction, which measured 1.6 to 2.2 s at 100,000
descendants against 12.5 ms for the entry alone. F25 moves that rewrite to a durable background job, a `Rename` job of the
unified job framework (F27, `docs/JOBS.md`), whose rows live in `storage_jobs`:

1. In the rename's transaction, after step 3, the moved folder's own row (an explicit folder key) takes its new key, and
   when the folder has children `pepperx_rename_job_enqueue` inserts a row into `storage_jobs` (`job_...`, kind `Rename`,
   state `Queued`, `object_id` 4100, `purpose_key` `4100`, `payload` `{"OldPrefixBase64": <docs/2025/>, "NewPrefixBase64":
   <archive/2025/>, "Moves": 1}`) and the old prefix into `fs_rename_prefixes (container_id, old_prefix, prefix_end,
   job_id)`. A per-container advisory lock serializes job creation with the release of prefixes. The partial unique index
   `ux_jobs_purpose (kind, purpose_key)` over open jobs keeps one open job per folder: if 4100 moves again before its job is
   done, the open job restarts from the beginning with the newest prefixes and `Moves` goes up by one.
2. Rename workers (`Files.RenameWorkers` per controller, default 2) claim the oldest due job with `FOR UPDATE SKIP LOCKED`
   and a lease of `Jobs.LeaseSeconds` (`node_id`, `claimed_until_utc`), incrementing `lease_epoch`.
3. Each batch (`pepperx_rename_job_batch(job, node, epoch, batch, lease)`) is one transaction that first checks that the
   job is still held by this node under this epoch (else it answers `Lost` and writes nothing). `pepperx_rename_walk` walks the entry tree under 4100 in
   byte order of the path relative to the folder, after `cursor_key`, for `Files.RenameBatchKeys` names (default 1000).
   For each name the batch rewrites the `object_key` of the current row, its noncurrent versions, and its delete markers
   from the old prefix to the new one, then stores the last relative path in `cursor_key`, adds the names visited to
   `units_done` and the rows rewritten and the batch to the payload's `Rewritten` and `Batches`, and renews the lease. A folder that a namespace operation holds makes the batch answer
   `Busy`, and the worker tries again shortly.
4. When the walk ends the job is `Completed`. The prefix sweep (`pepperx_rename_prefixes_sweep`) deletes a container's
   `fs_rename_prefixes` rows once no job of the container is `Queued`, `Running`, or `Failed`.

A worker that dies leaves its job with a lease that lapses after `Jobs.LeaseSeconds` (a restarted controller releases its
jobs at once), and any controller claims it under a new epoch and continues from `cursor_key`: a committed batch is never
redone, an uncommitted one never happened, and a late batch of the old holder is refused by the epoch check. A failed
batch sets `error`, increments `attempts`, and delays the job by the framework's backoff; at `Jobs.MaxAttempts` attempts
in a row the job is `Failed` and stays that way until `POST /v1.0/admin/jobs/{id}/retry`. A `Failed` job still counts as open, so its old prefix stays registered
and readers stay correct.

While a container has a row in `fs_rename_prefixes`, a stored key under an old prefix may be stale, and a stored key under
an open job's new prefix may be missing. Readers deal with it in one of three ways:

| Reader | What it does while the container has an open job | Cost without a move |
|---|---|---|
| Point operations on every protocol (GET, HEAD, PUT, DELETE, attributes, create, rename, link, remove, readdir through the tree) | Nothing: they resolve names through the entry tree ([4.8](#48-path-resolution)) and never read a stored key | None |
| Range readers by stored key: listings that do not walk the tree, version listings, `KEYS`, `RANDOMKEY`, search index refreshes, backups (`SCAN` walks entries and needs nothing) | `pepperx_rename_catch_up(cid, lo, hi, n)` in a loop until it answers `Clean`: when the range `[lo, hi)` meets an old prefix or an open job's new prefix, it runs one batch of the container's oldest open job (5000 names) for whoever holds it | One probe of an empty `fs_rename_prefixes` range |
| Snapshot capture, expiry sweeps, time series label queries | Select `pepperx_key_now(container_id, object_id, object_key)` instead of `object_key`: the stored key, unless it lies under an old prefix, and then the object's current path from the entry tree (its live name, else its delete-marker name) | One probe, inlined by the planner |

So a listing right after a large folder rename pays for the rest of the rewrite once, and every later reader pays one
probe. A rewrite changes a current file row's key, so trigger `trg_extents_manifest_rename` queues a `Rename` manifest
record for it, exactly as for the rename itself ([4.10](#410-manifest-records-and-checkpoints)). Memory mode has no stored
keys apart from its key index, which it updates in the rename, so it has no jobs.

What does not follow the rename, by design: snapshot entries and backup exports keep the full keys they recorded at
capture, which is correct for something taken before the rename; a multipart upload started under `docs/2025/` completes
at the key it was created with, as in S3; and the `Key` in extent headers keeps the key at write
([4.5](#45-extents-and-their-headers)).

### 6.10 Hard link

NFS `LINK` of object 4001 (`archive/b.txt`) as `docs/b-link.txt`.

| Row | After |
|---|---|
| `entries` (new) | (1001, `b-link.txt`, File, 4001) |
| Version row of 4001 | `nlink` 1 to 2, ctime, change counter |
| `manifest_queue` | One record with both entries |

Over S3 and REST both keys list, with the same size and ETag, because they are one object. A `PutObject` to either key
writes a new version of object 4001, so both names show the new content; that is what a write through either name does
on any POSIX filesystem. A `DeleteObject` of one key removes its entry and leaves the object with one link. Hard links to
directories are refused. **Open for FP0.3 review (OQ15, with delete markers):** S3 writes through a hard-linked key
change the shared object rather than breaking the link.

### 6.11 CopyObject and server-side copy

**S3 `CopyObject`** of `docs/big.iso` (object 4200, single extent `ext_mz3a8h01_Cb1Lr3Ha7Sl` of 1 GiB) to
`docs/big-copy.iso`.

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    C->>N: PUT docs/big-copy.iso, x-amz-copy-source docs/big.iso
    N->>P: Resolve both keys, read the source's current version row
    N->>P: BEGIN. New object 4201: version row sharing the source's extent (file_extent_id),<br/>same size, MD5, SHA-256, entry (1001, "big-copy.iso"), record. COMMIT
    N-->>C: 200, CopyObjectResult with the source's ETag
```

| Row | Values |
|---|---|
| Version row `ext_mz3a8h02_Cc2Ms4Ib8Tm` | `Active`, object 4201, single extent, `storage_location` and `file_extent_id` naming `ext_mz3a8h01_Cb1Lr3Ha7Sl`, `md5` and `sha256` copied, attributes from the copy directive |
| `entries` | (1001, `big-copy.iso`, File, 4201) |
| Bytes written | None |

A single-extent source is shared through `file_extent_id`, the mechanism a restore from a backup already uses to share a
file, so the copy stays in the single-extent form and keeps the MD5 ETag that S3 clients expect from a single-part copy.
A piece-list source is copied by copying its piece rows: the copy's pieces name the same extents (and the same earlier
version rows) as the source's. Today `CopyObject` streams every byte through a new write. **Open for FP0.3 review
(OQ21):** `file_extent_id` for single-extent copies, and piece rows for the rest. A copy that asks for a new checksum
algorithm (`x-amz-checksum-algorithm`) still reads the whole source to compute it, and still writes nothing.

**NFSv4.2 `COPY` and `CLONE`** of `[0, 8,388,608)` of object 4200 into the empty object 4202 commit a version row for
4202 with one piece, (0, 8,388,608, `ext_mz3a8h01_Cb1Lr3Ha7Sl`, 0), with no checksum (the range was never written as a
piece). A piece-list source contributes its pieces clipped to the range. The destination's existing pieces outside the
range stay.

**SMB `FSCTL_SRV_COPYCHUNK`** (through OpenCIFS's server-side copy seam) sends up to 16 ranges per request; each request
commits once. A file copied in Windows Explorer within one share would then commit once per 16 MiB or so, so a commit
merges adjacent pieces that name the same extent at contiguous offsets into one piece (CRC32C values combine across a
concatenation, so a merged piece keeps a checksum when both halves had one). A 1 GiB copy ends as one piece.
**Open for FP0.3 review (OQ7, merging):** merge at commit.

**Across containers.** Pieces may name extents of another container: the reference check works per extent, never per
container, and a container delete reclaims through the same check. But an extent is stored under the policy of the
container that wrote it, so sharing across containers is allowed only when both containers have the same protection
policy and the same `Volatile` flag; otherwise the copy writes the bytes, as today. Otherwise a container with three
copies could end up depending on an extent kept once, or in RAM. **Open for FP0.3 review (OQ16):** the sharing rule.

### 6.12 Delete

`DeleteObject` of `docs/b-link.txt` in an unversioned container:

1. Lock the parent (1001) and the object (4001). Delete the entry. `nlink` 2 to 1. Record. Commit and reply.
2. The object keeps its other entry and its content. Nothing else happens.

`DeleteObject` of `archive/b.txt`, its last entry:

1. As above, and `nlink` becomes 0. If no file client holds it open (no `fs_opens` row), its version row moves to
   `Deleting` and a tombstone record is queued.
2. The reclaimer later locks the row, finds nothing referencing it, and destroys it. Its pieces go with it (`CASCADE`);
   every extent those pieces named is checked in the same pass and reclaimed if nothing else names it; the
   `pepperx_extents_gone` trigger releases their shards; the files are deleted after read leases drain.
3. If a file client holds it open, the object stays with no entry, readable and writable through the open handle, until
   the last close or until its open lease expires on a dead controller. This is NFS removed-while-open behavior. NFSv3
   clients rename an open file to `.nfsXXXX` themselves and remove it later. As built (FP3.11), the version row moves to
   a state of its own, `Unlinked`, rather than staying `Active`: see [6.12.1](#6121-unlink-while-open-as-built).

**In a versioned container**, deleting the last entry leaves a marker entry (`is_marker`) under the name, still pointing at the
object, and adds a delete-marker version row to the object, as today, so `ListObjectVersions` and
`GetObject?versionId=` by the old key keep working, and a later `PutObject` to the key continues the object's history.
Renaming a file away moves its versions and markers with it (FP3.8): its history is listed under the new name and
nothing is left under the old one.

**Open for FP0.3 review (OQ15):** the plan's rule that versions follow the object and marker entries point at it
leaves four cases unsaid. This draft decides them as follows:

- **A marker whose object is still live elsewhere** (renamed or still linked). A `PutObject` to the marker's name creates
  a new object instead of writing a version of the object that now lives under another name.
- **Directory renames** leave no marker entries. The descendants' versions are found under their new keys.
- **Saves by rename** start a new object at each save. The key's history before the save stays reachable through the old
  object's versions, but `ListObjectVersions` of the key shows only the current object.
- **Hard links in a versioned container.** Removing one link leaves a marker entry that carries its own marker version
  ID, because the object itself is not deleted.

#### 6.12.1 Unlink while open (as built)

Decision F26, built in FP3.11 (migration 30).

- **State.** The object's current version row moves from `Active` to `Unlinked` in the same statement that would have
  moved it to `Deleting`, when any `fs_opens` row names the object (`pepperx_fs_has_opens`). Every reader by key,
  listing, search, `SCAN`, `RANDOMKEY`, and version listing selects `Active` (or `Noncurrent` and `DeleteMarker`) rows,
  so none sees it, with no new predicate on a hot path. The partial unique index on `(container_id, key)` covers only
  `Active` rows, so the name can be written again at once as a new object with a new object ID. Reads and writes by
  object ID (`ReadCurrentByObjectIdAsync`) fall back to the one `Unlinked` row of the object
  (`ux_extents_unlinked_object`). A write through the handle replaces the `Unlinked` row with a new `Unlinked` row, so
  the object keeps its state.
- **Names.** The entry reconcile trigger removes the object's entries when its row leaves `Active`; an `Unlinked` insert
  creates none. Container counters drop the object at unlink, as for a delete.
- **Record.** `fs_deferred_deletes (object_id PK, container_id, object_key, size_bytes, unlinked_utc)`.
- **Handles.** Any protocol's `fs_opens` row holds the object. The controller's handle API (open registered, close,
  remove while open, read and write by object ID, modeled on OpenNFS's retained objects and OpenCIFS's delete-pending
  close) records its own handles as `fs_opens` rows with protocol `Handle`, owned by an `fs_state_instances` row of
  the controller that it renews.
- **Freeing.** At the last close, and in each step of the object's `DeferredDelete` job (F27; created by an `AFTER INSERT`
  trigger on `fs_deferred_deletes` and completed by its `AFTER DELETE`, whatever frees the object), rows with no live open
  (`pepperx_fs_object_open`: an open whose instance's lease has not lapsed) move to `Deleting` and go through the ordinary
  tombstone path. The decision to
  defer ignores leases (any `fs_opens` row defers); the decision to free respects them. A container delete frees its
  unlinked objects whatever handles remain.
- **`pepperx_fs_defer_if_open(cid varchar, oid bigint) RETURNS boolean`.** For callers that remove an object's last
  name outside the delete path. When the object has an `fs_opens` row and its container is unversioned: moves its
  `Active` row to `Unlinked`, removes its live entries, records the deferred delete, adjusts the container counters, and
  returns true (also true when the object is already unlinked). Otherwise it changes nothing and returns false, and
  the caller deletes as usual.
- **Versioned containers** do not defer. A delete there is the ordinary versioned delete: a delete marker, with the
  content kept as a noncurrent version that stays reachable by version ID. An open handle's object ID then no longer
  resolves to a current row, so reads and writes through it fail with `ObjectNotFound`.
- **Not deferred.** RESP `DEL`, `UNLINK`, `FLUSHDB`, and expiry delete through the data-type engines and do not defer.

---

## 7. Reads

Every read starts in PostgreSQL (or the entry cache), which says which version row is current. The content form then
decides the path:

| Form | Path |
|---|---|
| Inline | The bytes come with the row. No storage request, no lease. The row's SHA-256 is checked on every read (OQ22) |
| Single extent | Today's path, unchanged: one extent, lease-free up to `Cluster.LeaseFreeReadMaxBytes` (256 KiB), a read lease above |
| Piece list | The pieces that overlap the range, read in order, holes as zeros. Lease-free up to 256 KiB; above it, a read lease on every extent the range touches |

**Open for FP0.3 review (OQ22):** checking the inline SHA-256 on every read. It costs microseconds for 4 KiB, and it is
the only end-to-end check inline content has.

Reads of a piece list read each run of pieces through `IExtentStorageDriver.OpenReadRangeAsync`, the ranged read that
exists today. Adjacent pieces that name one extent at contiguous offsets are one request. Pieces of one extent separated
by a small gap (another extent's bytes in between) may be read as one request with the gap discarded, when that is
cheaper than a second round trip. **Open for FP0.3 review (OQ23):** the gap threshold, and read leases per extent rather
than per read.

### 7.1 Whole and ranged reads over S3 and REST

**Whole.** `GET /projects/media/talk.mp4`, the multipart object of [6.2](#62-s3-multipart-upload-and-completion)
(19,922,944 bytes, five pieces over three extents).

```mermaid
sequenceDiagram
    participant C as Client
    participant N as Controller
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: GET /projects/media/talk.mp4
    N->>N: Entry cache: root to "media" (2100) to "talk.mp4" (2101)
    N->>P: Current version row of 2101 and its pieces (one query)
    N->>P: Read leases on ext_p1, ext_p2, ext_p3 (one statement)
    N-->>C: 200, Content-Length 19,922,944, ETag "...-3", attributes
    N->>S: ext_p1 [0, 8,388,608): pieces 0 and 1 in one request
    S-->>N: Bytes, each shard chunk checked with its CRC32C
    N->>N: CRC32C of pieces 0 and 1 checked
    N-->>C: Stream
    N->>S: ext_p2 [0, 8,388,608)
    N-->>C: Stream
    N->>S: ext_p3 [0, 3,145,728)
    N-->>C: Stream
    N->>P: Release the leases
```

**Ranged.** `GET` with `Range: bytes=8388000-8389999` (2,000 bytes) needs the last 608 bytes of piece 1 and the first
1,392 bytes of piece 2: two ranged requests, to `ext_p1` at 8,388,000 and `ext_p2` at 0. The range is under 256 KiB, so
it takes no lease: the bytes are copied into memory before the reply starts, and if an extent is gone by then (a
concurrent delete destroyed it), the controller resolves the key again and serves the newer content, as a lease-free
read does today. Neither piece is read whole, so the piece CRCs are not checked; the shard chunk CRCs are, as on every
read.

**REST** (`GET /v1.0/containers/projects/object?key=media/talk.mp4`, with or without `Range`) takes the same path. `HEAD`
and `GET .../object/metadata` read only the version row. Conditional requests (`If-Match`, `If-None-Match`,
`If-Modified-Since`) compare against the ETag and mtime of the row, before any storage request.

### 7.2 RESP GET and GETRANGE

`GET log:today` (10,005 bytes, the four pieces of [6.4](#64-resp-set-setrange-append-and-a-hash)) is under 256 KiB, so
it is lease-free: `ext_s` is read once from 0 to 10,000 (the four-byte gap at 4,096 is read and discarded), `ext_r` and
`ext_a` once each, and the pieces are assembled in memory. The CRCs of `ext_r`'s and `ext_a`'s pieces are checked.

`GETRANGE log:today 4090 4105` asks for 16 bytes (RESP ranges include both ends): 6 bytes of piece 0, the 4 bytes of
piece 1, and 6 bytes of piece 2, from two extents. `STRLEN` reads only the row. A structured value is read from its
member rows, as today.

### 7.3 NFS READ and READDIR

```mermaid
sequenceDiagram
    participant C as Linux client
    participant N as Controller A
    participant B as Write-back buffer
    participant P as PostgreSQL
    participant S as Storage nodes
    C->>N: LOOKUP (1001, "out.log")
    N->>N: Entry cache hit: 3002
    N-->>C: Filehandle (container, 3002, HMAC), attributes
    C->>N: GETATTR
    N->>P: Version row of 3002 (or the attribute cache)
    N-->>C: Size, mtime, change counter
    C->>N: READ 3002 offset 0 count 1,048,576
    N->>N: Verify the filehandle's HMAC
    N->>P: Pieces of the current row overlapping [0, 1,048,576)
    N->>B: Dirty ranges of 3002 on this controller?
    N->>S: ext_f [0, 4,096), ext_o [4,096, 1,048,576)
    N->>N: Overlay dirty ranges, zeros for holes
    N-->>C: 1,048,576 bytes, eof false
    C->>N: READDIR 1001 cookie 0
    N->>P: Entries of 1001 with entry_id over 0, by entry_id, with attributes
    N-->>C: Names, fileids, attributes, cookies = entry_id
```

- **READ** maps the filehandle to the object (no path walk), reads the overlapping pieces, and overlays any dirty ranges
  this controller holds for the object, so the client reads its own uncommitted writes. A read on another controller
  sees committed content only, which is what close-to-open consistency promises.
- **READDIR** and `READDIRPLUS` (and NFSv4 `READDIR` with attributes) read one directory's entries joined with their
  version rows, a page per request. The cookie is the entry's `entry_id`: a 64-bit number that stays valid while other
  entries are added or removed, and that a rename within the directory keeps. The cookie verifier does not need to change.
  **Open for FP0.3 review (OQ24):** the plan says the cookie is the name, but NFS cookies are 64-bit numbers, so a name
  cannot be one; `entry_id` is the simplest stable number. SMB and S3 resume by name.

### 7.4 SMB READ and QUERY_DIRECTORY

`READ` on an open handle is the NFS read above: the handle holds the object ID, the controller reads the overlapping
pieces and overlays its own dirty ranges.

`QUERY_DIRECTORY` with a pattern (`*`, `*.docx`) reads the directory's entries in name order, resuming after the last name
it returned on that handle, and applies the pattern to the names (to `folded_name` in a case-insensitive container). `.`
and `..` are synthesized. `FileIdBothDirectoryInformation` and the other classes are filled from the version rows: size,
allocation size (the sum of piece lengths, so holes do not count), times, DOS attributes, and the object ID as file ID.
`SMB2_RESTART_SCANS` starts again from the first name. With a directory lease (L9), the client caches the listing until a
change to the directory's entries breaks the lease.

### 7.5 S3 ListObjectsV2 with and without a delimiter

A container `site` with this tree:

```text
a/          directory, implicit (created by writing a/c)
  c         file
a-b         file
a.txt       file
a0          file
img/        directory, explicit and empty (created by mkdir)
z/          directory, implicit
  y/        directory, implicit
    x.txt   file
```

The full keys in S3 byte order are `a-b`, `a.txt`, `a/c`, `a0`, `img/`, `z/y/x.txt`. The walk reads one directory's
entries at a time through `ix_entries_order`:

```sql
SELECT name, kind, object_id
FROM entries
WHERE container_id = @cid AND parent_id = @dir AND sort_name > @after AND NOT is_marker
ORDER BY sort_name
LIMIT @n;
```

| Request | Result | Queries |
|---|---|---|
| No delimiter, `max-keys` 3 | `a-b`, `a.txt`, `a/c`; token after `a/c` | Root (stops at `a/`), then `a` |
| The next page | `a0`, `img/`, `z/y/x.txt` | Resume in `a` after `c` (empty), root after `a/`, then `img`, `z`, `y` |
| Delimiter `/` | Contents `a-b`, `a.txt`, `a0`; CommonPrefixes `a/`, `img/`, `z/` | Root only |
| Prefix `z/`, delimiter `/` | CommonPrefixes `z/y/` | Resolve `z`, read its entries |
| Prefix `a`, no delimiter | `a-b`, `a.txt`, `a/c`, `a0` | Root entries whose names start with `a` (a range on `sort_name`), then `a` |

- An implicit directory is never a key: it contributes only its children. An explicit directory is the key `img/` (size
  0, as such keys are today), followed by its children. See OQ10.
- A delimiter roll-up of `/` reads only one directory, so it is cheaper than today's roll-up over a key-ordered scan.
- A continuation token or `StartAfter` holds the last full key. Resuming resolves its components and seeks in each
  directory of the path after the component, from the deepest up.
- A prefix that ends inside a name selects a `sort_name` range in the deepest directory it names.
- A delimiter other than `/` walks the tree and rolls up as `S3ProtocolHandler` does today.
- `ListObjectVersions` walks the same way, including marker entries (`is_marker`), and lists each object's version rows.

**What it costs.** A page costs one query per directory the walk enters. For a flat container (one directory, a million
keys) a page is one query, about what it costs today. For a deep, narrow tree (many directories of a few files each) a
page of 1,000 keys can enter hundreds of directories, and a full listing costs one query per directory. H-F9 measures the
million-key case; this draft does not claim the target is met for every tree shape. Batching several sibling directories
into one query is the first optimization to try if it is not.

### 7.6 A fragmented file before and after compaction

`db/wal.bin` (object 5001) starts as a single 8 MiB extent. A program then makes 1,000 `FILE_SYNC` writes of 4 KiB at
scattered aligned offsets. Each is its own extent, so the piece list ends with about 2,001 pieces: 1,000 over the new
4 KiB extents and about 1,001 slices of the original extent between them.

| Reading all 8 MiB | Before compaction | After compaction |
|---|---|---|
| Pieces | about 2,001 | 2 |
| Extents | 1,001 | 2 |
| Storage requests | 1,001 at best (the original extent's slices coalesce across 4 KiB gaps; each small extent is a request) | 2 |
| Read lease rows | 1,001, in one statement | 2 |
| Piece CRCs checked | 1,000 (the small pieces) | 2 |

The compactor finds both 4 MiB windows covered by far more than two pieces, reads each window (4 MiB, about 1,000
requests between them, once), writes two new 4 MiB extents, and commits a replacement row with two pieces. It writes
8 MiB to fold 4,000 KiB of edits. The 1,000 small extents and the original extent lose their last references and are
reclaimed (unless a snapshot holds the pre-compaction row, [8.6](#86-snapshots-versions-clones-and-backups-as-shared-references)).

This is the workload the plan names as a non-goal for performance: it works, and compaction keeps it from getting worse
over time, but between compactions every sequential read pays for the fragmentation.

### 7.7 Reads during a concurrent write

```mermaid
sequenceDiagram
    participant R as Reader (S3, controller A)
    participant A as Controller A
    participant P as PostgreSQL
    participant W as Writer (S3 PUT, controller B)
    participant X as Reclaimer
    R->>A: GET media/talk.mp4
    A->>P: Version row v1 and its pieces, leases on ext_p1, ext_p2, ext_p3
    A-->>R: Streaming v1
    W->>P: Commit v2 (single extent). v1 moves to Deleting
    X->>P: Destroy v1 and its pieces, ext_p1 to ext_p3 lose their last reference
    X->>P: ext_p1 to ext_p3 are leased: files kept
    A-->>R: Rest of v1, unchanged
    A->>P: Release the leases
    X->>P: Leases gone: destroy ext_p1 to ext_p3 and release their shards
```

- A reader resolves the version row and its piece list once, at the start, and reads only immutable extents, so it sees
  exactly one version, never a mix, whatever commits meanwhile.
- A read over 256 KiB holds leases on every extent it touches; the reclaimer never destroys a leased extent, whatever its
  state (`Deleting`, `Retained`, `Piece`). A lease-free read that finds an extent gone starts again on the newer version.
- A partial write by another client (NFS, SMB, `SETRANGE`) commits a replacement row in the same way; the reader keeps
  reading the old row's pieces, which still name existing extents.
- An object-protocol read never sees a file client's uncommitted writes (F16). It does not recall NFS write delegations or
  break SMB leases: only writes, opens, renames, and deletes do (FP13.2). **Open for FP0.3 review (OQ25):** reads that
  do not recall, so an S3 read of a file being edited over SMB returns the last committed content.
- Two writers to one object serialize on its advisory lock at commit ([4.13](#413-the-write-back-buffer)).

### 7.8 Reads of a snapshot and of an old version

**A snapshot.** `GET /projects/docs/plan.bin?snapshot=before-edit` looks up the snapshot's entry for the key
(`snapshot_entries`, by the full key recorded at capture), whose `extent_id` is the version row the snapshot holds. From
there the read is the read of that row in its content form: inline from the row, a single extent, or its pieces, with
leases as above. The version row is kept (`Retained`) as long as the snapshot exists, and its pieces keep their extents.
Listing a snapshot is today's key-ordered scan of `snapshot_entries`, which is already in byte order because it stores
full keys. NFS `.snapshot` and SMB Previous Versions (FP25) resolve a path to a full key and read the same entry.

**An old version.** `GET ...?versionId=` resolves the key to its entry (live or a marker), the entry to the
object, and the object to the version row with that `version_id`. A `Noncurrent` row keeps its own pieces, so an old
version of a file edited over NFS reads exactly as it was committed, sharing every unchanged range with the current one.

---

## 8. Data protection

### 8.1 Checksums and where they are verified

| Checksum | Covers | Computed | Verified |
|---|---|---|---|
| Shard chunk CRC32C | Each 1 MiB (the policy's `ChunkBytes`) of each shard body | By the storage node as it writes | On every read of the chunk, by the controller; by the storage node's scrub; by repair before using a shard as a source |
| Shard body SHA-256 | The whole shard body | By the storage node | By scrub and repair |
| Shard metadata checksum | A shard file's header and tail | By the storage node | Whenever the file is opened (`ShardFile.Read`); a torn or truncated file is refused as corrupt |
| Extent SHA-256 and MD5 | The whole payload of an extent | By the controller as the bytes arrive | Whole reads when `Storage.VerifyChecksumOnRead` is on; rehydration; MD5 is the ETag of single-extent objects |
| Piece CRC32C | The bytes of one piece as written | By the controller as the bytes arrive, before they leave for a storage node | When a read covers the whole piece; by compaction, before it writes a window; by backup export |
| Whole-content SHA-256 and MD5 | All of an object's content | By whole writes and copies | As for extents; cleared by a partial write, never recomputed by reading |
| S3 checksums (`x-amz-checksum-*`) | As today | As today | As today; a partial write clears a full-object checksum, because it no longer describes the content |
| Inline content SHA-256 | The inline bytes | At commit | On every read of the row |
| PostgreSQL page checksums | Every database page | PostgreSQL, if the cluster was initialized with `--data-checksums` | By PostgreSQL. Strongly recommended, because inline content and piece lists live there |

The layers answer different failures. Shard chunk CRCs catch a disk that returns wrong bytes; piece CRCs catch a
controller that sent wrong bytes in the first place or assembled a read from the wrong range (a bug in piece arithmetic);
the extent SHA-256 catches anything between.

**Open for FP0.3 review (OQ26):** the plan's `DataProtectionSuite` says per-piece checksums are verified "on read and by
the scrubber". The scrubber runs inside storage nodes, which never talk to PostgreSQL and know nothing of pieces, so it
cannot. This draft verifies piece checksums in the controller (whole-piece reads, compaction, backup export) and leaves
the scrubber checking the shard checksums underneath, which cover the same bytes. A controller-side pass over piece
checksums could be added to the janitor if the review wants one.

### 8.2 Protection policies on every extent

Every extent a piece names is an ordinary extent of the container that wrote it, written under that container's
protection policy: replication or erasure coding, `MinWriteShards`, failure domains, all of it. That includes data
extents from partial writes, uploaded parts, and compaction output. Nothing about pieces weakens a policy.

- **Small extents under erasure coding** are kept as copies, as every extent under `SmallObjectReplicationBelowBytes`
  (1 MiB) is today. A 4 KiB `FILE_SYNC` write into an erasure-coded container is therefore written as copies.
- **Repair, drain, rebalance, and reprotect** change an extent's shards (new generations in `extent_shards`), never its
  extent ID, so every piece that names the extent stays valid through all of them.
- **Reprotect after a policy change** rewrites extents that do not match the new policy, including data extents.
- **Cross-container sharing** is allowed only between containers with the same policy and `Volatile` flag (OQ16), so a
  shared extent always matches every container that uses it.
- **Manifest segments** are system extents under the default policy, like container and snapshot manifests today.
- **Inline content** is not on storage nodes, so no policy applies to it (OQ8).

A version is readable only when every extent its pieces name is readable. A file spread over 50 extents depends on 50
extents' shards, where a single-extent file depends on one. Each extent has the same protection, so the risk per extent
is unchanged, but a storage node failure that leaves some extents unreadable makes more files unreadable while it lasts.
Compaction reduces the number of extents per file.

### 8.3 Scrub and repair

Unchanged. Each storage node reads every shard once per `Scrub.IntervalHours` (168) at `Scrub.BytesPerSecond`, checks
every checksum, and reports findings; controllers queue repairs from good shards. Repair rebuilds missing or damaged
shards on other storage nodes after `RepairDelaySeconds`, fewest spare shards first, within `RepairBytesPerSecond`.

What changes is only what an unreadable extent means. `GET /v1.0/admin/storage/unreadable` lists, for each unreadable
extent, the objects that cannot be read because of it: for a data extent or a `Retained` version row, the objects (and
snapshots, backups) whose pieces name it, found through `ix_content_pieces_extent`. An object whose content is unreadable
answers `503` on every protocol (NFS `NFS4ERR_IO` or `EIO`, SMB `STATUS_UNEXPECTED_IO_ERROR`), never "not found".

### 8.4 What is durable at each acknowledgment

| Protocol and operation | When the client is told it succeeded | What is durable then | What a controller crash before that can lose |
|---|---|---|---|
| S3 `PutObject`, REST, WebSocket, and MCP writes | At the response | `MinWriteShards` shards flushed on storage nodes, and the PostgreSQL commit. Inline: the commit | Nothing acknowledged |
| S3 `UploadPart` | At the response | The part's shards and its row | Nothing acknowledged |
| S3 `CompleteMultipartUpload`, `CopyObject` | At the response | The commit (no bytes are written) | Nothing acknowledged |
| RESP `SET`, `SETRANGE`, `APPEND`, `RENAME` | At the reply | The shards of any new extent and the commit | Nothing acknowledged |
| RESP structured commands | At the reply | The member rows | Nothing acknowledged (the snapshot extent follows within seconds, for rebuilds) |
| NFS `WRITE` `UNSTABLE` | At the reply | Nothing: the bytes are in one controller's memory | The bytes; the client resends them after it sees the new verifier |
| NFS `COMMIT`, `WRITE` `FILE_SYNC` or `DATA_SYNC` | At the reply | The shards and the commit | Nothing acknowledged as stable |
| SMB `WRITE` | At the reply | Nothing: the bytes are in one controller's memory | **Up to `Files.WriteBackMaxAgeMs` (5 s) of acknowledged writes, or less under buffer pressure.** SMB has no verifier to resend by, and durable handles are out of scope for the first release, so the handle is lost and Windows may report a delayed-write failure |
| SMB `FLUSH`, `WRITE` with write-through, `CLOSE` | At the reply | The shards and the commit | Nothing acknowledged as flushed |
| Namespace operations over any protocol (create, mkdir, rename, link, remove, setattr, truncate) | At the reply | The commit | Nothing acknowledged |

"The commit" is a PostgreSQL commit with `synchronous_commit` on, as for every write today. With a replicated PostgreSQL,
whether a commit survives a database failover depends on PostgreSQL's own replication settings.

The SMB row is the one honest weak point. It is what SMB servers that cache writes do, and it is why applications that
care call `FlushFileBuffers` or open files with write-through. Lowering `Files.WriteBackMaxAgeMs` narrows the window at
the cost of more, smaller extents.

### 8.5 Manifest records and rehydration

`rehydrate --mode Rebuild` rebuilds the database from the storage nodes, as today, in this order:

```mermaid
flowchart TB
    subgraph sn["Storage nodes"]
        cm["Container manifests<br/>with root_object_id, piece size, name case"]
        hd["Extent headers<br/>Role, ObjectId, ChangeCounter, Key at write"]
        seg["Manifest segments<br/>records and checkpoints, per container, in order"]
        smf["Snapshot manifests<br/>entries with piece lists"]
    end
    subgraph rh["Rebuild"]
        r1["1. Containers"]
        r2["2. Single-extent objects from Role Object headers,<br/>Role Piece extents set aside"]
        r3["3. Replay each object's records from its last checkpoint:<br/>entries, attributes, inline bytes, piece lists, tombstones"]
        r4["4. Objects with no records get entries from the header's key,<br/>missing directories are created"]
        r5["5. Snapshots from their manifests"]
        r6["6. Report extents nothing references, keep them"]
        r7["7. Set object_id_seq and entry_id_seq past the highest value seen"]
    end
    cm --> r1
    hd --> r2
    seg --> r3
    smf --> r5
    r1 --> r2 --> r3 --> r4 --> r5 --> r6 --> r7
```

- For each object, the description with the highest change counter wins, whether it came from a header or a record. A
  file rewritten whole over S3 after an NFS edit is restored from its header; a file edited over NFS after an S3 write is
  restored from its records.
- A record's pieces name data extents by ID; a piece whose extent is missing from storage leaves the object restored
  with a hole there and a line in the report's `Drift`, never silently.
- A `Piece` extent that no restored piece names is reported as a file without a row and kept, as every such file is today
  (D37). An operator can purge it after checking.
- Tombstone records keep deleted objects from coming back, which narrows today's "deleted keys can come back in a
  rebuild" for every delete whose record reached a segment.
- Object IDs are preserved (headers and records carry them), so NFS filehandles and SMB file IDs stay valid across a
  rebuild.

**The bound.** A rebuild restores every change whose record reached a manifest segment, plus every whole write in the
single-extent form (its header is written before the reply). It can lose the changes committed in the last
`Storage.StructuredSnapshotDelaySeconds` (5 s by default) before the database was lost, or longer if every controller
was down and could not drain `manifest_queue`. Concretely, such a rebuild may:

- restore a file as of its previous record (an NFS or SMB edit, a `SETRANGE`, a truncate, a multipart completion, or a
  copy from the last seconds is missing);
- lose small files and small objects created in the last seconds (inline content exists only in PostgreSQL until its
  record is written; OQ8);
- undo renames, links, attribute changes, and deletes from the last seconds;
- restore a directory created implicitly by an S3 write with a new object ID, if its creation record was lost.

That is the bound structured values have today, and it is documented in the operations guide next to it. Setting
`Storage.StructuredSnapshotDelaySeconds` to 0 writes each record before the reply, which removes the bound for both, at
the cost of a storage write on every commit.

`rehydrate --mode Verify` also reports objects whose newest change has no record on the storage nodes yet.

### 8.6 Snapshots, versions, clones, and backups as shared references

Each of these holds content by holding a version row. The version row holds its pieces, and its pieces hold their
extents. No new reference kind is needed for any of them.

| Holder | Row it holds | How | What it keeps |
|---|---|---|---|
| Live object | Its current version row | `Active` | Its pieces and their extents, or its single extent, or its inline bytes |
| Noncurrent version | Its own version row | `Noncurrent` | The same |
| Snapshot | One `snapshot_entries` row per entry (hard links: one per name; directories included) naming a version row | `extent_id`, `ON DELETE RESTRICT` | The version row (kept as `Retained`) and, through it, its pieces and extents |
| Backup | A `backup_extents` row per version row in scope | `ON DELETE RESTRICT` | The same; the export carries each piece list, attributes, and object IDs, so `rehydrate --from-backup` restores them (FP4.6) |
| Object restored from a backup or rolled back from a snapshot | A new version row: single extent through `file_extent_id`, or a copy of the piece rows | As for `CopyObject` | The same extents; no bytes copied |
| `CopyObject`, NFS `COPY` and `CLONE`, SMB copychunk | A new version row | `file_extent_id` or piece rows | The same |
| Clone | Its own extents | None: a clone copies | Nothing of the source |

**Snapshots** are taken exactly as today: the capture fence, one `REPEATABLE READ` transaction, metadata only. What
changes is what the capture walks: it pages through the entry tree (to build each entry's full key) instead of through
`extents` by key, and it records directories and every hard-link name. A snapshot manifest carries each entry's piece
list, so a rebuild restores multi-piece snapshot content. **Open for FP0.3 review (OQ27):** directory and per-link
snapshot entries.

**Clones.** The plan says "a clone shares pieces" and counts clones among the holders an extent waits for. Today a clone
is an independent full copy that "shares no file with its source", so that deleting, rebuilding, or losing either never
affects the other (`docs/SNAPSHOTS.md`), and the plan also says snapshots and clones are "made exactly as today". This
draft keeps clones as full copies, which keeps their independence, and notes that the copy writes compacted content: a
fragmented file arrives in the clone as one extent per piece-size window. **Open for FP0.3 review (OQ28):** sharing
pieces would make a clone nearly free, but a clone would then depend on its source's extents and policy, and the
independence promise would have to go.

**Space.** A snapshot of a file that is then edited over NFS costs only the edited ranges: the live version and the
snapshot's version share every untouched extent. A snapshot of a file that is then compacted costs the compacted
windows twice until the snapshot is deleted. `ExclusiveBytes` of a snapshot counts extents only it holds, through its
version rows' pieces.

### 8.7 Reclaim safety

An extent is destroyed only when all of these hold, checked under the extent row's lock in one transaction:

1. **No reference.** The predicate of [4.11](#411-reference-accounting) is false: no piece, snapshot entry, backup,
   multipart part, or sharing row names it, and no capture of its container is running.
2. **No reader.** No unexpired read lease names it, whatever its state.
3. **No live use.** It is not the current or a noncurrent version of any object.

Why a shared extent is never freed early:

- **Pieces are rows with foreign keys.** Inserting a piece checks its `extent_id` foreign key, which takes a key-share lock
  on the extent row. The reclaimer takes `FOR UPDATE` on the same row. The two conflict, so a commit that adds a reference
  and a reclaim that removes the extent cannot both succeed: one waits, and the second sees the first's result. This is
  how backup references are protected today.
- **`ON DELETE RESTRICT`** makes PostgreSQL refuse to delete an extent row a piece, snapshot entry, backup, or part still
  names, even if the application's check were wrong.
- **No stored counts.** References are found with indexed `EXISTS` queries when they matter, so a crash can never leave a
  count too low.
- **Copy-on-write rows.** A commit never edits a piece list in place, so a reader or snapshot that holds a row holds an
  unchanging set of extents.
- **Captures hold everything.** While a snapshot or backup capture of a container runs, no extent of that container
  (data extents included) is reclaimed, so nothing the capture's instant includes disappears before its reference exists.
- **Chained release is bounded.** Destroying a version row releases its pieces; the reclaimer checks each released extent
  in the same pass, up to its per-call limit, and the janitor's retained scan finds any it did not reach.

`ContentReferenceSuite` tests each rule: no extent is reclaimed while any holder references any range of it, and shared
ranges survive deleting any one holder.

### 8.8 Failure scenarios

**A controller crashes.**

| What it was doing | What happens |
|---|---|
| Holding NFS writes in its buffer | Lost. Clients move to another controller, see a new verifier, and resend everything uncommitted |
| Holding SMB writes in its buffer | Lost, up to `Files.WriteBackMaxAgeMs` of acknowledged writes ([8.4](#84-what-is-durable-at-each-acknowledgment)). Clients reconnect and reopen; their handles were lost |
| Flushing: shards written, commit not reached | The intent rows stay `Pending`; nothing is visible. The janitor reclaims them and their shards after `Storage.PendingExtentTimeoutSeconds` |
| In the middle of a commit | PostgreSQL rolls the transaction back. The previous version is intact; the new extents are abandoned intents, as above |
| Holding locks, opens, delegations, leases | Its lease on them expires after `Files.LockLeaseSeconds`; with the grace period, clients reclaim them on other controllers |
| Records in `manifest_queue` | Still in PostgreSQL. Another controller's manifest writer drains them |
| Compacting | Its new extents are abandoned intents; the file keeps its old pieces |

**A storage node is lost.** Reads go to other shards, in the middle of a stream if necessary; repair rebuilds its shards
after `RepairDelaySeconds`. Every extent a piece names is repaired on its own, and no piece changes. With three copies,
any one storage node can be lost with no effect on clients. Inline content and piece lists are in PostgreSQL and are not
affected at all. While repair runs, a file whose pieces span many extents is likelier to touch an extent that is short
of shards than a single-extent file ([8.2](#82-protection-policies-on-every-extent)).

**The database is lost.** Every request fails until PostgreSQL is back, exactly as today. If it cannot be brought back, a
rebuild from the storage nodes restores the data within the bound of [8.5](#85-manifest-records-and-rehydration). What a
rebuild never restores: locks, opens, delegations, leases, and write sessions (clients reclaim or reopen); snapshot
schedules and clone records (as today); the explicit flag of directories whose records were lost (they come back
implicit if they have children, and not at all if they were empty).

**A torn write.** "Torn" can happen at four levels, and each is contained:

| Level | Example | Outcome |
|---|---|---|
| Shard file | A storage node loses power while writing a shard | The file is in `tmp/` (emptied at start) or fails its metadata checksum and is refused as corrupt. A shard is never acknowledged before it is flushed (or journaled), so an acknowledged shard is whole |
| Extent | Fewer than `MinWriteShards` shards reach disk | The client gets `503 StorageUnavailable` (or the NFS or SMB equivalent); nothing becomes visible; the intent is reclaimed |
| Commit | The controller dies between writing extents and committing | Nothing is visible, as above. A piece list is never half committed: it is replaced in one transaction |
| Client | An NFS client crashes between `UNSTABLE` writes, or an application dies mid-save | What was flushed (by `COMMIT`, or earlier by buffer pressure or age) is committed; the rest is gone. The file may hold a prefix of the application's writes, which POSIX allows; applications that need all-or-nothing save to a temporary file and rename it, and the rename is atomic |

---

## 9. Worked example: one file through every protocol

One file, `docs/plan.bin` in container `projects` (`ctr_P`, unversioned, three copies, piece size 4 MiB), is written over
NFS, edited over SMB, read over S3, snapshotted, partially overwritten, compacted, and restored. Every row and extent is
shown at each step. The Linux client uses controller A; the Windows client uses controller B.

| Short | Full ID | What |
|---|---|---|
| 1000 | object 1000 | Root of `projects` |
| 1001 | object 1001 | Directory `docs` |
| 1002 | object 1002 | File `plan.bin` |
| `D1` | `ext_mz3a9a00_Dd0Dc1Ds2Dt` | Version row of directory 1001 |
| `R0` | `ext_mz3a9a01_Pc0Aa1Bb2Cc` | First version row of 1002 (inline, empty) |
| `E1` | `ext_mz3a9a10_Nf5Wq8Tz3Kd` | The NFS write: version row and extent, 10,485,760 bytes |
| `E2` | `ext_mz3a9b01_Sm4Lx9Ra7Ue` | The SMB write: data extent, 131,072 bytes |
| `V2` | `ext_mz3a9b02_Sb2Mv6Yp1Hx` | Version row after the SMB edit |
| `S1` | `snp_mz3a9c01_Bf1Ed2It3Zq` | Snapshot `before-edit` |
| `E3` | `ext_mz3a9d01_Nw2Dz7Hq4Lm` | The NFS overwrite: data extent, 8,192 bytes |
| `V3` | `ext_mz3a9d02_Nr8Pw3Kc6Ty` | Version row after the overwrite |
| `E4`, `E5` | `ext_mz3a9e01_Cw3Gk5Js9Va`, `ext_mz3a9e02_Cw7Bn2Mr4Ye` | Compaction output, 4,194,304 bytes each |
| `V3c` | `ext_mz3a9e03_Cp6Tq1Xn8Rb` | Version row after compaction |
| `V4` | `ext_mz3a9f01_Rs5Ht9Lq2Wd` | Version row after the restore |

```mermaid
sequenceDiagram
    participant L as Linux (NFS)
    participant A as Controller A
    participant W as Windows (SMB)
    participant B as Controller B
    participant P as PostgreSQL
    participant S as Storage nodes
    L->>A: MKDIR docs, CREATE plan.bin, 10 x WRITE 1 MiB UNSTABLE, COMMIT, CLOSE
    A->>S: E1 (whole file, Role Object)
    A->>P: 1001, 1002, entries, E1 Active, single extent
    W->>B: CREATE, WRITE 128 KiB at 6 MiB, FLUSH, CLOSE
    B->>S: E2 (Role Piece)
    B->>P: V2 with 3 pieces, E1 Retained
    Note over A,P: S3 GET over controller A reads E1, E2, E1
    Note over P: Snapshot S1 holds V2
    L->>A: WRITE 8 KiB at 1 MiB UNSTABLE, COMMIT
    A->>S: E3
    A->>P: V3 with 5 pieces, V2 Retained (S1)
    A->>S: Compactor: E4, E5
    A->>P: V3c with 3 pieces, V3 and E3 reclaimed
    Note over P: Restore from S1: V4 copies V2's pieces, V3c, E4, E5 reclaimed
```

### Step 1: written over NFS

`MKDIR docs`, `CREATE docs/plan.bin`, ten 1 MiB `UNSTABLE` writes, `COMMIT`, `CLOSE`. The ten writes coalesce in
controller A's buffer into one dirty run covering the whole file, so the flush writes it as a single extent, exactly as an
S3 `PutObject` of the same bytes would.

| Table | Rows after step 1 |
|---|---|
| `entries` | (1000, `docs`, Directory, 1001, explicit); (1001, `plan.bin`, File, 1002) |
| `extents` | `D1`: `Active`, object 1001, Directory, `None`. `E1`: `Active`, object 1002, `Extent`, 10,485,760 bytes, MD5 m1, change counter 2. `R0` was destroyed at the commit |
| `content_pieces` | none |
| Storage nodes | `E1`: three shard files, each with ten 1 MiB shard chunks and their CRC32Cs; header `Role` `Object`, `ObjectId` 1002, `Key` `docs/plan.bin`, `ChangeCounter` 2 |
| `manifest_queue` | Records for 1001 (mkdir) and 1002 (create, inline empty), then a checkpoint of 1002 at `CLOSE`; all three reach segment 1 within 5 s |

### Step 2: edited over SMB

Windows opens the file, writes 131,072 bytes at offset 6,291,456, flushes, and closes. If the Linux client still held a
delegation on the file, it would be recalled before the open is granted (FP13).

| Table | Rows after step 2 |
|---|---|
| `extents` | `E2`: `Piece`, 131,072 bytes. `V2`: `Active`, object 1002, `Pieces`, 10,485,760 bytes, no MD5, change counter 3. `E1`: `Retained` (no longer current, held by `V2`'s pieces) |
| `content_pieces` of `V2` | below |
| Storage nodes | `E1` unchanged; `E2` three shard files |
| `manifest_queue` | A delta record for 1002 at `FLUSH` and a checkpoint at `CLOSE` |

| `piece_index` | `object_offset` | `length` | `extent_id` | `extent_offset` | `crc32c` |
|---|---|---|---|---|---|
| 0 | 0 | 6,291,456 | `E1` | 0 | null |
| 1 | 6,291,456 | 131,072 | `E2` | 0 | c2 |
| 2 | 6,422,528 | 4,063,232 | `E1` | 6,422,528 | null |

### Step 3: read over S3

`GET /projects/docs/plan.bin` on controller A resolves `docs` and `plan.bin` from its entry cache, reads `V2` and its
three pieces, takes read leases on `E1` and `E2`, and streams `E1 [0, 6,291,456)`, `E2 [0, 131,072)` (piece CRC c2
checked), and `E1 [6,422,528, 10,485,760)`. The response has `Content-Length` 10,485,760 and the change-counter ETag
`"00000000000003ea0000000000000003-0"` (object 1002 is `0x3ea`, change counter 3). A `Range: bytes=6291456-6295551`
read touches only piece 1, takes no lease, and checks no piece CRC (the piece is not read whole).

No rows change, except the lease rows for the duration of the read.

### Step 4: snapshotted

`POST /v1.0/containers/projects/snapshots` with `{"Name":"before-edit"}` raises the capture fence, fixes its
transaction's view, and walks the entry tree.

| Table | Rows after step 4 |
|---|---|
| `snapshots` | `S1`: `Ready`, container `ctr_P`, `ObjectCount` 1 |
| `snapshot_entries` | (`S1`, `docs/`, Directory, `extent_id` null, record with object 1001 and its attributes); (`S1`, `docs/plan.bin`, String, `extent_id` `V2`, record with object 1002, size, attributes, change counter 3) |
| Storage nodes | The snapshot manifest of `S1`, including `V2`'s three pieces |
| Bytes copied | None |

### Step 5: partially overwritten over NFS

The Linux client writes 8,192 bytes at offset 1,048,576 (`UNSTABLE`) and commits.

| Table | Rows after step 5 |
|---|---|
| `extents` | `E3`: `Piece`, 8,192 bytes. `V3`: `Active`, `Pieces`, change counter 4. `V2`: `Retained`, held by `S1` |
| `content_pieces` of `V3` | below; `V2`'s three pieces are unchanged |
| Compaction queue | 1002: windows 0 and 1 each have three pieces |

| `piece_index` | `object_offset` | `length` | `extent_id` | `extent_offset` | `crc32c` |
|---|---|---|---|---|---|
| 0 | 0 | 1,048,576 | `E1` | 0 | null |
| 1 | 1,048,576 | 8,192 | `E3` | 0 | c3 |
| 2 | 1,056,768 | 5,234,688 | `E1` | 1,056,768 | null |
| 3 | 6,291,456 | 131,072 | `E2` | 0 | c2 |
| 4 | 6,422,528 | 4,063,232 | `E1` | 6,422,528 | null |

What holds what now: `E1` is named by `V2` and `V3`; `E2` by `V2` and `V3`; `E3` by `V3`.

### Step 6: compacted

After the file has been idle for `Files.WriteBackMaxAgeMs`, the compactor takes 1002. Window 0, `[0, 4,194,304)`, is
covered by pieces 0, 1, and the first 3,137,536 bytes of piece 2: three pieces, so it is rewritten. Window 1,
`[4,194,304, 8,388,608)`, is covered by the rest of piece 2, piece 3, and the first 1,966,080 bytes of piece 4: rewritten.
Window 2, `[8,388,608, 10,485,760)`, is one piece and stays. The compactor reads 8 MiB, writes `E4` and `E5`, takes the
advisory lock on 1002, finds the change counter still 4, and commits.

| Table | Rows after step 6 |
|---|---|
| `extents` | `E4`, `E5`: `Piece`, 4,194,304 bytes each. `V3c`: `Active`, same `version_id`, change counter still 4, same ETag. `V3` destroyed (nothing referenced it), and its five pieces with it. `E3` destroyed (its only holder was `V3`) and its shards released |
| `content_pieces` of `V3c` | below |
| Still stored | `E1` (10 MiB, named by `V2` and `V3c`), `E2` (128 KiB, named by `V2`), `E4`, `E5` |

| `piece_index` | `object_offset` | `length` | `extent_id` | `extent_offset` | `crc32c` |
|---|---|---|---|---|---|
| 0 | 0 | 4,194,304 | `E4` | 0 | c4 |
| 1 | 4,194,304 | 4,194,304 | `E5` | 0 | c5 |
| 2 | 8,388,608 | 2,097,152 | `E1` | 8,388,608 | null |

A whole read now makes three storage requests instead of five. The cost: 8 MiB written to fold 8 KiB of edits, and,
because snapshot `S1` still holds `E1` and `E2` through `V2`, the container stores about 18.1 MiB of extents (times three
copies) for a 10 MiB file and its snapshot, where it stored about 10.1 MiB before compaction. Compacting a snapshotted
file costs space until the snapshot goes.

### Step 7: restored

`POST /v1.0/containers/projects/snapshots/before-edit/restore` with `{"Keys":["docs/plan.bin"]}` writes the snapshot's
content back through the ordinary write path at the same key, which resolves to object 1002. As a restored string shares
the snapshot's file today, the restored version shares `V2`'s pieces: no bytes are copied.

| Table | Rows after step 7 |
|---|---|
| `extents` | `V4`: `Active`, object 1002, `Pieces`, change counter 5. `V3c` destroyed; `E4` and `E5` destroyed with it (nothing else named them). `V2`: `Retained`, held by `S1`. `E1`, `E2`: `Retained` and `Piece`, named by `V2` and `V4` |
| `content_pieces` of `V4` | The three pieces of `V2`, unchanged: (0, 6,291,456, `E1`, 0); (6,291,456, 131,072, `E2`, 0); (6,422,528, 4,063,232, `E1`, 6,422,528) |
| `manifest_queue` | A checkpoint of 1002 |

The ETag is now `"...03ea0000000000000005-0"`. The content is byte for byte what it was at step 2, but its ETag differs
from step 2's, because the change counter moved; a client that cached by ETag fetches it again once.

If `S1` is then deleted, its entries go (`CASCADE`), `V2` loses its last holder and is destroyed with its pieces, and
`E1` and `E2` stay, named by `V4`. The container ends with 10,616,832 bytes of extents for a 10,485,760-byte file: the
131,072 bytes of `E1` that `E2` replaced remain inside `E1` until compaction's utilization rule finds them worth
rewriting, which at 99% utilization it does not.

---

## 10. What costs what

| Operation | Rows written | Extent bytes written | Storage requests | Compared with today |
|---|---|---|---|---|
| S3 or REST `PutObject` over 4 KiB, existing directory | Version row, entry if the key is new | The object | One per shard | The same, plus an entry for a new key |
| `PutObject` at most 4 KiB | Version row with the bytes, entry if new, manifest queue row | None | None (a segment later) | Faster; protection and rebuild bound change (OQ8) |
| First key in a new directory | Plus a version row, an entry, and a record per new directory | | | New cost |
| Multipart completion, N parts | Version row, about one piece per 4 MiB, entry, record | None | None | Today it rewrites the whole object |
| `CopyObject`, same policy | Version row (and its piece rows), entry, record | None | None | Today it rewrites the whole object |
| NFS or SMB write of B bytes into a file of P pieces, committed | Replacement version row, about P plus 2 piece rows, record | B | One per shard of one extent | Today impossible; the plan's goal 4 |
| RESP `SETRANGE`, `APPEND` of B bytes | As above | B, but at least one extent with its header | One per shard | Today it rewrites the string |
| Rename of a file or of any directory | One entry, attribute updates, record; for a folder with children a rename job row, and later its batches (F25) | None | None | Today a copy of every object beneath |
| Hard link, setattr | An entry or an attribute update, record | None | None | New |
| Path resolution | None | | | One recursive query cold, memory warm; today one indexed probe |
| Read of a piece list | Lease rows, one per extent touched (over 256 KiB) | | About one per extent run | Today one extent per object |
| Compaction of a window | Replacement version row and pieces | The window, up to 4 MiB | One per shard | New background cost |
| Manifest records | One queue row per commit that is not a whole single-extent write | Amortized segments; inline bytes a second time | One segment write per container per few seconds of activity | New |
| Snapshot capture | One entry per entry, directories included | None | One manifest | Walks the tree instead of the key index |
| Delete | Entry delete, record; later the version row, pieces, and extents | None | Shard deletes, later | The same, plus a record |

---

## Open questions

Each is a place where the plan is silent or ambiguous and this draft chose the simplest design consistent with it.
FP0.3 should answer each one; answers that change the plan are made there, with the old text struck out.

1. **OQ1. Setting name.** Rename `Files.DefaultChunkBytes` to `Files.PieceBytes`, so the piece size is never confused
   with the protection policy's `ChunkBytes` (the shard checksum unit). ([2](#2-terms))
2. **OQ2. Root object ID.** "The container root has a fixed ID" is read as fixed per container: allocated from the global
   object ID sequence at container creation and stored in `containers.root_object_id`, so object IDs are unique across
   the cluster. ([4.1](#41-objects-and-object-ids))
3. **OQ3. `extents.object_key`.** Keep the column as the key at write, for diagnostics only, with the unique index moved
   to `object_id`; or drop it, which touches the search triggers, `ix_extents_scan`, and every query that selects it.
   ([4.2](#42-version-rows))
4. **OQ4. State `Piece`.** Data extents get a new state, reclaimed exactly like `Retained`, rather than reusing
   `Retained`. ([4.11](#411-reference-accounting))
5. **OQ5. Copy-on-write version rows.** Every content commit inserts a replacement version row and copies the piece
   list (O(pieces) rows per commit), instead of editing piece rows in place when nothing references the row.
   ([4.2](#42-version-rows))
6. **OQ6. Change-counter ETag.** For a piece list with no known MD5: the object ID and change counter, 16 hex digits
   each, followed by `-0`. ([4.3](#43-content-forms-inline-single-extent-piece-list))
7. **OQ7. Piece boundaries and checksums.** CRC32C per piece; new extents described by pieces of at most the piece size,
   each with a CRC32C; the first partial write of a single-extent object splits it minimally, with null checksums on the
   old ranges; split and trimmed pieces lose their checksum until compaction; adjacent pieces of one extent at contiguous
   offsets are merged at commit, combining their CRCs. ([4.4](#44-pieces), [6.11](#611-copyobject-and-server-side-copy))
8. **OQ8. Inline content for every object.** Small S3, REST, and RESP objects become protected by PostgreSQL rather than
   the container's policy, and a rebuild restores them only from manifest records (bounded by
   `Storage.StructuredSnapshotDelaySeconds`), where today every acknowledged string is rebuilt from its header. Accept
   and document (this draft), make it a container setting, or inline only file-protocol writes. ([6.1](#61-s3-putobject))
9. **OQ9. Extent header fields.** `ObjectId`, `Role`, `ChangeCounter`, and `Posix` added; `Key` kept as the key at
   write and used only as a rebuild fallback. ([4.5](#45-extents-and-their-headers))
10. **OQ10. Implicit and explicit directories.** Directories created only as parents of an object-protocol write are
    implicit: never listed as keys, removed when an object-protocol delete empties them, made explicit when a file
    protocol empties them. Directories made by `mkdir`, SMB, the filesystem API, or a zero-byte `dir/` key are explicit
    and listed as `dir/`. ([4.7](#47-the-entry-tree))
11. **OQ11. Manifest records.** Queued in `manifest_queue` in the commit transaction; written per container as segment
    system extents within `Storage.StructuredSnapshotDelaySeconds`; written for namespace, attribute, inline, and
    delete changes as well as piece-list changes (the plan names only piece-list changes, but without the others a
    rebuild undoes renames); not written for whole single-extent writes, whose header is the record; segments retired
    by forcing checkpoints. ([4.10](#410-manifest-records-and-checkpoints))
12. **OQ12. Compaction rule.** Piece-size windows aligned to the object; a window is rewritten when covered by more than
    two pieces or when its extents are less than half referenced; objects queued at commit and taken after
    `Files.WriteBackMaxAgeMs` idle; optimistic commit on the change counter. ([4.12](#412-compaction))
13. **OQ13. F16 as an upper bound.** Every flush commits, as the plan's file data path says, so writes become visible at
    the latest at `COMMIT`, `FLUSH`, or close, and earlier when buffer pressure or age forces a flush. The plan's F16
    reads as if they become visible only then. ([4.13](#413-the-write-back-buffer))
14. **OQ14. Write sessions and versions.** In a versioned container, the first commit of a write session creates a
    version and later commits in the session replace it; a session ends at the last close, or after
    `Files.WriteBackMaxAgeMs` without a write for NFSv3. ([4.13](#413-the-write-back-buffer))
15. **OQ15. Delete markers, renames, and links in versioned containers.** A `PutObject` to a marker whose object is live
    under another name creates a new object; directory renames leave no markers; a save by rename starts a new object,
    so a key's history spans objects; removing one hard link leaves a marker with its own version ID; an S3 write
    through a hard-linked key writes the shared object. ([6.10](#610-hard-link), [6.12](#612-delete))
16. **OQ16. Sharing across containers.** Pieces and `file_extent_id` may name another container's extents only when
    both containers have the same protection policy and `Volatile` flag; otherwise copies write bytes.
    ([6.11](#611-copyobject-and-server-side-copy))
17. **OQ17. Multipart parts as data extents.** A part becomes an `extents` row in state `Piece` at upload, referenced by
    `multipart_parts.extent_id`, with its piece CRCs on the part row, instead of a system extent deleted at completion.
    ([6.2](#62-s3-multipart-upload-and-completion))
18. **OQ18. NFS stability levels.** `DATA_SYNC` is handled as `FILE_SYNC`, and a `COMMIT` of a range flushes all of the
    object's dirty data. ([6.5](#65-nfs-write-unstable-commit-and-file_sync))
19. **OQ19. SMB `CLOSE`.** Close flushes before it replies, so closing a large dirty file takes as long as flushing it.
    ([6.6](#66-smb-write-flush-and-close))
20. **OQ20. Truncate.** `SETATTR` of the size commits at once and drops buffered data past the new end.
    ([6.8](#68-truncate-and-a-hole))
21. **OQ21. Copies.** `CopyObject` of a single-extent source shares through `file_extent_id` (keeping the single-extent
    form and the MD5 ETag); a piece-list source is copied by copying piece rows. ([6.11](#611-copyobject-and-server-side-copy))
22. **OQ22. Inline checksum.** The inline content's SHA-256 is checked on every read. ([7](#7-reads))
23. **OQ23. Read coalescing and leases.** Pieces of one extent separated by a small gap may be read as one request; read
    leases are taken per extent touched, in one statement, which for a badly fragmented file means many lease rows per
    read. ([7](#7-reads), [7.6](#76-a-fragmented-file-before-and-after-compaction))
24. **OQ24. NFS `READDIR` cookies.** The plan says the cookie is the name; NFS cookies are 64-bit numbers, so the cookie
    is `entries.entry_id`. SMB and S3 resume by name. ([7.3](#73-nfs-read-and-readdir))
25. **OQ25. Reads do not recall.** Object-protocol reads do not recall NFS write delegations or break SMB leases, so they
    return the last committed content of a file being edited (consistent with F16 and FP13.2).
    ([7.7](#77-reads-during-a-concurrent-write))
26. **OQ26. Where piece checksums are verified.** On whole-piece reads, by compaction, and by backup export, in the
    controller. The plan says "by the scrubber", which runs on storage nodes without database access and cannot see
    pieces. ([8.1](#81-checksums-and-where-they-are-verified))
27. **OQ27. Snapshot entries.** Snapshots record directories (so empty directories and their attributes come back) and
    one entry per hard-link name. ([8.6](#86-snapshots-versions-clones-and-backups-as-shared-references))
28. **OQ28. Clones.** Clones stay full, independent copies, as today and as "made exactly as today" says, rather than
    sharing pieces as the plan's table says. ([8.6](#86-snapshots-versions-clones-and-backups-as-shared-references))
29. **OQ29. Protocol parity.** A file written start to finish over NFS is stored exactly as the same bytes written by S3
    only when it fits in one flush (up to `Files.WriteBackMaxBytes`, and within `Files.WriteBackMaxAgeMs`); a larger or
    slower write lands as several extents. `ProtocolParitySuite` should define "stored identically" accordingly.
    ([4.13](#413-the-write-back-buffer))

---

## See also

- [FILE_PROTOCOLS_PLAN.md](../../FILE_PROTOCOLS_PLAN.md): the plan this document designs, especially
  [Unified storage model](../../FILE_PROTOCOLS_PLAN.md#unified-storage-model),
  [Namespace by reference](../../FILE_PROTOCOLS_PLAN.md#namespace-by-reference),
  [File data path](../../FILE_PROTOCOLS_PLAN.md#file-data-path), and the decisions F1 to F20
- [docs/STORAGE.md](../../docs/STORAGE.md): controllers, storage nodes, shards, protection policies, repair, scrub
- [docs/ARCHITECTURE.md](../../docs/ARCHITECTURE.md): the write, read, delete, and rebuild paths today
- [docs/SNAPSHOTS.md](../../docs/SNAPSHOTS.md), [docs/BACKUPS.md](../../docs/BACKUPS.md),
  [docs/VERSIONING.md](../../docs/VERSIONING.md): what holds extents today and how
- [docs/DATA_TYPES.md](../../docs/DATA_TYPES.md): structured values and their snapshot bound
- [archive/STORAGE_BACKEND_PLAN.md](../../archive/STORAGE_BACKEND_PLAN.md): the design of the storage backend
