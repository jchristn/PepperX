# PepperX S3 Improvements Plan

Status: **Done** (drafted 2026-12-11, finished 2026-12-13, shipped in 0.3.0). Archived; see the status board.

PepperX's S3 surface (`docs/S3_API.md`) covers the core of S3 well: buckets, objects, server-side copy, the full
multipart lifecycle, tagging, listing with delimiters and paging, SigV4, and a clear `501 NotImplemented` for every
subresource it does not implement. The gaps that hurt S3 consumers most are not the big optional features (versioning,
lifecycle, policies). They are places where an operation PepperX *does* implement behaves differently from Amazon S3 in
a way that every S3 client, SDK, sync tool, and backup tool depends on:

- `GetObject` buffers the whole object in memory, so an object over about 2 GiB cannot be read in one request.
- Conditional headers (`If-Match`, `If-None-Match`, `If-Modified-Since`, `If-Unmodified-Since`) are ignored on
  `GetObject`, `HeadObject`, and `PutObject`: no `304`, and conditional writes silently overwrite.
- `DeleteObject` of a missing key returns `404 NoSuchKey` instead of `204`.
- `x-amz-meta-*` user metadata and the standard object headers (`Content-Disposition`, `Content-Encoding`,
  `Cache-Control`, `Content-Language`, `Expires`) are dropped; `response-*` overrides are ignored.
- `Content-MD5` and the flexible checksums (`x-amz-checksum-*`) the current AWS SDKs send by default are never verified,
  stored, or returned.
- `ListBuckets` stops at 1000 buckets with no paging; `GetObject?partNumber=N` is not honored.
- Encryption, ACL, storage-class, and object-lock headers are accepted and ignored, so a client can believe its data is
  encrypted or locked when it is not.
- Tools that probe ACLs or versioning (`GetBucketAcl`, `GetBucketVersioning`, `ListObjectVersions`) fail on `501`.
- Only path-style addressing works, a node cannot verify presigned URLs, chunk signatures are not verified, and browser
  form uploads (presigned POST) are not supported.

This plan fixes those, across every surface the product has: the node, Warden, the S3Server library, both dashboards,
the three SDKs, analytics and Grafana, the client test matrix, benchmarks, documentation, the README, the Docker Hub
pages, the CHANGELOG, and both Postman collections.

**What this plan is not.** It does not add versioning, lifecycle rules, bucket policies, real ACLs, replication,
encryption at rest, object lock, S3 Select, or website hosting. Those are listed under [Deferred](#deferred-and-out-of-scope)
with the reason for each. The principle from `docs/S3_API.md` stands: a feature PepperX cannot honor is refused, never
faked. Where this plan answers an S3 "configuration probe" (ACLs, versioning), it answers with the true state of a
PepperX bucket, expressed the way Amazon S3 expresses that same state (D1).

Governing documents:

- this plan;
- `WARDEN_PLAN.md`, whose [Conventions for every item](../WARDEN_PLAN.md#conventions-for-every-item) apply here unchanged;
- `docs/S3_API.md`, which every item updates;
- the Amazon S3 API Reference, which is the behavioral specification for every item. Where the reference is ambiguous,
  the item records the behavior observed against real Amazon S3 (task `S01.4`).

## How to use this plan

Work happens on the branch named in [Q1](#open-questions), one local commit per finished item (no push unless the
maintainer asks). Independent items may run in parallel in separate worktrees and are merged back. Each item has an ID
(`S00` to `S30` for PepperX and Warden work, `L1` to `L4` for changes to the S3Server library in `~/Code/S3Server`), a
status, its dependencies, a task list, and acceptance criteria. To record progress:

1. Change the item's status in the [status board](#status-board) and in the item's heading line.
2. Tick tasks as they land: `- [x] S12.3 ... (initials, 2027-01-12)`.
3. Add notes under the item's **Log** line: decisions made during the work, deviations, follow-ups. Strike out
   (`~~text~~`) planned text that turned out wrong and say why; do not delete it.
4. An item is **Done** only when every task is ticked, every acceptance criterion holds, and its tests, documentation,
   Postman requests, and CHANGELOG entry are merged.
5. Tasks marked **[HUMAN]** need a maintainer decision. Do not proceed past them on a guess.

Status values: `Not started`, `In progress`, `Blocked (reason)`, `Done`, `Deferred`, `Dropped (reason)`.

Version numbers are not changed as part of any item ([S30](#s30-release-and-upgrade-notes)).

### The product checklist

Every item that changes behavior a consumer can see works through this checklist, and its acceptance criteria include
it. An item that does not touch a surface says so in its Log ("Dashboard: no change").

| Surface | What to update |
|---|---|
| Node | `src/PepperX.Server/Api/S3/`, shared code in `src/PepperX.Core/S3/`, settings in `S3Settings.cs` with validation and environment overrides |
| Warden | `src/PepperX.Warden.Core/S3/`, `src/PepperX.Warden.Server/DataPlane/S3/`: classification, scope map, signed-header rules, rewriting, CORS, audit, settings |
| REST, WebSockets, MCP | Any new per-object field is readable and writable there too (one namespace, D5), with OpenAPI updated |
| Storage | Postgres migration, Memory driver, `ExtentHeader`, backups, rehydrate, copy paths |
| Node dashboard | `dashboard/src`: Objects, Uploads, Settings, Connect, analytics filters, i18n in all six languages |
| Warden dashboard | `dashboard/warden/src`: settings, tenant S3 base domain, Connect snippets, audit filters, i18n |
| SDKs | `sdk/csharp`, `sdk/js`, `sdk/python`: models, options, errors, fixtures, examples, READMEs, tests |
| Analytics and telemetry | Operation names, status handling, counters, `docker/grafana/dashboards/pepperx/pepperx-s3.json` |
| Tests | `src/Test.Shared/Suites/S3*.cs`, `ExternalClientSuite.S3.cs`, `Warden/WardenS3*.cs`, `tests/*ClientTest.*` (both `.sh` and `.bat`) |
| Docs | `docs/S3_API.md` and every other document the item touches, `README.md`, both `DOCKERHUB_README.md` files, `sdk/README.md` |
| CHANGELOG | One entry under `## [Unreleased]`, in `Added`, `Changed`, or `Fixed` as appropriate |
| Postman | `postman/PepperX.postman_collection.json` S3 folder, and the Warden collection's S3 folder (S29), with test scripts |

## Status board

| ID | Item | Depends on | Status |
|---|---|---|---|
| L1 | S3Server: release `GetObject` response streams after sending | | Done (S3Server 8.1.3) |
| L2 | S3Server: `ListBuckets` paging and prefix | | Done (S3Server 8.2.0) |
| L3 | S3Server: browser-based POST uploads | | Done (S3Server 8.2.0) |
| L4 | S3Server: verification sweep for callbacks this plan uses | | Done (S3Server 8.2.0, 8.2.1, and 8.3.3) |
| S00 | Shared S3 core in PepperX.Core | | Done |
| S01 | Conformance baseline and client matrix | | Done |
| S02 | Streaming `GetObject` | L1 | Done |
| S03 | Idempotent `DeleteObject` | S01 | Done |
| S04 | `ListBuckets` paging and prefix | L2 | Done |
| S05 | Current SDK upload modes (trailers, unsigned streaming) | S00 | Done |
| S06 | Per-object storage model: user metadata, content headers, checksums, part layout | | Done |
| S07 | The new fields over REST, WebSockets, and MCP | S06 | Done |
| S08 | S3 user metadata, content headers, and `response-*` overrides | S06 | Done |
| S09 | `Content-MD5` verification | S00 | Done |
| S10 | Flexible checksums on single-request uploads | S00, S05, S06 | Done |
| S11 | Multipart checksums | S10, S14 | Done |
| S12 | Conditional reads | S01 | Done |
| S13 | Conditional writes | S12 | Done |
| S14 | Part-aware reads (`partNumber`) | S06 | Done |
| S15 | Header policy: refuse what PepperX cannot honor | S01 | Done |
| S16 | Compatibility answers: ACLs, ownership, versioning | S01 | Done |
| S17 | Virtual-hosted-style addressing | S00 | Done |
| S18 | Presigned URLs on a node | S00 | Done |
| S19 | Chunk and trailer signature verification | S00, S05 | Done (the S27 cost benchmark stays with S27) |
| S20 | Browser-based POST uploads (presigned POST) | L3, S08, S18 | Done |
| S21 | Warden data plane parity | each S item it covers | Done |
| S22 | Warden dashboard and management API | S21 | Done |
| S23 | Node dashboard | S07, S08, S10, S14, S17 | Done |
| S24 | SDKs | S07, S13, S22 | Done |
| S25 | Analytics, telemetry, and Grafana | S12, S13, S10, S16 | Done |
| S26 | Client conformance suite and CI | S01, all behavior items | Done (S26.4 dropped: the repository has no coverage gate) |
| S27 | Benchmarks | S02, S10, S13 | Done (round 2 after S31: every hypothesis met, `If-Match` at the limit) |
| S28 | Documentation, README, and Docker Hub pages | all behavior items | Done |
| S29 | Postman | all behavior items | Done |
| S30 | Release and upgrade notes | all | Done (0.3.0, republished 2026-12-13) |
| S31 | Performance follow-ups from S27 | S27 | Done |

## Gap traceability

Every gap from the 2026-12-11 evaluation maps to an item, or to [Deferred](#deferred-and-out-of-scope).

| Gap | Item |
|---|---|
| `GetObject` buffers the whole object; objects over about 2 GiB fail without `Range` | S02 (L1) |
| No conditional reads (`304`, `412`) | S12 |
| No conditional writes (`If-None-Match: *`, `If-Match`) | S13 |
| `DeleteObject` of a missing key is `404` | S03 |
| `x-amz-meta-*` user metadata dropped | S06, S08, S07 |
| Standard object headers dropped; `response-*` overrides ignored | S06, S08 |
| `Content-MD5` not verified | S09 |
| Flexible checksums not verified, stored, or returned | S10, S11 |
| `STREAMING-UNSIGNED-PAYLOAD-TRAILER` may be misread with `AllowAnonymous=false` | S05 |
| ~~`ListBuckets` capped at 1000, no paging~~ (closed: every bucket, `max-buckets`, `continuation-token`, `prefix`, `bucket-region`) | S04 (L2) |
| ~~`GetObject?partNumber` not honored, no `x-amz-mp-parts-count`~~ (closed: part reads, `206`, `InvalidPartNumber`) | S14 |
| SSE, SSE-C, ACL, storage class, object lock headers silently ignored | S15, S16 |
| `GetBucketAcl`, `GetObjectAcl` fail on `501` | S16 |
| `GetBucketVersioning`, `ListObjectVersions` fail on `501`; no versioning | [`S3_VERSIONING_PLAN.md`](S3_VERSIONING_PLAN.md) |
| ~~Path-style only~~ (closed: virtual-hosted with `S3.BaseDomains` / Warden base domains) | S17 |
| Presigned URLs refused on a node with `AllowAnonymous=false` | S18 |
| Chunk signatures not verified (node and Warden) | S19 (closed: the node verifies with `S3.AllowAnonymous` false, Warden through the Switchboard 7.3.0 request body filter) |
| ~~No browser form uploads (presigned POST)~~ (closed: `PostObject` on a node and through Warden; node CORS with `S3.CorsOrigins`, S20.3) | S20 (L3) |
| SigV2 accepted by a node, refused by Warden | S18 (documented, not changed; D7) |
| `x-amz-expected-bucket-owner` ignored | S15 |
| ~~Postman S3 folder says signatures are "accepted rather than verified", which is false with `AllowAnonymous=false`~~ (closed: the wording was already gone, S01; the folder description now lists what is verified and what is implemented) | S29 |
| Lifecycle (beyond the version retention subset in [`S3_VERSIONING_PLAN.md`](S3_VERSIONING_PLAN.md)), policies, real ACLs, replication, SSE, object lock, Select, website, per-bucket CORS, SigV4a, native TLS | [Deferred](#deferred-and-out-of-scope) |

## Decisions

Proposed by this plan. Each needs the maintainer's confirmation before the items that rely on it start; record the
confirmation in this table's last column.

| ID | Decision | Why | Confirmed |
|---|---|---|---|
| D1 | A PepperX bucket presents itself as an Amazon S3 bucket that has **never had versioning** and uses **Object Ownership `BucketOwnerEnforced`** (ACLs disabled). Probes get the answers such a bucket gets: `GetBucketVersioning` returns an empty configuration, `ListObjectVersions` lists each current object as version `null`, ACL reads return the owner with `FULL_CONTROL`, and ACL writes other than the defaults fail with `400 AccessControlListNotSupported`. | These are true statements about PepperX, in a form every S3 tool already understands. Amazon S3 itself answers this way for new buckets since 2023, so tools handle it. It is not faking a feature (`docs/S3_API.md`: "an ACL that cannot be enforced is worse than an absent one"); it is reporting that the feature is off. || Maintainer, 2026-12-12 (ACL and ownership half; the versioning half is superseded by `S3_VERSIONING_PLAN.md`, which implements real versioning) |
| D2 | New per-object fields (user metadata, content headers, checksum, part layout) are **dedicated fields** in the model, the database, the extent header, and backups, not entries in the freeform metadata object. | The metadata object belongs to the user over REST; S3 user metadata has its own rules (2 KB limit, lowercase keys, `x-amz-meta-` names). Mixing them would make one silently overwrite the other. || Maintainer, 2026-12-12 |
| D3 | **Refuse, never ignore**, a request header that asks for a guarantee PepperX does not give (encryption, object lock, a non-default ACL, a non-standard storage class, website redirect). Harmless headers (`x-amz-request-payer`, `x-amz-sdk-*`, `x-amz-user-agent`) stay ignored. | A silent ignore of SSE-C or object lock tells the client its data is protected when it is not. || Maintainer, 2026-12-12 |
| D4 | SigV4 verification (header, presigned, chunk, trailer), the chunk decoder, checksum algorithms, and `S3Operations` live in **`PepperX.Core.S3`**, shared by the node and Warden. | The node and Warden must agree byte for byte; `S3Operations` already set the precedent. `src/PepperX.Warden.Core/S3/SigV4*.cs` moves, with no behavior change (S00). || Maintainer, 2026-12-12 |
| D5 | **One namespace.** Every per-object field S3 gains is readable and writable over REST, WebSockets, and MCP too (S07), and conditional writes work over REST too (S13). | An object written over S3 is the same object over REST. A field only S3 can see would break that. || Maintainer, 2026-12-12 |
| D6 | When an S3 upload carries no checksum, the node computes and stores **CRC64NVME**, as Amazon S3 has done since December 2024. `S3.DefaultChecksumAlgorithm` (`Crc64Nvme` or `None`) turns it off. | Current SDKs validate a returned checksum when present. A default full-object checksum also gives REST and backups a cheap integrity value for every S3 object. Cost is measured in S27. || Maintainer, 2026-12-12 |
| D7 | SigV2 keeps its current split (a node accepts it, Warden refuses it). This plan documents it and does not change it. | Removing SigV2 from the node would break old clients for no consumer benefit on an unauthenticated node. || Maintainer, 2026-12-12 |
| D8 | S3Server library changes (L1 to L4) are made, tested, and released from `~/Code/S3Server` first, then the PepperX package reference is bumped, the same gate pattern as Switchboard in `WARDEN_PLAN.md` W0. | PepperX does not patch around the library. | Maintainer, 2026-12-12: confirmed. The S3Server and Switchboard library fixes are implemented and published by Claude (in progress separately, in `~/Code/S3Server` and `~/Code/Switchboard`); PepperX bumps its references once each is released |
| D9 | Structured values (hash, list, and the other non-string types) do **not** take S3 user metadata, content headers, or checksums; a structured `PutObject` that carries them fails with `400 InvalidArgument` naming the header. Pending Q2. | Their bytes over S3 are a rendered envelope, not stored bytes, so a stored checksum or `Content-Encoding` would describe something that does not exist. Amended 2026-12-12: the `Cache-Control` and `Expires` request headers, which HTTP clients send on their own, are ignored (not refused, not stored) on a structured REST write (maintainer) and, for the same reason, a structured S3 write; see the S07 Log. Amended 2026-12-12 (S10): an S3 checksum sent with a structured write is verified against the envelope bytes and not stored, since every current SDK sends one; see the S10 Log. || Maintainer, 2026-12-12 (Q2: refuse). Maintainer, 2026-12-12: both exceptions confirmed: structured writes ignore the `Cache-Control` and `Expires` request headers on REST and S3, and S3 checksums on structured writes are verified but not stored |

## Open questions

- **Q1. Branch.** Resolved 2026-12-12: `feature/s3` from `main`, which now includes Warden.
  ~~**Q1 [HUMAN]. Branch.** Recommended: `feature/s3` branched from `feature/warden`, because S21 and S22 change Warden,
  which is not on `main` yet. Alternative: wait for Warden to merge and branch from `main`.~~
- **Q2 [HUMAN]. Structured values and the new fields.** D9 refuses them. The alternative is to store user metadata and
  content headers on structured values too (they would apply to the envelope) and skip only checksums.
  Resolved 2026-12-12: refuse (D9).
- **Q3 [HUMAN]. `x-amz-server-side-encryption: AES256`.** Recommended: refused by default with `501 NotImplemented`;
  a setting `S3.AttestEncryptionAtRest` (default `false`) lets an operator who encrypts the volume accept `AES256` and
  echo it back. SSE-C and `aws:kms` are always refused. Alternative: always refuse.
  Resolved 2026-12-12: refused by default, `S3.AttestEncryptionAtRest` opt-in, as recommended.
- **Q4 [HUMAN]. Presigned POST in this plan.** S20 is the largest item and the only one that needs a new request type in
  S3Server (L3) and a trusted-header contract between Warden and the node. Recommended: keep it in, last.
  Resolved 2026-12-12: in scope, last.
- **Q5 [HUMAN]. Chunk-signature verification in Warden.** Verifying while forwarding needs a request-body pass-through
  hook in Switchboard; `~/Code/Switchboard/docs/EMBEDDING.md` must be checked for one. If there is none, either add a
  Switchboard item or verify only at the node behind Warden (which then needs the credential secret, which it does not
  have). Recommended: a Switchboard item.
  Status 2026-12-12 (S19): still open. The Switchboard item is drafted as SB-12
  (`~/Code/Switchboard/STREAMING_BODY_HOOK_PLAN.md`), not released; the node half of S19 is done, so the node-side
  alternative would now need only the derived signing key passed by Warden (see the S19 Log).
  Resolved 2026-12-12: verify in Warden through the Switchboard 7.3.0 request body filter (SB-12, published), holding
  each chunk until it verifies. Built in S19.3.
- **Q6 [HUMAN]. Bucket owner identity under Warden.** A node reports owner `pepperx`. Recommended: Warden rewrites
  `Owner/ID` to the tenant GUID and `DisplayName` to the tenant name in every response that carries an owner, and
  checks `x-amz-expected-bucket-owner` against the tenant GUID.
  Resolved 2026-12-12: as recommended.
- **Q7 [HUMAN]. CRC32C and CRC64NVME implementation.** `System.IO.Hashing` has CRC32 (IEEE) but not CRC32C or
  CRC64NVME. Recommended: implement both in `PepperX.Core.S3` with the AWS SDK test vectors, rather than add a
  dependency.

## Conventions for every item

`WARDEN_PLAN.md` [Conventions for every item](../WARDEN_PLAN.md#conventions-for-every-item) apply in full (code style,
persistence, telemetry, tests, documentation, no em-dashes, `127.0.0.1`, 0 warnings). In addition:

  Resolved 2026-12-12: implement in-house, as recommended.
- **Amazon S3 is the specification.** Every status code, error code, header, and XML element matches the Amazon S3 API
  Reference. When the item cannot match it, the difference is written into `docs/S3_API.md` in the same commit.
- **One allowlist.** Any operation added or changed goes through `PepperX.Core.S3.S3Operations`, so the node and
  Warden decide from the same table, and its `IsSupported` documentation and the allowlist table in `docs/S3_API.md`
  are updated together.
- **Three SDKs, one CLI.** Each behavior item adds a case to `src/Test.Shared/Suites/ExternalClientSuite.S3.cs`
  (AWSSDK.S3) and to `tests/AwsCliTest.sh` and `.bat`; S26 adds boto3, the AWS SDK for JavaScript v3, rclone, and
  s3cmd. A case that passes with our own signer but fails with a real SDK is a failure.
- **Through Warden too.** Each behavior item adds a case to `src/Test.Shared/Suites/Warden/WardenS3EndToEndSuite.cs`
  unless its Log explains why the behavior cannot differ through Warden.
- **Both modes.** Each behavior item runs in Durable and Memory mode (`docs/MEMORY_MODE.md`).
- **Nothing committed on failure.** Any refusal (checksum, digest, condition, signature, metadata size) happens before
  the object is committed: no partial extent, no changed metadata, no keyspace notification.

## Phase 0: Dependencies and groundwork

### L1. S3Server: release `GetObject` response streams after sending

Status: Done · Depends on: none · Repository: `~/Code/S3Server`

Today `ObjectRead` and `ObjectReadRange` send `S3Object.Data` and never dispose it, which is why PepperX copies the
object into a `MemoryStream` inside the callback (the read handle must be disposed before the callback returns).

- [x] L1.1 After `Response.Send(size, data)` for `ObjectRead` and `ObjectReadRange`, dispose `S3Object.Data` (and an
      `IAsyncDisposable` data stream asynchronously), on success, on a client disconnect, and on an exception.
- [x] L1.2 Document the ownership rule on `S3Object.Data`: the server owns the stream once the callback returns.
- [x] L1.3 Tests: a stream that records disposal is disposed in all three cases; a 3 GiB synthetic stream is sent with
      bounded memory.
- [x] L1.4 CHANGELOG, README, version bump, NuGet release.

Acceptance criteria: a callback can return a stream that wraps an open resource and rely on its disposal.

Log:

- 2026-12-12 (recorded by S02): shipped by the maintainer as S3Server 8.1.3 (on NuGet): `S3Response.Send(long, Stream)`
  disposes the stream however the send ends (a zero-byte object, a disconnect or failed read partway, a range
  rejected after the callback), with `ResponseStreamDisposal` tests. 8.1.4 moved to Watson 8.0.2 and leaves the request
  body stream open; 8.1.5 moved to Watson 8.0.4. The disposal is synchronous (`Stream.Dispose()`, not
  `DisposeAsync`). The rule is documented on `Send` and in the README and CHANGELOG; the `S3Object.Data` summary itself
  still says only "Stream containing data". L1.3's bounded-memory 3 GiB check is covered on the PepperX side by S02.6
  (`S3Protocol.BaselineS02LargeGetObject`, `S02GetObject6GiB`) rather than in S3Server.

### L2. S3Server: `ListBuckets` paging and prefix

Status: Done · Depends on: none · Repository: `~/Code/S3Server`

- [x] L2.1 Parse `max-buckets` (1 to 10,000), `continuation-token`, `prefix`, and `bucket-region` on `ListBuckets` into
      `S3Request`, with `InvalidArgument` for an out-of-range `max-buckets`.
- [x] L2.2 `ListAllMyBucketsResult` gains `ContinuationToken` and `Prefix`, and `Bucket` gains `BucketRegion`, each
      omitted from the XML when null, in Amazon S3's element order.
- [x] L2.3 Tests, CHANGELOG, release.

Acceptance criteria: AWSSDK.S3 `ListBuckets` with `MaxBuckets` pages through 2,500 buckets.

Log:

- 2026-12-12: shipped as S3Server 8.2.0 (PX-2): `S3Request.MaxBuckets` and `BucketRegion` (an invalid `max-buckets` is
  `400 InvalidArgument` before the callback), `ListAllMyBucketsResult.Prefix` and `ContinuationToken`, and
  `Bucket.BucketRegion` and `BucketArn`, in Amazon S3's element order. PepperX references 8.2.1 since the dependency
  bump logged under L4; S04 uses these members (not started).

### L3. S3Server: browser-based POST uploads

Status: Done · Depends on: none · Repository: `~/Code/S3Server` · Pending Q4

- [x] L3.1 Route `POST /{bucket}` with `Content-Type: multipart/form-data` (and no `?delete`) to a new
      `S3RequestType.ObjectPost` and an `Object.Post` callback.
- [x] L3.2 Parse the form: every field before `file` into an ordered, case-insensitive collection (`key`, `policy`,
      `x-amz-algorithm`, `x-amz-credential`, `x-amz-date`, `x-amz-signature`, `success_action_status`,
      `success_action_redirect`, `Content-Type`, `x-amz-meta-*`, `tagging`, checksum fields), and the `file` part as a
      stream that is not buffered; fields after `file` are ignored, as Amazon S3 does.
- [x] L3.3 Response handling for `success_action_status` (200, 201 with `PostResponse` XML, 204) and
      `success_action_redirect` (303 with `bucket`, `key`, `etag` query parameters).
- [x] L3.4 Tests with a browser-shaped form and with boto3 `generate_presigned_post`, CHANGELOG, release.

Acceptance criteria: a form built by `generate_presigned_post` reaches the callback with every field and a streaming file.

Log:

- 2026-12-12: shipped as S3Server 8.2.0 (PX-6): `S3RequestType.ObjectPost`, the `Object.Post` callback with
  `PostFields`, a streamed `PostFile`, the policy signature verified (SigV4, and SigV2 with `EnableSignatureV2`), and
  `PostPolicy.Evaluate`; `success_action_redirect` and `success_action_status` answered as Amazon S3 does. S20 uses it
  (done 2026-12-12; see its Log). Until then a node registered no `Object.Post`: a `multipart/form-data`
  `POST /{bucket}` was `501 NotImplemented` and any other body S3Server's (Amazon S3's) `412 PreconditionFailed`.

### L4. S3Server: verification sweep for callbacks this plan uses

Status: Done (S3Server 8.3.3 adds `MalformedTrailerError` and the other codes; see the Log) · Depends on: none · Repository: `~/Code/S3Server`

- [x] L4.1 Confirm, and add where missing: `Bucket.ReadAcl`, `Bucket.WriteAcl`, `Object.ReadAcl`, `Object.WriteAcl`,
      `Bucket.ReadVersioning`, `Bucket.ReadVersions` (ListObjectVersions with `prefix`, `delimiter`, `key-marker`,
      `version-id-marker`, `max-keys`, `encoding-type`), and `Bucket.ReadOwnershipControls`.
- [x] L4.2 Confirm that headers a callback adds to `ctx.Response.Headers` before throwing `NotModified` reach the `304`
      response (`ETag`, `Last-Modified` are required there), and that `PreconditionFailed` sends `412` with the XML body.
- [x] L4.3 Confirm that an absent `partNumber` on `GetObject` and `HeadObject` is distinguishable from `partNumber=1`
      (`S3Request.PartNumber` defaults to 1); add a nullable accessor if not.
- [x] L4.4 Confirm that `FindMatchingBaseDomain` supports more than one base domain and that bucket and key are parsed
      correctly from a virtual-hosted request, including keys with `/` and percent-encoding.
- [x] L4.5 Fix what the sweep finds, tests, CHANGELOG, release. The Log lists what was already present.

Acceptance criteria: every callback and behavior S12, S14, S16, and S17 rely on exists in a released S3Server.

Log:

- 2026-12-12 (recorded by S01.4): a finding for the sweep. Amazon S3 answers a body that lacks the trailer
  `x-amz-trailer` names with `400 MalformedTrailerError` (probe CHK-4); S3Server 8.1.5's `ErrorCode` has no such value
  and an `Object.Write` callback can only throw `S3Exception` with an `ErrorCode`, so PepperX answers
  `400 InvalidRequest`. Needed: the code (or a way to send a string code from a callback). Then S10 maps it.
  **Fixed in PepperX (2026-12-12, S01.4 follow-up):** without waiting for S3Server, a `PutObject` or `UploadPart` that
  carries `x-amz-trailer` now runs its callback inside the authenticated request handler (as conditional writes do),
  so a `MalformedTrailerException` is sent as `400 MalformedTrailerError` through `S3CodedException`. CHK-4 and CHK-7
  match. Still wanted from S3Server: `ErrorCode.MalformedTrailerError`, so the callback path can answer it.
- 2026-12-12: the sweep shipped as S3Server 8.2.0 (its `archive/S3_PEPPERX_PLAN.md`, PX-1 to PX-6), and 8.2.1 added
  Signature Version 4 presigned URL verification. PepperX now references 8.2.1 (Watson stays 8.0.4). What the node no longer works around:
  - **PX-1** (S05): `S3Request.Data` is the entity body for `Transfer-Encoding: chunked`, and `S3Context` no longer
    disposes the request stream, so `HttpChunkedRequestStream` and `ConnectionBodyStream` are removed;
    `RequestPayload` streams `Data` and decodes `aws-chunked` itself as before. A truncated chunked body is S3Server's
    `400 IncompleteBody`.
  - **PX-5** (S17): the host comes from the `Host` header and the bare base domain is path-style, so the
    `PreRouting` URL rewrite (`UseHostHeader`) is removed; `FindMatchingBaseDomain` still uses the shared
    `S3VirtualHost.MatchBaseDomain` (which Warden uses too; returning null for the bare domain is path-style either way).
  - **Signatures** (S05, S18): S3Server verifies `STREAMING-UNSIGNED-PAYLOAD-TRAILER`, so
    `S3UnsignedTrailerAuthenticator` is removed; SigV2 presigned URLs over decoded `response-*` values (8.2.0) and
    SigV4 presigned URLs (8.2.1), so `S3PresignedUrlGate` verifies nothing: it only refuses a presigned URL (either
    version) that also has an `Authorization` header with Amazon S3's `400 InvalidRequest`, which S3Server does not
    check (it verifies the header and ignores the query). `SigV2Presign` keeps only `IsPresigned`;
    `SigV2PresignResult` is removed; `SigV4Presign` stays in Core for Warden. Differences from the old node rules
    (and from Warden): a credential scope naming another service or date fails the signature
    (`403 SignatureDoesNotMatch`) instead of `400 AuthorizationQueryParametersError`, and `X-Amz-Expires=0` is `400`
    (checked by hand against the node). Neither is in `aws-observed.json`; ~~to confirm under S01.4~~.
    **Checked under S01.4 (2026-12-12), corrected:** Amazon S3 answers a scope for another service
    `400 AuthorizationQueryParametersError` "Error parsing the X-Amz-Credential parameter; incorrect service "ec2".
    This endpoint belongs to "s3"." (PRE-1) and a scope date other than `X-Amz-Date`'s the same code with "Invalid
    credential date "<scope>". This date is not the same as X-Amz-Date: "<day>"." (PRE-2); `X-Amz-Expires=0` is
    `403 AccessDenied` "Request has expired" (PRE-3); a presigned URL of either version with an `Authorization` header
    is `400 InvalidArgument` "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query
    string parameter or the Authorization header should be specified" (PRE-4, PRE-5; not `InvalidRequest`); an expired
    Signature Version 2 URL is `403 AccessDenied` "Request has expired" (PRE-6; the SigV4 one, PRE-7, too).
    `S3PresignedUrlGate` (run in `PreRequestHandler`, before S3Server's signature check) now answers all four as Amazon
    S3 does, through `SigV4Presign.ScopeMessage` and `IsExpired`, which Warden uses too.
  - **PX-4** (S16): `GetBucketOwnershipControls` is the `Bucket.ReadOwnershipControls` callback. The four ACL
    operations and `PutBucketOwnershipControls` stay in the authenticated request handler: there is still no
    `AccessControlListNotSupported` code, and S3Server parses the `PutBucketAcl`, `PutObjectAcl`, and
    `PutBucketOwnershipControls` bodies itself from the raw body (no `aws-chunked` decoding), answering an empty body
    or an unknown `ObjectOwnership` with `MalformedXML` where Amazon S3 says `MissingRequestBodyError` or
    `InvalidArgument`. `PutBucketVersioning`, the lifecycle operations, and `NoSuchTagSet` stay too (no lifecycle
    callbacks; only `NoSuchTagSetError`).
  - **PX-3** (S14): a `partNumber` read is now a branch of the `Object.Read` and `Object.Exists` callbacks on
    `RequestedPartNumber`, returning `ContentRangeStart`, `TotalSize`, and `PartsCount`; S3Server sends the `206`,
    `Content-Range`, and `x-amz-mp-parts-count`, refuses `partNumber` with `Range` before any callback, and
    `ErrorCode.InvalidPartNumber` (with `ActualPartCount`) replaces the hand-written `416`.
  - **Kept:** S13's `HandleConditionalWriteAsync` (8.2.0 has no `ConditionalRequestConflict`), CHK-4's
    `400 InvalidRequest` (no `MalformedTrailerError`), and `S3CodedException` for those codes and
    `AccessControlListNotSupported`. Still needed from S3Server: those three codes (or a way for a callback to send a
    string code), the mixed-authentication `400 InvalidRequest`, and a check of the credential scope's service and
    date.
  - **Behaviour changes adopted, both Amazon S3's:** a bucket subresource named on an object URL is the bucket
    request (`S3Operations.Match`, so the node and Warden agree: `GET /{bucket}/{key}?versioning` is
    `GetBucketVersioning` instead of `501`); `POST /{bucket}` without a subresource is `501 NotImplemented` for a form
    and `412 PreconditionFailed` for any other body (it was `400 InvalidRequest`). An expired SigV2 presigned URL
    keeps `403 AccessDenied` but with S3Server's generic message instead of `Request has expired.`.
  - **Results** (PostgreSQL in a private container): after rebasing onto `feature/s3` at cd3a0d0c, on S3Server 8.2.1, S3Core, S3Protocol, S3ProtocolMemory, S3Multipart(+Memory), S3Versioning(+Memory), ObjectAttributesProtocol(+Memory), RestApi(+Memory), WardenS3, WardenS3EndToEnd, WardenVersioning, ExternalClient, ExternalClientMemory with `--provider postgresql`: 605 cases, 602 passed, 3 skipped (Memory mode: `S02GetObject6GiB`, `S02LegacyObjectEtag`, `ConditionalWriteCluster`), 0 failed. Against a Memory node bound to 127.0.0.1 with `S3.AllowAnonymous` false and `BaseDomains` `s3.localhost` (ports 18471 to 18476): `tests/AwsCliTest.sh --strict` 163 of 163, `--strict --virtual-host` 170 of 170; `s3_reference_probe.py` against the recorded answers (no AWS credentials): 45 probes, 43 match, 2 accepted (CHK-4, CHK-5), 0 failing. On 8.2.0 before the rebase the same suites (minus a killed ExternalClient run) and scripts passed too, apart from the then-known cluster 500 once in S13.5. Build: 0 warnings apart from NU1903.
- 2026-12-12: PepperX moved from S3Server 8.2.1 to 8.3.3 (nuget.org; 8.3.0 and 8.3.1 are unlisted bad packages, so
  8.3.3 is referenced explicitly). 8.3.3 adds `ConditionalRequestConflict`, `MalformedTrailerError`,
  `AccessControlListNotSupported`, and `NoSuchTagSet` (sent as itself), errors with any code, the size elements
  (`ProposedSize`, `MinSizeAllowed`, `MaxSizeAllowed`), lifecycle callbacks, `aws-chunked` decoding of the XML bodies
  S3Server reads, Amazon S3's presigned URL answers, and `content-length-range` enforced while a POST file streams.
  What the node no longer works around:
  - **Removed:** `S3CodedException` and its hand-written XML errors; S13's `HandleConditionalWriteAsync` (a lost race
    is `ErrorCode.ConditionalRequestConflict` from the callback, `S3ErrorMapper`); S10's `HandleTrailerWriteAsync`
    (uploads naming a trailer are callbacks again: PepperX decodes the body itself from `S3Request.Data`, so the
    library's own trailer check, which runs in `ReadChunk` and `DataAsBytes`, does not apply, but PepperX's
    `MalformedTrailerException` now maps to `ErrorCode.MalformedTrailerError`); the pre-routing `NoSuchTagSet` answer
    (`BucketReadTaggingAsync` throws `ErrorCode.NoSuchTagSet` with `BucketName`); `S3PresignedUrlGate` (8.3.3 answers
    PRE-1 to PRE-6 as Amazon S3 does); `S3PostLengthStream` (S3Server enforces `content-length-range` first). Telemetry
    takes an error's code from `Error.WireCode`.
  - **Moved to callbacks:** `PutBucketAcl`, `PutObjectAcl` (`Bucket.WriteAcl`, `Object.WriteAcl`),
    `PutBucketOwnershipControls` (`Bucket.WriteOwnershipControls`), and the lifecycle subset (`Bucket.ReadLifecycle`,
    `WriteLifecycle`, `DeleteLifecycle`). S3Server answers the body cases first with Amazon S3's codes; the callbacks
    then apply the shared `S3AccessControl` rules to `S3Request.DataAsBytes` and the existing element-by-element
    lifecycle subset parser (so an element PepperX does not implement is still named in a `501`). S3Server decodes
    `aws-chunked` without checking chunk signatures, so `DocumentBody` verifies a signed streaming body's chunk
    signatures over the raw body the webserver keeps (S19) before a callback uses it. Follow-up, not changed here:
    the tagging and `DeleteObjects` bodies S3Server already parsed before this change still skip that check.
  - **Kept, with the reason:** `GetBucketAcl` and `GetObjectAcl` stay pre-routing (S3Server 8.3.3 writes a
    `CanonicalUser` grantee as `p4:type="CanonicalUser" xmlns:p4="..."` and a plain `Grantee` with no type; Amazon S3
    writes `xsi:type`). `PutBucketVersioning` stays pre-routing ~~(S3Server answers an unknown `Status` with
    `MalformedXML` before the callback; PepperX answers `IllegalVersioningConfigurationException`)~~ (wrong reason:
    probe VER-1, 2026-12-12, shows Amazon S3 answers an unknown `Status` with `MalformedXML` too, so S3Server's code was
    right; it stays for the missing-`Status` answer and the message, see the loose-ends item 4 entry below).
    `CompleteMultipartUpload` and `ListParts` stay (S11: no CRC64NVME or `ChecksumType` in S3Server's models). PepperX's
    POST policy parser (`S3PostPolicy`, `S3PostForm`) stays: Warden evaluates the same forms and cannot use S3Server
    (the reason is in a comment on `S3ProtocolHandler.PostObject.cs`). `S3.RejectChunkedTransferEncoding` is not
    turned on: `BaselineS05ChunkedTransferEncoding` asserts that a plain `Transfer-Encoding: chunked` PutObject is
    stored (S05 accepted such stream uploads on purpose), so turning it on would break a supported client path.
  - **8.3.3 defects found (PepperX keeps Amazon S3's answer where it can):**
    (1) a POST form whose credential names another service is "Error parsing the X-Amz-Credential parameter; incorrect
    service ..." (the presigned URL message); Amazon S3 says "incorrect service ..." alone (POST-4), so the node keeps
    `CheckPostCredential` in the pre-request handler.
    (2) An unknown policy operator is "Invalid Policy: Invalid Simple-Condition: unknown operation '...'."; Amazon S3
    says "Invalid Policy: Invalid Condition: ..." (POST-10; 8.3.1 had it right). The node decodes a signed form whose
    SigV4 signature verifies with the shared parser in the pre-request handler (`CheckSignedPostPolicy`); on an
    anonymous node S3Server decodes the policy before any hook runs, so S3Server's wording goes out there.
    (3) The streaming `content-length-range` errors say "Your proposed upload exceeds the maximum allowed object size."
    and "... smaller than the minimum allowed object size."; Amazon S3 omits "object" and the period (POST-9). The
    `Object.Post` callback rewrites the message on S3Server's own error object.
    (4) That streaming `EntityTooLarge` has no `ProposedSize` (Amazon S3 sends the file size); no hook can supply it,
    so POST-9 stays an accepted difference, narrowed to `large_ProposedSize`.
    (5) The `AccessControlPolicy` grantee serialization above.
  - **Answers that change, each to Amazon S3's (per S3Server's sources; ~~to confirm under S01.4~~ confirmed against
    Amazon S3 2026-12-12 by probes ACL-5 to ACL-10 and LC-1 to LC-5, apart from the `MalformedXML` message's period):** `PutBucketAcl` or
    `PutObjectAcl` with neither header nor body is `400 MissingSecurityHeader` (was `MissingRequestBodyError`), with
    `x-amz-acl` and a grant header `400 InvalidRequest`; a lifecycle rule with both or neither of `Filter` and `Prefix`
    is `MalformedXML` and a repeated rule `ID` `InvalidArgument`; the lifecycle `PUT` response carries
    `x-amz-transition-default-minimum-object-size`. `AccessControlListNotSupported` keeps its `Resource` (Warden rewrites
  it), set on S3Server's error by `S3AccessControlHandler.WithResource`.
- **Results** (PostgreSQL in a private container, Memory node for the scripts): S3Core 29/29; S3Protocol 148/148;
    S3ProtocolMemory 144 passed, 3 skipped, 1 failed (`PostObjectPolicy`, "Error while copying content to a stream" on
    the 2 MiB-over-1 MiB POST; it also failed 2 of 6 runs on the 8.2.1 baseline, so it predates this change);
    S3Multipart and S3MultipartMemory 10/10; S3Versioning and S3VersioningMemory 13/13; ObjectAttributesProtocol and
    ObjectAttributesProtocolMemory 11/11; RestApi 25/25; AnalyticsProtocol 27 passed and 2 skipped in one run,
    with one or two timing cases failing in two others (T-ANL-71/72, then T-ANL-57; not S3); WardenS3 6/6;
    WardenS3EndToEnd 23/23; WardenAuthorization 15/15; ExternalClient S3 cases 49/50 (T-EXT-118, "CRC64NVME: part 2
    reports its own checksum: null", fails the same way on the 8.2.1 baseline); `tests/AwsCliTest.sh --strict`
    178 passed, 0 failed; offline probe check 82 probes, 0 failing, 2 accepted (was 2 accepted with POST-9 covering 4
    fields; now 1). Build: 0 warnings apart from NU1903.
- 2026-12-12 (loose ends after 8.3.3, item 1): the flaky `PostObjectPolicy` case (S20's 2 MiB file over a 1 MiB
  `content-length-range`). Root cause: S3Server's `PostFileStream` throws `EntityTooLarge` after reading only about
  1 MiB; the answer is sent, and Watson 8.0.4 then closes the connection because the request body is not complete
  (`ShouldKeepConnectionOpen` requires `IsRequestBodyComplete`). Closing a socket with unread bytes in its receive
  buffer makes the kernel send a TCP RST, and HttpClient, which writes the whole form before reading, sees the reset
  while copying the content ("Error while copying content to a stream") unless it read the 400 first, a race it lost
  about 1 run in 7 (3 of 20 before the fix). Fix in PepperX: a refused POST (the `Object.Post` callback, and form
  refusals in the authenticated request handler) reads and discards up to 64 MiB or 5 seconds of `S3Request.Data`
  before answering (`DrainUnreadBodyAsync`), Switchboard 7.3.0's bounds. Verified: `S3Protocol.PostObjectPolicy` and
  `S3ProtocolMemory.PostObjectPolicy`, 40 runs of both, 80 of 80 passed. Not changed: a `PutObject` refused before its
  body is read (headers, S15) has the same exposure for a large body; no case shows it, so it is left as a follow-up.
  A library fix (S3Server or Watson draining a bounded remainder before closing) would make this unnecessary.
- 2026-12-12 (loose ends after 8.3.3, item 2): T-EXT-118 ("CRC64NVME: part 2 reports its own checksum: null") was a
  stale expectation, not a product defect. CRC64NVME is always `FULL_OBJECT`, and Amazon S3 returns no checksum and no
  `x-amz-checksum-type` for a part read of a `FULL_OBJECT` upload (S01.4 probe MPC-6); only a `COMPOSITE` part read
  returns the part's checksum. The node already answers that way (`S3ProtocolHandler.PartRead.cs`, `AddPartChecksum`).
  S26 (2472579f) corrected `tests/aws-sdk-js/s3_multipart_checksums.mjs` to branch on the object's `ChecksumType`, so no
  further change was needed. Verified on feature/s3 at 156fd5f9: `ExternalClient.T-EXT-118` and
  `ExternalClientMemory.T-EXT-118` pass.
- 2026-12-12 (loose ends after 8.3.3, item 3): the follow-up above is closed. `VerifyDocumentChunkSignatures` runs in
  the authenticated request handler, before routing, for every operation `S3ContentMd5.IsDocumentBody` names
  (`PutObjectTagging`, `PutBucketTagging`, `DeleteObjects`, `CompleteMultipartUpload`, `CreateBucket`, `PutBucketAcl`,
  `PutObjectAcl`, `PutBucketOwnershipControls`, `PutBucketLifecycleConfiguration`): when a chunk verifier applies, it
  calls `DocumentBody`, which verifies the chunk signatures over the raw body before S3Server parses it (S3Server
  parses the tagging, `DeleteObjects`, and `CreateBucket` bodies before any callback, and `CompleteMultipartUpload`
  read `DataAsString` unverified). `PutBucketVersioning` is left to `RequestPayload`, which already verifies as it
  decodes (a test now covers it). `S3ContentMd5.OperationOf` resolves `CreateBucket`, which has no query string. Warden
  needed nothing: its Switchboard body filter covers every forwarded signed streaming request. New case
  `S3Protocol.ChunkSignaturesDocuments` (Durable and Memory): each of the ten operations with a flipped byte in its
  second chunk is `403 SignatureDoesNotMatch` and changes nothing; signed correctly, each runs. It fails without the
  change.
- 2026-12-12 (loose ends after 8.3.3, item 5, from S26): `mc cp --checksum` sends `STREAMING-UNSIGNED-PAYLOAD-TRAILER`
  with trailer lines ending in a bare LF (`x-amz-checksum-crc32:...\n\r\n\r\n`), which `AwsChunkedStream` refused
  (`400 InvalidArgument`). `ReadLineOrEndAsync` now reads a trailer line ending in LF or CRLF, and a bare LF at the
  start of a line ends the trailer; chunk headers and the CRLF after chunk data stay strict. Warden's
  `S3ChunkSignatureFilter` reuses the decoder, so it accepts the same bodies. New case `S3Core.ChunkedTrailerBareLf`;
  the bare-LF empty-trailer body left the `ChunkedTrailer` broken list. `tests/MinioClientTest.sh` and `.bat` now
  expect the upload, its bytes, and the stored CRC32 (`mc stat`). Matrix with `--clients mc`: Memory node 56 passed,
  Warden (Memory node) 59 passed, 0 failed. Amazon S3's own answer to a bare-LF trailer: see the item 4 entry below.
- 2026-12-12 (loose ends after 8.3.3, item 6, from S26): a single 3 GiB `PutObject` to a Memory node answered
  `500 InternalError` and logged nothing (`s3_fixtures.py large --single-put`, reproduced). Root cause, in S3Server
  8.3.3 and not in the Memory store: boto3 over plain HTTP signs the payload's SHA-256 (`x-amz-content-sha256` a hex
  digest), and S3Server's `ValidateSignatureAsync` passes `HttpRequest.DataAsBytes` to the signature check for
  `V4PayloadHashEnum.Signed`. Watson reads the whole body into one byte array, which cannot exceed `Array.MaxLength`
  (2,147,483,591), so the read threw inside S3Server, whose catch-all answers 500 and reports only through
  `S3ServerSettings.Logger`, which PepperX did not set. Durable mode has the same limit; Memory mode itself stores a
  3 GiB single `PutObject` (checked with curl and `UNSIGNED-PAYLOAD`, 8.9 s, `HeadObject` 3221225472 bytes), and over
  `Storage.Memory.MaxObjectBytes` it answers `400 EntityTooLarge` as documented. Fix in PepperX:
  `CheckSignedPayloadSizeAsync` in the pre-request handler (before S3Server's signature check) refuses a header-signed
  SigV4 request with a signed (or invalid) payload hash and a `Content-Length` over `Array.MaxLength` with
  `400 EntityTooLarge` (`ProposedSize`, `MaxSizeAllowed`), logs it, and drains the body (up to 5 GiB or 2 minutes)
  so the client reads the answer: the fixture now fails in 3.8 s with that message instead of 500 after retries.
  Logging: S3Server's `"[S3Server] exception:"` lines are forwarded to the node log (its `"S3 exception:"` lines for
  ordinary S3 errors are not), and the post-request handler logs every `5xx` other than `503` with its request ID. New
  case `S3Protocol.SignedPayloadOverArrayLimit` (raw socket, 3 GiB declared, both modes). The real fix belongs in
  S3Server (hash a signed payload while it streams, then compare before the callback commits); when it ships, the
  check can go. `s3_fixtures.py`'s `--single-put` comment now says why.
- 2026-12-12 (loose ends after 8.3.3, item 4): the answers the 8.3.3 adoption took from S3Server's sources, checked
  against Amazon S3 (us-west-1) with 15 new probes in `s3_reference_probe.py`, recorded in `aws-observed.json`
  (`--aws --record --only ...`; bucket-level probes on the script's temporary buckets `pepperx-s01-<random>-o` (ACLs
  disabled, the default Object Ownership `BucketOwnerEnforced`, which is what a PepperX bucket presents, D1) and `-v`;
  object-level probes under a fresh `pepperx-s01-<random>/` prefix in the reference bucket; no Object Ownership change
  was needed; every temporary bucket and the prefix were deleted and checked gone):

  | Probe | Question | Amazon S3 | PepperX before | Now |
  |---|---|---|---|---|
  | ACL-5 | `PutBucketAcl`, no header, no body | `400 MissingSecurityHeader` "Your request was missing a required header" | same | match |
  | ACL-6 | `PutObjectAcl`, no header, no body | same as ACL-5 | same | match |
  | ACL-7 | `PutBucketAcl`, `x-amz-acl` and a grant header | `400 InvalidRequest` "Specifying both Canned ACLs and Header Grants is not allowed" | same | match |
  | ACL-8 | `PutObjectAcl`, the same | same as ACL-7 | same | match |
  | ACL-9 | `GetBucketAcl` grantee | `<Grantee xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:type="CanonicalUser">`, one grant | same | match |
  | ACL-10 | `GetObjectAcl` grantee | same tag | same | match |
  | LC-1 | lifecycle `PUT` | `200`, `x-amz-transition-default-minimum-object-size: all_storage_classes_128K` | same | match |
  | LC-2 | rule with `Filter` and `Prefix` | `400 MalformedXML`, message without a closing period | message with a period (S3Server) | accepted (L4, S3Server) |
  | LC-3 | rule with neither | same as LC-2 | same as LC-2 | accepted (L4, S3Server) |
  | LC-4 | repeated rule `ID` | `400 InvalidArgument` "Rule ID must be unique. Found same ID for more than one rule" | same | match |
  | LC-5 | repeated `ID`, one rule a `Transition` | the same `InvalidArgument` (the ID check answers before anything about the action) | same (S3Server's check runs before PepperX's 501) | match |
  | VER-1 | `PutBucketVersioning` `Status` `Bogus` | `400 MalformedXML` (no period) | `400 IllegalVersioningConfigurationException` | fixed: match |
  | VER-2 | `PutBucketVersioning` with no `Status` | `400 IllegalVersioningConfigurationException` "The Versioning element must be specified", state unchanged | same code, PepperX's message | fixed: match |
  | LF-1 | `STREAMING-UNSIGNED-PAYLOAD-TRAILER` trailer line ending in a bare LF (item 5) | `200`, the CRC32 stored | `400 InvalidArgument` before item 5 | match |

  So the ACL, ownership, and lifecycle answers 8.3.3 brought are Amazon S3's; the one premise that was wrong is
  `PutBucketVersioning`: an unknown `Status` (`Unversioned` included) is now `MalformedXML` with Amazon S3's message, a
  missing `Status` `IllegalVersioningConfigurationException` "The Versioning element must be specified"
  (`S3VersioningHandler.PutBucketVersioningAsync`, `S3VersioningSuite` updated, `docs/S3_API.md` and
  `docs/VERSIONING.md` updated). An Amazon S3 bucket answers a bare-LF trailer as item 5 now does, so that leniency is
  Amazon S3's behavior, not only a PepperX one. New S3Server defect: its `MalformedXML` default message ends in a
  period (Amazon S3's does not); answers PepperX writes itself use Amazon S3's text, the ones S3Server sends before
  any callback (LC-2, LC-3) are accepted differences. Offline probe check against a Memory node: 96 probes,
  0 failing, 4 accepted (LC-2, LC-3, POST-6, POST-9). Found, not changed: `GetBucketLocation` of a bucket that does
  not exist answers `200` with the node's region (Amazon S3: `404 NoSuchBucket`); not probed here, left for S28 or a
  follow-up.
- 2026-12-12 (loose ends, after merging feature/s3 at 23ceb216): S31 rewrote `AwsChunkedStream` to parse chunk
  headers and the trailer from a 512-byte read-ahead buffer. The item 5 bare-LF leniency was re-applied to the new
  decoder (`ReadLineOrEndAsync`, `ReadLineAsync(..., allowBareLf)`; `BufferedLineAvailable` already splits on LF).
  S3Core 35 of 35, including `ChunkedTrailerBareLf` and `ChunkedTrailer`.
- 2026-12-12 (loose ends after 8.3.3, results on feature/s3 at 23ceb216 merged): PostgreSQL in a private container,
  `--provider postgresql`. S3Core, S3Protocol, S3ProtocolMemory, S3Multipart(+Memory), S3Versioning(+Memory): 381
  cases, 378 passed, 3 skipped (Memory: `S02GetObject6GiB`, `S02LegacyObjectEtag`, `ConditionalWriteCluster`), 0
  failed. ExternalClient S3 cases 50 of 50 (T-EXT-118 included). WardenS3EndToEnd 27 of 27. `PostObjectPolicy`
  (Durable and Memory) 30 more runs on the merged code, 60 of 60. Against a Memory node (127.0.0.1, `AllowAnonymous`
  false, `BaseDomains` `s3.localhost`): `tests/AwsCliTest.sh --strict` 178 passed, 0 failed; offline probe check 96
  probes, 0 failing, 4 accepted (LC-2, LC-3, POST-6, POST-9). Matrix `--clients mc`: Memory 56 of 56, Warden 59 of 59.
  Amazon S3: no `pepperx-s01-*` bucket left, both probe prefixes in the reference bucket empty. Build: 0 warnings
  apart from NU1903.
- 2026-12-12 (S3Server 8.5.1 and SwitchboardApplicationProxy 7.3.1, both from nuget.org; no version bump): the node
  and Warden move to the releases that fix what this item and S26 found, and drop the workarounds they make
  unnecessary.
  - **Removed.**
    - **S11.** `CompleteMultipartUpload` and `ListParts` are S3Server callbacks again
      (`S3ProtocolHandler.Multipart.cs`), with the parsed model, CRC64NVME, `ChecksumType`, and
      `ListPartsResult.ChecksumAlgorithm`. S3Server answers an empty Complete body (`400 InvalidRequest`, "You must
      specify at least one part") and malformed XML (`MalformedXML`). The node still refuses a part with two checksums,
      with Amazon S3's `InvalidRequest` message, and still applies the header checksums and `x-amz-checksum-type`.
    - **S16, ACLs.** `GetBucketAcl` and `GetObjectAcl` are `Bucket.ReadAcl` and `Object.ReadAcl` callbacks returning an
      `AccessControlPolicy`. 8.5's `Grantee` writes `xmlns:xsi` and `xsi:type` itself (ACL-9 and ACL-10 match).
    - **S16, versioning.** `PutBucketVersioning` is the `Bucket.WriteVersioning` callback. S3Server checks first that
      `Status` is present (`IllegalVersioningConfigurationException`), then that there is a body
      (`MissingRequestBodyError`), then the enum (`MalformedXML`). The node keeps its unknown-element check, its
      size limit, and MFA (`501`), working on the verified body.
    - **S20 and S26, POST.** `CheckPostCredential` and `CheckSignedPostPolicy` are removed: S3Server 8.4.0 gives Amazon
      S3's messages. So are the `content-length-range` message rewrite and PepperX's own drain of a refused POST body:
      S3Server's `Send` drains any unread HTTP/1.1 body, at most 64 MiB or 5 seconds, the same bounds as before.
      PepperX had only constants, not settings, so nothing is mapped to `OperationLimitsSettings`.
    - **S26, the 2 GiB guard.** `CheckSignedPayloadSizeAsync` (`SignedPayloadOverArrayLimit`) is removed.
      `S3Request.Data` is S3Server's hashing stream, and the read that reaches `Content-Length` throws
      `XAmzContentSHA256Mismatch` on a mismatch. `RequestPayload` streams it, and `S3DeclaredLengthStream` turns a
      body cut short into `IncompleteBody`, so nothing commits before the body has been read to its end and checked.
      Bodies read whole (`S3ContentMd5`, the configuration documents) use `ctx.Request.DataAsBytes`, which S3Server
      verifies.
    - **Logging.** `S3ServerSettings.Logger` now goes to PepperX's log (`S3ServerLog`). A 5xx other than `501` and `503`
      (with the exception), webserver exceptions, send failures, and misconfigurations are warnings; everything else
      is debug. The node's own 5xx line in `PostRequestAsync` is removed, because S3Server now logs it.
    - **S19.3, Warden.** `S3ChunkSignatureFilter` reserves its two read buffers in `Create`, as Switchboard 7.3.1
      allows (a rejection there is answered with its own status). An upload over the budget is `503 SlowDown` before
      any byte is forwarded.
    - **Accepted differences.** LC-2 and LC-3 are removed: 8.5's `MalformedXML` message has no period. POST-9 is also
      removed: the node's `EntityTooLarge` now carries `ProposedSize`.
  - **Kept, with reasons.**
    - **Bodies without a hash header.** A header-signed request without `x-amz-content-sha256` is still read whole by
      S3Server (`DataAsBytes`). So the guard stays, narrowed to that case: over `Array.MaxLength` it is
      `400 EntityTooLarge` before anything is read (`CheckUnhashedPayloadSize`). The SDKs and the CLI always send the
      header.
    - **`aws-chunked` documents.** The node still decodes these itself in `S3ContentMd5`, because S3Server's
      `DataAsBytes` does not decode them.
    - **S19's drain after a signature failure.** `DrainOnSignatureFailure` answers PepperX's own 403 from the
      authenticated handler. Its bounds equal S3Server's, so it could go, but it was left unchanged in this pass.
    - **Others.** POST-6 (kept on purpose), PepperX's POST policy parser (shared with Warden), and plain
      `Transfer-Encoding: chunked` uploads (accepted on purpose).
  - **Changed answers (S3Server's order, which matches the documented Amazon S3 behavior).**
    - `PutBucketVersioning` without `Status`, but with `MfaDelete` `Enabled` or `x-amz-mfa`, is now
      `IllegalVersioningConfigurationException`. It was `501`. To confirm under S01.4: whether Amazon S3 checks
      `Status` before MFA.
    - A `Status` with surrounding whitespace is now `MalformedXML`. It was accepted after trimming. To confirm under
      S01.4.
    - In `ListParts`, a `Part`'s checksum elements now come before `ETag`. The library serializes alphabetically;
      element order is not significant, and the probes compare element sets.
  - **New: payload hash through Warden.** The node behind Warden verifies nothing, and Warden hashed only bodies it
    had buffered (up to 1 MiB). So a larger upload with a hex `x-amz-content-sha256` that did not match was stored.
    `S3PayloadHashFilter` (dispatched with the chunk filter by `S3RequestBodyFilter`) now hashes a streamed body as it
    forwards it, holding back the last block. A mismatch is `400 XAmzContentSHA256Mismatch`; Switchboard aborts the
    upstream request, and the node's declared-length check commits nothing. The buffer is two blocks of up to 64 KiB
    (smaller for a smaller `Content-Length`), reserved from `DataPlane.HookBufferBudgetBytes`.
  - **New: `GetBucketLocation`.** A bucket that does not exist is now `404 NoSuchBucket`, on the node and through
    Warden. It was `200` with the region; this was found in the 8.3.3 entry above. There is no recorded probe; this
    follows the AWS documentation. To confirm under S01.4.
  - **Tests.**
    - New `S3SignedPayloadCases` (in `S3Protocol`, Durable and Memory):
      - `SignedPayloadHashMismatch`: a 3 MiB body matching its hash is stored. A mismatch stores nothing, for a new
        key (10 bytes and 3 MiB), an overwrite (the old object stays), an `UploadPart` (`ListParts` shows no part),
        and a `PutObjectTagging` with `Content-MD5` (the tags stay). A body cut short of its `Content-Length` stores
        nothing.
      - `UnhashedPayloadOverArrayLimit` replaces `SignedPayloadOverArrayLimit`: with no header and 3 GiB declared it is
        `EntityTooLarge`; with a hex hash the size is not refused, and the forged signature is `403`.
      - `SignedPayloadOver2GiB`: 2 GiB + 1 MiB is stored and its SHA-256 read back, and a wrong hash stores nothing.
        Long, so it runs only with `PEPPERX_TEST_LARGE=1`.
    - `S3Protocol.GetBucketLocationMissingBucket`.
    - `WardenS3EndToEnd.SignedPayloadHash`: the same cases through Warden, plus `UNSIGNED-PAYLOAD`. With the streamed
      check switched off, the 3 MiB mismatch was stored, so the case catches the defect.
    - `WardenS3EndToEnd.BucketLocation`: a missing bucket and another tenant's bucket are both `NoSuchBucket`.
  - **Results.** Private PostgreSQL 17 on 55871, `--provider postgresql`:
- Node suites (530 cases, 523 passed, 7 skipped, 0 failed, in one run on the final code):
      - S3Core 35 of 35.
      - S3Protocol 152 passed, 1 skipped (`SignedPayloadOver2GiB` without `PEPPERX_TEST_LARGE`).
      - S3ProtocolMemory 149 passed, 4 skipped (the same, plus `S02GetObject6GiB`, `S02LegacyObjectEtag`, and
        `ConditionalWriteCluster`, as before).
      - S3Multipart and S3MultipartMemory 10 and 10; S3Versioning and S3VersioningMemory 13 and 13.
      - ObjectAttributesProtocol and ObjectAttributesProtocolMemory 11 and 11.
      - RestApi 26 of 26; AnalyticsProtocol 27 passed, 2 skipped (T-ANL-64 and 66, as before).
    - Warden suites: WardenS3 6, WardenS3EndToEnd 29, WardenAuthorization 15, WardenBreach 6, WardenSettings 10. All
      passed.
    - The 7 `S3Protocol` failures seen right after the bump all pass now. They were the old payload path reading
      `ctx.Http.Request.DataAsBytes`, which 8.5 no longer fills.
    - With `PEPPERX_TEST_LARGE=1`, `S3Protocol.SignedPayloadOver2GiB` passed (2 GiB + 1 MiB stored and read back, 11 s).
      The Memory variant is skipped, since Memory mode holds objects in RAM.
    - ExternalClient S3 cases (`ExternalClientSuite.S3.cs`, 50 IDs): 50 of 50.
    - Against a Memory node on 127.0.0.1 (`AllowAnonymous` false, `BaseDomains` `s3.localhost`, a CORS origin):
      - `tests/AwsCliTest.sh --strict`: 178 passed, 0 failed.
      - Offline probe check: 96 probes, 0 failing, 1 accepted (POST-6). It was 4 accepted; LC-2, LC-3, and POST-9
        now match.
      - `tests/newman.sh` (node collection): 416 requests, 1,063 assertions, 0 failed.
    - Matrix row `newman-warden` (`tests/newman.sh --warden` against a fresh S26 Warden stack, SQLite Warden in front
      of a Durable node): 249 requests, 402 assertions, 0 failed.
    - Build: 0 warnings apart from NU1903.
  - **Library observations, not defects that block anything.**
    - S3Server's `Part` (in `ListPartsResult`) serializes its elements alphabetically. Amazon S3 puts `PartNumber`,
      `LastModified`, `ETag`, and `Size` first, so the order differs from Amazon S3's, but the content is the same.
    - S3Server still reads a header-signed body without `x-amz-content-sha256` whole (`DataAsBytes`), which keeps
      the narrowed guard.
    - `DataAsBytes` does not decode `aws-chunked`, which keeps the node's own decoding of document bodies.

### S00. Shared S3 core in PepperX.Core

Status: Done · Depends on: none · Decision: D4

- [x] S00.1 Move `SigV4`, `SigV4Request`, `SigV4Signature`, `SigV4ParseResult` from `src/PepperX.Warden.Core/S3/` to
      `src/PepperX.Core/S3/`; Warden references them from there. No behavior change; the Warden signing-vector tests
      (`WardenS3Suite.cs`, `sdk/fixtures/auth/signing-vectors.json`) pass unchanged. (Claude, 2026-12-12)
- [x] S00.2 Move `AwsChunkedStream` from `src/PepperX.Server/Api/S3/` to `PepperX.Core.S3`, and make it reject a
      truncated body (missing terminal chunk) with a specific exception rather than treating it as end of payload.
      (Claude, 2026-12-12)
- [x] S00.3 Add `S3ChecksumAlgorithm` (CRC32, CRC32C, CRC64NVME, SHA1, SHA256) with incremental hashers, base64
      rendering, and the AWS SDK test vectors (Q7). (Claude, 2026-12-12)
- [x] S00.4 Tests for each moved type in its new home, and the truncation case. (Claude, 2026-12-12)

Acceptance criteria: the solution builds with 0 warnings, all existing S3 and Warden suites pass, and nothing in Warden
duplicates S3 parsing that now lives in Core.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch). What other items use, all in namespace `PepperX.Core.S3`
  (`src/PepperX.Core/S3/`):
  - `SigV4`, `SigV4Request`, `SigV4Signature`, `SigV4ParseResult`: moved unchanged from `PepperX.Warden.Core.S3`
    (only the namespace and the class summaries changed). `S3ErrorCodes` moved with them, because `SigV4` returns its
    codes; it is the list of S3 error code strings PepperX produces itself and the place new codes go.
  - `AwsChunkedStream`: moved from `PepperX.Server.Api.S3`. New: `AwsChunkedStream.IsAwsChunked(contentEncoding,
    contentSha256)` (moved from Warden's `S3DeleteObjectsBody`, which now delegates), `MaxChunkHeaderLength` (4096).
    It throws `PepperX.Core.Exceptions.AwsChunkedTruncatedException` when the body ends before the terminal chunk and
    `AwsChunkedFormatException` (its base, a `PepperXException`, 400) for broken framing: a size that is not 1 to 16
    hex digits or is negative, a header line not ended by CRLF or over 4096 bytes, a chunk not followed by CRLF. The
    trailer after the terminal chunk is still left unread and chunk signatures are still not verified (S05, S19).
  - `S3ChecksumAlgorithmEnum` (`None`, `Crc32`, `Crc32c`, `Crc64Nvme`, `Sha1`, `Sha256`), `S3ChecksumAlgorithm`
    (`All`, `Name`, `HeaderName`, `HeaderPrefix`, `DigestLength`, `TryParse`, `TryParseHeaderName`, `CreateHasher`,
    `ComputeBase64`, `IsWellFormed`), `S3ChecksumHasher` (incremental `Append`, `GetDigestAndReset`,
    `GetBase64AndReset`; CRCs big-endian as S3 renders them; `IDisposable`), and the in-house `Crc32c` (hardware
    CRC32C through `BitOperations.Crc32C`) and `Crc64Nvme` (slicing by 8), both `NonCryptographicHashAlgorithm`.
    CRC32 is `System.IO.Hashing.Crc32`. Nothing calls them yet (S10, S11).
- Deviation (behavior, intended by S00.2): the node used to treat a truncated `aws-chunked` body as the end of the
  payload and store the prefix; it now answers `400 IncompleteBody` (mapped in `S3ErrorMapper`) and stores nothing.
  Broken framing is `400 InvalidArgument` instead of `500 InternalError` or a silently corrupted object; the decoder
  also now requires CRLF line endings, where it used to skip any CR. Real SDKs send well-formed CRLF framing, and
  `ExternalClient` (AWSSDK.S3) passes. `docs/S3_API.md` Errors lists both rows.
- "Nothing in Warden duplicates S3 parsing that now lives in Core": Warden's `S3DeleteObjectsBody` had its own
  `aws-chunked` decoder; it now decodes with `AwsChunkedStream` and treats `AwsChunkedFormatException` as unreadable
  (asks for more permission), as before.
- The node's `RequestPayload` still decides by `x-amz-content-sha256` starting with `STREAMING` rather than
  `IsAwsChunked`, to keep S00 a move. Found while reading it: with authentication on, a SigV4
  `STREAMING-UNSIGNED-PAYLOAD-TRAILER` upload is not in the list of payload hashes S3Server does not hash, so it takes
  the buffered path. Left for S05, which owns that mode.
- Tests: new `S3Core` suite (9 cases, no server: SigV4 vectors and parse errors from Core, the decoder whole and
  trickled, truncated at every offset, malformed framing, `IsAwsChunked`, checksum vectors from the AWS SDK
  ("Hello world" and empty), the CRC catalog and RFC 3720, incremental at any split, names). `S3Protocol` gains
  `AwsChunkedTruncated` (Durable and Memory, raw HTTP). Passing: `S3Core`, `S3Protocol`, `S3ProtocolMemory`,
  `S3Multipart`, `S3MultipartMemory`, `S3Versioning`, `S3VersioningMemory`, `VersionId` (114); every Warden suite on
  PostgreSQL (`--provider postgresql`, 248 of 248); and `ExternalClient`, `ExternalClientMemory`, `WardenS3`,
  `WardenS3EndToEnd`, `WardenSigningVectors`, `WardenVersioning`, `S3Core` on SQLite (147 of 147). The solution
  builds with 0 warnings apart from the existing NU1903 advisories.
- Surfaces: Warden behavior unchanged; REST, WebSockets, MCP, storage, dashboards, SDKs, analytics, Postman: no
  change. CHANGELOG: none (S00 does not call for one; the truncation fix is recorded here and in `docs/S3_API.md`).

### S01. Conformance baseline and client matrix

Status: Done · Depends on: none

- [x] S01.1 Add one ~~failing (skipped with a reason)~~ Touchstone case per gap in [Gap traceability](#gap-traceability) to
      `S3ProtocolSuite.cs` and `ExternalClientSuite.S3.cs`, each named for the item that will turn it on. (2026-12-12;
      the cases assert today's behavior and pass, see the Log)
- [x] S01.2 Pin and add rclone and s3cmd images to `tests/clients.env`, with `tests/RcloneClientTest.sh`/`.bat` and
      `tests/S3cmdClientTest.sh`/`.bat` following the `AwsCliTest` conventions (keys in the environment, exit codes 0,
      1, 2, 3, the `--other-access-key` Warden mode). They start with today's passing subset. (2026-12-12)
- [x] S01.3 Add boto3 and `@aws-sdk/client-s3` scripts at their current releases with default settings (which send
      CRC checksums and trailers), so S05 and S10 are tested against what consumers actually run. (2026-12-12)
- [x] S01.4 [HUMAN] Agree how ambiguous Amazon S3 behavior is confirmed (a maintainer-owned AWS test bucket, or the
      published reference only). Record observed responses in `tests/s3-reference/` as the expected outputs.
      (maintainer, 2026-12-12: "A real S3 test bucket"; Claude, 2026-12-12: probes, recorded answers, fixes, see the
      table below and the Log)

Acceptance criteria: the baseline runs in CI, every gap has a named ~~skipped~~ case, and the new client scripts pass on
the current build for what PepperX already supports.

**Amazon S3 reference answers (S01.4).** Observed 2026-12-12 against real Amazon S3 in `us-west-1` (objects under a
fresh prefix in the maintainer's bucket; versioned and ACL-disabled probes in temporary buckets, deleted afterwards)
and against a PepperX Memory node built from this branch with `S3.AllowAnonymous` false. The same raw SigV4 requests
go to both. `tests/s3-reference/s3_reference_probe.py` repeats them (opt-in, never in CI; see its header),
`aws-observed.json` holds the Amazon S3 answers, and `accepted-differences.json` lists the open differences with the
item that owns each; the item that fixes one removes its entry. "PepperX" is the answer after this item; "was" marks
a value changed here.

| Probe | Question | Amazon S3 | PepperX | Item |
|---|---|---|---|---|
| DEL-1 | `DeleteObject?versionId=null`, missing key, unversioned bucket | `204`, `x-amz-version-id: null` | same (was `404 NoSuchVersion`) | S03, fixed |
| DEL-2 | `DeleteObject?versionId=null`, existing key, unversioned | `204`, `null` echoed, object gone | same | S03 |
| DEL-3 | Another key's (well-formed) version ID, existing key, unversioned | `204`, the ID echoed, object kept | same (was `404 NoSuchVersion`) | S03, fixed |
| DEL-4 | Another key's version ID, existing key, versioned | `204`, the ID echoed, no marker, object kept | same (was `404 NoSuchVersion`) | S03, fixed |
| DEL-5 | A version ID, missing key, versioned | `204`, the ID echoed, no marker | same (was `404 NoSuchVersion`) | S03, fixed |
| DEL-6 | Malformed version ID (`not-a-version-id`), versioned | `400 InvalidArgument` "Invalid version id specified", `ArgumentName` `versionId` | same (was `404 NoSuchVersion`) | S03, fixed |
| DEL-7 | `versionId=null`, versioned key with no null version | `204`, `null` echoed, nothing removed | same (was `404 NoSuchVersion`) | S03, fixed |
| DEL-8 | `GetObject` of a well-formed version the key does not have | `404 NoSuchVersion` | same | S03 |
| DEL-9 | `GetObject` with a malformed version ID | `400 InvalidArgument` "Invalid version id specified" | same (was `404 NoSuchVersion`) | versioning, fixed |
| DEL-10 | Malformed version ID, unversioned bucket | `400 InvalidArgument`, object kept | same (was `404 NoSuchVersion`) | S03, fixed |
| CHK-1 | `PutObject` with no checksum | returns `x-amz-checksum-crc64nvme`, `x-amz-checksum-type: FULL_OBJECT` | same | S10 |
| CHK-2 | `HeadObject` with `x-amz-checksum-mode: ENABLED` of that object | the CRC64NVME, `FULL_OBJECT` | same | S10 |
| CHK-3 | `x-amz-sdk-checksum-algorithm: CRC32` with no checksum | `400 InvalidRequest` "x-amz-sdk-checksum-algorithm specified, but no corresponding x-amz-checksum-* or x-amz-trailer headers were found." | same | S10 |
| CHK-4 | `aws-chunked` unsigned-trailer body without the trailer `x-amz-trailer` names | `400 MalformedTrailerError` "The request contained trailing data that was not well-formed or did not conform to our published schema.", nothing stored | same (was `400 InvalidRequest`, own message) | S10, L4, fixed |
| CHK-5 | `CopyObject` (no checksum header) of a multipart source with a composite CRC32 | source `COMPOSITE` (`...-2`); copy `FULL_OBJECT` CRC32 of the whole object; `CopyObjectResult` has `ChecksumCRC32` and `ChecksumType` | same (was: source has no composite checksum, copy gets CRC64NVME) | S11, fixed |
| CHK-7 | `aws-chunked` body whose trailer is another checksum than the one `x-amz-trailer` names | `400 MalformedTrailerError`, nothing stored | same (was `400 InvalidRequest`) | S10, fixed |
| CHK-8 | `PutObject` with a wrong `x-amz-checksum-crc32` | `400 BadDigest` "The CRC32 you specified did not match the calculated checksum." (upper case) | same | S10 |
| CHK-6 | `GetObject` with `Range` and `x-amz-checksum-mode: ENABLED` | `206`, no `x-amz-checksum-*` header (a whole read has them) | same (was the whole object's checksum, a regression from merging S02 over S10 that made boto3 and JavaScript v3 ranged reads fail validation) | S10/S02, fixed |
| CND-1 | `GetObject` `If-Modified-Since` one day in the future | `200` (ignored) | same (was `304`) | S12, fixed |
| CND-2 | `If-Match` with the ETag unquoted | `200` | same | S12 |
| CND-3 | `If-Match: W/"etag"` | `200` | same | S12 |
| CND-4 | `If-None-Match` unquoted | `304` | same | S12 |
| CND-5 | `If-None-Match: W/"etag"` | `304` | same | S12 |
| CND-6 | `If-Match` wrong: the `412` body | `PreconditionFailed`, "At least one of the pre-conditions you specified did not hold", `<Condition>If-Match</Condition>` | same | S12 |
| CND-7 | `If-Unmodified-Since` in the past | `412`, `<Condition>If-Unmodified-Since</Condition>` | same | S12 |
| CND-8 | `304` of a versioned object | keeps `x-amz-version-id`, `ETag`, `Last-Modified`; no `Content-Type` | same | S12 |
| CND-9 | `PutObjectTagging`: `Last-Modified` and `ETag` | both unchanged | same | S12 |
| CND-10 | `CopyObject` `x-amz-copy-source-if-modified-since` one day in the future | `200` (ignored) | same (was `412 PreconditionFailed`) | S12, fixed |
| CW-1 | `PutObject` `If-None-Match: *` on an existing key | `412`, `<Condition>If-None-Match</Condition>` | same (was `200`, overwrites) | S13, fixed |
| CW-2 | `PutObject` `If-Match` wrong | `412`, `<Condition>If-Match</Condition>` | same (was `200`) | S13, fixed |
| CW-3 | `PutObject` `If-Match` on a missing key | `404 NoSuchKey` | same (was `200`) | S13, fixed |
| CW-4 | `DeleteObject` `If-Match` wrong (general purpose bucket) | `412`, `<Condition>If-Match</Condition>`, object kept | same (was `204`, deleted) | S13, fixed |
| CW-5 | `DeleteObject` `If-Match` on a missing key | `404 NoSuchKey` | same (was `204`) | S13, fixed |
| CW-6 | `CopyObject` `If-None-Match: *` on an existing destination | `412`, `<Condition>If-None-Match</Condition>`, destination kept | same (was `200`, overwritten) | S13, fixed |
| CW-7 | `CompleteMultipartUpload` `If-None-Match: *` on an existing key | `412`, `<Condition>If-None-Match</Condition>` | same (was `200`) | S13, fixed |
| VH-1 | `CompleteMultipartUpload` `Location`, path-style | `https://s3.us-west-1.amazonaws.com/{bucket}/{key}`, key percent-encoded (`/` as `%2F`) | same form (was `/{bucket}/{key}`) | S17, fixed |
| VH-2 | `Location`, virtual-hosted | `https://{bucket}.s3.us-west-1.amazonaws.com/{key}`, encoded | same form (was `/{key}`) | S17, fixed |
| VH-3 | `NoSuchKey` error body, path-style | `<Key>`, no `<Resource>` | same | S17 |
| VH-4 | `NoSuchKey` error body, virtual-hosted | `<Key>`, no `<Resource>` | same | S17 |
| VH-5 | Host two labels under the base domain (`x.y.{base}`) | `404 NoSuchBucket`, `<BucketName>x.y</BucketName>` | same | S17 |
| MD5-1 | `Content-MD5` not base64 | `400 InvalidDigest` | same | S09 |
| MD5-2 | `Content-MD5` base64 of 15 bytes | `400 InvalidDigest` | same | S09 |
| MD5-3 | Wrong `Content-MD5` | `400 BadDigest` | same | S09 |
| ACL-1 | `x-amz-acl: everyone` (ACLs disabled) | `400 InvalidArgument` | same | S16 |
| ACL-2 | `x-amz-acl: public-read` (ACLs disabled) | `400 AccessControlListNotSupported` | same | S16 |
| ACL-3 | `GetObjectAcl` of a well-formed unknown version | `404 NoSuchVersion` | same | S16 |
| ACL-4 | `GetObjectAcl` of a delete marker | `405 MethodNotAllowed`, `x-amz-delete-marker: true` | same | S16 |
| LB-1 | `ListBuckets` with no parameters | `200`, no `BucketRegion` | same (was `BucketRegion` on every bucket) | S04, fixed |
| LB-2 | `ListBuckets` with `prefix` only | `200`, `BucketRegion` on every bucket, `Prefix` echoed | same | S04 |
| LB-3 | `ListBuckets` with `max-buckets` only | `200`, `BucketRegion` on every bucket | same | S04 |
| LB-4 | `bucket-region` equal to the endpoint's region | `200`, the matching buckets, each with `BucketRegion` | same | S04 |
| LB-5 | `continuation-token` without `max-buckets` | `200`, the rest of the list | same | S04 |
| LB-6 | `bucket-region` naming another valid region (`eu-west-3` at `us-west-1`) | `400 InvalidArgument` "Requests with bucket-region specified must be made to the corresponding regional endpoint" | same (was `200`, empty list) | S04, fixed |
| LB-7 | `bucket-region=not-a-region` | `400 InvalidArgument` "Argument value not-a-region is not a valid AWS Region" | same (was `200`, empty list) | S04, fixed |
| LB-8 | `max-buckets=10001` | `400 InvalidArgument` "Argument max-buckets must be an integer between 1 and 10000" | same | S04 |
| LB-9 | A garbage `continuation-token` | `400 InvalidArgument` "The continuation token provided is incorrect" | same | S04 |
| PRE-1 | SigV4 presigned URL whose scope names `ec2` | `400 AuthorizationQueryParametersError` "Error parsing the X-Amz-Credential parameter; incorrect service "ec2". This endpoint belongs to "s3"." | same (was `403 SignatureDoesNotMatch`) | L4 (8.2.1), fixed |
| PRE-2 | SigV4 presigned URL whose scope date is the day before `X-Amz-Date` | `400 AuthorizationQueryParametersError` "Invalid credential date "<scope>". This date is not the same as X-Amz-Date: "<day>"." | same (was `403 SignatureDoesNotMatch`) | L4 (8.2.1), fixed |
| PRE-3 | `X-Amz-Expires=0` | `403 AccessDenied` "Request has expired" | same (was `400 AuthorizationQueryParametersError`) | L4 (8.2.1), fixed |
| PRE-4 | SigV4 presigned URL plus an `Authorization` header | `400 InvalidArgument` "Only one auth mechanism allowed; ..." | same (was `400 InvalidRequest`) | L4 (8.2.1), fixed |
| PRE-5 | SigV2 presigned URL plus an `Authorization` header | `400 InvalidArgument`, same message | same (was `400 InvalidRequest`) | L4 (8.2.1), fixed |
| PRE-6 | Expired SigV2 presigned URL | `403 AccessDenied` "Request has expired" | same (was "Access denied.") | L4 (8.2.1), fixed |
| PRE-7 | Expired SigV4 presigned URL | `403 AccessDenied` "Request has expired" | same | L4 (8.2.1) |
| MPC-1 | `COMPOSITE` CRC32 Complete without part checksums | `400 InvalidRequest` "The upload was created using a crc32 checksum. The complete request must include the checksum for each part. It was missing for part 1 in the request." | same | S11 |
| MPC-2 | `COMPOSITE` upload completed with `x-amz-checksum-type: FULL_OBJECT` | `400 InvalidRequest` "The upload was created using the COMPOSITE checksum mode. The complete request must use the same checksum mode." | same | S11 |
| MPC-3 | `UploadPart` with SHA256 on a CRC32 upload | `400 InvalidRequest` "Checksum Type mismatch occurred, expected checksum Type: crc32, actual checksum Type: sha256" | same | S11 |
| MPC-4 | Upload with no algorithm, completed | no algorithm header on create; object gets CRC64NVME `FULL_OBJECT` of the whole object | same | S11 |
| MPC-5 | No algorithm, part sent with a CRC32, Complete listing a CRC32 (or the parts' real CRC64NVME) | part answer echoes the CRC32; `ListParts` lists none; Complete `400 InvalidPart` "One or more of the specified parts could not be found.  The part may not have been uploaded, or the specified entity tag may not match the part's entity tag."; listing none completes with CRC64NVME | same (was: listed checksums ignored, `200`) | S11, fixed |
| MPC-6 | `partNumber` read with checksum mode, `COMPOSITE` and `FULL_OBJECT` CRC32 objects | `COMPOSITE`: the part's CRC32 and `x-amz-checksum-type: COMPOSITE`; `FULL_OBJECT`: no checksum, no type | same (was the part's CRC32 and `FULL_OBJECT` for the latter) | S11/S14, fixed |
| MPC-7 | Wrong whole-object CRC32 header on Complete (both types) | `400 BadDigest` "The crc32 you specified did not match the calculated checksum." (lower case) | same (was "CRC32") | S11, fixed |
| MPC-8 | `COMPOSITE` Complete header with and without `-N` | both accepted | same | S11 |
| POST-1 | `eq` on `$key` naming `.../${filename}`, key `.../${filename}` | `403 AccessDenied` "Invalid according to Policy: Policy Condition failed: ..."; the substituted name passes (`204`) | same (was the reverse: conditions saw the field as sent) | S20, fixed |
| POST-2 | `x-amz-credential` that is not five parts | `400 InvalidArgument` "the Credential is mal-formed; expecting "<YOUR-AKID>/YYYYMMDD/REGION/SERVICE/aws4_request"." | same (was `403 AccessDenied`) | S20, fixed |
| POST-3 | `x-amz-date` a day after the scope date | accepted (`204`) | same (Warden refused it with `400 InvalidArgument`) | S20, fixed |
| POST-4 | Form credential scope naming `ec2` | `400 InvalidArgument` "incorrect service "ec2". This endpoint belongs to "s3"." | same (was accepted on the node) | S20, fixed |
| POST-5 | Form without `Content-Type` (file part `text/plain`) | stores `binary/octet-stream` | same (was `application/octet-stream`) | S20, fixed |
| POST-6 | Signed form without a policy | `500 InternalError` | `403 AccessDenied` | S20, accepted |
| POST-7 | `success_action_status` 200, 201, 204, 404 | `200` empty, `201` `PostResponse`, `204`, `404` gives `204`; `ETag` and `Location` on all | same | S20 |
| POST-8 | `success_action_redirect` | `303`, `Location` with `bucket`, `key`, `etag`, empty body | same | S20 |
| POST-9 | File over and under `content-length-range` | `400 EntityTooLarge` "Your proposed upload exceeds the maximum allowed size" with `MaxSizeAllowed`, `ProposedSize`; `400 EntityTooSmall` "Your proposed upload is smaller than the minimum allowed size" with `MinSizeAllowed`, `ProposedSize` | code and message; the size elements only through Warden (node `ProposedSize` from S3Server 8.5.1) | S20, match (L4, S3Server 8.5.1) |
| POST-10 | Unknown operator `sounds-like` | `400 InvalidPolicyDocument` "Invalid Policy: Invalid Condition: unknown operation 'sounds-like'." | same (was "unknown operator") | S20, fixed |
| POST-11 | Object condition with two properties | `400 InvalidPolicyDocument` "Invalid Policy: Invalid Simple-Condition: Simple-Conditions must have exactly one property specified." | same (was `403 AccessDenied`) | S20, fixed |

Not probed, and why: `response-*` overrides on an anonymous request (needs a public bucket, which would change bucket
configuration; the AWS documentation is explicit that they need a signed request); `CopyObject` of a source with no
checksum (every Amazon S3 object written since December 2024 has one, so the case cannot be built); the 2 GiB and
larger behavior (documentation, by instruction).

Log:

- 2026-12-12: S01.1 to S01.3 done; S01.4 waits for the maintainer (nothing was guessed: there is no
  `tests/s3-reference/` yet).
  - **Deviation, S01.1.** A skipped case runs nothing, so it cannot notice that a gap is not what the plan assumes (four
    rows below were not). Each baseline case instead asserts today's behavior and passes, and its display name says
    which item flips it and what Amazon S3 does. When an item changes the behavior, its case fails, and the item
    rewrites the case to assert the new behavior (S26.1 then means "no baseline case left asserting a gap"). The one
    exception is `BaselineS02LargeGetObject`, skipped because it needs a 3 GiB object (S02.6 adds it).
  - **Touchstone cases.** `src/Test.Shared/Suites/S3BaselineCases.cs`, added to `S3ProtocolSuite` so they run on
    Durable and Memory: `BaselineS02LargeGetObject` (skipped), `BaselineS03DeleteMissingKey`, `BaselineS04ListBucketsCap`,
    `BaselineS05UnsignedPayloadTrailer`, `BaselineS05ChunkedTransferEncoding`, `BaselineS08UserMetadata`,
    `BaselineS08ContentHeaders`, `BaselineS09ContentMd5`, `BaselineS10FlexibleChecksums` (also S11),
    `BaselineS12ConditionalReads`, `BaselineS13ConditionalWrites`, `BaselineS14PartNumber`, `BaselineS15IgnoredHeaders`
    (also `x-amz-expected-bucket-owner`), `BaselineS16AclAndOwnership`, `BaselineVersioningProbes` (already done by
    `S3_VERSIONING_PLAN.md`), `BaselineS17PathStyleOnly` (now `BaselineS17VirtualHosted`), `BaselineS18Presigned` (also the SigV2 row, D7),
    `BaselineS19ChunkSignatures`, `BaselineS20PostUpload`, `BaselineS29PostmanWording`. The deferred row has no case.
    `src/Test.Shared/S3RawSigner.cs` is a small independent signer (SigV4 header and query, signed and unsigned
    `aws-chunked` bodies with a trailer, SigV2 header and query) so a case can send exactly what a client sends, or a
    forged chunk; it does not use the Warden signer S00 is moving.
  - **External clients.** `ExternalClientSuite.S3.cs` gains T-EXT-62 (the AWS CLI at its default checksum settings),
    T-EXT-63 (the AWS CLI against the S03, S08, S10, S12 to S16 gaps), T-EXT-64 (boto3), T-EXT-65 (JavaScript v3),
    T-EXT-66 (rclone), and T-EXT-67 (s3cmd), on both targets. `ExternalToolEnum` gains `Rclone` and `S3cmd`;
    `InteropPackages` installs boto3 and the JavaScript SDK into the temp cache like redis-py and ioredis. All of this
    runs in the existing CI console-runner step (Docker, Python, and Node are on the runner); nothing is added to
    `.github/workflows/tests.yaml` (S26.3 owns the stack matrix).
  - **Pins.** `tests/clients.env`: `RCLONE_IMAGE=rclone/rclone:1.76.1`; `S3CMD_IMAGE` is `d3fk/s3cmd` pinned by digest
    (s3cmd 2.4.0; no versioned s3cmd image is published); `BOTO3_VERSION=1.44.23`.
    `tests/aws-sdk-js/package.json` and `package-lock.json` pin `@aws-sdk/client-s3`, `lib-storage`, and
    `s3-request-presigner` 3.1189.0. `clients-lib.sh`/`.bat` know `RCLONE` and `S3CMD`; `clients.sh`/`.bat` run the two
    new scripts.
  - **Scripts.** `tests/boto3/s3_conformance.py` and `tests/aws-sdk-js/s3_conformance.mjs` run at the SDKs' default
    settings with PASS checks (supported today) and GAP checks (today's behavior, labeled with the item that flips
    them; a GAP check that stops holding fails with "behavior changed"). rclone and s3cmd mark their baseline steps
    "(S01 baseline, Sxx flips)". On the machine used here: the AWS CLI 2.38.1 is installed; mc, rclone, s3cmd, and boto3
    are not, so mc, rclone, and s3cmd ran from their pinned images, boto3 from a uv virtual environment, and the
    JavaScript SDK from `npm ci`.
  - **Results** (a Memory node built from this branch on 127.0.0.1:18100 to 18104 with `AllowAnonymous=true`, and one on
    18110 to 18114 with `AllowAnonymous=false`): boto3 25/25 and JavaScript 22/22 on both nodes; `RcloneClientTest.sh`
    18/18 and `S3cmdClientTest.sh` 20/20 on both; `tests/clients.sh` against the anonymous node passes AwsCliTest,
    MinioClientTest, RcloneClientTest, S3cmdClientTest, RestClientTest, and WebsocketClientTest (RedisClientTest's TTL
    step, 99 for 100, and McpClientTest's tool count, 33 for 29, fail the same way without this change). Touchstone:
    see the next entry. The `--other-access-key` Warden mode of the new scripts is written but was not run: no Warden
    tenant credentials were provisioned in this session (S21 runs the through-Warden versions). The `.bat` scripts
    follow `AwsCliTest.bat` step for step but were not run (no Windows host).
  - **Baseline findings: where today's behavior differs from the gap table.**
    1. `STREAMING-UNSIGNED-PAYLOAD-TRAILER` with `AllowAnonymous=false` is not "may be misread": it is refused with
       `403 SignatureDoesNotMatch`. `aws s3 cp` at the AWS CLI's defaults therefore fails against an authenticated
       node (`aws s3api put-object` works, because it signs the payload and sends the CRC64NVME in a header). On an
       anonymous node the same request stores the right bytes. (S05)
    2. **Not in the gap table:** a request body sent with HTTP `Transfer-Encoding: chunked` is not decoded. The node
       never answers (the client times out), and when the client gives up the object is stored with the chunk framing
       as its bytes. `AwsChunkedStream` peels the HTTP chunk layer instead of the `aws-chunked` one. The AWS SDK for
       JavaScript v3 sends a stream `Body` this way (`aws-chunked` with a CRC32 trailer inside HTTP chunking), so on an
       anonymous node it silently stores `3\r\nabc\r\n0\r\nx-amz-checksum-crc32:...` instead of `abc`, and an
       authenticated node drops the connection. Proposed: add to S05 (it probably needs an S3Server change, an L4
       finding), with `BaselineS05ChunkedTransferEncoding` and the JavaScript script's S05 check as its cases.
    3. Presigned URLs on an authenticated node: only Signature Version 4 ones are refused (`403 AccessDenied`).
       Signature Version 2 query presigning is already verified and accepted (a wrong signature is `403`), so S18.2 is
       already true. boto3's `generate_presigned_url` against a custom endpoint makes SigV2 URLs by default, so boto3
       presigned links already work; the AWS CLI's `s3 presign` and the JavaScript presigner make SigV4 and are refused.
    4. The S29 row is out of date: `postman/PepperX.postman_collection.json` already says a node "verifies each
       signature" with `S3.AllowAnonymous` false; nothing says "accepted rather than verified".
    5. Versioning probes work, as `S3_VERSIONING_PLAN.md` says: a never-versioned bucket answers `GetBucketVersioning`
       with an empty configuration and lists objects as version `null`. Only the ACL and ownership halves of S16
       remain (`?acl` and `?ownershipControls` are `501`).
  - **Smaller observations** for the items that pick them up: a malformed `Content-MD5` is accepted, not only a wrong
    one (S09); `ListBuckets` ignores `prefix` as well as `max-buckets` (S04); `partNumber` on `GetObject` answers `200`
    with the whole object, even `partNumber=2` of a single-part object (S14); SSE-C headers are accepted on `GetObject`
    too, and `CreateBucket` accepts `x-amz-bucket-object-lock-enabled: true` and `x-amz-acl: public-read-write` (S15,
    S16); a virtual-hosted request is not refused but read path-style, so `GET /key` with `Host: bucket.domain` is
    `404 NoSuchBucket` naming the key and `GET /` is `ListBuckets` (S17); a browser form `POST` is
    `400 InvalidRequest`, not `501` (S20); boto3 1.44 and the JavaScript SDK over plain HTTP sign each payload and send
    the checksum in a header, so their multipart uploaders work on an authenticated node, and trailers only appear
    with a stream body or over HTTPS, so S05.4 needs the HTTPS (Warden) leg to exercise boto3's trailers;
    `rclone deletefile` of a missing object fails in rclone itself (it looks the object up first), whatever
    `DeleteObject` returns, so S03.4 should use `rclone delete` or the API for its "twice in a row" check; `s3cmd info`
    on a bucket already tolerates the `501` ACL and versioning answers (prints `none`).
  - Node, Warden, REST, storage, dashboards, SDKs, analytics, docs, Postman: no change (test-only item). CHANGELOG: no
    entry, since nothing a consumer sees changed.
- 2026-12-12: Touchstone, `--suite S3Protocol,S3ProtocolMemory,S3Multipart,S3MultipartMemory,S3Versioning,
  S3VersioningMemory,ExternalClient,ExternalClientMemory`: 280 cases, 277 passed, 2 skipped (`BaselineS02LargeGetObject`
  on each target), 1 failed: T-EXT-28 (Durable, `redis-cli --pipe` of 10,000 SETs timed out in Docker), a RESP case
  this item does not touch; its Memory run passed. Every S01 case passed on both targets. The solution builds with 0
  warnings other than the existing NU1903.
- 2026-12-12: S01.4 done; S01 is Done. The maintainer chose "A real S3 test bucket". Every "to confirm under S01.4"
  note in this plan (S03, S10, S12, S13.3, S17) and the questions behind the S09 and S16 answers became probes; the
  table above has each with the Amazon S3 and PepperX answers.
  - **Tooling.** `tests/s3-reference/s3_reference_probe.py` (Python standard library only, its own SigV4 signer)
    sends the same raw requests to Amazon S3 and to a PepperX node and compares normalized answers. Opt-in: nothing
    runs it, CI does not know it, and without `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, and
    `S3_REFERENCE_BUCKET` the `--aws` mode exits 3 (skipped); with only a PepperX endpoint it compares against the
    recorded `aws-observed.json`. Credentials are read from the environment only and never printed or written; the
    recorded file has placeholders for bucket names, keys, version IDs, hosts, and the scheme. In the maintainer's
    bucket it writes and deletes only under `pepperx-s01-<random>/`; versioned and ACL-disabled probes use temporary
    buckets `pepperx-s01-<random>-v` and `-o`, emptied of every version and marker and deleted at the end (checked after
    each run: no bucket and no object, version, marker, or upload left). Terraform (S16.8) was not needed: the probes
    are the SDK-level requests.
- 2026-12-12: S01.4 follow-up for the assumptions written after S01.4 (the S3Server 8.2.1 adoption in L4, S10, S11,
  S20): probes PRE-1 to PRE-7, CHK-7, CHK-8, MPC-1 to MPC-8, and POST-1 to POST-11 were added to
  `s3_reference_probe.py` and recorded against Amazon S3 (`us-west-1`; objects under a fresh prefix in the maintainer's
  bucket, temporary buckets for the rest; after each run the prefix had 0 entries and no temporary bucket was left).
  Each row is in the table above; each assumption is marked confirmed or corrected where it was written. PepperX was
  changed to match on the node and through Warden wherever it differed, except POST-6 (Amazon S3's `500` is a server
  fault, not a contract; PepperX keeps `403`) and the node's POST-9 size elements (S3Server's `Error` has no such
  elements). The offline check (`--pepperx-endpoint` against a Memory node built from this branch with
  `S3.AllowAnonymous` false): 82 probes, 0 failing (2 accepted). `S3Core`, `S3Protocol`, `S3ProtocolMemory`,
  `S3Multipart`, `S3MultipartMemory`, `WardenS3`, `WardenS3EndToEnd` (PostgreSQL): 362 cases, 359 passed, 3 skipped
  (Durable-only, as before), 0 failed; `WardenAuthorization` 15 of 15; `tests/AwsCliTest.sh --strict`: 178 of 178.
  0 warnings apart from NU1903. S3Server findings for a library release: `ErrorCode` lacks `MalformedTrailerError`;
  `Error` lacks `MaxSizeAllowed`, `MinSizeAllowed`, `ProposedSize`; its `InvalidPart` message is not Amazon S3's; its
  SigV4 presign answers `X-Amz-Expires=0` with `400` and does not check the scope's service or date; it does not
  refuse an `Authorization` header with presign parameters; its expired SigV2 message is "Access denied."; it answers a
  malformed POST credential `403 AccessDenied` and accepts a POST credential for another service.
  - **Fixed here (Done items).** (1) S03: `DeleteObject` with a well-formed `versionId` the key does not have is `204`
    echoing it, nothing removed (`S3ProtocolHandler.ObjectDeleteAsync`). (2) S03 and the versioning work: a malformed
    `versionId` (neither `null` nor `VersionIdGenerator.IsValid`) is `400 InvalidArgument` "Invalid version id
    specified" with `ArgumentName` on every operation that takes one (`S3VersioningHandler.RequestedVersionId`); the
    copy-source and `DeleteObjects` version IDs are unchanged. REST keeps its own answers (`404` for an unknown
    version on a REST delete): S03 was S3-only. (3) S17: the `CompleteMultipartUpload` `Location` is an absolute URL
    in the request's style, key percent-encoded; Warden replaces the node's origin with the client's
    (`S3ResponseRewriter.RewriteXml(..., publicOrigin)`, `ReplaceOrigin`, `S3RequestState.PublicOrigin` from the
    gateway's scheme and `Host`). (4) Found while running the SDK scripts: since the S02 merge a ranged `GetObject`
    with `x-amz-checksum-mode: ENABLED` returned the whole object's checksum (boto3 and JavaScript v3 "GetObject with
    Range" failed, and `S3Protocol` `ChecksumHeader`, `ChecksumTrailer`, `ChecksumDefault`, `ChecksumCopy` failed on
    `feature/s3` at 28317442, checked on a clean worktree); probe CHK-6 confirms Amazon S3 returns none, and
    `StreamedObject` now adds it only for a whole read.
  - **Open, listed under their items:** CHK-4 (S10 with L4: `MalformedTrailerError` needs S3Server), CHK-5 (S11),
    CND-1 and CND-10 (S12: a future `If-Modified-Since` is ignored by Amazon S3), CW-1 to CW-7 (S13; answers S13.3:
    supported on general purpose buckets). Each is in `tests/s3-reference/accepted-differences.json` with its item.
  - **Tests.** `S3Protocol.DeleteObjectUnknownVersion` (new, both modes); `SubresourceObjectNotImplemented`,
    `SubresourceSdkRequests`, `S3AccessControlCases`, and `S3Versioning` now use a well-formed unknown ID
    (`0000000000zzzzzzzzzzzzzzzzzzzzzz`) where they mean "unknown", and check that the AWS-shaped
    `3HL4kqtJlcpXroDTDmJ` (malformed for PepperX) is `400`; `VirtualHostedAddressing` checks both absolute `Location`
    forms; `WardenS3.Rewrite` checks the origin replacement; `WardenS3EndToEnd` checks Warden's origin in the path-style
    and virtual-hosted `Location`. External clients: T-EXT-101 (AWS CLI: unknown version twice, malformed version,
    absolute `Location`; both targets); T-EXT-102 and T-EXT-103 unused. `tests/AwsCliTest.sh` and `.bat` gain two
    checks after the S03 deletes. Postman: "Delete a version the key does not have (204)" in the S3 folder.
  - **Results** (private PostgreSQL 17 on 5498): `--suite S3Protocol,S3ProtocolMemory,S3Multipart,S3MultipartMemory,
    S3Versioning,S3VersioningMemory,VersioningProtocol,WardenS3,WardenS3EndToEnd,WardenVersioning --provider
    postgresql`: 294 cases, 292 passed, 2 skipped (`BaselineS02LargeGetObject`), 0 failed. ExternalClient and
    ExternalClientMemory T-EXT-08, T-EXT-101, T-EXT-64, T-EXT-65, and ExternalClient T-EXT-63, T-EXT-66, T-EXT-85,
    T-EXT-86: 12 of 12. `tests/AwsCliTest.sh --strict` against a Memory node with `AllowAnonymous=false`: 140 of 140
    (before the CHK-6 fix). Newman `--folder S3` against an anonymous Memory node: 63 requests, 119 assertions, 0
    failed. The probe script: 45 probes, 34 match, 11 accepted (open items), 0 failing, recorded-answer mode and live
    mode (`--aws` plus the node). The `.bat` script was edited to match, not run (no Windows host). Build: 0 warnings
    apart from NU1903.
  - Docs: `docs/S3_API.md` (virtual-hosted answers, `DeleteObject` paragraph, version IDs, errors table). CHANGELOG
    `Changed` (the three answers) and `Fixed` (ranged checksum). Dashboards, SDKs, REST, WebSockets, MCP, storage,
    analytics, Grafana: no change.

## Phase 1: Correct behavior for the operations PepperX already has

### S02. Streaming `GetObject`

Status: Done · Depends on: L1

- [x] S02.1 Bump the S3Server package to the L1 release. (Claude, 2026-12-12)
- [x] S02.2 `ObjectReadAsync` and `ObjectReadRangeAsync` return an `S3Object` whose `Data` is a stream that owns the
      `ObjectReadHandle` and disposes it when the stream is disposed. No `MemoryStream` for strings. (Claude, 2026-12-12)
- [x] S02.3 Compute the ETag from the stored ETag or MD5 only; an object with neither (pre-MD5 legacy) gets its MD5
      computed and recorded once, in the background, not on the response path. (Claude, 2026-12-12)
- [x] S02.4 Read leases, cache behavior, and analytics byte counts are unchanged; verify a client disconnect mid-body
      releases the lease (`IReadLeaseMethods`). (Claude, 2026-12-12)
- [x] S02.5 Structured values keep returning their rendered envelope (already bounded by `Storage.MaxRenderMembers`).
      (Claude, 2026-12-12)
- [x] S02.6 Tests: a 3 GiB object read whole with peak working set under 256 MiB above baseline; a 6 GiB object with
      `Storage.MaxObjectBytes` raised; ranged reads; disconnect at 50 percent. (Claude, 2026-12-12)
- [x] S02.7 Warden: confirm Switchboard streams the response through (a test with the same 3 GiB object).
      (Claude, 2026-12-12)
- [x] S02.8 Docs: remove the large-object caveat this exposes; `docs/S3_API.md` "Downloading large objects". CHANGELOG
      `Fixed`. (Claude, 2026-12-12)

Acceptance criteria: any object up to `Storage.MaxObjectBytes` is readable with one `GetObject`, directly and through
Warden, with memory independent of object size.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch).
  - **Package bump (S02.1).** S3Server 8.1.2 to 8.1.5 (L1 shipped in 8.1.3; 8.1.4 and 8.1.5 are Watson updates). 8.1.5
    depends on Watson 8.0.4, so the node's direct Watson reference goes 8.0.0 to 8.0.4, and Warden's 8.0.1 to 8.0.4
    (the test process already resolved 8.0.4 for both; production Warden now matches). Not a Watson major for PepperX:
    the node was already on Watson 8 under S3Server 8.1.2 (which itself asked for 7.2.2). No API break; the solution
    builds with 0 warnings other than NU1903.
  - **The S05 chunked-body workaround is still needed with 8.1.5.** S3Server 8.1.5's `S3Context.Dispose` still
    disposes `Http.Request.Data` (8.1.4 only stopped `S3Response.Send` from disposing it), and Watson 8.0.4 still hands
    a `Transfer-Encoding: chunked` body over as the raw connection stream. Checked by disabling each piece in turn:
    without `ConnectionBodyStream`, `S3Protocol.BaselineS05ChunkedTransferEncoding` fails (the chunked PutObject to a
    missing bucket gets no response); without `HttpChunkedRequestStream`, the plain chunked PutObject never completes
    (client timeout). Both stay; comments now say "S3Server 8.1.5". The S3Server fix is proposed in
    `~/Code/S3Server/S3_PEPPERX_PLAN.md` (chunked bodies). The JavaScript SDK scripts pass against a node built from
    this commit: `tests/aws-sdk-js/s3_conformance.mjs` 22 passed, 0 failed; `tests/aws-sdk-js/s3_trailers.mjs` 3
    passed, 0 failed (a stream `Body` sent as `STREAMING-UNSIGNED-PAYLOAD-TRAILER` inside HTTP chunking).
  - **Streaming (S02.2).** New `PepperX.Core.Services.ObjectReadStream`: the payload of an `ObjectReadHandle` as a
    stream that owns the handle. `S3ProtocolHandler` returns it as `S3Object.Data` for `GetObject` whole, ranged, and by
    `versionId` (`StreamedObject`); no `MemoryStream` remains on the string read path. S3Server 8.1.5 disposes the
    response stream synchronously (`Stream.Dispose()`), so `ObjectReadStream.Dispose` waits for the handle's
    asynchronous release (one lease `DELETE` in Durable cluster mode); `DisposeAsync` awaits it. A handle is disposed
    by the handler itself on any exception before the stream exists (structured values, not-found, a failed header).
    Memory mode streams the stored segmented payload directly (no copy).
  - **ETag (S02.3).** The response ETag is `ResolveEtag(Etag, Md5, Sha256)`, the same value `HeadObject` and
    `ListObjects` already used. Deviation, intended: an object with neither ETag nor MD5 (written before migration 4
    added `md5`) used to get its MD5 computed from the buffered bytes on every `GetObject` (so `GetObject` and
    `HeadObject` disagreed); it now answers with its SHA-256, like `HeadObject`, and
    `ObjectReadService.RecordMissingMd5InBackground` computes the MD5 once off the response path (under its own read
    lease, by version ID, only if the extent is still that version's, one backfill per extent at a time) and records it
    through the new `IExtentMethods.RecordMd5Async` (`UPDATE extents SET md5 = @md5 WHERE id = @id AND md5 IS NULL`;
    the default implementation records nothing, which is right for Memory mode, where every extent has an MD5).
    Later reads answer with the MD5. No migration.
  - **Leases, cache, analytics (S02.4).** Unchanged code paths: the lease (or local read lock) is taken by
    `ObjectReadService` as before, renewed by its timer while the body is sent, and released when S3Server disposes
    the stream, which it does on success, on a client disconnect, and on a failed send (L1). A container-cache hit is
    still served from memory; a cacheable full read still hydrates the cache before the handle is returned; ranges and
    objects over `MaxCacheableObjectBytes` stream. Analytics read the response's `Content-Length` after the send, as
    before (`AnalyticsProtocol`, `AnalyticsProtocolMemory` pass).
  - **Structured values (S02.5).** Unchanged: the envelope path (`EnvelopeObject`) is not touched.
  - **Measurements (S02.6).** In-process (node and client in one process, working set sampled every 20 ms after a
    full GC): Durable `GetObject` of 3 GiB +3 MiB, by version ID +0 MiB, 6 GiB (`Storage.MaxObjectBytes` 8 GiB)
    +3 MiB; Memory `GetObject` of 768 MiB +1 MiB, by version ID +1 MiB; through Warden (S02.7, Memory node) 3 GiB
    +9 MiB. The same Memory case on the previous code measured +1,281 MiB, and the Durable 3 GiB case failed with
    `500` (the buffer cannot pass 2 GiB). A standalone Memory node holding a 3 GiB object: RSS 3,309,040 KiB before the
    `GetObject`, peak 3,312,976 KiB during it (+3.8 MiB), 3 GiB sent in 0.83 s.
  - **Tests.** `S3Protocol` (both targets) gains `S3StreamingGetCases`: `BaselineS02LargeGetObject` (flipped: 3 GiB in
    Durable, 768 MiB in Memory, whole and by version ID under a 256 MiB working-set bound, ranges across the 2 GiB mark
    and a suffix range), `S02GetObject6GiB` (Durable; skipped in Memory: objects live in RAM),
    `S02GetObjectDisconnect` (256 MiB, the client drops at 50 percent; Durable: the lease row exists mid-body and is
    gone after the disconnect; both: the object then reads whole and deletes), `S02LegacyObjectEtag` (Durable; skipped
    in Memory). Each case runs on its own node. `WardenS3EndToEnd.LargeGetObject` (S02.7). `ExternalClient`
    `T-EXT-90` (AWSSDK.S3 at its defaults, 2.25 GiB from a stream, whole and a range across 2 GiB) and `T-EXT-91`
    (`aws s3api get-object` of 2.25 GiB in one request), both targets. `tests/AwsCliTest.sh` and `.bat`: a 64 MiB
    `s3api put-object` and single-request `get-object`, whole and ranged (113 passed, 0 failed against a Memory node).
    Each new case was checked to fail on the previous handler (Durable large read `500`, Memory working set +1,281 MiB,
    Durable lease not held during the body). `GeneratedStream` now fills from a pattern table (same bytes, faster) and
    exposes `Pattern(position, count)` for checking large bodies.
  - **Through Warden (S02.7).** Switchboard streams the node's response: Warden's S3 endpoint has no response hook and
    `MaxRequestBodySize = 0`, and `LargeGetObject` reads 3 GiB through it at +9 MiB. No Warden code change.
  - **Docs (S02.8).** `docs/S3_API.md` "Downloading large objects" and "A note on ETags"; CHANGELOG `Fixed` (streaming)
    and `Changed` (dependencies). REST, WebSockets, MCP (REST already streamed), storage format, dashboards, SDKs,
    Grafana, Postman: no change. Nothing here is ambiguous Amazon S3 behavior, so nothing is added to S01.4.
  - **Test results (PostgreSQL 17 on a private port).** `S3Core,S3Protocol,S3ProtocolMemory,S3Multipart,
    S3MultipartMemory,S3Versioning,S3VersioningMemory,WardenS3,WardenS3EndToEnd,AnalyticsProtocol,
    AnalyticsProtocolMemory`: 289 cases, 283 passed, 6 skipped (4 analytics cases that apply to one mode only, and the
    two Durable-only S02 cases on Memory), 0 failed. `T-EXT-90` and `T-EXT-91`, both targets: 4 passed. Full suite
    (every suite, the package bump touches everything): 7,111 cases, 7,040 passed, 67 skipped, 4 failed, none caused by
    this item: `[Memory] T-ANL-57` (BLPOP timing; passes on rerun), `[Memory] T-ANL-91` (Zipf top-keys sampling), and
    `T-EXT-54` on both targets (Newman: the Postman "Write hash" request gets `400`). `T-ANL-91` and `T-EXT-54` fail
    the same way with this item's product code reverted to `682efb4f` (S3Server 8.1.2, Watson 8.0.0), so they predate
    it; they are left for their owners. The solution builds with 0 warnings other than NU1903.

### S03. Idempotent `DeleteObject`

Status: Done · Depends on: S01

- [x] S03.1 `ObjectDeleteAsync` returns normally (S3Server sends `204`) when the key does not exist or has expired.
      A missing bucket stays `404 NoSuchBucket`. (2026-12-12)
- [x] S03.2 Keyspace notifications and analytics: no `del` event for a key that did not exist; the request is recorded
      as a success. (2026-12-12)
- [x] S03.3 Warden: the audit record says the delete succeeded; nothing else changes. (2026-12-12)
- [x] S03.4 Tests: AWSSDK.S3, `aws s3 rm`, `aws s3api delete-object`, rclone ~~`deletefile`~~ `delete` (see the Log),
      twice in a row. (2026-12-12)
- [x] S03.5 Docs: errors table; CHANGELOG `Changed` (a client that relied on `404` sees `204`). (2026-12-12)

Acceptance criteria: deleting a missing key returns `204` on a node and through Warden.

Log:

- 2026-12-12: Done.
  - **Node.** `S3ProtocolHandler.ObjectDeleteAsync` no longer throws `NoSuchKey` when `DeleteWithResultAsync` finds
    nothing; S3Server sends `204` with no `x-amz-version-id` or `x-amz-delete-marker`. `ObjectDeleteService` already
    returned a result instead of throwing, already threw `ContainerNotFoundException` (so `404 NoSuchBucket`) for a
    missing bucket, and already treated an expired key as missing (`liveOnly`). Versioning is unchanged: an `Enabled`
    bucket adds a new delete marker for each delete of a missing key and a `Suspended` one adds (or replaces) the
    `null` marker, both answering `204` with `x-amz-delete-marker: true`, which is what Amazon S3 does; the new tests
    cover all three states.
  - **Notifications and analytics (S03.2).** `DeleteCurrentCoreAsync` publishes `Deleted` only when a row was found or
    a marker was made, so an unversioned delete of a missing or expired key publishes nothing (tested). A versioned
    delete of a missing key still publishes `del` for the marker it adds, as `docs/VERSIONING.md` documents; that is a
    real change of the key's history, so it was kept. The S3 instrumentation now records the request as a success
    (T-ANL-54 checks `ObjectDelete` counts 2 and the only `NoSuchKey` error kind is the `GetObject`).
  - **Warden (S03.3).** No Warden code changed. Warden writes no audit record for a successful object operation (only
    failures, bucket create and delete, and version deletes), so "the audit record says the delete succeeded" holds as
    "no failure is recorded": the new case checks the failure count does not move, that a viewer deleting a missing key
    is still `403 AccessDenied`, and that a bucket the tenant lacks is still `404 NoSuchBucket`.
  - **Tests.** `BaselineS03DeleteMissingKey` rewritten to the Amazon S3 behavior (raw and AWSSDK.S3, twice).
    New `src/Test.Shared/Suites/S3DeleteObjectCases.cs` in `S3Protocol` (both modes): `DeleteObjectIdempotent`
    (never-written, deleted, and expired keys, twice each; no headers or body; missing bucket; notifications; AWSSDK.S3)
    and `DeleteObjectIdempotentVersioned` (`Enabled` and `Suspended`). New
    `Warden/WardenS3DeleteObjectCases.cs` as `WardenS3EndToEnd.DeleteObjectIdempotent`. External clients: T-EXT-08 gains
    `aws s3api delete-object` and `aws s3 rm` twice of an existing and a missing key and the missing-bucket error (the
    S03 check left T-EXT-63); T-EXT-66 adds `rclone delete` after `deletefile`; T-EXT-67's second `s3cmd del` now
    succeeds; boto3 and JavaScript v3 turn their S03 GAP checks into PASS checks (two deletes, each `204`).
    `tests/AwsCliTest`, `RcloneClientTest`, and `S3cmdClientTest` (`.sh` and `.bat`) likewise. Postman: "Delete the
    same object again (idempotent)" after the S3 Cleanup "Delete object" (the Warden collection is S29's).
  - **Deviation, S03.4.** `rclone deletefile` of a missing object fails inside rclone (it looks the object up first,
    S01), so the repeat uses `rclone delete`, which succeeds with nothing to delete without sending `DeleteObject`;
    the API, AWS CLI, boto3, JavaScript, and s3cmd cases are the ones that send `DeleteObject` twice.
  - **Not changed, for a later item.** `DeleteObject?versionId=null` of a missing key in an unversioned bucket, and a
    well-formed version ID the key does not have, are still `404 NoSuchVersion`. Whether Amazon S3 answers `204` there
    needs S01.4's reference; `DeleteObjects` already reports such entries as deleted.
    **Resolved by S01.4 (2026-12-12):** Amazon S3 answers `204` with the version ID echoed in every such case, and
    `400 InvalidArgument` for a malformed version ID; PepperX now does the same (probes DEL-1 to DEL-10).
  - Docs: `docs/S3_API.md` (Objects table, a paragraph under it, errors table). CHANGELOG `Changed`. Dashboards, SDKs,
    REST, WebSockets, MCP, storage, Grafana: no change (S3 only; the operation name is unchanged).
  - Results (private PostgreSQL 17 on 5498): `--suite S3Protocol,S3ProtocolMemory,S3Multipart,S3MultipartMemory,
    S3Versioning,S3VersioningMemory,WardenS3,WardenS3EndToEnd`: 175 cases, 173 passed, 2 skipped
    (`BaselineS02LargeGetObject`), 0 failed. `AnalyticsProtocol,AnalyticsProtocolMemory`: 50, 45 passed, 4 skipped,
    1 failed: T-ANL-71 (Durable, REST container rows after a forced delete, no S3), which passed 3 of 3 reruns.
    ExternalClient and ExternalClientMemory T-EXT-02, 08, 63 to 67: 14 of 14. Scripts against a Memory node with
    `AllowAnonymous=false`: `AwsCliTest.sh` 71 of 72 (the one failure is "Presigned GET", a SigV4 presigned URL an
    authenticated node refuses today, S01 finding 3 and S18), `RcloneClientTest.sh` 19 of 19, `S3cmdClientTest.sh` 20
    of 20; the `.bat` scripts were not run (no Windows host). The solution builds with 0 warnings other than NU1903.

### S04. `ListBuckets` paging and prefix

Status: Done · Depends on: L2

- [x] S04.1 Node: page with the container enumeration (`EnumerationQuery` with a continuation token and a name prefix),
      honoring `max-buckets`, `continuation-token`, `prefix`; a request without `max-buckets` keeps today's
      unpaginated shape but returns every bucket, not the first 1000. (Claude, 2026-12-12)
- [x] S04.2 Warden: Warden answers `ListBuckets` itself from its `containers` table; implement the same parameters
      there, filtered to the buckets the caller may read, with tokens opaque and bound to the tenant. (Claude, 2026-12-12)
- [x] S04.3 `BucketRegion` is `S3.Region` (node) or the first `DataPlane.S3Protocol.Regions` entry (Warden), returned
      only when the request carries a `ListBuckets` argument (S01.4 LB-1). (Claude, 2026-12-12)
- [x] S04.4 Tests: 2,500 buckets, pages of 1,000 and of 7, a prefix, a forged token from another tenant (Warden). (Claude, 2026-12-12)
- [x] S04.5 Docs, Postman (S29), CHANGELOG `Fixed`. (Claude, 2026-12-12)

Acceptance criteria: every bucket is reachable through `ListBuckets` on both surfaces.

Log:

- 2026-12-12: done.
  - **Shared core.** `PepperX.Core/S3/S3BucketListing.cs`: `max-buckets` parsing with S3Server's (Amazon S3's)
    messages, the token codec, and the `bucket-region` match. A token is base64url of a version, a scope, and the last
    bucket name returned; the scope is the tenant ID through Warden and empty on a node, so a token from another tenant
    (or a node's token at Warden, or a `ListObjectsV2` token) is `400 InvalidArgument` "The continuation token provided
    is incorrect", with `ArgumentName` `continuation-token`. Buckets are listed in name order (UTF-8 byte order).
  - **Deviation, S04.1.** ~~a continuation token~~: the enumeration's `ContinuationToken` is an ID keyset that only
    works with creation order, and Amazon S3 lists buckets by name, so the node pages with `KeyAscending` and
    `EnumerationQuery.KeyAfter` (the last name) instead. Container enumeration did not honor `KeyAfter`; it now does in
    both drivers. On PostgreSQL the `KeyAfter` comparison and the name ordering use `COLLATE "C"` so pages cannot skip
    or repeat under a locale collation; REST container listings ordered by name therefore now sort in byte order on
    PostgreSQL too, as they already did in Memory mode (noted in the CHANGELOG). The node code is a new partial,
    `S3ProtocolHandler.ListBuckets.cs`; the main handler only loses the old method.
  - **Warden.** `S3DecisionHandler.ListBucketsAsync` filters the tenant's mappings (already all of them, in name order)
    by `prefix`, the resume name, and the caller's Read permission, then cuts the page, so a token resumes after the
    last bucket that caller saw. A bad `max-buckets` is `400 InvalidArgument` naming the argument (S3Server does this
    on a node; Warden answers `ListBuckets` itself). `S3Xml.ListBuckets` gains `BucketRegion`, `Prefix`, and
    `ContinuationToken` in S3Server's element order (`Owner`, `Buckets`, `Prefix`, `ContinuationToken`); `S3Xml.Error`
    gains `ArgumentName`/`ArgumentValue`.
  - **Assumptions, ~~to confirm~~ confirmed or corrected under S01.4** (probes LB-1 to LB-9, see the follow-up
    below): ~~`BucketRegion` on every bucket of every response, paged or not~~ (corrected: only with an argument);
    ~~a `bucket-region` naming another region lists nothing~~ (corrected: `400 InvalidArgument`); a
    `continuation-token` without `max-buckets` returns the rest of the list (confirmed).
  - **Tests.** `S3ListBucketsCases` (`ListBucketsPaging`: 2,500 buckets, unpaginated, AWSSDK.S3 pages of 1,000 and 7,
    a prefix; `ListBucketsArguments`: bad `max-buckets`, forged, `ListObjectsV2`, and garbage tokens, `bucket-region`,
    element order) in `S3Protocol`; `BaselineS04ListBucketsCap` flipped (1,001 buckets returned, `max-buckets` pages,
    prefix filters). Warden: `WardenS3EndToEnd.ListBucketsPaging` (2,500 rows in the containers table, pages of 1,000
    and 7, prefix, a container-scoped viewer, A's token at B, B's at A, a token forged for B, `bucket-region`,
    `max-buckets` 0 and 10001) and the unit case `WardenS3.ListBucketsCodec`. The S04 GAP checks in
    `tests/boto3/s3_conformance.py` and `tests/aws-sdk-js/s3_conformance.mjs` became PASS checks (two buckets paged one
    at a time with a prefix, `BucketRegion`); `tests/AwsCliTest.sh`/`.bat` page `list-buckets --prefix --page-size 1`
    over two buckets. No new T-EXT case was needed (T-EXT-110..114 unused).
  - **Surfaces.** Docs: `docs/S3_API.md` (Service table, Through Warden). Postman: "List buckets one page
    (max-buckets, prefix)" in the S3 Buckets folder (the Warden collection has no S3 folder yet, S29). CHANGELOG:
    `Fixed`. REST, WebSockets, MCP, dashboards, SDKs, analytics, Grafana: no change (operation name unchanged).
  - **Results** (private PostgreSQL 17 on 5484): `--suite S3Protocol,S3ProtocolMemory,WardenS3,WardenS3EndToEnd
    --provider postgresql`: 289 cases, 286 passed, 3 skipped (the 6 GiB Memory case, the pre-MD5 ETag case, and the
    three-node cluster case, as before), 0 failed. ExternalClient and ExternalClientMemory S3 cases (44 IDs each,
    T-EXT-28 and T-EXT-32 excluded as known flaky): 88 of 88. `tests/AwsCliTest.sh --strict` against a Memory node
    built from this branch with `S3.AllowAnonymous` false (127.0.0.1:18441): 166 of 166. The `.bat` scripts were not
    run (no Windows host). The solution builds with 0 warnings other than NU1903.
- 2026-12-12: follow-up after S01.4. The maintainer checked the S04 assumptions against real Amazon S3 (`us-west-1`
  endpoint, AWS SDK `list_buckets`); the answers are probes LB-1 to LB-9 in the S01.4 table and in
  `tests/s3-reference/aws-observed.json` (entered by hand, marked `observed`; the matching probes are in
  `s3_reference_probe.py`).
  - **Corrected: `BucketRegion`.** Amazon S3 omits it from a `ListBuckets` with no parameters and includes it on every
    bucket when any of `prefix`, `max-buckets`, `continuation-token`, or `bucket-region` is sent (LB-1 to LB-5).
    `S3BucketListing.IsParameterized` decides it for the node (`S3ProtocolHandler.ListBuckets.cs`) and Warden
    (`S3DecisionHandler.ListBucketsAsync`). S3Server 8.2.1 omits `Bucket.BucketRegion` when it is null
    (`ShouldSerializeBucketRegion`), so no S3Server gap.
  - **Corrected: `bucket-region`.** Amazon S3 serves it only at the region's own endpoint: another valid region is
    `400 InvalidArgument` "Requests with bucket-region specified must be made to the corresponding regional endpoint"
    (LB-6) and a name that is not a region is `400 InvalidArgument` "Argument value not-a-region is not a valid AWS
    Region" (LB-7). `S3BucketListing.CheckBucketRegion` accepts `S3.Region` (Warden: any
    `DataPlane.S3Protocol.Regions` entry, though only the first lists buckets, since that is the region they report);
    otherwise a value matching `RegionNamePattern` (`^[a-z]{2}(-[a-z]+)+-\d+$`) gets the first message and anything
    else the second. PepperX keeps no AWS region list, so a well-formed name AWS does not have gets the
    regional-endpoint message (AWS would say it is not a valid region). The error also names `ArgumentName`
    `bucket-region` and `ArgumentValue`, as PepperX's other `InvalidArgument` answers do (not observed).
  - **Confirmed:** a `continuation-token` without `max-buckets` returns the rest (LB-5); `max-buckets=10001` and a
    garbage token are `400 InvalidArgument` with the messages PepperX already sends (LB-8, LB-9).
  - **Tests.** `S3ListBucketsCases`: no `BucketRegion` without arguments, on every paged bucket, prefix only (echoed,
    with regions), `bucket-region` alone, `eu-west-3`, `us-gov-west-1`, `not-a-region`, and `US-WEST-1` refused with
    the two messages, a token alone returning the rest. `WardenS3ListBucketsCases`: the same through Warden (end to
    end), and `CheckBucketRegion`/`IsParameterized` in the codec unit case. Docs: `docs/S3_API.md` (Service table,
    Through Warden); Postman: the "List buckets" description; CHANGELOG `Fixed`.
  - **Results** (private PostgreSQL 17 on 5487): `--suite S3Protocol,S3ProtocolMemory,WardenS3,WardenS3EndToEnd
    --provider postgresql`: 289 cases, 286 passed, 3 skipped (the 6 GiB Memory case, the pre-MD5 ETag case, and the
    three-node cluster case, as before), 0 failed. `tests/s3-reference/s3_reference_probe.py` offline against a Memory
    node built from this branch (`S3.AllowAnonymous` false, `S3.BaseDomains` `s3.localhost`, 127.0.0.1:18472): 54
    probes, 0 failing (LB-1 to LB-9 MATCH; CHK-4 and CHK-5 ACCEPTED as before). The solution builds with 0 warnings
    other than NU1903.

### S05. Current SDK upload modes

Status: Done · Depends on: S00

Current AWS SDKs (boto3 1.36 and later, the JavaScript v3 SDK since early 2025, AWSSDK.S3 v4) send CRC checksums by
default, as trailers over `aws-chunked` bodies.

- [x] S05.1 `RequestPayload` treats every `STREAMING-*` value of `x-amz-content-sha256`
      (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, `-PAYLOAD-TRAILER`, `STREAMING-UNSIGNED-PAYLOAD-TRAILER`,
      `STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD*` refused as SigV4a) as streamed, never as a body S3Server hashed;
      write the table of modes into the code and docs. (Claude, 2026-12-12)
- [x] S05.2 Check `x-amz-decoded-content-length` against the decoded byte count (`400 IncompleteBody` on mismatch).
      (Claude, 2026-12-12)
- [x] S05.3 Strip `aws-chunked` from the stored `Content-Encoding` (S06, S08), as Amazon S3 does. (Claude, 2026-12-12;
      nothing stores `Content-Encoding` yet, so this is the shared rule S08 applies, see the Log)
- [x] S05.4 Tests with each mode, with `AllowAnonymous` `true` and `false`, over HTTP and through Warden over TLS, with
      boto3, JS v3, and AWSSDK.S3 at their defaults (S01.3). (Claude, 2026-12-12)
- [x] S05.5 (added from S01's baseline finding 2) Decode a body sent with HTTP `Transfer-Encoding: chunked` (the JS v3
      SDK's stream `Body`), plain or with `aws-chunked` inside, and answer errors on such requests. (Claude, 2026-12-12)

Acceptance criteria: uploads from the three current SDKs with default settings store byte-identical objects in every
mode and every authentication setting.

Log:

- 2026-12-12: S05.1 to S05.3 done on `feature/s3` (worktree branch); S05.4 done for AWSSDK.S3 4.1.4 and the AWS CLI
  2.38.1, not yet for boto3 and the JavaScript v3 SDK (neither is installed here; S01.3 and S26 own those harnesses).
  The item stays In progress until they run.
- What each client sends at its defaults, captured on the wire: `aws s3 cp` (the CRT transfer client) sends
  `STREAMING-UNSIGNED-PAYLOAD-TRAILER` with a CRC64NVME trailer **over plain HTTP too**, single-part and multipart;
  `aws s3api put-object` sends a SHA-256-signed body with an `x-amz-checksum-crc64nvme` header; AWSSDK.S3 4.1.4 sends
  `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` with a CRC32 trailer and a trailer signature over HTTP **and over
  HTTPS** (~~every SDK sends `STREAMING-UNSIGNED-PAYLOAD-TRAILER` over HTTPS~~: AWSSDK.S3 does only with
  `DisablePayloadSigning`, which it refuses over HTTP). Every trailer ends with an empty line.
- The pre-existing bug S00 found was worse than the buffered path: S3Server 8.1.2 maps only the two signed streaming
  values and `UNSIGNED-PAYLOAD` to their literal payload hashes; for `STREAMING-UNSIGNED-PAYLOAD-TRAILER` it hashes
  the framed body, so with `S3.AllowAnonymous` false every such upload was `403 SignatureDoesNotMatch` before any
  callback ran (reproduced: `aws s3 cp` of a 9 MiB file failed on `UploadPart`, and the raw-signed case in
  `S3Protocol.UploadModesAuthenticated` fails with the fix removed). Fix: `S3UnsignedTrailerAuthenticator`
  (`src/PepperX.Server/Api/S3/`) verifies that one mode from S3Server's `PreRequestHandler`, which runs before its
  signature check, with the shared `PepperX.Core.S3.SigV4` (D4) and the static credential; on success it clears
  `S3Request.Authorization`, `AccessKey`, and `Signature` so S3Server treats the request as anonymous, and
  `Service.IsAnonymousRequestAllowed` admits exactly the contexts it verified (a `ConditionalWeakTable`). Failures
  answer as S3Server does: `403 AccessDenied` for another access key, `403 SignatureDoesNotMatch` for a wrong
  signature. D8 (not yet confirmed) prefers library fixes: the S3Server fix is one line (map the value to
  `V4PayloadHashEnum.IsStreaming`, which AWSSignatureGenerator already has); proposed as an L-item, after which this
  class can go. S18 will hook the same two places (`PreRequestAsync`, `IsAnonymousRequestAllowed`) for presigned
  URLs; merge by adding its check next to this one.
- Shared code in `PepperX.Core.S3`: `S3PayloadModeEnum` and `S3PayloadMode` (the table of modes in its XML docs:
  `Parse`, `IsStreaming`, `IsSupportedStreaming`, `HasTrailer`, `TryParseDecodedContentLength`, header name
  constants). Values are matched exactly, as the signature check does, so a lowercase `streaming-...` is now an unknown
  mode (`400`) where the node used to decode it. `AwsChunkedStream` gains: the trailer read after the terminal chunk
  (`Trailers`, lowercase names, without `x-amz-trailer-signature`, which is `TrailerSignature`), an optional
  `expectedDecodedLength` (`AwsChunkedLengthMismatchException`, a subclass of `AwsChunkedFormatException`, mapped to
  `IncompleteBody`; a long body is refused as soon as it passes the declared length), `DecodedLength`, `IsComplete`,
  the `Completing` hook, and `WithoutAwsChunked(contentEncoding)`. A failed read stays failed on every later read.
  Leniency kept from S00: a body that ends right after the terminal chunk, or after its last trailer field, without
  the final empty line, is accepted.
- Node (`RequestPayload`): the three supported streaming modes are always read from the request stream (never
  S3Server's buffered bytes) and decoded with `x-amz-decoded-content-length` checked when sent (not required: raw
  clients and existing tests omit it); SigV4a streaming is `501 NotImplemented`, another `STREAMING-` value
  `400 InvalidArgument`, a malformed decoded length `400 InvalidArgument`, a malformed trailer `400 InvalidArgument`
  (S3Server has no `MalformedTrailerError` code). A missing trailer that `x-amz-trailer` names is not checked here;
  S10 decides that with the checksum.
- **Hook for S10.** `RequestPayload(ctx)` returns an `AwsChunkedStream` for every streaming mode. S10 sets its
  `Completing` (`Func<AwsChunkedStream, CancellationToken, Task>`) before handing the stream to the write: it runs
  once, after the trailer is parsed and the decoded length checked, before the read that returns 0. S10 hashes the
  decoded bytes as they pass (a wrapper with `S3ChecksumHasher`), and in `Completing` compares with
  `decoder.Trailers["x-amz-checksum-<algorithm>"]` (the name `x-amz-trailer` gives) and throws `S3Exception`
  (`BadDigest`); the exception comes out of the write's read, so the writer never sees the end of the body and
  commits nothing (`S3ErrorMapper.Map` passes an `S3Exception` through). For a header checksum
  (`x-amz-checksum-*`, no trailer) S10 needs its own wrapper, since the body is not `aws-chunked`. S19 has
  `TrailerSignature` and the chunk extensions (parsed and ignored in `ReadChunkSizeAsync`).
- S05.3: no PepperX surface stores or returns `Content-Encoding` today (S06 adds the field, S08 sets it), so there
  was nothing to strip. `AwsChunkedStream.WithoutAwsChunked` is the rule (`aws-chunked, gzip` becomes `gzip`, only
  `aws-chunked` becomes absent); S08 must store `WithoutAwsChunked(Content-Encoding)` for S3 writes.
- Warden: no code change. Its `SigV4.Parse` already accepts the three streaming values and refuses others with
  `400 InvalidArgument`, so SigV4a through Warden is `400`, not the node's `501` (documented). The body is forwarded
  unchanged and the node decodes and checks it.
- Tests: `S3Core` gains `PayloadModes`, `ChunkedTrailer`, `ChunkedDecodedLength`, `ChunkedCompleting`,
  `ContentEncodingWithoutAwsChunked` (no server). `S3Protocol` (Durable and Memory) gains `UploadModesAnonymous`
  (each streaming mode raw, byte for byte with the MD5 ETag; decoded length longer, shorter, and malformed; SigV4a;
  unknown mode; broken trailer; a refused overwrite changes nothing; AWSSDK.S3 at defaults) and
  `UploadModesAuthenticated` (`S3.AllowAnonymous` false: a hand-signed `STREAMING-UNSIGNED-PAYLOAD-TRAILER`
  PutObject and UploadPart, wrong secret, unknown key, a signed header changed after signing, a signed wrong decoded
  length, unsigned; AWSSDK.S3 at defaults). `ExternalClient` (Durable and Memory) gains T-EXT-69 (the AWS CLI at its
  default checksum settings: `s3 cp` single and multipart, `put-object`, against a node with `AllowAnonymous` true and
  one with false) and T-EXT-70 (AWSSDK.S3 at defaults; both renumbered from 68 and 69 at the merge with S09). `WardenS3EndToEnd` gains `UploadModes`: Warden's S3 listener
  over TLS, AWSSDK.S3 at defaults and with `DisablePayloadSigning` (asserts `STREAMING-UNSIGNED-PAYLOAD-TRAILER` was
  sent), each streaming mode hand-signed over TLS, a wrong decoded length (`400 IncompleteBody` from the node), and
  SigV4a (`400`); the node behind Warden runs Memory mode, as every Warden end-to-end case does (Durable is covered by
  `S3Protocol`). `tests/AwsCliTest.sh` and `.bat` gain the default-mode steps; the `.sh` passed against a local node
  with `AllowAnonymous` true (67 of 67) and false (66 of 67: the presigned GET, refused on a node until S18).
- Results: `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`, `S3MultipartMemory`, `S3Versioning`,
  `S3VersioningMemory`, `VersionId` (132 of 132); `WardenS3`, `WardenS3EndToEnd`, `WardenSigningVectors`,
  `WardenVersioning` on SQLite (17 of 17) and on PostgreSQL (17 of 17); `ExternalClient` and `ExternalClientMemory`
  were rerun after the S01 merge (next entry). The solution builds with 0 warnings apart from the existing NU1903 advisories.
- Surfaces: REST, WebSockets, MCP, storage, dashboards, SDKs, analytics, Postman: no change (no new field or
  operation; the S3 folder's requests do not use streaming bodies). CHANGELOG: one `Fixed` entry.
- 2026-12-12 (after merging S01): S01's baseline findings in S05's scope.
  - **Finding 1, HTTP `Transfer-Encoding: chunked` bodies (now S05.5).** Two causes, both handled in PepperX; no
    S3Server change needed, two L-items proposed. (a) Watson 8 (PepperX pins 8.0.0; S3Server 8.1.2 itself wants
    7.2.2) hands a chunked request's `Request.Data` over as the raw connection stream, framing included and with no
    end, and decodes only through `Request.ReadChunk`/`DataAsBytes`. `RequestPayload` read `Data`, so it stored the
    framing and never saw the end of the body (the client timed out). Fix: `HttpChunkedRequestStream`
    (`src/PepperX.Server/Api/S3/`) reads through `ReadChunk` and ends at the zero-length chunk; `RequestPayload` uses
    it whenever `Transfer-Encoding` says `chunked` (S3Server also sets `Request.ChunkedTransfer` for any `STREAMING-`
    `x-amz-content-sha256`, so the header is what is checked), then applies `AwsChunkedStream` on top for a
    streaming mode. A chunked body that ends early is `RequestBodyTruncatedException`, `400 IncompleteBody`.
    (b) Any error on a chunked request got no response at all: S3Server 8.1.2's `RequestHandler` disposes the
    `S3Context` (which disposes `Request.Data`, here the connection stream) before its `catch` sends a callback's
    error. Fix: `PreRequestAsync`, now installed whatever `AllowAnonymous` is, puts a `ConnectionBodyStream` (reads
    pass through, disposal ignored) in front of a chunked request's `Data`. Proposed L-items: S3Server should send
    the error before disposing the context (or not dispose `Request.Data`, which the webserver owns), and could
    expose the de-chunked body as a stream; with both, `ConnectionBodyStream` and `HttpChunkedRequestStream` can go.
    `S3Protocol.BaselineS05ChunkedTransferEncoding` (Durable and Memory) is flipped to assert: plain chunked and
    `aws-chunked` inside chunked store exactly the payload with the MD5 ETag, an `aws-chunked` body cut short inside
    complete HTTP chunking is `400 IncompleteBody`, a chunked PutObject to a missing bucket gets `404 NoSuchBucket`,
    and a signed chunked `STREAMING-UNSIGNED-PAYLOAD-TRAILER` upload works on an authenticated node.
    `tests/aws-sdk-js/s3_conformance.mjs`'s S05 GAP check is flipped to a PASS check (a stream `Body` of 100003
    bytes stores exactly those bytes).
  - **Finding 2** (`STREAMING-UNSIGNED-PAYLOAD-TRAILER` is `403` with authentication on) is what
    `S3UnsignedTrailerAuthenticator` above fixes; `S3Protocol.BaselineS05UnsignedPayloadTrailer` is flipped to
    assert it is stored on an authenticated node too.
  - **Finding 3** (boto3 and the JS SDK send header checksums over plain HTTP; boto3 needs a seekable body there, so
    no setting forces a trailer). New `tests/boto3/s3_trailers.py` and `tests/aws-sdk-js/s3_trailers.mjs` upload
    single-part and multipart, read back byte for byte, and with `--expect-trailer` require a trailer mode. New
    `WardenS3EndToEnd.UploadModesSdks` runs both over Warden's TLS listener (CA via `AWS_CA_BUNDLE` and
    `NODE_EXTRA_CA_CERTS`): both send `STREAMING-UNSIGNED-PAYLOAD-TRAILER` there, to an authenticated tenant. The JS
    SDK's stream `Body` sends a trailer over plain HTTP too. `InteropPackages.AwsSdkJsAsync` now copies every
    `.mjs` script.
  - Also run by hand against a local node with `AllowAnonymous` false: `s3_conformance.mjs` (22 of 22) and
    `s3_conformance.py` (25 of 25); `T-EXT-64` and `T-EXT-65` run them against the anonymous ExternalClient node.
  - Results after the merge, on a private PostgreSQL 17 (the shared one on 5433 was out of connections):
    `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`, `S3MultipartMemory`, `S3Versioning`,
    `S3VersioningMemory`, `VersionId`, `WardenS3`, `WardenS3EndToEnd`, `WardenSigningVectors`, `WardenVersioning`
    (188 passed, 2 skipped, 0 failed); the four Warden suites on PostgreSQL (18 of 18); `ExternalClient` and
    `ExternalClientMemory` 136 of 138: every S3 case passes (T-EXT-64 to T-EXT-69 included); T-EXT-28 and T-EXT-32
    (`redis-cli --pipe` and `redis-benchmark` in Docker against the RESP listener, which S05 does not touch) time out,
    and still did when rerun alone, on a host shared with several other test runs. 0 build warnings apart from NU1903.
- 2026-12-12: on S3Server 8.2.x `HttpChunkedRequestStream`, `ConnectionBodyStream`, and `S3UnsignedTrailerAuthenticator` are removed; S3Server de-chunks the body and verifies `STREAMING-UNSIGNED-PAYLOAD-TRAILER` (L4 Log).
- 2026-12-12 (L4, S3Server 8.3.3): `S3ServerSettings.RejectChunkedTransferEncoding` (Amazon S3's `501` for a plain
  `Transfer-Encoding: chunked` upload) is left off, so the plain chunked PutObject this item accepts keeps working
  (`BaselineS05ChunkedTransferEncoding`).

## Phase 2: Object metadata

### S06. Per-object storage model

Status: Done · Depends on: none · Decisions: D2, D9

New fields on an object (strings only, D9):

| Field | Type | Source |
|---|---|---|
| `UserMetadata` | dictionary, keys lowercase | `x-amz-meta-*` (other than the reserved `pepperx-*` keys) |
| `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl`, `ExpiresHeader` | string | the request headers of the same name (`Expires` stored verbatim) |
| `ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType` | enum, string, enum (`FullObject`, `Composite`) | S10, S11 |
| `PartSizes`, `PartChecksums` | lists | a completed multipart upload (S11, S14) |

- [x] S06.1 `ObjectMetadata`, `ExtentHeader` (optional JSON properties; confirm an older node reading a newer header
      ignores them and record it in the Log), `BackupObjectRecord`, and the multipart upload model gain the fields.
      (claude, 2026-12-12)
- [x] S06.2 Postgres ~~migration 8~~ migration 9 in `PostgresqlMigrations.cs`: columns on `extents` for the scalar fields, a child table
      `extent_user_metadata (extent_id, container_id, meta_key, meta_value)` like `extent_tags`, a child table
      `extent_parts (extent_id, part_number, size_bytes, checksum)`, and the matching columns on the multipart tables.
      (claude, 2026-12-12)
- [x] S06.3 Memory driver: the same fields, counted in `Storage.Memory.MaxMemoryBytes`. (claude, 2026-12-12)
- [x] S06.4 Write paths keep the fields: `ObjectWriteService` (including metadata-only updates and tag updates), copy
      (S3 `CopyObject`, RESP `COPY`, REST copy), multipart completion, rename (`RENAME`, which must carry them), backups
      and restore, `rehydrate` from extent headers, cache entries. (claude, 2026-12-12)
- [x] S06.5 Limits: user metadata is at most 2 KB (sum of UTF-8 key and value bytes, as Amazon S3 counts it), exposed as
      `Storage.MaxUserMetadataBytes` (default 2048, maximum 8192). (claude, 2026-12-12)
- [x] S06.6 Tests: round trip through every path in S06.4 in both modes; rehydrate rebuilds the fields; restore of a
      backup taken before ~~migration 8~~ migration 9 gives empty fields. (claude, 2026-12-12)

Acceptance criteria: the fields survive write, copy, rename, backup and restore, rehydrate, and node restart, in both
modes, and an object written before the migration reads with empty fields.

Log:

- 2026-12-12 (claude): ~~migration 8~~ is migration 9 ("Object attributes"). Migration 8 is object versioning and
  shipped in 0.3.0, so it is not edited. It adds the eight scalar columns to `extents`, the child tables
  `extent_user_metadata` and `extent_parts` (both cascade with the extent row), the scalar columns and a child table
  `multipart_upload_user_metadata` for multipart uploads (a child table, not jsonb, per the no-catch-all-JSON
  convention), and `multipart_parts.checksum`. It is additive: a row written before it reads with empty fields.
- The fields live in one `ObjectAttributes` class (`PepperX.Core.Models`), held by `Extent.Attributes`,
  `ExtentHeader.Attributes`, `BackupObjectRecord.Attributes`, `MultipartUpload.Attributes`, and
  `ObjectMetadata.Attributes`. Null means none, so an object without them costs one reference in Memory mode.
  `ObjectMetadata` also exposes them as flat JSON properties (`UserMetadata`, `ContentDisposition`, ...,
  `ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType`, `PartCount`), each omitted when unset; the part lists are not
  in its JSON. `MultipartPart.Checksum` holds a part's checksum for S11.
- Older nodes: `ExtentHeader` and `BackupObjectRecord` are read with the default serializer, which skips unknown
  properties. Confirmed by `ObjectAttributes/HeaderJson` (a header with an unknown property reads; a header or backup
  record without `Attributes` reads as none). A 0.3.0 node reading a 0.4.0 extent file therefore ignores the fields.
- Validation (`ObjectAttributesRules.Normalize`, called by `ObjectWriteService.WriteAsync` before the body is read):
  user metadata names are lowercased and must be HTTP token characters, two names that differ only by case are
  refused, the `pepperx-` prefix is reserved (D5), values may not hold control characters other than tab, an empty
  content header is unset, content headers are at most 8 KB each, a checksum value needs an algorithm (the type
  defaults to `FullObject`), `Composite` needs a part layout, at most 10,000 parts, and a part layout must sum to the
  object's size. Too much user metadata throws `UserMetadataTooLargeException` (an `ObjectTooLargeException`), which
  S08 maps to `400 MetadataTooLarge`; the rest throw `ArgumentException`.
- Copy rules: engine `RENAME`, `MOVE`, and `COPY` rewrite the same bytes, so they keep every field and a multipart
  ETag. An in-place change of the bytes (`APPEND`, `SETRANGE`, `INCR`, ...) keeps user metadata and content headers,
  as labels and tags are kept, and drops the checksum, the part layout, and the multipart ETag
  (`ObjectAttributes.ForChangedPayload`). S3 `CopyObject` and a version restore write a single-part object (S14.5):
  user metadata, content headers, and a `FullObject` checksum carry; the part layout and a `Composite` checksum do not
  (`ForSinglePartCopy`). `CopyObject` with `REPLACE` keeps only a `FullObject` checksum (`ForMetadataReplace`); S08
  adds the request's own fields. There is no REST copy endpoint other than version restore. Metadata-only and tag
  updates (current or noncurrent), version promotion, and the cache keep the fields untouched.
- Follow-up (Memory mode, matches labels and tags today): the Memory engine swaps a string in place when the entry
  was engine-written and the container is unversioned, for `SET` as well as `APPEND`, so user metadata and content
  headers stay (as labels and tags do); in a versioned Memory container the write makes a new entry and they are
  dropped, as labels and tags are. Durable mode carries them on in-place changes (`APPEND`, `INCR`, ...) in both cases and
  starts a `SET` with none. Only an object copied
  or renamed by the engine from an S3 object can hit this, since only S3 sets the fields.
- Each version keeps its own fields (they live on the extent row and in its file header), so noncurrent versions,
  version reads, promotion, backups with `IncludeVersions`, and rehydrate all carry them.
- Multipart: `InitiateAsync` takes the user metadata, content headers, and the checksum algorithm and type (no value,
  no parts). `CompleteAsync` stores them on the object with `PartSizes`, and `PartChecksums` when every part has one.
  The object's checksum value is left to S11.
- Listings (`EnumerateAsync`) return user metadata and content headers but not the part layout; single-object reads,
  version reads, and backups load the layout. Leased reads (cluster mode) take the fields from the extent file header.
- Memory accounting: `ObjectAttributes.AccountedBytes` is added to an entry's base bytes. An in-place change that drops
  the checksum keeps that small charge until the entry is replaced (noted in `MemoryEngineCore.SwapValue`).
- Settings: `Storage.MaxUserMetadataBytes` (`PEPPERX_MAX_USER_METADATA_BYTES`), added to the docker and bench config
  files and `docs/OPERATIONS.md`.
- Tests: `ObjectAttributesSuite` (`ObjectAttributes`, `ObjectAttributesMemory`).
- Product checklist: the storage model only; the protocol surfaces are S07 and S08. Dashboard: no change. SDKs: no
  change. Warden: no change. Postman: no change. S3 surface: `CopyObject` carries the source's fields (there is no
  way to set them over S3 until S08).

### S07. The new fields over REST, WebSockets, and MCP

Status: Done · Depends on: S06 · Decision: D5

- [x] S07.1 REST raw `PUT`: read `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`,
      `Expires`, and user metadata from `x-pepperx-user-<name>` headers. [HUMAN] confirm the prefix (alternative:
      accept `x-amz-meta-*` on REST too). (claude, 2026-12-12; implemented with `x-pepperx-user-`, the prefix this
      task names; the maintainer confirmed it on 2026-12-12, see the Log)
- [x] S07.2 REST JSON `PUT`: `UserMetadata`, `ContentDisposition`, `ContentEncoding`, `ContentLanguage`, `CacheControl`,
      ~~`Expires`~~ `ExpiresHeader`. (claude, 2026-12-12)
- [x] S07.3 REST `GET` and `HEAD` return the content headers and `x-pepperx-user-*`; the object metadata route returns
      every new field, including `Checksum` and `PartCount`. (claude, 2026-12-12)
- [x] S07.4 WebSockets and MCP: the object metadata responses and the write operations and tools gain the same fields.
      (claude, 2026-12-12)
- [x] S07.5 OpenAPI (`ObjectRoutes.cs` descriptions and parameters), the dashboard API Explorer picks them up.
      (claude, 2026-12-12)
- [x] S07.6 Tests: written over S3, read over REST, WebSockets, MCP, and the reverse. (claude, 2026-12-12; the S3 half
      is an S3 `CopyObject` until S08 lands, see the Log)

Acceptance criteria: every field S3 can set can be set and read on the other HTTP surfaces.

Log:

- 2026-12-12 (claude): **Prefix (S07.1 [HUMAN], open).** Implemented as the task names it: `x-pepperx-user-<name>` on a
  raw REST `PUT` and on `GET` and `HEAD` (`Constants.UserMetadataHeaderPrefix`). `x-amz-meta-*` is not read on REST.
  The maintainer has not confirmed the prefix yet; changing it later is a rename of one constant plus docs, tests, and
  Postman.
- **`ExpiresHeader`, not `Expires`, in JSON.** ~~`Expires`~~ The JSON field is `ExpiresHeader` on every protocol (REST
  `POST /object`, WebSocket `ObjectWrite`, MCP `expiresHeader`), the name object metadata already returns (S06), so a
  write and a read use one name and it cannot be confused with `ExpiresUtc` (the object's own expiry). The raw `PUT`
  header is `Expires`.
- **Where it lives.** `PepperX.Server.Api.ObjectAttributeFields` reads the fields from raw headers, a
  `WriteObjectRequest`, or MCP arguments, refuses them on a structured value, and writes the REST response headers.
  `WriteObjectRequest` (shared by REST and WebSockets) and `McpToolArgs` gained the six fields. Validation is S06's
  `ObjectAttributesRules.Normalize` in `ObjectWriteService.WriteAsync`, so every surface refuses the same things.
- **Errors.** Reserved (`pepperx-`), malformed, or case-colliding names, control characters, and a content header over
  8 KB are `400 BadRequest` (the `ArgumentException` mapping). User metadata over `Storage.MaxUserMetadataBytes` is
  `413 TooLarge` on REST and WebSockets (`UserMetadataTooLargeException` is an `ObjectTooLargeException`) and a tool
  error on MCP; S3 maps it to `400 MetadataTooLarge` (S08).
- **D9 on these surfaces.** A structured write (raw envelope `PUT`, JSON `Value`, WebSocket, MCP) carrying any of the
  fields is `400 BadRequest` naming the field, checked before anything is written. Note for clients: a browser with
  developer tools' "Disable cache" sends `Cache-Control: no-cache` on every request, which a raw envelope `PUT` then
  ~~refuses~~ ignores (see the 2026-12-12 regression entry below) and a raw string `PUT` stores (Amazon S3 stores it
  the same way).
- **Reads.** REST `GET` and `HEAD` of a string send the content headers and one `x-pepperx-user-<name>` per entry (of
  the version read). The metadata route, WebSocket `ObjectReadMetadata`, and MCP `pepperx_object_read_metadata` return
  the S06 `ObjectMetadata` JSON, which already carried every field (`UserMetadata`, the content headers,
  `ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType`, `PartCount`, each omitted when unset); the task's `Checksum`
  is `ChecksumValue` with its algorithm and type. WebSocket `ObjectRead` and MCP `pepperx_object_read` of a string add
  `UserMetadata` and the content header fields. Listings carry user metadata and content headers (S06).
- **CORS.** The node's fixed `Access-Control-Expose-Headers` list cannot name per-object headers, so a string read
  or head adds one more `Access-Control-Expose-Headers` naming the `x-pepperx-user-*`, `Content-Disposition`, and
  `Content-Encoding` headers it sent (the others are CORS-safelisted). Browsers merge the two; Warden's
  `CorsPolicy.ReplaceForwarded` merges the node's exposed list into its own, so it works through Warden too.
- **Not settable outside S3: the checksum and the part layout.** They describe bytes as an S3 upload sent them, so
  REST, WebSockets, and MCP read them only. S10.6 adds the REST-computed CRC64NVME. The metadata update route keeps
  the fields and cannot change them (as in Amazon S3, where only a new write or a copy does).
- **S06 follow-up, resolved: `SET` is a new value in both modes.** Durable `SET`, `MSET`, and `BITOP` (destination)
  write a fresh row with no labels, tags, metadata object, or attributes (`WriteStringAsync` with no `carryFrom`).
  Memory mode swapped an engine-written string in place in an unversioned container and kept the user metadata and
  content headers. Decision: match Durable. `MemoryStringHelpers.Store` takes `newValue`, passed by `SET`, `MSET`, and
  `BITOP`, and drops the attributes after the swap; in-place changes (`APPEND`, `SETRANGE`, `INCR`, `SETBIT`, ...)
  still keep user metadata and content headers in both modes. The dropped fields' small accounted charge stays until
  the entry is replaced, as `SwapValue` already documents. Remaining divergence, not S07's: Memory `SET` over such a
  string still keeps its labels and tags, which Durable `SET` drops; recorded for a later item.
- **Tests.** `ObjectAttributesProtocolSuite` (`ObjectAttributesProtocol`, `ObjectAttributesProtocolMemory`, 9 cases
  each): raw and JSON writes, `GET`, `HEAD`, metadata, listings, refusals with nothing committed, per-version reads
  and restore, metadata updates keeping the fields, WebSocket and MCP write and read, written over REST and copied
  over S3 (`CopyObject`) then read over REST, WebSockets, and MCP, and the OpenAPI and MCP schemas.
  `ObjectAttributes/EngineCopyRename` gained the `SET` and `MSET` cases (it failed in Memory mode before the fix).
  Written over S3 itself (`PutObject` with `x-amz-meta-*`) and read back over S3 need S08; S08's tests cover that half.
- Product checklist: REST, WebSockets, MCP, OpenAPI (the dashboard API Explorer reads `/openapi.json`, so it shows the
  new headers and fields with no dashboard change). Docs: `REST_API.md` (new "Object attributes" section),
  `WEBSOCKETS_API.md`, `MCP_API.md`. Postman: three REST requests with tests. Storage: `SET` fix above. Node
  dashboard: no change (S23). SDKs: no change (S24). Warden: no change (the REST headers and JSON fields pass through;
  no new route or scope). S3 surface: no change (S08). Through Warden: not added, since Warden forwards REST headers
  and bodies unchanged and adds no rule for them.
- 2026-12-12: maintainer confirmed the REST user-metadata prefix `x-pepperx-user-<name>` (S07.1)
- 2026-12-12 (claude): **Regression fixed: `Cache-Control` on a structured raw `PUT`.** D9 as first implemented
  refused a raw envelope `PUT` carrying `Cache-Control`, which Postman, Newman, and browsers send on every request
  (`no-cache`), so `T-EXT-54` (the Newman run of the Postman collection) failed 176 requests in both modes. Maintainer's
  direction: on REST, the `Cache-Control` and `Expires` request headers are client request directives, so for a
  structured value they are ignored (neither refused nor stored); `Pragma` was never read. User metadata,
  `Content-Disposition`, `Content-Encoding`, and `Content-Language` are still refused (D9), strings still store
  `Cache-Control` and `Expires`, and the JSON `CacheControl` and `ExpiresHeader` fields (REST `POST`, WebSockets,
  MCP) are still refused for a structured value. `ObjectAttributeFields.WithoutRequestDirectives`; test
  `ObjectAttributesProtocol/RestStructuredRequestDirectives`; `REST_API.md`, OpenAPI descriptions, CHANGELOG. With the
  REST fix alone `T-EXT-54` still failed 9 requests: the collection's S3 structured `PutObject` requests (S08's D9
  check) get the same ambient header, so the S3 structured refusal (`S3ObjectHeaders.FirstAttributeHeader`, used by
  `PutObject` and a structured `CopyObject` `REPLACE`) ignores `Cache-Control` and `Expires` the same way; test in
  `S3ObjectHeadersCases` (D9 refusals); `S3_API.md`.

### S08. S3 user metadata, content headers, and `response-*` overrides

Status: Done · Depends on: S06

- [x] S08.1 `PutObject` and `CreateMultipartUpload` store `x-amz-meta-*` and the content headers. The reserved keys
      (`pepperx-ttl-seconds`, `pepperx-expires-utc`, `pepperx-no-expiry`) keep their expiry meaning and are not stored;
      `pepperx-value-type` and `pepperx-expires-utc` stay output-only. (claude, 2026-12-12)
- [x] S08.2 `GetObject` and `HeadObject` return them, user metadata as lowercase `x-amz-meta-*`. A value that is not
      US-ASCII is returned as the client sent it (SDKs encode with RFC 2047); document it. (claude, 2026-12-12)
- [x] S08.3 `CopyObject`: `COPY` keeps the source's user metadata and content headers; `REPLACE` takes them from the
      request (completing the existing directive handling). (claude, 2026-12-12)
- [x] S08.4 `response-content-type`, `-content-language`, `-expires`, `-cache-control`, `-content-disposition`,
      `-content-encoding` override the response headers on `GetObject`. Amazon S3 allows them only on signed requests:
      on a node with `AllowAnonymous=true` they are honored unsigned (the node does not distinguish); through Warden
      every request is signed. (claude, 2026-12-12)
- [x] S08.5 Over 2 KB: `400 MetadataTooLarge`. A structured-value write with any of these: `400 InvalidArgument` (D9). (claude, 2026-12-12)
- [x] S08.6 Warden: forward the headers; `x-amz-meta-*` must be signed like every `x-amz-*` header (existing rule). (claude, 2026-12-12)
- [x] S08.7 Tests: rclone `--metadata` mtime round trip, s3cmd `--preserve`, a presigned download with
      `ResponseContentDisposition`, `aws s3 cp --content-encoding gzip --cache-control`. (claude, 2026-12-12)

Acceptance criteria: rclone and s3cmd preserve mtime and attributes across a round trip, and a presigned link downloads
with the requested file name.

Log:

- 2026-12-12 (claude): Done. Node: `S3ObjectHeaders` (`src/PepperX.Server/Api/S3/`) reads `x-amz-meta-*` and
  `Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Expires` into `ObjectAttributes`
  and writes them back on responses; `S3ResponseOverrides` parses and applies the six `response-*` parameters.
  `S3ProtocolHandler` checks the request's attributes with `ObjectWriteService.NormalizeAttributes` before the body
  is read (so a refusal writes nothing and carries the rule's message), passes them to `WriteAsync` and
  `MultipartUploadService.InitiateAsync`, and for `CopyObject` `REPLACE` puts them on top of
  `ObjectAttributes.ForMetadataReplace` (the kept `FullObject` checksum). `COPY` stays `ForSinglePartCopy` (S06).
  The overrides are applied by wrappers around the `Object.Read`, `Object.ReadRange`, and `Object.Exists` callbacks,
  so every read path (current, ranged, by version, structured) gets them; stored headers are added where the expiry
  header already was. `S3ErrorMapper` maps `UserMetadataTooLargeException` to `400 MetadataTooLarge`.
- Decisions made here: `x-amz-meta-pepperx-value-type` on a write is ignored rather than refused (a client that
  copies the metadata it read back, as `aws s3 cp` between buckets can, must not fail); any other unknown `pepperx-`
  name is `400 InvalidArgument` (S06's reserved prefix). `response-*` overrides apply to `HeadObject` too, as in
  Amazon S3. A control character in an override is `400 InvalidArgument` (no header splitting). A stored value that is
  not printable US-ASCII is returned RFC 2047 encoded (`=?UTF-8?B?...?=`), as Amazon S3 does; a value the SDK sent
  already encoded is ASCII and comes back as sent.
- Overlap with S05.3: `aws-chunked` is removed from the stored `Content-Encoding` here (in `S3ObjectHeaders`),
  because without it every SDK streaming upload would have stored and returned `Content-Encoding: aws-chunked`. S05
  can treat S05.3 as done by S08 or move the rule; nothing else depends on where it lives.
- D9: a structured `PutObject` (envelope content type) or a `CopyObject` `REPLACE` of a structured source that
  carries any of the headers is `400 InvalidArgument`; the message and `ArgumentName` name the header.
- Warden (S08.6): the headers already passed through Switchboard (request and response, `Content-Encoding: gzip`
  included); the existing rule refuses an unsigned `x-amz-meta-*` header (`403 AccessDenied`, tested). Added:
  `S3DecisionHandler` exposes `Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`,
  `Expires`, and the name of every `x-amz-meta-*` header on a forwarded response (CORS has no prefix wildcard), and a
  preflight that names no headers allows the content headers.
- S01 baseline flipped (merged `feature/s3` first): `BaselineS08UserMetadata`, `BaselineS08ContentHeaders`, the S08
  checks in `T-EXT-63`, `T-EXT-66` (rclone keeps mtime, and a download gets it back), `T-EXT-67` (s3cmd keeps
  `s3cmd-attrs`), `tests/RcloneClientTest.*`, `tests/S3cmdClientTest.*`, and the boto3 and AWS SDK for JavaScript
  conformance scripts (now checks, with a presigned and a `GetObject` `ResponseContentDisposition`).
- Tests: `S3ObjectHeadersCases` in `S3Protocol` and `S3ProtocolMemory` (round trip with raw-header checks, multipart,
  COPY and REPLACE and self-copy, versions and copy from a version, overrides on GET, ranged GET, HEAD, and a
  presigned URL, limits and D9); `WardenS3EndToEnd/ObjectHeaders`; `T-EXT-71` (aws CLI; `T-EXT-S08` before the merge); `tests/AwsCliTest.sh` and
  `.bat` section "user metadata and content headers (S08)". Results: see the item's commit report; `AwsCliTest.sh`
  (67 of 67), `RcloneClientTest.sh` (18 of 18), and `S3cmdClientTest.sh` (20 of 20) pass against a Memory node.
  The `.bat` files were not run (no Windows host). Suites: `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`, `S3MultipartMemory`, `S3Versioning`, `S3VersioningMemory`, `ObjectAttributes`, `ObjectAttributesMemory` pass (failures seen only with "53300: too many clients" from parallel runs, each passing on rerun); `WardenS3`, `WardenS3EndToEnd`, `WardenSigningVectors`, `WardenVersioning` (SQLite, 17 of 17) and `WardenS3`, `WardenS3EndToEnd`, `WardenVersioning` (`--provider postgresql`, 16 of 16); the S3 cases of `ExternalClient` and `ExternalClientMemory` (aws, boto3, AWS SDK for JavaScript, rclone, s3cmd) pass.
- Seen once, not reproduced in three reruns: `S3Protocol/AllowAnonymousFalse` (Durable) answered 500 InternalError
  in one run of several suites together. Not related to the headers (it passed alone and in later combined runs).
- Product checklist: Node and Warden as above. REST, WebSockets, MCP: S07 (the fields are the same object fields).
  Storage: no change (S06). Node and Warden dashboards: no change (S23, S22). SDKs: no change (S24; the S3 SDKs work
  unchanged). Analytics: no new operation names or statuses. Docs: `docs/S3_API.md` (new section "User metadata and
  content headers", the overrides, errors, Warden CORS). CHANGELOG: one Added entry. Postman: left to S29.

## Phase 3: Integrity

### S09. `Content-MD5` verification

Status: Done · Depends on: S00

- [x] S09.1 On `PutObject`, `UploadPart`, `DeleteObjects`, `PutObjectTagging`, and `PutBucketTagging`: a malformed
      `Content-MD5` is `400 InvalidDigest`; a mismatch is `400 BadDigest`, detected as the body streams and checked
      before commit. (Claude, 2026-12-12)
- [x] S09.2 `ObjectWriteService` and `MultipartUploadService` gain an expected-digest check at the commit point, so a
      mismatch leaves no extent and no staged part. (Claude, 2026-12-12)
- [x] S09.3 Warden: `Content-MD5` added to the CORS allowed headers list it already carries; forward unchanged.
      (Claude, 2026-12-12)
- [x] S09.4 Tests: correct, wrong, malformed, on a 100 MiB streamed upload, in both modes. (Claude, 2026-12-12)

Acceptance criteria: a corrupted upload with `Content-MD5` is refused and leaves nothing behind.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch). Shared types, in `PepperX.Core.S3` and `PepperX.Core.Exceptions`:
  - `ContentMd5`: `HeaderName`, `DigestLength`, `Parse` (null for no header; anything but standard base64 of 16
    bytes after trimming, the empty string included, throws `InvalidContentDigestException`), `Compute`, `Verify`,
    `VerifyHex` (both throw `ContentDigestMismatchException`).
  - `ContentMd5Stream`: a read-only pass-through that hashes as it is read and throws `ContentDigestMismatchException`
    from the read that reaches the end (and from any read after it). Every storage path (Disk object and part
    writes, Memory buffering, the structured envelope reader) reads to a zero-length read before it publishes, so a
    mismatch aborts the write before commit with no second pass and no buffering.
  - `InvalidContentDigestException` and `ContentDigestMismatchException` (both `PepperXException`, 400), mapped in
    `S3ErrorMapper` to `InvalidDigest` and `BadDigest`.
- S09.2: `ObjectWriteService.WriteAsync` and `MultipartUploadService.UploadPartAsync` take a trailing optional
  `byte[]? expectedMd5`. Both wrap the payload in `ContentMd5Stream`, then compare the digest the driver recorded
  with `VerifyHex` before the extent row or part row is written. For a part the stream check is what matters: the
  Disk driver moves the staged file over the part's fixed location before the service sees its MD5, so the throw
  inside the driver's copy (into a private temporary) is what keeps a part already staged under that number intact.
  REST, WebSockets, and MCP do not pass a digest (no change there; a REST `Content-MD5` is a possible follow-up).
- S09.1, deviation (scope widened, as the maintainer asked): verified on every S3 operation with a body, not only the
  five listed. `PutObject` (string, `aws-chunked` where the digest is of the decoded payload, and structured where it
  is of the envelope bytes sent) and `UploadPart` stream through the services. `DeleteObjects`, `PutObjectTagging`,
  `PutBucketTagging`, `PutBucketVersioning`, `PutBucketLifecycleConfiguration`, `CompleteMultipartUpload`, and
  `CreateBucket` are XML bodies that S3Server parses (or `S3VersioningHandler` reads) after the authenticated request
  handler, so `S3ContentMd5.VerifyBeforeOperationAsync` (new, `src/PepperX.Server/Api/S3/`) reads the body there
  (`ReadBodyAsync`, which Watson caches for S3Server's later `DataAsString`), decodes `aws-chunked` framing if
  present, and compares before the operation runs. A malformed header is refused there too, before any body is read,
  for those operations and for `PutObject` and `UploadPart`. A request without a body ignores the header.
- Shared-file edits kept small for merging: `S3ProtocolHandler` gets one call in `AuthenticatedRequestAsync`, a
  wrapper method, the digest passed to the two services (and wrapped around the structured path), and one term in
  `RequestPayload` (`S3ContentMd5.IsBodyBuffered(ctx) ||`), because once the body is read for the check, the
  lifecycle and versioning handlers must take it from `DataAsBytes` rather than the spent request stream.
  `RefuseUnsupported` returns null for a request without a query string, so `S3ContentMd5` resolves the operation
  itself in that case (`PutObject`, `CreateBucket`). `AwsChunkedStream` is unchanged.
- S09.3: Warden needed no code change. `S3DecisionHandler` already lists `Content-MD5` in its preflight allowed
  headers, and forwards the header and the body (including the buffered `DeleteObjects` body) unchanged.
  `WardenS3EndToEnd.ContentMd5` proves both: the node refuses through Warden exactly as it does directly.
- Analytics: `PutObject` and `UploadPart` refusals go through the instrumented callbacks and are recorded with the
  error code. A refusal of an XML-body operation happens in the authenticated request handler, before the callback,
  so it is recorded the way an unsupported subresource is (by request type, no series). No new operation names, no
  Grafana change (S25).
- Tests: `S3Protocol` gains `ContentMd5Core` (parsing, the known RFC 1321 vector, the stream whole and trickled, sync
  and async), `ContentMd5PutObject`, `ContentMd5Multipart`, `ContentMd5Documents`, `ContentMd5Large` (100 MiB raw,
  wrong then right), and `ContentMd5Sdk` (AWSSDK.S3 `MD5Digest` on `PutObject` streaming and single-chunk and on
  `UploadPart`, against an anonymous node and one with `S3.AllowAnonymous` false), each in Durable and Memory mode
  (`S3ProtocolMemory`). `WardenS3EndToEnd.ContentMd5` (new class `WardenS3ContentMd5Cases`). `ExternalClient` and
  `ExternalClientMemory` gain `T-EXT-68` (renumbered from 62, which S01 took) (AWS CLI `--content-md5` on `put-object`, `upload-part`,
  `put-object-tagging`, `put-bucket-tagging`, `put-bucket-versioning`; the CLI has no `--content-md5` for
  `delete-objects` or the lifecycle PUT). `tests/AwsCliTest.sh` and `.bat` gain a Content-MD5 section; the `.sh` ran
  69 of 69 against a Memory node built from this branch; the `.bat` was not run (no Windows host).
- Merged `feature/s3` after S01 and S06: S06 added `attributes` to `ObjectWriteService.WriteAsync`, so `expectedMd5`
  follows it and the S3 handler passes it by name. S01's `BaselineS09ContentMd5` is flipped to Amazon S3's answers:
  a wrong digest is `400 BadDigest`, and malformed values (not base64, base64 of 15 and of 17 bytes, hexadecimal) are
  `400 InvalidDigest`, nothing stored, the right digest accepted.
- Results on the merged tree (PostgreSQL on a private instance, the shared one being at its connection limit):
  `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`, `S3MultipartMemory`, `S3Versioning`,
  `S3VersioningMemory`, `VersionId` 173 passed, 2 skipped (S01's 2 GiB case), 0 failed; `WardenS3`, `WardenS3EndToEnd`,
  `WardenSigningVectors`, `WardenVersioning`, `S3Core` on SQLite 26 of 26; `WardenS3`, `WardenS3EndToEnd`,
  `WardenVersioning` with `--provider postgresql` 16 of 16; the AWS CLI external cases (`T-EXT-01` to `09`, `57`,
  `59`, `60`, `62`, `63`, `68`) 15 of 15 in each mode. The solution builds with 0 warnings apart from NU1903. Not run in
  full: the rest of `ExternalClient` (`T-EXT-28`, redis-cli `--pipe`, times out on Durable independently of S3).
- Surfaces: REST, WebSockets, MCP, storage, both dashboards, SDKs, Postman (S29), README, Docker Hub pages: no change.
  `docs/S3_API.md` gains a Content-MD5 section, two Errors rows, a lifecycle note, and a Warden CORS note. CHANGELOG:
  one `Added` entry.

### S10. Flexible checksums on single-request uploads

Status: Done · Depends on: S00, S05, S06 · Decision: D6

- [x] S10.1 Read the checksum from `x-amz-checksum-<algorithm>` or from the trailer named by `x-amz-trailer`
      (decoded by the chunk decoder), and the algorithm from `x-amz-sdk-checksum-algorithm`. Compute it while
      streaming; a mismatch is `400 BadDigest` with Amazon S3's message ("The CRC32 you specified did not match the
      calculated checksum."), before commit. (Claude, 2026-12-12)
- [x] S10.2 With no checksum sent, compute CRC64NVME (D6, `S3.DefaultChecksumAlgorithm`). (Claude, 2026-12-12)
- [x] S10.3 Store the algorithm, value, and `FULL_OBJECT` type (S06). `PutObject` returns `x-amz-checksum-<algorithm>`
      and `x-amz-checksum-type`. (Claude, 2026-12-12)
- [x] S10.4 `GetObject` and `HeadObject` with `x-amz-checksum-mode: ENABLED` return the stored checksum for a whole-object
      read; a ranged read returns none, as Amazon S3 does. (Claude, 2026-12-12)
- [x] S10.5 `CopyObject` with `x-amz-checksum-algorithm` computes a new checksum of that algorithm; without it, copies the
      source's checksum. (Claude, 2026-12-12)
- [x] S10.6 REST (S07): the checksum appears in object metadata (done, tested); a REST write computes CRC64NVME too, so
      every object has one regardless of protocol. [HUMAN] confirm the REST default. ~~Not done: D6 covers S3 uploads
      only, and this task is marked [HUMAN], so a REST write still stores no checksum (see the Log).~~ Maintainer chose
      REST parity on 2026-12-12; done, with WebSockets and MCP too (see the Log). (Claude, 2026-12-12)
- [x] S10.7 Warden: trailers are not covered by the seed signature but by the trailer signature (S19); confirm the
      `x-amz-trailer` header is signed. (Claude, 2026-12-12)
- [x] S10.8 Tests: each of the five algorithms in header and trailer form, wrong values, the three SDKs' defaults with
      response validation on. (Claude, 2026-12-12)

Acceptance criteria: the three SDKs at default settings upload and download with checksum validation enabled, and a
wrong checksum is refused with nothing committed.

Log:

- 2026-12-12: S10.1 to S10.5, S10.7, and S10.8 done on `feature/s3` (worktree branch). S10.6's REST default waits for
  the maintainer; everything S3 needs is in.
  - **Shared code (`PepperX.Core.S3`, D4).** `S3PayloadChecksum` is one upload's checksum request: `FromHeader`
    (checks the value's form before the body is read), `FromTrailer` (reads `AwsChunkedStream.Trailers` when the body
    ends), or `Compute` (nothing to compare: the D6 default and `CopyObject`). Its `Wrap` returns `S3ChecksumStream`, a
    pass-through modeled on S09's `ContentMd5Stream`: it hashes with `S3ChecksumHasher` as the driver reads and, on the
    read that reaches the end, compares and throws `ChecksumMismatchException` (`BadDigest`, Amazon S3's message) or
    `InvalidChecksumException` (`InvalidRequest`: a malformed or missing trailer); a read after a refused end refuses
    again. `S3ChecksumAlgorithm` gains `ToStored` and `FromStored` (the S06 model enum). The S05 `Completing` hook was
    not needed: the decoder fills `Trailers` before its own read returns 0, which is the read the wrapper acts on.
  - **Commit path.** `ObjectWriteService.WriteAsync` takes a trailing `S3PayloadChecksum? checksum`. The wrapper's
    completion stamps the algorithm, value, and `FullObject` on the extent header; both storage drivers read the whole
    payload before they write the header (Disk stages it to a temporary file first, Memory buffers it), so the value
    reaches the header, the extent row, versions, backups, and rehydration with no second pass, and a mismatch aborts
    the write before anything is published.
  - **Node (`S3FlexibleChecksum`, new).** `FromRequest` picks the header, the trailer (any `x-amz-checksum-*` name in
    `x-amz-trailer`; other trailer names are ignored), or the default, and refuses with `400 InvalidRequest`: two
    checksums (Amazon S3's "Expecting a single x-amz-checksum- header..."), a malformed value ("Value for
    x-amz-checksum-crc32 header is invalid."), an `x-amz-sdk-checksum-algorithm` that names no algorithm, another
    one, or one with no value sent, and a checksum trailer on a body that is not `aws-chunked`. `PutObject` returns
    `x-amz-checksum-<algorithm>` and `x-amz-checksum-type: FULL_OBJECT`; `GetObject` (current and `versionId`, whole
    only) and `HeadObject` add them with `x-amz-checksum-mode: ENABLED`. `CopyObject` keeps a full-object checksum
    (COPY and REPLACE), computes the `x-amz-checksum-algorithm` one, and otherwise computes the source's composite
    algorithm or the default; `CopyObjectResult` carries `ChecksumXXX` and `ChecksumType` (S3Server 8.1.2 has the
    fields). `S3ErrorMapper` maps the two exceptions with their messages.
  - **Setting.** `S3.DefaultChecksumAlgorithm` (`S3ChecksumAlgorithmEnum`, `Crc64Nvme` default, `None`; anything else
    throws), `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM` (`CRC64NVME` or `None`), added to the three Docker settings files.
  - **Structured values, deviation from D9's wording.** D9 says a structured `PutObject` that carries a checksum fails
    with `400 InvalidArgument`. Every current SDK sends a checksum by default, so that would refuse every SDK write of
    an envelope. Instead the checksum is verified against the envelope bytes sent (`BadDigest` on a mismatch, nothing
    created) and not stored or returned, and no default is computed; D9's point (no stored checksum describing bytes
    that do not exist) holds. Maintainer to confirm.
  - **S10.6, not done ([HUMAN]).** The checksum appears in REST, WebSocket, and MCP metadata (S07;
    `S3Protocol.ChecksumDefault` checks the REST fields). Whether a REST write also computes CRC64NVME is the open
    question; D6 is worded for S3 uploads, so REST writes store none, and an S3 `CopyObject` of such an object computes
    one. Adding it is a one-line `S3PayloadChecksum.Compute` on the REST write path once decided.
  - **S10.7.** Warden's `SigV4.Parse` refuses any `x-amz-*` header not in `SignedHeaders` (`403 AccessDenied`), so
    `x-amz-trailer`, `x-amz-sdk-checksum-algorithm`, `x-amz-checksum-mode`, and the `x-amz-checksum-*` values are
    covered by the seed signature (`WardenS3EndToEnd.Checksums` sends an unsigned `x-amz-checksum-crc32`: 403). The
    trailer's value is covered only by `x-amz-trailer-signature`, which nobody verifies until S19. Warden's CORS
    preflight default now lists the checksum request headers and the exposed list adds the five checksum headers and
    `x-amz-checksum-type`.
  - **Assumptions to confirm under S01.4:** a named checksum trailer the body lacks is `400 InvalidRequest` (Amazon S3
    may answer `MalformedTrailerError` or `IncompleteBody`; S3Server has neither code); `x-amz-sdk-checksum-algorithm`
    with no checksum is `InvalidRequest` with the message from the AWS documentation; `PutObject` returns the default
    CRC64NVME it computed; `CopyObject` of a source with a composite checksum computes a full-object checksum of the
    same algorithm, and of a source with none computes CRC64NVME.
    **Checked under S01.4 (2026-12-12):** confirmed: the `x-amz-sdk-checksum-algorithm` answer and message (CHK-3),
    the default CRC64NVME (CHK-1, CHK-2), and the composite-to-full-object copy (CHK-5, observed on Amazon S3; PepperX
    cannot store a composite source until S11). Not confirmed: a named trailer the body lacks is
    `400 MalformedTrailerError` "The request contained trailing data that was not well-formed or did not conform to our
    published schema." on Amazon S3 (CHK-4), not `InvalidRequest`. **Open for S10 (with L4):** S3Server 8.1.5 has no
    `MalformedTrailerError` in `ErrorCode`, and the missing trailer is found inside the `Object.Write` callback, where
    `S3CodedException` cannot be used; the fix is an `ErrorCode` value (or a string code on `Error`) in S3Server, then
    mapping the "trailer named by x-amz-trailer is missing" case of `InvalidChecksumException` to it. "Source with none"
    cannot be built on Amazon S3 (every object since December 2024 has a checksum).
    **Fixed (2026-12-12, S01.4 follow-up):** a `PutObject` or `UploadPart` with `x-amz-trailer` runs in the
    authenticated request handler, so the missing (CHK-4) or substituted (CHK-7) trailer is `400 MalformedTrailerError`
    with Amazon S3's message and stores nothing. A wrong `PutObject` checksum's message names the algorithm in upper
    case (CHK-8), as PepperX already did.
  - **Tests.** `S3Protocol` (both modes) gains `S3ChecksumCases`: `ChecksumCore` (every algorithm from a header and a
    trailer, whole and trickled, sync and async; mismatch message; malformed and missing values; `FromRequest`
    refusals; the setting, its validation, and the environment override), `ChecksumHeader` and `ChecksumTrailer` (the
    five algorithms over HTTP: stored, returned by `PutObject`, `HeadObject`, `GetObject` with the mode and not without
    it or for a range; wrong `BadDigest` leaving the object as it was; malformed, doubled, conflicting `InvalidRequest`;
    `Content-MD5` with a checksum), `ChecksumDefault` (plain, `aws-chunked`, empty; REST metadata; a node with `None`),
    `ChecksumCopy`, `ChecksumStructured`, and `ChecksumSdk` (AWSSDK.S3 4.1.4 at its defaults, streaming and not, and with
    each `ChecksumAlgorithm`, validating downloads, anonymous and with `S3.AllowAnonymous` false). S01's
    `BaselineS10FlexibleChecksums` is flipped to Amazon S3's answers, and `BaselineS05UnsignedPayloadTrailer` sends a
    real CRC32. `WardenS3EndToEnd.Checksums` (new, `WardenS3ChecksumCases`). `ExternalClient` `T-EXT-80` (AWS CLI: each
    `--checksum-algorithm`, given values including `--checksum-crc32-c` and `--checksum-crc64-nvme`, the mode on
    `head-object` and `get-object`, wrong and malformed values, `s3 cp` at defaults, `copy-object` with and without
    `--checksum-algorithm`); `T-EXT-63`'s S10 check flipped. `tests/boto3/s3_conformance.py` and
    `tests/aws-sdk-js/s3_conformance.mjs` turn their S10 GAP checks into PASS checks; both `s3_trailers` scripts now
    require the `PutObject` checksum and read it back with `ChecksumMode` (the SDKs validate). `tests/AwsCliTest.sh`
    and `.bat` gain a flexible checksums section. `S3UploadModeCases.SignedStreamingAsync` named a CRC64NVME trailer
    on every mode, including `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` with no trailer, which S10 now refuses; it names one
    only for the `-TRAILER` modes.
  - Results (private PostgreSQL 17 on 5496): `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`,
    `S3MultipartMemory`, `S3Versioning`, `S3VersioningMemory`, `ObjectAttributes`, `ObjectAttributesMemory`,
    `ObjectAttributesProtocol`, `ObjectAttributesProtocolMemory`, `ProtocolParity`, `Settings`: 293 cases, 286 passed,
    7 skipped (S01's 2 GiB case and the Memory-mode backup and restart cases), 0 failed. `WardenS3`, `WardenS3EndToEnd`
    with `--provider postgresql`: 17 of 17 (including `UploadModesSdks`, which runs both `s3_trailers` scripts over TLS
    with `--expect-trailer`). `ExternalClient` and `ExternalClientMemory` `T-EXT-01` to `09`, `57`, `59`, `60`, `62`
    to `74`, `80`: 52 of 52 (after fixing `T-EXT-80`'s CLI option spelling). Against a Memory node with
    `S3.AllowAnonymous` false (ports 18320 to 18325): `tests/AwsCliTest.sh --strict` 121 of 121; boto3 1.44.23
    `s3_trailers.py` 2 of 2 and `s3_conformance.py` 25 of 25; JavaScript v3 `s3_trailers.mjs` 3 of 3 and
    `s3_conformance.mjs` 22 of 22. The `.bat` scripts were not run (no Windows host). The solution builds with 0
    warnings other than NU1903.
  - Surfaces: node and Warden as above; REST, WebSockets, MCP: no change (S07 already returns the fields); storage: no
    schema change (S06's columns); dashboards, SDKs, Grafana, Postman: no change (S23, S24, S25, S29). Docs:
    `docs/S3_API.md` (a Flexible checksums section, the setting, Upload modes, Content-MD5, Errors, Through Warden),
    `docs/OPERATIONS.md` (the environment variable). CHANGELOG: `Added` and `Changed`.
- 2026-12-12: S10.6 done; S10 Done. The maintainer chose REST parity: a REST write computes and stores CRC64NVME
  like an S3 `PutObject`. The maintainer also confirmed D9's checksum exception (verified, not stored, on a structured
  S3 write).
  - **Setting: one, not a new protocol-neutral one.** D6 names `S3.DefaultChecksumAlgorithm` as the switch for "the
    node computes and stores CRC64NVME", and S10.6's aim is that "every object has one regardless of protocol", which
    one switch guarantees and two could break. So `S3.DefaultChecksumAlgorithm` (and
    `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM`) governs every protocol; `None` turns the default off everywhere. Its
    documentation (settings class, `docs/S3_API.md`, `docs/OPERATIONS.md`) says so.
  - **Code.** `ObjectWriteService.DefaultChecksum()` returns `S3PayloadChecksum.Compute(Crc64Nvme)` (a new one per
    write) or null for `None`. The REST raw `PUT` (streamed and chunked) and JSON `POST` string paths pass it to
    `WriteAsync`, the same single-pass hashing S3 uses, so the value reaches the extent header, versions, backups, and
    rehydration with no second read.
  - **WebSockets and MCP: done too.** `ObjectWrite` and `pepperx_object_write` share `ObjectWriteService.WriteAsync`
    with REST, so for protocol parity (D5) their string writes pass `DefaultChecksum()` as well. RESP (`SET` and the
    other string commands) and the command interface do not go through that write path and are unchanged: a RESP
    string still has no stored checksum (S3 `CopyObject` of one computes it, as before). Multipart completion (REST and
    S3) stays S11's.
  - **Structured values (D9).** No checksum on any protocol: structured writes go through `DataTypeService`, not
    `WriteAsync`, and S3's structured `PutObject` already passes `None`.
  - **Docs.** `docs/REST_API.md` (metadata fields, the object attributes table), `docs/S3_API.md` (setting row,
    Flexible checksums), `docs/WEBSOCKETS_API.md`, `docs/MCP_API.md`, `docs/OPERATIONS.md`; OpenAPI descriptions of the
    two write routes; Postman "Read object attributes in metadata" checks the CRC64NVME. CHANGELOG: `Changed`.
  - Tests: `ObjectAttributesProtocol` (both modes) `DefaultChecksum` (new: REST raw, REST JSON, empty, WebSocket, MCP
    writes store the CRC64NVME S3 `HeadObject` returns with checksum mode; a structured REST write has none; a node
    with `None` stores none); `RestRawWrite` flipped (the metadata now carries the checksum). Results are in the S12
    Log entry of the same date (one run covered both).
- 2026-12-12 (L4, S3Server 8.3.3): CHK-4 and CHK-7 no longer need the authenticated-request path: an upload naming a
  trailer is an ordinary `Object.Write` or `Object.UploadPart` callback, and `MalformedTrailerException` maps to
  `ErrorCode.MalformedTrailerError` (both probes still match).

### S11. Multipart checksums

Status: Done · Depends on: S10, S14

- [x] S11.1 `CreateMultipartUpload` records `x-amz-checksum-algorithm` and `x-amz-checksum-type` (`COMPOSITE` or
      `FULL_OBJECT`; `FULL_OBJECT` only for the CRC algorithms, as Amazon S3 allows) and returns them.
      (Claude, 2026-12-12)
- [x] S11.2 `UploadPart` and `UploadPartCopy` verify and store each part's checksum and return it; `ListParts` returns it.
      (Claude, 2026-12-12)
- [x] S11.3 `CompleteMultipartUpload` checks each `<ChecksumXXX>` in the body against the stored part checksum
      (`400 InvalidPart` on mismatch) and computes the object checksum: composite as the checksum of the concatenated
      binary part checksums plus `-N`, full-object by CRC combination. (Claude, 2026-12-12)
- [x] S11.4 `GetObject` and `HeadObject` with `partNumber` and checksum mode return the part's checksum (S14).
      (Claude, 2026-12-12)
- [x] S11.5 Tests with AWSSDK.S3 `TransferUtility`, boto3 `upload_file`, the JS v3 `Upload` helper, and `aws s3 cp` of
      a 200 MiB file, each at default checksum settings and with SHA256 forced. (Claude, 2026-12-12)

Acceptance criteria: the four multipart uploaders above complete and validate checksums on download.

Log:

- 2026-12-12 (recorded by S01.4): expected outputs from Amazon S3 (probe CHK-5): a multipart upload with
  `x-amz-checksum-algorithm: CRC32` reads back with `x-amz-checksum-type: COMPOSITE` and a CRC32 ending `-{parts}`;
  `CopyObject` of it with no checksum header gives a `FULL_OBJECT` CRC32 of the whole object, and `CopyObjectResult`
  carries `ChecksumCRC32` and `ChecksumType`. Remove CHK-5 from `tests/s3-reference/accepted-differences.json` when
  this item lands.
- 2026-12-12 (Claude): S11.1 to S11.5 done; S11 Done. CHK-5 now matches and is removed from
  `tests/s3-reference/accepted-differences.json`.
  - **Rules.** `FULL_OBJECT` is allowed for CRC32, CRC32C, and CRC64NVME, and `COMPOSITE` for every algorithm except
    CRC64NVME. Without a type, CRC64NVME gets `FULL_OBJECT` and the others `COMPOSITE` (`S3MultipartChecksum` in
    PepperX.Core). A disallowed pair is `400 InvalidRequest` "The FULL_OBJECT checksum type cannot be used with the
    sha256 checksum algorithm.". So is a type without an algorithm, or a malformed algorithm or type value.
  - **Parts.** If the upload has an algorithm, `UploadPart` verifies the sent checksum (header or trailer, through
    `S3FlexibleChecksum` as in S10) or computes one, then stores and returns it. A checksum of another algorithm is
    `400 InvalidRequest` "Checksum Type mismatch occurred, expected checksum Type: crc32, actual checksum Type:
    sha256". A mismatch is `BadDigest`, and the part already staged under that number is kept. `UploadPartCopy`
    computes the checksum over the copied bytes, stores it, and returns it in `CopyPartResult`.
  - **Completion.** Each listed `Checksum<ALG>` is compared with the stored value, and a mismatch is
    `400 InvalidPart`. A `COMPOSITE` upload that omits a part's checksum is `400 InvalidRequest`; a `FULL_OBJECT` upload
    may omit them. The object checksum is computed before the parts are claimed:
    - `COMPOSITE` is base64(alg(concatenated binary part checksums)) with `-N` appended.
    - `FULL_OBJECT` combines the part CRCs with zlib's `crc32_combine` method, generalized to any reflected polynomial
      (CRC32 `0xEDB88320`, CRC32C `0x82F63B78`, CRC64NVME `0x9A6C9329AC4BC9B5`). It costs O(log n) per part and does
      not read the data again.

    The combined value is also passed to the write as an expected checksum, so the assembled bytes are verified as they
    stream. If they differ, the upload is reopened and the answer is `BadDigest`; it cannot happen unless storage
    corrupts a part. An `x-amz-checksum-<alg>` header on Complete is checked against the object checksum (with or
    without `-N`), and a differing value is `BadDigest`. `x-amz-checksum-type` must name the upload's type, and a header
    of another algorithm is `InvalidRequest`. Every refusal leaves the upload open.
  - **Correctness of the combine.** `S3Protocol.MultipartChecksumCore` checks combined values against AWSSDK.Core's
    own CRC32, CRC32C, and CRC64NVME (`CryptoUtilFactory.CryptoInstance`, a separate implementation) over 12 random
    splits per algorithm, with empty and 1-byte parts. It also checks associativity at terabyte lengths. Three clients
    validated whole downloads of combined values: AWSSDK.S3 (all three CRCs), the JavaScript v3 SDK (all three CRCs),
    and boto3 (CRC32 compared with `zlib.crc32`). boto3 1.44.23 has no CRC32C or CRC64NVME without `awscrt`.
  - **S3Server 8.2.1 gaps.** Its `CompleteMultipartUpload`, `CompleteMultipartUploadResult`, `ListPartsResult`, and
    `Part` models have no CRC64NVME or `ChecksumType`, and `ChecksumAlgorithmEnum` has no CRC64NVME. So
    `CompleteMultipartUpload` and `ListParts` are answered from the authenticated-request hook
    (`S3ProtocolHandler.Multipart.cs`): the request XML is parsed with `XDocument`, and the response is S3Server's
    serialized result with the checksum elements added. The S3Server callbacks for these two operations are no longer
    set. Conditional writes (S13), Location and version headers, and analytics names are unchanged.
  - **Without an algorithm (D6).** The object gets CRC64NVME `FULL_OBJECT`, computed as the parts are assembled, or the
    whole-object checksum the Complete request names, verified the same way. Part checksums that are sent are
    verified but not stored, and those listed on Complete are ignored. A multipart upload completed over REST gets
    the same default; until now neither path stored a checksum (S10.6 left this to S11).
  - **S11.4.** A part read with checksum mode reports `PartChecksums[N-1]` in the object's algorithm and
    `x-amz-checksum-type` set to the object's type (S14's Log has a note).
  - **Assumptions to confirm under S01.4.** The `InvalidRequest` messages for a missing part checksum ("The upload was
    created using a crc32 checksum. The complete request must include the checksum for each part. It was missing for
    part N in the request."), for a type mismatch on Complete, and for another part algorithm. The lenient handling of
    an upload without an algorithm, including the CRC64NVME default on its completion (CHK-1 shows only the
    single-part default). `x-amz-checksum-type` on a part read. A whole-object header on Complete being `BadDigest`
    rather than `InvalidRequest`. Whether a `COMPOSITE` Complete header must carry `-N`.
    **Checked under S01.4 (2026-12-12):** confirmed: the three `InvalidRequest` messages (MPC-1, MPC-2, MPC-3), the
    CRC64NVME `FULL_OBJECT` default of an upload without an algorithm and no algorithm header on its creation (MPC-4),
    `BadDigest` for a wrong whole-object header (MPC-7), and a `COMPOSITE` header accepted with or without `-N`
    (MPC-8). Corrected: an upload without an algorithm is not lenient on Complete: any listed part checksum, even the
    parts' real CRC64NVME, is `400 InvalidPart` with Amazon S3's message (MPC-5; S3Server's default message differed
    too, so `S3ErrorMapper` sends Amazon S3's); a part read reports the part's checksum and `COMPOSITE` only for a
    `COMPOSITE` object, and nothing for a `FULL_OBJECT` one (MPC-6); the Complete `BadDigest` message names the
    algorithm in lower case ("The crc32 you specified ...", MPC-7), unlike `PutObject`'s. All three fixed.
  - **Deferred.** `GetObjectAttributes` stays in the Deferred table. Everything it would return is now stored, so it is
    a read-only follow-up (the table row says so). `ListMultipartUploads` does not report `ChecksumAlgorithm` or
    `ChecksumType`, because S3Server's `Upload` model has neither field. REST multipart has no part checksums (S3
    only). Warden is not tested with 200 MiB uploads (the node cases cover that size; Warden passes the headers and
    bodies through unchanged). The `.bat` scripts were not run (no Windows host).
  - **Warden.** No code change was needed for passthrough, because the response rewriter leaves the checksum elements
    alone. The CORS preflight default adds `x-amz-checksum-type`, and the exposed list adds `x-amz-checksum-algorithm`.
  - **Tests.**
    - `S3Protocol` (both modes) gains `S3MultipartChecksumCases`: `MultipartChecksumCore`, `MultipartChecksumCreate`,
      `MultipartChecksumParts`, `MultipartChecksumComplete` (every allowed algorithm and type; the refusals; the
      default; a REST multipart object; CHK-5), and `MultipartChecksumSdk` (TransferUtility at defaults and with
      SHA256, CRC32C, and CRC64NVME, and low-level `FULL_OBJECT` for each CRC, with validated whole and part
      downloads, anonymous and with `S3.AllowAnonymous` false).
    - `ObjectAttributes.Multipart` now expects computed part checksums and the composite object checksum.
    - `WardenS3EndToEnd.MultipartChecksums` is new.
    - `ExternalClient` adds `T-EXT-115` (AWS CLI: 200 MiB `s3 cp` at defaults and with SHA256, and the `s3api` flow),
      `T-EXT-116` (AWSSDK.S3 at 200 MiB), `T-EXT-117` (`tests/boto3/s3_multipart_checksums.py`), and `T-EXT-118`
      (`tests/aws-sdk-js/s3_multipart_checksums.mjs`), the last two at 200 MiB.
    - `tests/AwsCliTest.sh` and `.bat` gain a multipart checksums section.
    - The Postman S3 Multipart folder gains six requests (create with CRC32, upload a part with a known CRC32, list
      parts, complete with part checksums, read part 1 with checksum mode, delete).
  - **Results** (private PostgreSQL on 5511):
    - `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`, `S3MultipartMemory`, `S3Versioning`,
      `S3VersioningMemory`, `ObjectAttributes`, `ObjectAttributesMemory`, `ObjectAttributesProtocol`,
      `ObjectAttributesProtocolMemory`, `ProtocolParity`: 403 cases, 395 passed, 8 skipped (Memory-mode backup,
      rehydration, and restart cases, and Durable-only S02 and S13.5 cases), 0 failed. The S01 baseline cases are
      part of `S3Protocol`.
    - `WardenS3` and `WardenS3EndToEnd` with `--provider postgresql`: 24 of 24.
    - `ExternalClient` and `ExternalClientMemory`, every S3 case (`T-EXT-01` to `16`, `62` to `75`, `80`, `85` to
      `88`, `90` to `93`, `95`, `96`, `98`, `99`, `101`, `115` to `118`) and `T-EXT-54` (Newman): 97 cases; 93
      passed on the first run. The four Memory-mode S11 cases answered `SlowDown`, because 200 MiB of staged parts
      plus the kept objects fill the Memory node's 512 MiB, as documented. They now upload 64 MiB (`T-EXT-115`,
      `116`) and 24 MiB (`117`, `118`) on the Memory node, and all 8 S11 cases pass in both modes.
    - Against a Memory node with `S3.AllowAnonymous` false and `S3.BaseDomains` `s3.localhost` (ports 18511 to
      18516):
      - `tests/AwsCliTest.sh --strict`: 175 of 175 (11 S11 steps).
      - `tests/s3-reference/s3_reference_probe.py`, compared with `aws-observed.json` (no AWS call): 45 probes,
        0 failing (CHK-5 MATCH; CHK-4 still accepted).
      - boto3 1.44.23 `s3_multipart_checksums.py --size-mib 200`: 35 of 35.
      - JavaScript v3 3.1189.0 `s3_multipart_checksums.mjs --size-mib 200`: 47 of 47.
    - The solution builds with 0 warnings other than NU1903.
  - **Surfaces.**
    - Node and Warden as above.
    - REST: no new fields; the metadata shows the composite or combined `ChecksumValue`, and a REST multipart object
      gets the default.
    - WebSockets and MCP: no change.
    - Storage: no schema change (S06's `MultipartPart.Checksum` and `PartChecksums`).
    - Dashboards, SDKs, Grafana: no change.
    - Postman: as above.
    - Docs: `docs/S3_API.md` (a new Multipart checksums section, plus the Multipart table, Reading by part, Errors,
      and Through Warden), and `docs/REST_API.md` (the REST completion default).
    - CHANGELOG: `Added`.
- 2026-12-12 (L4, S3Server 8.5.1): `CompleteMultipartUpload` and `ListParts` are S3Server callbacks again. The
  hook-based XML (`HandleMultipartAsync`, `ParseCompleteRequest`, `Render`) is removed, because 8.5's models carry
  CRC64NVME, `ChecksumType`, and `ChecksumAlgorithm`. Answers are unchanged, except that a `Part`'s checksum elements
  now come before `ETag` (the library's order; not significant). S3Server now answers an empty Complete body with
  `400 InvalidRequest` "You must specify at least one part". S3Multipart(+Memory) 20 of 20, and the MPC probes match;
  see the L4 Log.

## Phase 4: Conditional requests

### S12. Conditional reads

Status: Done · Depends on: S01, L4

- [x] S12.1 `GetObject` (whole and ranged) and `HeadObject` evaluate `If-Match`, `If-Unmodified-Since`,
      `If-None-Match`, and `If-Modified-Since` in RFC 9110 order with Amazon S3's precedence (a true `If-Match`
      overrides a false `If-Unmodified-Since`; a false `If-None-Match` with a true `If-Modified-Since` is `304`).
      Reuse the logic `UploadPartCopy` already has for copy-source conditions; one implementation for both.
      (2026-12-12)
- [x] S12.2 `304 Not Modified` carries `ETag` and `Last-Modified` and no body; `412 PreconditionFailed` carries the XML
      error. `HEAD` gets `412` without a body. (2026-12-12)
- [x] S12.3 `Last-Modified` is the time of the last write of the current object, at second precision for comparison;
      confirm `CreatedUtc` is that time after an overwrite and after a metadata-only update (which must not change it,
      as tag changes do not change `Last-Modified` in Amazon S3). (2026-12-12; two fixes, see the Log)
- [x] S12.4 Structured values: the ETag compared is the rendered envelope's (what `HeadObject` reports). (2026-12-12)
- [x] S12.5 REST parity (D5): REST `GET` and `HEAD` honor the same headers. [HUMAN] confirm. Maintainer chose REST
      parity on 2026-12-12. (Claude, 2026-12-12)
- [x] S12.6 Analytics: `304` is a success, `412` is a client error with its own error kind (S25). (2026-12-12)
- [x] S12.7 Warden: forward the headers; `If-*` are not `x-amz-*`, so no signing rule changes; add them to CORS (S21).
      (2026-12-12)
- [x] S12.8 Tests: every header alone and in the precedence pairs, with SDK `IfNoneMatch` and `aws s3 sync` (second
      run transfers nothing), rclone `--checksum`. (2026-12-12)

Acceptance criteria: a cache revalidation returns `304`, and the precedence table in `docs/S3_API.md` is covered by
tests.

Log:

- 2026-12-12: Done except S12.5, which waits for the maintainer (status Blocked).
  - **One evaluator (S12.1, for S13 too).** `PepperX.Core.S3.S3Preconditions` holds the four conditions and
    `Evaluate(etag, lastModifiedUtc)` returns an `S3PreconditionResult` (`Pass`, `NotModified`, or
    `PreconditionFailed`, and the header that decided it, for the `Condition` element). RFC 9110 order: `If-Match`, else
    `If-Unmodified-Since` (412); `If-None-Match`, else `If-Modified-Since` (304). Times compare at whole seconds.
    `EvaluateAbsent()` answers for a key with no object (`If-Match` fails, even `*`; `If-None-Match: *` holds), and
    `Matches` and `TruncateToSecond` are public, so S13's compare-and-write can reuse it under the key lock and map
    `NotModified` to `412` for a write. The node's copy-source conditions (`CopyObject`, `UploadPartCopy`) now call it
    too (`S3ConditionalRead.CopySource`), and their private copy of the logic is gone. S3Server 8.1.2 already parses
    the headers (`S3Request.IfMatch` and the rest) and sends `ErrorCode.NotModified` as a headers-only `304`, so L4 needed
    nothing new.
  - **Node (S12.1, S12.2).** `S3ConditionalRead.Require` runs in `ObjectReadAsync`, `ObjectReadRangeAsync`,
    `ReadVersionObjectAsync`, and `ObjectExistsAsync` after the key (or version) is resolved and before any body is read
    or the range is checked, so `412` beats `416` and a `304` costs no payload read. A `304` sets `ETag` and
    `Last-Modified` (and keeps `x-amz-version-id`) and is sent by S3Server with no body or `Content-Type`; a `412` is the
    XML error with `<Condition>`. A missing key stays `404 NoSuchKey` and a delete marker's version `405` whatever the
    conditions. A legacy object with no stored MD5 or ETag evaluates after hashing its body, as its ETag needs.
  - **Last-Modified (S12.3), two fixes.** (1) `GetObject` never set `S3Object.LastModified`, so S3Server sent the time of
    the request; it now sends the extent's `CreatedUtc` (whole, ranged, versioned, and structured reads), equal to
    `HeadObject`'s and `ListObjects`'. (2) `ObjectWriteService.UpdateMetadataAsync` (S3 tagging and REST metadata updates)
    rewrites the extent with a new header whose `CreatedUtc` was now; it keeps the existing `CreatedUtc`, so a tag change
    no longer moves `Last-Modified` (`LastUpdateUtc` still moves). An overwrite, `CopyObject`, and a version restore write
    new bytes and do move it (tested for the overwrite). CHANGELOG `Fixed` for both.
  - **Structured values (S12.4).** The ETag compared is the MD5 of the rendered envelope (`StructuredValueRead.Md5`),
    for the current value and for a named version; `Last-Modified` is the extent's `CreatedUtc`. An `HSET` changes the
    envelope and so the ETag (tested).
  - **S12.5 not done.** REST `GET` of a string does not send `ETag` or `Last-Modified` today, so REST parity is more than
    evaluating the headers; the evaluator is in Core and ready for it. Waiting for the maintainer's confirmation, as the
    task's [HUMAN] marker asks.
  - **Analytics (S12.6).** The S3 instrumentation treats an `S3Exception` with `NotModified` as success: no error kind,
    telemetry `pepperx.status=ok`, no exception on the span. A `412` is a client error with error kind
    `PreconditionFailed` (tested: `ConditionalReadAnalytics`). `docs/ANALYTICS.md` says so. Grafana: no change (S25).
  - **Warden (S12.7).** Nothing to forward differently: the `If-*` headers and the `304` pass through as they are
    (tested with AWSSDK.S3 and a presigned URL from a browser origin). The S3 preflight's default allowed headers gain
    `If-Match`, `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since`. `Last-Modified` needs no exposing (it is
    CORS-safelisted). No signing rule changes.
  - **Tests (S12.8).** `S3Core`: `S3PreconditionsCoreCases` (each header, the precedence table, matching, absent key).
    `S3Protocol` (both modes): `S3ConditionalReadCases` (each header on GET and HEAD, the precedence pairs, ranged,
    Last-Modified after a tag update and an overwrite, structured, versioned, AWSSDK.S3, analytics), and
    `BaselineS12ConditionalReads` flipped to `304`/`412`. `WardenS3EndToEnd.ConditionalReads`. External clients: T-EXT-63
    flipped (a matching `--if-none-match` is `304`), new T-EXT-75 (AWS CLI: each header, the pairs, a range, a version,
    and a second `aws s3 sync` up and down transfers nothing), boto3 and JavaScript v3 turn their S12 GAP checks into
    PASS checks (`304` and `412` on GetObject and HeadObject). `tests/AwsCliTest` and `tests/RcloneClientTest` (`.sh`
    and `.bat`) gain an S12 section (`rclone copy`/`sync --checksum --dry-run` would transfer nothing, and would copy a
    changed file). Postman: "Get object if none match (304)" and "Get object if match a stale ETag (412)" after "Head
    object" (the Warden collection is S29's).
  - **Results, PostgreSQL (private container).** S3Protocol 86/86 run (85 passed, 1 skipped) and S3ProtocolMemory the
    same; S3Core 17/17; WardenS3EndToEnd 12/12 (ConditionalReads new); final run of S3Core, S3Protocol,
    S3ProtocolMemory, WardenS3, and WardenS3EndToEnd: 206 run, 204 passed, 0 failed, 2 skipped; S3Multipart,
    S3Versioning (both
    modes), RestApi, ObjectLifecycle, ObjectAttributes, Versioning, VersioningProtocol, Rehydration,
    ObjectNotifications, Backup, AnalyticsProtocol (both modes where they exist): 359 run, 337 passed, 0 failed, 22
    skipped. T-EXT-63, T-EXT-64, T-EXT-65, T-EXT-75 passed. `tests/AwsCliTest.sh` 118/118 and `tests/RcloneClientTest.sh`
    22/22 against a Memory node; Newman S3 folder: the two new requests pass. Build: 0 warnings apart from NU1903.
  - **Found, not fixed (outside S12).** Newman sends `Cache-Control: no-cache` on every request, so the Postman S3
    Versioning folder's structured `PutObject` requests now get `400 InvalidArgument` (D9 refuses content headers on a
    structured write, since S08). Those requests (and the ones after them that depend on them) fail; a fix is to disable
    the header on them in the collection or to have D9 ignore a request-directive `Cache-Control`. For S29 or the
    maintainer.
  - **To confirm under S01.4** (AWS documentation followed; not checked against live Amazon S3): an `If-Modified-Since`
    later than the server's clock is applied (`304`), as RFC 9110 reads, rather than ignored as RFC 2616 said; an
    unquoted ETag and a `W/`-prefixed one match in `If-Match` as well as in `If-None-Match` (lenient, as the copy-source
    conditions already were); the `412` body carries `<Condition>` naming the header; a `304` keeps
    `x-amz-version-id`; a tag change leaves `Last-Modified`.
    **Checked under S01.4 (2026-12-12):** confirmed: lenient unquoted and `W/` ETags in `If-Match` and
    `If-None-Match` (CND-2 to CND-5), `<Condition>` in the `412` body (CND-6, CND-7), `x-amz-version-id` on a `304`
    (CND-8), `Last-Modified` and `ETag` unchanged by tagging (CND-9). Not confirmed: Amazon S3 **ignores** an
    `If-Modified-Since` later than its clock (`200`, CND-1), and likewise an `x-amz-copy-source-if-modified-since` in
    the future (`200`, CND-10). **Open for S12** (not fixed under S01): in
    `S3Preconditions.Evaluate`, skip `If-Modified-Since` when it is later than the current time (one rule serves reads
    and copy sources), flip `S3Multipart`'s "if-modified-since in the future" `UploadPartCopy` check from `412` to a
    pass, and remove CND-1 and CND-10 from `tests/s3-reference/accepted-differences.json`.
- 2026-12-12: S12.5 done; S12 Done. The maintainer chose REST parity for conditional reads.
- 2026-12-12: S01.4 CND-1 and CND-10 fixed: `S3Preconditions.Evaluate` ignores an `If-Modified-Since` later than the
  current time (reads over S3 and REST, and copy sources). The conditional-read cases use the current time for a
  not-modified date and check that a future one is ignored; `S3Multipart`'s future `UploadPartCopy` condition now
  succeeds; CND-1 and CND-10 are removed from `tests/s3-reference/accepted-differences.json`.
  - **Evaluator: kept, not moved.** `PepperX.Core.S3.S3Preconditions` is already in `PepperX.Core`, which REST
    references, so REST uses it as it is. It gains `FromHeaders(NameValueCollection)`, `ParseEntityTags` (a comma
    inside quotes stays in the tag), and `ParseHttpDate` (IMF-fixdate, RFC 850, asctime; an invalid date is null), so
    REST parses the headers as S3Server does. Renaming or moving it would only churn the S13 work that builds on it;
    its summary now says it serves REST too. S3 behavior is unchanged (S3 still builds it from S3Server's parsed
    fields).
  - **REST (`RestConditionalRead`, new).** REST `GET` (current and `versionId`, whole and `Range`, strings and
    structured values) and `HEAD` now send `ETag` (the S3 rule: stored S3 ETag, else MD5, else SHA-256 for a legacy
    object, via `S3ProtocolHandler.ResolveEtag`; for a structured value the MD5 of the JSON body, S12.4) and
    `Last-Modified` (`CreatedUtc`, an HTTP date), and evaluate the four headers before any body byte and before a
    `Range`. `304` carries `ETag`, `Last-Modified`, and `x-pepperx-version-id`, no body and no `Content-Type`; `412`
    is the REST JSON error with the new `ApiErrorEnum.PreconditionFailed` and a message naming the header; `HEAD` gets
    a headers-only `412`. A missing key stays `404` and a delete marker's version `405` whatever the conditions.
    `ObjectVersions.ReadStructuredWithMetadataAsync` (new) gives a structured version's `CreatedUtc` with its
    envelope. With `offset`/`count`, a structured value's ETag is that of the page sent (the body it describes).
  - **Analytics.** A REST `304` is a success by status. REST had no error-kind breakdown; `RouteHelpers` now marks the
    `Error` of every typed REST error (thrown or returned, and the headers-only `HEAD` `412`) on the Watson context
    (`RestAnalyticsMark`, one shared instance per kind) and `AnalyticsHost.RecordRest` records it as the error kind, so
    a REST `412` is a client error of kind `PreconditionFailed`, as on S3. `docs/ANALYTICS.md` updated (REST errors now
    appear under `groupBy=errorKind`).
  - **SDKs.** None exposes request headers or GET options beyond `versionId`, so conditional-read options were not
    added (a `304` result shape is an S24 design question); instead each REST read result exposes the validators (C#
    `ObjectReadResult.ETag` and `LastModifiedUtc`, JavaScript `etag` and `lastModifiedUtc`, Python `etag` and
    `last_modified_utc`; null over WebSockets) and each SDK knows `PreconditionFailed` (enum member, 412 status
    mapping). READMEs say so.
  - **Surfaces.** OpenAPI: the four headers as parameters and `304`/`412` responses on `GET` and `HEAD`. Docs:
    `docs/REST_API.md` (response headers, a Conditional reads section, `HEAD`, the error table), `docs/S3_API.md` (the
    REST note in Conditional reads). Postman: "Read object" checks `ETag` and `Last-Modified`, plus "Read object if
    none match (304)" and "Read object if match a stale ETag (412)". Dashboard: no change (object details come from the
    metadata route, which already carries `CreatedUtc`, `Md5`, and `Etag`). Warden: no change (the REST data plane
    forwards the headers and its CORS preflight echoes requested headers). CHANGELOG: `Added`.
  - **Tests.** `S3Core.PreconditionsFromHeaders` (new). `S3Protocol` (both modes) `RestConditionalReadCases` (new):
    `RestConditionalReadValidators` (REST `ETag`/`Last-Modified` equal S3 `HeadObject`'s), `EachHeader`, `Precedence`,
    `Ranged`, `Structured`, `Versioned` (string and structured versions), `Analytics`. SDK live tests read `ETag` and
    `Last-Modified` (C# `SdkSuites`, `sdk/js/test/sdk.test.ts`, `sdk/python/tests/test_sdk.py`).
- **Results (S12.5 and S10.6; private PostgreSQL 17 on 5499).** Final run of `S3Core`, `S3Protocol`,
    `S3ProtocolMemory`, `RestApi`, `RestApiMemory`, `ObjectAttributes`, `ObjectAttributesMemory`,
    `ObjectAttributesProtocol`, `ObjectAttributesProtocolMemory`, `AnalyticsHistogram`, `AnalyticsRecorder`,
    `AnalyticsRollup` (both modes), `AnalyticsProtocol` (both modes), `AnalyticsCluster`, `AnalyticsApi` (both modes),
    `WebsocketProtocol`, `McpProtocol`, `VersioningProtocol`: 551 run, 524 passed, 15 skipped, 12 failed, none of them
    from this work: 8 are `S3Protocol` `ChecksumHeader`, `ChecksumTrailer`, `ChecksumDefault`, and `ChecksumCopy` in
    both modes ("no checksum for a range": a ranged `GetObject` with `x-amz-checksum-mode` returns the checksum), which
    fail identically on `28317442` before this work (the S02 streaming `GetObject` merge looks to have dropped S10.4's
    "none for a range"; for the S02/S10 owner); `AnalyticsApiMemory` `T-ANL-91` (RESP key sampling) fails identically
    on `28317442`; `AnalyticsProtocol` `T-ANL-72` (both modes), `T-ANL-71`, and `AnalyticsProtocolMemory` `T-ANL-56`
    are timing-sensitive (a request recorded after its response is read) and fail on `28317442` too or pass on rerun.
    Every new case passes in both modes. `ExternalClient` and `ExternalClientMemory` `T-EXT-54` (Newman, the whole
    collection): 2 of 2. SDKs against a Memory node (ports 18380 to 18385): JavaScript vitest 205 passed, 8 skipped;
    Python pytest 258 passed, 8 skipped; C# `Test.Automated` 111 passed, 20 skipped (Warden cases off), 0 failed. The
    solution builds with 0 warnings other than NU1903. No new T-EXT IDs were needed.

### S13. Conditional writes

Status: Done · Depends on: S12

- [x] S13.1 Engine: a compare-and-write primitive in `ObjectWriteService` under the key lock (inside the commit
      transaction in Durable mode, under the lock in Memory mode): write only if the key is absent (`NoOverwrite`, which
      exists), or only if the current ETag equals a given ETag. (2026-12-12)
- [x] S13.2 `PutObject` and `CompleteMultipartUpload`: `If-None-Match: *` fails with `412 PreconditionFailed` when the key
      exists; `If-Match: "<etag>"` fails with `412` on a mismatch and `404 NoSuchKey` when the key does not exist; a
      write that loses a race fails with `409 ConditionalRequestConflict`. For a multipart upload the condition is
      evaluated at completion. (2026-12-12)
- [x] S13.3 `CopyObject` destination and `DeleteObject`: implement `If-Match` / `If-None-Match` where Amazon S3 supports
      them on general purpose buckets as of the work date (confirm in the reference, S01.4); otherwise record why not.
      (S01.4, 2026-12-12: Amazon S3 supports both on a general purpose bucket: `DeleteObject` `If-Match` wrong is
      `412` with `<Condition>If-Match</Condition>` and keeps the object, on a missing key `404 NoSuchKey`; `CopyObject`
      `If-None-Match: *` onto an existing destination is `412` and keeps it. Probes CW-1 to CW-7, whose Amazon S3
      answers are the expected outputs for S13.2 and S13.3; remove them from
      `tests/s3-reference/accepted-differences.json` when done.) (2026-12-12)
- [x] S13.4 REST parity (D5): REST `PUT` accepts `If-Match` and `If-None-Match` with the same results; the JSON body's
      `NoOverwrite` stays. (2026-12-12)
- [x] S13.5 Tests: 32 concurrent `If-None-Match: *` writers to one key in a 3-node Durable cluster, exactly one wins;
      the same in Memory mode; `If-Match` compare-and-swap loop with AWSSDK.S3 and boto3. (2026-12-12)

Acceptance criteria: S3 can be used as a lock and a compare-and-swap store, across nodes, with exactly-one-winner
semantics.

Log:

- 2026-12-12: Done.
  - **Primitive (S13.1).** `ObjectWriteCondition` (Core, Models) is either `Absent()` or `Current(extentId, version)`:
    the identity of the current row the condition was evaluated against, not its ETag. The S12 evaluator decides the
    condition once, before the write (`ObjectWriteService.ResolveConditionAsync`: `S3Preconditions` with the entity
    tag headers only, `EvaluateAbsent` for a key with no live current object); the commit then checks, under the key
    lock, that the key's live current row is still that row (same extent ID and change counter) or that there is
    still none, and throws `ConditionalWriteConflictException` (409) otherwise. Comparing identity rather than the
    ETag at commit means a structured value (whose ETag is its rendered envelope's MD5, not stored) is checked
    exactly, and any change in between (an overwrite, a member change, a tag or expiry change, a delete) is a
    conflict. Durable: `IExtentMethods.ReplaceWithResultAsync(extent, condition, token)` and
    `DeleteCurrentAsync(..., condition, token)` take the condition; PostgreSQL checks it after
    `pg_advisory_xact_lock` with `SELECT ... FOR UPDATE` in the commit transaction (the data-type engine takes a
    different advisory lock, so the row lock orders the two). Memory: the same overloads check it under the key's
    stripe lock, the lock the Memory engine uses. A structured write passes the condition in `ValueReplaceRequest`
    and both engines check it in `ValueReplaceAsync`. A conflict after the payload was stored deletes the file and the
    write intent, as any failed write does. A replace retried after a transient database conflict checks the
    condition again, so a lost race is still a conflict.
  - **S3 (S13.2, S13.3).** `PutObject` (string and structured), `CompleteMultipartUpload`, `CopyObject` (destination;
    the source keeps its `x-amz-copy-source-if-*`), and `DeleteObject` (`If-Match`). Results: `412 PreconditionFailed`
    with `<Condition>` (`If-None-Match` or `If-Match`); `404 NoSuchKey` for `If-Match` on a key with no current object
    (also when the latest version is a delete marker); `409 ConditionalRequestConflict` when the commit-time check
    fails. A multipart upload is checked at completion before the upload is claimed, so a `412` leaves it open; a
    `409` deletes its parts, as Amazon S3 requires a new upload after one. `If-None-Match` with an ETag on a write is
    `501 NotImplemented`, as in Amazon S3. Date conditions are not write conditions and are ignored on writes.
  - **S3Server 8.1.5 workaround (L4).** S3Server's `ErrorCode` has no `ConditionalRequestConflict`, and its
    callbacks cannot send their own response (S3Server sends the success response after the callback returns).
    So the node answers the four operations itself when they carry `If-Match` or `If-None-Match`:
    `S3ProtocolHandler.HandleConditionalWriteAsync`, from the authenticated-request hook, calls the same instrumented
    callbacks and sends the response S3Server would (`200` with the ETag and headers, the `CopyObjectResult` and
    `CompleteMultipartUploadResult` XML, or `204`), and a `409` through the existing coded-error path. It checks
    `MaxPutObjectSize` and parses the completion XML as S3Server does (`MalformedXML` otherwise). Requests without
    the headers go through S3Server unchanged. When S3Server gains `ConditionalRequestConflict` (an `ErrorCode` the
    callbacks can throw), `HandleConditionalWriteAsync` and `S3ConditionalWrite.Applies` can go and the callbacks
    can throw it directly.
  - **REST (S13.4).** `PUT` and `POST` on `/object` take `If-None-Match: *` and `If-Match` with the S3 results:
    `201`, `412 PreconditionFailed` (a new `ApiErrorEnum` value, documented in the REST error table), `404 NotFound`,
    `409 Conflict`, `501` for `If-None-Match` with an ETag. `nooverwrite` stays and, when set, the headers are not
    evaluated. The OpenAPI for `PUT` lists the headers and the `404`, `409`, and `412` responses. REST `DELETE` was
    not given `If-Match` (S13.4 names `PUT` only); the Core primitive supports it.
  - **Other surfaces.** WebSockets and MCP writes take no conditions (not asked for); `NoOverwrite` remains their
    create-only form. Warden: no change; `If-Match` and `If-None-Match` were already forwarded and allowed in the S3
    preflight (S12.7), and the `412`/`409` are the node's answers (not audited as failures; tested).
    Analytics: a refused conditional write is a client error with error kind `PreconditionFailed` (tested), and a
    conflict has error kind `ConditionalRequestConflict` (from the existing coded-error mapping). Dashboard: no
    change. S24 (SDKs) needs `PreconditionFailed` (412) in the SDK error enums.
  - **S3 `NotImplemented` messages.** `S3ErrorMapper` now carries a `NotSupportedException`'s message into the
    `NotImplemented` error (previously the generic text), so the `501`s above say what is not supported.
  - **Tests (S13.5).** `S3Core.ConditionalWriteCore` (header parsing, `ObjectWriteCondition`). `S3Protocol` and
    `S3ProtocolMemory`: `S3ConditionalWriteCases` (PutObject `If-None-Match`/`If-Match`, structured values, versioned
    buckets, multipart, CopyObject, DeleteObject, REST, AWSSDK.S3 with a compare-and-swap loop, analytics, 32
    concurrent `If-None-Match: *` writers with exactly one winner plus 32 compare-and-swap workers that lose no
    increment, and the same across a three-node Durable cluster on one database, Memory-skipped as a Memory node is
    one node); `BaselineS13ConditionalWrites` flipped to `412`/`404`. `WardenS3EndToEnd.ConditionalWrites`. External
    clients: T-EXT-63 flipped (`put-object --if-none-match *` over an existing key is `PreconditionFailed`), new T-EXT-92
    (AWS CLI: `put-object`, `copy-object`, `complete-multipart-upload`, `delete-object` with the conditions, signed)
    and T-EXT-93 (AWSSDK.S3, signed: 32 racing creators and a 16-worker compare-and-swap); T-EXT-94 unused. boto3 and
    JavaScript v3 turn their S13 GAP checks into PASS checks (412, 404, and an `IfMatch` counter loop).
    `tests/AwsCliTest.sh` gains an S13 section (all four operations) and `.bat` the `PutObject`/`DeleteObject` part.
- **Memory read fix (found by S13.5).** In Memory mode a replace removes the old entry and then adds the new one
    under the key's stripe, but `MemoryStore.GetLiveEntryAsync` looked without the stripe, so a read between the two
    found nothing: an S3 or REST `GET` of a key being overwritten could answer `404`, and an `If-Match` swap racing
    another saw the key as missing (`404 NoSuchKey`). A miss now looks again under the stripe, which costs a lock only
    on the not-found path. No caller holds the stripe when it reads. CHANGELOG `Fixed`.
  - **Results, PostgreSQL (private container).** S3Core, S3Protocol, S3ProtocolMemory, WardenS3, and
    WardenS3EndToEnd: 262 run, 251 passed, 3 skipped, 8 failed. The 8 failures are the checksum-on-range cases below,
    which fail the same way at the base commit 28317442; every S13 case passes in both modes. S3Multipart,
    S3Versioning, RestApi, Versioning, VersioningProtocol, VersioningStructuredMemory, StructuredValueRest,
    MemoryAccounting, MemoryEviction, MemoryExpiry, MemorySharedRead, MemoryHotKeyWrite, MemoryMetadataDriver,
    DurableEngine, ObjectAttributes, ObjectAttributesProtocol, ObjectExpiry (both modes), ObjectNotifications,
    ExpiryProtocols (both modes), and Rehydration: 459 run, 455 passed, 0 failed, 4 skipped. T-EXT-63, T-EXT-92, and
    T-EXT-93 passed. T-EXT-64 and T-EXT-65 pass their S13 checks but fail on "GetObject with Range" (the same
    pre-existing checksum issue). `tests/AwsCliTest.sh` ran 148/148 against a Memory node on ports 18300-18305. The
    cluster and race cases passed 8 out of 8 in a final loop. Build: 0 warnings apart from NU1903.
  - **Found, not fixed (outside S13).** (1) A ranged `GetObject` now returns the whole object's
    `x-amz-checksum-*` header, so SDKs that validate it (boto3, JavaScript v3) reject ranged reads, and S3Protocol's
    four checksum cases fail on "no checksum for a range" in both modes. It reproduces at the base commit 28317442,
    so it is probably the S02 streaming GET merged over S10; it is for S02's or S10's owner. (2) The three-node
    cluster case failed twice early in this session: a cross-node `GetObject` of the race winner got `500`, with the
    winner's committed extent file missing (`FileNotFoundException` after the read retries). No delete of a committed
    file was ever seen while it was traced, and it did not recur in more than 45 later runs, including full suite
    runs. The root cause is not found. If it shows up again, trace `DiskExtentStorageDriver.DeleteAsync` and the
    janitor for that extent.
  - **To confirm under S01.4** (AWS documentation followed; not checked against live Amazon S3): `If-None-Match` with
    an ETag on a write is `501`; date conditions are ignored on writes; `DeleteObject` with `If-None-Match`, or with
    `If-Match` and a `versionId`, is `501`; a conditional `DeleteObject` or `PutObject` `If-Match` when the latest
    version is a delete marker is `404` (the documentation says `404` for a missing key and is not explicit for a
    marker); a `412` at `CompleteMultipartUpload` leaves the upload open and a `409` consumes it; `CopyObject` of a
    structured value with destination conditions is `501` (PepperX-only); `DeleteObjects` takes no per-object ETag
    conditions (Amazon S3 added `ETag` per object for directory buckets).
- 2026-12-12 (merged into `feature/s3` after S19, S14, S12.5, S10.6, and the S01.4 fixes): the S01.4 probes CW-1 to
  CW-7 were removed from `tests/s3-reference/accepted-differences.json`. Offline mode against a Memory node with
  `S3.AllowAnonymous` false: 45 probes, 0 failing (CW-1 to CW-7 MATCH; CHK-4 and CHK-5 still accepted, owned by S10/L4
  and S11). No S13 behavior needed to change. The ranged-checksum finding (1) above was already fixed on
  `feature/s3`. The merge keeps one `ApiErrorEnum.PreconditionFailed` and one `S3Preconditions.ParseEntityTags`;
  REST writes pass both the default checksum and the write condition. Stale assertions left over from S12's
  future-date rule (CND-1, CND-10), the malformed-`versionId` answer (DEL-9), and S10.6 were brought up to date in
  S3Protocol and WardenS3EndToEnd. Results (private PostgreSQL): S3Protocol 130/130, S3ProtocolMemory 127 passed and 3
  skipped, WardenS3EndToEnd 18/18, and with no failures S3Core, S3Multipart, S3Versioning, RestApi,
  ObjectAttributesProtocol, AnalyticsProtocol (each in both modes), WardenS3, and WardenVersioning; ExternalClientMemory
  89/89 and ExternalClient 87/89 (T-EXT-28 and T-EXT-32, redis-cli and redis-benchmark timing out under load).
  `tests/AwsCliTest.sh --strict` passed 163/163.
- 2026-12-12 (S13.5 cluster flake, root cause found and fixed): the intermittent `500` on a cross-node `GetObject` of
  `race2` was an extent file name collision on a case-insensitive filesystem (APFS on macOS), not a read or cleanup
  race. When `IdGenerator.GenerateExtentId` made more than one ID in a millisecond, each new ID was the last one's
  base-62 successor (`0-9A-Za-z`). The 32 racing writers make 32 IDs in a burst, and that run went from
  `ext_..._upOO7uMimOF` (the winner) to `ext_..._upOO7uMimOf` (a loser). The loser's `File.Move(..., overwrite: true)`
  replaced the winner's file. When its commit failed the condition check (409), `AbandonWriteAsync` deleted "its"
  file, which was the winner's. The winner's node answered from its write-through cache, and the other nodes found no
  file. A trace of every extent write, commit, abandon, and delete showed this exactly. No delete of the winner's
  location ever ran. The delete that removed the file named the loser's ID. Fix: `Successor` steps each tail
  character within its case class (`0-9a-z` for a lowercase letter, `0-9A-Z` otherwise, with a carry resetting to `0`),
  so a run never holds two IDs that differ only in case. The run stays strictly increasing. Ruled out: the replace
  and tombstone cleanup (none runs for a new key), read leases and drain, `ObjectReadStream`, the MD5 backfill, and
  the janitor (it never deletes unreferenced files). Regression: `Identifier.SuccessorCaseSafe` (deterministic,
  starting from the failing ID) and `Identifier.ExtentIdsCaseInsensitiveUnique` (200,000 burst IDs). Both fail on the
  old generator. Reproduction: the case alone passed 10 out of 10 runs. With the race looped in one cluster (a
  temporary harness, not committed), it failed 2 out of 2 runs, at rounds 105 of 150 and 46 of 300. After the fix it
  passed 3 out of 3 runs of 300 rounds, with no case-insensitive duplicates among 9,600 traced writes. Results
  (private PostgreSQL, `--provider postgresql`): Identifier 6/6, S3Protocol 130/130, S3ProtocolMemory 127 passed and 3
  skipped, S3Versioning 13/13, S3Multipart 10/10, RestApi 23/23, AnalyticsCluster 8/8, MultiNodeSemantics 2/2,
  ContainerCacheConsistency 8/8, DurableEngine 53/53, WardenS3 5/5, WardenS3EndToEnd 18/18. Build: 0 warnings apart
  from NU1903.
- 2026-12-12 (L4, S3Server 8.3.3): `HandleConditionalWriteAsync` and `S3ConditionalWrite.Applies`/`Map` are removed;
  conditional writes and deletes are ordinary callbacks and a lost race is `ErrorCode.ConditionalRequestConflict`
  (CW-1 to CW-7 still match).

### S14. Part-aware reads (`partNumber`)

Status: Done · Depends on: S06, L4

- [x] S14.1 `CompleteMultipartUpload` records the part sizes (S06). Objects completed before ~~migration 8~~ migration 9
      have no layout and behave as single-part objects; document it. (claude, 2026-12-12)
- [x] S14.2 `GetObject?partNumber=N` returns that part's bytes with `206 Partial Content`, `Content-Range`, and
      `x-amz-mp-parts-count`; `HeadObject?partNumber=N` returns the part's length and the same headers.
      (claude, 2026-12-12)
- [x] S14.3 A single-part object: `partNumber=1` returns the whole object; any other number is `416 InvalidPartNumber`.
      `partNumber` with `Range` is `400 InvalidRequest`. (claude, 2026-12-12)
- [x] S14.4 `S3Operations` allows `partNumber` on object `GET` and `HEAD` without `uploadId`; Warden scope map unchanged
      (`Object:Read`). (claude, 2026-12-12; already true, now tested)
- [x] S14.5 `CopyObject` of a multipart object produces a single-part object, as Amazon S3 does. (claude, 2026-12-12;
      S06's `ForSinglePartCopy`, now tested)
- [x] S14.6 Tests: ~~the AWS SDK for Java v2 transfer manager (part-based download)~~ AWSSDK.S3 `TransferUtility`
      part-based download (see the Log), AWSSDK.S3, a 3-part object read part by part and compared byte for byte.
      (claude, 2026-12-12)

Acceptance criteria: part-based downloaders reassemble multipart objects byte for byte.

Log:

- 2026-12-12 (claude): Done on `feature/s3` (worktree branch), inside PepperX on S3Server 8.1.5 (PX-3 is not
  published).
  - **Why not in the callbacks (the S3Server gap, PX-3).** S3Server 8.1.5's `S3Request.PartNumber` defaults to 1, so
    an absent `partNumber` and `partNumber=1` look the same to `Object.Read`; `Object.Read` always answers `200` and
    `Object.Exists` answers `206` only for a `Range` header, so a callback cannot send a part's `206` and
    `Content-Range`; `ErrorCode` has no `InvalidPartNumber`; and `partNumber` with `Range` is routed to
    `Object.ReadRange`. So `S3ProtocolHandler.PartRead.cs` (the handler is now `partial`) answers a `GetObject` or
    `HeadObject` whose raw query has `partNumber` (any of S3Server's three spellings) from the **authenticated request
    handler**, after S3Server has verified the signature (the pre-request handler runs before that check, so
    answering there would skip authentication) and has refused a value outside 1 to 10,000 with
    `400 InvalidArgument`. It reads the metadata (current or `versionId`), evaluates the S12 conditions against the
    whole object, resolves the part (`PepperX.Core.S3.S3PartNumber.Resolve` over `ObjectAttributes.PartSizes`, new
    with `S3PartRange`), opens a ranged read of exactly the part's bytes, and sends it itself, streamed (S02's
    `StreamedObject` and `ObjectReadStream`; `S3Response.Send(length, stream)` disposes the stream, and so the read
    lease, however the send ends). A current read checks that the extent it opened is the one whose layout it used (an
    overwrite in between starts the read again, up to 3 times). It is instrumented as `ObjectRead` / `ObjectExists`,
    the callbacks' names, so analytics and telemetry count part reads with the other reads. `InvalidPartNumber` is an
    `S3CodedException` (which now carries extra XML elements: `PartNumberRequested`, `ActualPartCount`), and
    `SendCodedErrorAsync` now sends no body on `HEAD`.
  - **Behavior.** A multipart object: `206`, the part's bytes and `Content-Length`, `Content-Range: bytes
    start-end/total`, `x-amz-mp-parts-count`, the whole object's `ETag`, `Last-Modified`, `Accept-Ranges`,
    `x-amz-storage-class`, user metadata and content headers, `response-*` overrides; `HeadObject` the same without a
    body. A single-part object (`PutObject`, `CopyObject`, a structured value's envelope, a multipart object completed
    before migration 9): `partNumber=1` is `206` with the whole object and no parts count; an empty object's part 1 is
    a `200` with no `Content-Range`. A part past the last: `416 InvalidPartNumber` (`ActualPartCount` 1 for a
    single-part object). `partNumber` with any `Range` header: `400 InvalidRequest`, before the object is looked up (so
    also for a missing key). `versionId` reads that version's part and names it; a delete marker is `404` (current) or
    `405` (named) as before. Conditions come before the part number: `412` and `304` even for a part past the last,
    `416` only when they hold. `x-amz-checksum-mode`: the stored checksum for part 1 of a single-part object, none for a
    part of a multipart object until S11 records part checksums (S11.4). A layout that does not sum to the object's
    size is ignored (the object reads as one part) rather than trusted.
  - **S14.4, S14.5.** `partNumber` was never a subresource in `S3Operations`, so `GET`/`HEAD ?partNumber` already
    matched `GetObject`/`HeadObject` (`Object:Read` in Warden) and `?partNumber&uploadId` `ListParts`;
    `S3Core.PartNumberQuery` now pins that. `CopyObject` already wrote a single-part object (S06,
    `ObjectAttributes.ForSinglePartCopy`); `PartReadSinglePart` checks it (part 1 is the whole copy, part 2 is `416`).
  - **Warden.** No routing or scope change. `Content-Range` and `x-amz-mp-parts-count` are added to the S3 CORS
    exposed headers so a page can drive a part download (`S3DecisionHandler._ExposedHeaders`). The `416` and `400` are
    the node's answers to authorized requests and are not audited as failures (tested).
  - **Deviation, S14.6.** No Java runtime on this host, so the AWS SDK for Java v2 transfer manager was not run.
    AWSSDK.S3 4.1 has the same strategy: `TransferUtility` with `MultipartDownloadType.PART` (its default) reads part
    1, takes `PartsCount`, and fetches the rest by part number. That is what the tests run (`S3Protocol.PartReadSdk`,
    `WardenS3EndToEnd.PartReads`, `T-EXT-96`). A Java v2 client case belongs in S26.
  - **Found and fixed (in the function S14 changes, not S14's own).** A ranged `GetObject` with
    `x-amz-checksum-mode: ENABLED` reported the whole object's stored checksum: `S3Protocol.ChecksumHeaders`,
    `ChecksumTrailers`, `DefaultChecksum`, and `CopyObjectChecksum` failed on "no checksum for a range" (both modes)
    with this item's code before the fix, which left that path as it was at 28317442. The S02 and S10 merges met in
    `StreamedObject`, which reported the checksum for every read; it now reports one only for a whole-object read.
    Both sides are unreleased, so there is no CHANGELOG entry.
  - **Once S3Server PX-3 ships** (bump the package, then): drop the authenticated-handler branch
    (`HandlePartReadAsync`, `_GetObjectPart`, `_HeadObjectPart`) and serve parts from the `Object.Read` and
    `Object.Exists` callbacks, keyed on `S3Request.RequestedPartNumber` instead of re-parsing the raw query; set
    `S3Object.ContentRangeStart`, `TotalSize`, and `PartsCount` (and `ObjectMetadata.ContentRangeStart`, `TotalSize`,
    `PartsCount` for `HEAD`) and let S3Server send `206`, `Content-Range`, `Content-Length`, and
    `x-amz-mp-parts-count` (`SendPartAsync` goes); throw `S3Exception(ErrorCode.InvalidPartNumber)` instead of the
    `S3CodedException` (keep the `PartNumberRequested` / `ActualPartCount` elements only if PX-3's `Error` carries
    them); remove the `Range` check, which S3Server then makes before the callback; the `response-*` overrides then
    apply through the existing `*WithOverridesAsync` wrappers. `S3PartNumber.Resolve` and the tests stay.
  - **To confirm under S01.4** (AWS documentation and SDK behavior followed, not checked against live Amazon S3):
    `partNumber=1` of a single-part object is `206` with `Content-Range` (PX-3 leaves this open; the SDKs' part
    downloaders accept it), and an empty object's part 1 is `200` with no `Content-Range`; `HeadObject` with
    `partNumber` is `206`; the `InvalidPartNumber` message and its `PartNumberRequested` / `ActualPartCount` elements;
    `partNumber` with `Range` is refused before the key is looked up and before the conditions; the conditions are
    evaluated before the part number (`412`/`304` before `416`); a part read with checksum mode on a single-part
    object reports the object's checksum.
  - **Tests.** `S3Core`: `PartNumberQuery`, `PartNumberResolve` (new `S3PartNumberCoreCases`). `S3Protocol` (both
    modes, new `S3PartReadCases`): `PartReadMultipart`, `PartReadSinglePart`, `PartReadWithRange`,
    `PartReadVersioned`, `PartReadConditional`, `PartReadHeaders`, `PartReadSdk`, `PartReadAnalytics`;
    `BaselineS14PartNumber` flipped. `WardenS3EndToEnd.PartReads` (new `WardenS3PartReadCases`: a viewer, an SDK part
    loop, `TransferUtility`, `416`, the `Range` refusal, a presigned part read from a page with the exposed headers, no
    failure audits). External clients: `T-EXT-95` (AWS CLI `--part-number` on a 3-part `s3 cp` object, a single-part
    object, a version, conditions, `416`, `400`), `T-EXT-96` (AWSSDK.S3 `TransferUtility` upload and part-based
    download, also of a version), `T-EXT-63`'s S14 check flipped, the boto3 `s3_conformance.py` S14 GAP turned into a
    check, and a JavaScript v3 check in `s3_conformance.mjs`. `tests/AwsCliTest.sh` and `.bat` gain a part-aware reads
    section. Postman: "Get object part 1 (206)" and "Get object part 2 (416 InvalidPartNumber)" in the S3 Objects
    folder (the Warden collection is S29's).
  - **Results (private PostgreSQL 17 on 5496).** `S3Core,S3Protocol,S3ProtocolMemory,S3Multipart,S3MultipartMemory,
    S3Versioning,S3VersioningMemory`: 279 cases, 277 passed, 2 skipped (the Durable-only S02 cases on Memory), 0
    failed. `WardenS3,WardenS3EndToEnd` (`--provider postgresql`): 22 of 22. `AnalyticsProtocol,
    AnalyticsProtocolMemory,ObjectAttributes,ObjectAttributesMemory`: 86 cases, 77 passed, 9 skipped, 0 failed.
    ExternalClient and ExternalClientMemory `T-EXT-02, 03, 04, 08, 63, 64, 65, 75, 90, 91, 95, 96`: 24 of 24.
    `tests/AwsCliTest.sh` against a Memory node on port 18321: 147 passed, 0 failed (10 S14 steps among them).
    `tests/newman.sh --folder S3` against the same node: 64 requests, 124 assertions, 0 failed. The `.bat` scripts were
    not run (no Windows host). The solution builds with 0 warnings other than NU1903.
  - Docs: `docs/S3_API.md` ("Reading by part", the Objects table, the errors table, Warden's exposed headers),
    `docs/ANALYTICS.md` (part reads), `README.md` (the S3 summary). CHANGELOG `Added`. Dashboards, SDKs, REST,
    WebSockets, MCP, storage format, Grafana: no change (S3 only; operation names unchanged; the layout is S06's).
- 2026-12-12: on S3Server 8.2.x part reads moved into the `Object.Read` and `Object.Exists` callbacks (`RequestedPartNumber`, `ContentRangeStart`, `PartsCount`, `ErrorCode.InvalidPartNumber`); answers unchanged (L4 Log).
- 2026-12-12 (recorded by S11): with S11 a part of a multipart object read with `x-amz-checksum-mode: ENABLED` reports
  that part's checksum and the object's `x-amz-checksum-type` when its upload named an algorithm (S11.4); the "none
  for a part of a multipart object" answer above now holds only for an upload without one (`PartReadHeaders` still
  checks that case).

## Phase 5: Honest answers

### S15. Header policy: refuse what PepperX cannot honor

Status: Done · Depends on: S01 · Decision: D3 · Q3 resolved

| Header | Answer |
|---|---|
| `x-amz-server-side-encryption: aws:kms` or `aws:kms:dsse`, `x-amz-server-side-encryption-aws-kms-key-id` | `501 NotImplemented` |
| `x-amz-server-side-encryption-customer-*` (SSE-C) | `501 NotImplemented`, on writes and on reads |
| `x-amz-server-side-encryption: AES256` | Q3: `501` by default, or accepted and echoed with `S3.AttestEncryptionAtRest` |
| `x-amz-storage-class` | `STANDARD` accepted and reported; any other value `400 InvalidStorageClass` |
| `x-amz-object-lock-mode`, `-retain-until-date`, `-legal-hold`; `x-amz-bucket-object-lock-enabled: true` | `501 NotImplemented` |
| `x-amz-website-redirect-location` | `501 NotImplemented` |
| `x-amz-acl`, `x-amz-grant-*` | S16 |
| `x-amz-expected-bucket-owner`, `x-amz-source-expected-bucket-owner` | Compared with the owner ID (Q6); a mismatch is `403 AccessDenied` |
| `x-amz-request-payer`, `x-amz-sdk-*`, `x-amz-user-agent`, `x-amz-security-token` on a node | Ignored |

- [x] S15.1 Implement the table in one place, checked before any work, on every operation that accepts the header in
      Amazon S3 (`PutObject`, `CopyObject`, `CreateMultipartUpload`, `UploadPart` for SSE-C, `GetObject` and
      `HeadObject` for SSE-C, `CreateBucket`). (Claude, 2026-12-12)
- [x] S15.2 Warden: the same refusals before forwarding (shared code, D4), audited. (Claude, 2026-12-12)
- [x] S15.3 Tests for every row, through the AWS CLI flags (`--sse`, `--sse-c`, `--storage-class`) and the SDKs.
      (Claude, 2026-12-12)
- [x] S15.4 Docs: a "Headers PepperX refuses" table in `docs/S3_API.md`; CHANGELOG `Changed` (requests that used to
      succeed now fail, on purpose). (Claude, 2026-12-12)

Acceptance criteria: no request that asks for encryption, locking, or a storage tier PepperX does not provide succeeds.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch). Shared types, in `PepperX.Core.S3`:
  - `S3HeaderPolicy.Evaluate(operation, header lookup, acceptAes256, ownerId)` returns an `S3HeaderRefusal` (header,
    status, S3 code, message naming the header) or null. `ReportsEncryption(operation)` names the responses that carry
    `x-amz-server-side-encryption` in Amazon S3. Constants for the header names. `S3ErrorCodes.InvalidStorageClass`
    is new.
  - Rows beyond the table, decided while implementing: `x-amz-server-side-encryption` with a value that is not a
    method is `400 InvalidArgument` (Amazon S3's answer); `x-amz-server-side-encryption-context` and
    `-bucket-key-enabled: true` are KMS options, so `501`; `x-amz-copy-source-server-side-encryption-customer-*` on
    `CopyObject` and `UploadPartCopy`, and SSE-C on `UploadPartCopy` and `CompleteMultipartUpload` too (Amazon S3
    takes it there); `x-amz-storage-class` is compared case-sensitively (`standard` is refused, as in Amazon S3);
    `x-amz-bucket-object-lock-enabled: false` is accepted. A header on an operation that does not take it in Amazon S3
    is ignored there (SSE-C on `DeleteObject`, a storage class on `GetObject`). The expected bucket owner applies to
    every operation but `ListBuckets` and `CreateBucket` (which take none in Amazon S3); the source owner to the two
    copies.
  - Deviation from Amazon S3 (written into `docs/S3_API.md`): Amazon S3 answers SSE-C over HTTP and object lock on a
    bucket without it with `400 InvalidRequest`; PepperX answers `501 NotImplemented` as the table says.
- S15.1, node: `S3HeaderCheck.Enforce` (new, `src/PepperX.Server/Api/S3/`), one call in
  `S3ProtocolHandler.AuthenticatedRequestAsync` right after `RefuseUnsupported` and before the `Content-MD5` check,
  so a refused request reads no body and nothing runs. It resolves the operation of a request without a query string
  itself (as `S3ContentMd5` does; left duplicated to keep shared-file edits to one line). The node's owner ID is
  `_Owner.ID` (`pepperx`).
- Q3: `S3.AttestEncryptionAtRest` (default `false`, `PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST`, a bool, so nothing to
  validate) in `S3Settings`, `SettingsManager`, `docker/config/node.json`, `docker/config/memory.json`,
  `docker/warden/node.json`, `docs/OPERATIONS.md`, and `docs/S3_API.md`. "Echo it back" is implemented as Amazon S3
  does for default encryption: with the setting on, every `PutObject`, `CopyObject`, `CreateMultipartUpload`,
  `UploadPart`, `UploadPartCopy`, `CompleteMultipartUpload`, `GetObject`, and `HeadObject` response carries
  `x-amz-server-side-encryption: AES256`, whether or not the request asked (every object is on the attested volume),
  so nothing per object is stored. With it off, no response carries the header. The header is set from the
  authenticated request handler; S3Server keeps it on the response.
- S15.2, Warden: `S3DecisionHandler.RefuseHeaders` runs after authentication and classification, before
  `ListBuckets`, `CreateBucket`, and bucket resolution, with `acceptAes256` true (the node decides `AES256`: only it
  knows whether its volume is encrypted) and the tenant GUID as the owner ID (Q6). A refusal is an S3 XML error and is
  audited through `IAuthorizationAuditSink.NotFound` with the refusal's status, the same path as an unsupported
  operation's `501` (an `AuthorizationDenied` record whose reason names the header); its doc comment now lists the
  header statuses. After the check, `x-amz-expected-bucket-owner` and `x-amz-source-expected-bucket-owner` are removed
  from the forwarded request (`GatewayDecision.RemoveHeader`, only when present), because the node would compare them
  with `pepperx`; the node behind Warden runs with `S3.AllowAnonymous` true and does not verify the forwarded
  signature, so removing a signed header is safe. The owner rewriting in responses (Q6's other half) is S16.7.
  Warden's CORS preflight allowed headers are unchanged: the refused headers need not be allowed, and the response
  header `x-amz-server-side-encryption` is not added to the exposed list (no browser case needs it yet).
- Boundary with S16 (in parallel): S15 does not look at `x-amz-acl` or `x-amz-grant-*` on any operation, including
  `CreateBucket` (`public-read-write` there is S16.2), nor at `x-amz-object-ownership` on `CreateBucket` (S16.3).
  `HeaderPolicyCore` asserts that `x-amz-acl` and `x-amz-grant-read` are not decided here, and
  `BaselineS16AclAndOwnership` is untouched and still passes.
- S01's `BaselineS15IgnoredHeaders` is rewritten as `BaselineS15RefusedHeaders` (Durable and Memory): every row
  refused with its code and nothing stored, STANDARD and `x-amz-expected-bucket-owner: pepperx` accepted, SSE-C on
  `GetObject`, SSE on `CopyObject`, `DEEP_ARCHIVE` on `CreateMultipartUpload`, and the object-lock `CreateBucket`
  refused with no bucket created.
- Tests (S15.3): `S3Protocol` and `S3ProtocolMemory` gain `HeaderPolicyCore` (every row on every operation, the
  operations that ignore a header, harmless headers, no owner ID), `HeaderPolicyRequests` (raw HTTP on all nine
  operations: status, code, and nothing stored, staged, completed, or created; a refused overwrite leaves the object;
  the right owner passes), `HeaderPolicyAttest` (default, environment override, an attesting node reporting `AES256`
  on all eight operations and not on `ListObjects`, KMS and SSE-C still refused, AWSSDK.S3 sees
  `ServerSideEncryptionMethod.AES256`), and `HeaderPolicySdk` (AWSSDK.S3 4.1.4 properties, anonymous and with
  `S3.AllowAnonymous` false). `WardenS3EndToEnd.HeaderPolicy` (new class `WardenS3HeaderPolicyCases`): the tenant GUID
  passes and `pepperx` is `403` (so the header is checked by Warden and not forwarded), each refusal is audited
  (`FailuresAsync` grows), `AES256` reaches an attesting node and comes back reported, nothing refused is stored or
  created. `ExternalClient` and `ExternalClientMemory` gain `T-EXT-72` (the AWS CLI: `--server-side-encryption`,
  `--sse-customer-*`, `--storage-class`, `--object-lock-legal-hold-status`, `--website-redirect-location`,
  `--expected-bucket-owner`, `s3 cp --sse`, `--sse-c`, `--storage-class`, `create-bucket
  --object-lock-enabled-for-bucket`); numbered 75 at first to stay clear of the items running in parallel, and
  renumbered 72 at the merge. `T-EXT-63`'s S15 lines and the S15 checks of `tests/boto3/s3_conformance.py` and
  `tests/aws-sdk-js/s3_conformance.mjs` flip from GAP to PASS checks of the refusals. `tests/AwsCliTest.sh` and
  `.bat` gain a "headers PepperX refuses" section (wrong owner only, so it holds through Warden too).
- Surfaces: REST, WebSockets, MCP, storage: no change (headers only). Node and Warden dashboards: no change
  (`S3.AttestEncryptionAtRest` is a file and environment setting, not in the dashboard's curated settings). SDKs: no
  change (none sends these headers). Analytics: a node refusal happens in the authenticated request handler, before
  the callback, so it is recorded like an unsupported subresource (by request type, no series); no Grafana change
  (S25). Postman: no change here, as for S09 (S29 adds a request per row). README and Docker Hub pages: no change
  (S28). CHANGELOG: one `Changed` entry.
- Results (private PostgreSQL on 5496): `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`,
  `S3MultipartMemory`, `S3Versioning`, `S3VersioningMemory`, `VersionId`, `WardenS3`, `WardenS3EndToEnd`,
  `WardenSigningVectors`, `WardenVersioning` on SQLite: 199 passed, 2 skipped (S01's 2 GiB case), 0 failed;
  `WardenS3`, `WardenS3EndToEnd`, `WardenVersioning` with `--provider postgresql`: 17 of 17. `T-EXT-63`, `64`, `65`,
  `75` in `ExternalClient` and `ExternalClientMemory`: 8 of 8. Against a Memory node built from this branch
  (127.0.0.1:18151): `tests/AwsCliTest.sh` 80 of 80, `S3cmdClientTest.sh` 20 of 20, `RcloneClientTest.sh` 18 of 18.
  The `.bat` section follows the `.sh` step for step but was not run (no Windows host). The local Docker Warden stack
  runs the published image, so the through-Warden check is the harness case (`WardenS3EndToEnd.HeaderPolicy`), not
  the stack. The solution builds with 0 warnings apart from NU1903.

### S16. Compatibility answers: ACLs, ownership, versioning

Status: Done · Depends on: S01, L4 · Decision: D1

- [x] S16.1 `GetBucketAcl` and `GetObjectAcl` return an `AccessControlPolicy` with the owner and one `FULL_CONTROL`
      grant to the owner. (Claude, 2026-12-12)
- [x] S16.2 `PutBucketAcl`, `PutObjectAcl`, and `x-amz-acl` / `x-amz-grant-*` on `PutObject`, `CopyObject`,
      `CreateMultipartUpload`, `CreateBucket`: `private` and `bucket-owner-full-control` (and an ACL body equal to the
      owner-only policy) succeed with no effect; anything else is `400 AccessControlListNotSupported`.
      (Claude, 2026-12-12)
- [x] S16.3 `GetBucketOwnershipControls` returns `BucketOwnerEnforced`; `PutBucketOwnershipControls` with
      `BucketOwnerEnforced` succeeds, anything else `400 InvalidRequest`. (Claude, 2026-12-12)
- [ ] ~~S16.4 `GetBucketVersioning` returns an empty `VersioningConfiguration`; `PutBucketVersioning` with `Enabled` or
      `Suspended` stays `501 NotImplemented`.~~ Superseded by [`S3_VERSIONING_PLAN.md`](S3_VERSIONING_PLAN.md) (V6):
      PepperX implements versioning, so `PutBucketVersioning` accepts `Enabled` and `Suspended`. A never-versioned
      bucket still answers `GetBucketVersioning` with an empty configuration.
- [ ] ~~S16.5 `ListObjectVersions` lists current objects as `Version` entries with `VersionId` `null` and `IsLatest`
      `true`, with `prefix`, `delimiter` and `CommonPrefixes`, `key-marker`, `max-keys`, `encoding-type`, built on the
      existing listing code so ordering and the keys-S3-cannot-carry rule match `ListObjects`.~~ Superseded by
      [`S3_VERSIONING_PLAN.md`](S3_VERSIONING_PLAN.md) (V7), which lists every version and delete marker and lists an
      unversioned bucket's objects as version `null`, as planned here.
- [x] S16.6 `S3Operations`: allow `?acl` (`GET`, `PUT` on bucket and object), `?ownershipControls` (`GET`, `PUT`),
      ~~`?versioning` (`GET` only), `?versions` (`GET`)~~ (done by `S3_VERSIONING_PLAN.md` V6 and V7); update
      `IsSupported` and its documentation. (Claude, 2026-12-12)
- [x] S16.7 Warden: scope map (`GetBucketAcl`, `GetBucketOwnershipControls`, ~~`GetBucketVersioning`~~:
      `Container:Read`; `PutBucketAcl`, `PutBucketOwnershipControls`: `Container:Update`; `GetObjectAcl`,
      ~~`ListObjectVersions`~~: `Object:Read`; `PutObjectAcl`: `Object:Update`), ~~bucket-name rewriting in
      `ListVersionsResult`~~, owner rewriting (Q6). The struck parts are the versioning half, superseded: the
      `GetBucketVersioning` and `ListObjectVersions` rows and the `ListVersionsResult` rewrite were done by
      `S3_VERSIONING_PLAN.md` (V13), with real versioning in place of the stubs D1 planned. (Claude, 2026-12-12)
- [x] S16.8 Tests: s3cmd `info`, ~~rclone with versions listing~~, Cyberduck-equivalent probes via the SDK,
      Terraform's read of `aws_s3_bucket` ~~versioning and~~ ACL (if S01.4 allows a Terraform job; otherwise SDK calls
      in the same order). Versions listing and the versioning probe are the superseded versioning half
      (`S3_VERSIONING_PLAN.md` tests them); S01.4 is still open, so Terraform's read order is SDK calls. (Claude,
      2026-12-12)

Acceptance criteria: tools that probe ACLs, ownership, or versioning before working proceed, and every answer is true.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch). The versioning half of D1 is superseded by
  `S3_VERSIONING_PLAN.md` / `docs/VERSIONING.md` (real versioning): S16.4 and S16.5 were already struck, and the
  versioning parts of S16.6, S16.7, and S16.8 are struck above with the reason. What remained, the ACL and ownership
  half, is done as D1 confirms it.
  - **Shared code (D4).** `PepperX.Core.S3.S3AccessControl` decides for the node and Warden: `CheckHeaders`
    (`x-amz-acl` absent, `private`, or `bucket-owner-full-control` accepted; another canned ACL Amazon S3 defines, or
    any `x-amz-grant-*`, not supported; an undefined canned ACL malformed), `CheckPolicy` (an `AccessControlPolicy`
    whose grants are all `FULL_CONTROL` to the `CanonicalUser` its `Owner/ID` names; no grant, a group, an email, a
    lesser permission, or another ID is not supported; no `Owner/ID` or `AccessControlList`, or not XML, or a DTD, is
    malformed), `CheckOwnershipControls` and `CheckObjectOwnership`, `PolicyXml`, `OwnershipControlsXml`, and
    `NodeOwnerId` (`pepperx`). `S3AclVerdictEnum` is its answer. `S3ErrorCodes` gains
    `AccessControlListNotSupported` and `MalformedACLError`.
  - **Allowlist.** `S3Operations` routes `GET`/`PUT ?acl` on a bucket (`GetBucketAcl`, `PutBucketAcl`) and an object
    (`GetObjectAcl`, `PutObjectAcl`), and `GET`/`PUT ?ownershipControls` on a bucket; `IsSupported` and its
    documentation and the `docs/S3_API.md` allowlist table changed together. `TakesVersionId` adds the two object ACL
    operations (Amazon S3 takes `versionId` there): an unknown version is `404 NoSuchVersion`, a delete marker
    `405 MethodNotAllowed`. `DELETE ?ownershipControls` and `DELETE`/`HEAD ?acl` stay `501`.
  - **Node.** `S3AccessControlHandler` (new, `src/PepperX.Server/Api/S3/`). **Library finding (L4):** S3Server 8.1.2
    has `Bucket.ReadAcl`/`WriteAcl` and `Object.ReadAcl`/`WriteAcl` but no ownership controls callback, and its
    `ErrorCode` has no `AccessControlListNotSupported`. Nothing was blocked: the six operations are answered from the
    authenticated request handler, as `PutBucketVersioning` and the lifecycle operations already are, instrumented
    under their own names. `~/Code/S3Server` was not changed; an ownership controls callback and the error code are
    candidates for L4. `S3CodedException` (new, internal) carries the code S3Server cannot express, and
    `AuthenticatedRequestAsync` writes it as S3 XML; the instrumentation records its code as the analytics error kind.
    `x-amz-acl`/`x-amz-grant-*` on `PutObject`, `CopyObject`, `CreateMultipartUpload`, and `CreateBucket`, and
    `x-amz-object-ownership` on `CreateBucket`, are checked in the same handler before `Content-MD5` and before the
    operation, so nothing is stored, no upload starts, and no bucket is created. `PutBucketAcl`, `PutObjectAcl`, and
    `PutBucketOwnershipControls` are document bodies for `S3ContentMd5` (a wrong digest is `400 BadDigest`).
  - **Decisions made during the work.**
    1. A policy body's `Owner/ID` is not compared with `pepperx`: through Warden the owner is the tenant GUID (Q6),
       which a node does not know, and Warden cannot see a `PutObjectAcl` body (only `POST /{bucket}` bodies are
       buffered). The policy must grant `FULL_CONTROL` to the owner it names and nobody else. Written into
       `docs/S3_API.md` as a difference from Amazon S3.
    2. Any `x-amz-grant-*` is refused, even one naming the owner with full control (the plan's accepted set is the two
       canned ACLs and an owner-only body).
    3. `x-amz-object-ownership` on `CreateBucket` (not in the plan): `BucketOwnerEnforced` is accepted, `ObjectWriter`
       and `BucketOwnerPreferred` are `400 InvalidRequest` like `PutBucketOwnershipControls`, anything else
       `400 InvalidArgument`. Without it a client could create a bucket believing it had ACLs.
    4. An undefined canned ACL (`x-amz-acl: everyone`) is `400 InvalidArgument`, Amazon S3's answer, not
       `AccessControlListNotSupported`. `PutBucketAcl`/`PutObjectAcl` with both a header and a body is
       `400 UnexpectedContent`, with neither `400 MissingRequestBodyError`. `UploadPart` ignores `x-amz-acl`, as
       Amazon S3 does.
  - **Split with S15.** S15's table leaves `x-amz-acl` and `x-amz-grant-*` to S16, so they are refused here
    (`S3AccessControlHandler.CheckWriteHeaders`, one call in `AuthenticatedRequestAsync`); S15 should not refuse them
    again. `x-amz-expected-bucket-owner` stays S15's.
  - **Warden (S16.7).** `OperationScopeMap`: `GetBucketAcl` (`ContainerAclRead`) and `GetBucketOwnershipControls`
    (`ContainerOwnershipRead`) need `Container:Read`; `PutBucketAcl` (`ContainerAclUpdate`) and
    `PutBucketOwnershipControls` (`ContainerOwnershipUpdate`) `Container:Update`; `GetObjectAcl` (`ObjectAclRead`)
    `Object:Read`; `PutObjectAcl` (`ObjectAclUpdate`) `Object:Update`. Classification comes from `S3Operations`
    unchanged. Q6: `S3OwnerRewriter` (new, `PepperX.Warden.Core.S3`) replaces the node's owner inside `Owner`,
    `Initiator`, and `Grantee` with the tenant GUID and the tenant name (escaped) in every forwarded body that is
    rewritten: `ListObjects`, `ListObjectsV2`, `ListObjectVersions`, `ListParts`, `ListMultipartUploads`, and now
    `GetBucketAcl` and `GetObjectAcl`. Before this, those listings showed `pepperx` through Warden. A lifecycle rule
    ID or a key named `pepperx` is left alone. `S3RequestState` gains `OwnerName`. A refused `CreateBucket` releases
    Warden's reservation (the node's `400` finishes the create as failed). Refusals are the node's, forwarded: they
    are not Warden decisions, so there is no new audit event (a denied write is audited as any denial).
  - **Tests.** `S3AccessControlCases` (new) in `S3Protocol`, so Durable and Memory: `AclCore`, `AclReads`,
    `AclWrites`, `AclWriteHeaders`, `AclSdk` (AWSSDK.S3, anonymous and with `S3.AllowAnonymous` false, including
    Terraform's `aws_s3_bucket` read order as SDK calls). `BaselineS16AclAndOwnership` rewritten to the new behavior.
    `WardenS3EndToEnd.AccessControl` (new class `WardenS3AccessControlCases`): owners in every ACL and listing are the
    tenant, no body names `pepperx`, a policy read through Warden writes back, refusals and a refused `CreateBucket`,
    a viewer reads but cannot write. `WardenS3` classification and owner-rewrite vectors; `WardenAuthorization` scope
    rows; the end-to-end `501` case moved from `?acl` to `?policy`. External: `T-EXT-73` (new; AWS CLI; `T-EXT-69` before the merge), `T-EXT-63`
    and `T-EXT-67` flipped (s3cmd `info` shows the owner's `FULL_CONTROL`, `setacl --acl-private` accepted,
    `--acl-public` refused), the boto3 and JavaScript scripts' S16 GAP checks became PASS checks, `tests/AwsCliTest.sh`
    and `.bat` gained an ACL and ownership section, `tests/S3cmdClientTest.sh` and `.bat` flipped `setacl`.
  - **Results** (SQLite for the node suites, PostgreSQL on a private instance for the provider run):
    `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`, `S3MultipartMemory`, `S3Versioning`,
    `S3VersioningMemory`, `VersionId` 183 passed, 2 skipped (S01's 2 GiB case), 0 failed; `WardenS3`,
    `WardenS3EndToEnd`, `WardenAuthorization`, `WardenVersioning`, `WardenSigningVectors`, `WardenBreach` on SQLite
    39 of 39; `WardenS3`, `WardenS3EndToEnd`, `WardenAuthorization`, `WardenVersioning` with `--provider postgresql`
    32 of 32; the external cases `T-EXT-01` to `09`, `57`, `59`, `60`, `62` to `69` (AWS CLI, boto3, JavaScript v3, rclone, s3cmd) 40 of 40 across `ExternalClient` and `ExternalClientMemory`. `tests/AwsCliTest.sh` against a Memory node with `S3.AllowAnonymous` false: every ACL
    step passed, 78 of 79 overall (the failure is the SigV4 presigned GET, S18's gap); `tests/S3cmdClientTest.sh`
    22 of 22. The `.bat` scripts follow the `.sh` step for step and were not run (no Windows host). The solution
    builds with 0 warnings apart from NU1903.
  - Surfaces: REST, WebSockets, MCP, storage, both dashboards, SDKs, Grafana (S25), Postman (S29), README, and the
    Docker Hub pages: no change. `docs/S3_API.md` gains an "ACLs and Object Ownership" section, operation rows,
    allowlist and refusal table changes, error rows, and the Warden authorization and owner notes;
    `docs/ANALYTICS.md` names the six operations. CHANGELOG: one `Added` entry that also says which requests now fail.
- 2026-12-12: on S3Server 8.2.x `GetBucketOwnershipControls` is the `Bucket.ReadOwnershipControls` callback; the ACL operations and `PutBucketOwnershipControls` stay pre-routing, with the reasons in the L4 Log.
- 2026-12-12 (L4, S3Server 8.3.3): `PutBucketAcl`, `PutObjectAcl`, and `PutBucketOwnershipControls` are S3Server
  callbacks; `GetBucketAcl` and `GetObjectAcl` stay pre-routing (S3Server writes the grantee type as `p4:type`). With
  neither an ACL header nor a body the answer is now `400 MissingSecurityHeader` (S3Server, Amazon S3's code; to confirm
  under S01.4); `AclWrites` updated. ACL-1 to ACL-4 still match.
- 2026-12-12 (L4, S3Server 8.5.1): `GetBucketAcl`, `GetObjectAcl` (`ReadAcl`), and `PutBucketVersioning`
  (`WriteVersioning`) are S3Server callbacks. ACL-9, ACL-10, VER-1, and VER-2 still match. Two edge cases now follow
  S3Server's order: no `Status` together with MFA is `Illegal...` (was `501`), and a padded `Status` is
  `MalformedXML`. Both are to confirm under S01.4. LC-2 and LC-3 match (no period) and are removed from
  `accepted-differences.json`. See the L4 Log.

## Phase 6: Addressing and authentication

### S17. Virtual-hosted-style addressing

Status: Done (S17.6 moves to S22 and S23) · Depends on: S00, L4

- [x] S17.1 Node: `S3.BaseDomains` (list, default empty; `PEPPERX_S3_BASE_DOMAINS` comma-separated). A request whose
      `Host` is `<bucket>.<base domain>` addresses that bucket; path-style keeps working on every host.
- [x] S17.2 Warden: virtual-hosted requests to a tenant's S3 base domain (today refused with `400 InvalidRequest`) are
      verified against the original `Host`, resolved to the tenant's bucket, and forwarded to the node path-style with
      the backend name. Also a global `DataPlane.S3Protocol.BaseDomains` for base domains shared by all tenants, where
      the tenant comes from the credential.
- [x] S17.3 `Location` headers and error bodies use the addressing style of the request.
- [x] S17.4 Docker: document the DNS (`*.s3.example.com`) and TLS (wildcard certificate) requirements; the compose
      stacks stay path-style by default.
- [x] S17.5 Tests: AWSSDK.S3, boto3, JS v3 with path-style off, against a node and Warden, using a test resolver.
- [x] S17.6 Dashboards' Connect views show the virtual-hosted configuration when base domains are set (S22, S23).
      Node half done by S23 and Warden half by S22.4 (Claude, 2026-12-12).
      Deferred to S22 and S23, which build the Connect views; the settings they read (`S3.BaseDomains`,
      `DataPlane.S3Protocol.BaseDomains`, a tenant's `s3BaseDomain`) exist.

Acceptance criteria: the three SDKs work at their default (virtual-hosted) addressing when a base domain is configured.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch), without changing S3Server (8.1.2, PX-5 unreleased).
  - **Node.** `S3.BaseDomains` (`PEPPERX_S3_BASE_DOMAINS`, comma-separated; default empty, so nothing changes) is
    normalized and validated by the new `PepperX.Core.S3.S3VirtualHost` (lowercase; a leading `*.` or `.` and a
    trailing `.` dropped; no scheme, port, path, wildcard, or IP address). `TryGetBucket` takes the first label of a
    host one label under the longest matching base domain; the base domain itself, IP addresses, and anything else
    are path-style. `S3ProtocolHandler` sets S3Server's `Service.FindMatchingBaseDomain` only when a base domain is
    configured. `CompleteMultipartUpload`'s `Location` is `/{key}` on a virtual-hosted request and `/{bucket}/{key}`
    path-style; error `Resource` already followed the request (S3Server builds it from the request path). The SigV2
    presign check (S18) signs `/{bucket}/{key}` on a virtual-hosted request too, as SigV2 requires; boto3's default
    SigV2 presigned URL failed with `403` until then.
  - **Workarounds to remove once PX-5 ships.** (1) S3Server's `S3Context` treats a `Host` equal to the base domain as
    virtual-hosted with an empty bucket, so the callback returns null for the bare base domain; once PX-5 handles that,
    the callback can return `MatchBaseDomain` unfiltered. (2) Not in PX-5: Watson 8 builds `Url.Full` from the
    listener's bind host (`settings.Hostname`), not the `Host` header, unless the listener binds `*`; so on a node bound
    to an address S3Server never saw `{bucket}.s3.example.com`. A Watson `Routes.PreRouting` hook
    (`S3ProtocolHandler.UseHostHeader`) rewrites `Url.Full` from `Host` when it matches a base domain. Suggest adding
    this to PX-5 (S3Server should read the `Host` header, not `Url.Full`) or a Watson follow-up; then the hook goes.
    L4.4 observations: one callback covers any number of base domains, and keys with `/`, spaces, and `+` parse
    correctly from a virtual-hosted request (T-EXT-85 `a b+c.txt`, the 9 MiB multipart, SDK keys with `/`).
  - **Warden.** `DataPlane.S3Protocol.BaseDomains` (`PEPPERX_WARDEN_S3_BASE_DOMAINS`) holds domains shared by every
    tenant; a tenant's `s3BaseDomain` works too. `S3DecisionHandler` authenticates with the original `Host`, then
    takes the bucket from the host (`VirtualBucket`), marks the request `VirtualHosted`, and reclassifies it as
    `/{bucket}{path}`, so authorization, audit, the header policy, and the path-style forward to the node with the
    backend name are unchanged. The old `400 InvalidRequest` refusal is gone. `S3ResponseRewriter` drops the backend
    bucket segment from `Location` and `Resource` of a virtual-hosted request (`/key`, as the client addressed it).
    `AuthenticationService` also looks up the parent domain of an S3 host as a tenant hint, so another tenant's
    credential on `{bucket}.{tenant s3BaseDomain}` is a `TenantConflict` (`400`), as on the base domain itself. The
    edge buffers `POST /` too, for a virtual-hosted `DeleteObjects`. The Warden test certificate gains `s3.localhost`
    and `*.s3.localhost` SANs.
  - **Tests.** Touchstone: `S3Protocol.VirtualHostedAddressing` (AWSSDK.S3 at its defaults through a loopback
    `HttpClientFactory`, `Test.Shared/LoopbackHttpClientFactory.cs`: put, get, head, list, copy, multipart, presign,
    error `Resource`, path-style on the base domain and on 127.0.0.1), `VirtualHostedDefaultOff`, `VirtualHostedRules`,
    `BaselineS17VirtualHosted` (flipped from `BaselineS17PathStyleOnly`: default still path-style, configured
    virtual-hosted); `WardenS3EndToEnd.VirtualHosted` (shared and tenant domains, two tenants with the same bucket
    name isolated, anonymous `403`, cross-tenant `400`, `Resource` without the backend name, path-style still works)
    and `VirtualHostedSdks` (boto3 and JavaScript v3 `s3_trailers` scripts with `--addressing virtual` through Warden
    over TLS with the wildcard certificate, trailers on); `WardenS3.Rewrite`, `WardenSettings.EnvironmentOverrides`.
    External clients: T-EXT-85 (AWS CLI, `addressing_style = virtual`, small, 9 MiB multipart, a key with a space and
    `+`, presign, path-style check, local CLI only), T-EXT-86 (AWSSDK.S3), T-EXT-87 (boto3 `s3_conformance.py
    --addressing virtual --resolve-loopback`), T-EXT-88 (JavaScript v3 `s3_conformance.mjs`, same options); T-EXT-89
    unused. `tests/AwsCliTest.sh` and `.bat` take `--virtual-host`; the boto3 and JavaScript scripts take
    `--addressing` and `--resolve-loopback` (a resolver sending the endpoint's host and its subdomains to 127.0.0.1).
    Results on PostgreSQL (private container): S3Protocol 81 (80 passed, 1 skipped: `BaselineS02LargeGetObject`),
    WardenS3 5/5, WardenSettings 10/10, WardenS3EndToEnd 13/13, ExternalClient 78 (77 passed; T-EXT-54 Newman fails
    on the REST `Write hash` envelope request, `400`, unrelated to S17: no REST or Postman change here). Scripts against
    a node with `BaseDomains` `s3.localhost` and authentication on: `tests/AwsCliTest.sh --strict --virtual-host`
    116/116, path-style on 127.0.0.1 109/109, `tests/boto3/s3_conformance.py --addressing virtual` 25/25; the
    `s3_trailers` scripts through Warden over TLS in `VirtualHostedSdks`. `AwsCliTest.bat` was edited to match but not
    run (no Windows host). Build: 0 warnings apart from NU1903.
  - **To confirm under S01.4.** (1) Amazon S3's `CompleteMultipartUpload` `Location` is an absolute URL
    (`https://bucket.s3.region.amazonaws.com/key`); PepperX returns a relative `/key` (virtual-hosted) or
    `/bucket/key`, which every client tested accepts. (2) Amazon S3's error `Resource` on a virtual-hosted request is
    taken to be the request path (`/key`), as the docs' examples show. (3) A host two labels under a base domain
    (`a.b.s3.example.com`) names bucket `a.b`, as in Amazon S3; PepperX bucket names have no dots, so it is
    `404 NoSuchBucket`.
    **Checked under S01.4 (2026-12-12):** (1) Amazon S3's `Location` is absolute in both styles
    (`https://s3.us-west-1.amazonaws.com/{bucket}/{key}` and `https://{bucket}.s3.us-west-1.amazonaws.com/{key}`), the
    key percent-encoded with `/` as `%2F` (VH-1, VH-2). **Fixed here:** the node returns
    `{scheme}://{Host}/{bucket}/{key}` or `{scheme}://{Host}/{key}`, and Warden replaces the node's origin with the one
    the client addressed (`S3ResponseRewriter.ReplaceOrigin`, `S3RequestState.PublicOrigin`). (2) A `NoSuchKey` error
    carries `<Key>` and no `<Resource>` in either style on Amazon S3, and on PepperX too (VH-3, VH-4), so this
    assumption has nothing to compare for that error. (3) Confirmed: `NoSuchBucket` naming `x.y` (VH-5).
- 2026-12-12: on S3Server 8.2.x (PX-5) the `Host`-header URL rewrite is removed; a listener bound to a specific address serves virtual-hosted requests (`AwsCliTest.sh --strict --virtual-host` against a node bound to 127.0.0.1). A bucket subresource on an object URL is now the bucket request (L4 Log).

### S18. Presigned URLs on a node

Status: Done · Depends on: S00

- [x] S18.1 With `AllowAnonymous=false`, verify SigV4 presigned URLs (`X-Amz-Signature` in the query) against the static
      credential with the shared verifier, the same rules Warden applies (skew 15 minutes, expiry at most 7 days,
      `403 AccessDenied` "Request has expired"). (Claude, 2026-12-12)
- [x] S18.2 Also verify SigV2 query presigning (`AWSAccessKeyId`, `Expires`, `Signature`), since the node accepts SigV2
      in headers (D7). (Claude, 2026-12-12; already held, see Log)
- [x] S18.3 Tests: `aws s3 presign`, boto3 `generate_presigned_url` for `GET` and `PUT`, expired and tampered URLs.
      (Claude, 2026-12-12)
- [x] S18.4 Docs: remove "Presigned URLs are refused" from `docs/S3_API.md` Authentication; CHANGELOG `Added`.
      (Claude, 2026-12-12)

Acceptance criteria: presigned URLs work on a node with authentication on, and a tampered or expired one is refused.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch).
  - **How.** S3Server 8.1.2 verifies only `Authorization` header signatures and SigV2 query signing; a SigV4 presign
    has no `Authorization`, so S3Server found "authentication material" it could not check and answered
    `403 AccessDenied`. New `PepperX.Core.S3.SigV4Presign` (`IsPresigned`, `Verify`, `QueryParameters`,
    `DefaultClockSkewSeconds` 900, `MaxExpirySeconds` 604800) applies Warden's presign rules on top of the shared
    `SigV4.Parse`/`Compute`. The node's new `S3PresignedUrlGate` (`src/PepperX.Server/Api/S3/`) runs as S3Server's
    `PreRequestHandler` only when `AllowAnonymous` is false (so before S3Server's own check): it verifies a SigV4
    presigned request against the static pair, answers a refused one itself (S3 XML error), and for an accepted one
    removes the `X-Amz-*` presign parameters from the parsed query, clears the parsed auth fields, and marks the
    context, which `IsAnonymousRequestAllowed` then allows. Nothing runs for a refused request (a refused presigned
    `PUT` stores nothing; tested). With `AllowAnonymous` true nothing is wired and nothing changes.
  - **Error codes on a node** follow the node's header path, not Warden's: a mismatched signature is
    `403 SignatureDoesNotMatch` (Warden says `AccessDenied`), an unknown access key `403 AccessDenied`. Expired is
    `403 AccessDenied` "Request has expired.", future-dated beyond the skew "Request is not valid yet.", malformed or
    over 7 days `400 AuthorizationQueryParametersError`, header plus presign `400 InvalidRequest`. The credential
    scope's region is not restricted (the node's header path does not restrict it either; the signature covers it).
    `S3ErrorCodes.SignatureDoesNotMatch` added. Warden's `AuthenticationService` was not refactored onto
    `SigV4Presign` (kept S18 node-only); it could be, with its own error codes and limiter.
  - **S18.2 already held** (confirmed by S01's baseline): S3Server verifies SigV2 query signing when
    `EnableSignatureV2` is on, which the node sets with `AllowAnonymous` false. S18 adds tests (valid, expired,
    wrong secret, unknown key) and documents it. boto3's default `generate_presigned_url` against a custom endpoint
    makes SigV2 URLs, which is why boto3 presigning worked before S18.
  - **Tests.** `S3Protocol` and `S3ProtocolMemory`: `PresignedUrls` (AWSSDK.S3 `GetPreSignedURL` GET, HEAD, PUT;
    another method, key, tampered signature, added parameter, another algorithm, header plus presign, wrong secret,
    unknown key; time rules with URLs signed by the shared signer: expired, not yet valid, inside the skew, over and
    exactly 7 days; SigV2 valid, expired, wrong secret, unknown key; unsigned still refused; refused PUT stores
    nothing) and `PresignedUrlsAnonymousNode` (default node: nothing verified, as before). S01's
    `BaselineS18Presigned` flipped: a valid SigV4 presigned GET is `200`, a wrongly signed one `403
    SignatureDoesNotMatch`; the SigV2 rows are unchanged. `ExternalClient` and `ExternalClientMemory`:
    `T-EXT-74` (`T-EXT-S18-01` before the merge) runs the AWS CLI (`aws s3 presign`) against a node with `AllowAnonymous` false (valid `200`,
    tampered `403`, expired `403` "Request has expired"); named outside the numeric T-EXT range to avoid collisions
    with parallel items. S01's boto3 and JavaScript v3 scripts (`tests/boto3/s3_conformance.py`,
    `tests/aws-sdk-js/s3_conformance.mjs`): the S18 gap check became a normal check (SigV4 presigned GET `200`, and
    on an authenticated node a tampered one `403`). `tests/AwsCliTest.sh` and `.bat` gain `--strict` (implied by the
    Warden options): tampered and expired presigned URL checks, which used to run only through Warden; the `.sh` ran
    62 of 62 against a Memory node with `AllowAnonymous` false. boto3 1.x `generate_presigned_url` checked by hand
    against that node: SigV4 PUT and GET `200`, tampered `403 SignatureDoesNotMatch`, expired `403` "Request has
    expired", SigV2 GET `200`.
  - **Through Warden:** no new `WardenS3EndToEnd` case. A node behind Warden keeps `AllowAnonymous` true (Warden
    forwards its clients' signatures, which the node cannot check), so the gate is not wired there, and Warden's own
    presigned URL verification is already covered by `WardenS3EndToEnd.AwsSdk` and `WardenS3`.
  - **Surfaces.** Node: as above. Warden: no change. REST, WebSockets, MCP, storage, dashboards, SDKs, analytics,
    Postman: no change (no new fields, operations, or settings). Docs: `docs/S3_API.md` (new Presigned URLs section
    under Authentication; "Presigned URLs are refused" removed), `README.md`, both `DOCKERHUB_README.md` files,
    `S3Settings.AllowAnonymous` XML doc. CHANGELOG `Added`.
- 2026-12-12 (claude, integration of S03, S05, S08, S15, S16, S18): with S08's `response-*` overrides, boto3's
  default (SigV2) presigned link with `response-content-disposition` got `403 SignatureDoesNotMatch` on a node with
  `AllowAnonymous` false: S3Server 8.1.2 signs the override values URL-encoded. The gate now verifies SigV2 query
  signing too (`SigV2Presign` in PepperX.Core: decoded sub-resource and `response-*` values, `x-amz-*` headers,
  HMAC-SHA1), with the same errors as before; `S3Protocol.PresignedUrls` gained the override and a changed-override
  check, and `tests/boto3/s3_conformance.py` passes against an authenticated node (25 of 25).
- 2026-12-12: on S3Server 8.2.1 both presigned URL versions are verified by S3Server; `S3PresignedUrlGate` keeps only the mixed-authentication refusal, and a scope for another service or date is now `403 SignatureDoesNotMatch` (L4 Log).
- 2026-12-12 (L4, S3Server 8.3.3): `S3PresignedUrlGate` is removed; S3Server answers mixed authentication, a scope
  for another service or date, `X-Amz-Expires=0`, and an expired SigV2 URL as Amazon S3 does (PRE-1 to PRE-7 match).

### S19. Chunk and trailer signature verification

Status: Done (the S27 cost benchmark stays with S27) · Depends on: S00, S05 · Q5 answered

- [x] S19.1 Shared validating decoder: verify each chunk's signature in the chain from the seed signature, and the
      trailer signature (`x-amz-trailer-signature`) for `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER`; a failure is
      `403 SignatureDoesNotMatch` and nothing is committed. (Claude, 2026-12-12)
- [x] S19.2 Node: on when `AllowAnonymous=false` (`S3.VerifyChunkSignatures`, default `true`). (Claude, 2026-12-12)
- [x] S19.3 Warden: verify while forwarding (Q5). On a failure, abort the upstream request so the node sees a truncated
      body and commits nothing (S00.2), and answer the client `403`. `DataPlane.S3Protocol.VerifyChunkSignatures`,
      default `true`. (Claude, 2026-12-12)
- [x] S19.4 Tests: a tampered middle chunk, a tampered trailer, a truncated body, each leaves no object. (Claude,
      2026-12-12; on a node, and through Warden with S19.3.)
- [x] S19.5 Docs: remove the "per-chunk signatures are not verified" caveats from `docs/S3_API.md` and `docs/WARDEN.md`;
      CHANGELOG `Added`. Benchmark the cost (S27). (Claude, 2026-12-12; the benchmark is left to S27, which measures
      the defaults)

Acceptance criteria: a modified chunk anywhere in a streamed upload is refused on a node with authentication and
through Warden.

Log:

- 2026-12-12: the node half is done; the Warden half (S19.3) is Blocked on Q5 and Switchboard SB-12.
  - **Shared code (S19.1, D4).** `PepperX.Core.S3.SigV4ChunkVerifier` holds the chain: `ForRequest(signature, secret)`
    (null unless the payload hash is `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` or `-TRAILER` and the request is
    header-signed), `VerifyChunk(presented, sha256)`, `VerifyTrailer(presented, lines)`, and the static
    `ComputeChunkSignature`, `ComputeTrailerSignature`, `CanonicalTrailer` (each trailer line as sent, without CRLF and
    without the signature line, followed by `\n`). `AwsChunkedStream` gains `SignatureVerifier`: it parses
    `chunk-signature` from each chunk header (it used to ignore the extensions), hashes each chunk's data incrementally
    as it is yielded, verifies the chunk when its last byte and CRLF are read (the terminal chunk before the trailer),
    and the trailer signature before the decoded-length check and `Completing` (so a changed trailer checksum is 403,
    not `BadDigest`). A failure throws the new `AwsChunkedSignatureException` (an `AwsChunkedFormatException` with
    status 403, so it is sticky like the other decoder faults) from that read; the read that returns 0 never happens,
    so the writer commits nothing. No buffering: the bytes of a chunk are passed on before its signature is checked,
    which is safe on the node because nothing is committed before the end of the stream (the Warden design in the SB-12
    plan holds each chunk back instead, since forwarded bytes cannot be recalled). `DrainOnSignatureFailure` reads and
    discards up to N bytes of the rest of the body before throwing; without it a client still sending a large body saw
    a reset connection, not the 403 (the first run of the 3 MiB case failed exactly so).
  - **Rules chosen.** A missing `chunk-signature`, a trailer on `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` (nothing signs
    it), and a missing `x-amz-trailer-signature` on `-TRAILER` (even with no trailer fields) are all
    `403 SignatureDoesNotMatch`; a signed streaming mode on a request without a SigV4 `Authorization` header (SigV2,
    presigned) is refused the same way, since there is no chain to verify. The message names the chunk number. To
    confirm under S01.4: Amazon S3's exact code for a missing chunk signature (`IncompleteSignature` is possible) and
    whether it drains the body before answering.
  - **Node (S19.2).** `S3Settings.VerifyChunkSignatures` (default `true`, `PEPPERX_S3_VERIFY_CHUNK_SIGNATURES`, added to
    the three docker node configs). `S3ProtocolHandler.RequestPayload` attaches a verifier (`ChunkVerifierFor`) when
    `AllowAnonymous` is false and the setting is on, from the `Authorization` header S3Server already verified and
    `S3.StaticSecretKey`, with a 64 MiB drain. `S3ErrorMapper` maps `AwsChunkedSignatureException` to
    `SignatureDoesNotMatch`. `S3UnsignedTrailerAuthenticator.Build` became `internal static` for reuse. This covers
    `PutObject` and `UploadPart`; S10's checksum and S09's `Content-MD5` wrappers pass the same exception through.
  - **Warden (S19.3): why Blocked, and exactly what is missing.** Today Warden verifies the seed signature with the
    tenant credential and forwards the request and body unchanged (no re-signing); the node behind it runs
    `S3.AllowAnonymous` true and has no tenant secrets, so neither verifies chunks or the trailer, and a tampered chunk
    through Warden is stored. Switchboard 7.2.2 gives a decision hook the body only buffered
    (`Hooks.DecisionBodyLimitBytes`, at most 256 MiB; over the limit it streams on unchecked), and nothing can wrap
    the request body stream it forwards (`ClientBodyContent`); that wrap is SB-12 in
    `~/Code/Switchboard/STREAMING_BODY_HOOK_PLAN.md`, a draft, unreleased. Nothing was implemented in Warden: verifying
    only bodies under the buffer limit would delay and hold every small upload in memory and still let a tamperer
    through by sending more, so it would not meet the acceptance criterion, and a `DataPlane.S3Protocol.
    VerifyChunkSignatures` setting with no effect would mislead. With SB-12, Warden needs a streaming wrapper that
    holds one chunk until it verifies (the SB-12 appendix; it can reuse `SigV4ChunkVerifier` and the parsing in
    `AwsChunkedStream`). The alternative in Q5 (verify at the node) would need Warden to pass the node the day's
    derived signing key, not the secret, in a header the node trusts only from `S3.TrustedProxies`; that is a
    maintainer decision, recorded here and not built. `WardenS3EndToEnd.UploadModes` already sends placeholder chunk
    and trailer signatures through Warden and expects `200`; a comment there says S19.3 flips it.
  - **Docs (S19.5, node half).** `docs/S3_API.md`: new "Chunk and trailer signatures" under Upload modes, the
    Authentication and Upload modes caveats replaced, the setting in Listener settings, an Errors row; the Through
    Warden paragraphs now say only Warden does not verify them, and why. `docs/WARDEN.md` (the S3 row) and
    `docs/OPERATIONS.md` (the environment variable) updated. CHANGELOG `Added`. Not done: the benchmark of the cost
    (S27) and removing the Warden caveat (with S19.3).
  - **Tests.** `S3Core` gains `ChunkSignatureVector` (Amazon's published 66560-byte example: the three chunk
    signatures and a decode), `ChunkSignatureTampering` (correct bodies whole and one byte at a time; each chunk with a
    flipped byte, a forged or a missing signature, terminal chunk included, in both modes; a changed, added, or missing
    trailer value or signature; a trailer on the untrailered mode; refusal before the next chunk is read, and sticky;
    the drain with and without a limit; no verifier, no check), and `ChunkSignatureSetting`. `S3Protocol` (Durable and
    Memory) gains `ChunkSignaturesAuthenticated` (raw requests signed by `S3RawSigner`, which gains
    `SignedChunkedTrailerBody`: both modes stored byte for byte; a flipped byte in chunk 20 of a 3 MiB body answered
    403 mid-stream; ten tamperings 403; a truncated body 400 `IncompleteBody`; nothing stored, a refused overwrite
    leaves the object, a refused `UploadPart` is not listed and the correct part completes), `ChunkSignaturesSdk`
    (AWSSDK.S3 at its defaults and with checksums off, asserting it sent `-TRAILER` and plain
    `STREAMING-AWS4-HMAC-SHA256-PAYLOAD`), and `ChunkSignaturesSettingOff`; `BaselineS19ChunkSignatures` is flipped to
    403. `ExternalClient` (both targets) gains T-EXT-98 (AWSSDK.S3 in both signed modes against an authenticated node)
    and T-EXT-99 (`tests/boto3/s3_trailers.py` and `tests/aws-sdk-js/s3_trailers.mjs` against an authenticated node).
    T-EXT-100 is unused.
  - **Results.** `S3Core`, `S3Protocol`, `S3ProtocolMemory`, `S3Multipart`, `S3MultipartMemory`: 234 of 244 passed,
    2 skipped, 8 failed, all eight the S10 assertion "no checksum for a range" in `ChecksumHeader`, `ChecksumTrailer`,
    `ChecksumDefault`, `ChecksumCopy` (both modes). That failure is on `feature/s3` at 28317442 before this item
    (reproduced from a clean export of that commit): since the S02 merge a ranged `GetObject` returns the full-object
    checksum, and the SDKs then fail the range's validation (T-EXT-64 and T-EXT-65 fail only their "GetObject with
    Range" step, for the same reason). Not fixed here; it belongs to S02/S10. `WardenS3`, `WardenS3EndToEnd` on
    PostgreSQL: 21 of 21. `ExternalClient` and `ExternalClientMemory` T-EXT-62, 63, 69, 70, 80, 86, 98, 99: 16 of 16
    (64 and 65 as above). `tests/AwsCliTest.sh --strict` against a node with `S3.AllowAnonymous` false (Memory, ports
    18340 to 18345): 138 of 138. The solution builds with 0 warnings apart from the NU1903 advisories.
  - **Surfaces.** REST, WebSockets, MCP, storage, dashboards, SDKs, analytics, Postman: no change (no new field or
    operation; `SignatureDoesNotMatch` was already an S3 code). Warden: no code change (a test comment).
- 2026-12-12: S19.3 done (the Warden half), with S21.4's `VerifyChunkSignatures`, S22's switch, and S25's Warden
  counter. Q5 resolved: Switchboard 7.3.0 request body filter (SB-12).
  - **Design: hold each chunk until it verifies.** Warden cannot recall bytes it has forwarded, so the other choice
    (stream and abort on failure) would hand the node a failing chunk's data before the abort, safe only as long as
    every node path commits nothing on a cut-short body. Held instead: `S3ChunkSignatureFilter` (new,
    `DataPlane/S3`) is a `GatewayRequestBodyFilterStream` in `Inspect` mode that runs the node's decoder
    (`AwsChunkedStream` with a `SigV4ChunkVerifier`) over a read-ahead buffer and releases bytes only up to the end
    of the last verified chunk: a chunk's header line, data, and CRLF go out once its signature verifies, the
    terminal chunk and the trailer once theirs do, then anything after the trailer passes through unchanged (the
    node handles it as before). The forwarded body is byte for byte what the client sent; Warden does not decode
    for the node. A failure throws `GatewayRequestBodyRejectedException` (403 `SignatureDoesNotMatch` naming the
    chunk, the S3 XML error with `x-amz-request-id` and Warden's CORS headers, audited); Switchboard aborts the
    upstream request, so the node sees a body that ends mid-chunk and stores nothing. A body cut short is 400
    `IncompleteBody` (new `S3ErrorCodes.IncompleteBody`), broken framing 400 `InvalidArgument`. Decoded length,
    checksums, and the trailer's checksum value stay the node's (it runs them after the bytes arrive).
  - **Memory.** The held bytes are one chunk plus one 64 KiB read, reserved from `DataPlane.HookBufferBudgetBytes`
    through `TryReserveBuffer` and grown as a chunk needs; a full budget is 503 `SlowDown` with `Retry-After: 1`, a
    chunk over 64 MiB (`MaxChunkBytes`; the SDKs send 64 KiB to 1 MiB) 400 `InvalidArgument`.
  - **Where the key comes from.** `AuthenticationService` now keeps the verified secret's chain: on a header-signed
    request in a signed streaming mode it sets `AuthenticationOutcome.ChunkVerifier =
    SigV4ChunkVerifier.ForRequest(signature, secret)` (the verifier holds the derived signing key, not the secret).
    `S3DecisionHandler` attaches it (`S3RequestState.ChunkSignatures`, `RequestBodyFilterMode = Inspect`) on every
    forwarded write that carries one, `CreateBucket` included; a signed streaming mode on a presigned request (no
    chain) is refused before forwarding with 403 `SignatureDoesNotMatch`, as on the node.
    `STREAMING-UNSIGNED-PAYLOAD-TRAILER` gets no filter and is forwarded as before (the node checks its checksum).
  - **Settings, live.** `DataPlane.S3Protocol.VerifyChunkSignatures` (default `true`,
    `PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES`, validated and described in the OpenAPI `S3Options`). The S3 endpoint
    always has `Hooks.RequestBodyFilter` on with no route list, and the decision asks for the filter per request,
    so turning the setting off or on through `PUT /v1.0/settings` applies to the next request with no restart.
  - **Telemetry (S25).** `warden_s3_chunk_signatures_total` (`operation`, `outcome` `verified` when the decoder
    finished, `failed` on a signature refusal, presigned refusals included), panel 18 in the "S3 outcomes" row of
    `PepperX.Warden - Protocols` (failures in red).
  - **Switchboard 7.3.0 defect (to fix in the library).** `Switchboard.Core/Policies/RequestBodyFilterRun.cs`,
    `RunAsync`: the call to the registered delegate, `_Plan.Filter(_BuildContext(this), input)`, is wrapped in
    `catch (Exception e)` that always calls `Finish(Error, HookTelemetry.Reason.Exception, e.GetType().Name)` and
    throws `RequestBodyFilterException`; it never tests `e is GatewayRequestBodyRejectedException`. Only `Classify`,
    used for exceptions from reads, maps a rejection to its status. So a rejection thrown from the delegate (as
    `docs/EMBEDDING.md` allows, "throw ... from a read (or from the delegate)", and as the sample
    `BlobDigestFilter.Create` does with a 503 when `TryReserveBuffer` returns null) reaches the client as the
    generic 500 JSON error, not its own status, headers, and body; the V73Unit `FilterException` case covers only a
    generic exception. Reproduced here: with `HookBufferBudgetBytes` 96 KiB, a 503 thrown from `Create` became a 500;
    the same rejection thrown from the first read is a 503. Fix: in that catch, handle
    `GatewayRequestBodyRejectedException` as `Classify` does (record the rejection, validate it, `Finish(Reject)`).
    Workaround here: `S3ChunkSignatureFilter.Create` reserves nothing; the first read reserves and allocates, so a
    full budget is refused from a read. Simplify once the library is fixed.
  - **Tests.** `WardenS3EndToEnd.ChunkSignatures` (new, `WardenS3ChunkSignatureCases`): correct 3 MiB + 17 bodies in
    both signed modes stored byte for byte, a small and an empty body; a flipped byte in chunk 20 refused 403 naming
    chunk 21 with the frontend `Resource`, `x-amz-request-id`, CORS, and an audit row, nothing stored; eleven more
    tamperings (forged, missing, other-secret chunk signatures, terminal chunk, trailer value and signature changed,
    removed, added on the untrailered mode) 403; a truncated body 400 `IncompleteBody`; a refused overwrite leaves
    the object; a tampered `UploadPart` is not listed and the correct part completes; an unsigned-trailer upload with
    a right CRC64NVME 200 and a wrong one 400 `BadDigest` (the node); a presigned `PUT` 200 and a presigned signed
    streaming mode 403; the counter's outcomes. `ChunkSignaturesSdkModes` (AWSSDK.S3 at its defaults and with
    checksums off, asserting `-TRAILER` and plain `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` were sent, and a 12 MiB
    `TransferUtility` multipart upload), `ChunkSignaturesBudget` (96 KiB budget: 503 `SlowDown` with `Retry-After` for
    a 3000-byte and a 2 MiB body), `ChunkSignaturesSettingOff` (off live: a tampered chunk is stored; back on: 403).
    `UploadModes` now expects 403 for its placeholder chunk signatures in the two signed modes, nothing stored.
    `WardenBreach` gains four rows on tenant B's signed streaming `PutObject` altered in transit (a small body, a
    streamed one, re-signed with tenant A's secret, a changed trailer signature): 403 and no leak. `WardenSettings`
    (environment override), `WardenManagement` (default, `PUT`, saved, OpenAPI), `WardenDataPlane` (only the S3
    endpoint has the filter, on every route). The shared tamper helpers in `S3ChunkSignatureCases` became
    `internal`. No new T-EXT IDs.
  - **Results** (private PostgreSQL 17 on 55493, `--provider postgresql`): `WardenS3`, `WardenS3EndToEnd`,
    `WardenAuthorization`, `WardenDataPlane`, `WardenManagement`, `WardenSettings`, `WardenBreach`: 83 of 83.
    `S3Protocol` 148 of 148 (a first run failed one S20 POST policy case on "Error while copying content to a stream", a node-only path this change does not touch; the rerun passed). Through a private Warden (SQLite) and Memory node on 19470 to 19485 with tenant A's
    credential and tenant B's as `--other-access-key`: `tests/AwsCliTest.sh` path-style 181 of 181, `--virtual-host`
    against `http://s3.localhost:19471` 188 of 188. Warden dashboard: lint clean, i18n check (2195 keys) passes,
    Vitest 487 of 487, build succeeds. The solution builds with 0 warnings apart from the NU1903 advisories.
  - **Surfaces.** Warden data plane (filter, authentication, settings, telemetry), Switchboard 7.3.0, Warden
    dashboard (S22), Grafana (S25), docs (`S3_API.md` Through Warden, errors, settings, Monitoring; `WARDEN.md` S3
    row, counters, settings row and sample, environment table; `WARDEN_REST_API.md` settings; `TELEMETRY.md`),
    CHANGELOG (`Added`, `Changed`). Core: the constant `S3ErrorCodes.IncompleteBody`; no node behavior
    change. REST, WebSockets, MCP, storage, node dashboard, SDKs, analytics, Postman: no change.
- 2026-12-12 (L4, Switchboard 7.3.1): `S3ChunkSignatureFilter` reserves its buffers in `Create`, as SB-12's
  follow-up allows. Over `DataPlane.HookBufferBudgetBytes` the upload is `503 SlowDown`, with nothing forwarded
  (`ChunkSignaturesBudget` passes). New beside it: `S3PayloadHashFilter`, for a body larger than 1 MiB with a hex
  `x-amz-content-sha256` (before, its hash was not checked through Warden). Both are created by
  `S3RequestBodyFilter.Create`. The node's `DrainOnSignatureFailure` is unchanged. See the L4 Log.

### S20. Browser-based POST uploads (presigned POST)

Status: Done · Depends on: L3, S08, S18 · Q4 answered

- [x] S20.1 Node: `Object.Post` callback. Evaluate the policy (expiration; `eq`, `starts-with`, `content-length-range`
      conditions on `bucket`, `key`, `Content-Type`, `x-amz-meta-*`, `success_action_*`, and the rest); substitute
      `${filename}` in `key`; store with content headers, user metadata, tags (`tagging` XML), checksum (S10); answer per
      `success_action_status` / `success_action_redirect`. (Claude, 2026-12-12)
- [x] S20.2 Node signature: verified when `AllowAnonymous=false`, skipped otherwise; policy conditions are always
      enforced. (Claude, 2026-12-12)
- [x] S20.3 Node CORS: a browser posting directly to a node needs CORS on the S3 listener. [HUMAN] decide whether the
      node gains an `S3.CorsOrigins` setting or POST uploads are supported only through Warden. Maintainer: add
      `S3.CorsOrigins` (optional, default empty = no CORS). (Claude, 2026-12-12)
- [x] S20.4 Warden: verify the policy signature with the credential named in `x-amz-credential`, authorize
      `Object:Update` on the bucket, evaluate the full policy against the frontend bucket name, then forward with a
      header (`x-pepperx-post-policy-verified`) the node honors only from `S3.TrustedProxies`, telling it to skip policy
      evaluation (it would compare against the backend bucket name). Audit as `PostObject`. (Claude, 2026-12-12)
- [x] S20.5 `S3Operations` and the scope map gain `PostObject`. (Claude, 2026-12-12)
- [x] S20.6 Tests: boto3 `generate_presigned_post` with a size range and a key prefix, a browser-shaped form from a
      page served on another origin through Warden, a policy violation for each condition type, an expired policy.
      (Claude, 2026-12-12)

Acceptance criteria: a web page can upload directly to PepperX with a server-issued policy, and every policy condition
is enforced.

Log:

- 2026-12-12: S20.1, S20.2, S20.4, S20.5, S20.6 done; S20.3 [HUMAN] open (status Blocked).
  - **Shared code (D4).** `PepperX.Core.S3.S3PostPolicy` (parse, evaluate, `CheckLength`), `S3PostForm` (multipart
    parse for Warden, `${filename}`, SigV4 signing key), `S3PostPolicyCondition`, `S3PostException`; new S3 codes
    `EntityTooLarge`, `EntityTooSmall`, `InvalidPolicyDocument`, `MalformedPOSTRequest`,
    `MaxPostPreDataLengthExceeded`, `PreconditionFailed`. The node evaluates with PepperX's parser rather than
    S3Server's `PostPolicy` (bugs below), so Warden and the node give the same answer.
  - **Node.** `Object.Post` registered (`S3ProtocolHandler.PostObject.cs`): policy evaluated in the authenticated
    request handler (before the callback reads the file) unless `x-pepperx-post-policy-verified: true` arrives from
    an `S3.TrustedProxies` peer; `${filename}` (base name) substituted in every field; the `S15` header table, the
    `acl` field (S16/S18), and the D9 envelope refusal applied to the fields; content headers, user metadata, expiry
    fields, `tagging` XML, `Content-MD5`, and checksums (S10, default CRC64NVME) stored; `content-length-range`
    enforced while streaming (`S3PostLengthStream`). S3Server 8.2.1 verifies the signature when
    `AllowAnonymous=false` and answers `success_action_*`.
  - **Warden.** A `multipart/form-data` `POST /{bucket}` is read (Switchboard already buffers `POST /{bucket}` within
    `DeleteObjectsBodyLimitBytes`; a larger form is `400 EntityTooLarge`), authenticated by
    `AuthenticationService.AuthenticateS3PostAsync` (SigV4 from the form; SigV2 `400 InvalidRequest`; malformed
    credential or `x-amz-date` not matching the scope date `400 InvalidArgument`; no policy or a wrong signature
    `403 AccessDenied`; same rate limiting, hints, and audit as header auth), authorized as `PostObject`
    (`Object:Update`), the policy evaluated against the frontend bucket and the form's file length, the header table
    applied with the tenant as owner, and forwarded with the verified header (a client's copy removed). Answers:
    `PostResponse` and `Location` rewritten to the frontend name and Warden's origin, a `303`'s `bucket=` parameter
    rewritten. No new setting (S21.4 owns enable switches).
  - **To confirm under S01.4:** conditions are evaluated on the fields as sent, before `${filename}` substitution
    (AWS documents the variable but not the order); Warden's error codes for a malformed form credential or date
    (`400 InvalidArgument`); the default stored `Content-Type` when the form has none (PepperX stores none and reports
    `application/octet-stream`; AWS documents `binary/octet-stream`); a signed form without a policy (`403` here).
    **Checked under S01.4 (2026-12-12):** corrected: Amazon S3 evaluates the conditions after `${filename}` is replaced
    (POST-1), so the node and Warden now evaluate `S3PostForm.Substituted` fields; a malformed credential is
    `400 InvalidArgument` "the Credential is mal-formed; expecting ..." and another service `400 InvalidArgument`
    "incorrect service ..." (POST-2, POST-4; `S3PostForm.CredentialRefusal`, run by the node in `PreRequestHandler` and
    by Warden), while an `x-amz-date` on another day than the scope date is accepted (POST-3; Warden no longer compares
    them); a form without `Content-Type` stores `binary/octet-stream` (POST-5). A signed form without a policy is
    `500 InternalError` on Amazon S3 (POST-6); PepperX keeps `403 AccessDenied` (accepted difference). Also probed:
    `success_action_status` and `success_action_redirect` match (POST-7, POST-8); `EntityTooLarge` and
    `EntityTooSmall` carry Amazon S3's messages and `MaxSizeAllowed`/`MinSizeAllowed` and `ProposedSize`, which Warden
    now sends and the node cannot (POST-9, accepted, S3Server); an unknown operator is "unknown operation '...'."
    (POST-10) and an object condition with two properties `400 InvalidPolicyDocument` "Invalid Policy: Invalid
    Simple-Condition: Simple-Conditions must have exactly one property specified." (POST-11); both fixed in
    `S3PostPolicy`.
  - **S3Server 8.2.1 `PostPolicy` / POST findings** (reported for 8.3.0; PepperX does not depend on them): (1)
    `${filename}` is replaced with the raw file name, not the base name after the last `/` or `\` as AWS documents;
    (2) the `Content-Disposition` parameter parser treats `\` as an escape inside a quoted `filename`, so a browser's
    `C:\fakepath\a.txt` arrives as `C:fakepatha.txt`; (3) `${filename}` is substituted only in `key`, AWS
    substitutes it in every field (`Content-Disposition`, `success_action_redirect`, metadata); (4)
    `PostPolicy.ParseCondition` takes only the first property of an object condition (`{"acl":"x","bucket":"y"}`
    checks `acl` only), silently dropping the rest; (5) SigV4 POST validation does not check that `x-amz-date` is
    present and matches the credential scope date, nor the scope's service (`s3`), terminator (`aws4_request`), or
    region; (6) an unknown condition operator is `AccessDenied` at evaluation rather than `InvalidPolicyDocument` at
    parse; (7) `PostPolicyCondition.ToString` does not escape quotes in values; (8) `content-length-range` is checked
    only when the caller passes the file length.
  - **Tests.** `S3Core` gains `PostPolicyParse`, `PostPolicyEvaluate`, `PostFormParse`; `S3Protocol` gains
    `PostObjectForm`, `PostObjectRefusals`, `PostObjectPolicy`, `PostObjectAuthenticated` (SigV4 and SigV2, AWSSDK.S3
    `CreatePresignedPostAsync`), `PostObjectTrustedProxy`, and `BaselineS20PostUpload` is flipped; `WardenS3` gains
    the `PostObject` classification row and `WardenAuthorization` the scope-map entry; `WardenS3EndToEnd` gains
    `PostUploads` (a browser-shaped form with `Origin` from another origin, the SDK's presigned POST, `201`/`204`/`303`
    rewritten, preflight, and refusals: wrong signature, expired, another bucket in the policy, key prefix, size,
    viewer, another tenant, SigV2, `GLACIER`, body limit). `ExternalClient` gains T-EXT-120 (`tests/boto3/s3_post_upload.py`,
    `generate_presigned_post` default and `s3v4`, size range and key prefix) and T-EXT-121
    (`tests/aws-sdk-js/s3_post_upload.mjs`, `@aws-sdk/s3-presigned-post` 3.1189.0 added to the lock file), each against
    an anonymous and an authenticated node. Postman: "Post object (browser form upload)" in S3/Objects.
  - **Results.** `S3Core` 27 of 27; `S3Protocol` 135 of 135; `S3ProtocolMemory` 132 of 135 (3 skipped, Durable-only
    as before); `WardenS3` 5 of 5, `WardenS3EndToEnd` 19 of 19, `WardenAuthorization` 15 of 15 (PostgreSQL);
    `ExternalClient` and `ExternalClientMemory`, every S3 case (T-EXT-01 to 16, 62 to 75, 80, 85 to 101, 120, 121) and the Newman run T-EXT-54: 47 of 47 each; `tests/AwsCliTest.sh --strict` against a Memory node with `S3.AllowAnonymous` false (ports 18360 to
    18367): 163 of 163. The solution builds with 0 warnings apart from the NU1903 advisories.
  - **Surfaces.** S3 (node, Warden), docs (`S3_API.md` Browser-based POST uploads, Through Warden; `WARDEN.md`
    `s3Protocol` row), Postman. REST, WebSockets, MCP, dashboards, SDKs, analytics: no change (S20 adds none).
- 2026-12-12: S20.3 done (maintainer: add `S3.CorsOrigins`); S20 Done.
  - **Setting.** `S3.CorsOrigins` (default empty; `PEPPERX_S3_CORS_ORIGINS`, comma-separated). Each entry `*` or
    `scheme://host[:port]` (http/https, no path, query, user info, or wildcard host), checked by `S3Settings.Validate`
    at startup. Empty: nothing is wired and the listener sends no CORS, exactly as before. S3 listener only: the REST
    listener already has its own CORS (always `*`), so nothing changes there.
  - **Shared code (D4).** `PepperX.Core.S3.S3Cors`: origin matching, `Apply`, `PreflightHeaders`, `MergeTokens` (moved
    from Warden's `CorsPolicy`, which now delegates), the S3 lists (`AllowedMethods`, `DefaultAllowedHeaders`,
    `ExposedHeaders`, `ChecksumHeaders`), `EvaluatePreflight`, `IsAllowedRequestHeader`, `ExposedWithUserMetadata`,
    `Validate`. Warden's `S3DecisionHandler` takes its preflight default headers and exposed headers from it, so it
    now also allows `Range`, `x-amz-expected-bucket-owner`, `x-amz-tagging`, `x-amz-acl`, `amz-sdk-*` and exposes
    `Last-Modified`, `x-amz-id-2`, `Accept-Ranges`, `x-amz-expiration`, `x-amz-bucket-region`,
    `x-amz-server-side-encryption`, `Location` (a superset; every S21.2 header is now exposed by Warden, S21.2 left
    for its owner to tick). Warden's preflight still echoes requested headers without checking them (S21.1).
  - **Node.** `S3ProtocolHandler.Cors.cs` sets Watson's `Routes.PreRouting` on S3Server's webserver, so it runs before
    S3Server parses, validates, or authenticates: a preflight (`OPTIONS` + `Origin` + `Access-Control-Request-Method`)
    is answered there without a signature, `200` when the origin is listed, the method is GET/PUT/POST/DELETE/HEAD, and
    every requested header is an S3 request header (`Authorization`, `Range`, `Cache-Control`, `Expires`, `Accept`,
    `Accept-Language`, `X-Requested-With`, `Content-*`, `x-amz-*`, `If-*`, `amz-sdk-*`), with the requested headers
    echoed, Max-Age 600, and `Vary: Origin, Access-Control-Request-Headers, Access-Control-Request-Method`; otherwise
    `403 AccessForbidden` with Amazon S3's "CORSResponse: This CORS request is not allowed..." message, `<Method>`, and
    no CORS headers. Every other request from a listed origin gets `Access-Control-Allow-Origin`, `Vary: Origin` (not
    with `*`), and `Access-Control-Expose-Headers` before S3Server runs, so errors (signature refusals, 404s, POST
    policy refusals, validation errors) carry them too; `S3ObjectHeaders.AddToResponse` adds the object's
    `x-amz-meta-*` names to the exposed list. An `OPTIONS` that is not a preflight goes to S3Server as before.
    Preflights are not recorded in analytics (as the REST listener's are not).
  - **Differences and assumptions (to confirm under S01.4).** The node answers an allowed preflight `200` as Amazon
    S3 documents; Warden answers `204` (unchanged; both are valid for browsers). The node omits `<ResourceType>` from
    the `AccessForbidden` body. No `Access-Control-Allow-Credentials` (signature auth, not cookies), where Amazon S3
    sends `true` for an echoed origin. Amazon S3 also sends `Access-Control-Allow-Methods` on actual responses; the
    node, like Warden, does not.
  - **Tests.** `S3Core` gains `CorsOrigins`, `CorsPreflightRules`; `Settings` gains `S3CorsOrigins` (default, file
    round trip, env override, startup validation); `S3Protocol` gains `CorsPreflight` (unsigned preflight on an
    authenticated node on object, bucket, service; refusals for an unlisted origin, PATCH, a non-S3 header, a
    look-alike origin; non-preflight OPTIONS; `*`), `CorsResponses` (PutObject, GetObject, range, HeadObject with
    `x-amz-meta-*` exposed, ListObjectsV2, DeleteObject, 404, AccessDenied; none for another origin or no origin),
    `CorsUnset` (default: no `Access-Control-*` anywhere), `CorsBrowserPostUpload` (S20 fetch upload: preflight,
    SigV4 policy POST `204`/`201` readable, policy refusal readable, unlisted origin unreadable). No external client
    case (T-EXT-122..124 unused).
  - **Results** (PostgreSQL on a private container): `S3Core` 29 of 29; `Settings` 5 of 5; `S3Protocol` 146 of 146;
    `S3ProtocolMemory` 143 of 146 (3 skipped, Durable-only as before); `WardenS3` 6 of 6, `WardenS3EndToEnd` 21 of
    21, `WardenDataPlane` 4 of 4, `WardenManagement` 13 of 13, `WardenRestEndToEnd` 4 of 4, `WardenMcpEndToEnd` 4 of 4
    (the Warden suites that use the refactored `CorsPolicy`). The solution builds with 0 warnings apart from the
    NU1903 advisories.
  - **Surfaces.** Settings model and env override; docs (`S3_API.md` Listener settings row, new Browser access (CORS)
    section, POST uploads CORS bullet, What is not implemented, Through Warden; `OPERATIONS.md` env table;
    `HIGH_AVAILABILITY.md` OPTIONS row); Docker `node.json`/`memory.json`/`warden/node.json` (`"CorsOrigins": []`).
    Dashboard: no change (it shows no S3 settings; the admin settings route returns the whole settings object, so the
    field appears there). REST, WebSockets, MCP, SDKs, analytics, Postman: no change.
- 2026-12-12 (L4, S3Server 8.3.3): `S3PostLengthStream` is removed (S3Server enforces `content-length-range` as the
  file streams); `EntityTooLarge` now carries `MaxSizeAllowed` and `EntityTooSmall` `ProposedSize` and
  `MinSizeAllowed`, so POST-9 narrows to `large_ProposedSize`. PepperX's policy parser stays (shared with Warden), and
  the pre-request handler keeps Amazon S3's messages for POST-4 and, on a node that verifies signatures, POST-10, where
  S3Server 8.3.3 words them differently (L4 Log). `PostObjectAwsAnswers` asserts S3Server's POST-10 wording on an
  anonymous node and Amazon S3's on a signed one.
- 2026-12-12 (L4, S3Server 8.5.1): the node's POST credential and signed-policy pre-checks, the
  `content-length-range` message rewrite, and its drain of an unread refused body are removed. S3Server 8.4.0 and
  later give Amazon S3's messages, and its `Send` drains with the same bounds. POST-9 matches (the node's
  `EntityTooLarge` carries `ProposedSize`) and is removed from `accepted-differences.json`; POST-6 stays. Probes
  POST-1 to POST-11 match except POST-6 (accepted), and `PostObjectPolicy` passes in both modes. See the L4 Log.

## Phase 7: Warden

### S21. Warden data plane parity

Status: Done · Depends on: each S item it covers

Each behavior item carries its own Warden task. This item holds what cuts across them.

- [x] S21.1 CORS preflight: replace the fixed `_PreflightHeaders` list in `S3DecisionHandler.cs` with an echo of
      `Access-Control-Request-Headers`, validated as header tokens, so `If-Match`, `If-None-Match`, `Content-MD5`,
      `Content-Disposition`, `Cache-Control`, `x-amz-meta-*`, `x-amz-checksum-*`, `x-amz-sdk-checksum-algorithm`,
      `x-amz-trailer`, and `x-amz-decoded-content-length` are allowed. (Claude, 2026-12-12)
- [x] S21.2 CORS exposed headers: add `x-amz-checksum-crc32`, `-crc32c`, `-crc64nvme`, `-sha1`, `-sha256`,
      `x-amz-checksum-type`, `x-amz-mp-parts-count`, `Content-Disposition`, `Content-Encoding`, `Content-Language`,
      `Cache-Control`, `Expires`, `Last-Modified`, and on each forwarded response the response's own `x-amz-meta-*`
      names. (Claude, 2026-12-12; already done by S08, S10, S11, S14, and S20.3, now tested as one list)
- [x] S21.3 Scope map, response rewriting, and audit operation names for every operation added in S14, S16, S20.
      (Claude, 2026-12-12; already done by S14.4, S16.7, S20.4, and S20.5, audited, see the Log)
- [x] S21.4 Settings: `DataPlane.S3Protocol.BaseDomains`, `VerifyChunkSignatures`, `PostObjectEnabled`, with
      validation, environment overrides, and the management API settings routes (S22). (Claude, 2026-12-12;
      `VerifyChunkSignatures` added with S19.3, see the S19 Log)
- [x] S21.5 The tenant breach suite (`WARDEN_PLAN.md` W21.3) gains rows for virtual-hosted requests naming another
      tenant's bucket, `ListBuckets` tokens from another tenant, a POST policy for another tenant's bucket, and
      `ListObjectVersions` across tenants. (Claude, 2026-12-12)
- [x] S21.6 Through-Warden versions of every S01 case pass. (Claude, 2026-12-12; S19's chunk-signature case added
      with S19.3)

Acceptance criteria: every S3 behavior added by this plan works through Warden with tenant isolation intact, and the
breach suite stays green.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch). Audit first: S21.2 and S21.3 were already done by the behavior
  items; S21.1, S21.4, and S21.5 needed work; S21.6 needed one case and a through-Warden script run.
  - **S21.1 (done here).** Warden's S3 preflight was S20.3's `CorsPolicy.PreflightHeaders`: any requested headers
    echoed unchecked, `OPTIONS` allowed, `204`. It now calls `S3Cors.EvaluatePreflight`, the rule a node's
    `S3.CorsOrigins` uses (D4), with a new optional `exposedHeaders` argument so Warden keeps exposing `Retry-After`:
    `200` (Amazon S3's status; the node already answered `200`) with the requested headers echoed when the origin is
    listed, the method is `GET`/`PUT`/`POST`/`DELETE`/`HEAD`, and every requested name is an HTTP token S3 takes
    (`Authorization`, `Range`, `Cache-Control`, `Expires`, `Accept`, `Accept-Language`, `X-Requested-With`, `Content-*`,
    `x-amz-*`, `If-*`, `amz-sdk-*`); otherwise `403 AccessForbidden` with Amazon S3's message, `<Method>`, and no CORS
    headers. `S3Cors.ForbiddenXml` (new) writes that body for both; the node's inline copy now calls it. The
    `_PreflightHeaders` and `_PreflightMethods` constants are gone. The REST, MCP, and management preflights keep
    `204`; they are not S3.
  - **S21.2 (already done).** `S3Cors.ExposedHeaders` (S20.3), merged with `CorsPolicy.ExposedHeaders`, already
    carried every listed header, and `S3Cors.ExposedWithUserMetadata` adds each forwarded response's `x-amz-meta-*`
    names (S08). Now asserted as one list in `WardenS3EndToEnd.DataPlaneParity`.
  - **S21.3 (already done).** Every operation name `S3Operations.Match` returns has a row in
    `OperationScopeMap.BuildS3` (checked by diffing the two). S14 adds no operation (`partNumber` is `GetObject` and
    `HeadObject`, `Object:Read`, S14.4); S16's six ACL and ownership operations have their own request types
    (`ContainerAclRead`, `ContainerAclUpdate`, `ContainerOwnershipRead`, `ContainerOwnershipUpdate`, `ObjectAclRead`,
    `ObjectAclUpdate`; S16.7) and owner rewriting in their bodies (Q6); `PostObject` maps to `ObjectWrite`
    (`Object:Update`), so an audit record's request type is the logical operation shared with REST and MCP, and the
    S3 name is in the request history tag `s3.operation` (S20.4, S20.5). Its `PostResponse` and `Location` are
    rewritten (S20.4). No change.
  - **S21.4 (done here).** `BaseDomains` already had validation (`S3VirtualHost.Validate`) and
    `PEPPERX_WARDEN_S3_BASE_DOMAINS` (S17). New: `DataPlane.S3Protocol.PostObjectEnabled` (default `true`;
    `PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED`, `true`/`false`/`1`/`0`); `false` refuses a form upload with
    `403 AccessDenied` "Browser-based POST uploads are turned off on this endpoint.", audited, after authentication and
    before the bucket is resolved. **Finding:** `PUT /v1.0/settings` reported `dataPlane.s3Protocol` changes in
    `appliedLive` (they are not listener settings), but `S3DecisionHandler` held the startup `S3Options` instance and
    the running settings were never updated, so nothing changed until a restart. The handler now reads its options
    through a `Func<S3Options>` (`() => _Settings.DataPlane.S3Protocol`; the `S3Options` constructor stays for
    tests), and `SettingsRoutes` copies `DataPlane.S3Protocol` into the running settings once the data plane accepted
    the change. Readable and writable through the existing routes (camelCase `dataPlane.s3Protocol.*`); an invalid
    base domain is `400 InvalidSettings` naming the field. S22.1 still owns the OpenAPI schema and the dashboard.
  - **S21.5 (done here).** `WardenBreach.S3` gains, for tenant B's bucket by frontend and backend name: virtual-hosted
    `GetObject`, `PutObject`, `ListObjectsV2`, `ListObjectVersions`, and `DeleteBucket` on a shared base domain and on
    tenant B's own `S3BaseDomain` (AWSSDK.S3 virtual-hosted through the loopback resolver); `ListBuckets` with tenant
    B's real continuation token and with one forged for B; and POST uploads whose policy names B's bucket, posted to
    B's frontend name, to B's backend name, and to A's own bucket. `ListObjectVersions` path-style across tenants was
    already there (V13). Every attempt must fail, leak nothing, and leave an audit failure. **Finding:** a refused
    `ListBuckets` token was not audited, so the token rows failed; Warden now audits it (`400`, "not issued to the
    caller's tenant"). The answer is unchanged.
  - **S21.6.** The S01 baseline cases (`S3BaselineCases`) each have a through-Warden counterpart: S02
    `WardenS3EndToEnd.LargeGetObject`; S03 `DeleteObjectIdempotent`; S04 `ListBucketsPaging`; S05 `UploadModes`,
    `UploadModesSdks`; S08 `ObjectHeaders`; S09 `ContentMd5`; S10 `Checksums`; S11 `MultipartChecksums`; S12
    `ConditionalReads`; S13 `ConditionalWrites`; S14 `PartReads`; S15 `HeaderPolicy`; S16 `AccessControl`; the
    versioning probes `WardenVersioning`; S17 `VirtualHosted`, `VirtualHostedSdks`; S18 the presigned URLs in
    `AwsSdk`; S20 `PostUploads`. S19's chunk-signature case waits on S19.3 (out of scope here); S29's wording case has
    no Warden form. The S01 client scripts' Warden mode was run for the first time (S01.2 had written it): a private
    Memory node behind a private Warden (SQLite, ports 18620 to 18636, base domain `s3.localhost`), two tenants
    provisioned through the management API (each user and credential needs a `TenantAdmin` grant; `isTenantAdmin`
    alone gives no data permission).
  - **Tests.** `WardenS3EndToEnd.DataPlaneParity` (new, `WardenS3ParityCases.cs`): the S21.1 preflight (echo, `Vary`,
    Max-Age, defaults) and refusals (a non-S3 header, a name that is not a token, `PATCH`, `OPTIONS`, another
    origin, a look-alike origin), the S21.2 exposed list with two `x-amz-meta-*` names and no CORS for another
    origin, and S21.4 through `PUT /v1.0/settings` (POST upload `204`, turned off live: `403` audited and nothing
    stored, back on: `204`; an invalid base domain refused; a base domain set live makes a virtual-hosted request
    work, then cleared). `WardenSettings.EnvironmentOverrides` covers the new variable. Seven existing S3 preflight
    assertions moved from `204` to `200`.
- **Results** (PostgreSQL 17 in a private container on 5497, `--provider postgresql`): `WardenS3`,
    `WardenS3EndToEnd` (including the 3 GiB `LargeGetObject`), `WardenAuthorization`, `WardenDataPlane`,
    `WardenManagement`, `WardenVersioning`, `WardenBreach`, `WardenSettings`, `WardenRestEndToEnd`,
    `WardenMcpEndToEnd`: 90 of 90. `S3Protocol`, `S3Core`, `Settings`: 180 of 180. Through the private Warden
    (tenant A's credential, tenant B's as `--other-access-key`): `tests/AwsCliTest.sh` path-style 181 of 181, and
    `--virtual-host` against `http://s3.localhost:18632` 188 of 188. The rclone, s3cmd, and MinIO scripts were not run
    through Warden (their clients run in Docker, which cannot reach a Warden bound to 127.0.0.1). The solution builds
    with 0 warnings apart from the NU1903 advisories.
  - **Assumptions (to confirm under S01.4).** Amazon S3 sends `Access-Control-Allow-Credentials: true` for an echoed
    origin and `Access-Control-Allow-Methods` on actual responses; Warden, like the node, sends neither (S20.3).
  - **Surfaces.** Warden S3 (CORS, settings, audit), docs (`S3_API.md` Through Warden: preflight rules, the
    `postObjectEnabled` refusal row, live settings; `WARDEN.md` config sample, `s3Protocol` row, environment table;
    `WARDEN_REST_API.md` live fields), CHANGELOG (`Added` the setting; `Changed` the preflight, live settings, audited
    tokens). Node: `S3ProtocolHandler.Cors.cs` uses the shared `ForbiddenXml`, no behavior change. REST, WebSockets,
    MCP, storage, node dashboard, SDKs, analytics, Postman: no change. The Warden dashboard settings view is S22.2.

### S22. Warden dashboard and management API

Status: Done · Depends on: S21

- [x] S22.1 Management API: the new data-plane settings readable and writable through the existing settings routes,
      documented in `docs/WARDEN_REST_API.md` and the OpenAPI document. (Claude, 2026-12-12)
- [x] S22.2 Warden dashboard (`dashboard/warden/src`) Settings: an S3 section for base domains, chunk-signature
      verification, and POST uploads, with help text linking to `docs/S3_API.md`. (Claude, 2026-12-12; chunk-signature
      verification was shown as "Not available yet" until S19.3, now a live switch)
- [x] S22.3 Tenant pages: the tenant's S3 base domain shown with the resulting virtual-hosted endpoint.
      (Claude, 2026-12-12)
- [x] S22.4 Connect view and credential detail: copy-paste snippets for the AWS CLI, boto3, JS v3, and AWSSDK.S3 in
      path-style and virtual-hosted form, presigned URL and presigned POST examples. (Claude, 2026-12-12)
- [x] S22.5 Audit and request-history filters list the new S3 operation names and error codes. (Claude, 2026-12-12;
      request history records no operation name or error code, see the Log)
- [x] S22.6 i18n: every new string in all six languages (`en`, `de`, `es`, `fr`, `ja`, `zh`); `dashboard/warden/PARITY.md`
      and `ROUTES.md` updated; dashboard tests and QA scripts. (Claude, 2026-12-12)

Acceptance criteria: an administrator can configure and find everything this plan adds to Warden without editing
`warden.json`.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch), on top of S21 (`30fc5a8a`).
  - **S22.1 (management API).** The settings routes already read and wrote `dataPlane.s3Protocol` (S21.4); the
    OpenAPI document described both as an untyped `object`. Now `GET /v1.0/settings` answers and `PUT` takes the
    `WardenSettings` schema, built by reflection like the model schemas (every section, plus `overriddenFields`, GET
    only), and `dataPlane.s3Protocol` is `S3Options` with a description on every field (`SettingsRoutes.AddSchemas`,
    called from `WardenServer.AddSchemas`). **Finding:** a refused field inside a nested section was named
    `DataPlane.BaseDomains` (top section plus the exception's parameter); it is now located in the patch and named in
    full, `DataPlane.S3Protocol.BaseDomains`. `docs/WARDEN_REST_API.md` gains "S3 data plane settings" (fields,
    defaults, environment variables, an example, live application, the OpenAPI schemas).
  - **S22.2 (Settings).** System > Settings shows an S3 card first for `dataPlane.s3Protocol`; the generic sections
    leave those paths out. Shared base domains are a textarea, one per line (commas accepted), with an error naming
    entries the server will refuse and a hint showing how others are normalized; POST uploads and regions keep the
    generic controls; every field has help text and a link to the matching `docs/S3_API.md` section. The
    chunk-signature switch does not exist until S19.3 (Q5, Switchboard SB-12), so the card shows it disabled with
    "Not available yet" and why; if the setting appears in a later server, the card renders it as a checkbox.
    Environment-overridden fields are read-only, as elsewhere.
  - **S22.3 (Tenants).** The Tenants table gains an S3 endpoint column (`http://{bucket}.{s3BaseDomain}:8001`, on the
    S3 port from `config.json`), and the tenant form's help text now says `<bucket>.<domain>` (it said
    `<tenant>.<domain>`, which was wrong) and that a wildcard DNS name is needed.
  - **S22.4 (Connect and credential detail).** Warden had no Connect view (the copied PepperX one is unrouted), so a
    new Data tab, Connect (`/dashboard/data/connect`, anyone signed in), shows the active tenant's endpoints:
    path-style, and virtual-hosted for the tenant's `s3BaseDomain` (from `GET /v1.0/tenants/{t}`) and each shared base
    domain (from `GET /v1.0/settings`, system administrators only; anyone else is told shared domains come from the
    administrator). Inputs for access key, region (the first of `regions`), bucket, key, addressing style, and base
    domain drive snippets for the AWS CLI, boto3, JavaScript v3, and AWSSDK.S3, each with everyday calls, a presigned
    URL (the CLI's `s3 presign`, `generate_presigned_url`, `getSignedUrl`, `GetPreSignedURLAsync`), and a presigned
    POST (`generate_presigned_post`, `createPresignedPost`, `CreatePresignedPostAsync`; the CLI has none and says so).
    The secret never appears: snippets read `AWS_SECRET_ACCESS_KEY`. With POST uploads off the page warns. The same
    panel opens in a dialog from a new "S3 connection" row action on a tenant (its base domain) and on a credential
    (its access key, and the tenant's domain). Warden's S3 port as clients reach it is a new `config.json` field,
    `s3Url` (default `http://127.0.0.1:8001`; `WARDEN_S3_URL` in the dashboard image and compose).
  - **S22.5 (filters).** The audit lists took no request type or status filter, and `GET` ignored `protocol` (only the
    `AuditQuery` body had it). Now both the tenant and system lists take `protocol`, `requestType` (exact match), and
    `statusCode`, and `AuditQuery` has `requestType` and `statusCode` (`AuditFilter`, `AuditFilterSql`, shared by the
    three providers). S3 operations are audited under their logical request type (`ObjectWrite` for `PutObject` and
    `PostObject`, `ContainerAclRead` for `GetBucketAcl`, S21.3), so the Audit page's request type filter lists every
    S3 request type labelled with its S3 operation names (`src/warden/s3.js`, `S3_REQUEST_TYPES`, from
    `OperationScopeMap.BuildS3`), the status filter lists the S3 statuses labelled with the S3 error codes that
    produce them (`S3_STATUS_CODES`, from `docs/S3_API.md`), and Protocol, Request type, and Status code are
    available as columns. **Not done, by design:** request history entries for the data plane come from Switchboard's
    request summary and carry no operation name or error code (the `s3.operation` history tag stays in Switchboard),
    so its filter cannot list operations; the status field there suggests the S3 statuses with their error codes
    instead. Recording the S3 operation in request history needs a column and a migration in three providers: a
    follow-up, not taken here.
  - **S22.6.** 45 new or changed keys in all six Warden catalogs (`warden.s3.*`, `warden.settings.s3.*`,
    `warden.pages.connect.*`, `nav.connect`, `actions.s3Connect`, two fields, the corrected `help.s3BaseDomain`).
    `ROUTES.md` (Connect row and tab, the tenant, credential, audit, request history, and settings rows), `README.md`
    (`s3Url`, S3 overview), `PARITY.md` (Warden's own `ConnectView` is not the copied one; no copied file changed).
    `qa/warden-smoke.mjs` and `qa/warden-live.mjs` visit `data/connect`, and the smoke mock answers
    `GET /v1.0/settings` so the S3 card renders. `.form-grid` no longer adds the stacked-form margin to every field
    after the first (Warden's own CSS), which had pushed fields in a grid row out of line.
  - **Tests.** Dashboard: new `src/warden/__tests__/s3.test.jsx` (15 cases: domain normalization and validation,
    endpoints in both styles, every client and topic in both styles with the secret read from the environment, the
    request type and status lists, labels in every locale; the S3 card's controls, links, single rendering, hints,
    and the exact `PUT` body; an overridden field locked; Connect for a system administrator and a viewer, style,
    domain, and client switching, the POST-off warning; the tenant column and dialog; the credential dialog; the audit
    filters' query parameters; the request history suggestions); `navigation.test.jsx` counts 31 pages and the
    viewer's Data tabs include Connect. C#: `WardenManagement.S3Settings` (read, write both fields, saved normalized,
    a bad domain refused naming the nested field with the file unchanged, a tenant administrator refused, the
    OpenAPI schemas and descriptions) and `WardenManagement.AuditFilters` (request type, status, protocol, combined,
    system and tenant routes, `tenantId`, enumerate, `400` for a bad status or protocol, documented parameters). The
    live application of `dataPlane.s3Protocol` stays covered by `WardenS3EndToEnd.DataPlaneParity` (S21); the
    management fixture runs no data plane, so there the fields are reported as restart-required.
  - **Results** (PostgreSQL 17 in a private container on 55422, `--provider postgresql`): `WardenManagement` 15 of 15,
    `WardenSettings` 10 of 10, `WardenAuthorization` 15 of 15, `WardenS3` 6 of 6, `WardenS3EndToEnd` 22 of 22
    (including the 3 GiB `LargeGetObject`), and as regression checks `S3Protocol` 148 of 148 and `WardenDataPlane` 4 of 4. Dashboard: `npm run lint` clean, `npm test` 487 of 487 (32
    files), `npm run i18n:check` 2197 keys clean, `npm run build` passes, `qa/warden-smoke.mjs` 16 pages in light and
    dark at 1280 px. The solution builds with 0 warnings apart from the NU1903 advisories.
  - **Surfaces.** Warden management API (settings OpenAPI, nested field names, audit filters), Warden dashboard, docs
    (`WARDEN_REST_API.md`, `S3_API.md` Through Warden, `docs/DOCKERHUB_README.md` for `WARDEN_S3_URL`), Docker
    (`docker/warden/dashboard/`, `compose.warden.yaml`), CHANGELOG (`Added` the dashboard, the audit filters, the
    settings schema; `Fixed` the nested field name and the ignored `protocol` filter). Node, Warden data plane, REST,
    WebSockets, MCP, storage, node dashboard, SDKs, analytics, Postman: no change. S24 (SDKs) can take the audit
    filters and the settings schema from the OpenAPI document.
- 2026-12-12 (with S19.3): the Settings card's chunk-signature switch is live. `SettingsView.jsx` drops the "Not
  available yet" branch, so `dataPlane.s3Protocol.verifyChunkSignatures` renders as the generic checkbox (read-only
  when an environment variable overrides it); the `notYet` and old label keys are gone and the help text is rewritten
  in all six catalogs (it names the 403 and what `false` leaves checked). `s3.test.jsx` asserts the box is checked,
  enabled, and saved as `false`; `qa/warden-smoke.mjs` and `ROUTES.md` follow. Results in the S19 Log.

## Phase 8: Product surfaces

### S23. Node dashboard

Status: Done · Depends on: S07, S08, S10, S14, S17

- [x] S23.1 Objects view detail: user metadata, content headers, checksum (algorithm, value, type), part count, with
      `x-amz-meta-` names shown as S3 clients see them.
- [x] S23.2 Upload dialog: optional `Content-Disposition`, `Cache-Control`, `Content-Encoding`, user metadata rows,
      sent through the REST fields from S07.
- [x] S23.3 Uploads view (in-progress multipart): checksum algorithm and type per upload, per-part checksums in the
      part list.
- [x] S23.4 Settings view: the new `S3` and `Storage` settings (`BaseDomains`, `DefaultChecksumAlgorithm`,
      `VerifyChunkSignatures`, `AttestEncryptionAtRest` if Q3 keeps it, `MaxUserMetadataBytes`) with validation
      matching the server.
- [x] S23.5 Connect view: S3 snippets updated (virtual-hosted when configured, checksum defaults, presign).
- [x] S23.6 Analytics: new operation names in filters and in the Errors panel (`PreconditionFailed`, `BadDigest`,
      `InvalidDigest`, `MetadataTooLarge`, `AccessControlListNotSupported`, `InvalidStorageClass`,
      `ConditionalRequestConflict`, `SignatureDoesNotMatch`); `304` shown as a success.
- [x] S23.7 Mock data (`dashboard/src/utils/analyticsMock.js`), tests, i18n in six languages, `dashboard/qa`.

Acceptance criteria: everything an S3 client can now set on an object is visible in the dashboard, and settable from
the upload dialog.

Log:

- 2026-12-12 (Claude): Follow-up for S25.1: the development analytics mock (`dashboard/src/utils/analyticsMock.js`)
  now carries the S3 operations S25 split out, `ObjectReadPart` and `ObjectExistsPart`, and the names a request
  refused before its operation runs is recorded under (`CreateMultipartUpload`, `ObjectWriteTagging`, with
  `UploadPart` and `PostObject` already there); `s3Surfaces.test.jsx` checks them and that S3Server's old names
  (`ObjectCreateMultipartUpload`, `ObjectWriteTags`, `ObjectUploadPart`) are absent. Dashboard lint clean, tests 13
  files, 328 passed, build clean. CHANGELOG (`Changed`).
- 2026-12-12 (claude): done in two commits. Server (bf2f90c2): `GET /v1.0/settings` gains an `S3` block
  (`S3SettingsView`), `PUT /v1.0/settings` takes `S3BaseDomains` (validated by `S3VirtualHost.Validate`, restart:
  the S3 handler reads base domains once), `S3DefaultChecksumAlgorithm` (`Crc64Nvme` or `None`),
  `S3VerifyChunkSignatures`, `S3AttestEncryptionAtRest`, and `MaxUserMetadataBytes` (0 to 8192), all live; the REST
  multipart listings return `ChecksumAlgorithm`, `ChecksumType`, and per-part `Checksum`; docs/REST_API.md updated.
  Dashboard (863ad15d): S23.1 to S23.7 as listed, new `utils/objectAttributes.js`, `utils/s3Settings.js`,
  `utils/s3Snippets.js`, `components/ObjectAttributes.jsx`, `components/S3Settings.jsx`, an S3 card on the Connect
  (Clients) page; all strings in the six catalogs; `dashboard/qa/modals.mjs` opens the upload dialog's S3 section and
  checks an object's S3 details, `locales.mjs` covers the Uploads and Clients pages. Tests: RestApi 25/25 (new
  `SettingsS3`, `MultipartChecksumFields`) on PostgreSQL; dashboard lint clean, vitest 328/328 (21 new in
  `s3Surfaces.test.jsx`), build clean. Decisions: non-ASCII user metadata values are sent RFC 2047 encoded, as the
  AWS SDKs do, and shown decoded; content headers must be US-ASCII in the dialog; the S3 fields are set at upload only
  (the REST metadata update keeps them, as S3 does), and the edit dialog says so; the part layout is shown as a part
  count, since `PartSizes` is not in the REST JSON. S23.6 needed no filter change: the operation and error filters
  come from the node's analytics catalog, so the mock, the `304` tone, and a help line on the status-code chart
  cover it. Open: the Playwright qa sweep was not run against a live node in this session (scripts syntax-checked
  only); if S25 adds a status class for `304` it needs an `analytics.statusClass.*` label.

### S24. SDKs

Status: Done · Depends on: S07, S13, S22

The PepperX SDKs do not wrap S3; consumers use the AWS SDKs (`sdk/README.md`, "S3, Redis, and MCP"). They change where
the shared object model and REST change, and their documentation carries the S3 guidance.

- [x] S24.1 C#, JS, Python object models: `UserMetadata`, content headers, `Checksum`, `PartCount`. (Claude, 2026-12-12)
- [x] S24.2 Write options: user metadata, content headers, `IfMatch`, `IfNoneMatch`; read options: `IfNoneMatch`,
      `IfModifiedSince` with a typed "not modified" result; typed errors for `412` and `409`. (Claude, 2026-12-12)
- [x] S24.3 WebSocket and MCP clients: the same fields. (Claude, 2026-12-12; the SDKs have no MCP client, see the Log)
- [x] S24.4 Warden management clients: the new data-plane settings and tenant base domain fields. (Claude, 2026-12-12;
      the tenant fields were already there; the S22 audit filters added)
- [x] S24.5 `sdk/fixtures` updated (analytics catalog with the new operation names, models). (Claude, 2026-12-12)
- [x] S24.6 `sdk/README.md` and each SDK README: an "Using S3" section with tested configurations for AWSSDK.S3, boto3,
      and `@aws-sdk/client-s3` against a node and through Warden (path-style or virtual-hosted, region, checksum
      defaults, presigned URLs, conditional writes as a lock). (Claude, 2026-12-12)
- [x] S24.7 `examples/` in each SDK: one S3 example using the AWS SDK of that language, run by the SDK's test harness. (Claude, 2026-12-12)
- [x] S24.8 Each SDK's tests cover the new fields and conditional writes against a live server. (Claude, 2026-12-12)

Acceptance criteria: each SDK round-trips the new fields over REST, and each SDK's S3 example runs green in its harness.

Log:

- 2026-12-12 (Claude): Follow-up to finding (4) below (Warden audits a denied S3 `PutObject` but not a successful
  one): intended, and the same on every protocol. Warden writes no audit record for a successful data-plane object
  request on REST, WebSockets, RESP, MCP, or S3; the only data-plane successes it audits are container lifecycle
  (`ContainerProvisioned`/`ContainerDeleted` from `ContainerProvisioningService` and `S3DecisionHandler.AuditBucketAsync`)
  and permanent version deletes (`ObjectVersionDeleted`, `VersionDeleteAudit`); denials and refusals are
  `AuthorizationDenied`. There is no audit event type for an object write (`AuditEventTypeEnum`). Successful requests
  are in request history. No behavior changed; `docs/WARDEN.md` (Accounting) and `docs/WARDEN_REST_API.md` (Audit)
  now state it explicitly; CHANGELOG (`Changed`). `WardenS3EndToEnd` and `WardenAuthorization` on PostgreSQL: 42
  of 42 (rebased on `156fd5f9`).
- 2026-12-12 (Claude): Follow-up to finding (3) below: REST `GET` and `HEAD` now send a user metadata value or
  content header that is not printable US-ASCII RFC 2047 encoded (`S3ObjectHeaders.HeaderSafe`, as S3 does), and a
  raw REST `PUT` stores a wholly RFC 2047 encoded `x-pepperx-user-*` value decoded (new
  `S3ObjectHeaders.HeaderDecode`; B and Q, UTF-8, US-ASCII, ISO-8859-1; malformed or partly encoded values stored as
  sent; content headers stored as sent). The S3 write side is unchanged (stores what the client sent, as Amazon S3
  does). The three SDKs decode RFC 2047 user metadata on REST reads (C# `Rfc2047`, JavaScript `decodeRfc2047`,
  Python `_decode_rfc2047`) with a shared fixture `fixtures/objects/read-rfc2047.json`; their live non-ASCII cases
  now expect the exact value. `docs/REST_API.md`, the SDK READMEs, and the CHANGELOG (`Fixed`) updated. Results:
  `RestApi` and `RestApiMemory` 52 of 52 (new case `UserMetadataRfc2047` in both); C# SDK build 0 warnings, offline
  153 cases, 86 passed, 67 skipped, 0 failed; JavaScript lint, typecheck, build clean, offline 179 passed, 70
  skipped, 0 failed; Python `ruff check` and `mypy pepperx` clean, offline 237 passed, 69 skipped, 0 failed. SDK
  live suites not rerun.
- 2026-12-12 (Claude): Done on `feature/s3` (worktree branch from `c1c58027`), in five commits: fixtures
  (`05cc2c6a`), JavaScript (`685c8107`), Python (`48402209`), C# (`749c9c0c`), and `sdk/README.md` with the
  CHANGELOG (`688dc20d`). No package version changed (0.3.0; S30).
  - **Fixtures (S24.5).** Captured from a live Memory node and Warden built from this branch: `fixtures/objects/`
    (metadata with every new field, a multipart object with `PartCount` and a composite checksum, a non-ASCII value
    written through the JSON form, a REST read with the attribute headers, `304` and `412` reads, `412`, `404`, and
    `501` writes, a `409` conflict body, a WebSocket read), `fixtures/warden/` (settings with `dataPlane.s3Protocol`,
    the invalid base domain error, an audit page filtered by `protocol`, `requestType`, and `statusCode`), and in
    `fixtures/analytics/` the S25 names (`ObjectReadPart`, `ObjectExistsPart`, `PostObject`, the ACL and ownership
    operations, and `CreateMultipartUpload` and `UploadPart` as recorded for refused requests), `304` and `412`
    status rows, and a real error-kind breakdown (`PreconditionFailed`, `AccessControlListNotSupported`,
    `InvalidPartNumber`). Each SDK's offline tests parse them.
  - **Models and options (S24.1, S24.2).** Object metadata gains `UserMetadata`, the five content headers
    (`ExpiresHeader` for `Expires`), `ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType` (lenient: unknown values
    kept), and `PartCount`; REST and WebSocket read results gain the user metadata and content headers. Writes take
    them: REST as headers on the streaming `PUT` (`x-pepperx-user-<name>`), switching that write to the JSON `POST`
    when a value is not printable US-ASCII (a stream is then buffered). REST writes take `IfMatch` and `IfNoneMatch`;
    `IfNoneMatch` other than `*` and a condition with `NoOverwrite` are refused locally (the server can never accept
    the first and ignores the headers with the second). REST reads take `IfNoneMatch`, `IfModifiedSince`, `IfMatch`,
    and `IfUnmodifiedSince` (C# `ObjectReadOptions` overloads, JavaScript read options, Python keyword arguments); a
    `304` is a normal result with a not-modified flag, empty data, and the ETag, `Last-Modified`, and version ID; a
    missing key is still null. Typed errors: `PreconditionFailed` (412, from the code or the status) and a
    conditional conflict (409 only on a write that carried a condition; 409 elsewhere stays `Conflict`). Exists,
    metadata, and open-stream calls take no conditions (a boolean cannot carry a `304`). C#: a bare `null` third
    argument to `ReadObjectAsync` is now ambiguous between the version ID and the options overloads (README notes
    it).
  - **WebSockets and MCP (S24.3).** The WebSocket writes and reads carry the fields; a condition on a WebSocket
    write is refused before sending (the server takes none, S13). No SDK has an MCP client (as in V16.2), so nothing
    was added there.
  - **Warden (S24.4).** Typed `dataPlane.s3Protocol` read and partial update (C# `GetS3ProtocolSettingsAsync` and
    `UpdateS3ProtocolSettingsAsync`, JavaScript `getS3ProtocolSettings` and `updateS3ProtocolSettings`, Python
    `get_s3_settings` and `update_s3_settings`), the overridden fields, a refused field's name from
    `details[].field`, and the S22 audit filters (`requestType`, `statusCode`; `protocol` and `sessionId` on the GET
    list, which C# used to refuse). The tenant `s3BaseDomain` and `restBaseDomain` were already modelled. No
    chunk-signature setting (S19.3).
  - **README and examples (S24.6, S24.7).** `sdk/README.md` gains "Object attributes and conditional requests" and
    "Using S3" (the tested configuration table); each SDK README documents its API and has a "Using S3" section.
    Examples: `Sdk.ConsoleApp/S3Example.cs` (`-- s3`; AWSSDK.S3 4.1.4 in the console app and `Test.Automated`
    only), `examples/s3.mjs` (`@aws-sdk/client-s3` and `@aws-sdk/s3-request-presigner` 3.1189.0 as dev
    dependencies), and `examples/s3.py` (boto3 >=1.36 in the `dev` extra). Each creates a bucket, writes with user
    metadata, content headers, and a SHA256 checksum, reads them back with checksum validation, takes a lock with
    `IfNoneMatch: *` (the second writer gets `412`), does a compare and swap with `IfMatch`, answers a `304`, fetches
    a SigV4 presigned URL, reads the object through the PepperX REST client when configured, and cleans up. Each
    SDK's harness runs it against a node and, with its Warden harness (now with S3 enabled on the node and Warden,
    base domain `s3.localhost`, and a tenant user and `Hybrid` credential each with a `TenantAdmin` grant), through
    Warden path-style and virtual-hosted.
  - **Findings.** (1) boto3's default presigned URL is SigV2, which Warden refuses (`403`);
    `signature_version="s3v4"` is required and documented. (2) JavaScript `fetch` (Node and browsers) always decodes
    `gzip`, `deflate`, and `br` and cannot be told not to, so the JavaScript REST client returns such a body decoded
    (a mislabelled body fails); its WebSocket client returns the stored bytes; documented. Python now reads object
    bodies raw (httpx decoded them before, and failed on a mislabelled body); C# `HttpClient` never decoded. (3) A
    REST `GET` sends a non-ASCII user metadata value as `?` (lossy); the metadata route and WebSockets are exact. A
    server-side encoding (RFC 2047, as S3 does) would fix it; not SDK scope, left for S28 or a follow-up. (4) Warden
    audits a denied S3 `PutObject` (`ObjectWrite`) but not a successful one (only `credentialUsed` and container
    lifecycle events), so the SDK tests check the `requestType` filter with `ContainerCreate` and a denied write;
    maintainer to confirm this is intended. (5) S3 `HeadObject` metadata includes PepperX's own `pepperx-value-type`
    entry; documented in `sdk/README.md`.
  - **Results.** C# (`sdk/csharp/src`): build 0 warnings; offline 152 cases, 68 passed, 84 skipped, 0 failed; live
    against a Memory node (REST, WebSockets, S3; `PEPPERX_VERSIONING=1`, `PEPPERX_M24=1`) 135 passed, 17 skipped
    (the Warden suite, off), 0 failed, and the same with the S3 suite virtual-hosted; `SdkWarden` 17 of 17;
    `Sdk.ConsoleApp -- s3` path-style and virtual-hosted complete. JavaScript (`sdk/js`): lint, typecheck, and build
    clean; offline 151 passed, 97 skipped, 0 failed; live 221 passed, 27 skipped (the Warden files, off), 0 failed;
    the Warden live files 27 of 27 (the S3 file 4 of 4); `npm run example:s3` exit 0. Python (`sdk/python`):
    `ruff check` and `mypy pepperx` clean; offline 210 passed, 95 skipped, 0 failed; live 279 passed, 26 skipped
    (the Warden tests, off), 0 failed; `tests/test_warden_live.py` 26 of 26; `python examples/s3.py` exit 0. The
    offline suites were rerun on the committed tree with the same counts. The Warden runs used
    `PEPPERX_WARDEN_SKIP_BUILD=1` with this branch's Debug builds and SQLite. Not run: the SDK suites against a
    Durable node (the attribute and condition behavior is shared server code, covered by `ObjectAttributesProtocol`
    and `S3Protocol` in both modes), and S3 virtual-hosted against a bare node in JavaScript and Python (covered
    through Warden, and against a node in C#).
  - Surfaces: SDKs, `sdk/README.md`, CHANGELOG (`Added`). Node, Warden, REST, WebSockets, MCP, storage, dashboards,
    analytics, Postman, `docs/`: no change. No S3 behavior changed, so nothing to confirm under S01.4.

### S25. Analytics, telemetry, and Grafana

Status: Done · Depends on: S10, S12, S13, S16

- [x] S25.1 Analytics operation catalog: `GetBucketAcl`, `PutBucketAcl`, `GetObjectAcl`, `PutObjectAcl`,
      `GetBucketOwnershipControls`, `PutBucketOwnershipControls`, `GetBucketVersioning`, `ListObjectVersions`,
      `PostObject`, and `GetObject`/`HeadObject` by part, instrumented like the existing callbacks. (Claude, 2026-12-12)
- [x] S25.2 `304` counted as a success with its own status class; `412` and `409` as client errors. (Claude,
      2026-12-12; the `not_modified` class is in telemetry, analytics keeps its three stored classes: see the Log)
- [x] S25.3 Counters (bounded labels: operation, algorithm, outcome): checksum verifications and mismatches by algorithm,
      conditional request outcomes, chunk-signature failures, refused headers by header family. (Claude, 2026-12-12)
- [x] S25.4 Warden: the same counters under `warden_s3_*`. (Claude, 2026-12-12; the chunk signature counter added
      with S19.3)
- [x] S25.5 Grafana `pepperx-s3.json`: panels for conditional outcomes, checksum algorithms in use, integrity failures,
      bytes streamed by `GetObject`, refused headers; the Warden S3 dashboard gains the Warden counters.
      (Claude, 2026-12-12)
- [x] S25.6 `docs/ANALYTICS.md` and `docs/TELEMETRY.md` list the new operations and metrics. (Claude, 2026-12-12)

Acceptance criteria: an operator can see from Grafana whether clients are hitting conditional failures, integrity
failures, or refused headers.

Log:

- 2026-12-12: Done on `feature/s3` (worktree branch, rebased on `30fc5a8a`).
  - **S25.1.** The ACL and ownership operations (S16), the versioning operations (`S3_VERSIONING_PLAN.md`), and
    `PostObject` (S20) were already instrumented under those names. Part reads are now their own operations,
    `ObjectReadPart` and `ObjectExistsPart` (two instrumented handlers behind one S3Server callback, chosen by
    `RequestedPartNumber`), in analytics, `pepperx.s3.operations`, and the span name; S14's `PartReadAnalytics` case
    flipped. A request refused before any callback is now recorded under the name its callback has
    (`S3RequestTelemetry.OperationName`: `CreateMultipartUpload`, `UploadPart`, `PostObject`, ...) instead of
    S3Server's request type, and with its error kind (it used to have none): the authenticated request handler keeps
    the code of an `S3Exception` or `S3CodedException` it raises.
  - **S25.2, deviation.** Analytics status classes are stored values (`status_class` column, "never change once
    assigned"), and the query service, the dashboard, and older nodes in a cluster sum exactly three; a fourth class
    would be read as a server error by `AnalyticsQueryService` and by S23's dashboard. So analytics keep `304` in
    `Success` (no error kind, as S12 did), told apart by `groupBy=statusCode`, and the new telemetry counter
    `pepperx.s3.requests` carries `pepperx.status_class` with `not_modified` as its own class. `412` and `409` are client
    errors with error kinds `PreconditionFailed` and `ConditionalRequestConflict`. Maintainer: a stored fourth class is
    possible later but needs a query and dashboard change in one release.
  - **S25.3, node.** `PepperX.Core.Telemetry.S3Telemetry` on the `PepperX` meter: `pepperx.s3.requests`
    (`pepperx.operation`, `pepperx.status_class`, `pepperx.s3.auth` = `signed`/`presigned`/`post_policy`/`anonymous`),
    `pepperx.s3.conditional_requests` (`pepperx.operation`, `pepperx.outcome` = `passed`/`not_modified`/
    `precondition_failed`/`conflict`/`error`), `pepperx.s3.checksums` (`pepperx.operation`, `pepperx.s3.algorithm` =
    `crc32`/`crc32c`/`crc64nvme`/`sha1`/`sha256`/`md5`, `pepperx.outcome` = `verified`/`computed`/`mismatch`/`invalid`),
    `pepperx.s3.chunk_signatures` (`pepperx.operation`, `pepperx.outcome` = `verified`/`failed`),
    `pepperx.s3.refused_headers` (`pepperx.operation`, `pepperx.s3.header_family` = `sse_c`/`sse_kms`/`encryption`/
    `storage_class`/`object_lock`/`website_redirect`/`expected_bucket_owner`/`acl`/`object_ownership`/`other`), and
    `pepperx.s3.bytes.sent` / `pepperx.s3.bytes.received` (`pepperx.operation`; HEAD sends none). The label vocabulary is
    shared with Warden in `PepperX.Core.S3.S3TelemetryLabels`. Recording: a per-request carrier
    (`S3RequestTelemetry`, on `ctx.Http.Metadata`, which S3Server leaves alone) gathers the operation, error code, the
    upload's `S3PayloadChecksum` (which now exposes `Outcome`, set where it verifies), a refused checksum request, a
    chunk verifier attached, and a refused header family (set in `S3HeaderCheck` and around
    `S3AccessControlHandler.CheckWriteHeaders`); the post-request handler, now always installed, records analytics (when
    attached) and the counters after the response. `Content-MD5` outcomes come from the answer (`BadDigest` not
    already explained by a flexible checksum mismatch, `InvalidDigest`). Spans: `s3 <Operation>` gains
    `pepperx.s3.condition`, `pepperx.s3.checksum.algorithm`, `pepperx.s3.checksum.outcome`, `pepperx.s3.part_number`,
    `pepperx.s3.error_code`.
  - **S25.4, Warden.** `warden_s3_requests_total` (`operation`, `status_class`, `auth`),
    `warden_s3_conditional_requests_total` (`operation`, `outcome`), `warden_s3_checksums_total` (`operation`,
    `algorithm`, `outcome`: the node's verdict read from its answer, PutObject and UploadPart only), and
    `warden_s3_refused_headers_total` (`operation`, `header_family`, `refused_by` = `warden`/`node`), from
    `S3OutcomeTelemetry` (new, `DataPlane/S3`), noted at classification (`S3RequestState.Outcomes`) and recorded in
    Warden's own answers (`Error`, `InvalidArgument`, `ListBuckets`) and in the response transform, which reads the
    error code from the buffered error body (`S3TelemetryLabels.ErrorCodeOf`). The forwarded span gets
    `warden.s3.condition` and `warden.s3.checksum.*`. **Deferred:** no Warden chunk signature counter, since Warden
    verifies none until S19.3 (Q5, SB-12; added with it: `warden_s3_chunk_signatures_total`, see the S19 Log); no
    Warden byte counters (Switchboard reports bytes).
  - **S25.5.** `PepperX - S3`: an "Integrity and Conditional Requests" row (stats: conditional failure rate, integrity
    failures/s, refused headers/s, 304/s; time series: conditional outcomes, conditional failures by operation,
    checksum algorithms in use, integrity failures with chunk signature failures, bytes streamed by `GetObject`,
    refused headers by family, requests by status class, requests by authentication), in the dashboard's existing
    panel style, `$instance` filter, and CRLF format. `PepperX.Warden - Protocols` (there is no separate Warden S3
    dashboard): an "S3 outcomes" row with the four `warden_s3_*` counters. Both files parse, have unique panel IDs, no
    overlapping grid cells, and balanced queries (checked with a script; not loaded into a live Grafana).
  - **S25.6.** `docs/TELEMETRY.md` (S3 outcomes section, span attributes, dashboard rows), `docs/ANALYTICS.md` (part
    read names, 409, integrity and refusal error kinds, the names of refused requests), `docs/WARDEN.md` (the
    `warden_s3_*` counters), `docs/S3_API.md` (new Monitoring section). CHANGELOG: `Added` (the counters, spans,
    dashboards, error kinds) and `Changed` (part read and refused request operation names).
  - **Tests.** `AnalyticsProtocol` (both modes) gains `AnalyticsS3OutcomeCases`: `T-ANL-99` (label vectors),
    `T-ANL-100` (the counters on a live node with a `MeterListener`: SHA256 verified and mismatched, a malformed CRC32,
    the default CRC64NVME, `Content-MD5` right and wrong, 304, 412, a passing `If-Match`, `If-None-Match: *` on an
    existing key, a presigned-style GET, GLACIER, `public-read`, SSE-C, bytes, no bucket or key in a label),
    `T-ANL-101` (error kinds and status codes in analytics), `T-ANL-102` (span tags, the part read span). T-ANL-98 was
    left free (named for a performance arm in `archive/V020_PLAN.md`). `WardenS3EndToEnd.Telemetry` (new,
    `WardenS3TelemetryCases`). Not covered live: `409 ConditionalRequestConflict` (a lost race; covered by the label
    vectors) and a chunk signature failure (S19's cases exercise the path; the counter reads the same carrier flag).
  - **Results** (private PostgreSQL 17 on port 55425): `AnalyticsProtocol,AnalyticsProtocolMemory,Telemetry,
    LibraryTelemetry` 98 cases, 94 passed, 4 skipped (mode-only cases), 0 failed (the known-flaky T-ANL-56, 71, 72
    passed); `S3Protocol,S3ProtocolMemory,S3Baseline` 296 cases, 293 passed, 3 skipped (the large-object and cluster
    cases), 0 failed; `WardenS3,WardenS3EndToEnd --provider postgresql` 29 of 29. Build: 0 warnings apart from NU1903.
  - Surfaces: REST, WebSockets, MCP, storage, SDKs, Postman: no change. Node dashboard: no change here (S23.6 owns the
    analytics filters; the new names are `ObjectReadPart`, `ObjectExistsPart`, and the operation names of refused
    requests). `sdk/fixtures` analytics catalog: S24.5. No S3 behavior changed, so nothing to confirm under S01.4.

### S26. Client conformance suite and CI

Status: Done (S26.4 dropped) · Depends on: S01 and every behavior item

- [x] S26.1 Every skipped S01 case is enabled by its item; none remain skipped at the end of the plan. (Claude,
      2026-12-12; audited, see the Log)
- [x] S26.2 `tests/AwsCliTest`, `MinioClientTest`, `RcloneClientTest`, `S3cmdClientTest`, the boto3 and JS v3 scripts:
      each covers metadata round trip, conditional `GET`, conditional `PUT`, checksum upload and validated download,
      idempotent delete, `ListBuckets` paging, and a 3 GiB download; each in node mode and Warden mode. (Claude,
      2026-12-12; where the client can express the request, see the Log for the four "n/a" cells)
- [x] S26.3 `.github/workflows/tests.yaml`: run the client matrix against the Durable stack, the Memory stack, and the
      Warden stack. (Claude, 2026-12-12; `s3-reference-gate`, then `s3-clients` per stack)
- [ ] ~~S26.4 Coverage: the new code in `PepperX.Core.S3` and `Api/S3` meets the repository's coverage gate.~~
      Dropped (maintainer, 2026-12-13): the repository has no coverage gate to meet; see the Log.

Acceptance criteria: CI is green with no skipped S3 conformance case, on all three stacks.

Log:

- 2026-12-12: S26.1 to S26.3 done on `feature/s3` (worktree branch); S26.4 open for a maintainer decision.
  - **Entry point.** `tests/S3ConformanceMatrix.sh` (`.bat`) runs `tests/s3-conformance/s3_conformance_matrix.py`.
    It starts each stack from the Release build on free `127.0.0.1` ports with generated keys:
    - `memory`;
    - `durable`, on `PEPPERX_TEST_DB_*`;
    - `warden`: Warden on SQLite in front of a Durable node, two tenants provisioned through the management API.
    Then, per stack:
    1. the reference-probe gate (`s3_reference_probe.py` offline, node stacks);
    2. the fixtures (`s3_fixtures.py`: a 3 GiB object written by boto3 multipart from a generated stream, and 1,005
       buckets);
    3. every client row: `aws-cli`, `mc`, `rclone`, `s3cmd`, and the boto3 and JavaScript `s3_conformance`,
       `s3_multipart_checksums`, `s3_post_upload`, and `s3_trailers` scripts;
    4. one table (and `--results` JSON, `$GITHUB_STEP_SUMMARY`).
    A SKIP fails the run unless `--allow-skip` is given. It stops only the processes it started, by handle. It clears
    every `AWS_*` variable for the clients and the probe, and never passes `--aws`. `node` and `external-warden` stacks
    point it at running servers.
  - **S26.1 (audited).** No S3 case in `S3Protocol`, `S3ProtocolMemory`, `WardenS3`, `WardenS3EndToEnd`, or the S3
    `ExternalClient` cases carries a fixed skip. `BaselineS02LargeGetObject`, the one S01 skip, runs (S02.6; 768 MiB
    on Memory). The three Memory skips left are mode-specific S02 and S13 cases, not S01 cases:
    - `S02GetObject6GiB`;
    - `S02LegacyObjectEtag`;
    - the S13.5 three-node cluster case.
    The tool-dependent skips (`ExternalToolResolver`) do not fire in CI, where every tool is present.
  - **S26.2.** The four shell scripts (`.sh` and `.bat`) and the boto3 and JS conformance scripts take
    `--large-object/--large-size/--large-sha256` and `--bucket-fixture/--bucket-fixture-count`. Each checks its
    features (table in `docs/S3_API.md`, Client conformance). `MinioClientTest` gains the Warden mode
    (`--other-access-key`). `s3_conformance.py` and `s3_post_upload.py` take `--warden`: Signature Version 2 is
    expected to be refused (D7).
    The "n/a" cells:
    - s3cmd has no conditional `GET` option;
    - mc sends a `HEAD` before every `rm`, so it never sends `DeleteObject` for a missing key;
    - mc, rclone, and s3cmd do not page `ListBuckets`; they rely on one answer holding all 1,005 buckets, which is
      checked;
    - mc's checksum upload is recorded as refused (below).
    `s3_multipart_checksums.mjs` had a stale expectation: a `FULL_OBJECT` upload's parts carry no checksum (MPC-6).
    Fixed. It now passes for CRC64NVME.
    The `.bat` scripts mirror the `.sh` changes but were not run (no Windows host here).
  - **S26.3.** `tests.yaml` gains two jobs:
    - `s3-reference-gate`: build, then `--stacks memory --probe-only`;
    - `s3-clients`: needs the gate; a matrix over `durable`, `memory`, and `warden`, with a `postgres:17` service on
      5433, the pinned client images pulled, the matrix run, and the results uploaded.
    No secrets and no AWS. actionlint is clean.
  - **S26.4 (open).** The repository has no coverage gate. Nothing in CI measures line coverage: `coverlet.collector`
    is referenced by `Test.Xunit` but never collected, and `WardenCoverage` checks route coverage, not lines. There is
    no threshold to meet. A maintainer should choose either to adopt a gate (tool, threshold, scope) or to drop the
    item. **Dropped** by the maintainer on 2026-12-13: no gate is adopted, and S26 is done.
  - **Finding: `mc cp --checksum` (to confirm under S01.4).** minio-go sends `STREAMING-UNSIGNED-PAYLOAD-TRAILER` with
    trailer lines ending in a bare LF (`x-amz-checksum-crc32:...\n\r\n\r\n`).
    - `AwsChunkedStream.ReadLineAsync` and `ReadLineOrEndAsync` require CRLF, so the node answers
      `400 InvalidArgument`.
    - Proposed fix (node code, outside S26's scope): accept a bare LF on trailer lines.
    - `MinioClientTest` asserts today's refusal as a GAP step, so the fix will flip it.
    - **Fixed 2026-12-12** (L4 Log, loose ends item 5): trailer lines may end in a bare LF; `MinioClientTest` expects
      success.
  - **Finding: mc through Warden.** mc has no region setting and signs `ListBuckets`, `GetBucketLocation`, and
    `CreateBucket` for `us-east-1`. Warden checks the scope region against `dataPlane.s3Protocol.regions` (default
    `us-west-1`), so every mc request failed with `400 InvalidArgument` until the matrix's Warden listed both regions.
    Documented in `docs/S3_API.md`.
  - **Finding: TrustedProxies.** POST uploads through Warden need the node to list Warden in `S3.TrustedProxies`
    (already documented in `WARDEN.md`). Without it, the node re-evaluates the policy against the backend bucket name.
    The matrix sets it.
  - **Finding: 3 GiB `PutObject` on Memory (to confirm).** On a Memory node, one 3 GiB `PutObject` answered
    `500 InternalError` and logged nothing. The matrix writes the fixture with multipart instead, which needs
    `MaxMemoryBytes` of at least twice the object (the parts and the assembled object coexist during Complete, and a
    smaller limit answers `503 SlowDown`). `s3_fixtures.py large --single-put` reproduces the failure.
  - **Results (macOS, Release, PostgreSQL 17 on 55426).** The matrix with a 3 GiB object and 1,005 buckets:
    | Stack | Rows | Checks |
    |---|---|---|
    | durable | 13/13 rows, probe gate 82/82 | aws-cli 182, mc 56, rclone 38, s3cmd 35, boto3 27, boto3-multipart-checksums 35, boto3-post 6, boto3-trailers 2, js 25, js-multipart-checksums 47, js-post 5, js-trailers 3 |
    | warden (durable node) | 12/12 rows | aws-cli 185, mc 59, rclone 41, s3cmd 38, the rest as durable |
    | memory | 13/13 rows, gate 82/82 | as durable, 516 s |
    The durable and warden rows come from a full run of every stack. The memory rows come from a rerun after the
    multipart fix; that full run had failed only the memory fixture. 0 failed, 0 skipped.
    Touchstone, all 0 failed and 0 skipped except the three Memory skips above:
    - `S3Protocol` 148/148;
    - `S3ProtocolMemory` 145/148 (3 skipped);
    - `WardenS3` 6/6;
    - `WardenS3EndToEnd` 22/22;
    - `ExternalClient` and `ExternalClientMemory` T-EXT-62 to 67, 87, 88, 117, 118, 120, and 121: 24/24.
    Build: 0 warnings apart from NU1903.
- 2026-12-12 (L4 follow-up): the matrix has a client row `newman-warden`, which runs `tests/newman.sh --warden`
  against the Warden stack it starts.
  - It passes the management URL, data ports, bootstrap administrator, and admin API key, and enables every surface
    on the node and Warden, because the collection expects six.
  - It is not part of `all`.
  - `.github/workflows/tests.yaml` runs it in the `warden` job after the client matrix ("Postman Warden collection
    (newman.sh --warden)"); actionlint reports nothing.
  - Locally: 249 requests, 402 assertions, 0 failed.
  - The S26 finding of a 2 GiB limit on signed payloads is gone with S3Server 8.5.1, and a payload over 2 GiB is stored
    (L4 Log).

### S27. Benchmarks

Status: Done · Depends on: S02, S10, S13

- [x] S27.1 Hypotheses in `bench/README.md` before measuring: `GetObject` of 1 GiB peak memory drops by at least
      1 GiB and throughput does not fall; CRC64NVME by default costs under 5 percent of 1 GiB `PutObject`
      throughput; SHA256 checksums under 15 percent; chunk-signature verification under 10 percent; a conditional
      `PutObject` adds under 1 ms p50 on small objects. (Claude, 2026-12-12)
- [x] S27.2 Arms: direct to a node and through Warden, before and after. (Claude, 2026-12-12)
- [x] S27.3 Results with provenance under `bench/results/`, summarized in `docs/S3_API.md` and, for Warden, in
      `docs/WARDEN.md` Performance. (Claude, 2026-12-12)
- [x] S27.4 Any missed hypothesis gets a follow-up item in this plan. (S31, Claude, 2026-12-12)

Acceptance criteria: results recorded for both arms, and the defaults (D6, S19) are kept or changed on the evidence.

Log:

- 2026-12-12: Done.
  - **Tooling.** `Test.Performance --mode s3` (`S3Bench`, `S3BenchRow`; `WardenArm` gains `pid=label:pid`) and
    `bench/s3.sh`. Raw SigV4 requests built with `Test.Shared/S3RawSigner.cs` (linked into the project) and
    `UNSIGNED-PAYLOAD`, or a pre-signed `aws-chunked` body; every checksum computed before the clock starts, so the
    differences are the server's. The harness samples the node's and Warden's working set every 10 ms during each
    large operation. The script builds the node and Warden from the working tree and from a baseline commit
    (default `4f7d1814`, the last before any S item; `git archive`, no worktree), runs them natively on
    `127.0.0.1` with nodes in Durable mode on a private PostgreSQL 17 container, provisions a Warden tenant
    credential (a user and its credential, both granted `TenantAdmin`), and stops only the PIDs it recorded in a
    `mktemp -d` directory. The W19 Docker stack (`bench/warden.sh`) was not used: it runs published images, and the
    `after` build has none.
  - **Hypotheses (S27.1).** Taken verbatim from this item, which fixed them before any measurement. Two short
    64 MiB smoke runs checked the tooling before `bench/README.md` was written; their numbers were discarded.
  - **Round 1** (Apple M5 Max, 18 CPUs, 128 GiB, macOS 26.6, .NET 10.0.14; commit `497508e1` against `4f7d1814`;
    1 GiB objects, 3 runs, one small-object worker; 15 minutes; no errors). `bench/results/s3-497508e1-core-,
    -checksum-, -chunksig-20261213T020931Z.json`.
    1. 1 GiB `GetObject`: node peak +2,043 MiB before, +3 MiB after; 2,726 to 3,698 MiB/s direct, 2,197 to
       3,479 MiB/s through Warden. **Met.**
    2. Default CRC64NVME: 377 MiB/s against 490 MiB/s with `S3.DefaultChecksumAlgorithm` `None`, 23 percent.
       **Missed.** Cause: a third hash in series after MD5 (829 MiB/s here) and SHA-256 (3,108 MiB/s), and
       `Crc64Nvme` (slicing-by-8) runs at 1,969 MiB/s against 10,780 for CRC32C; the series model predicts
       392 MiB/s. A request that sends CRC32 or CRC32C verifies at full speed (481, 451 MiB/s). No measurable cost
       on 1 KiB writes. Multipart without a checksum: `CompleteMultipartUpload` of 256 MiB 668 ms against 548 ms
       (the default is computed over the assembled bytes at completion).
    3. SHA256 header: 423 MiB/s against 493 MiB/s on `before`, 14 percent. **Met, narrowly.**
    4. Chunk-signature verification: 278 MiB/s against 321 MiB/s unverified, 13 percent. **Missed.** The unverified
       `after` decoder is also slower than `before`'s (321 against 364 MiB/s).
    5. Conditional `PutObject`, 1 KiB, Durable: `If-None-Match: *` 13.5 ms against 10.2 ms (+3.3 ms; runs overlap
       somewhat), `If-Match` 14.2 ms against 9.6 ms (+4.6 ms, every run higher). **Missed.** Through Warden +0.5 and
       +5.0 ms.
  - **Defaults (acceptance).** Kept: D6 (`Crc64Nvme`) and `S3.VerifyChunkSignatures` `true`. The evidence says the
    cost comes from the implementation, not the decision: CRC64NVME can be computed several times faster with
    carry-less multiplication, and clients that send their own checksum (current AWS SDKs) do not pay it. Operators
    can turn either off; `docs/S3_API.md` Performance says when that is worth it. Revisit after S31.1 if it does
    not close the gap.
  - **Not measured here:** Memory mode, a Linux host, several nodes behind Warden, parallel large transfers, and
    Warden chunk verification (S19.3 is blocked).
  - **Surfaces:** bench tooling and docs only (`bench/README.md`, `docs/S3_API.md`, `docs/WARDEN.md`, CHANGELOG).
    Node, Warden, REST/WebSockets/MCP, storage, dashboards, SDKs, Grafana, Postman: no change. No product code
    changed, so no test suite was rerun; `Test.Performance` builds with 0 warnings.
- 2026-12-12: Round 2 after S31 (commit `60f90c66`, same host and options; `bench/results/s3-60f90c66-*.json`).
  1. `GetObject`: +2,043 to +3 MiB, 2,408 to 3,315 MiB/s. **Met.**
  2. Default CRC64NVME: 694 MiB/s against 683 with `None`. **Met** (was 23 percent).
  3. SHA256: 579 MiB/s against 483 on `before`. **Met.**
  4. Chunk-signature verification: 694 against 700 MiB/s unverified, 1 percent; unverified 700 against 419 on
     `before`. **Met** (was 13 percent, and the decoder was slower than `before`).
  5. Conditional `PutObject`: +1.4 and -0.5 ms (three runs), -1.4 and +2.3 ms (five runs), +0.2 and +1.0 ms over all
     eight runs pooled, for `If-None-Match: *` and `If-Match`. **Met for `If-None-Match: *`; `If-Match` at the limit**,
     within the noise of a host other jobs kept loaded (small-write p50s moved by 1 to 3 ms between runs). The cost
     left is one PostgreSQL round trip (about 0.6 ms). Details in S31's Log and `bench/README.md`.

### S28. Documentation, README, and Docker Hub pages

Status: Done · Depends on: every behavior item

Each item updates its documents as it lands; this item is the final consistency pass and the parts no single item owns.

- [x] S28.1 `docs/S3_API.md` restructured: Supported operations (with the new ones), Object metadata and headers,
      Integrity (Content-MD5, checksums, multipart checksums), Conditional requests (with the precedence table), Parts,
      Addressing, Presigned URLs and POST uploads, Compatibility answers (D1), Headers PepperX refuses, What is not
      implemented (rewritten against [Deferred](#deferred-and-out-of-scope)), Errors (every new code), Through Warden.
- [x] S28.2 `docs/REST_API.md`, `docs/WEBSOCKETS_API.md`, `docs/MCP_API.md`: the new fields and conditional headers.
- [x] S28.3 `docs/DATA_TYPES.md` (D9), `docs/BACKUPS.md` (the fields in backups, older backups), `docs/MEMORY_MODE.md`
      (memory accounting), `docs/HIGH_AVAILABILITY.md` (virtual-hosted behind a load balancer, the trusted POST header),
      `docs/OPERATIONS.md` (every new setting and environment variable), `docs/WARDEN.md` (S3 settings, chunk
      verification, virtual-hosted tenants), `docs/WARDEN_REST_API.md`, `docs/ANALYTICS.md`, `docs/TELEMETRY.md`,
      `docs/README.md` index.
- [x] S28.4 `README.md`: rewrite the "Not a full S3" limitation bullet, the S3 row of the protocol table, the
      capabilities table (integrity, conditional writes, metadata), and the quick-start S3 lines (they say signatures are
      accepted, not verified; correct where authentication is on).
- [x] S28.5 `DOCKERHUB_README.md` and `docs/DOCKERHUB_README.md`: the S3 capability lines and new environment variables.
- [x] S28.6 `CHANGELOG.md`: confirm one entry per item under `## [Unreleased]`, grouped under the existing
      "PepperX server" and "PepperX.Warden" headings, with behavior changes (S03, S15, D6) under `Changed` and called out
      in the section's lead paragraph.
- [x] S28.7 Human-voice review of all new prose (`WRITING_DOCUMENTS.md`); every documented command run as written.

Acceptance criteria: every example in the S3 documentation runs as written against a fresh stack, and no document still
describes a gap this plan closed.

Log:

- 2026-12-13: final pass over every document, in five parallel parts (S3_API; REST, WebSockets, and MCP; storage and
  operations; Warden, analytics, telemetry, and versioning; README, Docker Hub pages, CHANGELOG, and the SDK README).
  Each part checked its claims against the code and ran its examples against a scratch Memory node on
  `127.0.0.1:18000-18004` and `16379` (plus nodes with `S3.AllowAnonymous` false, `S3.BaseDomains`, and
  `S3.CorsOrigins` for presigned URLs, POST uploads, virtual-hosted requests, and CORS). Durable-only and Warden
  behavior was checked against code. `docs/S3_API.md` is restructured as S28.1 lists; its existing anchors are kept
  (the Warden dashboard and older docs link to them). `docs/REDIS_PERFORMANCE_COMPARISON.md` moved into `docs/` and is
  in the index. Every relative link and anchor in the repository's Markdown resolves. Follow-ups found during the
  pass (code, not docs; the docs describe the code as it is):
  - A malformed SigV4 `Authorization` header (`AWS4-HMAC-SHA256 Credential=x`) is `500 InternalError`, not `400`.
  - With `S3.AllowAnonymous` false, SigV2 header signing fails with `SignatureDoesNotMatch` on bucket-level requests
    (`HeadBucket`, `ListObjects`); object requests and `ListBuckets` work.
  - A key over `MaxKeyBytes`, or too many tags, is `400 EntityTooLarge`; Amazon S3 answers `KeyTooLongError` and
    `InvalidTag`.
  - REST multipart complete returns neither `x-pepperx-version-id` nor `VersionId`.
  - Memory mode: a whole structured write publishes `Modified` (command `set`) instead of `Written`; `APPEND` on an
    S3- or REST-written string drops its labels and user metadata.
  - OpenAPI for `POST /object` omits `If-Match` and `If-None-Match`; REST CORS `Access-Control-Allow-Headers` omits
    them, `x-pepperx-user-*`, and the content headers.
  - `docker/switchboard/sb.json` lacks `"PreserveHost": true` on the S3 endpoint, so virtual-hosted or signed S3
    through the plain HA stack fails.
  - A proxy listed in `S3.TrustedProxies` that does not strip `x-pepperx-post-policy-verified` lets a client skip
    POST policy conditions (Warden strips it; documented in `docs/HIGH_AVAILABILITY.md`).
  - Migrations take no lock, so nodes starting at the same moment can collide; invalid integer environment values
    are ignored silently.
  - `pepperx_versioning_*` counters miss versions and markers made by RESP commands and expiry.
  - The SDK live-test skip messages name `/v1.0/admin/statistics`; the route is `/v1.0/admin/stats`.

### S29. Postman

Status: Done · Depends on: every behavior item

- [x] S29.1 `postman/PepperX.postman_collection.json` S3 folder: correct the folder description (signatures are
      verified when `S3.AllowAnonymous` is `false`; list what is and is not implemented after this plan). (Claude, 2026-12-12)
- [x] S29.2 New requests with test scripts: user metadata and content headers round trip; `response-content-disposition`;
      conditional `GET` (`304`, `412`); conditional `PUT` (`If-None-Match: *` twice, `If-Match` stale); `Content-MD5`
      wrong (`BadDigest`); `PutObject` with `x-amz-checksum-sha256` and `HeadObject` with checksum mode; `GetObject`
      with `partNumber` after the multipart sequence; `ListBuckets` with `max-buckets`; ACL, ownership, and versioning
      probes; `ListObjectVersions`; idempotent `DeleteObject`; refused headers (SSE-C, `GLACIER`); a POST upload on an
      anonymous node (form-data). (Claude, 2026-12-12)
- [x] S29.3 Variables for every new value (`s3BaseDomain`, checksum values, ETags captured from responses) in the
      collection and `PepperX.postman_environment.json`. (Claude, 2026-12-12)
- [x] S29.4 `postman/PepperX.Warden.postman_collection.json`: the new settings requests in Settings, and a new
      "S3 through Warden" folder signed with a tenant credential (`awsv4` auth from environment variables) covering
      the same flows, plus a cross-tenant refusal. (Claude, 2026-12-12)
- [x] S29.5 `tests/newman.sh` and `.bat` run both collections green against fresh stacks. (Claude, 2026-12-12; the
      `.bat` was edited to match but not run, as no Windows host was available)

Acceptance criteria: every Postman request runs green with Newman against a fresh node stack and a fresh Warden stack.

Log:

- 2026-12-12: Done. Commit `9bd849a8` (collections, environments, `postman/README.md`, `tests/newman.sh` and `.bat`,
  CHANGELOG `Added`, one line of `README.md`). Postman and its docs only; no product code changed.
  - **S29.1.** The S3 folder description never said "accepted rather than verified" (S01 found the wording already
    gone, and `BaselineS29PostmanWording` checks it). It now says that with `S3.AllowAnonymous` false header
    signatures, presigned URLs, chunk and trailer signatures, and POST policy signatures are verified, and lists what
    is implemented and what is refused. The collection description keeps the sentence the baseline case looks for.
  - **S29.2, node collection** (S3 folder 58 to 142 requests, collection 338 to 427). Earlier items had already added
    conditional `GET` (`304`, `412`), `partNumber` on a single-part object, the multipart checksum sequence, the
    unsigned POST upload, `ListBuckets` one page, `ListObjectVersions` and the versioning probes, and the idempotent
    deletes. New: **Buckets** starts with "Read the node's S3 settings" (REST `GET /v1.0/admin/settings`), which
    captures `S3.AllowAnonymous`, the first `S3.BaseDomains` entry, and a `S3.CorsOrigins` origin, so the run is green
    on an anonymous and an authenticated node, and the virtual-hosted and preflight requests skip themselves on a node
    without a base domain or CORS origin (as `T-EXT-54`'s default server has); `ListBuckets` paged over two buckets
    with the continuation token and a foreign token (`400`); `GetBucketAcl`, `PutBucketAcl` `private` and
    `public-read` (`400 AccessControlListNotSupported`), ownership controls read, `ObjectWriter` (`400`), delete
    (`501`), `?cors` (`501`). **Objects**: user metadata and the five content headers round trip; `response-content-
    disposition` and `-type`; `CopyObject` `REPLACE`; a reserved `pepperx-` name and `MetadataTooLarge`; conditional
    `PUT` (`If-None-Match: *` twice, `If-Match` stale and current, `If-None-Match` with an ETag `501`) and conditional
    `DeleteObject` (`412`, `204`, `404`); `Content-MD5` right, wrong (`BadDigest`, nothing stored), malformed
    (`InvalidDigest`); default CRC64NVME with checksum mode, `x-amz-checksum-sha256` on `PutObject` and `HeadObject`
    with and without checksum mode, a wrong and a malformed CRC32; SSE-C on `PutObject` and `GetObject`, SSE-KMS
    (`501`), `GLACIER`, a `public-read` ACL (`400`), nothing stored; `GetObjectAcl`; a foreign expected bucket owner
    (`403`); presigned `GET`, `GET` with `response-content-disposition`, `PUT`, a tampered and an expired URL (`403`
    when verified, `200` on an anonymous node), Signature Version 4 computed in the pre-request script; virtual-hosted
    `PutObject`, `GetObject`, `ListObjectsV2` (`Host` header override); CORS preflight allowed, `PATCH` (`403
    AccessForbidden`), and a `GetObject` with `Origin` (exposed `x-amz-meta-*`, or no CORS headers when CORS is off);
    a signed POST policy upload (`201`) and a key outside it (`403`); the existing unsigned POST now expects `403` on
    an authenticated node. **Multipart**: a two-part upload (5 MiB plus a short last part, with user metadata),
    `HeadObject` part 1 (`x-amz-mp-parts-count: 2`), part 2's bytes and metadata, part 3 (`416`), `partNumber` with
    `Range` (`400`). **Cleanup**: a batch delete of the new keys and the paging bucket.
  - **S29.3.** Collection variables `s3BaseDomain`, `s3CorsOrigin`, `s3AllowAnonymous` (captured), `s3ChecksumSha256`
    and `s3ContentMd5` (the checksum values), `s3CasEtag`, `s3BucketsToken`, `partsUploadId`, `partsPart1Etag`,
    `partsPart2Etag` (captured from responses). `PepperX.postman_environment.json` gains the inputs `s3AccessKey`,
    `s3SecretKey`, `s3Region`; the captured values are deliberately not in the environment, since an environment
    value hides the collection value a request captures (README says so).
  - **S29.4, Warden collection** (162 to 249 requests, 22 folders). Settings: read `dataPlane.s3Protocol`, change
    `baseDomains`, `postObjectEnabled`, `verifyChunkSignatures` live, a base domain that is not a domain name (`400`
    naming `DataPlane.S3Protocol.BaseDomains`), restore. New folder "S3 through Warden" (83 requests, awsv4 auth from
    `s3AccessKey`/`s3SecretKey`, a SignedRequest credential owned by a new `TenantAdmin` user with a `TenantAdmin`
    grant): Setup adds `s3TestBaseDomain` and `s3TestOrigin` to the live settings; Buckets (unsigned `403`,
    `CreateBucket`, `BucketAlreadyOwnedByYou`, `ListBuckets` paged with the tenant as owner and `BucketRegion`, ACL
    with the tenant GUID, `public-read` `400`, ownership, versioning probe, `?cors` `501`); Objects (metadata and
    content headers, `response-content-disposition`, `304`, `412`, conditional `PUT`s, wrong `Content-MD5`,
    `x-amz-checksum-sha256` with checksum mode, SSE-C `501`, `GLACIER` `400`, `ListObjectVersions` `null`, idempotent
    `DeleteObject`); Multipart (two parts with CRC32 part checksums, the composite `...-2`, part 1 with checksum mode
    `COMPOSITE`, part 2, part 3 `416`); presigned `GET`, `GET` with an override, `PUT`, tampered and expired (`403`), a
    signed POST (`201`, frontend bucket name), outside the policy (`403`), `postObjectEnabled` off (`403`) and back on;
    virtual-hosted `PutObject`, `GetObject`, `ListObjectsV2` (frontend name), CORS preflight, `PATCH` `403`,
    `GetObject` with `Origin`; a Viewer credential reads (`200`) and is refused a write (`403`); a second tenant whose
    credential gets `404 NoSuchBucket` for the bucket, creates its own of the same name, lists only that one, and an
    `x-tenant-guid` naming it (`400 InvalidRequest`), then is nuked; Audit (`protocol=S3&requestType=ObjectWrite&
    statusCode=403` finds the Viewer's `authorizationDenied`, every record matching; `statusCode=501` finds the
    refused SSE-C and `?cors`; `POST .../audit/enumerate` with the same filters; unknown protocol and non-numeric
    status `400`; request history by `protocol=S3`); Cleanup restores the settings and removes the buckets,
    credential, and user, so "Nuke tenant" still counts one container. `PepperX.Warden.postman_environment.json`
    gains `s3Url`, `s3Region`, `s3TestBaseDomain`, `s3TestOrigin`.
  - **S29.5.** `tests/newman.sh` and `.bat` keep their node usage and take `--warden URL` (with
    `--warden-rest-endpoint`, `--warden-s3-endpoint`, `--warden-password`, `--warden-api-key`) to run the Warden
    collection with its environment, alone or after the node run; data ports default to the management port less
    1000 and 999. The `.bat` was edited to match and not run (no Windows host).
  - **Results** (fresh stacks on private ports 18930 to 18975, private PostgreSQL 17 on 15929; Newman 6.2.3):
    - Memory node with `S3.BaseDomains` `s3.localhost` and `S3.CorsOrigins` `https://app.example.com`: 416 requests,
      1,063 assertions, 0 failed (Durable-only requests skipped as before).
    - Durable node with base domain and `*` CORS, Memory mode folder against the Memory node: 428 requests, 1,088
      assertions, 0 failed.
    - Memory node with `S3.AllowAnonymous` false (presigned URLs, signed POST, and the tampered and expired URLs
      verified): 416 requests, 1,063 assertions, 0 failed.
    - Durable node with no base domain and no CORS (the virtual-hosted and preflight requests skipped): 422 requests,
      1,071 assertions, 0 failed.
    - Warden (SQLite) in front of a Memory node with `S3.TrustedProxies` 127.0.0.1, through `tests/newman.sh --warden`:
      249 requests, 402 assertions, 0 failed, twice in a row on the same Warden; its settings were back to their
      starting values afterwards.
    - `T-EXT-54` (the Newman run of the node collection) in `ExternalClient` and `ExternalClientMemory`: 2 of 2;
      `S3Protocol.BaselineS29PostmanWording`: 1 of 1.
  - **Found, not changed (outside S29).** `T-EXT-54` runs only the node collection; there is no automated case for
    the Warden collection, which needs a running Warden. A Warden case (or a CI step running
    `tests/newman.sh --warden` against the S26 Warden stack) would keep the "S3 through Warden" folder green; for the
    maintainer. Newman's awsv4 auth signs a custom `Host` header, so the virtual-hosted requests run through Warden
    without manual signing.
- 2026-12-12 (L4 follow-up): the open finding above is closed. CI now runs the Warden collection: the S26 matrix row
  `newman-warden` (`tests/newman.sh --warden` against a fresh Warden stack, every surface on) runs in the `warden` job.
  Results: Warden collection 249 requests, 402 assertions, 0 failed. Node collection against a Memory node
  (`AllowAnonymous` false, `BaseDomains` `s3.localhost`, a CORS origin): 416 requests, 1,063 assertions, 0 failed.

### S30. Release and upgrade notes

Status: Done · Depends on: all

- [x] S30.1 Upgrade notes in `CHANGELOG.md` and `docs/OPERATIONS.md`: migration 8 runs on start; during a rolling
      upgrade an older node that updates an object's tags or metadata would drop the new fields, so upgrade every node
      before clients rely on them; Memory mode needs no migration.
- [x] S30.2 Behavior changes listed for client owners: `DeleteObject` `204` (S03), refused headers (S15), default
      CRC64NVME (D6), `AccessControlListNotSupported` (S16).
- [x] S30.3 [HUMAN] Version numbers and release timing (not changed by any item).
- [x] S30.4 Simulated user test (`user-testing/`): an S3 user migrating an rclone backup job and a web app's presigned
      upload flow onto PepperX, start to finish, from the documentation alone; findings filed as follow-ups.

Acceptance criteria: the release notes let an operator upgrade a cluster and let a client owner know what changed.

Log:

- 2026-12-13: the maintainer chose to ship this work as 0.3.0 and republish the 0.3.0 images (S30.3); no version
  number changes. `CHANGELOG.md` folds `[Unreleased]` into `[0.3.0] - 2026-12-13`, with the client-visible changes
  (S03, S15, D6, S16) in the lead paragraph and under Changed, and upgrade notes for migrations 8 and 9 and for
  anyone who ran the 0.3.0 images published 2026-12-11 (S30.1, S30.2); `docs/OPERATIONS.md` and `docker/README.md`
  carry the same notes. S30.4: `user-testing/2026-12-13-s3.md`. Both journeys (an rclone backup job, and a web app's
  presigned PUT, GET, and POST flow from Chromium) work from the documentation with S3 authentication on. 12
  findings, none S1. The documentation ones (UT-02, UT-03, UT-05, UT-06 in part, UT-09) are fixed; the rest are
  follow-ups for the maintainer, the main one UT-01 (a presigned URL's checksum, metadata, tagging, ACL, and storage
  class query parameters, as the AWS SDK for JavaScript v3 sends them, are ignored).

### S31. Performance follow-ups from S27

Status: Done · Depends on: S27

From the hypotheses S27 missed (`bench/README.md`, S3 results). Rerun `bench/s3.sh` after each and record the result.

- [x] S31.1 CRC64NVME at memory speed: a carry-less multiplication (folding) implementation of `Crc64Nvme` on ARM64
      (PMULL) and x64 (PCLMULQDQ), with the slicing-by-8 tables as the fallback and the AWS SDK test vectors.
      Target: the default checksum under 5 percent of 1 GiB `PutObject` throughput (S27 measured 23 percent).
      (Claude, 2026-12-12)
- [x] S31.2 Hash once per byte: compute MD5, SHA-256, and the checksum in one pass over each buffer (or on parallel
      buffers) instead of three streams in series; the same at `CompleteMultipartUpload`. (Claude, 2026-12-12)
- [x] S31.3 Chunk decoding and verification: profile `AwsChunkedStream` and `SigV4ChunkVerifier` (S27: unverified
      321 MiB/s against 364 before; verified 278 MiB/s). Target: verification under 10 percent, decoding back to the
      `before` rate. (Claude, 2026-12-12)
- [x] S31.4 Conditional writes: find the extra milliseconds (`ObjectWriteService.ResolveConditionAsync` and the commit
      under the condition; S27: +3.3 ms for `If-None-Match: *`, +4.6 ms for `If-Match` on a Durable node). Target:
      under 1 ms p50, or record why a Durable node cannot. (Claude, 2026-12-12)

Acceptance criteria: each target met on a rerun of `bench/s3.sh`, or the hypothesis revised in `bench/README.md` with
the reason, and the D6 default confirmed or changed on the new numbers.

Log:

- 2026-12-12: Done. Commits: S31.1 `4440d524`, S31.2 `1db3a4f9`, S31.3 `b95a7384`, S31.4 `60f90c66`, then the
  benchmark round, docs, and this Log.
  - **S31.1.** System.IO.Hashing 11 (already referenced) has `Crc64ParameterSet.Nvme` and `Crc32ParameterSet.Crc32C`,
    and folds 128-bit lanes with PMULL (ARM64) and PCLMULQDQ (x64), with tables elsewhere; it measured 32 GB/s for
    both here. `Crc64Nvme` and `Crc32c` keep their API and delegate to it, rather than carrying a second folding
    implementation. CRC64NVME 1,969 to 30,308 MiB/s, CRC32C 10,780 to 31,571 MiB/s (`ClientHashingMiBPerSecond`).
    New S3Core cases `Crc64NvmeEquivalence`, `Crc32cEquivalence` (the former slicing-by-8 code kept in the test as the
    reference, a table CRC-32C, and the AWS SDK's `ComputeCRC64NVMEHash`/`ComputeCRC32CHash`; every length to 300
    bytes and 62 random lengths to 1 MiB, unaligned offsets, random incremental splits) and `CrcCombineEquivalence`
    (S11's combine against the CRC of the joined bytes).
  - **S31.2.** One pass in series measured slower than overlapping: MD5 (754 to 832 MiB/s) is the bound, so
    `HashHelper.CopyAndHashAsync` (every Disk `PutObject`, part, completion, and REST write) runs MD5 on a pool thread
    over one of two 512 KiB pooled buffers while the request thread computes SHA-256, writes, and fills the other.
    Each MD5 step waits for the previous one; a buffer is refilled only after its MD5 finished; reads under 64 KiB
    hash inline. Digests byte-identical (new `CopyAndHashEquivalence`). After S31.1 and S31.2 alone the checksum
    group read 685 against 687 MiB/s (`s3-1db3a4f9-s31-2-checksum-*.json`). Memory mode (`MemoryExtentStorageDriver`)
    still hashes in series: not measured, and its segments are pooled, so overlapping needs more care.
  - **S31.3.** Profiled by reading the code path and counting source reads: the decoder read headers and CRLFs one
    byte per `ReadAsync` of the request body (about 95 per signed 64 KiB chunk). Now a 512-byte pooled read-ahead
    (`AwsChunkedStream.ReadAheadBytes`), data read straight into the caller's buffer, several buffered chunks per
    read, reused line builder and digest buffer; `SigV4ChunkVerifier` builds the string to sign in a stack buffer.
    The decoder may read up to 512 bytes beyond where it refuses a body (the drain case allows for it). New
    `ChunkedSourceReads` (two source reads per chunk). Chunksig group after S31.3: 689 verified, 688 unverified,
    407 `before` (`s3-b95a7384-s31-3-chunksig-*.json`).
  - **S31.4.** Found by timing each step of a write on a node (temporary instrumentation, not committed) and
    PostgreSQL's statement log: about 0.6 ms per round trip to PostgreSQL in Docker Desktop; a conditional write
    made three (`If-None-Match: *` on a new key) to seven (`If-Match` on an existing key) more round trips than an
    unconditional one. No lock wait, serializable transaction, or retry. Changes: `IExtentMethods.ReadActiveRowAsync`
    (no hydration; default is `ReadActiveAsync`, PostgreSQL implements it); `ObjectWriteCondition` carries the
    container it was resolved in and `WriteAsync` reuses it; the advisory lock, the condition's `SELECT ... FOR
    UPDATE`, and the versioning state go in one `NpgsqlBatch` (each statement still runs after the lock, with its
    own READ COMMITTED snapshot, in the commit's transaction). Conditional now costs one round trip; reading the
    container and the row in one query would remove it (not done).
  - **Benchmark** (S27 round 2, `bench/results/s3-60f90c66-*.json`; the five-run core round
    `s3-60f90c66-cond-core-*.json`): see S27's Log. All targets met except `If-Match`, which is at 1 ms within the
    run-to-run noise (+1.0 ms pooled over eight runs). D6 and `S3.VerifyChunkSignatures` `true` confirmed.
    `bench/s3.sh` now works in the physical path of its work directory (the `before` build failed from the `/var`
    link on this host).
  - **Tests** (private PostgreSQL 17 on port 55532): `S3Core,S3Protocol,S3ProtocolMemory,S3Multipart,
    S3MultipartMemory,ObjectAttributesProtocol,ObjectAttributesProtocolMemory,ObjectAttributes,RestApi` 415 cases,
    411 passed, 3 skipped (Memory-only skips, including the Memory variant of `ConditionalWriteCluster`; the Durable
    cluster race passed), 1 failed: `S3Protocol.PostObjectPolicy` ("Error while copying content to a stream" on the
    2 MiB body refused at 1 MiB while it streams). It is flaky on the unmodified `56631e23` too (3 of 12 runs failed
    there, 6 of 11 here, on a loaded host); the refusal path is the handler's, which S31 does not touch.
    `S3Versioning,S3VersioningMemory,Versioning,VersioningMemory,VersioningProtocol,VersioningProtocolMemory,
    S3Baseline,S3BaselineMemory,MemoryStorageDriver,ExtentFormat` 183 cases, 169 passed, 14 skipped (Memory-only),
    0 failed. `WardenS3,WardenS3EndToEnd --provider postgresql` 29 of 29. Build: 0 warnings apart from NU1903.
  - Surfaces: no API, setting, or wire change. Docs: `bench/README.md` (round 2), `docs/S3_API.md` and
    `docs/WARDEN.md` (Performance). REST/WebSockets/MCP, dashboards, SDKs, Postman: no change.

## Deferred and out of scope

Not in this plan, with the reason. Each still answers `501 NotImplemented` (or, for configuration probes, the D1
answer).

Versioning was listed here until it became a plan of its own: see [`S3_VERSIONING_PLAN.md`](S3_VERSIONING_PLAN.md).

| Feature | Why not now |
|---|---|
| Lifecycle rules (other than the version retention and multipart subset of [`S3_VERSIONING_PLAN.md`](S3_VERSIONING_PLAN.md) D4) | Per-object expiry and per-container default TTL cover the common case (`docs/S3_API.md` Object expiry). Transition rules have nothing to transition to. |
| Bucket policies, real ACLs, Public Access Block | Authorization belongs to Warden's RBAC. A node has no principals to grant to. |
| Encryption at rest (SSE-S3, SSE-KMS, SSE-C) | Encrypt the volume. S15 refuses the headers rather than pretend (Q3 covers an operator attestation for `AES256`). |
| Object lock, retention, legal hold | No compliance mode; S15 refuses the headers. |
| Replication, inventory, analytics, metrics configurations, intelligent tiering | PepperX has its own HA and analytics; these configurations have no meaning on it. |
| Per-bucket CORS configuration | Warden applies one CORS policy (`management.corsOrigins`) and a node one (`S3.CorsOrigins`, S20.3), with the same rules. |
| Website hosting, event notifications, request payment, logging, accelerate | Not storage behavior; keyspace notifications already cover change events on other protocols. |
| `GetObjectAttributes` | Useful but rarely required by tools; a candidate follow-up. S10, S11, and S14 now store everything it returns (the checksum and its type, the part layout, each part's checksum), so it is a read-only addition. |
| `SelectObjectContent`, `RestoreObject`, torrents | No consumer need identified. |
| SigV4a, STS session credentials | Multi-region signing does not apply; Warden credentials cover temporary access through sessions. |
| Native TLS on a node's S3 listener | A node-wide decision covering every HTTP listener, not an S3 item. Warden and load balancers terminate TLS today. |
| Directory buckets, `RenameObject`, S3 Express | Amazon-specific bucket class. |
