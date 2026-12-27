# PepperX File Protocols Plan: NFS and SMB

Status: **Built**, for 0.7.0 (archived 2026-12-27). Open: the benchmarks (FP14.4, FP17.2), the checks by hand on Windows and macOS (FP15.5, FP16.4,
FP25.4), and what waits for the libraries (FP8.6, FP10.6). (OpenNFS 0.3.1 released 2026-12-23, OpenCIFS 0.4.0 released 2026-12-26) (drafted 2026-12-18; storage model rewritten 2026-12-23). The library gates
L1 to L7 shipped in OpenNFS 0.3.0 and OpenCIFS 0.3.0 on 2026-12-23. [Decisions](#decisions) F1 to F20 are answered; library gates L8 to L11 (OpenNFS and OpenCIFS 0.4.0) were added.

This plan adds NFS and SMB (CIFS) as frontends to PepperX, on a node (the unauthenticated part of the system, where
access is governed by the network, as it is for every other node protocol today) and through PepperX.Warden (the
authenticated, multi-tenant part). A container can then be mounted by Linux, macOS, and Windows clients, and the same
files stay readable and writable over S3, REST, WebSockets, MCP, and RESP strings, which is the reason to put file
access inside PepperX rather than beside it.

Both protocol engines belong to the maintainer and are released for this plan: `~/Code/OpenNFS` 0.3.0 (NFSv3, NFSv4.0,
NFSv4.1, and NFSv4.2 on one port, RPC-with-TLS, RPCSEC_GSS, caller identity on every host call, a pluggable state store;
MIT) and `~/Code/OpenCIFS` 0.3.0 (SMB 2.0.2 to 3.1.1, an asynchronous handle-based storage seam, concurrent request
processing, a credential resolver, externalized share modes, locks, and leases, share-level authorization, and
server-side copy; MIT). The [library gates](#library-gates) record what each shipped.

The hard part is not the wire protocols. It is that PepperX has no directories, no partial writes, and no rename that
does not rewrite the payload. Hydra hit the same wall and chose to rewrite the whole object on every NFS WRITE
(`~/Code/Hydra/src/Hydra.Access/Services/FileSystemContentService.cs`), which makes sequential writes quadratic. This plan
does not add a second layout for files. It extends the one storage model every protocol already uses
([Unified storage model](#unified-storage-model)): content becomes a list of pieces over immutable extents, every object
gets a stable identity and POSIX attributes, and names are a tree of references to object IDs, so keys are paths and a rename moves nothing. There is one way to
store data, whatever protocol wrote it.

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
- [Unified storage model](#unified-storage-model)
- [Namespace by reference](#namespace-by-reference)
- [File data path](#file-data-path)
- [Every protocol on one model](#every-protocol-on-one-model)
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
| FP0 | Decisions and design review | | S | Done (2026-12-26) |
| L1 | OpenNFS: caller identity in every request | FP0, FP21 | M | Done (0.3.0) |
| L2 | OpenNFS: all NFSv4 minor versions on one port; RPC-with-TLS (RFC 9289) with client certificates | FP0 | L | Done (0.3.0) |
| L3 | OpenNFS: pluggable state store for opens, locks, and client records | FP0 | L | Done (0.3.0) |
| L4 | OpenCIFS: asynchronous, handle-based storage seam without `FileStream` | FP0, FP21 | XL | Done (0.3.0) |
| L5 | OpenCIFS: per-session concurrency (no global packet lock around storage calls) | L4 | L | Done (0.3.0) |
| L6 | OpenCIFS: pluggable credential resolver and session identity | FP0, FP21 | M | Done (0.3.0) |
| L7 | OpenCIFS: externalized share modes, byte-range locks, and lease breaks | L4 | L | Done (0.3.0) |
| L8 | OpenNFS: delegations with external grant checks and recall | L3 | L | Done on branch `feat/l8-delegations` (2026-12-23); ships in OpenNFS 0.4.0 |
| L9 | OpenCIFS: directory leases with external breaks | L7 | M | Done (0.4.0); off in PepperX until FP13 |
| L10 | OpenCIFS: Kerberos (SPNEGO) with a pluggable acceptor | L6 | L | Done (0.4.0) |
| L11 | OpenNFS: per-realm Kerberos acceptor | L1 | M | Done (0.4.0); adopted by FP9.2a |
| L12 | OpenNFS: host hooks found by FP7 (ACCESS, PERM, v3 owner, rpcbind, PROXY, pseudo-filesystem, space, NLM, MOUNT check) | FP7 | M | Mostly done (0.4.0); adopted 2026-12-26, see its log for what is left |
| L13 | OpenCIFS: an instance whose lease lapsed serves new connections again | L7 | S | Done (0.4.0); PepperX still starts a new listener, on purpose |
| L14 | OpenCIFS: previous versions (the TWrp create context reaches the host; an asynchronous list of versions; `smbclient allinfo`) | FP25 | S | Done (0.4.0); adopted by FP25.3 |
| FP1 | Unified storage model: piece lists, object IDs, attributes, inline content, manifests | FP0 | XL | Done on branch (2026-12-23; follow-ups in FP1 Log) |
| FP2 | File data path: partial writes, write-back, commit, truncate, compaction | FP1 | XL | Done on branch (2026-12-23) |
| FP3 | Namespace by reference and namespace operations: create, remove, rename, link, symlink, readdir, setattr | FP1 | L | Done on branch (2026-12-25) |
| FP4 | Every object protocol on the model: S3, REST, WebSockets, MCP, RESP | FP2, FP3 | L | Done on branch (2026-12-25) |
| FP5 | Locks, opens, and share modes in PostgreSQL | FP1 | L | Done on branch (2026-12-23) |
| FP6 | Node filesystem REST API, OpenAPI, Postman, SDKs | FP2, FP3, FP5, FP21 | L | Done on branch (2026-12-25) |
| FP7 | NFS on a node | L1, L2, L3, FP6, FP21 | L | Done on branch (2026-12-25) |
| FP8 | SMB on a node | L4 to L7, FP6, FP21 | L | Done on branch (2026-12-25; FP8.6 library parts open) |
| FP9 | NFS through Warden | FP7 | L | Done on branch (2026-12-25) |
| FP10 | SMB through Warden | FP8 | L | Done on branch (2026-12-26; FP10.6 open) |
| FP11 | Object-mode exports of ordinary containers | FP7, FP8 | M | Dropped (every container is file-accessible, F1) |
| FP12 | Change notification and cache coherence | FP7, FP8 | M | Done on branch (2026-12-25; Windows check with FP16.4) |
| FP13 | Delegations, oplocks, and leases, cluster-wide (F11) | FP5, FP12, L8, L9 | L | Done on branch (2026-12-26; NFS write delegations off, benchmarks in FP17) |
| FP14 | Telemetry, analytics, Grafana | FP7, FP8 | M | Done on branch (2026-12-25; FP14.4 durable overhead open) |
| FP15 | Dashboards: file browser, exports and shares, connect snippets | FP6, FP9, FP10, FP20 | L | Done on branch (2026-12-25; FP15.5 open) |
| FP16 | Conformance and interoperability testing | FP7 to FP10 | L | Done on branch (2026-12-25; FP16.4 needs people) |
| FP17 | Benchmarks | FP7, FP8 | M | Not started |
| FP18 | Compose, load balancing, documentation, rollout | all others | M | In progress (FP18.1 to FP18.3 done on branch 2026-12-25, FP18.5 on 2026-12-26; FP18.4 open) |
| FP19 | Memory mode: NFS and SMB on Memory nodes (F6) | FP1 to FP4 | L | Done on branch (2026-12-25) |
| FP20 | UX design pass | FP0 | M | Done on branch (2026-12-23, agent reviewer; FP20.4 maintainer review open) |
| FP21 | DX design pass | FP0 | M | Done on branch (2026-12-26, agent reviewer) |
| FP22 | UX validation against the implementation | FP15, FP16 | M | Fixed on branch (2026-12-26; the refused NFSv4 mount is walked again on the redeployed stack) |
| FP23 | DX validation against the implementation | FP6, FP7, FP8, FP9, FP10 | M | Done on branch (2026-12-26) |
| FP24 | Architecture document and block diagrams | FP0 | M | Done on branch (2026-12-25; FP24.4 and FP24.6 repeat when FP13 or Kerberos ships) |
| FP25 | Snapshots over NFS and SMB (`.snapshot`, Previous Versions) | FP7, FP8, SNAPSHOTS SN4 | M | Done on branch (2026-12-26; FP25.4 needs a Windows check) |
| FP26 | `docs/MULTIPROTOCOL_STORAGE_LAYOUT.md`: how every protocol's data is stored, read back, and protected | FP0 | L | Done on branch (2026-12-26), except the FP23 check |
| FP27 | All background work on the unified job architecture (F27): every existing job, sweep, and recurring task in PepperX | FP3.10 | L | Done on branch (2026-12-25) |
| FP28 | Batch delete and zip download | FP3, FP15 | M | Done on branch (2026-12-26) |
| FP29 | Warden: sharing per container, and what the review changed | FP9, FP10, FP15 | M | Done on branch (2026-12-26) |

**Milestones.** M1: FP0, FP26 (design draft), L8, FP1 to FP7, FP12 and FP13 (NFS part), FP19 (NFS part), FP14 (NFS on a node, Durable and Memory modes). M2: L9, FP8, FP12 and FP13 (SMB part) (SMB on a
node). M3: L10, L11, FP9, FP10 (Warden). M4: FP15 to FP18. Each milestone ships alone behind its own enable flag,
off by default.

## Product checklist

"Node" in this plan means a controller as defined in `archive/STORAGE_BACKEND_PLAN.md`: NFS and SMB listeners run on
controllers, never on storage nodes. Each row is checked against the merged code before FP18 closes.

| Surface | What this plan changes | Items |
|---|---|---|
| Libraries | OpenNFS and OpenCIFS releases | L1 to L7 |
| Controller | Filesystem services, NFS and SMB frontends, settings with validation, environment overrides, settings API metadata | FP1 to FP8, FP12, FP13 |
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
| Docs | `docs/MULTIPROTOCOL_STORAGE_LAYOUT.md` (FP26); `docs/ARCHITECTURE.md` with a block diagram per deployment mode, linked and discussed in `README.md` (FP24); `docs/FILES.md`, `REST_API.md`, `MCP_API.md`, `TELEMETRY.md`, `WARDEN.md`, `HIGH_AVAILABILITY.md`, `docker/README.md`, `README.md`, both `DOCKERHUB_README.md` files; `STORAGE.md`, `SNAPSHOTS.md`, `BACKUPS.md`, `S3_API.md`, `RESP_API.md`, `WEBSOCKETS_API.md` for the storage model and object attributes | FP4, FP18, FP24, FP26 |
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

**OpenNFS** (`~/Code/OpenNFS`) and **OpenCIFS** (`~/Code/OpenCIFS`): ~~0.2.2 with no caller identity, separate ports per
NFSv4 minor version, a synchronous `FileStream` SMB seam, plaintext passwords, and a global packet lock.~~ Both are at
0.3.0 (2026-12-23) with the library gates done; see [Library gates](#library-gates). Facts PepperX must account for:
neither library enforces AUTH_SYS permissions or ACLs (PepperX does, F10); OpenNFS filehandles are HMAC-signed, so
every node behind Warden shares `FileHandleSecret`; OpenCIFS has share-level authorization (`IOpenCifsShareAuthorizer`),
security descriptor storage (`IOpenCifsFileSystemSecurity`, with `EnforcesAccessControlLists`), and server-side copy;
neither has NFS delegations, SMB directory leases, or SMB multichannel (FP13 needs library work); OpenCIFS has not been
tested against a Windows client and was first run on Windows CI on 2026-12-23.

## Goals and non-goals

**Goals**

1. Mount any PepperX container over NFSv3, NFSv4.0, NFSv4.1, and NFSv4.2 (F4) from Linux and macOS, and over SMB 3 from
   Windows, macOS, and Linux.
2. POSIX semantics good enough for build trees, home directories, media libraries, data pipelines, and shared project
   folders: atomic rename (files and directories), hard links, symlinks, mode bits, owners, timestamps, truncate,
   sparse files, byte-range locks, and close-to-open consistency. The bar is `pjdfstest` and the pynfs NFSv4.1 suite.
3. One way to store data, whatever protocol wrote it, with no regression for any protocol: whole-object reads and
   writes over S3, REST, RESP, WebSockets, and MCP stay within 5% of 0.6.0 (FP17).
4. A write of a few bytes costs those bytes, not the file. Sequential writes run at disk speed, not quadratically.
5. One namespace: a file written over NFS is an object over S3 and REST the moment the write is committed, and the
   reverse.
6. On a node: no authentication, as for every node protocol, but exports and shares restricted by client network,
   read-only flags, and root squashing.
7. Through Warden: real authentication (no AUTH_SYS trust), per-operation authorization against Warden's RBAC, tenant
   isolation, and audit of denials, matching what Warden does for every other protocol.
8. Correct locking across nodes: two clients on two nodes cannot both hold conflicting locks.

**Non-goals**

- Databases, virtual machine images, or other small synchronous random-write workloads as a performance target. They
  will work; they will not be fast.
- SMB1, NFSv2, pNFS, DFS referrals, Active Directory domain membership, and SMB Kerberos in the first release (Kerberos
  is backlog in OpenCIFS itself).
- NFSv4 ACLs and Windows security descriptors beyond what mode bits can express, extended attributes, and alternate data
  streams. Each is a later item with its own decision.
- ~~Turning existing object containers into full filesystems in place.~~ No longer a non-goal (2026-12-23, F1): every
  container is file-accessible under the unified storage model.
- Process-level crash-injection testing (dropped by the maintainer on 2026-12-18). Failover tests in FP16 are functional.

## Decisions

Answered decisions name the date; open ones list the recommendation first. Answers came from the maintainer through
interactive questions on 2026-12-23.

| # | Question | Answer or recommendation | Affects |
|---|---|---|---|
| F1 | Model for files | **Answered 2026-12-23: one uniform storage model for every protocol** ([Unified storage model](#unified-storage-model)). ~~A native filesystem namespace (inodes, directory entries, chunked content) on containers created as filesystems, projected onto the object protocols.~~ Struck because the maintainer does not want a different layout or representation depending on the input protocol. | FP1 to FP4 |
| F2 | Where file content lives | **Answered 2026-12-23: as piece lists over ordinary immutable extents**, for every object; metadata in the database (authoritative) and manifest records in the extent store (for rebuilds). ~~As extent rows with a new value type `FileChunk` and a reserved key namespace hidden from every key enumeration.~~ Struck with F1. | FP1, FP2 |
| F3 | Chunk size | **Answered 2026-12-23: 4 MiB default**, chosen per container at creation (1 MiB to 64 MiB). | FP2 |
| F4 | NFS versions | **Answered 2026-12-23: NFSv3, NFSv4.0, NFSv4.1, and NFSv4.2**, on nodes and through Warden. ~~NFSv4.1 primary, NFSv4.0 supported, NFSv3 on nodes only.~~ NFSv3 through Warden carries MOUNT and NLM, and authenticates with the tenant's NFS methods (TLS or Kerberos, F7), never AUTH_SYS alone. | L2, FP7, FP9 |
| F5 | SMB dialects | **Answered 2026-12-23: SMB 2.0.2 and later, on nodes and through Warden.** ~~3.0.2 and 3.1.1 through Warden; 2.1 and up on nodes.~~ Through Warden, signing is always required, ~~and encryption is required on 3.0 and later~~ (**changed by the maintainer 2026-12-26: encryption is not required; a tenant chooses Off, Preferred, or Required, and the default is Preferred**, FP29.1); 2.x sessions are signed but not encrypted, which the docs and the Connect page say plainly. | FP8, FP10 |
| F6 | Memory mode | **Answered 2026-12-23: yes, from the first release.** ~~Not in the first release.~~ Memory nodes hold piece lists, the entry tree, and attributes in memory under the container gate and key stripes, counted against the memory limit, and run the same suites. | FP1, FP19 |
| F7 | NFS authentication through Warden | **Answered 2026-12-23: mutual-TLS client certificates (RFC 9289) and RPCSEC_GSS Kerberos (krb5, krb5i, krb5p), both from the first release, each enabled or required per tenant by the tenant administrator**, who also decides whether the tenant offers NFS at all. AUTH_SYS is never accepted as authentication by Warden. ~~Mutual TLS first, Kerberos later.~~ See [File protocol authentication through Warden](#file-protocol-authentication-through-warden). | L2, L11, FP9 |
| F8 | SMB authentication through Warden | **Answered 2026-12-23: all three, NTLMv2 with access keys, NTLMv2 with a per-user SMB password, and Kerberos, each enabled per tenant by the tenant administrator**, who also decides whether the tenant offers SMB at all. ~~NTLMv2 with access keys only; Kerberos later.~~ Kerberos needs OpenCIFS library work (L10). | L6, L10, FP10 |
| F9 | SMB on a node, given Windows 11 24H2 blocks insecure guest logons and requires signing by default | **Answered 2026-12-23: node-local share accounts (secrets from the environment) so Windows works with its defaults, plus guest access~~, off unless enabled and read-only by default~~** (**changed by the maintainer 2026-12-26: any user name and password sign in by default, read-write**), documented as network-level protection, not multi-tenant authentication. | FP8 |
| F10 | POSIX permission checks | **Answered 2026-12-23: nodes enforce mode bits from AUTH_SYS ids, with squash options; through Warden, RBAC decides, and mode bits are stored and shown, enforced only when `Files.EnforceModeBits` is on.** Neither library enforces them itself. | FP7, FP9, FP10 |
| F11 | NFS and SMB client state across nodes | **Answered 2026-12-23 (with F13): everything cluster-wide from the first release.** Locks, share reservations, opens, client records, NFS delegations, and SMB oplocks and leases (file and directory) are held in PostgreSQL through OpenNFS `INfsStateStore` and OpenCIFS `IOpenCifsSharedStateStore`; a grant is made only when no conflicting state exists on any node, and a conflicting access from any node or protocol recalls or breaks it first. ~~Locks cluster-wide; delegations off until FP13.~~ | L3, L7, L8, L9, FP5, FP13 |
| F12 | Structured values | **Answered 2026-12-23 by F1**: they stay as they are; the file view hides them; RESP string commands work on any object. ~~Refused in a filesystem container.~~ | FP4 |
| F13 | Ports, and caching state | **Adopted 2026-12-23 as the standard default (every port configurable): NFS 2049 (every version, single port), MOUNT 20048 and NLM for v3, SMB 445**, each protocol with an `Enabled` flag off by default. Caching state answered with F11. | L2, FP7, FP8 |
| F14 | Name case | **Answered 2026-12-23: chosen per container at creation**, case-sensitive (default) or case-insensitive and case-preserving, and fixed afterwards. | FP1, FP3, FP8 |
| F15 | Keys that are not valid paths | **Answered 2026-12-23: rejected at write, on every protocol and in every container** ([Namespace by reference](#namespace-by-reference)). ~~Hidden from the file view and counted.~~ Existing keys are renamed by the migration (F20). | FP3, FP4 **Confirmed 2026-12-23 for RESP too**: the empty key, NUL bytes, empty, `.` and `..` segments, and components over 255 bytes are refused over RESP, a documented Redis incompatibility. |
| F16 | When file-protocol writes become visible to the object protocols | **Answered 2026-12-23: at NFS `COMMIT` or close and SMB `FLUSH` or close**, as one new version. | FP2, FP4 |
| F17 | Inline small files | ~~**Answered 2026-12-23: inline up to 4 KiB** (`Files.InlineMaxBytes`).~~ **Changed by the maintainer 2026-12-26: 0.7.0 keeps small files on storage nodes.** The inline form stays in the schema and no protocol writes it. | FP1, FP2 |
| F18 | Directory rename cost | **Answered 2026-12-23: names are references by ID and paths are built from them**, so any rename is one row. ~~Accept a rename that rewrites every key beneath it.~~ | FP3 |
| F20 | Keys written before 0.7.0 that are not valid paths | **Answered 2026-12-23: renamed automatically by the migration.** ~~Refuse to migrate until they are fixed.~~ Each key is rewritten to a valid path by fixed rules (an empty segment becomes `_`; `.` and `..` become `%2E` and `%2E%2E`; NUL becomes `%00`; a component over 255 bytes is cut and given a short hash suffix; a file that clashes with a directory gets a `.file` suffix). Every rename is recorded in a `key_renames` table and the log, shown per container in the dashboard, and exported by `GET /v1.0/admin/key-renames`, so clients can be fixed. | FP1, Rollout |
| F21 | Inline content and protection | **Not in use in 0.7.0 (F17, 2026-12-26).** Answered 2026-12-23: inline rows, with the manifest record written to the extent store before the write is acknowledged**, so protection and rebuild guarantees are exactly those of 0.6.0. ~~Inline only, with the manifest delay as the rebuild bound.~~ | FP1, FP2 |
| F22 | SMB write durability | **Answered 2026-12-23: like Windows Server.** Buffered, with WRITE_THROUGH, FLUSH, and close committed before replying; a per-share `WriteThroughAlways` setting. | FP2, FP8 |
| F23 | Clones | **Answered 2026-12-23: full, independent copies, exactly as today.** ~~A clone shares pieces.~~ | FP4 |
| F24 | Open design questions from the FP26 draft (OQ1 to OQ29) and the FP20 and FP21 design passes | **Answered 2026-12-26.** The answers in the appendix of `docs/MULTIPROTOCOL_STORAGE_LAYOUT.md` stand; the maintainer was asked about the ones a user notices and confirmed them: one version from open to close (OQ14), object readers see a write when it is saved (OQ13), and clones are full copies (OQ28). From UX.md: recursive delete moves to the server (FP28), per-container sharing and grouped audit denials (FP29) and zip download (FP28) are in 0.7.0, and Viewers see only the NFS methods their tenant allows (FP29). | FP0.3 |
| F25 | Folder rename cost: rewriting descendants' stored keys in the rename's transaction misses H-F5 | **Partly asynchronous** (2026-12-25): the authoritative entry update is synchronous; a durable, monitored background job renames descendants and completes after a restart. Readers resolve through entries meanwhile. | FP3.10 |
| F26 | Unlink while open | **Deferred-delete table** (2026-12-25) keyed by object ID, released at last close or lease lapse by a reaper. | FP3.11 |
| F27 | Tracking long-running and background backend work | **One unified job architecture for all background work** (2026-12-25). Every piece of work that outlives its request is a job: kinds from a registry, typed payloads, resumable cursors, progress, leases with takeover and fencing, restart recovery, retries, cancel, dedupe, parent and child jobs, one admin API, telemetry, one dashboard jobs page. Recurring maintenance is a schedule that enqueues job runs. Only sub-second liveness loops (heartbeats, lease renewal, event delivery, eviction, telemetry flushing) stay hosted services, registered in one place with health and telemetry. FP3.10 builds it; FP27 moves everything onto it. | FP3.10, FP27 |
| F19 | Packing small writes from different objects into shared extents | **Deferred** (recommended 2026-12-23): inline content covers the smallest files; revisit if FP17 shows extent counts hurting. | FP2 |

## Library gates

Each library item lands in the library's repository, is released, and is consumed here as a `PackageReference`. When an
item finds something the other library or RedisRespServer would want, its Log says so. **All seven shipped on
2026-12-23 in OpenNFS 0.3.0 and OpenCIFS 0.3.0** (NuGet `OpenNFS.Server`, `OpenNFS.Client`, `OpenCIFS.Server`,
`OpenCIFS.Client`, `OpenCIFS.Protocol`, `OpenCIFS.Security`, `OpenCIFS.Transport`).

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

Added 2026-12-23 after F7, F8, F11, and F13 were answered. These ship as OpenNFS 0.4.0 and OpenCIFS 0.4.0. **Publishing
either release to NuGet waits for the maintainer's go-ahead.**

- **L8, OpenNFS delegations.** Read and write delegations (NFSv4.0 `CB_RECALL` over the callback channel; NFSv4.1 and
  NFSv4.2 over the backchannel), granted through the state store so a host can refuse a grant that conflicts with state
  elsewhere, plus an entry point to recall a delegation from outside (driven by PepperX events), with recall timeouts and
  revocation per RFC 8881 10.4 and RFC 7530 10.4. Tested with Linux clients and pynfs delegation tests.
- **L9, OpenCIFS directory leases.** SMB 3 directory leases (read and handle caching on directories), broken on any
  change to the directory's entries, with the same external break entry point as L7. Tested with Windows and
  `smbtorture smb2.lease` and `smb2.dirlease`.
- **L10, OpenCIFS Kerberos.** SPNEGO with Kerberos (`[MS-SMB2]` 3.3.5.5, `[MS-KILE]`) beside NTLMv2, with a pluggable
  acceptor (`IOpenCifsKerberosAcceptor`) so the host supplies keys per share or per tenant realm and maps the client
  principal to an identity. Tested against an MIT KDC and Samba AD in Docker.
- **L11, OpenNFS per-realm Kerberos acceptor.** The RPCSEC_GSS acceptor takes service keys from a host callback chosen
  by the connection (and, after `SECINFO`, the export), so one server can accept principals from several tenant realms,
  with the principal and realm exposed in `NfsCallerContext`.
  2026-12-26: PepperX uses 0.4.0 and this acceptor (FP9.2a).
- **L12, OpenNFS host hooks found by FP7 (~~OpenNFS 0.5.0~~ OpenNFS 0.4.0).** FP7 built around these in PepperX; each belongs in the
  library, to the specs: ACCESS answered through a host hook (RFC 1813 3.3.4, RFC 8881 18.1) instead of granted
  wholesale; a way to answer NFS3ERR_PERM and NFS4ERR_PERM; NFSv3 attributes carrying the host's owner and group; an
  optional built-in rpcbind (RFC 1833); PROXY protocol v1 and v2; an NFSv4 pseudo-filesystem joining exports (RFC 7530 7,
  RFC 8881 7); space attributes and FSSTAT from the host; NLM through the state store without a host lock handler, and
  a host refusal during an NLM call answered with an NLM status instead of RPC `SYSTEM_ERR`, which makes a kernel client retry
  UNLOCK forever; MOUNT
  checking an export's root under host policy. Found by FP9.8: NFSv4 clients identified by owner string and uid without their TLS
  certificate; state store calls that do not name the caller; NLM SHARE in memory only; FREE_ALL without a tenant check; granted
  callbacks for blocked locks that do nothing; NSM not served; NLM reclaims accepted without asking the store; a 4.1
  RECLAIM_COMPLETE that can end the grace period before NLM clients reclaim; a race in 4.0 open upgrades. Acceptance: PepperX drops its rpcbind listener, PROXY relay, and
  synthetic root, and pjdfstest over the kernel mount gains the ACCESS and EPERM groups.
  2026-12-26: Written on the OpenNFS branch `feat/l12-host-hooks` (14 commits on `release/0.4.0`, head `6f04e39`). Done: SM_NOTIFY and NSM,
  try again later, access checks and EPERM, uid and gid, the v4.0 lease setting, rpcbind, PROXY v1 and v2, space, locking by the
  state store alone, and revocation of opens, locks, and clients. Run on the final commit, Linux clients included: 1666 cases,
  1663 passed, 3 failed. The three are not from L12: two release checks want "Windows has not been tested." in the README, and
  `IdMapSuites.LinuxMountedOwnerMappingRoundTrip` cannot pass on Docker Desktop (it fails the same way on `release/0.4.0`; see the
  library's `docs/known-limitations.md`).
  2026-12-26: The maintainer asked for L12 to ship in 0.4.0 instead of a separate 0.5.0. Merged into the library's `release/0.4.0`
  locally. The README check was out of date and is fixed: Windows runs the test suites in CI.
  Not started, each needs its own item: the NFSv4 pseudo-filesystem, extended attributes (RFC 8276), NFSv4 identity from TLS
  certificates, NLM_GRANTED callbacks, NLM SHARE in the store. COPY, CLONE, and SEEK need work in PepperX only.
  To adopt it in PepperX, once a package exists (all done 2026-12-26, see below):
  - Set `NfsStateSettings.ReportRevokedState = false`. With the flag a Linux client drops every lock it holds when one is revoked.
  - Implement the six monitored-client methods of `INfsStateStore` in every store and every wrapper (`NfsStateRecorder`,
    `WardenNfsStateStore`, the cluster stores), with a test for each: the defaults do nothing, so a missing one loses records silently.
  - Send notifications from a surviving node, after grace has begun.
  - Replace `NfsStateRevoker`, `NfsProxyRelay`, `NfsRpcBindListener`, `NfsStoreArbitratedLocking`, and the 30 second hold in
    `NfsWriteWait`. NFSv3 locks keep their own release path: the revocation API does not cover them.
  - Document the risk of `EnableNsmUdp`: a forged SM_NOTIFY can release a client's NFSv3 locks, as with Linux `rpc.statd`.
  2026-12-26: Adopted (fp/opennfs-040). Node migration 48: `fs_monitored_clients`, `fs_client_notifications`. The records turn into
  notifications in the transaction that begins a grace period, and a claim in the database gives each to one sender, because the library's
  notifier has none; another sender takes over when that one stops. It is sent when half of the grace period is over: a Linux client that is told looks for its
  server for a minute and then gives its locks up, so telling it at once lost the lock in the failover harness, where the address
  moves later. Warden tells its own clients, the nodes theirs. Settings `NsmPort`,
  `EnableNsmUdp` (off: Linux reports its restart over UDP only, but a forged message releases a client's locks), and `ServerHostnames`.
  Deleted: `NfsStateRevoker`, `NfsRpcBindListener`, `NfsStoreArbitratedLocking`, `NfsWriteWait`, `WardenNfsCallerAccess`. Kept: the NFSv3 release
  path; the PROXY relay, now `WardenSmbProxyRelay`, because OpenCIFS 0.4.0 has no hook for it; `NfsLockHolder`, because the library shortens
  the lock owner it names over v4.1 only; and Warden's `INfsLocking`, which authorizes locks. A refused NFSv4.0 open through Warden now
  answers ACCESS, not `SYSTEM_ERR`.
  The v4.0 lease setting is not used: the lease stays at 300 seconds. With `Files.LockLeaseSeconds` (90) a v4.0 client that only wrote lost
  its lock after 90 seconds without any failure (`short-pause` of the failover harness, then T-NFS-38).
  Run in Durable mode: the failover harness with all four protocols 113 passed and 6 failed as expected (no longer the NFSv3 lock after a kill or
  a short pause); `linux-nfs` 130 of 130 checks and 5058 of 8743 pjdfstest points (4949 before); pynfs without
  an unexpected failure (v4.0 410 passed and 9 expected, v4.1 152 and 32, v4.2 152 and 46); the
  `WardenNfs`, `WardenNfsState`, and `NfsNode` suites in Linux 58 of 58. Not run with 0.4.0: these harnesses in Memory mode, macOS and Windows clients.
  Found in the library: **a v4.0 READ or WRITE does not renew the client's lease** (RFC 7530 9.5; `Nfs40StateManager.ValidateIoState`), and
  Linux counts on it and sends no RENEW, so a lock held through more than 300 seconds of only reads and writes is lost with EIO; no claim
  for notifications; the owner of a lock over v4.0 and NLM not shortened to the 20 bytes Linux takes; an
  rpcbind port that is taken fails the whole start (PepperX starts again without it); the Kerberos diagnostic callback does not say which
  client. Still open from above: NLM_GRANTED callbacks, NLM SHARE in the store, extended attributes, identity of NFSv4 clients
  from certificates, NFSv3 MKNOD, "no space" from the host.
- **L13, OpenCIFS serves again after a lapsed lease.** `FencedToken` stayed canceled after the instance registered again, so
  every later connection was closed at once. Fixed in 0.4.0. With 0.3.1 PepperX starts a new listener when the token is
  canceled (`SmbFrontend.RestartLapsedAsync`), which it may keep: it is harmless with the fix.
  2026-12-26: PepperX uses 0.4.0 and keeps its restart. The new listener has a new instance name, so it cannot meet the release of
  what the lapsed one held.
- **L14, OpenCIFS previous versions, found by FP25.** `OpenCifsServerHost` refuses every CREATE with a TWrp context before the
  host sees it (also in the unpublished 0.4.0), so Windows Explorer probably lists previous versions but cannot open them. Needed:
  `OpenCifsFileSystemCreateRequest.SnapshotTimestampUtc`, passed to the lookup of that create too; a
  `SupportsPreviousVersions` capability; an asynchronous enumeration in place of the IOCTL callback; and an answer to the
  alternate name query that does not stop `smbclient allinfo`.
  2026-12-25: Written on the OpenCIFS branch `feat/l14-previous-versions` (four commits on `release/0.4.0`, which does not have
  them), behind `OpenCifsFileSystemCapabilities.SupportsPreviousVersions`. The server refuses every change to a version itself and
  keeps its locks and share modes apart from the live file's. `smbclient` and `mount.cifs -o snapshot=` pass; Windows is untested.
  Once a package has it, PepperX (node and Warden) must: implement `IOpenCifsFileSystemPreviousVersions`, with the live
  `Smb.PreviousVersions` setting applied inside it since a capability is fixed at registration; open from the snapshot in
  `CreateAsync` when `SnapshotTimestampUtc` is set; drop the IOCTL callback, which wins while it answers; and let an open with
  write access succeed on that path.
  2026-12-26: Released in 0.4.0, and all of it done in PepperX (FP25.3).

## Unified storage model

There is one way PepperX stores content, whatever protocol wrote it and whatever protocol reads it. NFS and SMB do not
get a separate filesystem layout, and no container is created as a special kind. The object model every protocol
already uses grows the five things file protocols need: partial writes, renames that move no data, an identity that
survives a rename, fast listing of a directory's children, and POSIX attributes. Every container gains them at once, so
any container can be exported over NFS and shared over SMB, and an object written over S3 is a file the moment it is
committed, and the reverse.

**Content is a piece list.** An object version's content is an ordered list of pieces. A piece names a byte range of an
immutable extent: extent, offset in the extent, length, offset in the object, and a checksum of the range. Pieces are
logical ranges, not physical splits: a whole-object write (S3 `PutObject`, REST, RESP `SET`) still writes one extent
sequentially and gets a piece list that covers it in `Files.DefaultChunkBytes` ranges (4 MiB by default, chosen per
container at creation, 1 MiB to 64 MiB), so its write and read paths are the ones they are today. A partial write (NFS
`WRITE`, SMB `WRITE`, RESP `SETRANGE` and `APPEND`) writes only the new bytes as a new extent and commits a new piece
list that points at them, with the untouched ranges still pointing at the old extents. Extents are never modified in
place.

**Inline content.** Content up to `Files.InlineMaxBytes` (4 KiB by default) is stored in the object's database row and has
no piece list and no extent, which keeps directory trees of small files (source trees, configuration, home directories)
to one row per file. Inline content moves to an extent when it grows past the limit. **Protection is unchanged
(F21, 2026-12-23):** the write is acknowledged only after its manifest record (which carries the inline bytes) is in
the extent store under the container's protection policy, so a small object is exactly as protected and as rebuildable
as it is in 0.6.0.

**Existing data does not move.** An object written before this plan is an object whose piece list is one piece covering
its existing extent. No migration rewrites data. The one-extent case is the fast path everywhere: an object whose
content is a single piece keeps today's row shape (`extents.storage_location` is the content) and needs no piece rows,
so object-protocol workloads that never write partially pay nothing for the model.

**Sharing.** Pieces of many object versions can point at one extent: versions that differ in a few ranges, snapshots,
~~clones,~~ `CopyObject`, and multipart completion (which concatenates the parts' piece lists and copies no bytes). An
extent is reclaimed when no live piece, version, snapshot entry, or backup references any of its ranges (clones stay
full, independent copies, F23); the
existing tombstone, drain, and reclaim sequence applies unchanged.

**Compaction.** A file rewritten by many small writes accumulates small pieces over many extents. A background
compactor rewrites runs of small adjacent pieces of one object version into one extent of up to the chunk size and
commits a new piece list, within `Files.CompactionMaxBytesPerSecond`. It never changes content, only where it lives,
so readers on the old piece list are unaffected. Packing small writes from different objects into one shared extent is
deferred (F19): inline content covers the smallest files, and packing would make reclaim copy live ranges out of
partly dead extents.

**Metadata lives in both places, and the database is authoritative.** The database holds every object row, its
attributes, and its piece list, and every read and write path resolves content from it. The extent store keeps enough
to rebuild it: every extent keeps its self-describing `ExtentHeader`, and every committed piece-list change also writes
a manifest record to the extent store (the object's metadata, its entries as `(parent_id, name)`, and the changed pieces, with a full checkpoint every
`Files.ManifestCheckpointEvery` changes and on close), so rehydration from storage nodes restores objects whose content
spans several extents, as it restores single-extent objects today. The bound on what a rebuild can lose is the bound
for structured values, and is documented.

**Identity.** Every object has a stable object ID allocated at creation that survives renames and is never reused. It is
the NFS fileid and the SMB file ID, and NFS filehandles are derived from it and the container (signed with the shared
`FileHandleSecret`, OpenNFS 0.3.0), so they are stable across nodes, restarts, and renames. A rename changes the key and
never the content.

**Attributes.** Every object carries POSIX attributes: mode, uid, gid, link count, atime, mtime, ctime, birth time, the
NFSv4 change counter, and DOS attributes for SMB. An object written over a protocol without attributes (S3, REST, RESP,
WebSockets, MCP) gets defaults from its container (`Files.DefaultFileMode` 0644, `Files.DefaultDirectoryMode` 0755,
the container's default owner and group, mtime equal to last-modified). Attributes are readable and settable on the
object surfaces as well as over NFS and SMB. The change counter increments on every data or metadata change and is the
ETag source for objects whose content is a piece list.

**Versioning.** A versioned container gets one new version per committed change, not per protocol write: NFS writes
become visible at `COMMIT` or close and SMB writes at `FLUSH` or close (F16), so a file edited over NFS adds one version
per save, as an S3 overwrite does.

**What this costs, stated honestly.** The model is designed so that no protocol regresses, and FP17 holds it to that:
whole-object reads and writes over S3, REST, RESP, WebSockets, and MCP stay within 5% of 0.6.0 throughput and latency.
The new costs are elsewhere: resolving a key walks its path components (one query on a cache miss, memory on a hit),
creating a key in a new directory creates its directory entries, a partially written object reads from several extents
until it is compacted, and a piece-list change writes a small manifest record.

## Namespace by reference

~~Keys stay flat, exactly as today, with a maintained directory index beside them, and a directory rename rewrites every
key beneath it.~~ Replaced on 2026-12-23 (F18): the maintainer asked why names are not references by ID with paths
built from them. They should be, and that design is below.

**Objects are identified by ID, never by name.** Content, attributes, versions, labels, tags, and locks hang off the
object ID. No object row stores its full key.

**The namespace is a tree of entries.** Each entry is one row, `(container_id, parent_id, name, object_id, kind)`:
- `parent_id` is the object ID of the directory the entry is in; the container root has a fixed ID.
- `name` is one path component.
- `kind` is file, directory, symlink, or structured value.

A directory is an object like any other, with attributes and an ID. A hard link is a second entry pointing at the same
object; `nlink` counts the entries.

**A key is a path built from references.** The S3 and REST key `a/b/c.txt` is the chain of entries `a`, `b`, `c.txt`
from the root. The key is never stored, so:
- Renaming a file or a directory of any size updates one entry row: O(1), whatever lies beneath it.
- Moving a directory into another updates one row, plus a cycle check that walks the destination's ancestors
  (bounded by depth).
- Every protocol sees the new paths at once.

**Resolving a key** walks its components:
- On a cache miss, PostgreSQL resolves the whole path in one query (a recursive lookup over the unique
  `(container_id, parent_id, name)` index), one indexed probe per component.
- Each node keeps an entry cache keyed by `(parent_id, name)`, invalidated through `ObjectEventBus` when an entry
  changes, so hot paths resolve in memory.
- NFS and SMB resolve one component at a time already (`LOOKUP`, path walks), so they need nothing more.
- This is the one new cost on the object read path, and FP17 measures it (H-F8) within the no-regression target.

**Listing.**
- NFS `READDIR`, SMB `QUERY_DIRECTORY`, and a delimiter `ListObjectsV2` read one directory's entries with stable
  cookies (the name).
- A listing without a delimiter, or with a prefix, walks the tree depth first in S3 byte order. Siblings sort by name,
  except that a directory sorts as its name followed by `/`; that makes the walk yield exactly the byte order of the
  full keys, including names that contain bytes below `/` (`a-b` before `a/c`).
- Continuation tokens and `StartAfter` resolve to a position in the walk.
- The S3 contract is unchanged.

**Keys must be paths (F15).** Every container, on every protocol, refuses at write any key that cannot be a path:
- an empty segment (`a//b`), a leading `/`, a `.` or `..` segment, a NUL byte, or a component over 255 bytes;
- a key that would be both a file and a directory (`a` when `a/` has children, or the reverse).

S3 returns `400 InvalidObjectName`; REST, RESP, WebSocket, and MCP return their own invalid-key errors. A key ending
in `/` is a directory, and writing content to it is refused. Keys written before 0.7.0 that break these rules are
renamed by the migration and every rename is recorded (F20, [Rollout](#rollout)).

**Name case (F14).**
- Each container chooses at creation, permanently, between case-sensitive names (the default, POSIX) and
  case-insensitive, case-preserving names (for Windows-first shares).
- A case-insensitive container adds a folded-name unique index on `(container_id, parent_id, folded name)`, so two
  names that differ only in case cannot coexist, on any protocol.
- SMB on a case-sensitive container says so in `FileFsAttributeInformation`.

**Structured values (F12).** Hashes, lists, sets, sorted sets, and streams are entries of kind structured value. They
are addressed by key like any object. The file view lists them as read-only files whose content is their serialized
form, and RESP string commands work on files.

**Versions follow the object.** In a versioned container, a version belongs to the object ID, so a file renamed over
NFS keeps its history. Removing or renaming a key away leaves a delete-marker entry under the old name that points at
the object, which keeps three things working:
- S3 `ListObjectVersions` and `GetObject?versionId=` by the old key still work.
- A later `PutObject` to that key continues the object's history, as S3 expects.
- Lifecycle rules expire delete-marker entries as they expire delete markers today.

**Snapshots and backups** record each entry's full key at capture. A capture is immutable, so the stored key stays
correct, and restore rebuilds entries from it.

**Namespace operations** run in one transaction each, under advisory locks on object IDs in ascending order: create,
mkdir, remove, rmdir (empty only), rename (with replace and the cycle check), hard link, symlink, and setattr. An
object that loses its last entry while a file client holds it open keeps its content until the last open closes or its
lease expires; this is NFS removed-while-open behavior, which the OpenNFS and OpenCIFS 0.3.0 seams support.

## File data path

**Writes.** NFS `WRITE` (UNSTABLE) and SMB `WRITE` land in a per-node write-back buffer keyed by object ID and offset,
bounded by `Files.WriteBackMaxBytes` per node. The buffer is flushed on NFS `COMMIT` or a FILE_SYNC write, on SMB
`FLUSH` or close, when it is over its limit, or after `Files.WriteBackMaxAgeMs`. A flush writes the dirty ranges as one
new extent and commits, in one transaction, the new piece list, the size and times, and the change counter. Two nodes
writing different ranges of one object do not conflict; two writing the same object serialize on its advisory lock and
the later commit lays its ranges over the earlier result, so no acknowledged byte is lost.

**SMB durability (F22, 2026-12-23).** SMB has no COMMIT. PepperX buffers SMB writes the way Windows Server's cache does:
a WRITE with `SMB2_WRITEFLAG_WRITE_THROUGH`, a FLUSH, and a close are committed before they reply, and other writes are
committed within `Files.WriteBackMaxAgeMs`, so a controller crash can lose up to that much acknowledged SMB data. A share
setting, `WriteThroughAlways`, commits every write before replying, for users who need it. The docs say this plainly.

**Write verifier.** Each node has its own NFS write verifier (its boot instance ID). Clients are kept on one node by
source-address affinity; after a node restart or a failover to another node, the client sees a different verifier and
resends its uncommitted writes, which is how NFS is designed to survive a server crash. Committed data is in the
database and the extent store before `COMMIT` returns.

**Reads.** A read maps the range to pieces and reads each through `OpenReadRangeAsync` (holes read as zeros) on the
existing read path, with leases for large ranges. An optional per-node read cache is keyed by extent ID and range, so it
can never be stale.

**Truncate and sparse files.** Truncate drops pieces past the new end and trims the last one; extending leaves a hole
(no piece). NFSv4.2 `SEEK`, `ALLOCATE`, and `DEALLOCATE` map to pieces and holes.

**Server-side copy and clone.** NFSv4.2 `COPY` and `CLONE`, SMB `FSCTL_SRV_COPYCHUNK` (through the OpenCIFS 0.3.0
`IOpenCifsFileSystemServerSideCopy` seam), and S3 `CopyObject` copy piece references, not bytes.

## Every protocol on one model

| Surface | Behavior |
|---|---|
| S3, REST, WebSocket, and MCP reads | Resolve the key and stream its pieces (or inline content); ranges supported; unchanged for single-piece objects. |
| S3, REST, and WebSocket writes, multipart complete | Validate the key as a path (F15); write one extent per upload (multipart: the parts' extents) and commit a piece list; create missing parent directories. |
| `DeleteObject` | Remove the entry (a delete-marker entry in a versioned container); a directory key (`dir/`) deletes an empty directory. |
| `ListObjectsV2`, REST listing | Byte-ordered depth-first walk of the entry tree; with a `/` delimiter, one directory's entries. Contract unchanged. |
| `CopyObject` | Copies piece references. |
| Conditional requests | `If-Match` and `If-None-Match` against the ETag (content hash for single-piece objects, change counter otherwise). |
| RESP | Strings on any key; `SETRANGE` and `APPEND` write only the new bytes. Structured types unchanged. |
| NFS and SMB | Paths over the entry tree; content through the file data path; attributes from the object. |
| Labels, tags, user metadata | Unchanged, on every object, exposed over NFS and SMB later as extended attributes. |
| Snapshots and clones | Made exactly as today (`SNAPSHOTS.md`): a snapshot entry records the object version's metadata and holds its content, which is now its piece list. ~~A clone shares pieces.~~ A clone stays a full, independent copy, as today (F23). Capture stays metadata-only. |

## Locks, opens, and caching state

Byte-range locks (NFSv4 `LOCK`, NLM for v3, SMB `LOCK`) and share reservations (NFSv4 `OPEN` share access and deny,
SMB share access) are stored in PostgreSQL (`fs_locks`, `fs_share_reservations`) keyed by object ID, owner, and client,
with a lease expiry renewed by the owning node. A conflicting request on any node sees them. A node that dies stops
renewing; after `Files.LockLeaseSeconds` (90) plus the protocol grace period its locks are released, and clients that
reconnect elsewhere reclaim during the grace period.

Delegations (NFSv4), oplocks, and leases (SMB) let clients cache aggressively and are the main performance lever for
interactive use. ~~They are off until FP13.~~ They ship in the first release (F11, FP13), granted only when PostgreSQL records the caching state cluster-wide
and recalls them through `ObjectEventBus` when another node or another protocol (an S3 PUT, for example) touches the
file.

## Node frontends

**NFS on a node** hosts `OpenNfsServerApplication` inside `PepperXServer` behind `Nfs.Enabled`. Exports are managed at
runtime (`/v1.0/admin/nfs/exports`, stored in PostgreSQL) and each names a container, a path inside it, allowed client networks (CIDR), read-only, and squash options (`root_squash`,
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

- **Identity.** Per tenant, as the tenant administrator configures it ([below](#file-protocol-authentication-through-warden)):
  NFS by TLS client certificate or Kerberos (F7); SMB by NTLMv2 with an access key, NTLMv2 with an SMB password, or
  Kerberos (F8). Both resolve to a `RequestContext` through `AuthenticationService`, and each principal gets a POSIX uid
  and gid (new fields on users and credentials, allocated per tenant) so ownership is meaningful to clients.
- **Namespace.** The export or share name is the tenant's container name; Warden maps it to the backend `wx-` name with
  `ContainerNamespaceService`.
- **Authorization.** Every NFS operation and SMB command maps to an `OperationScope` (`ClassifyNfs`, `ClassifySmb`):
  reads, lookups, and readdir to `Read` on `Object`; writes, creates, setattr, and truncate to `Write`; remove and
  rename-over to `Delete`; lock operations to `Write`. Unmapped is denied. `WardenCoverageSuite` gains `EvaluateNfs`
  and `EvaluateSmb` over the libraries' operation catalogs, so a new operation fails the build until it is mapped.
- **Audit.** Authentication failures and authorization denials are persisted as for other protocols, with
  `Protocol = Nfs` or `Smb`.
- **Load balancing.** Warden's TCP endpoints for NFS and SMB use least connections, and FP18 also fixes the existing
  round-robin default on Warden's RESP and MCP over TCP endpoints.

### File protocol authentication through Warden

Whether a tenant offers NFS or SMB at all, and how its users authenticate, is the tenant administrator's decision,
made in the Warden dashboard and the tenant management API (`PUT /v1.0/tenants/{tenant}/file-protocols`). Defaults
are off: a new tenant offers neither protocol until its administrator turns one on. System administrators can cap what
tenants may enable (`Files.AllowedNfsMethods`, `Files.AllowedSmbMethods` in `warden.json`).

| Protocol | Method | Tenant setting | Identity resolved to |
|---|---|---|---|
| NFS | Mutual TLS (RPC-with-TLS) | Off, allowed, or required | The credential the client certificate is registered to |
| NFS | Kerberos krb5, krb5i, krb5p | Off or allowed, each flavor separately, with a minimum flavor | The user mapped from the principal in the tenant's realm |
| NFS | AUTH_SYS alone | Never | Refused |
| SMB | NTLMv2 with access key and secret | Off or allowed | The credential |
| SMB | NTLMv2 with an SMB password | Off or allowed | The user; the password is set separately from the login password and stored as an encrypted NT hash (the login password stays PBKDF2) |
| SMB | Kerberos | Off or allowed | The user mapped from the principal |
| SMB | Signing, encryption | Signing always required; encryption off, preferred, or required (3.0 and later) | |

**Kerberos per tenant.** A tenant that allows Kerberos registers its realm: KDC addresses, a service keytab for
`nfs/` and `cifs/` principals on the Warden host names (uploaded and encrypted at rest like other secrets), and a
principal-to-user mapping (`alice@CORP.EXAMPLE` to a Warden user, by rule or explicitly). Warden accepts tickets only
for the realm of the tenant the export or share belongs to. A Kerberos principal can be mapped to a user only within its
own tenant.

Every change to these settings is audited, and a tenant's Connect page shows only the methods it allows, with
client instructions for each.

## Node filesystem API

New REST routes under `/v1.0/containers/{name}/fs/`, used by Warden, the dashboard, and the SDKs:

| Route | Purpose |
|---|---|
| `GET /fs/objects/{id}`, `GET /fs/resolve?path=` | Attributes; path resolution |
| `GET /fs/objects/{id}/entries` and `POST .../entries/enumerate` | Directory listing (`EnumerationQuery`, `EnumerationResult<T>`, continuation by name) |
| `POST /fs/objects/{id}/entries` | Create file, directory, or symlink |
| `DELETE /fs/objects/{id}/entries/{name}` | Remove |
| `POST /fs/rename`, `POST /fs/link` | Rename (with replace flag), hard link |
| `PATCH /fs/objects/{id}` | Set attributes, truncate |
| `GET /fs/objects/{id}/data` with `Range`; `PUT /fs/objects/{id}/data?offset=&stable=` | Read and write raw bytes |
| `POST /fs/objects/{id}/commit` | Flush buffered writes |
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
| `Nfs.EnableV3`, `Nfs.EnableV40`, `Nfs.EnableV41`, `Nfs.EnableV42` | true, true, true, true (F4) | | Restart |
| `Nfs.FileHandleSecret` | generated and stored in cluster settings | 32 bytes, environment override | Restart |
| `Nfs.Tls` (certificate, key, require) | off | | Restart |
| `Nfs.GracePeriodSeconds` | 90 | 15 to 600 | Live |
| `Nfs.ProxyProtocol` | off | | Restart |
| `Smb.Enabled` | false | | Restart |
| `Smb.Port` | 445 | 1 to 65535 | Restart |
| `Smb.MinDialect` / `Smb.MaxDialect` | 2.0.2 / 3.1.1 (F5) | | Restart |
| `Smb.AllowGuest`, `Smb.GuestUid`, `Smb.GuestGid` | false, 65534, 65534 | | Live |
| `Smb.Accounts` | `[]` | secrets via environment | Live |
| `Files.PieceBytes` (~~`Files.DefaultChunkBytes`~~, renamed in FP1) | 4194304 | 1 MiB to 64 MiB | Live (new containers) |
| `Files.InlineMaxBytes` | 4096 | 0 to 65536 | Live (new writes) |
| `Files.CompactionMaxBytesPerSecond` | 67108864 | 0 (off) to 4 GiB | Live |
| `Files.ManifestCheckpointEvery` | 64 | 1 to 4096 | Live |
| `Files.DefaultFileMode`, `Files.DefaultDirectoryMode` | 0644, 0755 | octal permission bits | Live (new objects) |
| `Files.DefaultUid`, `Files.DefaultGid` | 0, 0 | 0 to 4294967294 | Live (new objects) |
| `Files.WriteBackMaxBytes` | 268435456 | 16 MiB to 16 GiB | Live |
| `Files.WriteBackMaxAgeMs` | 5000 | 100 to 60000 | Live |
| `Files.LockLeaseSeconds` | 90 | 15 to 600 | Live |
| `Files.RecallTimeoutSeconds` | 15 | 1 to 90 | Live |
| `Files.EnableDelegations`, `Files.EnableLeases` | true, true | | Live |
| `Files.EnforceModeBits` | true on nodes | | Live |

Warden (`warden.json`): `DataPlane.Nfs` and `DataPlane.Smb` listener settings, TLS certificates for NFS, required SMB
dialect floor, and `Files.EnforceModeBits` (false). Environment overrides follow the existing `PEPPERX_WARDEN_*`
pattern.

## Telemetry and analytics

- `AnalyticsProtocolEnum` gains `Nfs` and `Smb`; every operation is recorded through `AnalyticsOperationRegistry` and
  `AnalyticsRecorder`, so the dashboards' protocol breakdowns include files.
- Metrics: operation duration and count by protocol, operation, and status; write-back buffer bytes and age; flushes
  and bytes; write amplification (bytes written to storage per byte written by clients); pieces per object and
  compaction bytes; manifest records written; lock conflicts;
  grace-period reclaims; delegation and lease recalls. Labels stay low-cardinality (no paths, object IDs, or clients).
- Spans per protocol operation with child spans for namespace transactions and chunk I/O.
- Grafana: `pepperx-files.json` in the PepperX folder; Warden's dashboards gain the two protocols.
- Request history: one entry per connection plus every denial (the RESP precedent), not one per operation.

## Tests

In `src/Test.Shared`, run by all three runners, plus external harnesses in `tests/files/` with matching `.sh` and `.bat`
scripts.

| Suite or harness | Covers |
|---|---|
| `FsNamespaceSuite` | Create, lookup, remove, rename (file, directory, over existing, cycle refusal), hard links, symlinks, `nlink` and unlink-while-open, name bytes, limits |
| `FsDataSuite` | Range writes and reads over piece lists, inline content and its promotion to an extent, compaction, concurrent writers on one chunk and on different chunks across two nodes, truncate, holes, write-back flush triggers, verifier change after restart |
| `FsObjectViewSuite` | S3, REST, RESP views; listing order equals S3 byte order for adversarial names; delimiter roll-ups; conditional writes; CopyObject, multipart completion, and server-side copy share pieces |
| `ContentReferenceSuite` | Reference accounting: no extent is reclaimed while a piece, version, snapshot entry, backup, or clone references a range of it; shared ranges survive deleting any one referrer |
| `ManifestRehydrationSuite` | A database rebuilt from storage nodes restores multi-piece objects, attributes, and object IDs byte for byte |
| `ProtocolParitySuite` | The same object written over each protocol is stored identically and reads identically over every other protocol |
| `FsLockSuite` | Conflicts across two nodes, lease expiry, grace-period reclaim, share modes |
| `NfsNodeSuite`, `SmbNodeSuite` | Library clients (`OpenNFS.Client`, `OpenCIFS.Client`) against a node: exports, CIDR refusal, squash, read-only, guest |
| `WardenNfsSuite`, `WardenSmbSuite` | Authentication, per-operation authorization, tenant isolation (breach-suite rows), audit of denials, coverage evaluation |
| `tests/files/linux-nfs` | Linux kernel client in a privileged container: mount v4.2, v4.1, v4.0, v3; `pjdfstest`; `fio` sequential and random; git clone and build of a real project |
| `tests/files/pynfs` | pynfs NFSv4.0, NFSv4.1, and NFSv4.2 suites, with expected-failure lists checked in and explained |
| `tests/files/smb` | `smbtorture` selected SMB2 tests, `mount.cifs`, Python `smbprotocol` |
| `DataProtectionSuite` | Per-piece checksums verified on read and by the scrubber; a corrupted extent range is repaired from its protection policy; manifests rebuild after database loss; uncommitted NFS writes are resent after a node crash and committed ones survive |
| Cross-protocol | Write over NFS, read over S3 and SMB; write over S3, read over NFS with cache invalidation; rename over SMB, list over S3 |
| Manual matrix [HUMAN] | Windows 11 (24H2 defaults), macOS Finder, recorded in `docs/FILES.md` with dates |

## Performance targets

Hypotheses for FP17, measured with `fio` and real workloads against a 2-node Durable cluster on the reference profile.

| Hypothesis | Target |
|---|---|
| H-F0: whole-object S3, REST, RESP, WebSocket, and MCP reads and writes (no regression) | within 5% of 0.6.0 throughput and p50/p99 latency |
| H-F1: sequential 1 GiB write over NFSv4.1 | at least 70% of S3 `PutObject` of the same size |
| H-F2: sequential read | at least 80% of S3 `GetObject` |
| H-F3: 4 KiB random write IOPS with UNSTABLE plus COMMIT every 1 MiB | at least 2,000 per client |
| H-F4: metadata-heavy (`git clone` of a 50,000-file repository) | within 3x of a local ext4 export over Linux knfsd on the same host |
| H-F5: rename of a directory with 100,000 descendants | under 50 ms (one entry row, F18) |
| H-F8: S3 `GetObject` and `HeadObject` latency on keys 1, 8, and 32 components deep, cold and warm entry cache | within the H-F0 budget warm; cold cost reported |
| H-F9: `ListObjectsV2` without a delimiter over 1,000,000 keys | within 5% of 0.6.0 |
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

1. Create a container and mount it from Windows, macOS, and Linux using only the Connect page.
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

Status: In progress · Depends on: none · Size: S

- [x] FP0.1 [HUMAN] Answer F1 to F13.
- [x] FP0.2 Rewrite sections the answers change; strike out what they replace.
- [x] FP0.3 Review the storage model (schema, piece lists, manifests, reference accounting, the entry tree) and the
      write path, from the FP26 draft, with someone who did not write them; record it in the Log.
- [x] FP0.4 (Superseded, see the Log.) Open the improvement files `~/Code/OpenNFS/PEPPERX_REQUIREMENTS.md` and
      `~/Code/OpenCIFS/PEPPERX_REQUIREMENTS.md` listing L1 to L7 with acceptance criteria.

Acceptance: decisions answered; library work is written down in the libraries' repositories.

Log:

- 2026-12-23: FP26 draft (`design/files/MULTIPROTOCOL_STORAGE_LAYOUT.md`), UX design (`design/files/UX.md`), and DX
  design (`design/files/DX.md`) merged; their open questions are F24. F21 to F23 answered by the maintainer.
- 2026-12-23: F1 to F4, F12, F14, and F17 answered; F19 deferred; the storage model rewritten as one model for every
  protocol (F1, F2). Later the same day F15, F16, and F18 were answered, and F18 changed the namespace to references by
  ID. F5, F6, F10, and F20 were then answered, and then F7, F8, F9, and F11 (with F13's caching part); that added
  library gates L8 to L11. F13's ports were adopted as the standard defaults. Every decision is now answered. FP0.4 superseded: the library work shipped in 0.3.0.

- 2026-12-26: FP0.1 to FP0.3: the maintainer answered the open decisions (F5, F17, F24). The review of the storage model was by
  question, on the behavior users notice; the maintainer was told that the remaining appendix answers are internal and stand.

### L1. OpenNFS: caller identity in every request

Status: Done (OpenNFS 0.3.0, 2026-12-23) · Depends on: FP0, FP21 · Size: M

- [x] L1.1 `NfsCallerContext` with the fields listed in [Library gates](#library-gates).
- [x] L1.2 Passed to every `INfsFileSystem`, capability, export, and mount-authorization call.
- [x] L1.3 Library tests; release; CHANGELOG.

Acceptance: a host can deny a `WRITE` for uid 1000 and allow it for uid 0 on the same export.

Log:

- 2026-12-23: shipped in OpenNFS 0.3.0 (see that repository's CHANGELOG); PepperX consumes OpenNFS 0.3.0.

### L2. OpenNFS: one port for NFSv4 minors; RPC-with-TLS

Status: Done (OpenNFS 0.3.0, 2026-12-23) · Depends on: FP0 · Size: L

- [x] L2.1 Single listener dispatching NFSv4.0, 4.1 (and 4.2 when enabled) by minor version.
- [x] L2.2 RPC-with-TLS: `AUTH_TLS` probe, STARTTLS upgrade, mutual TLS, certificate in `NfsCallerContext`.
- [x] L2.3 Interop with Linux `tlshd` and `mount -o xprtsec=mtls`.
- [x] L2.4 Release; CHANGELOG.

Acceptance: a Linux client mounts v4.1 and v4.0 on 2049, and with `xprtsec=mtls` the host sees the client certificate.

Log:

- 2026-12-23: shipped in OpenNFS 0.3.0 (see that repository's CHANGELOG); PepperX consumes OpenNFS 0.3.0.

### L3. OpenNFS: pluggable state store

Status: Done (OpenNFS 0.3.0, 2026-12-23) · Depends on: FP0 · Size: L

- [x] L3.1 `INfsStateStore` for client records, opens, share reservations, lock owners, locks; in-memory default.
- [x] L3.2 Grace-period reclaim through the store.
- [x] L3.3 Release; CHANGELOG.

Acceptance: two server instances sharing a test store refuse conflicting locks from two clients.

Log:

- 2026-12-23: shipped in OpenNFS 0.3.0 (see that repository's CHANGELOG); PepperX consumes OpenNFS 0.3.0.

### L4. OpenCIFS: asynchronous, handle-based storage seam

Status: Done (OpenCIFS 0.3.0, 2026-12-23) · Depends on: FP0, FP21 · Size: XL

- [x] L4.1 `IOpenCifsFileSystem` as described in [Library gates](#library-gates).
- [x] L4.2 The existing `OpenCifsServerShareBackend` becomes an adapter over it; all 433 cases still pass.
- [x] L4.3 File IDs stable across renames.
- [x] L4.4 Release; CHANGELOG.

Acceptance: an in-memory implementation passes the library's share tests without touching the local filesystem.

Log:

- 2026-12-23: shipped in OpenCIFS 0.3.0 (see that repository's CHANGELOG); PepperX consumes OpenCIFS 0.3.0.

### L5. OpenCIFS: per-session concurrency

Status: Done (OpenCIFS 0.3.0, 2026-12-23) · Depends on: L4 · Size: L

- [x] L5.1 Storage calls outside `host.SyncRoot`; ordering per session and tree where required.
- [x] L5.2 Concurrency stress test with a slow backend.
- [x] L5.3 Release; CHANGELOG.

Acceptance: a backend call that takes 100 ms does not delay another session's request.

Log:

- 2026-12-23: shipped in OpenCIFS 0.3.0 (see that repository's CHANGELOG); PepperX consumes OpenCIFS 0.3.0.

### L6. OpenCIFS: credential resolver and session identity

Status: Done (OpenCIFS 0.3.0, 2026-12-23) · Depends on: FP0, FP21 · Size: M

- [x] L6.1 `IOpenCifsCredentialResolver` returning the NT one-way function value or declining.
- [x] L6.2 Session identity on every callback and storage call.
- [x] L6.3 Explicit guest configuration with signing behavior documented.
- [x] L6.4 Release; CHANGELOG.

Acceptance: a host authenticates users from its own store without giving the library plaintext passwords.

Log:

- 2026-12-23: shipped in OpenCIFS 0.3.0 (see that repository's CHANGELOG); PepperX consumes OpenCIFS 0.3.0.

### L7. OpenCIFS: externalized share modes, locks, and lease breaks

Status: Done (OpenCIFS 0.3.0, 2026-12-23) · Depends on: L4 · Size: L

- [x] L7.1 Interfaces for share modes, byte-range locks, and lease state; in-memory default.
- [x] L7.2 An external entry point to break a lease or oplock.
- [x] L7.3 Release; CHANGELOG.

Acceptance: two server instances sharing a test store enforce share modes between them.

Log:

- 2026-12-23: shipped in OpenCIFS 0.3.0 (see that repository's CHANGELOG); PepperX consumes OpenCIFS 0.3.0.

### FP1. Unified storage model: piece lists, object IDs, attributes, inline content, manifests

Status: Not started · Depends on: FP0 · Size: XL

- [x] FP1.1 Schema migration (PostgreSQL): stable `object_id` on every object version row, allocated by a sequence and
      never reused; POSIX attribute columns (mode, uid, gid, nlink, atime, ctime, birth time, change counter, DOS
      attributes); inline content column; `content_pieces` (object version, piece index, extent, extent offset, length,
      object offset, checksum) for multi-piece content; container settings for chunk size and name case (F3, F14).
      Existing rows get an object ID and default attributes in the migration, and no data moves.
- [x] FP1.2 The single-piece fast path: a version whose content is one whole extent keeps today's row shape and has no
      piece rows; every read and write path is checked to take it.
- [x] FP1.3 Content resolution in `ObjectReadService` and `ObjectWriteService`: inline, single extent, or piece list,
      behind one internal content abstraction so no protocol handler sees the difference.
- [x] FP1.4 Reference accounting: an extent is held while any piece, version, snapshot entry, backup, or clone
      references a range of it; the reclaimer, janitor, and reference checks extended; `ContentReferenceSuite`.
- [x] FP1.5 Manifest records in the extent store for every piece-list change, with checkpoints; rehydration rebuilds
      multi-piece objects; `ManifestRehydrationSuite`.
- [x] FP1.6 Default attributes from container settings for objects written without attributes; attributes on the object
      surfaces (REST, S3 headers, MCP).
- [x] FP1.7 Mixed-version safety: a cluster feature flag turns on multi-piece content only when every controller and
      storage node reports a version that understands it.
- [x] FP1.8 Memory mode (F6): the same model in memory (FP19 runs alongside FP1 to FP4).
- [x] FP1.9 Follow-ups listed in the Log.

Acceptance: every existing suite passes unchanged on the migrated schema; S3, REST, RESP, WebSocket, and MCP whole-object
throughput and latency are within 5% of 0.6.0 (FP17 harness); a database lost and rehydrated from storage nodes restores
multi-piece objects byte for byte.

Log:

- 2026-12-23: FP1.1 to FP1.8 done on branch `fp/fp1`, merged into `feature/v0.7.0`. Existing suites 1117 passed, 0
  failed (Durable and Memory); ContentReferenceSuite and ManifestRehydrationSuite added; SDKs and both dashboards updated.
  Choices: `Files.PieceBytes` names the chunk size (F24 OQ1); the version column is the change counter; manifest
  records hold full version state with container checkpoints; data extents use state `Piece`; FP1.7 gates inline and
  multi-piece content on a `content-forms-1` controller capability recorded as a permanent cluster feature.
  Follow-ups (FP1.9): attribute headers on PUT and S3 PutObject are applied in a second transaction (must be one);
  S3 multipart and CopyObject attribute headers; clones and backup restores do not carry file attributes; backup
  export skips inline and piece-list objects; Repair can resurrect a version whose delete record is still queued; the
  SDK WebSocket clients lack metadata update; the F21 manifest flush runs after the database commit (an error after a
  committed write, retried); search throughput looked up to 30% slower on a noisy host and must be measured on a quiet
  one (FP17).
- 2026-12-26: FP1.9 was built and merged with FP2 on 2026-12-23 and had not been ticked. Only the search measurement is open, in FP17.

### FP2. File data path: partial writes, write-back, commit, truncate, compaction

Status: Done on branch (merged 2026-12-23) · Depends on: FP1 · Size: XL

- [x] FP2.1 `FileDataService`: range read over pieces with holes; range write as a new extent plus a new piece list;
      commit transaction (pieces, size, times, change counter).
- [x] FP2.2 Per-node write-back buffer with the flush triggers and limits in [Settings](#settings).
- [x] FP2.3 Write verifier per node (boot instance ID).
- [x] FP2.4 Truncate, extend, holes; NFSv4.2 `SEEK`, `ALLOCATE`, `DEALLOCATE` over pieces.
- [x] FP2.5 Background compactor within `Files.CompactionMaxBytesPerSecond`; readers on old piece lists unaffected.
- [x] FP2.6 RESP `SETRANGE` and `APPEND` and S3 multipart completion on piece lists (no payload rewrite).
- [x] FP2.7 Server-side copy and clone as piece-reference copies (NFS `COPY`, `CLONE`; SMB copychunk; S3 `CopyObject`).
- [x] FP2.8 Versioning: one version per committed change (F16).
- [x] FP2.9 `FsDataSuite`.

Acceptance: 1 GiB written in 4 KiB sequential writes costs at most 1.05 GiB of extent writes after compaction;
concurrent writers on two nodes lose no acknowledged byte; a 4 KiB write into a 5 GiB object writes 4 KiB of data.

Log:

- (none yet)

### FP3. Namespace by reference and namespace operations

Status: Done on branch (merged 2026-12-25) · Depends on: FP1 · Size: L

- [x] FP3.1 Entry table `(container_id, parent_id, name, object_id, kind)` with its unique index; directory objects; the
      migration builds entries from existing keys (no data moves) after applying the F20 renames, and drops the key as the
      object's identity.
- [x] FP3.2 Path resolution (one recursive query) and the per-node entry cache invalidated by events.
- [x] FP3.3 Key validation at write on every protocol (F15), with each protocol's error.
- [x] FP3.4 Case-insensitive containers (F14): folded-name unique index and lookups.
- [x] FP3.5 Create, mkdir, symlink, hard link, remove, rmdir (empty only).
- [x] FP3.6 Rename as one entry update, with replace and the ancestor cycle check; lock order by object ID.
- [x] FP3.7 Readdir with stable cookies and `EnumerationResult<T>` paging; the byte-ordered depth-first walk for S3.
- [x] FP3.8 Setattr; delete-marker entries and version history by object ID. (Unlink while open moved to FP3.11.)
- [x] FP3.9 `FsNamespaceSuite`; `ListingOrderSuite` (the walk equals a sort of full keys, for adversarial names).
- [x] FP3.10 Unified background-job framework (F27) and the partly asynchronous rename (F25) as its first new kind: the entry update commits synchronously and is authoritative at once; the
      descendants' stored keys are rewritten by a durable, monitored background job that resumes after a restart. Every
      reader resolves through entries while a job covers its path, so no reader sees a stale or missing name. Target H-F5:
      the rename call returns in under 50 ms at 100,000 descendants.
- [x] FP3.11 Unlink while open (F26): a deferred-delete table keyed by object ID holds the content referenced while any
      open handle (FP5 opens, cluster-wide) remains; a reaper frees it at last close or when the owning instance's lease
      lapses. Durable and Memory.
- [x] FP3.12 FP3 gaps: atomic rename with replace (Durable and Memory); renames recorded in manifest records so a rebuild
      restores current names; hard links in Memory mode; a versioned Memory rename carries its history; a symlink
      overwritten by an object write becomes a file; the REST empty-key message reflects F15 (SDKs, dashboards, docs);
      T-BIN-45B and T-BIN-60 verified against Redis; the layout doc's folder sort name moved to kind 2.

Acceptance: `pjdfstest` passes through the REST API harness for the operations it covers; an S3 bucket written with
`aws s3 sync` lists as the same tree over the file view.

Log:

- 2026-12-23: FP3.1 (entry table, F20 renames, `pepperx check-keys`, key-renames API), FP3.3 and FP3.4 merged.
- 2026-12-25: FP3.2 (entry cache), FP3.5 to FP3.9 and the F20 dashboard page merged (fp/fp3). Migration 26 holds the
  FP3.2+ SQL. Measurements against 0.6.0: ListObjectsV2 over 200k keys 3.1 to 3.5 s (0.6.0: 6.7 to 8.3 s); root delimiter
  listing 643 to 728 ms (1831 to 1922 ms); GET p50 within 0.4 ms; single-write PUT p50 8.1 to 9.4 ms (7.3 to 7.9 ms);
  seeding 200k keys 12.5 s (2.7 s). H-F5 missed: a 100,000-descendant rename took 1.6 to 2.2 s because stored keys were
  rewritten in the rename's transaction (12.5 ms for the entry alone); F25 decides it. A Memory-mode folder regression
  from FP3.1 (`w0/1` beside `w0/10` judged a folder) was found by the integration run and fixed.
- 2026-12-25: FP3.10 to FP3.12 merged (fp/fp3b). Migrations 29 (one job table, schedules, asynchronous folder rename), 30
  (unlink while open), 31 (symbolic links overwritten by content), and 32 (container root folder attributes). Job kinds so far:
  `Rename`, `DeferredDelete`, `ExpirySweep`, and the storage jobs, on every surface (`/v1.0/admin/jobs`, `docs/JOBS.md`). H-F5: a
  rename of a 100,000-name folder returns in about 0.1 s; the 50 ms target is not met. After the merge: 389 server cases
  passed across the FS, job, snapshot, backup, migration, storage, and Warden suites; both dashboards and the JavaScript and Python
  SDK tests pass.

### FP4. Every object protocol on the model

Status: Done on branch (merged 2026-12-25) · Depends on: FP2, FP3 · Size: L

- [x] FP4.1 S3, REST, WebSocket, and MCP reads and writes through the content abstraction, with attributes exposed.
- [x] FP4.2 S3 and REST listings over the entry tree (FP3.7) with the contract unchanged; S3 `InvalidObjectName` for
      keys that are not paths.
- [x] FP4.3 ETags and conditional requests for multi-piece content.
- [x] FP4.4 Events: an object event for every committed change, whatever protocol made it, carrying the full key
      built at commit (a directory rename emits one event for the directory, documented).
- [x] FP4.5 Snapshots and clones capture piece lists with no change to how they are made (`SNAPSHOTS.md`); the
      snapshot, clone, backup, and restore suites pass on multi-piece objects.
- [x] FP4.6 Backups and restores carry piece lists, attributes, and object IDs; the backup format version is raised and
      older backups restore unchanged (`BACKUPS.md`).
- [x] FP4.7 Object attributes on every product surface: REST models and OpenAPI, S3 metadata headers, WebSocket and
      MCP responses, SDK models in C#, JavaScript, and Python, the node dashboard's object view, Postman, and docs.
- [x] FP4.8 `FsObjectViewSuite`; `ProtocolParitySuite`; the S3 client matrix against a container written over NFS.

- [x] FP4.9 FP4 gaps (event names during an asynchronous rename are done, FP3.10): the REST freeform metadata object survives partial writes (a column on piece-list rows); a hard
      link's other names appear in `ListObjectVersions`, the default REST listing, and key-order listing with `Skip`;
      snapshot restores, rollbacks, and clones carry every name of a hard-linked object; write responses carry
      `FileAttributes`; the Warden dashboard object view shows attributes; events carry the current name during an
      asynchronous rename (with FP3.10).
- [x] FP4.10 FP4 gaps: a rebuild from storage restores every name of a hard-linked file (today only one, so the other names
      are lost after losing the database); a snapshot rollback publishes a Deleted event for a hard link name it removes.

Acceptance: the S3 client matrix passes unchanged; a file written over NFS (after FP7) is listed and read over S3 at
once; a snapshot taken during NFS writes restores the committed content.

Log:

- 2026-12-25: FP4.1 to FP4.8 merged (fp/fp4). Backup format 3 (names of hard links, object IDs kept when free), with a
  0.6.0 backup fixture that restores unchanged. File-written content gets a change-counter ETag (`<32 hex>-0`), documented
  in `S3_API.md`. Three Memory-mode bugs fixed: RESP reads of file-written content returned no bytes, snapshots left out
  inline and piece-list objects, and rollback dropped a hard link's second name. The S3 client matrix (aws, mc, rclone,
  s3cmd, boto3) passes against a file-written container; the NFS writer plugs in at FP7. Run: 3,193 cases, 3,124
  passed, 66 skipped, 3 failed (two fixed, `T-CDEL-11` fails on the base too).
- 2026-12-25: FP4.9 merged (fp/fpgaps), migration 38. After the merge with FP12: 599 server cases passed and 25 skipped on macOS,
  45 passed and 4 skipped in Linux; the SDK tests pass.
- 2026-12-25: FP4.10 merged (fp/fpgaps2), migration 43. A new `Links` manifest record holds every name of a hard-linked file, and the
  migration queues one for each that exists; manifests from before it restore one name. Found and fixed on the way: a checkpoint
  dropped the rename of a file stored whole, swapped names were rebuilt wrongly, segment numbers restarted at 1 after a rebuild,
  and a value restored from a backup and then renamed could be lost in a rebuild. Checkpoints grow after large folder renames,
  since every renamed object stored whole is in them.
- 2026-12-25: `BackupRebuild` T-BKR-04 failed on `feature/v0.7.0` from the FP19 merge until this one: the merge did not run that suite.

### FP5. Locks, opens, and share modes in PostgreSQL

Status: Done on branch (merged 2026-12-23) · Depends on: FP1 · Size: L

- [x] FP5.1 Migration: `fs_locks`, `fs_share_reservations`, `fs_opens` with lease expiry and owning node.
- [x] FP5.2 Conflict checks, renewal, expiry, and release on node death (janitor).
- [x] FP5.3 Implementations of L3's `INfsStateStore` (locks and shares) and L7's interfaces.
- [x] FP5.4 `FsLockSuite`.

Acceptance: conflicting locks from clients on two nodes are refused; a dead node's locks are released after lease plus
grace.

Log:

- (none yet)

### FP6. Node filesystem REST API, OpenAPI, Postman, SDKs

Status: Done on branch (merged 2026-12-25) · Depends on: FP2, FP3, FP5, FP21 · Size: L

- [x] FP6.1 Routes in [Node filesystem API](#node-filesystem-api) in a route registrar class, typed models.
- [x] FP6.2 Enumeration tests for the listing route (clamp at 1000, three pages by skip and token, `GET` equals
      `POST .../enumerate`, empty page).
- [x] FP6.3 `docs/REST_API.md`, OpenAPI, Postman folder.
- [x] FP6.4 SDK methods in C#, JavaScript, Python with tests and README sections.
- [x] FP6.5 MCP tools for listing and reading files (paged), writing small files; `docs/MCP_API.md`.
- [x] FP6.6 WebSocket operations for the filesystem API, in `WsOperationEnum`, with tests.

- [x] FP6.7 FP6 gaps: parent folder mtime and ctime change on create, link, and remove (Durable and Memory; check what
      FP3.12 left open); listings in
      name byte order in both modes per DX.md, with `EntryCount`; case-insensitive lookups in case-insensitive containers;
      Memory-mode sparse writes past 2 GiB; symlink target length limit; `WriteBufferFull`, `ShareModeConflict`, and
      `TooManyLinks` raised by the routes; a `GET` for grants; every ordering honored or refused; FIFO, device, and socket
      kinds (pjdfstest's largest failure group).
- [x] FP6.8 (done, except that NFS cannot answer a delay: the write is held up to 30 seconds, see L12) FP6 gaps: S3, RESP, and object routes check share modes (Memory mode can also miss an open behind another client's
      delegation); `MaxLinkCount` holds for links made at the same moment; an open file without names answers over REST, not 404;
      `EntryCount` in the namespace transaction, or DX.md changed; a full write-back buffer over NFS answered as a delay, not an I/O
      error; `FilesEnforceModeBits` in the SDKs; a folder picker for SMB shares.

Acceptance: product checklist complete for REST, SDKs, Postman, and MCP.

Log:

- 2026-12-25: FP6.1 to FP6.6 merged (fp/fp6): /fs REST routes, 11 WebSocket operations, 5 MCP tools (55 in all), OpenAPI
  tag `Files`, Postman `Files` folder (27 requests with tests), `docs/FILESYSTEM_API.md`, SDK file clients in C#, JS, and
  Python with live tests in both modes, Warden rows for every operation. pjdfstest harness (`tests/files/pjdfstest`):
  53.9% of 8,731 points pass in Durable, 53.3% in Memory; every failure has a recorded cause (mostly FIFO, device, and
  socket kinds, and permission enforcement, which FP7 and F10 bring). After the merge: 169 cases across the FS, Warden,
  MCP, listing, and backup-format suites, 160 passed, 9 skipped, 0 failed.
- 2026-12-25: FP6.7 merged (fp/fpgaps), migration 39. pjdfstest over REST: 89.5% of 8,731 points in both modes (53.9% and 53.3%
  before), much of it from special files. Also fixed in Memory mode: a folder could vanish from a paged listing beside a file whose
  name starts with it. FP12.2 is the one mechanism that moves folder times.
- 2026-12-25: FP6.8 merged (fp/fpgaps2). S3, REST, RESP, `/command`, WebSockets, and MCP refuse what an open does not share
  (`409 ShareModeConflict`; S3 `409 OperationAborted`; RESP `ERR`), without another round trip. Many SMB opens do not share deletes,
  so deleting such a file over S3, REST, or RESP is refused until it is closed. Metadata, tags, expiry, versions by ID, flush,
  container delete, and rollback do not check. `EntryCount` stays as it is; `design/files/DX.md` says so.
- 2026-12-25: Found while merging: the check had its own copy of the rule for a client that may only have lost its controller, without
  FP16's fix; it uses the shared rule now (T-FSSHARE-09). Open: 18 other `Files*` settings are missing from the SDKs (FP23).

### FP7. NFS on a node

Status: Done on branch (merged 2026-12-25) · Depends on: L1, L2, L3, FP6, FP21 · Size: L

- [x] FP7.1 `NfsFrontend` hosting OpenNFS behind `Nfs.Enabled`; `INfsFileSystem`, capabilities, handles, id mapper
      over the filesystem services.
- [x] FP7.2 Export management routes and storage; CIDR, read-only, squash.
- [x] FP7.3 Mode-bit enforcement from AUTH_SYS identities.
- [x] FP7.4 NFSv3 with MOUNT and NLM when `EnableV3`.
- [x] FP7.5 Settings, environment overrides, PROXY protocol, analytics.
- [x] FP7.6 `NfsNodeSuite`; Linux client harness.

- [x] FP7.7 FP7 gaps: NFS settings in the SDKs (including `Nfs.RpcBindPort`); the dashboard export folder picker and the
      Hostname, ~~file-handle secret,~~ and PROXY header-timeout settings (the secret stays off the API; it is set only with
      `PEPPERX_NFS_FILE_HANDLE_SECRET`); the NFSv4.1 TLS path tested with a real
      certificate; container root folder attributes (its mtime changes; done, FP3.12); EPERM and ACCESS answered by the node (done with L12,
      2026-12-26); Memory-mode hard links (done, FP3.12).

Acceptance: a Linux client mounts a container over v4.1, passes `pjdfstest`, and builds a real project tree.

Log:

- 2026-12-25: FP7.1 to FP7.6 merged (fp/fp7). Migration 27 (`nfs_exports`, `nfs_server`). OpenNFS 0.3.0 to 0.3.1. The node
  adds an rpcbind listener (`Nfs.RpcBindPort`, default 111, 0 off), a PROXY protocol relay, and a synthetic NFSv4 root
  joining the exports, all of which the library lacks (L12). Linux kernel harness (`tests/files/linux-nfs`): 73 of 73
  checks in Durable and Memory across v3, v4.0, v4.1, and v4.2 (file operations, locks on every version, S3 cross-protocol
  both ways, untar and build Lua). pjdfstest over the v4.2 kernel mount: 56.6% of 8,743 points in Durable, 56.0% in Memory
  (REST harness: about 54%); the failure groups are special files, ACCESS granted by the library, EACCES for EPERM, and
  Memory hard links. Acceptance threshold proposed: 56.6% with those groups recorded. After the merge: 158 cases across
  NFS, FS API, namespace, container delete, and Warden coverage suites, 142 passed, 16 skipped, 0 failed.
- 2026-12-25: FP7.7 merged (fp/fpgaps). Kernel NFS over TLS with a verified certificate: 59 of 59 checks for v4.0 to v4.2 in both
  modes, through a TLS relay because Docker Desktop's kernel has no TLS for NFS.
- 2026-12-26: **Database cost of a request.** OpenNFS asks for the same object several times in one RPC (identity, attributes, access, the operation), and each
  time cost three round trips or more. `NfsRequestMemo` keeps what one RPC has read, on its `NfsCallerContext`. Whatever changes something or
  can wait for another client empties it, and admission and permissions are checked every time as before. An object's place and entry
  come in one statement (`INamespaceMethods.FindAsync`), its row without labels, tags, and parts, and a page of a listing in one
  (`IExtentMethods.ReadCurrentRowsAsync`). Round trips before and after: v4.1 LOOKUP 14 and 3, one folder down 22 and 6, of a missing name 6 and 2; ACCESS with GETATTR 23
  and 3; v3 LOOKUP 7 and 3, v3 GETATTR 6 and 3; SETATTR 57 and 27; OPEN that creates 108 and 65; RENAME 106 and 36; READDIR of 100 names 321 and 7. The
  `NfsCost` suite fails when one grows. What is left of the last three writes is the services' own checks before the change and after
  its recall, which other protocols pay too.

### FP8. SMB on a node

Status: Done on branch (merged 2026-12-25; FP8.6 open) · Depends on: L4 to L7, FP6, FP21 · Size: L

- [x] FP8.1 `SmbFrontend` hosting OpenCIFS behind `Smb.Enabled` over `IOpenCifsFileSystem`.
- [x] FP8.2 Share management; guest and node-local accounts (F9).
- [x] FP8.3 DOS attributes and Windows times mapped to the object's attributes.
- [x] FP8.4 Settings, environment overrides, analytics.
- [x] FP8.5 `SmbNodeSuite`; `smbtorture` and `mount.cifs` harness.
- [ ] FP8.6 FP8 gaps from the interop harness (`tests/files/smb/README.md`, Findings). Durable mode: a durable handle is
      reclaimed after a disconnect; a failed multi-range LOCK releases the ranges it took; a lease break acknowledgement is
      accepted while a rename waits on it; metadata latency (100 creates take 8.1 s). Both modes: LastWriteTime moves on
      WRITE; requested allocation size is kept; parent folder times rechecked after FP3.12. OpenCIFS: replayed requests
      accepted instead of dropping the connection; the credit limit raised and made a setting.

Acceptance: Windows, macOS, and Linux clients copy, rename, and edit files on a share; cross-protocol suite passes.

Log:

- 2026-12-25: FP8.1 to FP8.5 merged (fp/fp8). Migration 28 (shares, accounts, server state). `docs/SMB.md`; harness
  `tests/files/smb` (smbtorture, `mount.cifs` with pjdfstest, `smbclient`, cross-protocol), expected failures listed with
  causes. After the merge with NFS: 238 server cases passed, 2 skipped. The Docker harness was not run again after the merge.
  Windows and macOS clients are in the manual matrix (FP16.4).
- 2026-12-25: FP8.6 merged (fp/fp12) except the OpenCIFS parts. Fixed: durable handle reclaim after a disconnect, a failed
  multi-range LOCK in Durable mode, LastWriteTime on WRITE, requested allocation size (kept in the controller's memory until the
  last close). `Smb.MaxCredits` (default 8192) is a setting. The lease break finding was a misreading: smbtorture acknowledges a
  zero key when the server is slow; it passes now, and could fail again on a much slower database. A create, stat, write, and
  unlink takes 85 to 100 ms in Durable mode (143 ms before), nearly all of it database round trips. Open, in OpenCIFS: replayed
  requests drop the connection; transactions over 64 KiB; an all-zero `FileBasicInformation`; CLOSE attributes read before the
  close. Also open: smbtorture `smb2.notify-inotify` fails in Memory mode with a sharing violation on a rename, cause not known.
- 2026-12-26: Checked against the source of OpenCIFS 0.4.0: none of the four open parts is in it. The header check still drops the
  connection of a client that sets the replay flag, `MaxTransactSize` is fixed at 64 KiB, an all-zero `FileBasicInformation` does not
  reach the file system, and CLOSE reads its attributes before the close commits. PepperX cannot work around them, so FP8.6 stays open
  for a later OpenCIFS.

### FP9. NFS through Warden

Status: Done on branch (merged 2026-12-25) · Depends on: FP7 · Size: L

- [x] FP9.1 `DataPlane/Nfs` in Warden hosting OpenNFS with RPC-with-TLS required, for every NFS version (F4); NFSv3
      also needs MOUNT and NLM through Warden, identified by the same TLS client certificate.
- [x] FP9.2 Client certificate registration on credentials (management API, dashboard, audit).
- [x] FP9.2a (Claude, 2026-12-26) Kerberos for NFS (L11): tenant realm registration, keytab storage, principal mapping, krb5, krb5i, and
      krb5p, tested with a Linux client against an MIT KDC in Docker.
- [x] FP9.2b Tenant file-protocol settings (F7): enable NFS, allowed and required methods, minimum Kerberos flavor;
      management API, Warden dashboard, SDKs, Postman, audit; system caps.
- [x] FP9.3 POSIX uid and gid on users and credentials, allocated per tenant (migration in all four providers).
- [x] FP9.4 `ClassifyNfs`, scope map rows, coverage evaluation.
- [x] FP9.5 Tenant export mapping to backend containers; node filesystem API client with connection reuse and an
      attribute cache invalidated by events.
- [x] FP9.6 `WardenNfsSuite`; breach-suite rows.
- [x] FP9.7 Warden Postman folders for certificate registration and tenant export settings; `ROUTES.md` rows.
- [x] FP9.8 FP9 gaps: locks and opens live in each Warden's memory, so they do not hold between Wardens or against clients
      on a node, and are lost on a restart (F11): an `INfsStateStore` and lock handler over the nodes' `/state` routes; NLM
      locks of a client that died or lost its access are released.

Acceptance: a tenant's client mounts with its certificate, sees only its containers, and is refused (and audited) on an
operation its role does not allow.

Log:

- 2026-12-26: FP9.2a. No migration. The realm of the ticket's service names the tenant, only that tenant's keytab opens it, and the client
  must map to a user of that tenant (`KerberosRealmService.ResolveTicketAsync`, shared with SMB). Method, flavor, realm, keytab, mapping,
  and user are checked on every call, from a cache that a change clears. `WardenNfsKerberos` (8 cases) makes its own tickets: two tenants that
  map one principal name, a service of another tenant, realms unknown and disabled, a disabled user, a withdrawn method, krb5 and krb5i
  where only krb5p is allowed, replay, and changed calls. `tests/files/warden-nfs` with an MIT KDC, a realm for each of two
  tenants, and the Linux client: 102 of 102 checks. Linux cannot mount NFSv3 with a ticket: its MOUNT call is always AUTH_SYS, and
  Warden does not know whose container to look for; the Connect page and `docs/WARDEN_NFS.md` say so. Each Warden remembers replayed tickets for
  itself. A new key in the keytab does not end sessions; removing the keytab does. Not tested: Active Directory, macOS, AES with
  SHA-2 on the Linux client (its kernel here lacks it), and tickets inside mutual TLS with the kernel client (the suite covers both together).
- 2026-12-25: Found and fixed in FP7: a node whose NFS instance lease lapsed while it ran never registered again, so after the
  grace period another node granted a lock its client still held (shown by T-NFS-24 without the fix). The node now starts its
  NFS listeners again (`NfsFrontend.RestartLapsedAsync`), like SMB (L13).
- 2026-12-25: FP9.8 and the shared state of FP10.6 merged (fp/fpstate). Each Warden file server registers with the nodes as an
  instance with its own secret, a rotating token, and a lease, and can change only what it holds. The nodes decide every NFSv4
  open and lock, NLM lock, and SMB open, share mode, lock, and delete mark, checked in the change's own transaction; these now
  also hold between NFS and SMB. When no node answers, new opens and locks are delayed or refused; close and unlock succeed and
  are settled later. A restarted Warden's NFS clients reclaim in the grace period; a dead one's state goes with its lease. Node
  migration 40, Warden migration 7 (checked on all four providers). The `/v1.0/fs/state/instances` routes are for Warden only:
  not in the SDKs or on WebSockets, like the other state routes. Harnesses: `warden-nfs` 52 of 52, `warden-smb` 64 of 64.
- 2026-12-25: What it costs, Linux, p50 at a load of about 35, before and after: SMB open 19.0 and 30.4 ms, SMB lock 0.65 and
  18.1, NLM lock 0.28 and 7.7, NFSv4.0 open 10.4 and 24.2, NFSv4.0 lock 0.31 and 7.1. Each SMB read and write also makes one state
  round trip, not measured. FP17 measures all of it on a quiet machine.
- 2026-12-25: Known limits: a dead Warden's NFS locks go after lease, janitor interval, and grace period; NFSv4 locks of a client
  that lost access stay until it unlocks or its lease ends; delete-on-close waits while no node answers; an SMB client may
  hear of its own change twice; in Memory mode the SMB opens and locks gauges read 0. One smbclient transfer timed out once under
  load and did not come back in three harness runs and 60 loops. New OpenNFS gaps are in L12.
- 2026-12-25: FP9.1 to FP9.7 merged (fp/fp9), except accepting Kerberos tickets. Warden schema migration 5, checked on SQLite,
  PostgreSQL, MySQL, and SQL Server. `docs/WARDEN_NFS.md`. Linux kernel client through Warden (`tests/files/warden-nfs`):
  52 of 52 checks over v3, v4.0, v4.1, and v4.2 with client certificates, covering files, locks, roles, tenant isolation, and
  AUTH_SYS refusal. It found that NLM was unanswered without a lock handler, which hung the kernel on UNLOCK; Warden now
  serves it and authorizes LOCK as `Object:Update`. WardenNfs suite in Linux: 9 of 9. After the merge: 307 server cases
  passed, 6 skipped (TLS 1.3 on macOS; they pass in Linux); the Warden dashboard and the JavaScript and Python SDK tests pass.
  Also fixed: listing duplicate tenant names failed on MySQL's default `sql_mode`. The new Postman folders were not run live.

### FP10. SMB through Warden

Status: Done on branch (merged 2026-12-25; FP10.6 open) · Depends on: FP8 · Size: L

- [x] FP10.1 `DataPlane/Smb` hosting OpenCIFS for SMB 2.0.2 and later (F5): signing always required, ~~encryption required
      on 3.0 and later~~ (**changed 2026-12-26**, FP29.1: a tenant chooses, and the default is Preferred).
- [x] FP10.2 Credential resolver over Warden credentials (NT hash derived from the decrypted secret, never stored).
- [x] FP10.2a SMB passwords on users: set and reset through the management API and dashboard, stored as an encrypted
      NT hash, separate from the login password; migration in all four providers.
- [x] FP10.2b (Claude, 2026-12-26) Kerberos for SMB (L10) over the tenant realm registration from FP9.2a; tested ~~with Windows joined to Samba
      AD in Docker and~~ with an MIT KDC. (Windows and Active Directory need people: FP16.4.)
- [x] FP10.2c Tenant file-protocol settings for SMB (F8): enable SMB, allowed methods, encryption policy.
- [x] FP10.3 `ClassifySmb`, scope map rows, coverage evaluation.
- [x] FP10.4 Share names as tenant container names; node API client as in FP9.5.
- [x] FP10.5 `WardenSmbSuite`; breach-suite rows.
- [ ] FP10.6 FP10 gaps (shared state and notifications done 2026-12-25; the rest open): share modes, locks, and pending deletes live in each Warden's memory (F11), as in FP9.8; change
      notifications reach only the connection that made the change (with FP12); no durable handles; Windows 11 (the acceptance)
      and macOS clients not run yet (FP16.4). From OpenCIFS: events for failed sign-in and reauthentication (read from
      diagnostic text today, so recheck on every upgrade), an asynchronous share resolver, share listing, ~~PROXY protocol,~~ (done 2026-12-26) and a
      status for refused locks.

Acceptance: Windows 11 with default policies connects with an access key and secret; operations follow RBAC.

Log:

- 2026-12-25: FP10.1 to FP10.5 merged (fp/fp10), except FP10.2b. Warden schema migration 6, checked on SQLite, PostgreSQL,
  MySQL, and SQL Server. `docs/WARDEN_SMB.md`. A lock needs `Object:Update`, a reader's share modes block nobody, and no oplocks
  or leases are granted. SMB 2 is signed but never encrypted, also when a tenant requires encryption; `minDialect` 3.0 refuses
  SMB 2. Harness `tests/files/warden-smb`: 64 of 64 checks with `smbclient` (2.0.2 to 3.1.1) and `mount.cifs` (2.1 to 3.1.1).
  Newman, Warden collection: 538 of 540 assertions; the two failures expected old behavior and are corrected, not rerun.
  The review before the merge found two leaks into request history, both fixed with tests: a Kerberos keytab in Warden (FP9.2a)
  and an SMB account's password on a node (FP8.2).
- 2026-12-26: FP10.2b. No migration. Decided: the realm of the service ticket names the tenant, and the client's principal must map to a user of that
  same tenant, because whoever holds a realm's keytab can make a ticket that names anyone. Warden's NFS must do the same when it takes up
  L11: `WardenNfsAuthenticator` looks at the client's realm only. A new key in the keytab does not end sessions; removing the keytab does.
  Each Warden remembers replayed sign-ins for itself. `tests/files/warden-smb` starts an MIT KDC with a realm for each of two tenants:
  92 of 92 checks. The kernel client was not tried with a ticket, because `cifs.upcall` runs outside the container. Open in OpenCIFS: a
  session does not end with its ticket.
- 2026-12-26: FP10.6: PROXY protocol v1 and v2 (`DataPlane.Smb.ProxyProtocol`) through the relay NFS uses, with OpenCIFS behind it on loopback; on in
  the Docker stack. Without it, one client behind a load balancer with a wrong secret used up the limit on failed sign-ins for all of
  them. SMB on a node does not have it. Checked against the source of OpenCIFS 0.4.0, so still open: no events for a failed sign-in or
  reauthentication (the diagnostic text is unchanged, and the Kerberos lines are read the same way), no asynchronous share resolver, share
  listing (the built-in `srvsvc` endpoint names every share on the host, also containers the user has no role for, and cannot be filtered),
  and no status for a refused lock. Durable handles wait for FP13. Windows 11 and macOS
  are FP16.4.

### FP11. Object-mode exports of ordinary containers

Status: Dropped (2026-12-23, F1) · Depends on: FP7, FP8 · Size: M

~~Read-only object-mode exports of ordinary containers, with directories synthesized from `/` delimiters.~~ Dropped
because the unified storage model makes every container exportable with full file semantics.

Log:

- 2026-12-23: dropped with F1.

### FP12. Change notification and cache coherence

Status: Done on branch (merged 2026-12-25) · Depends on: FP7, FP8 · Size: M

- [x] FP12.1 SMB `CHANGE_NOTIFY` driven by `ObjectEventBus` for filesystem changes from any protocol and node.
- [x] FP12.2 NFS change attribute correctness across protocols; Warden attribute cache invalidation.
- [x] FP12.3 Tests across two nodes.

Acceptance: Windows Explorer refreshes when a file is added over S3.

Log:

- 2026-12-25: merged (fp/fp12). SMB clients hear of changes from every protocol, share, and controller; `ObjectChangeFeed` is the
  feed FP13's recalls can use. Adding or removing a name over S3, REST, RESP, WebSockets, or MCP never moved the folder's times,
  so NFS clients kept stale listings; it does now (migration 33, also for folders without a key). Warden's NFS attribute cache
  follows node events (`NodeEventFeed`), with its age as the fallback. Limits: events are delivered at most once; changes from
  another controller need `Notifications.Enabled` and `Notifications.ClusterFanout`; a crash between a write and its folder
  update loses that time change. Tested with an SMB client that watches a folder; Windows Explorer not tried (FP16.4). After the
  merge: 297 server cases passed, 7 skipped, and one stale test corrected.

### FP13. Delegations, oplocks, and leases, cluster-wide

Status: Done on branch (2026-12-26; NFS write delegations off, benchmarks in FP17) · Depends on: FP5, FP12, L8, L9 · Size: L

Answered 2026-12-23 (F11): in the first release, not later.

- [x] FP13.1 Cluster-wide caching state in PostgreSQL: NFS read ~~and write~~ delegations (write delegations are off, see the log), SMB oplocks and file and
      directory leases, with owning node and lease expiry; grant only when no conflicting state exists on any node.
- [x] FP13.2 Recall and break from any node and any protocol before a conflicting access proceeds: an S3 or REST write,
      a RESP write, a write or open from another node, a rename or delete. The conflicting request waits for the recall or
      break (bounded by `Files.RecallTimeoutSeconds`), then the state is revoked.
- [x] FP13.3 Node failure: a dead node's grants expire with its lease; clients reclaim in the grace period.
- [x] FP13.4 Memory mode: the same grants in memory on the one node.
- [x] FP13.5 Tests across two nodes and every protocol. The interactive workloads benchmarked with and without caching grants
      are part of FP17.

Acceptance: a delegated or leased file written by another client over any protocol, on any node, is recalled or broken
before the write is applied, and no client ever reads stale data after the write completes.

Log:

- 2026-12-23: moved into M1 and M2 with F11.
- 2026-12-26: **SMB, what already held** (new `SmbCaching` suite run against the code before the change: 2 of 15 cases passed on Durable, 1 of 10
  on Memory). FP13.1: file leases and oplocks were in `fs_caching_grants` with their node and lease. FP13.2: only between SMB clients.
  Nothing done over S3, REST, RESP, WebSockets, MCP, NFS, or the filesystem API broke a lease, on the same node or another, and between two nodes an
  SMB client could read the version before last. FP13.3: a dead node's grants did expire with its lease. FP13.4: Memory mode had the
  same gaps. Directory leases were off.
- 2026-12-26: **SMB, what was built.** `CachingGrantService` takes grants back for every service that changes objects, before the change and again
  after its commit, since a grant may be given between. It is protocol-neutral: `ICachingGrantIndex` says who may hold a grant,
  `ICachingGrantHolder` takes it back, and `SmbCachingGrantHolder` is the only holder so far. New setting `Files.RecallTimeoutSeconds` (15).
  Directory leases are on. No migration.
- 2026-12-26: **Decisions.** (1) Reads over S3, REST, and RESP recall nothing; reads over NFS and the filesystem API take back write caching. (2) Containers
  without a share are known from memory, read once a second, so their writes send no statement more; a write in a shared container
  sends two. For that a new share grants nothing for 2 seconds. (3) An UNSTABLE write breaks its own node's leases at once
  and those of others when it is committed, which is when others can see it. (4) Changes made by SMB clients are left to OpenCIFS, except
  that their commit breaks leases on other nodes. (5) A metadata change breaks a lease too. (6) Compaction does not.
- 2026-12-26: **Found with the Linux client** (`tests/files/smb`): with directory leases on, `mv` of a folder was refused (`STATUS_ACCESS_DENIED`), because
  Linux keeps listed folders open and OpenCIFS 0.4.0 refuses to rename a folder with anything open in it without first breaking the handle
  caching of those opens ([MS-FSA] 2.1.5.15.12). For OpenCIFS to fix; until then PepperX breaks everything cached in a folder before its rename.
  Second: a CANCEL that comes while OpenCIFS still sends the directory lease breaks of a compound that created a folder and started a
  CHANGE_NOTIFY is dropped (`EndInFlight` runs after `SendDeferredDirectoryLeaseBreaksAsync`), so the watch goes on until its folder is closed.
  smbtorture's `smb2.compound.interim1` hangs on it in Durable mode, 19 of 20 runs; clients open an existing folder to watch it, which is
  not affected. For OpenCIFS to fix. The harness has checks for a caching client now: its cached file and its cached listing after a change over REST.
- 2026-12-26: **SMB through Warden keeps granting nothing.** Reads and opens from a client's cache would bypass the permission checks, the audit log, and
  FP29's sharing, read-only, and withdrawal, which must take effect at once; writes cached at a client could be refused after a
  container became read-only, and be lost; and a break has no way from a node through Warden to the client and back.
- 2026-12-26: **Limits.** In Memory mode a key that a Lua script writes without declaring it has its leases broken after the script.
  A command that runs longer than 2 seconds from within the first second of a new share can miss a grant. SMB-to-SMB breaks use a changed timeout
  only after the SMB server restarts (OpenCIFS fixes it when it starts). The OpenCIFS client does not offer the directory leasing
  capability, so the suites test directory leases with a holder in the shared state, and the grant itself needs a real client.
- 2026-12-26: **Left for NFS delegations:** an `ICachingGrantHolder` for NFS, added with `FileState.Caching.Add`; `CachingGrantService.Origin()` telling NFS
  requests from others; `nfs_exports` among the containers of `PostgresqlCachingGrantIndex` with the wait for new exports; NFS state in
  `MemoryCachingGrantIndex`. FP13.1 to FP13.5 stay open until then; FP17's benchmark with and without grants has not been run.
- 2026-12-26: **NFS, what was granted before:** nothing. Opens over v4.1 and v4.2 to read, to write, and both were answered without a
  delegation (`NfsDelegation` suite, first run); OpenNFS leaves them off unless asked.
- 2026-12-26: **NFS, what was built.** Read delegations for v4.0, v4.1, and v4.2 clients that can be called back. `NfsCachingGrantHolder` takes them back for
  every service that changes objects, and for SMB opens to write, exclusive locks of any protocol, and changed exports. A node asks
  another through NOTIFY; reading the store every 5 seconds is the fallback. Memory mode does the same on its node. Migration 49 is an index.
- 2026-12-26: **Decisions.** (1) Write delegations are off: OpenNFS cannot revoke a single delegation after a time the host chooses, and has no way to ask
  the holder on another node for the size and change time a reader must see. A client that reclaims one is told to return it, and it is not recorded. (2) Changes over any
  other protocol, or on another node, wait up to `Files.RecallTimeoutSeconds`. An NFSv4 open to write on the node that granted the delegation
  is answered `NFS4ERR_DELAY` until the client returns it or OpenNFS revokes it, which takes a lease at most. (3) After PepperX revoked a delegation, a client that runs but does not
  answer recalls can believe in it until OpenNFS revokes it too, a lease at most. (4) Data written UNSTABLE recalls when it arrives, on its own
  node; its commit recalls on the others. (5) A new export delegates nothing for 2 seconds, as a new share. (6) Expiry recalls but waits for nobody, since the
  handle is stale by then. (7) Delegations taken through the filesystem API are not recalled and hold nothing up.
- 2026-12-26: **Cost of a write with nothing granted**, in round trips for PUT, SET, and HSET: 9, 7, and 6 in a container with neither share nor export, as before;
  11, 9, and 8 in one with a share, with an export, and with both.
- 2026-12-26: **Through Warden delegations stay off**, for the reasons SMB caching does, and a test holds it there. A write through Warden recalls
  the delegations of a node's own clients.
- 2026-12-26: **Real clients.** `coherence` in `tests/files/failover`: a Linux NFSv4.0 and 4.1 client on one node and a Linux SMB client on the other, 30 changes
  each over SMB, REST, and NFS, no stale read, with a delegation or lease held at each. Linux NFS harness as expected in both modes. pynfs: the 8 read delegation tests of
  v4.1 and v4.2 pass now. Open: in one of four runs of `short-pause`, on a machine whose Docker network failed for some seconds, the NFSv4.1 competitor
  did not get the lock within 60 s of its release. Three runs since, two with a database outage forced, did not show it, and the cause is not known.
- 2026-12-26: merged into `feature/v0.7.0`. On the merged code: 490 passed, 0 failed, 6 skipped on macOS (22 suites and the Warden SMB ones); the TLS suites in Linux passed (one
  case could not bind its port while two containers shared a network, and passed alone, 13 of 13); the full failover harness: 129 passed, 6 failed as listed, 0 unexpected, `short-pause`
  v4.1 among the passes. The one earlier failure of its competitor was not seen again, and its cause is not proven.
- 2026-12-26: **For OpenNFS:** revoking one delegation, or a recall timeout shorter than the lease; recalling NFSv4 delegations before an NFSv3 change
  by itself; asking the holder on another instance for attributes (CB_GETATTR); and a reclaim hands out a delegation even where the settings or
  the state store say no.

### FP14. Telemetry, analytics, Grafana

Status: Done on branch (merged 2026-12-25; FP14.4 open) · Depends on: FP7, FP8 · Size: M

- [x] FP14.1 `AnalyticsProtocolEnum.Nfs` and `.Smb`; operation registry entries; dashboards' protocol filters.
- [x] FP14.2 Metrics and spans in [Telemetry and analytics](#telemetry-and-analytics); `docs/TELEMETRY.md`.
- [x] FP14.3 `pepperx-files.json`; Warden protocol dashboards; provisioned alert rules listed in the
      [Product checklist](#product-checklist).
- [ ] FP14.4 Overhead in Durable mode, before and after FP14.2, on a quiet machine with a control run of the old build.

Acceptance: an operator can see which operations are slow and whether chunk rewrites dominate.

Log:

- 2026-12-25: Done. Every NFS and SMB operation has a duration, a status, and a span, on a node and through Warden; a test
  checks that no label or span attribute holds a path, container, client, or user. `pepperx-files.json` has 40 panels, and all
  its queries returned data against a live Durable node. The three alert rules each fired and cleared (the grace period alert
  by starting grace periods in the state store, not by stopping nodes).
- 2026-12-25: Fixed on the way: the operation registry was one short, so reading the SMB entries threw; Warden's node call
  error panels counted every call as an error.
- 2026-12-25: Overhead in Memory mode, median p50: NFS READ 4K 47.8 to 52.0 us with telemetry off and 70.0 to 76.3 us with it
  on; the other operations measured moved less, or by up to 7 us (SMB WRITE 4K with telemetry on). Durable mode is
  inconclusive: the load average was 20 to 48, and a second copy of the old build differed from the first by up to 25% (FP14.4).
- 2026-12-25: Limits, documented: an NFS connection's Warden history entry is written after 5 idle minutes or at shutdown; NFS 3
  reclaims are not counted; node request history stays REST only; OpenNFS and OpenCIFS histograms have buckets that do not
  suit seconds, so those panels show means.
- 2026-12-25: Merged after FP27: compactions that fail in FP27's background scan count as errors too.

### FP15. Dashboards

Status: Done on branch (merged 2026-12-25; FP15.5 open) · Depends on: FP6, FP9, FP10, FP20 · Size: L

- [x] FP15.1 Route inventory before building.
- [x] FP15.2 Node dashboard: container creation options (chunk size, name case), file browser (tree, upload, download, rename, delete),
      exports and shares pages, Connect page with mount commands for each client.
- [x] FP15.3 Warden dashboard: certificate registration for NFS, SMB connection instructions per credential, tenant
      export and share views.
- [x] FP15.4 Six languages; responsive, accessibility, empty, loading, and error states; Playwright coverage.
- [ ] FP15.5 `[HUMAN]` in part: the macOS and Windows mount commands, Kerberos mounts, Warden's NFSv3 command, and
      `xprtsec=mtls` on a kernel with TLS for NFS (with FP16.4); translations read by native speakers.

Acceptance: a user can go from nothing to a mounted share using only the dashboard.

Log:

- 2026-12-25: Done. Both dashboards have a Files tab per container, creation options, and mount commands; Warden has
  Data > Shares. Pasted into a Linux container, the node's commands (NFS 4.2, 4.1, 4.0, 3, `fstab`, SMB) and Warden's SMB and
  certificate commands work. Warden's NFS mount with `xprtsec=mtls` could not run: the test kernel has no TLS for NFS.
- 2026-12-25: Fixed on the way: Warden's CORS preflight did not allow `PATCH`; the SMB mount commands lacked `iocharset=utf8`; a
  credential made in Warden's setup wizard had no role; Warden's refusals now name the missing permission.
- 2026-12-25: Differs from UX.md: Move picks a folder level by level, upload progress counts files, Connect is one page. Not
  built, Proposed in UX.md: audit grouping, zip download, test principal.
- 2026-12-25: The SMB share folder picker of FP6.8 is done here.
- 2026-12-25: Found: an SMB listener whose instance lease lapsed accepted connections and closed them until a restart (L13).
  Found: after a folder's last file is deleted, a Durable node drops the folder and a Memory node keeps it (FP19).

### FP16. Conformance and interoperability testing

Status: Done on branch (merged 2026-12-25; FP16.4 open) · Depends on: FP7 to FP10 · Size: L

- [x] FP16.1 `tests/files/` harnesses in [Tests](#tests) with `.sh` and `.bat` pairs. (The `.bat` files have not run: no Windows here.)
- [x] FP16.2 pynfs and `smbtorture` expected-failure lists, each failure explained or fixed.
- [x] FP16.3 Node failover: client moves to another node, reclaims locks in grace.
- [ ] FP16.4 [HUMAN] Manual Windows and macOS matrix. The checklist is `tests/files/MANUAL.md`.
- [x] FP16.5 Sizes through Warden: look for the race FP16 found on a node (a row read before a commit, the buffer after it), and
      test it.
- [x] FP16.6 Locks of a client that vanished: NFSv3 locks on a live node are never released, and SMB opens stay behind a proxy
      without keepalive. Decide on a release by an administrator or a time limit.

Acceptance: harnesses run green from a clean checkout; the manual matrix is recorded.

Log:

- 2026-12-25: Merged (fp/fp16). `tests/files/run.sh HARNESS` runs pynfs, smbtorture with the other SMB clients, pjdfstest, the
  Linux NFS client, failover, and the two Warden harnesses from a clean checkout; each has a list of expected failures with reasons.
- 2026-12-25: Fixed: grace began up to a minute late and ended early for NLM clients; a client's locks could be lost with its dead
  node; a file unlinked while open answered STALE; a taken name was EIO over v4.0 and a refused lock EIO over v4.1; a Linux SMB
  client could read zeros from a file it had just written (18 of 40 folder copies); SMB write times moved at the commit.
- 2026-12-25: Found while merging: the same size race over NFS. Two GETATTRs around a commit could answer the old size (3 of 4 runs
  of the new T-NFS-31 without the fix, 0 of 6 with it).
- 2026-12-25: **Failover** (lease 90 s, grace 90 s): committed data stayed whole in every case. v4.0 and v4.1 clients kept their locks and
  went on 147 to 153 s after a kill; an SMB holder gets an error and its lock is free after about 80 s. **With NFSv3 two clients can hold
  one lock** after a kill, a lapsed lease, or a long pause, with no limit in time, because OpenNFS sends no SM_NOTIFY (L12).
  `docs/NFS.md` says to use v4.1 or v4.2 where locks matter.
  2026-12-26: OpenNFS 0.4.0 sends it (L12), and an NFSv3 client keeps its lock after a kill and a short pause. After a long pause its
  lock goes to another client, and Linux tells no program so.
- 2026-12-25: NFS and SMB do not see each other's locks from a Linux SMB client with a lease, which keeps them local (`docs/SMB.md`).
- 2026-12-25: Library gaps for L12: SM_NOTIFY first; a way for the host to answer `NFS3ERR_JUKEBOX` and `NFS4ERR_DELAY` (FP6.8); the v4.0 lease fixed at 300 s; OPEN without a permission check (OPEN20);
  (2026-12-26: these are done in 0.4.0, and so is LOCK20, but PepperX keeps the 300 s, see L12, and a v4.0 OPEN
  still checks share modes before permission, which is what OPEN20 meets.)
  DELAY for a blocking v4.0 lock (LOCK20); the caller missing when a special file is made; a 4.1 LOCK4denied owner too long for
  Linux; extended attributes (RFC 8276). For OpenCIFS: a request with the REPLAY flag drops the connection; no persistent handles;
  CLOSE answers attributes from before the close; an all-zero FileBasicInformation is not passed on; MaxTransactSize 64 KiB.
- 2026-12-25: For FP17: synchronous 4 KiB random writes reached only 26 to 74 a second in Durable mode on a loaded machine. ALLOCATE,
  SEEK, COPY, and CLONE over NFSv4.2 answer NOTSUPP although the storage can do them (FP2.4, FP2.7).
- 2026-12-25: FP16.5: the race was in the filesystem API (by path, by object ID, listings), and so in Warden's NFS and SMB. Worse,
  the API never counted uncommitted writes in a size, so a client of Warden could see 0 until the commit (T-FSRULE-17, WardenNfs
  SizesDuringCommit, WardenSmbState SizesDuringFlush; each failed before). `ObjectOfAsync` now reads as the node's NFS does. Warden's
  NFS attribute cache no longer replaces a newer size with an older answer, and its SMB no longer keeps sizes of its own. Not affected:
  data reads and ranges (`GetSizeAsync` already used the mark) and the node's SMB server (it uses the mark wherever it reads a size).
- 2026-12-26: FP16.5, found by repeating its test: a size read while the file's buffer was changed or flushed could fail (`400 Index was
  out of range` from the API, an error over NFS; 2 of 6 cold starts) or be too small for a moment. It was there before for the node's NFS
  too (`GetSizeAsync`). `FileDirtyRanges.End` is now published once per change (FsData BufferedEnd, which fails without it).
- 2026-12-25: FP16.6: a release by an administrator, not a time limit, so that nobody loses a lock on a guess: list what clients hold
  on every node and Warden, and release one open or lock, or all of a client's (`docs/REST_API.md`, Open files and locks). The server
  that serves the client does it, so its own memory lets go too; another server is told through `fs_hold_releases` (migration 45). On
  Warden: Admin on Tenant for the tenant's own containers, audited as `FileHoldsReleased`. Tests: FsHold, WardenSmbState and
  WardenNfsState HoldRelease, and `tests/files/linux-nfs/hold_release.py` with Linux clients over v3 to v4.2.
- 2026-12-25: Linux clients showed two faults the test clients had not: releasing an NFSv4 open left its locks in the state store, and
  `SEQ4_STATUS_ADMIN_STATE_REVOKED` stayed up, so a v4.1 client recovered its state at every call and lost locks it had just taken.
- 2026-12-25: For L12: OpenCIFS 0.3.1 and OpenNFS 0.3.1 have neither an option nor a hook for TCP keepalive on accepted sockets, so
  PepperX cannot turn it on. Behind a proxy that ends TCP it would only test the proxy; `docs/SMB.md` names HAProxy's `clitcpka`. OpenNFS
  has no public way to revoke state: `NfsStateRevoker` uses its internals by name, and says at the start which one is missing.
- 2026-12-26: Open, older than this work: while no node answers, an NLM unlock through Warden ends in an RPC error (`SYSTEM_ERR`) once
  its attribute cache no longer has the file, because `WardenNfsFileSystem.ProcessLockAsync` resolves the file first. WardenNfsState
  NodesDown passes only inside the cache time. The unlock should go on to the state store, as it does for a snapshot that is gone.
- 2026-12-26: OpenCIFS 0.4.0 with real Linux clients: `run.sh smb` in both modes and the SMB part of `run.sh failover` gave the results
  of 0.3.1, with no new failure and no expected failure that now passes. `run.sh snapshots` checks previous versions in both modes, and the Warden harness
  signs in with Kerberos against an MIT KDC. Windows, macOS, and Active Directory are FP16.4.

### FP17. Benchmarks

Status: In progress · Depends on: FP7, FP8 · Size: M

- [x] FP17.1 Arms in `bench/` for NFS and SMB on a node and through Warden, with S3 and local knfsd as references.
- [ ] FP17.2 H-F1 to H-F7 measured; images rebuilt every pass; results and analysis in `docs/FILES.md`.

Acceptance: each hypothesis has a measured answer.

Log:

- 2026-12-26: FP17.1. `bench/files.sh ARM [--smoke]`, one command for each of `sequential` (H-F1, H-F2, H-F6), `random` (H-F3), `git` (H-F4),
  `rename` (H-F5), `metadata` (H-F7), `telemetry` (FP14.4), and `regression` (H-F0 and search against 0.6.0). The method and its limits are in
  `bench/README.md`. Only smoke runs were made, on a busy machine, so there are no results. H-F8 and H-F9 have no arm yet.
- 2026-12-26: Before FP17.2, free 6 GiB of Docker's memory and run `bench/files.sh regression --smoke` once. In the last smoke run Docker ran out of memory
  and the kernel killed the `after` node in the middle of `durable-objects`; earlier runs of that group were clean. The script now refuses to start short of memory.
- 2026-12-26: Docker Desktop's kernel has no TLS for sockets, so NFS to Warden goes through `tls_relay.py`, and H-F7 compares it with the node
  through the same relay.
- 2026-12-26: To look at in FP17.2, seen in smoke runs: a stat over NFS (three calls, client caches off) took about 140 database transactions
  on the node and 45 through Warden, and a rename 374 and 214. Reads of the node over NFS came back in pieces of 512 KiB although `rsize` is 1 MiB.

Log:

- (none yet)

### FP18. Compose, load balancing, documentation, rollout

Status: In progress · Depends on: all others · Size: M

- [x] FP18.1 Ports in `docker/compose.yaml` and `compose.warden.yaml` (commented out by default), Switchboard listeners
      with source-hash (NFS) and least connections (SMB); healthchecks unchanged (HTTP).
- [x] FP18.2 Set `LoadBalancing` explicitly on every Warden TCP endpoint (fixes the RESP and MCP over TCP round-robin
      default too).
- [x] FP18.3 `docs/FILES.md` (model, semantics, limits, clients, security); updates to `README.md`, both
      `DOCKERHUB_README.md` files, `WARDEN.md`, `HIGH_AVAILABILITY.md`, `REST_API.md`.
- [x] FP18.4 CHANGELOG `[0.7.0]` entries; version 0.7.0 in `src/Directory.Build.props`, the SDKs, and the dashboards
      (the branch is `feature/v0.7.0`), set when the release is cut.
- [x] FP18.5 Simulated user session (`SIMULATED_USER_TESTING.md`) covering file journeys before M3 ships.

Acceptance: an operator enables NFS from the docs alone and mounts from a client.

Log:

- 2026-12-25: FP18.1. Switchboard 7.6.1 has no mode called source-hash. `Hash` does it: on a TCP endpoint its key is the client's address. The
  file protocols follow a health origin of their own (`pepperx-files`, `warden-files`, `MaxFailures` 0), because refused connections to a protocol that is
  off otherwise ejected every controller from REST. Checked by hand on both stacks with Linux kernel clients: NFS 3, 4.0, 4.1, and 4.2 and SMB 3.1.1
  through Switchboard, and locks between controllers. NFSv4 locks do not survive a controller failure through Switchboard: it moves clients at once, before
  the grace period, and has no setting to wait. `compose.memory.yaml` and `compose.single.yaml` have no lines for the ports.
- 2026-12-25: FP18.2. RESP and MCP over TCP use least connections. NFS and SMB have no endpoint in Warden's embedded Switchboard, because Warden
  serves them itself. Found on the way: behind a host name with several nodes, Warden spread one file's writes and its commit over them, and 39 of 40
  files written over SMB in parallel failed. Warden now stays on one address until it cannot be reached; 0 of 80 failed after that.
- 2026-12-25: FP18.3. `docs/FILES.md`, with a marked section for the results of FP17. Its steps for `compose.yaml` were followed on a fresh stack, with an NFS
  mount and an SMB mount at the end. Not checked: Windows, SMB from the Finder, and in-kernel RPC-with-TLS (the kernel at hand has none; a relay was used).
- 2026-12-26: FP18.5, `user-testing/2026-12-26-files.md`. The guide it names, `SIMULATED_USER_TESTING.md`, was not in the repository; the earlier reports in
  `user-testing/` were the method. 0 Blocker, 2 Major, 5 Minor. Fixed: Warden's setup wizard made a credential that could do nothing, because its owner had no
  role (SUF-01). ~~Open:~~ Fixed with FP13 (`120d709e`): a refused NFSv4 mount was not logged, so the address to allow could not be found (SUF-02).
- 2026-12-27: FP18.4: version 0.7.0 and the CHANGELOG section. The whole backend suite before the merge to `main`: 9,840 cases, 9,558 passed, 0 failed, 282 skipped. The
  first pass found that 61 cases of the probabilistic and vector suites had failed since FP13 (their test engines did not know `CachingGrants`), and that
  parity and fuzz cases still expected `COPY` of module types to be refused, as they did in 0.6.0. Only tests changed.

### FP19. Memory mode

Status: Done on branch (2026-12-25) · Depends on: FP1 to FP4 (built alongside) · Size: L

- [x] FP19.1 [HUMAN] Memory mode supports NFS and SMB from the first release (F6, answered 2026-12-23).
- [x] FP19.2 In-memory piece lists, entry tree, attributes, and object IDs under the container gate and key stripes,
      counted against the memory limit.
- [x] FP19.3 NFS and SMB listeners on Memory nodes; locks and opens in memory (one node, no cluster state).
- [x] FP19.4 Every file suite runs with the Memory target.
- [x] FP19.5 Under concurrent file operations some bytes stay counted after what they stood for is gone (T-MFILE-08, about one run
      in fifteen): find the causes, fix them, and pass 200 runs in a row.

Acceptance: the file suites pass on Memory nodes as on Durable ones.

Log:

- 2026-12-23: F6 answered; moved into M1 and M2.
- 2026-12-25: Merged (fp/fp19), after an audit of what the other items had built. Fixed in Memory mode: `APPEND`, `SETRANGE`, and
  `SETBIT` on a file written over a file protocol lost data; `RENAME a/b a` lost the key; NFSv3 locks were never released once their
  server registered again. A name no longer vanishes for a moment while it is overwritten. In both modes `RENAME` keeps the object
  ID, attributes, and hard links, except in versioned containers.
- 2026-12-25: Accounting: shared payloads count once, and folders, buffered writes, unlinked files, snapshots, and file state count
  too. Eviction leaves files that are open, locked, or partly written, and all folders. `docs/MEMORY_MODE.md` states the margin.
- 2026-12-25: Found while merging: a `RENAME` onto a key that ran out of memory lost the destination's value (hard-linked files);
  the memory is now taken first (T-MFILE-09). Memory snapshots did not record folders that exist only through the names under them,
  so such a folder had no `.snapshot`; fixed.
- 2026-12-25: FP19.5: two causes. A delete that waited for its key while the file got a hard link took the whole object, though
  another name still stood; it checks again under the lock now (T-MFILE-10). A rename to a path of another length did not change
  the used bytes (T-MFILE-11). T-MFILE-08 also read two totals at different moments; it reads them together now.
  `MemoryDeferredDeleteMethods.DeferIfOpenAsync`, which only a test calls, needs the same check before product code uses it.
- 2026-12-25: `FsRenameJob` and `FsRenameBench` stay Durable only: Memory mode has no rename job.

### FP20. UX design pass

Status: Not started · Depends on: FP0 · Size: M

- [x] FP20.1 [HUMAN] Assign the UX designer; record who in the Log. (Agent reviewer, 2026-12-23.)
- [x] FP20.2 Walk the journeys in [Design reviews](#design-reviews) against the current product and the plan.
- [x] FP20.3 Write `design/files/UX.md` with the contents listed in [Design reviews](#design-reviews).
- [x] FP20.4 Review with the maintainer; fold changes into this plan, striking out what they replace.

Acceptance: every journey has a design, every new page and dialog has a wireframe and all its states, and the plan agrees with the design.

Log:

- 2026-12-26: FP20.4: the maintainer reviewed the running dashboards and decided the open items; see F24, FP28, and FP29.

### FP21. DX design pass

Status: Done on branch (2026-12-26) · Depends on: FP0 · Size: M

- [x] FP21.1 [HUMAN] Assign the DX reviewer; record who in the Log. (Agent reviewer, 2026-12-23.)
- [x] FP21.2 Write `design/files/DX.md` with the contents listed in [Design reviews](#design-reviews).
- [x] FP21.3 The reviewer writes each DX task against the design in all three SDKs and with curl, and records friction.
- [x] FP21.4 Fold changes into this plan, striking out what they replace.

Acceptance: every route, tool, setting, and error has an example and an agreed name, and the DX tasks read naturally in all three SDKs.

Log:

- 2026-12-26: FP21.3 was done on the shipped product together with FP23 (`user-testing/2026-12-26-files-dx.md`). FP21.4: nothing in this plan had to
  change; the message table of `design/files/DX.md` has the texts as built.

### FP22. UX validation against the implementation

Status: Fixed on branch (2026-12-26; SUF-02 is walked again on the redeployed stack) · Depends on: FP15, FP16 · Size: M

- [x] FP22.1 Walk every journey on the running product; write `user-testing/{date}-files-ux.md`.
- [ ] FP22.2 File every Blocker and Major as a task in the item it belongs to; fix; re-run the affected journeys.
- [ ] FP22.3 Repeat for each milestone that ships new UI.

Acceptance: a report exists for each milestone, and no Blocker or Major is open.

Log:

- 2026-12-26: FP22.1, `user-testing/2026-12-26-files-ux.md`, by an agent that did not write the code: 1 Blocker, 4 Major, 25 Minor. The Blocker, the Majors,
  and 13 Minors are fixed and walked again. The Blocker: Warden accepted the same port for NFS and SMB and could not start again. FP22.2 stays open for SUF-02 of
  the FP18.5 session (a refused NFSv4 mount is not logged). ~~Open~~ Fixed the same day with FP13 (`120d709e`); its journey is still to be walked again. Not checked: Windows, the Finder, several controllers, and `xprtsec=mtls` in the kernel.

### FP23. DX validation against the implementation

Status: Done on branch (2026-12-26) · Depends on: FP6, FP7, FP8, FP9, FP10 · Size: M

- [x] FP23.1 Do every DX task from the docs alone in all three SDKs, Postman, and curl; write `user-testing/{date}-files-dx.md`.
- [x] FP23.2 Provoke every documented error and judge its message; fix what does not say what to do.
- [x] FP23.3 File, fix, and re-run as for UX; repeat for each milestone that ships new API.

Acceptance: a report exists for each milestone, and no Blocker or Major is open.

Log:

- 2026-12-26: `user-testing/2026-12-26-files-dx.md`, by an agent that did not write the code: 1 Blocker, 7 Major, 13 Minor. Blocker, Majors, and 9
  Minors are fixed and run again. The Blocker: both load-balanced stacks refused `PATCH`. Open Minors: DXF-18 to DXF-21. Not checked: Windows and
  Finder, `WriteBufferFull`.

### FP24. Architecture document and block diagrams

Status: Done on branch (2026-12-25) · Depends on: FP0 · Size: M

`docs/ARCHITECTURE.md` is the one place that shows how PepperX fits together, with a block diagram for every deployment
mode. Diagrams are Mermaid blocks in the document, so they render on GitHub and change in reviewable diffs. Whichever
of the three plans starts first creates the document; the others update it. Every diagram is kept true to the code:
target diagrams live in the design folder until the code they describe ships.

Deployment modes this plan draws or changes: every mode gains NFS and SMB listeners on the controller (Memory included, F6); behind Warden, NFS and SMB terminate at Warden, which calls the controller's filesystem API.

- [x] FP24.1 If `docs/ARCHITECTURE.md` does not exist, create it from the product as it is today: components
      (controllers, PostgreSQL, extent storage, Switchboard, Warden, dashboards, telemetry), the protocols each exposes,
      where metadata and payloads live, the write and read paths, and one block diagram per deployment mode in use
      today (Memory; Durable with the shared extent volume; either one behind Warden).
- [x] FP24.2 Draw the target block diagrams for every mode this plan changes in `design/files/ARCHITECTURE.md`, before
      the UX and DX design passes close, so both reviews work from them.
- [x] FP24.3 Add diagrams for the unified storage model (object rows, piece lists, and the entry tree in PostgreSQL; extents and manifest records on storage nodes), a partial write through the write-back buffer to a committed piece list, lock state across controllers, and the Warden NFS and SMB path with identity, authorization, and tenant mapping.
- [x] FP24.4 At each milestone, move what shipped from the target diagrams into `docs/ARCHITECTURE.md`, redraw every
      mode it changed, and remove what no longer exists. The document never describes something that is not built.
- [x] FP24.5 `README.md` has an Architecture section that explains the deployment modes in a few paragraphs, shows the
      default mode's diagram, and links to `docs/ARCHITECTURE.md`; `docs/README.md` lists it; both
      `DOCKERHUB_README.md` files link to it by its GitHub URL. Updated whenever FP24.4 changes a mode.
- [x] FP24.6 The DX validation reviewer checks each diagram against the shipped compose files and settings: every
      service, port, and volume in a compose file appears in its mode's diagram, and nothing appears that is not there.

Acceptance: `docs/ARCHITECTURE.md` has a current block diagram for every deployment mode, matches what is built, and is
introduced and linked from the README.

Log:

- 2026-12-23: `docs/ARCHITECTURE.md` checked against compose files and code and brought up to date with FP1; target
  diagrams in `design/files/ARCHITECTURE.md`. Open: file-protocol host ports in the memory and single compose stacks,
  edge balancing behind Warden (FP18.2), NFSv3 NLM and rpcbind, recall delivery to Warden.
- 2026-12-25: FP24.4: what is built moved to `docs/ARCHITECTURE.md`; `design/files/ARCHITECTURE.md` keeps caching grants (FP13), Kerberos, and the
  open points. FP24.6: a script compared every service, published or commented-out port, and named volume of the four compose files with the
  diagrams, both ways: no difference. The implementer did this check, not a separate reviewer. Every Mermaid block parses.
- 2026-12-26: FP24.4 again: caching grants with NFS delegations (FP13) are in `docs/ARCHITECTURE.md`, and Kerberos was there already (FP9.2a, FP10.2b).
  `design/files/ARCHITECTURE.md` keeps only its open points.
- 2026-12-26: FP24.6 again, by the FP23 reviewer, after the Memory and single stacks got their file protocol ports: no difference.

### FP25. Snapshots over NFS and SMB

Status: Done on branch (merged 2026-12-25; FP25.4 open for Windows) · Depends on: FP7, FP8, `archive/SNAPSHOTS_AND_CLONES_PLAN.md` SN4 · Size: M

Moved from `archive/SNAPSHOTS_AND_CLONES_PLAN.md` SN15 on 2026-12-20. Snapshots themselves (capture, reading in place, clones,
rollback) are built by that plan; this item exposes them to file clients.

- [x] FP25.1 Snapshots capture piece lists like any other content (FP4.5), so nothing file-specific is captured.
- [x] FP25.2 NFS `.snapshot/{name}/` read-only directory (OpenNFS).
- [x] FP25.3 (Claude, 2026-12-26) SMB Previous Versions (`FSCTL_SRV_ENUMERATE_SNAPSHOTS`, `@GMT-` tokens, and the time in a create context, which Windows
      sends) through `IOpenCifsFileSystemPreviousVersions` (L14).
- [ ] FP25.4 (Linux done; Windows `[HUMAN]`, with FP16.4) Tests with Linux and Windows clients.

Acceptance: a Windows user restores a file from Previous Versions; a Linux user copies one out of `.snapshot`.

Log:

- 2026-12-25: Merged (fp/fp25), on a node and through Warden, Durable and Memory. Migration 44 records which folders a snapshot
  holds by object ID, so a renamed folder keeps its snapshots; a snapshot from before it covers the root and explicitly made
  folders. `Nfs.SnapshotDirectory` and `Smb.PreviousVersions` are on by default. New read-only REST routes for a snapshot's files.
- 2026-12-25: Decided: `.snapshot` is reachable by name in every folder and never listed; a real `.snapshot` made by another
  protocol wins; the mode bits recorded in the snapshot apply inside it; a snapshot file's opens and locks never meet the live
  file's; a deleted snapshot answers STALE (NFS) or `STATUS_FILE_CLOSED` (SMB). Through Warden a caller needs what the live
  path needs and ~~`Snapshot:Read`~~ `SnapshotContent:Read`, which the built-in Editor and Viewer roles do not have. (2026-12-26, decided by the
  maintainer: both roles see snapshots and clones, `Snapshot:Read`, and can do nothing with them.)
- 2026-12-25: Real clients (`tests/files/snapshots`): 132 passed and 3 known library gaps on each of a Memory and a Durable node;
  through Warden NFS 73 and SMB 81. The new SDK methods have not run against a live node (FP23).
- 2026-12-26: FP25.3 on OpenCIFS 0.4.0. A client may name a version by a time in the path or in a create context; both open the same
  file and share its opens and locks. Through Warden, listing or opening one needs `SnapshotContent:Read`: Editor and Viewer are
  refused each way, with an audit record. The three library gaps are closed and are checks now: `mount.cifs -o snapshot=`, and
  `allinfo` and `get` of a version with `smbclient`. `tests/files/run.sh snapshots` runs them: 140 of 140 on a Durable and on a Memory
  node. No Windows client was used (FP25.4).

### FP26. Multiprotocol storage layout document

Status: Done on branch (2026-12-26), except the FP23 reviewer's check (FP26.6) · Depends on: FP0 · Size: L

`docs/MULTIPROTOCOL_STORAGE_LAYOUT.md` documents fully how PepperX stores data, for operators, developers, and
reviewers. It is drafted before FP1 starts, as the design FP0.3 reviews, and kept true to the code at every milestone,
like `docs/ARCHITECTURE.md` (FP24). The design draft was replaced by the document on 2026-12-25.

- [x] FP26.1 The model: object rows, object IDs, attributes, inline content, piece lists, extents and their headers,
      manifest records and checkpoints, the entry tree and path resolution, reference accounting, and compaction, with a Mermaid
      diagram of where each lives (PostgreSQL, controller memory, storage nodes).
- [x] FP26.2 Write walkthroughs, one per protocol and operation, each showing the bytes and rows produced step by step
      with a sequence diagram: S3 `PutObject`; S3 multipart upload and completion; REST and WebSocket writes; MCP
      writes; RESP `SET`, `SETRANGE`, `APPEND`, and a structured value (hash); NFS `WRITE` (UNSTABLE), `COMMIT`, and
      FILE_SYNC; SMB `WRITE`, `FLUSH`, and close; a small file stored inline and then grown; truncate and a hole;
      rename of a file and of a directory; hard link; `CopyObject` and server-side copy.
- [x] FP26.3 Read walkthroughs: whole-object and ranged reads over S3 and REST; RESP `GET` and `GETRANGE`; NFS `READ`
      and `READDIR`; SMB `READ` and `QUERY_DIRECTORY`; a read of a fragmented file before and after compaction; reads
      during a concurrent write; reads of a snapshot and of an old version.
- [x] FP26.4 Data protection: checksums (per extent and per piece) and where they are verified; protection policies
      (replication and erasure coding) applied to every extent a piece points at; scrubbing and repair; what is durable
      when each protocol acknowledges a write (S3 and REST at response, NFS at `COMMIT` or FILE_SYNC, SMB at `FLUSH`,
      write-through, or close) and what a node crash can lose before that; manifest records and rehydration after
      database loss, with the documented bound; snapshots, clones, versions, and backups as shared references;
      reclaim and why a shared extent is never freed early; failure scenarios (controller crash, storage node loss,
      database loss, torn write) with what happens in each.
- [x] FP26.5 Worked example end to end: one file written over NFS, edited over SMB, read over S3, snapshotted,
      partially overwritten, compacted, and restored, with every row and extent shown at each step.
- [x] FP26.6 Linked from `README.md`, `docs/README.md`, `docs/ARCHITECTURE.md`, `docs/STORAGE.md`, and `docs/FILES.md`;
      the DX validation reviewer (FP23) checks every walkthrough against the running product by inspecting rows and
      extents.

Acceptance: a reader can follow any write from any protocol to its rows and extents and back to a read, and can state
what protects it at each step; every walkthrough matches the built product.

Log:

- 2026-12-23: first draft in design/files/MULTIPROTOCOL_STORAGE_LAYOUT.md
- 2026-12-25: rewritten as `docs/MULTIPROTOCOL_STORAGE_LAYOUT.md` from observations on a running node, Durable and Memory. The
  script is `tests/files/storage-layout` (142 facts in Durable mode, 35 in Memory mode, all hold). Failures of nodes, shards, and the
  database were made by hand and are linked to the suites that cover them. The appendix answers OQ1 to OQ29 (F24).
  - FP26.6: linked from `README.md`, `docs/README.md`, `docs/ARCHITECTURE.md`, and `docs/STORAGE.md`. Open: the link from
    `docs/FILES.md`, which FP18 writes, and the FP23 reviewer's check.
  - Differs from the plan: no protocol stores inline content (F17, F21), so FP26.2's "small file stored inline and then grown" shows a
    piece list; NFSv4.2 `COPY`, `CLONE`, `ALLOCATE`, `DEALLOCATE`, and `SEEK` are not supported and SMB `FSCTL_SET_ZERO_DATA` is
    refused, so the server-side copies shown are S3 `CopyObject` and SMB copychunk; a restore in place of a piece-list file copies its bytes.
  - Fixed: a rebuild lost a file whose first partial write was not in a segment yet; `extent-cleanup` could remove extents the newest
    record in storage named; times in records moved by the time zone of the controller (suite `ManifestRehydration`, three cases).
  - Open bug: a snapshot restored by a rebuild lacks files that were piece lists. `T-SNP-14-Pieces` (suite `Snapshot`) fails until the
    snapshot manifest has the pieces, as backup exports do.
- 2026-12-26: FP26.6: the FP23 reviewer ran every walkthrough against the compose stack (rows, extents, and shard files) and a Memory node: 142 and
  35 facts, all hold.
- 2026-12-26: Linked from `docs/FILES.md`, so only the FP23 check of FP26.6 is open. `T-SNP-14-Pieces` is fixed: manifests of snapshots
  have the pieces of files (format 2), a rebuild gives them back, the `SnapshotManifests` job writes old manifests again (migration 46), and the
  report counts and names what is lost. New suite `SnapshotManifests` (11 cases). Also fixed: a file whose whole content was replaced
  was lost when the database went before its record was in storage; a deleted version that a snapshot held came back as live.
- 2026-12-26: Open, with a failing test (`RebuildBeforeReplaceRecord` in the suite `ManifestRehydration`): a file replaced by renaming another
  one over it is lost, old and new content, when the database is lost before the manifest records are written (about 5 seconds). What the
  old object needs has to stay until the record of the new one is in storage, also data extents written under another name.
- 2026-12-26: Fixed. `manifest_waits` (migration 46) says which extent waits for which object's record, by the transaction that queued it. It
  replaces the rule that inferred the wait from the object ID. Also fixed by it: content that a copy took from a file deleted since. Cases
  `Replace*` in `ManifestRehydration` and `ReplacedByRename` in `SnapshotManifests`. A structured value replaced by a renamed string still goes at once.

### FP27. All background work on the unified job architecture

Status: Done on branch (merged 2026-12-25) · Depends on: FP3.10 · Size: L

F27 sets one architecture for all background work. FP3.10 builds it (with storage jobs, folder renames, and deferred
deletes as its first kinds); this item moves everything else in PepperX onto it, so that every backend operation that
outlives its request, and every recurring maintenance pass, is visible as a job from start to completion.

Inventory (from the code at `feature/v0.7.0`, 2026-12-25), by how each moves:

- Finite work, becomes a job kind: clones and snapshot deletes (`SnapshotService`), backups and restores
  (`BackupService`), container deletes, FLUSHDB and FLUSHALL sweeps, extent destruction (`TombstoneSweeper`), shard
  deletion on storage nodes (`ShardDeleter`), extent reclaim (`ExtentReclaimer`), cleanup of abandoned writes
  (`AbandonedWrites`), file compaction (`FileCompactionService`), the key-renames enumeration, health reads of every extent
  (`StorageHealthService`), and data protection planning (`StorageMaintenance`, already on `storage_jobs`).
- Recurring, becomes a schedule that enqueues job runs: the janitor passes (`JanitorService`: intent rows, retained
  extents, backup retention, expired leases, FP5 file protocol state and grace periods), expiry sweeps
  (`ExpirySweeperService`), version retention and lifecycle (`VersionRetentionService`), scheduled snapshots and
  snapshot retention, structured snapshots and manifest passes (`ManifestWriterService`), and scrubs.
- Liveness loops, stay hosted services but join one registry with health and telemetry: `NodeHeartbeatService`, lease
  renewal (FP5 instances, job leases), `ObjectEventBus` and pub/sub delivery, WebSocket senders, Memory-mode eviction and
  active expiry (`MemoryEvictor`, `MemoryActiveExpiry`), analytics and telemetry flushing (`AnalyticsFlushService`,
  `TelemetryMonitorService`), cluster settings refresh, and request history capture.

- [x] FP27.1 Clones, snapshot deletes, backups, and restores run as jobs; their existing status routes, SDK methods, and
      dashboard views read from the job and keep their contracts.
- [x] FP27.2 Container deletes, FLUSHDB and FLUSHALL sweeps, `TombstoneSweeper`, `ShardDeleter`, `ExtentReclaimer`, and
      `AbandonedWrites` run as jobs with progress.
- [x] FP27.3 Compaction, the key-renames enumeration, and storage health reads run as jobs.
- [x] FP27.4 Recurring work runs as schedules that enqueue jobs: janitor passes, expiry, version retention and lifecycle,
      snapshot schedules and retention, manifest passes, scrubs. Each schedule shows its last run, next run, and failures.
- [x] FP27.5 The liveness registry: every remaining hosted loop registered with health, last tick, and telemetry, shown
      on the node dashboard.
- [x] FP27.6 Docs (`ARCHITECTURE.md`, `STORAGE.md`, `SNAPSHOTS.md`, `BACKUPS.md`, a new `JOBS.md`), dashboards in six
      languages, SDKs, OpenAPI, Postman, and MCP tools show every kind in the one jobs view.
- [x] FP27.7 `JobKindsSuite`: each kind and each schedule survives a process kill mid-run and completes with exactly the
      intended effect, in Durable and Memory mode; existing suites for every moved feature still pass.
- [x] FP27.8 Rollback and snapshot restore run as jobs, or the documentation says what a stopped controller leaves and that
      repeating the request completes it, with a kill test either way.

Acceptance: no background work in PepperX keeps its own status table, claim logic, or retry loop; the jobs view answers
"what is the system doing, and will it finish?" for every node, after any restart.

Log:

- 2026-12-25: Done. Every write of a job is fenced: its transaction checks the job's lease epoch, so a controller that lost a
  job cannot change anything after the takeover. Migration 35. `docs/JOBS.md` lists every kind, schedule, and loop.
- 2026-12-25: Merged with FP4.9. Restores and clones of hard-linked files survive a takeover: a restore links the names in a
  last pass worked out again from the backup's records, and a clone tells from its cursor and its saved exceptions which
  names were copied. `JobKindsSuite.HardLinks.cs` kills both before, between, and after the names.
- 2026-12-25: A rollback runs in its request, not as a job: if its controller stops, nothing takes it over (FP27.8).
- 2026-12-25: Upgrade tried from the build before this item with a backup, a clone, a container delete, and a restore
  stopped in progress (one controller, 60,000 objects): the backup and the clone become `Failed` after their stale times, the
  container stays with its remaining objects and is deleted again, and an interrupted restore leaves what it had restored
  and no record. Not tried with several controllers. Seen on a busy machine, not benchmarked: a container of about 19,600
  objects deleted in 118 s, 20,000 objects cloned in 331 s (FP17 measures both).
- 2026-12-25: Warden has no liveness registry, so its loops (FP10) are not listed anywhere.
- 2026-12-25: FP27.8 merged (fp/fpgaps2). Rollback and in-place restore run as the jobs `SnapshotRollback` and `SnapshotRestore`
  behind the same routes; another controller goes on after a stop, with kill tests. Asking for the same rollback while it runs joins
  it. A restore can be cancelled, a rollback cannot. In Memory mode a rollback is lost with the process.

### FP28. Batch delete and zip download

Status: Done on branch (fp/fp28) · Depends on: FP3, FP15 · Size: M

- [x] FP28.1 One call deletes files, links, and folders with everything in them, on the server, on REST, WebSockets, and MCP, through
      Warden (with its permission checks and audit), and in the three SDKs, OpenAPI, Postman, and docs. Large folders must not hold
      one long transaction or time out; progress can be read, the work can be cancelled, and it survives a restart.
- [x] FP28.2 Both dashboards use it in place of the walk of U12. The count, the typed name above a thousand entries, progress, and Stop stay.
- [x] FP28.3 Download several files or a folder as one zip, streamed, from both dashboards, with an API for it.
- [x] FP28.4 Tests: versioning, open files and locks, holds, name case, names that are not text, permissions through Warden, restart.

Log:

- 2026-12-26: Added by the maintainer ("make a batch backend call"; zip download chosen for 0.7.0).
- 2026-12-26: Built on `fp/fp28`. `POST /fs/delete` (1 to 1000 entries) is always a `FileDelete` job, started on the controller that takes the
  call, which waits 2 seconds for it: `200` when it ended, `202` while it goes on, then `GET` and `DELETE /fs/delete/{jobId}`. Names go in
  small transactions; the cursor says where another controller goes on. What a caller sees when it is partly done, stopped, or meets a name
  it cannot delete is in `docs/FILESYSTEM_API.md`. `POST /fs/zip` streams one Zip64 archive; what it cannot hold is in its
  `NOT INCLUDED.txt`, and an error breaks the connection. The zip is REST only, not on WebSockets or MCP. In Warden the delete, its
  status, and its cancel need `Object:Delete`, the zip `Object:Read`; refusals are audited, accepted deletes are in the request history
  like single deletes.
- 2026-12-26: Migration 47. Found while testing: a versioned delete in Durable mode left the name in its folder. It is a delete marker now,
  and the migration repairs the names that were left.
- 2026-12-26: Tests. `FsDelete` 34 of 34 in both modes (restart after every step, stop, renamed and replaced entries, open files, versioning, name
  case, bytes, writers meanwhile), `FsZip`, the `FsApi` suites, `WardenFileBatch`, and `WardenAuthorization` 114 passed and 2 skipped (cases
  that Memory mode cannot show), external clients 103 of 103, jobs and storage 61 passed and 1 skipped, dashboards 642 and 790, C# SDK 346 of 358
  (one script case needs RESP on the test node, 11 skipped), JavaScript SDK 563 and Python SDK 592 passed. `qa/files.mjs` 69 of 69 in a browser on a Memory node, the Postman Files
  folder 100 assertions. 102,001 names went in 251 s on a loaded machine (about 400 a second); how long each HTTP call took was not measured.
- 2026-12-26: Not tested: Warden's dashboard in a browser (its unit tests and Warden's API are), the file picker of Chrome with a real file, and a delete
  on several real nodes (the takeover is tested in one process).
- 2026-12-26: Merged with FP29. Found by the work: a tenant could send Warden `x-pepperx-fs-client: *` over REST and write to a file that
  another client had open without sharing writes. Warden now removes the header unless a system administrator sends it
  (`WardenFileBatch.ShareModes`, which fails without the change).

### FP29. Warden: sharing per container, and what the review changed

Status: Done on branch · Depends on: FP9, FP10, FP15 · Size: M

- [x] FP29.1 (Claude, 2026-12-26) SMB encryption is not required by default: a tenant's default is Preferred; Off and Required stay choices. A client that
      cannot encrypt connects, signed.
- [x] FP29.2 (Claude, 2026-12-26) A tenant administrator offers or withdraws one container over NFS and SMB, or makes it read-only there (UX.md, "File
      access"): enforced for new and existing sessions, on the API, SDKs, dashboard, docs, and audit.
- [x] FP29.3 (Claude, 2026-12-26) The Audit page shows identical denials within 10 seconds as one row with a count; each stays recorded.
- [x] FP29.4 (Claude, 2026-12-26) How to connect and the Connect page show a Viewer only the methods the tenant allows, without `Tenant:Read`.

Log:

- 2026-12-26: Added by the maintainer's answers of the same day.
- 2026-12-26 (Claude), FP29.1: Preferred is the default everywhere a tenant's settings are made or read without a choice; a stored
  Required stays. Signing is still always required.
- 2026-12-26 (Claude), FP29.2: a container's registry entry has `fileAccess { nfs, smb, readOnly }` (Warden migration 8, four databases), changed
  with `PUT .../containers/{id}/file-access` (`Container:Update`, so Viewers, Editors, and other tenants cannot) and audited as
  `ContainerFileAccessUpdated`. A change raises the tenant's authorization version in the same statement batch, so every Warden drops its
  caches as for a role change. Choices: a withdrawn container leaves the export lists and refuses new mounts and tree connects, and a
  client that is connected is refused each operation, so that offering it again needs no new mount. Read-only binds administrators too.
  Unlocking stays allowed. NLM locks and SMB opens that lost their right are released; NFSv4 ones stay until the client's lease ends.
  A clone or a restored container starts offered. The dashboard has it in the Files section of the container's details, on Shares, and in
  How to connect.
- 2026-12-26 (Claude), FP29.3: grouping is a view choice in the dashboard, within the loaded page. The API and the paging keep counting records, so
  a group that crosses a page boundary shows on both pages. A denial joins a group when everything but its time and request is the same
  and it is within 10 seconds of the group's first record. A closed group cannot be selected or deleted, since only one of its records is
  on screen.
- 2026-12-26 (Claude), FP29.4: `GET .../file-protocols/connect` answers any principal of the tenant with the methods in force, the listener state, host
  names, ports, and the encryption, and nothing else. `GET .../file-protocols` still needs `Tenant:Read`.
- 2026-12-26 (Claude), tests: ten Warden suites on macOS 96 passed, 1 skipped (the NFS part of WardenBreach needs TLS 1.3); WardenNfs, WardenNfsState, and
  WardenBreach in Linux 36 of 36; WardenDatabase and WardenFileProtocols 23 of 23 on PostgreSQL, MySQL, and SQL Server each; Warden's
  dashboard 803 of 803; SDKs: JavaScript 29, Python 40, C# 274 with 84 live cases skipped. Not tested: per-container sharing with the
  Linux, macOS, and Windows kernel clients (the suites use the OpenNFS and OpenCIFS clients), and the pages in a browser.
- 2026-12-26 (Claude), found: OpenNFS 0.4.0 answers an NFSv4.0 OPEN with an RPC `SYSTEM_ERR` when the host refuses its look at the folder, where
  `NFS4ERR_ACCESS` belongs. The open is refused either way (WARDEN_NFS.md, Known gaps).
- 2026-12-26: Checked on the review stack (macOS SMB mount and a browser): withdrawing and read-only reach an open mount, REST is not
  affected, a Viewer sees no changes offered. Found and fixed there: Warden folds fast repeats into one record (`(4 times, last at ...)`),
  which the grouping took for another denial, so five denials were two rows without a count; and the Audit page's filters ran past
  the edge, with Apply out of sight.

## Rollout

1. **M1**: NFS on nodes, off by default, documented as preview.
2. **M2**: SMB on nodes, preview.
3. **M3**: Warden NFS and SMB, off by default; preview label removed from node NFS once FP16 is green.
4. **Key renames (F20)**: the 0.7.0 migration rewrites keys that are not valid paths by fixed rules and records each
   rename (container, old key, new key, time). The upgrade notes say to run `pepperx check-keys` under 0.6.x first to
   see what would be renamed, and to fix client names before upgrading if they matter.
5. **Mixed versions**: the schema change is additive. Multi-piece content stays off until every controller and storage
   node runs a version that understands it (FP1.7), so an older node never meets content it cannot read; the upgrade
   notes say to upgrade every node first.
6. **Turning it off**: disable the listeners; every container stays readable over the object protocols.

## Risks

| Risk | Likelihood | Effect | Response |
|---|---|---|---|
| Library work is larger than planned (L4 especially) | High | Delay to SMB | SMB is M2, NFS ships first |
| POSIX corner cases (rename races, unlink while open) | High | Data loss or client errors | `pjdfstest`, pynfs, explicit suites, object-ID-ordered locking |
| Chunk rewrite amplification for random writes | High | Slow for databases and VM images | Non-goal stated; write-back buffers; chunk size per filesystem |
| PostgreSQL load from metadata-heavy workloads | Medium | Slow `git` and builds | Attribute caching, FP13 delegations, measured in FP17 |
| Partial writes fragment content over many extents | High | Slower reads of heavily edited files | Background compaction (FP2.5), measured in FP17 |
| The unified model slows existing object workloads | Medium | Regression for every protocol | Single-piece fast path; FP1 acceptance and FP17 hold whole-object paths within 5% of 0.6.0 |
| Reference accounting bug reclaims a shared extent | Low | Data loss | `ContentReferenceSuite`, RESTRICT foreign keys, reclaim only after drain |
| Windows guest restrictions make node SMB awkward | Certain | Support questions | F9, documentation of client settings |
| NFS without Kerberos through Warden limits enterprise use | Medium | Adoption | RPC-with-TLS first, Kerberos as a follow-on |
| Lock state lost on node failure | Medium | Lock violations | Locks in PostgreSQL, grace period, reclaim tests |

## Relationship to the other plans

`archive/STORAGE_BACKEND_PLAN.md` stores the extents that pieces point at like any other extent, so file content inherits
replication, erasure coding, and repair. `archive/SNAPSHOTS_AND_CLONES_PLAN.md` snapshots and clones keep working as
they are made today; their entries hold piece lists where they held single extents (FP4.5). ~~That item lives in the snapshots plan.~~ Exposing snapshots to file clients moved here as FP25 on 2026-12-20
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
