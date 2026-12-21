# PepperX File Protocols Plan: NFS and SMB

Status: **Not started** (drafted 2026-12-18). Nothing in [Decisions](#decisions) has been answered yet.

This plan adds NFS and SMB (CIFS) as frontends to PepperX, on a node (the unauthenticated part of the system, where
access is governed by the network, as it is for every other node protocol today) and through PepperX.Warden (the
authenticated, multi-tenant part). A container can then be mounted by Linux, macOS, and Windows clients, and the same
files stay readable and writable over S3, REST, WebSockets, MCP, and RESP strings, which is the reason to put file
access inside PepperX rather than beside it.

Both protocol engines already exist and belong to the maintainer: `~/Code/OpenNFS` (NFSv3, NFSv4.0, NFSv4.1 sessions,
NFSv4.2 gated; MIT) and `~/Code/OpenCIFS` (SMB 2.0.2 to 3.0.2, 3.1.1 preview; MIT). Neither is ready to host PepperX as
it stands. OpenNFS never tells its storage seam who is calling. OpenCIFS's storage seam is synchronous, returns real
`FileStream` objects, takes plaintext passwords from a static dictionary, and serializes every packet behind one lock.
The [library gates](#library-gates) fix those in the libraries first, the way `archive/WARDEN_PLAN.md` W0 gated on
Switchboard.

The hard part is not the wire protocols. It is that PepperX has no directories, no partial writes, and no rename that
does not rewrite the payload. Hydra hit the same wall and chose to rewrite the whole object on every NFS WRITE
(`~/Code/Hydra/src/Hydra.Access/Services/FileSystemContentService.cs`), which makes sequential writes quadratic. This plan
adds a real filesystem namespace (inodes, directory entries, and files stored as chunks) and projects it back onto the
object protocols.

Governing documents: this plan; `archive/WARDEN_PLAN.md` "Conventions for every item"; the product checklist in
`archive/S3_IMPROVEMENTS_PLAN.md`; and `~/Code/Agents/requirements` (see
[Requirements compliance and divergences](#requirements-compliance-and-divergences)).

Code is cited by file and symbol. Re-check each symbol before relying on it.

## Contents

- [How to use this plan](#how-to-use-this-plan)
- [Status board](#status-board)
- [Product checklist](#product-checklist)
- [Current state](#current-state)
- [Goals and non-goals](#goals-and-non-goals)
- [Decisions](#decisions)
- [Library gates](#library-gates)
- [Filesystem namespace](#filesystem-namespace)
- [File data](#file-data)
- [The object view of a filesystem](#the-object-view-of-a-filesystem)
- [Locks, opens, and caching state](#locks-opens-and-caching-state)
- [Node frontends](#node-frontends)
- [Warden frontends](#warden-frontends)
- [Node filesystem API](#node-filesystem-api)
- [Load balancing and failover](#load-balancing-and-failover)
- [Settings](#settings)
- [Telemetry and analytics](#telemetry-and-analytics)
- [Tests](#tests)
- [Performance targets](#performance-targets)
- [Design reviews](#design-reviews)
- [Work items](#work-items)
- [Rollout](#rollout)
- [Risks](#risks)
- [Relationship to the other plans](#relationship-to-the-other-plans)
- [Requirements compliance and divergences](#requirements-compliance-and-divergences)
- [Evidence and unverified claims](#evidence-and-unverified-claims)

## How to use this plan

Work happens on a feature branch, one commit per finished item. Record progress by changing the status on the board and
in the item, ticking tasks with a name and date (`- [x] FP3.2 (name, 2027-02-01)`), and adding notes under the item's
**Log**. Strike out (`~~text~~`) planned text that proves wrong and say why. An item is **Done** only when its tasks,
acceptance criteria, tests, docs, and CHANGELOG entry are merged; until then a finished item is **Done on branch**. Run
only the affected test suites, never the full suite. Sizes are relative (S, M, L, XL) and are not time estimates.

Library items (L1 to L7) are done in their own repositories, each with a dated row in that repository's CHANGELOG and a
released package; their Log here records the version PepperX consumes.

Tasks marked **[HUMAN]** need a maintainer decision. Status values: `Not started`, `In progress`, `Blocked (reason)`,
`Done on branch`, `Done`, `Deferred`, `Dropped (reason)`. Version numbers are not changed by any item.

## Status board

| ID | Item | Depends on | Size | Status |
|---|---|---|---|---|
| FP0 | Decisions and design review | | S | Not started |
| L1 | OpenNFS: caller identity in every request | FP0, FP21 | M | Not started |
| L2 | OpenNFS: all NFSv4 minor versions on one port; RPC-with-TLS (RFC 9289) with client certificates | FP0 | L | Not started |
| L3 | OpenNFS: pluggable state store for opens, locks, and client records | FP0 | L | Not started |
| L4 | OpenCIFS: asynchronous, handle-based storage seam without `FileStream` | FP0, FP21 | XL | Not started |
| L5 | OpenCIFS: per-session concurrency (no global packet lock around storage calls) | L4 | L | Not started |
| L6 | OpenCIFS: pluggable credential resolver and session identity | FP0, FP21 | M | Not started |
| L7 | OpenCIFS: externalized share modes, byte-range locks, and lease breaks | L4 | L | Not started |
| FP1 | Filesystem namespace: schema, inodes, directory entries | FP0 | XL | Not started |
| FP2 | File data: chunks, write-back, commit, truncate | FP1 | XL | Not started |
| FP3 | Namespace operations: create, remove, rename, link, symlink, readdir, setattr | FP1 | L | Not started |
| FP4 | Object view: S3, REST, WebSockets, MCP, RESP strings over a filesystem | FP2, FP3 | L | Not started |
| FP5 | Locks, opens, and share modes in PostgreSQL | FP1 | L | Not started |
| FP6 | Node filesystem REST API, OpenAPI, Postman, SDKs | FP2, FP3, FP5, FP21 | L | Not started |
| FP7 | NFS on a node | L1, L2, L3, FP6, FP21 | L | Not started |
| FP8 | SMB on a node | L4 to L7, FP6, FP21 | L | Not started |
| FP9 | NFS through Warden | FP7 | L | Not started |
| FP10 | SMB through Warden | FP8 | L | Not started |
| FP11 | Object-mode exports of ordinary containers | FP7, FP8 | M | Not started |
| FP12 | Change notification and cache coherence | FP7, FP8 | M | Not started |
| FP13 | Delegations, oplocks, and leases | FP12, L3, L7 | L | Not started |
| FP14 | Telemetry, analytics, Grafana | FP7, FP8 | M | Not started |
| FP15 | Dashboards: file browser, exports and shares, connect snippets | FP6, FP9, FP10, FP20 | L | Not started |
| FP16 | Conformance and interoperability testing | FP7 to FP10 | L | Not started |
| FP17 | Benchmarks | FP7, FP8 | M | Not started |
| FP18 | Compose, load balancing, documentation, rollout | all others | M | Not started |
| FP19 | Memory mode | FP0 (F6) | L | Not started |
| FP20 | UX design pass | FP0 | M | Not started |
| FP21 | DX design pass | FP0 | M | Not started |
| FP22 | UX validation against the implementation | FP15, FP16 | M | Not started |
| FP23 | DX validation against the implementation | FP6, FP7, FP8, FP9, FP10 | M | Not started |
| FP24 | Architecture document and block diagrams | FP0 | M | Not started |
| FP25 | Snapshots over NFS and SMB (`.snapshot`, Previous Versions) | FP7, FP8, SNAPSHOTS SN4 | M | Not started |

**Milestones.** M1: FP0, L1, L2, L3, FP1 to FP7, FP14 (NFSv4.1 on a node, Durable mode). M2: L4 to L7, FP8 (SMB on a
node). M3: FP9, FP10 (Warden). M4: FP11 to FP13, FP15 to FP19. Each milestone ships alone behind its own enable flag,
off by default.

## Product checklist

"Node" in this plan means a controller as defined in `archive/STORAGE_BACKEND_PLAN.md`: NFS and SMB listeners run on
controllers, never on storage nodes. Each row is checked against the merged code before FP18 closes.

| Surface | What this plan changes | Items |
|---|---|---|
| Libraries | OpenNFS and OpenCIFS releases | L1 to L7 |
| Controller | Filesystem services, NFS and SMB frontends, settings with validation, environment overrides, settings API metadata | FP1 to FP8, FP11 to FP13 |
| Warden | NFS and SMB data plane, identity, scope map, coverage evaluation, audit, certificate registration management API | FP9, FP10 |
| PostgreSQL | Filesystem, lock, open, and export tables; Warden uid and gid columns in all four providers | FP1, FP5, FP7, FP9 |
| REST, WebSockets, MCP | Filesystem API with OpenAPI; matching WebSocket operations; MCP file tools | FP6 |
| Node dashboard | Filesystem creation, file browser, exports and shares, Connect snippets, Settings entries, six languages | FP15 |
| Warden dashboard | Certificate registration, SMB connection details, tenant exports and shares, `ROUTES.md`, six languages | FP15 |
| SDKs | Filesystem API in C#, JavaScript, Python with tests, fixtures, examples, READMEs; `sdk/README.md` | FP6 |
| Analytics and telemetry | `Nfs` and `Smb` analytics protocols, metrics, spans | FP14 |
| Grafana | `pepperx-files.json`; NFS and SMB on the Warden protocol dashboards; Switchboard TCP dashboards cover the new listeners; alert rules for lock-table growth, write-back buffer saturation, and grace-period storms | FP14 |
| Tests | Suites and harnesses in [Tests](#tests), enumeration tests, Playwright, SDK tests | per item, FP16 |
| Postman | Node collection filesystem folder; Warden collection folders for certificate registration and export management | FP6, FP9 |
| Docs | `docs/ARCHITECTURE.md` with a block diagram per deployment mode, linked and discussed in `README.md` (FP24); `docs/FILES.md`, `REST_API.md`, `MCP_API.md`, `TELEMETRY.md`, `WARDEN.md`, `HIGH_AVAILABILITY.md`, `docker/README.md`, `README.md`, both `DOCKERHUB_README.md` files | FP18, FP24 |
| CHANGELOG | One entry per milestone | FP18 |

## Current state

Verified on 2026-12-18 against `feature/v0.4.0`.

| Area | Today |
|---|---|
| Namespace | Flat keys per container; no directories. A "folder" is a key ending in `/` or an S3 delimiter roll-up done in `S3ProtocolHandler` over a key-ordered enumeration. `EnumerationQuery` has no `Delimiter`; REST object listing takes `prefix` only. |
| Keys | `Storage.MaxKeyBytes` 1024 (up to 2048); binary keys supported (`ObjectMetadata.KeyBase64`). |
| Object size | `Storage.MaxObjectBytes` 5 GiB (up to 1 TiB). |
| Partial writes | None. `ObjectWriteService.WriteAsync` replaces the object; `APPEND` and `SETRANGE` read the whole string and rewrite it (`PostgresqlDataTypeEngine.Strings.cs`). |
| Ranged reads | Yes: `ObjectReadService.ReadAsync(..., offset, count)` through `IExtentStorageDriver.OpenReadRangeAsync`; reads up to 256 KiB take no read lease (`Cluster.LeaseFreeReadMaxBytes`). |
| Rename | S3 `CopyObject`; RESP `RENAME` re-keys structured rows in place but rewrites strings. No prefix rename. |
| POSIX attributes | None: no mode, uid, gid, or mtime on objects. `UserMetadata`, tags, and labels exist; metadata updates without touching the payload exist (`UpdateMetadataAsync`). |
| Conditional writes | `ObjectWriteCondition` (absent, extent ID, version) checked under the key lock at commit; `If-Match` and `If-None-Match: *` on REST and S3. |
| Events | `ObjectEventBus` with cluster fan-out over `LISTEN`/`NOTIFY`; consumed by WebSocket subscriptions and RESP keyspace notifications. |
| Hosting | `PepperXServer.StartAsync` starts each listener behind its own `Enabled` flag (REST 8000, S3 8001, WebSockets 8002, MCP 8003 and 8004, RESP 6379); `ProxyProtocolSettings`; `PEPPERX_*_PORT` overrides. |
| Analytics | `AnalyticsProtocolEnum` = All, Rest, S3, Resp, Websocket, McpHttp, McpTcp. Request history for REST only. |
| Warden protocols | Embedded Switchboard: HTTP listeners with decision handlers; TCP listeners (RESP, MCP over TCP) with `ITcpSessionHandlerFactory` registered in `WardenServer`, fail-closed by default. Warden's TCP endpoints never set `LoadBalancing`, so they default to round robin; the HA edge uses least connections. |
| Warden authentication | SigV4 for S3, `AUTH`/`HELLO` for RESP, bearer tokens for WebSockets, `warden/authenticate` for MCP over TCP. Credential secrets are reversible (`SecretProtector`), user passwords are PBKDF2 hashes. |
| Warden authorization | `OperationScopeMap.Classify*`; unmapped means denied; `WardenCoverageSuite` checks REST, WebSockets, MCP, and RESP catalogs (not S3). Tenant names map to backend `wx-` names through `ContainerNamespaceService`. |

**OpenNFS** (`~/Code/OpenNFS`, 0.2.2 in props): `INfsFileSystem` (lookup, getattr, readdir, read, write with stability,
commit, create, symlink, hard link, delete, rename), optional `INfsAttributeMutation`, `INfsLocking`, `INfsAcls`,
`INfsDelegations`, `INfsIdMapper`; `IFileHandleProvider`; `INfsExportProvider`; `INfsMountAuthorization` (client host
only). AUTH_NONE and AUTH_SYS always accepted; RPCSEC_GSS krb5, krb5i, krb5p through `IRpcSecGssMechanism`. Separate
default ports per version (v3 2049, v4.0 3049, v4.1 4049, v4.2 5049). No RPC-with-TLS found in its README. Touchstone
370 of 371, plus pynfs, pjdfstest, and Connectathon evidence.

**OpenCIFS** (`~/Code/OpenCIFS`, 0.2.2-alpha): `OpenCifsServerShareBackend`, an abstract, synchronous, path-based class
returning `FileStream`; static accounts with plaintext passwords; NTLMv2 only (Kerberos is backlog, `TESTING_GAPS.md`
TG-011); every packet dispatched inside `lock (host.SyncRoot)`; request callbacks (`AuthenticatedSessionCallback`,
`TreeConnectCallback`, `CreateCallback`, `QueryDirectoryCallback`, `SetInfoCallback`, `IoctlCallback`) that can carry
per-session authorization. Signing and SMB3 encryption required by default. 433 Touchstone cases; Samba, `mount.cifs`,
and Windows interop.

## Goals and non-goals

**Goals**

1. Mount a PepperX filesystem over NFSv4.1 and NFSv4.0 (and NFSv3 on a node) from Linux and macOS, and over SMB 3 from
   Windows, macOS, and Linux.
2. POSIX semantics good enough for build trees, home directories, media libraries, data pipelines, and shared project
   folders: atomic rename (files and directories), hard links, symlinks, mode bits, owners, timestamps, truncate,
   sparse files, byte-range locks, and close-to-open consistency. The bar is `pjdfstest` and the pynfs NFSv4.1 suite.
3. A write of a few bytes costs a chunk, not the file. Sequential writes run at disk speed, not quadratically.
4. One namespace: a file written over NFS is an object over S3 and REST the moment the write is committed, and the
   reverse.
5. On a node: no authentication, as for every node protocol, but exports and shares restricted by client network,
   read-only flags, and root squashing.
6. Through Warden: real authentication (no AUTH_SYS trust), per-operation authorization against Warden's RBAC, tenant
   isolation, and audit of denials, matching what Warden does for every other protocol.
7. Correct locking across nodes: two clients on two nodes cannot both hold conflicting locks.

**Non-goals**

- Databases, virtual machine images, or other small synchronous random-write workloads as a performance target. They
  will work; they will not be fast.
- SMB1, NFSv2, pNFS, DFS referrals, Active Directory domain membership, and SMB Kerberos in the first release (Kerberos
  is backlog in OpenCIFS itself).
- NFSv4 ACLs and Windows security descriptors beyond what mode bits can express, extended attributes, and alternate data
  streams. Each is a later item with its own decision.
- Turning existing object containers into full filesystems in place. They can be exported in object mode (FP11) with
  documented limits; a native filesystem is a new kind of container.
- Process-level crash-injection testing (dropped by the maintainer on 2026-12-18). Failover tests in FP16 are functional.

## Decisions

Open. The draft's recommendation is listed first.

| # | Question | Recommendation | Affects |
|---|---|---|---|
| F1 | Model for files | **A native filesystem namespace** (inodes, directory entries, chunked content) on containers created as filesystems, projected onto the object protocols (FP4). Object containers can also be exported in object mode with limits (FP11). | FP1 to FP4, FP11 |
| F2 | Where file chunks live | **As extent rows** with a new value type `FileChunk` and a reserved key namespace hidden from every key enumeration, so reads, leases, reclaim, references, backups, snapshots, and the distributed driver work unchanged. A guard test lists every enumeration query and fails if one can return a chunk key. | FP1, FP2 |
| F3 | Chunk size | **4 MiB default**, chosen per filesystem at creation (1 MiB to 64 MiB). | FP2 |
| F4 | NFS versions | **NFSv4.1 primary, NFSv4.0 supported, NFSv3 on nodes only** (it needs MOUNT and NLM and has no session semantics). NFSv4.2 operations (`COPY`, `CLONE`, `SEEK`, `ALLOCATE`) later. | L2, FP7, FP9 |
| F5 | SMB dialects | **3.0.2 and 3.1.1 through Warden, with signing and encryption required; 2.1 and up on nodes.** | FP8, FP10 |
| F6 | Memory mode | **Not in the first release.** A Memory node refuses filesystem containers with 409, as it refuses backups. FP19 adds it later if wanted. | FP19 |
| F7 | NFS authentication through Warden | **RPC-with-TLS (RFC 9289) with mutual TLS**: a client certificate registered to a Warden credential is the identity. Kerberos (RPCSEC_GSS) is a later item. AUTH_SYS is never accepted as authentication by Warden. | L2, FP9 |
| F8 | SMB authentication through Warden | **NTLMv2 with access-key credentials** (user name = access key, password = secret key; Warden can derive the NT hash because secrets are reversible). User passwords cannot be used (PBKDF2). Kerberos later. | L6, FP10 |
| F9 | SMB on a node, given Windows 11 24H2 blocks insecure guest logons and requires signing by default | **Guest access plus optional node-local share accounts** (secrets in settings, environment override), documented as network-level protection, not multi-tenant authentication. | FP8 |
| F10 | POSIX permission checks | **Node: enforced from mode bits and AUTH_SYS ids, with squash options. Warden: RBAC decides; mode bits are kept and shown, and enforced only when `Files.EnforceModeBits` is on.** | FP7, FP9, FP10 |
| F11 | NFS client state across nodes | **Locks and share reservations in PostgreSQL from day one (L3, FP5); client records and opens per node with source-address affinity, reclaimed through the grace period after a node failure.** Delegations off until FP13. | L3, FP5, FP7 |
| F12 | Structured values in a filesystem container | **Refused.** A filesystem container holds files, directories, and symlinks. RESP string commands work on file paths; hashes, lists, and the rest answer `WRONGTYPE`-style errors with a clear message. | FP4 |
| F13 | Ports | **NFS 2049 (all v4 minors), MOUNT 20048 for v3, SMB 445**, each with an `Enabled` flag off by default. | L2, FP7, FP8 |

## Library gates

Each library item lands in the library's repository, is released, and is consumed here as a `PackageReference`. When an
item finds something the other library or RedisRespServer would want, its Log says so.

- **L1, OpenNFS caller identity.** Every request to `INfsFileSystem`, `INfsLocking`, and the other capability seams
  carries a `NfsCallerContext`: client address and port, transport (TCP or TLS), AUTH flavor, AUTH_SYS uid and gids,
  RPCSEC_GSS principal, TLS client certificate (thumbprint and subject), session ID (v4.1), and a cancellation token.
  Without it neither node permission checks nor Warden authorization are possible.
- **L2, OpenNFS ports and TLS.** Serve every enabled NFSv4 minor version on one port (2049), dispatching on the
  COMPOUND minor version, as Linux clients expect. Add RPC-with-TLS (`AUTH_TLS` probe, STARTTLS, mutual TLS) with client
  certificate exposure in `NfsCallerContext`, tested against Linux `tlshd` (`xprtsec=mtls`).
- **L3, OpenNFS state store.** An `INfsStateStore` for client records, opens, share reservations, lock owners, and
  locks, with the in-memory store as default. PepperX implements it on PostgreSQL for locks and share reservations.
- **L4, OpenCIFS storage seam.** A new asynchronous seam (`IOpenCifsFileSystem`) keyed by file IDs and handles, not
  paths and `FileStream`: create or open with disposition and share access, read and write at offsets with
  `ReadOnlyMemory<byte>`, flush, set end of file, query and set basic, standard, and network info, enumerate a directory
  with a resume key, rename with replace-if-exists, delete on close, and file IDs that survive renames. The current
  backend becomes an adapter over the new seam.
- **L5, OpenCIFS concurrency.** Storage calls run outside `host.SyncRoot`, with per-session and per-tree ordering kept
  where the protocol needs it (compound requests, credits).
- **L6, OpenCIFS credentials.** An `IOpenCifsCredentialResolver` that, given a user name and domain, returns the NT
  one-way function value or declines, plus session identity exposed to every callback and storage call. Guest handling
  that is explicit about signing.
- **L7, OpenCIFS shared state.** Share modes, byte-range locks, and lease state behind an interface PepperX implements
  on PostgreSQL, plus an entry point to break a lease or oplock from outside (driven by PepperX events).

## Filesystem namespace

A filesystem is a container created with `Kind = Filesystem` (`POST /v1.0/containers` with `"kind": "Filesystem"`).
Containers keep `Kind = Object` by default and behave exactly as today.

Schema (PostgreSQL, one migration in FP1):

| Table | Columns (beyond `created_utc`, `last_update_utc`) | Notes |
|---|---|---|
| `fs_inodes` | `container_id`, `inode_id bigint`, `kind` (File, Directory, Symlink), `mode`, `uid`, `gid`, `size_bytes`, `nlink`, `atime_utc`, `mtime_utc`, `ctime_utc`, `btime_utc`, `change bigint`, `generation`, `chunk_bytes`, `symlink_target bytea`, `dos_attributes`, `content_type` | `change` is the NFSv4 change attribute and the SMB change time source; it increments on every data or metadata change. |
| `fs_dirents` | `container_id`, `parent_inode`, `name bytea`, `child_inode`, `sort_key bytea` | Primary key `(container_id, parent_inode, name)`. `sort_key` is the name with `/` appended for directories, so a depth-first walk in `sort_key` order yields full paths in byte order (FP4). |
| `fs_chunks` | `container_id`, `inode_id`, `chunk_index`, `extent_id`, `length` | One row per non-sparse chunk; a missing row is a hole. |
| `fs_counters` | `container_id`, `next_inode` | Inode allocation; inode 1 is the root directory. |

Names are bytes (NFS and SMB both allow names that are not valid UTF-8 on some clients), at most 255 bytes per component;
the full path is limited by `Storage.MaxKeyBytes` so every file has an object key (FP4). File handles are
`(container_id, inode_id, generation)`, stable across nodes and restarts, so `IFileHandleProvider` needs no mapping
table. SMB file IDs are the inode IDs.

Every namespace change is one PostgreSQL transaction under advisory locks on the affected inodes in ascending order:
create (dirent, inode), remove (dirent, `nlink`, inode and chunks when `nlink` reaches 0 and no open remains), rename
(dirents, and for a directory a cycle check against the destination's ancestors), link, symlink, and setattr. Rename of
a directory with a million descendants is one row update.

## File data

A file's content is a sequence of chunks of `chunk_bytes`. Each chunk is an immutable extent (F2), so a chunk is
rewritten, never patched in place, and the old chunk goes through the normal tombstone, drain, and reclaim sequence.

**Writes.** NFS `WRITE` (UNSTABLE) and SMB `WRITE` land in a per-node write-back buffer keyed by inode and chunk index,
bounded by `Files.WriteBackMaxBytes` per node. A chunk is flushed when it is full, on NFS `COMMIT` or a FILE_SYNC write,
on SMB `FLUSH` or close, when the buffer is over its limit, or after `Files.WriteBackMaxAgeMs`. Flushing a partially
written chunk reads the old chunk (lease-free when it is small enough), overlays the dirty ranges, writes a new chunk
extent, and commits in one transaction: the `fs_chunks` row, the inode's size and times, and `change`. Two nodes writing
different chunks of the same file do not conflict; two writing the same chunk serialize on the chunk's advisory lock and
the later commit overlays its dirty ranges on the earlier one's result, so no acknowledged byte is lost.

The NFS write verifier is the node's boot instance ID. After a node restart, clients see a new verifier and resend
uncommitted writes, which is how NFS is designed to survive a server crash.

**Reads.** `READ` maps the range to chunks and reads each with `OpenReadRangeAsync`, holes as zeros, through the
existing read path (leases for large ranges). A per-node read cache for chunks is optional and keyed by extent ID, so it
can never be stale.

**Truncate and sparse files.** Truncating removes whole chunks past the new end and rewrites the last partial chunk;
extending leaves holes. `SEEK_DATA` and `SEEK_HOLE` (NFSv4.2) are later.

**Large sequential writes** therefore cost one chunk write per `chunk_bytes`, and a 4 KiB random write costs one chunk
rewrite (up to 4 MiB at the default). The trade-off is stated in the docs and measured in FP17.

## The object view of a filesystem

A filesystem container is still a container. Every file is an object whose key is its path from the root without a
leading slash.

| Surface | Behavior |
|---|---|
| S3 `GetObject`, `HeadObject`, REST and WebSocket reads, MCP read tools | Resolve the path to an inode and stream its chunks; ranges supported; ETag from the inode's `change` and size; `Last-Modified` from `mtime`. |
| S3 `PutObject`, multipart complete, REST and WebSocket writes | Write new chunks, then in one transaction create or replace the inode's content, creating missing parent directories with the filesystem's default mode. |
| `DeleteObject` | Remove the directory entry (and the inode when unlinked). A directory key (`dir/`) deletes an empty directory. |
| `ListObjectsV2` with or without delimiter, REST listing with prefix | A depth-first walk in `sort_key` order, so keys come back in the byte order S3 requires and continuation tokens are stable; with a delimiter, directories roll up as common prefixes without walking into them. |
| `CopyObject` | Copies chunk references (new rows sharing extents through references), not bytes. |
| Conditional requests | `If-Match` and `If-None-Match` against the inode's ETag. |
| RESP | `GET`, `SET`, `DEL`, `EXISTS`, `STRLEN`, `GETRANGE`, `SETRANGE`, `APPEND` on paths, within `Resp.MaxValueBytes`; `SETRANGE` and `APPEND` rewrite only the affected chunks. Structured types are refused (F12). |
| Labels, tags, user metadata | Stored per inode in side tables, exposed as today on the object surfaces and as xattr-like metadata later. |

## Locks, opens, and caching state

Byte-range locks (NFSv4 `LOCK`, NLM for v3, SMB `LOCK`) and share reservations (NFSv4 `OPEN` share access and deny,
SMB share access) are stored in PostgreSQL (`fs_locks`, `fs_share_reservations`) keyed by inode, owner, and client,
with a lease expiry renewed by the owning node. A conflicting request on any node sees them. A node that dies stops
renewing; after `Files.LockLeaseSeconds` (90) plus the protocol grace period its locks are released, and clients that
reconnect elsewhere reclaim during the grace period.

Delegations (NFSv4), oplocks, and leases (SMB) let clients cache aggressively and are the main performance lever for
interactive use. They are off until FP13, which grants them only when PostgreSQL records the caching state cluster-wide
and recalls them through `ObjectEventBus` when another node or another protocol (an S3 PUT, for example) touches the
file.

## Node frontends

**NFS on a node** hosts `OpenNfsServerApplication` inside `PepperXServer` behind `Nfs.Enabled`. Exports are managed at
runtime (`/v1.0/admin/nfs/exports`, stored in PostgreSQL) and each names a filesystem container (or, in FP11, an object
container), a path inside it, allowed client networks (CIDR), read-only, and squash options (`root_squash`,
`all_squash`, `anonuid`, `anongid`). AUTH_SYS identities are trusted, as NFS always trusts them, and mode bits are
enforced. RPC-with-TLS is available on a node too, for encryption in transit without identity mapping.

**SMB on a node** hosts the OpenCIFS server behind `Smb.Enabled`. Shares are managed like exports. Guest access maps
every session to `Smb.GuestUid` and `Smb.GuestGid`; node-local share accounts (F9) are optional. The documentation shows
the Windows, macOS, and Linux client settings needed for guest access and says plainly that this is network-level
protection.

Both follow the node's existing rules: `ProxyProtocol` support so Switchboard can pass client addresses, `PEPPERX_NFS_*`
and `PEPPERX_SMB_*` environment overrides, and analytics recorded per operation.

## Warden frontends

Warden terminates both protocols itself, hosting OpenNFS and OpenCIFS in `PepperX.Warden.Server/DataPlane/Nfs` and
`DataPlane/Smb`, because it must authenticate, authorize each operation, and rewrite tenant names, and neither protocol
can be relayed as bytes once those are needed. Behind it, Warden calls the node filesystem API (FP6) with the backend
container name, the way it already terminates RESP and calls nodes.

- **Identity.** NFS: a TLS client certificate registered to a Warden credential (F7). SMB: NTLMv2 with an access key and
  secret (F8). Both resolve to a `RequestContext` through `AuthenticationService`, and each principal gets a POSIX uid
  and gid (new fields on users and credentials, allocated per tenant) so ownership is meaningful to clients.
- **Namespace.** The export or share name is the tenant's container name; Warden maps it to the backend `wx-` name with
  `ContainerNamespaceService` and refuses containers that are not filesystems (until FP11).
- **Authorization.** Every NFS operation and SMB command maps to an `OperationScope` (`ClassifyNfs`, `ClassifySmb`):
  reads, lookups, and readdir to `Read` on `Object`; writes, creates, setattr, and truncate to `Write`; remove and
  rename-over to `Delete`; lock operations to `Write`. Unmapped is denied. `WardenCoverageSuite` gains `EvaluateNfs`
  and `EvaluateSmb` over the libraries' operation catalogs, so a new operation fails the build until it is mapped.
- **Audit.** Authentication failures and authorization denials are persisted as for other protocols, with
  `Protocol = Nfs` or `Smb`.
- **Load balancing.** Warden's TCP endpoints for NFS and SMB use least connections, and FP18 also fixes the existing
  round-robin default on Warden's RESP and MCP over TCP endpoints.

## Node filesystem API

New REST routes under `/v1.0/containers/{name}/fs/`, used by Warden, the dashboard, and the SDKs:

| Route | Purpose |
|---|---|
| `GET /fs/inodes/{id}`, `GET /fs/resolve?path=` | Attributes; path resolution |
| `GET /fs/inodes/{id}/entries` and `POST .../entries/enumerate` | Directory listing (`EnumerationQuery`, `EnumerationResult<T>`, continuation by name) |
| `POST /fs/inodes/{id}/entries` | Create file, directory, or symlink |
| `DELETE /fs/inodes/{id}/entries/{name}` | Remove |
| `POST /fs/rename`, `POST /fs/link` | Rename (with replace flag), hard link |
| `PATCH /fs/inodes/{id}` | Set attributes, truncate |
| `GET /fs/inodes/{id}/data` with `Range`; `PUT /fs/inodes/{id}/data?offset=&stable=` | Read and write raw bytes |
| `POST /fs/inodes/{id}/commit` | Flush buffered writes |
| `GET/POST/DELETE /fs/locks` | Lock operations for Warden-hosted protocol state |

Data travels as raw bodies, never base64. Every route is in OpenAPI, `docs/REST_API.md`, and the Postman collection, with
paging requests for the listing route.

## Load balancing and failover

On a node cluster behind Switchboard, NFS and SMB listeners use per-connection balancing. NFS uses source-address hash
so a client returns to the same node while it lives (its opens and client record are there, F11), and moves to another
node when its node fails, reclaiming state during the grace period. SMB uses least connections; SMB 3 durable handles
are out of scope for the first release, so a node failure closes open files and clients reopen. Locks survive in
PostgreSQL either way.

## Settings

Node (`pepperx.json`), new sections. Each property validated and clamped, with live or restart-required metadata.

| Setting | Default | Range | Live? |
|---|---|---|---|
| `Nfs.Enabled` | false | | Restart |
| `Nfs.Port` / `Nfs.MountPort` | 2049 / 20048 | 1 to 65535 | Restart |
| `Nfs.EnableV3`, `Nfs.EnableV40`, `Nfs.EnableV41` | false, true, true | | Restart |
| `Nfs.Tls` (certificate, key, require) | off | | Restart |
| `Nfs.GracePeriodSeconds` | 90 | 15 to 600 | Live |
| `Nfs.ProxyProtocol` | off | | Restart |
| `Smb.Enabled` | false | | Restart |
| `Smb.Port` | 445 | 1 to 65535 | Restart |
| `Smb.MinDialect` / `Smb.MaxDialect` | 2.1 / 3.1.1 | | Restart |
| `Smb.AllowGuest`, `Smb.GuestUid`, `Smb.GuestGid` | false, 65534, 65534 | | Live |
| `Smb.Accounts` | `[]` | secrets via environment | Live |
| `Files.DefaultChunkBytes` | 4194304 | 1 MiB to 64 MiB | Live (new filesystems) |
| `Files.WriteBackMaxBytes` | 268435456 | 16 MiB to 16 GiB | Live |
| `Files.WriteBackMaxAgeMs` | 5000 | 100 to 60000 | Live |
| `Files.LockLeaseSeconds` | 90 | 15 to 600 | Live |
| `Files.EnforceModeBits` | true on nodes | | Live |

Warden (`warden.json`): `DataPlane.Nfs` and `DataPlane.Smb` listener settings, TLS certificates for NFS, required SMB
dialect floor, and `Files.EnforceModeBits` (false). Environment overrides follow the existing `PEPPERX_WARDEN_*`
pattern.

## Telemetry and analytics

- `AnalyticsProtocolEnum` gains `Nfs` and `Smb`; every operation is recorded through `AnalyticsOperationRegistry` and
  `AnalyticsRecorder`, so the dashboards' protocol breakdowns include files.
- Metrics: operation duration and count by protocol, operation, and status; write-back buffer bytes and age; chunk
  flushes and bytes; chunk rewrite amplification (bytes written to storage per byte written by clients); lock conflicts;
  grace-period reclaims; delegation and lease recalls. Labels stay low-cardinality (no paths, inode IDs, or clients).
- Spans per protocol operation with child spans for namespace transactions and chunk I/O.
- Grafana: `pepperx-files.json` in the PepperX folder; Warden's dashboards gain the two protocols.
- Request history: one entry per connection plus every denial (the RESP precedent), not one per operation.

## Tests

In `src/Test.Shared`, run by all three runners, plus external harnesses in `tests/files/` with matching `.sh` and `.bat`
scripts.

| Suite or harness | Covers |
|---|---|
| `FsNamespaceSuite` | Create, lookup, remove, rename (file, directory, over existing, cycle refusal), hard links, symlinks, `nlink` and unlink-while-open, name bytes, limits |
| `FsDataSuite` | Chunked writes and reads, partial chunk overlay, concurrent writers on one chunk and on different chunks across two nodes, truncate, holes, write-back flush triggers, verifier change after restart |
| `FsObjectViewSuite` | S3, REST, RESP views; listing order equals S3 byte order for adversarial names; delimiter roll-ups; conditional writes; CopyObject shares chunks |
| `FsChunkIsolationSuite` | Guard: no key enumeration, scan, keyspace notification, backup listing, or analytics view exposes chunk keys (F2) |
| `FsLockSuite` | Conflicts across two nodes, lease expiry, grace-period reclaim, share modes |
| `NfsNodeSuite`, `SmbNodeSuite` | Library clients (`OpenNFS.Client`, `OpenCIFS.Client`) against a node: exports, CIDR refusal, squash, read-only, guest |
| `WardenNfsSuite`, `WardenSmbSuite` | Authentication, per-operation authorization, tenant isolation (breach-suite rows), audit of denials, coverage evaluation |
| `tests/files/linux-nfs` | Linux kernel client in a privileged container: mount v4.1, v4.0, v3; `pjdfstest`; `fio` sequential and random; git clone and build of a real project |
| `tests/files/pynfs` | pynfs NFSv4.0 and NFSv4.1 suites, with expected-failure lists checked in and explained |
| `tests/files/smb` | `smbtorture` selected SMB2 tests, `mount.cifs`, Python `smbprotocol` |
| Cross-protocol | Write over NFS, read over S3 and SMB; write over S3, read over NFS with cache invalidation; rename over SMB, list over S3 |
| Manual matrix [HUMAN] | Windows 11 (24H2 defaults), macOS Finder, recorded in `docs/FILES.md` with dates |

## Performance targets

Hypotheses for FP17, measured with `fio` and real workloads against a 2-node Durable cluster on the reference profile.

| Hypothesis | Target |
|---|---|
| H-F1: sequential 1 GiB write over NFSv4.1 | at least 70% of S3 `PutObject` of the same size |
| H-F2: sequential read | at least 80% of S3 `GetObject` |
| H-F3: 4 KiB random write IOPS with UNSTABLE plus COMMIT every 1 MiB | at least 2,000 per client |
| H-F4: metadata-heavy (`git clone` of a 50,000-file repository) | within 3x of a local ext4 export over Linux knfsd on the same host |
| H-F5: rename of a directory with 100,000 descendants | under 50 ms |
| H-F6: SMB 3.1.1 encrypted sequential read | at least 60% of NFSv4.1 |
| H-F7: Warden overhead on NFS metadata operations | p50 latency under 2x direct-to-node |

## Design reviews

Every surface this plan adds is designed before it is built and checked again after it is built, by people who did
not build it. There are two kinds of review, each done twice.

- **UX** covers everything a person looks at or clicks: both dashboards, Grafana dashboards and alerts, Connect pages,
  first-run and upgrade flows, and the wording of errors and empty states. The reviewer is a **UX designer** (a person,
  or an agent given this section, `DASHBOARD_STYLE_AND_USABILITY.md`, `FRONTEND_ARCHITECTURE.md`, and `I18N.md` as its
  brief; the Log names which).
- **DX** covers everything a developer or operator writes against: REST and WebSocket shapes, MCP tools, SDK methods,
  settings and environment variables, configuration and compose files, error codes and messages, log lines, Postman,
  and the docs that explain them. The reviewer is a developer who did not design the API, writing real code against it.

| Pass | When | Input | Output |
|---|---|---|---|
| UX design | Before any dashboard, Grafana, or flow item starts | The journeys below, the route inventory, the existing dashboards | `design/files/UX.md`: journeys, page and route inventory, wireframes for every new page and dialog, states (empty, loading, error, partial, forbidden), copy for every message, i18n notes, accessibility notes |
| DX design | Before any API, SDK, settings, or file-format item starts | The API surface and settings sections of this plan | `design/files/DX.md`: request and response examples for every route, the same task written with each SDK (C#, JavaScript, Python), settings and environment variables with names checked against existing ones, every error code and message, MCP tool schemas, naming review against the existing API |
| UX validation | After the items a milestone ships are Done on branch, and again for every later milestone | The running product, built from the branch, with the same journeys | `user-testing/{date}-files-ux.md`: each journey walked end to end in both dashboards, in all six languages for copy and layout, on a narrow and a wide screen, with keyboard only; findings table |
| DX validation | Same timing as UX validation | The running product, the published SDK packages from the branch, the docs as written | `user-testing/{date}-files-dx.md`: each DX task done from the docs alone in all three SDKs, with Postman, and with curl; errors provoked on purpose and judged on whether they say what to do; findings table |

Each validation report has a findings table: ID, severity (Blocker, Major, Minor), surface, finding, decision (Fix, or
Defer with a reason), and the item the fix lands in. Blockers and Majors are fixed before the milestone ships and the
validation is run again for what they touched; Minors are fixed or deferred with a reason. A validation pass is Done
when no Blocker or Major is open. Design-pass findings that change this plan's text are made here, with the old text
struck out. Validation runs alongside, not instead of, the simulated user session in `SIMULATED_USER_TESTING.md`.

**UX journeys**

1. Create a filesystem container and mount it from Windows, macOS, and Linux using only the Connect page.
2. Browse, upload, rename, and delete files in the dashboard file browser, and see the same files over S3.
3. Create an export and a share with network limits, read-only, and squash options.
4. Through Warden: register a client certificate, mount over NFS; connect over SMB with an access key; be refused for an
   operation the role does not allow and understand why from the client and from the audit page.
5. Recover from a mount that fails (wrong export, blocked network, guest refused by Windows policy) using the
   troubleshooting section.

**DX tasks**

1. Create a directory tree, write and read a file by range, rename a directory, and list it with paging, in each SDK.
2. Host OpenNFS and OpenCIFS in a small test program against their new interfaces (L1, L4, L6), as a library consumer.
3. Configure NFS and SMB on a node from the settings reference alone, including PROXY protocol behind Switchboard.
4. Read a file through MCP tools.

## Work items

### FP0. Decisions and design review

Status: Not started · Depends on: none · Size: S

- [ ] FP0.1 [HUMAN] Answer F1 to F13.
- [ ] FP0.2 Rewrite sections the answers change; strike out what they replace.
- [ ] FP0.3 Review the namespace schema and write path with someone who did not write them; record it in the Log.
- [ ] FP0.4 Open the improvement files `~/Code/OpenNFS/PEPPERX_REQUIREMENTS.md` and
      `~/Code/OpenCIFS/PEPPERX_REQUIREMENTS.md` listing L1 to L7 with acceptance criteria.

Acceptance: decisions answered; library work is written down in the libraries' repositories.

Log:

- (none yet)

### L1. OpenNFS: caller identity in every request

Status: Not started · Depends on: FP0, FP21 · Size: M

- [ ] L1.1 `NfsCallerContext` with the fields listed in [Library gates](#library-gates).
- [ ] L1.2 Passed to every `INfsFileSystem`, capability, export, and mount-authorization call.
- [ ] L1.3 Library tests; release; CHANGELOG.

Acceptance: a host can deny a `WRITE` for uid 1000 and allow it for uid 0 on the same export.

Log:

- (none yet)

### L2. OpenNFS: one port for NFSv4 minors; RPC-with-TLS

Status: Not started · Depends on: FP0 · Size: L

- [ ] L2.1 Single listener dispatching NFSv4.0, 4.1 (and 4.2 when enabled) by minor version.
- [ ] L2.2 RPC-with-TLS: `AUTH_TLS` probe, STARTTLS upgrade, mutual TLS, certificate in `NfsCallerContext`.
- [ ] L2.3 Interop with Linux `tlshd` and `mount -o xprtsec=mtls`.
- [ ] L2.4 Release; CHANGELOG.

Acceptance: a Linux client mounts v4.1 and v4.0 on 2049, and with `xprtsec=mtls` the host sees the client certificate.

Log:

- (none yet)

### L3. OpenNFS: pluggable state store

Status: Not started · Depends on: FP0 · Size: L

- [ ] L3.1 `INfsStateStore` for client records, opens, share reservations, lock owners, locks; in-memory default.
- [ ] L3.2 Grace-period reclaim through the store.
- [ ] L3.3 Release; CHANGELOG.

Acceptance: two server instances sharing a test store refuse conflicting locks from two clients.

Log:

- (none yet)

### L4. OpenCIFS: asynchronous, handle-based storage seam

Status: Not started · Depends on: FP0, FP21 · Size: XL

- [ ] L4.1 `IOpenCifsFileSystem` as described in [Library gates](#library-gates).
- [ ] L4.2 The existing `OpenCifsServerShareBackend` becomes an adapter over it; all 433 cases still pass.
- [ ] L4.3 File IDs stable across renames.
- [ ] L4.4 Release; CHANGELOG.

Acceptance: an in-memory implementation passes the library's share tests without touching the local filesystem.

Log:

- (none yet)

### L5. OpenCIFS: per-session concurrency

Status: Not started · Depends on: L4 · Size: L

- [ ] L5.1 Storage calls outside `host.SyncRoot`; ordering per session and tree where required.
- [ ] L5.2 Concurrency stress test with a slow backend.
- [ ] L5.3 Release; CHANGELOG.

Acceptance: a backend call that takes 100 ms does not delay another session's request.

Log:

- (none yet)

### L6. OpenCIFS: credential resolver and session identity

Status: Not started · Depends on: FP0, FP21 · Size: M

- [ ] L6.1 `IOpenCifsCredentialResolver` returning the NT one-way function value or declining.
- [ ] L6.2 Session identity on every callback and storage call.
- [ ] L6.3 Explicit guest configuration with signing behavior documented.
- [ ] L6.4 Release; CHANGELOG.

Acceptance: a host authenticates users from its own store without giving the library plaintext passwords.

Log:

- (none yet)

### L7. OpenCIFS: externalized share modes, locks, and lease breaks

Status: Not started · Depends on: L4 · Size: L

- [ ] L7.1 Interfaces for share modes, byte-range locks, and lease state; in-memory default.
- [ ] L7.2 An external entry point to break a lease or oplock.
- [ ] L7.3 Release; CHANGELOG.

Acceptance: two server instances sharing a test store enforce share modes between them.

Log:

- (none yet)

### FP1. Filesystem namespace: schema, inodes, directory entries

Status: Not started · Depends on: FP0 · Size: XL

- [ ] FP1.1 `ContainerKindEnum` (Object, Filesystem); `containers.kind`; container create, manifests, backups, and
      rehydrate carry it.
- [ ] FP1.2 Migration with the tables in [Filesystem namespace](#filesystem-namespace) and their indexes.
- [ ] FP1.3 `IFilesystemMethods` (domain-specific, not CRUD) with handwritten SQL in `Queries/`.
- [ ] FP1.4 `FileChunk` value type and the reserved key namespace; `FsChunkIsolationSuite`.
- [ ] FP1.5 Root inode on creation; inode allocation.
- [ ] FP1.6 Memory mode refuses `Kind = Filesystem` with 409 (F6).
- [ ] FP1.7 Namespace manifests: inodes, directory entries, and chunk maps exported in batches to the `_system`
      namespace (`archive/STORAGE_BACKEND_PLAN.md` ST12.2) with a sequence number, so a rebuild from storage nodes restores the
      directory tree; the bound on what a rebuild can lose is documented, as for structured values.

Acceptance: a filesystem container can be created, listed, backed up, and rebuilt; no chunk key is visible anywhere.

Log:

- (none yet)

### FP2. File data: chunks, write-back, commit, truncate

Status: Not started · Depends on: FP1 · Size: XL

- [ ] FP2.1 `FileDataService`: chunk read with holes, chunk write, overlay of dirty ranges, commit transaction.
- [ ] FP2.2 Per-node write-back buffer with the flush triggers and limits in settings.
- [ ] FP2.3 Write verifier from the boot instance ID.
- [ ] FP2.4 Truncate and extend; sparse files.
- [ ] FP2.5 `FsDataSuite`.

Acceptance: 1 GiB written in 4 KiB sequential writes costs at most 1.05 GiB of chunk writes; concurrent writers on two
nodes lose no acknowledged byte.

Log:

- (none yet)

### FP3. Namespace operations

Status: Not started · Depends on: FP1 · Size: L

- [ ] FP3.1 Create, mkdir, symlink, hard link, remove, rmdir (empty only).
- [ ] FP3.2 Rename with replace, directory cycle check, lock order.
- [ ] FP3.3 Readdir with stable cookies (by name) and `EnumerationResult<T>` paging.
- [ ] FP3.4 Setattr: mode, uid, gid, times, size.
- [ ] FP3.5 Unlink while open: inode kept until the last open closes or its lease expires.
- [ ] FP3.6 `FsNamespaceSuite`.

Acceptance: `pjdfstest` passes through the REST API harness for the operations it covers.

Log:

- (none yet)

### FP4. Object view

Status: Not started · Depends on: FP2, FP3 · Size: L

- [ ] FP4.1 Path resolution in the object read, write, delete, head, and copy paths for filesystem containers.
- [ ] FP4.2 Depth-first listing in byte order with continuation tokens; delimiter roll-ups.
- [ ] FP4.3 S3 multipart into a filesystem container.
- [ ] FP4.4 RESP string commands on paths; structured types refused (F12).
- [ ] FP4.5 Events: an object event for every committed file change, with the path as key.
- [ ] FP4.6 `FsObjectViewSuite`; the S3 client matrix against a filesystem container.

Acceptance: the S3 client matrix passes against a filesystem container, and a file written over NFS (after FP7) is
listed and read over S3 at once.

Log:

- (none yet)

### FP5. Locks, opens, and share modes in PostgreSQL

Status: Not started · Depends on: FP1 · Size: L

- [ ] FP5.1 Migration: `fs_locks`, `fs_share_reservations`, `fs_opens` with lease expiry and owning node.
- [ ] FP5.2 Conflict checks, renewal, expiry, and release on node death (janitor).
- [ ] FP5.3 Implementations of L3's `INfsStateStore` (locks and shares) and L7's interfaces.
- [ ] FP5.4 `FsLockSuite`.

Acceptance: conflicting locks from clients on two nodes are refused; a dead node's locks are released after lease plus
grace.

Log:

- (none yet)

### FP6. Node filesystem REST API, OpenAPI, Postman, SDKs

Status: Not started · Depends on: FP2, FP3, FP5, FP21 · Size: L

- [ ] FP6.1 Routes in [Node filesystem API](#node-filesystem-api) in a route registrar class, typed models.
- [ ] FP6.2 Enumeration tests for the listing route (clamp at 1000, three pages by skip and token, `GET` equals
      `POST .../enumerate`, empty page).
- [ ] FP6.3 `docs/REST_API.md`, OpenAPI, Postman folder.
- [ ] FP6.4 SDK methods in C#, JavaScript, Python with tests and README sections.
- [ ] FP6.5 MCP tools for listing and reading files (paged), writing small files; `docs/MCP_API.md`.
- [ ] FP6.6 WebSocket operations for the filesystem API, in `WsOperationEnum`, with tests.

Acceptance: product checklist complete for REST, SDKs, Postman, and MCP.

Log:

- (none yet)

### FP7. NFS on a node

Status: Not started · Depends on: L1, L2, L3, FP6, FP21 · Size: L

- [ ] FP7.1 `NfsFrontend` hosting OpenNFS behind `Nfs.Enabled`; `INfsFileSystem`, capabilities, handles, id mapper
      over the filesystem services.
- [ ] FP7.2 Export management routes and storage; CIDR, read-only, squash.
- [ ] FP7.3 Mode-bit enforcement from AUTH_SYS identities.
- [ ] FP7.4 NFSv3 with MOUNT and NLM when `EnableV3`.
- [ ] FP7.5 Settings, environment overrides, PROXY protocol, analytics.
- [ ] FP7.6 `NfsNodeSuite`; Linux client harness.

Acceptance: a Linux client mounts a filesystem container over v4.1, passes `pjdfstest`, and builds a real project tree.

Log:

- (none yet)

### FP8. SMB on a node

Status: Not started · Depends on: L4 to L7, FP6, FP21 · Size: L

- [ ] FP8.1 `SmbFrontend` hosting OpenCIFS behind `Smb.Enabled` over `IOpenCifsFileSystem`.
- [ ] FP8.2 Share management; guest and node-local accounts (F9).
- [ ] FP8.3 DOS attributes and Windows times mapped to the inode.
- [ ] FP8.4 Settings, environment overrides, analytics.
- [ ] FP8.5 `SmbNodeSuite`; `smbtorture` and `mount.cifs` harness.

Acceptance: Windows, macOS, and Linux clients copy, rename, and edit files on a share; cross-protocol suite passes.

Log:

- (none yet)

### FP9. NFS through Warden

Status: Not started · Depends on: FP7 · Size: L

- [ ] FP9.1 `DataPlane/Nfs` in Warden hosting OpenNFS with RPC-with-TLS required.
- [ ] FP9.2 Client certificate registration on credentials (management API, dashboard, audit).
- [ ] FP9.3 POSIX uid and gid on users and credentials, allocated per tenant (migration in all four providers).
- [ ] FP9.4 `ClassifyNfs`, scope map rows, coverage evaluation.
- [ ] FP9.5 Tenant export mapping to backend containers; node filesystem API client with connection reuse and an
      attribute cache invalidated by events.
- [ ] FP9.6 `WardenNfsSuite`; breach-suite rows.
- [ ] FP9.7 Warden Postman folders for certificate registration and tenant export settings; `ROUTES.md` rows.

Acceptance: a tenant's client mounts with its certificate, sees only its containers, and is refused (and audited) on an
operation its role does not allow.

Log:

- (none yet)

### FP10. SMB through Warden

Status: Not started · Depends on: FP8 · Size: L

- [ ] FP10.1 `DataPlane/Smb` hosting OpenCIFS with signing and encryption required, dialect floor 3.0.2.
- [ ] FP10.2 Credential resolver over Warden credentials (NT hash derived from the decrypted secret, never stored).
- [ ] FP10.3 `ClassifySmb`, scope map rows, coverage evaluation.
- [ ] FP10.4 Share names as tenant container names; node API client as in FP9.5.
- [ ] FP10.5 `WardenSmbSuite`; breach-suite rows.

Acceptance: Windows 11 with default policies connects with an access key and secret; operations follow RBAC.

Log:

- (none yet)

### FP11. Object-mode exports of ordinary containers

Status: Not started · Depends on: FP7, FP8 · Size: M

- [ ] FP11.1 Read-only object-mode exports: directories synthesized from `/` delimiters, files are objects, attributes
      from object metadata.
- [ ] FP11.2 [HUMAN] Decide whether to offer writes in object mode (whole-object writes at close, directory rename
      refused) or stay read-only.
- [ ] FP11.3 Tests and documented limits.

Acceptance: an existing S3 bucket can be mounted read-only over NFS and SMB and browsed.

Log:

- (none yet)

### FP12. Change notification and cache coherence

Status: Not started · Depends on: FP7, FP8 · Size: M

- [ ] FP12.1 SMB `CHANGE_NOTIFY` driven by `ObjectEventBus` for filesystem changes from any protocol and node.
- [ ] FP12.2 NFS change attribute correctness across protocols; Warden attribute cache invalidation.
- [ ] FP12.3 Tests across two nodes.

Acceptance: Windows Explorer refreshes when a file is added over S3.

Log:

- (none yet)

### FP13. Delegations, oplocks, and leases

Status: Not started · Depends on: FP12, L3, L7 · Size: L

- [ ] FP13.1 Cluster-wide caching state in PostgreSQL; grant only when no conflicting state exists anywhere.
- [ ] FP13.2 Recall and break through events, with timeouts and revocation.
- [ ] FP13.3 Tests; benchmark the interactive workloads before and after.

Acceptance: a delegated file written by another client over any protocol is recalled before the write is applied.

Log:

- (none yet)

### FP14. Telemetry, analytics, Grafana

Status: Not started · Depends on: FP7, FP8 · Size: M

- [ ] FP14.1 `AnalyticsProtocolEnum.Nfs` and `.Smb`; operation registry entries; dashboards' protocol filters.
- [ ] FP14.2 Metrics and spans in [Telemetry and analytics](#telemetry-and-analytics); `docs/TELEMETRY.md`.
- [ ] FP14.3 `pepperx-files.json`; Warden protocol dashboards; provisioned alert rules listed in the
      [Product checklist](#product-checklist).

Acceptance: an operator can see which operations are slow and whether chunk rewrites dominate.

Log:

- (none yet)

### FP15. Dashboards

Status: Not started · Depends on: FP6, FP9, FP10, FP20 · Size: L

- [ ] FP15.1 Route inventory before building.
- [ ] FP15.2 Node dashboard: filesystem container creation, file browser (tree, upload, download, rename, delete),
      exports and shares pages, Connect page with mount commands for each client.
- [ ] FP15.3 Warden dashboard: certificate registration for NFS, SMB connection instructions per credential, tenant
      export and share views.
- [ ] FP15.4 Six languages; responsive, accessibility, empty, loading, and error states; Playwright coverage.

Acceptance: a user can go from nothing to a mounted share using only the dashboard.

Log:

- (none yet)

### FP16. Conformance and interoperability testing

Status: Not started · Depends on: FP7 to FP10 · Size: L

- [ ] FP16.1 `tests/files/` harnesses in [Tests](#tests) with `.sh` and `.bat` pairs.
- [ ] FP16.2 pynfs and `smbtorture` expected-failure lists, each failure explained or fixed.
- [ ] FP16.3 Node failover: client moves to another node, reclaims locks in grace.
- [ ] FP16.4 [HUMAN] Manual Windows and macOS matrix.

Acceptance: harnesses run green from a clean checkout; the manual matrix is recorded.

Log:

- (none yet)

### FP17. Benchmarks

Status: Not started · Depends on: FP7, FP8 · Size: M

- [ ] FP17.1 Arms in `bench/` for NFS and SMB on a node and through Warden, with S3 and local knfsd as references.
- [ ] FP17.2 H-F1 to H-F7 measured; images rebuilt every pass; results and analysis in `docs/FILES.md`.

Acceptance: each hypothesis has a measured answer.

Log:

- (none yet)

### FP18. Compose, load balancing, documentation, rollout

Status: Not started · Depends on: all others · Size: M

- [ ] FP18.1 Ports in `docker/compose.yaml` and `compose.warden.yaml` (commented out by default), Switchboard listeners
      with source-hash (NFS) and least connections (SMB); healthchecks unchanged (HTTP).
- [ ] FP18.2 Set `LoadBalancing` explicitly on every Warden TCP endpoint (fixes the RESP and MCP over TCP round-robin
      default too).
- [ ] FP18.3 `docs/FILES.md` (model, semantics, limits, clients, security); updates to `README.md`, both
      `DOCKERHUB_README.md` files, `WARDEN.md`, `HIGH_AVAILABILITY.md`, `REST_API.md`.
- [ ] FP18.4 CHANGELOG entries; [HUMAN] version proposal.
- [ ] FP18.5 Simulated user session (`SIMULATED_USER_TESTING.md`) covering file journeys before M3 ships.

Acceptance: an operator enables NFS from the docs alone and mounts from a client.

Log:

- (none yet)

### FP19. Memory mode

Status: Not started · Depends on: FP0 (F6) · Size: L

- [ ] FP19.1 [HUMAN] Confirm whether Memory mode should support filesystem containers.
- [ ] FP19.2 If yes: in-memory inode, dirent, and chunk structures under the container gate and key stripes, counted
      against the memory limit; same suites with the Memory target.

Acceptance: as decided.

Log:

- (none yet)

### FP20. UX design pass

Status: Not started · Depends on: FP0 · Size: M

- [ ] FP20.1 [HUMAN] Assign the UX designer; record who in the Log.
- [ ] FP20.2 Walk the journeys in [Design reviews](#design-reviews) against the current product and the plan.
- [ ] FP20.3 Write `design/files/UX.md` with the contents listed in [Design reviews](#design-reviews).
- [ ] FP20.4 Review with the maintainer; fold changes into this plan, striking out what they replace.

Acceptance: every journey has a design, every new page and dialog has a wireframe and all its states, and the plan agrees with the design.

Log:

- (none yet)

### FP21. DX design pass

Status: Not started · Depends on: FP0 · Size: M

- [ ] FP21.1 [HUMAN] Assign the DX reviewer; record who in the Log.
- [ ] FP21.2 Write `design/files/DX.md` with the contents listed in [Design reviews](#design-reviews).
- [ ] FP21.3 The reviewer writes each DX task against the design in all three SDKs and with curl, and records friction.
- [ ] FP21.4 Fold changes into this plan, striking out what they replace.

Acceptance: every route, tool, setting, and error has an example and an agreed name, and the DX tasks read naturally in all three SDKs.

Log:

- (none yet)

### FP22. UX validation against the implementation

Status: Not started · Depends on: FP15, FP16 · Size: M

- [ ] FP22.1 Walk every journey on the running product; write `user-testing/{date}-files-ux.md`.
- [ ] FP22.2 File every Blocker and Major as a task in the item it belongs to; fix; re-run the affected journeys.
- [ ] FP22.3 Repeat for each milestone that ships new UI.

Acceptance: a report exists for each milestone, and no Blocker or Major is open.

Log:

- (none yet)

### FP23. DX validation against the implementation

Status: Not started · Depends on: FP6, FP7, FP8, FP9, FP10 · Size: M

- [ ] FP23.1 Do every DX task from the docs alone in all three SDKs, Postman, and curl; write `user-testing/{date}-files-dx.md`.
- [ ] FP23.2 Provoke every documented error and judge its message; fix what does not say what to do.
- [ ] FP23.3 File, fix, and re-run as for UX; repeat for each milestone that ships new API.

Acceptance: a report exists for each milestone, and no Blocker or Major is open.

Log:

- (none yet)

### FP24. Architecture document and block diagrams

Status: Not started · Depends on: FP0 · Size: M

`docs/ARCHITECTURE.md` is the one place that shows how PepperX fits together, with a block diagram for every deployment
mode. Diagrams are Mermaid blocks in the document, so they render on GitHub and change in reviewable diffs. Whichever
of the three plans starts first creates the document; the others update it. Every diagram is kept true to the code:
target diagrams live in the design folder until the code they describe ships.

Deployment modes this plan draws or changes: every mode gains NFS and SMB listeners on the controller (Memory shows them refused until FP19 decides otherwise); behind Warden, NFS and SMB terminate at Warden, which calls the controller's filesystem API.

- [ ] FP24.1 If `docs/ARCHITECTURE.md` does not exist, create it from the product as it is today: components
      (controllers, PostgreSQL, extent storage, Switchboard, Warden, dashboards, telemetry), the protocols each exposes,
      where metadata and payloads live, the write and read paths, and one block diagram per deployment mode in use
      today (Memory; Durable with the shared extent volume; either one behind Warden).
- [ ] FP24.2 Draw the target block diagrams for every mode this plan changes in `design/files/ARCHITECTURE.md`, before
      the UX and DX design passes close, so both reviews work from them.
- [ ] FP24.3 Add diagrams for the filesystem namespace (PostgreSQL tables and chunk extents on storage nodes), a partial write through the write-back buffer to a committed chunk, lock state across controllers, and the Warden NFS and SMB path with identity, authorization, and tenant mapping.
- [ ] FP24.4 At each milestone, move what shipped from the target diagrams into `docs/ARCHITECTURE.md`, redraw every
      mode it changed, and remove what no longer exists. The document never describes something that is not built.
- [ ] FP24.5 `README.md` has an Architecture section that explains the deployment modes in a few paragraphs, shows the
      default mode's diagram, and links to `docs/ARCHITECTURE.md`; `docs/README.md` lists it; both
      `DOCKERHUB_README.md` files link to it by its GitHub URL. Updated whenever FP24.4 changes a mode.
- [ ] FP24.6 The DX validation reviewer checks each diagram against the shipped compose files and settings: every
      service, port, and volume in a compose file appears in its mode's diagram, and nothing appears that is not there.

Acceptance: `docs/ARCHITECTURE.md` has a current block diagram for every deployment mode, matches what is built, and is
introduced and linked from the README.

Log:

- (none yet)

### FP25. Snapshots over NFS and SMB

Status: Not started · Depends on: FP7, FP8, `archive/SNAPSHOTS_AND_CLONES_PLAN.md` SN4 · Size: M

Moved from `archive/SNAPSHOTS_AND_CLONES_PLAN.md` SN15 on 2026-12-20. Snapshots themselves (capture, reading in place, clones,
rollback) are built by that plan; this item exposes them to file clients.

- [ ] FP25.1 Snapshots of filesystem containers capture inode, dirent, and chunk rows (chunks are extents, so
      snapshot references apply).
- [ ] FP25.2 NFS `.snapshot/{name}/` read-only directory (OpenNFS).
- [ ] FP25.3 SMB Previous Versions (`FSCTL_SRV_ENUMERATE_SNAPSHOTS`, `@GMT-` tokens) (OpenCIFS; check library support first).
- [ ] FP25.4 Tests with Linux and Windows clients.

Acceptance: a Windows user restores a file from Previous Versions; a Linux user copies one out of `.snapshot`.

Log:

- (none yet)

## Rollout

1. **M1**: NFS on nodes, off by default, documented as preview.
2. **M2**: SMB on nodes, preview.
3. **M3**: Warden NFS and SMB, off by default; preview label removed from node NFS once FP16 is green.
4. **Mixed versions**: the new tables are additive. A node without FP1 must not serve a filesystem container's object
   view, since it would see no files; `containers.kind` makes an older node refuse such containers (it treats an unknown
   kind as an error), and the upgrade notes say to upgrade every node before creating one.
5. **Turning it off**: disable the listeners; filesystem containers stay readable over the object protocols.

## Risks

| Risk | Likelihood | Effect | Response |
|---|---|---|---|
| Library work is larger than planned (L4 especially) | High | Delay to SMB | SMB is M2, NFS ships first |
| POSIX corner cases (rename races, unlink while open) | High | Data loss or client errors | `pjdfstest`, pynfs, explicit suites, inode-ordered locking |
| Chunk rewrite amplification for random writes | High | Slow for databases and VM images | Non-goal stated; write-back buffers; chunk size per filesystem |
| PostgreSQL load from metadata-heavy workloads | Medium | Slow `git` and builds | Attribute caching, FP13 delegations, measured in FP17 |
| Chunk keys leak into object listings | Medium | Confusing output, broken clients | `FsChunkIsolationSuite` guard |
| Windows guest restrictions make node SMB awkward | Certain | Support questions | F9, documentation of client settings |
| NFS without Kerberos through Warden limits enterprise use | Medium | Adoption | RPC-with-TLS first, Kerberos as a follow-on |
| Lock state lost on node failure | Medium | Lock violations | Locks in PostgreSQL, grace period, reclaim tests |

## Relationship to the other plans

`archive/STORAGE_BACKEND_PLAN.md` stores chunk extents like any other extent, so filesystems inherit replication, erasure
coding, and repair. `archive/SNAPSHOTS_AND_CLONES_PLAN.md` snapshots a filesystem container as a set of inode, dirent, and chunk
rows. ~~That item lives in the snapshots plan.~~ Exposing snapshots to file clients moved here as FP25 on 2026-12-20
(it was the snapshots plan's SN15), because this plan builds the NFS and SMB frontends.

## Requirements compliance and divergences

| Requirement | This plan's position | Why |
|---|---|---|
| Four database providers | Filesystem tables PostgreSQL only; Warden's new user and credential columns in all four | Node Durable mode is PostgreSQL only; Warden supports four providers and keeps doing so. |
| Watson 7 | Watson 8 | Repository precedent. |
| Request history per request | One entry per connection plus denials for NFS and SMB | The RESP precedent; per-operation rows would be the bottleneck. |
| Test projects, CI, `benchmarks/`, Postman location | Repository precedent as in `archive/WARDEN_PLAN.md` | As recorded there. |
| `AUTHENTICATION.md` signed requests | NTLMv2 for SMB and mTLS for NFS | Protocol-native mechanisms; the access key and secret pair remains the credential, and the raw secret never crosses the wire. |
| `AUTHENTICATION.md` operation scope mapping | `ClassifyNfs` and `ClassifySmb` with coverage evaluation | Satisfied: every operation is statically mapped; unmapped is denied. |
| No unbounded collections | Directory listings over REST and MCP are paged; NFS `READDIR` and SMB `QUERY_DIRECTORY` page by protocol cookies | Satisfied. |

Everything else in `CODE_STYLE.md`, `BACKEND_ARCHITECTURE.md`, `TELEMETRY_REQUIREMENTS.md`,
`REPOSITORY_REQUIREMENTS.md`, `DASHBOARD_STYLE_AND_USABILITY.md`, `I18N.md`, `VERSIONING.md`, and `WRITING_DOCUMENTS.md`
applies as written.

## Evidence and unverified claims

**Read on 2026-12-18:** OpenNFS and OpenCIFS READMEs, seams, options, and testing gaps; Hydra's NFS adapter and its
rewrite-on-mutation content service; PepperX's object model, listing, conditional writes, events, hosting, settings,
analytics, Warden's data plane, authentication, scope map, coverage suite, and namespace service.

**Not verified:**

- That OpenNFS lacks RPC-with-TLS (the README does not mention it; the source was not searched exhaustively).
- Linux `tlshd` behavior with OpenNFS (L2.3).
- Windows 11 24H2 default policy details for guest access and signing, as stated in F9; to be checked against Microsoft's
  current documentation in FP0.
- Every performance target (FP17).
- The cost of the depth-first listing for very wide directories under S3 paging.
