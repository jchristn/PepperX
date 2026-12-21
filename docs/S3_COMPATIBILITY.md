# PepperX S3 Compatibility

This document lists how far PepperX's S3 listener goes in implementing the Amazon S3 API: every S3 operation and
whether PepperX supports it, what behaves differently from Amazon S3, what is not supported and how it is refused,
and every extension PepperX adds (headers, query parameters, content types, and metadata names). It is a summary.
The full reference is [`S3_API.md`](S3_API.md), and this document links to it rather than repeating it.

Which operations a request can select is decided by one allowlist, `PepperX.Core.S3.S3Operations`, which a
controller's S3 listener and Warden's S3 data plane both use. A request that selects anything else is refused with
`501 NotImplemented`; it never falls back to the plain operation for its method and path.

---

## Contents

- [Summary](#summary)
- [Operations](#operations)
  - [Service](#service)
  - [Buckets](#buckets)
  - [Objects](#objects)
  - [Multipart uploads](#multipart-uploads)
  - [Bucket configuration that is not implemented](#bucket-configuration-that-is-not-implemented)
  - [Object operations that are not implemented](#object-operations-that-are-not-implemented)
- [Request features](#request-features)
- [Headers PepperX refuses](#headers-pepperx-refuses)
- [Behavior that differs from Amazon S3](#behavior-that-differs-from-amazon-s3)
- [Extensions beyond S3](#extensions-beyond-s3)
  - [Snapshot reads (`x-pepperx-snapshot`, `?snapshot=`)](#snapshot-reads-x-pepperx-snapshot-snapshot)
  - [Structured values](#structured-values)
  - [Object expiry](#object-expiry)
  - [Reserved metadata names](#reserved-metadata-names)
  - [Lifecycle configuration onto container settings](#lifecycle-configuration-onto-container-settings)
  - [Settings that change S3 answers](#settings-that-change-s3-answers)
  - [Internal headers](#internal-headers)
- [Through Warden](#through-warden)

---

## Summary

PepperX implements the operations that object clients use every day (the AWS CLI, the AWS SDKs, the MinIO client,
`s3cmd`, `rclone`) at their default settings: buckets, objects, tags, multipart uploads, versioning, user metadata,
checksums, conditional requests, reads by part, presigned URLs, and browser POST uploads. It answers the ACL and Object
Ownership probes with the truthful answer for a bucket whose ACLs are disabled. It refuses, with `501 NotImplemented`,
the configuration S3 models that PepperX has no use for: bucket policies, CORS per bucket, encryption, object lock,
replication, website hosting, notifications, inventory, analytics, and the rest. The same operations work in Durable
and Memory mode.

Support levels used below:

| Level | Meaning |
|---|---|
| **Supported** | Implemented with Amazon S3's request and response forms and error codes; differences, if any, are noted |
| **Compatibility answer** | Answers the true state in Amazon S3's form, and accepts only a request that asks for that state |
| **Not implemented** | Refused with `501 NotImplemented` naming the subresource or header; nothing runs |

---

## Operations

### Service

| Operation | Support | Notes |
|---|---|---|
| `ListBuckets` | Supported | Every bucket at once, or paged with `max-buckets` and `continuation-token`; `prefix`; `bucket-region` must be `S3.Region`. See [Service](S3_API.md#service) |
| `CreateSession` | Not implemented | S3 Express One Zone is Amazon-specific. `?session` is `501` |

### Buckets

| Operation | Support | Notes |
|---|---|---|
| `CreateBucket` | Supported | Container naming rules (3 to 63 lowercase letters, digits, hyphens). `x-amz-object-ownership` only `BucketOwnerEnforced`; `x-amz-bucket-object-lock-enabled: true` is `501` |
| `HeadBucket` | Supported | |
| `DeleteBucket` | Supported | Fails when not empty (`409 BucketNotEmpty`) |
| `GetBucketLocation` | Supported | Returns `S3.Region` |
| `ListObjects`, `ListObjectsV2` | Supported | `prefix`, `delimiter`, `max-keys` (at most 1000), `encoding-type=url`, v1 `marker`, v2 `continuation-token` and `start-after`. Keys S3 cannot carry are left out. See [Listing](S3_API.md#listing) |
| `ListObjectVersions` | Supported | See [Listing versions](S3_API.md#listing-versions) |
| `GetBucketTagging`, `PutBucketTagging`, `DeleteBucketTagging` | Supported | Container tags |
| `GetBucketVersioning`, `PutBucketVersioning` | Supported | `Enabled` and `Suspended`. `MfaDelete` `Enabled` and `x-amz-mfa` are `501`. See [Versioning](S3_API.md#versioning) |
| `GetBucketLifecycleConfiguration`, `PutBucketLifecycleConfiguration`, `DeleteBucketLifecycle` | Supported, subset | Whole-bucket version retention, expired delete marker cleanup, and incomplete multipart expiry only; any other rule is `501`. See [Lifecycle configuration onto container settings](#lifecycle-configuration-onto-container-settings) |
| `GetBucketAcl`, `PutBucketAcl` | Compatibility answer | The owner with `FULL_CONTROL`; only an ACL that says the same is accepted. See [ACLs and Object Ownership](S3_API.md#acls-and-object-ownership) |
| `GetBucketOwnershipControls`, `PutBucketOwnershipControls` | Compatibility answer | Always `BucketOwnerEnforced` |
| `DeleteBucketOwnershipControls` | Not implemented | A PepperX bucket cannot be without it |

### Objects

| Operation | Support | Notes |
|---|---|---|
| `PutObject` | Supported | Every upload mode current SDKs use, streaming, checksums, `Content-MD5`, conditional writes (`If-None-Match: *`, `If-Match`). With the envelope content type, writes a [structured value](#structured-values) |
| `GetObject` | Supported | `Range`, `partNumber`, `versionId`, conditional reads, `response-*` overrides, `x-amz-checksum-mode` |
| `HeadObject` | Supported | As `GetObject`, without the body |
| `CopyObject` | Supported | Within and across buckets; metadata and tagging directives; copy-source conditions; `versionId` in the source. See [CopyObject](S3_API.md#copyobject) |
| `DeleteObject` | Supported | Idempotent (`204` for a missing key); delete markers in a versioned bucket; `If-Match` |
| `DeleteObjects` | Supported | With or without a `VersionId` per entry; no per-object ETag conditions |
| `GetObjectTagging`, `PutObjectTagging`, `DeleteObjectTagging` | Supported | Object tags, with `versionId` |
| `GetObjectAcl`, `PutObjectAcl` | Compatibility answer | As for buckets, with `versionId` |
| `PostObject` (browser form upload) | Supported | Signed policy, `${filename}`, `success_action_*`. See [Browser-based POST uploads](S3_API.md#browser-based-post-uploads) |

### Multipart uploads

| Operation | Support | Notes |
|---|---|---|
| `CreateMultipartUpload` | Supported | Records `x-amz-checksum-algorithm` and `x-amz-checksum-type` |
| `UploadPart` | Supported | Part checksums verified and stored |
| `UploadPartCopy` | Supported | Whole source or `x-amz-copy-source-range`; copy-source conditions; the source must be a string |
| `CompleteMultipartUpload` | Supported | Part and whole-object checksums (`COMPOSITE`, `FULL_OBJECT`); conditional writes |
| `AbortMultipartUpload` | Supported | |
| `ListParts` | Supported | Paginated; reports checksums |
| `ListMultipartUploads` | Supported | Paginated; does not report an upload's checksum algorithm and type |

All multipart operations answer `501` when `S3.MultipartEnabled` is false. See [Multipart upload](S3_API.md#multipart-upload).

### Bucket configuration that is not implemented

Each of these is selected by a subresource, and each is refused with `501 NotImplemented` and the message
`PepperX does not implement the S3 operation selected by '<subresource>'.` The reasons are in
[What is not implemented](S3_API.md#what-is-not-implemented).

| Subresource | Operations |
|---|---|
| `?cors` | `GetBucketCors`, `PutBucketCors`, `DeleteBucketCors` (one controller-wide policy instead: `S3.CorsOrigins`) |
| `?policy`, `?policyStatus` | `GetBucketPolicy`, `PutBucketPolicy`, `DeleteBucketPolicy`, `GetBucketPolicyStatus` |
| `?publicAccessBlock` | `GetPublicAccessBlock`, `PutPublicAccessBlock`, `DeletePublicAccessBlock` |
| `?encryption` | `GetBucketEncryption`, `PutBucketEncryption`, `DeleteBucketEncryption` |
| `?object-lock` | `GetObjectLockConfiguration`, `PutObjectLockConfiguration` |
| `?replication` | `GetBucketReplication`, `PutBucketReplication`, `DeleteBucketReplication` |
| `?website` | `GetBucketWebsite`, `PutBucketWebsite`, `DeleteBucketWebsite` |
| `?notification` | `GetBucketNotificationConfiguration`, `PutBucketNotificationConfiguration` |
| `?logging` | `GetBucketLogging`, `PutBucketLogging` |
| `?requestPayment` | `GetBucketRequestPayment`, `PutBucketRequestPayment` |
| `?accelerate` | `GetBucketAccelerateConfiguration`, `PutBucketAccelerateConfiguration` |
| `?analytics`, `?inventory`, `?metrics`, `?intelligent-tiering` | Their `Get`, `Put`, `Delete`, and `List` configuration operations |
| `?metadataConfiguration`, `?metadataTable`, `?metadataInventoryTable`, `?metadataJournalTable` | The S3 Metadata configuration operations |
| `?ownershipControls` on `DELETE` | `DeleteBucketOwnershipControls` |
| `?acl` on `DELETE` or `HEAD` | No ACL operation uses them |

### Object operations that are not implemented

| Subresource or form | Operation | Answer |
|---|---|---|
| `?attributes` | `GetObjectAttributes` | `501` |
| `?retention`, `?legal-hold` | `GetObjectRetention`, `PutObjectRetention`, `GetObjectLegalHold`, `PutObjectLegalHold` | `501` |
| `?select` | `SelectObjectContent` | `501` |
| `?restore` | `RestoreObject` | `501` |
| `?torrent` | `GetObjectTorrent` | `501` |
| `?renameObject` | `RenameObject` | `501` |
| `versionId` on an operation that takes none (`PutObject`, the multipart operations) | | `501` |
| Two subresources together, or one the method does not use (`GET /{bucket}?delete`, `PUT /{bucket}/{key}?uploadId` without `partNumber`) | | `501` |
| A method and path that match no S3 operation (`PUT /`, `POST /{bucket}/{key}` without `?uploads` or `?uploadId`, `PATCH`) | | `400 InvalidRequest` |

Subresource names are matched without regard to case for refusal (`?CORS` is refused), while only the exact spelling
selects a supported one. A bucket subresource named on an object URL is the bucket request, as on Amazon S3. Details:
[How a controller answers them](S3_API.md#how-a-controller-answers-them).

---

## Request features

| Feature | Support | Notes |
|---|---|---|
| Path-style addressing | Supported | Always on |
| Virtual-hosted-style addressing | Supported | Needs `S3.BaseDomains`. See [Addressing](S3_API.md#addressing) |
| Signature Version 4 (header, presigned URL, POST form) | Supported | Verified only with `S3.AllowAnonymous` false. See [Authentication](S3_API.md#authentication) |
| Signed and unsigned streaming (`aws-chunked`), trailers, chunk and trailer signatures | Supported | Every mode the SDKs send. See [Upload modes](S3_API.md#upload-modes) |
| Signature Version 2 (header, presigned URL, POST form) | Supported on a controller | Warden refuses it |
| Signature Version 4A, STS session tokens | Not implemented | 4A streaming is `501`; `x-amz-security-token` is ignored on a controller |
| `Content-MD5` | Supported | On every operation with a body. See [Content-MD5](S3_API.md#content-md5) |
| Flexible checksums (CRC32, CRC32C, CRC64NVME, SHA1, SHA256) | Supported | Verified, stored, returned; CRC64NVME by default. See [Flexible checksums](S3_API.md#flexible-checksums) |
| Conditional reads and writes | Supported | See [Conditional requests](S3_API.md#conditional-requests) |
| Reading by part (`partNumber`) | Supported | See [Reading by part](S3_API.md#reading-by-part) |
| User metadata and content headers | Supported | 2 KB by default. See [User metadata and content headers](S3_API.md#user-metadata-and-content-headers) |
| `response-*` overrides | Supported | On every request, signed or not |
| CORS | Supported, one policy | `S3.CorsOrigins` for every bucket, not a per-bucket configuration. See [Browser access](S3_API.md#browser-access-cors) |
| `x-amz-expected-bucket-owner`, `x-amz-source-expected-bucket-owner` | Supported | Compared with the owner ID: `pepperx` on a controller, the tenant GUID through Warden |
| `HTTP Transfer-Encoding: chunked` without `aws-chunked` | Supported | Amazon S3 refuses it with `501`; PepperX accepts it on purpose |
| TLS | Not on a controller | Terminate TLS at Warden or a load balancer |

---

## Headers PepperX refuses

A header that asks for a guarantee PepperX does not give is refused before anything runs, never ignored. The full
table is in [Headers PepperX refuses](S3_API.md#headers-pepperx-refuses).

| Header | Answer |
|---|---|
| `x-amz-server-side-encryption: aws:kms` or `aws:kms:dsse`, and the KMS headers | `501 NotImplemented` |
| `x-amz-server-side-encryption: AES256` | `501 NotImplemented`, unless `S3.AttestEncryptionAtRest` is true |
| SSE-C (`x-amz-server-side-encryption-customer-*`, `x-amz-copy-source-server-side-encryption-customer-*`) | `501 NotImplemented` |
| `x-amz-object-lock-*` | `501 NotImplemented` |
| `x-amz-website-redirect-location` | `501 NotImplemented` |
| `x-amz-storage-class` other than `STANDARD` | `400 InvalidStorageClass` |
| `x-amz-acl` or `x-amz-grant-*` granting anything but the owner's full control | `400 AccessControlListNotSupported` |
| `x-amz-mfa` on `PutBucketVersioning` | `501 NotImplemented` |

---

## Behavior that differs from Amazon S3

| Area | PepperX | Details |
|---|---|---|
| Authentication | With the default `S3.AllowAnonymous` true, a controller accepts unsigned requests and any signature without checking it. With false, one static credential pair. Users, roles, and tenants are Warden's | [Authentication](S3_API.md#authentication) |
| Owner | `pepperx` (ID and display name) on a controller; the tenant through Warden. An ACL policy's owner ID is not compared with it | [ACLs and Object Ownership](S3_API.md#acls-and-object-ownership) |
| ETag | MD5 of the payload, as Amazon S3; a structured value's ETag is the MD5 of its rendered envelope | [A note on ETags](S3_API.md#a-note-on-etags) |
| Keys | Keys that are not valid UTF-8 and the empty key cannot be addressed; listings leave out keys XML cannot carry; a key containing NUL is `400 InvalidArgument` on a write | [Keys S3 cannot address](S3_API.md#keys-s3-cannot-address) |
| Limits | 64 tags on an object (`Storage.MaxTags`; Amazon S3 allows 10); key length `Storage.MaxKeyBytes` (1024); object size `Storage.MaxObjectBytes` (5 GiB, for a single `PutObject` too) | [Limits](S3_API.md#limits) |
| `response-*` overrides | Honored on unsigned requests too; Amazon S3 answers those `400` | [`response-*` overrides](S3_API.md#response--overrides) |
| SSE-C over HTTP, object lock headers on a bucket without object lock | `501 NotImplemented`; Amazon S3 answers `400 InvalidRequest` | [Headers PepperX refuses](S3_API.md#headers-pepperx-refuses) |
| `DeleteObject` of an unknown `versionId` | `204` with the version echoed, which is what Amazon S3 was observed to answer | [Objects](S3_API.md#objects) |
| Multipart uploads | Always produce a string, whatever the content type | [Multipart upload](S3_API.md#multipart-upload) |
| `ListMultipartUploads` | Does not report `ChecksumAlgorithm` and `ChecksumType` | [Multipart checksums](S3_API.md#multipart-checksums) |
| `CopyObject` of a structured value | Copied as a value of the same type; the types RESP `COPY` refuses (vector sets, Bloom, Cuckoo, Count-min, Top-K, t-digest), new tags for a structured copy, and a destination condition are `501` | [CopyObject](S3_API.md#copyobject) |
| Lifecycle | Only the whole-bucket subset; `GetBucketLifecycleConfiguration` renders one rule with the ID `pepperx-lifecycle` | [Lifecycle configuration](S3_API.md#lifecycle-configuration) |
| Memory mode | A write that does not fit in memory, with nothing to evict, is `503 SlowDown` | [Errors](S3_API.md#errors) |
| Errors | Amazon S3's codes and, where it has them, its messages; a refused subresource or header names itself in the message | [Errors](S3_API.md#errors) |

---

## Extensions beyond S3

Everything here is PepperX's own. Standard S3 clients can use most of it without PepperX-specific code: the extensions
are carried in user metadata (`x-amz-meta-pepperx-*`), which every SDK sends and reads, in a content type, or in a
header or query parameter that an SDK can add.

### Snapshot reads (`x-pepperx-snapshot`, `?snapshot=`)

A read can address a snapshot of the bucket's container instead of its live objects. Snapshots are taken over REST
(`POST /v1.0/containers/{container}/snapshots`) and work in Durable and Memory modes (a Memory-mode snapshot is lost on restart).

| Name | Where | Value |
|---|---|---|
| `x-pepperx-snapshot` | Request header | The snapshot's name or its identifier (`snp_...`). It wins over the query parameter when both are sent |
| `snapshot` | Query parameter (`?snapshot=nightly`) | The same. Useful where a client cannot add a header, such as a browser link or a presigned URL |
| `x-pepperx-snapshot` | Response header | The snapshot's identifier (`snp_...`), on every answer that read the snapshot |

```bash
curl -i "http://127.0.0.1:8001/orders/order-1001.json?snapshot=nightly-20261219-020000"
curl -H "x-pepperx-snapshot: nightly-20261219-020000" "http://127.0.0.1:8001/orders?list-type=2&prefix=2026/"
```

```python
# boto3: add the header to every request of one client.
def add_snapshot(request, **kwargs):
    request.headers["x-pepperx-snapshot"] = "nightly-20261219-020000"
s3.meta.events.register("before-sign.s3.*", add_snapshot)
```

```js
// AWS SDK for JavaScript v3: a client for reading the snapshot. Keep another one for writing.
s3.middlewareStack.add((next) => (args) => {
  args.request.headers["x-pepperx-snapshot"] = "nightly-20261219-020000";
  return next(args);
}, { step: "build", name: "pepperxSnapshot" });
```

```csharp
// AWSSDK.S3
client.BeforeRequestEvent += (sender, e) =>
{
    if (e is WebServiceRequestEventArgs request) request.Headers["x-pepperx-snapshot"] = "nightly-20261219-020000";
};
```

| Operation | With a snapshot |
|---|---|
| `GetObject` | Reads the object as the snapshot holds it: whole or with `Range`, a structured value as its envelope, with the conditional read headers and the `response-*` overrides. `versionId` reads a version the snapshot holds |
| `HeadObject` | The same, without the body |
| `ListObjects`, `ListObjectsV2` | Lists the snapshot's current, unexpired objects, with `prefix`, `delimiter`, paging, and `encoding-type` as for live objects |
| `HeadBucket` | `200` with `x-pepperx-snapshot` when the bucket has the snapshot and it is ready, `403` when it is not ready, `404` when there is none |
| Any other operation (`PutObject`, `DeleteObject`, `CopyObject`, `ListObjectVersions`, the tagging and multipart operations, `ListBuckets`, and the rest) | `405 MethodNotAllowed`: a snapshot is read-only. Nothing runs |

| Error | When |
|---|---|
| `404 NoSuchKey`, with the message `Container '<bucket>' has no snapshot named '<snapshot>'. List its snapshots with GET /v1.0/containers/<bucket>/snapshots.` | The bucket has no such snapshot (by name, or an identifier of another container's snapshot) |
| `404 NoSuchKey` | The snapshot does not hold the key (it was written after the snapshot, or had expired) |
| `404 NoSuchVersion` | The snapshot does not hold the version `versionId` names |
| `400 InvalidArgument` | `partNumber` with a snapshot: a snapshot holds whole objects |
| `403 InvalidObjectState`, with the message `Snapshot '<name>' is <state>; only a ready snapshot can be read or used.` and what to do (wait for a capture; delete a failed snapshot and take another) | The snapshot is still being taken, or is being deleted |
| `405 MethodNotAllowed` with `x-amz-delete-marker: true` | The named version in the snapshot is a delete marker |
| `405 MethodNotAllowed` | An operation other than those above names a snapshot. A subresource PepperX does not implement is still `501` first |

A snapshot read returns what a live read returns: the object's user metadata (`x-amz-meta-*`), its content headers
(`Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Expires`), and its stored checksum
when one is asked for (none on a ranged read). Snapshots work in Memory mode too; they are lost when the node restarts.

A bucket name holds only lowercase letters, digits, and hyphens, so it cannot carry a snapshot; that is why the
snapshot is named in a header or parameter.

### Structured values

A key can hold a hash, list, set, sorted set, stream, JSON document, Bloom or Cuckoo filter, Count-min sketch, Top-K,
t-digest, time series, or vector set as well as a string. S3 reads and writes them whole, as a JSON value envelope. See
[Structured values](S3_API.md#structured-values) and [`DATA_TYPES.md`](DATA_TYPES.md#envelopes-by-type).

| Extension | Where | Meaning |
|---|---|---|
| `Content-Type: application/vnd.pepperx.value+json` | `PutObject` request | The body is an envelope: the key becomes a value of the envelope's `Type`, replacing any value of any type. An envelope with no members deletes the key. Any other content type stores the body as a string |
| `Content-Type: application/vnd.pepperx.value+json` | `GetObject`, `HeadObject` response | The object is a structured value and the body is its envelope |
| `x-amz-meta-pepperx-value-type` | `GetObject`, `HeadObject` response | The value type: `String`, `Hash`, `List`, `Set`, `SortedSet`, `Stream`, `Json`, `BloomFilter`, `CuckooFilter`, `CountMinSketch`, `TopK`, `TDigest`, `TimeSeries`, or `VectorSet`. Ignored on a write, so metadata read back can be sent again |
| `"Truncated": true` in the envelope | `GetObject` response | The value has more than `Storage.MaxRenderMembers` members (100,000 by default); page it over REST |
| `Size` in a listing | `ListObjects`, `ListObjectsV2` | For a structured value, its member byte total, not the envelope's length |

A structured write takes no user metadata or content headers (`400 InvalidArgument` naming the header, except
`Cache-Control` and `Expires`, which are ignored), keeps no checksum, and cannot come from a multipart upload or a POST
form. An envelope over `Storage.MaxStructuredWriteBytes` (64 MiB) is `400 EntityTooLarge`, a malformed one
`400 InvalidArgument`.

### Object expiry

S3 has no per-object expiry. PepperX reads one from user metadata on `PutObject` (strings and structured values),
`CreateMultipartUpload` (the TTL runs from completion), `CopyObject` with `x-amz-metadata-directive: REPLACE`, and a POST
form, and reports it on reads. See [Object expiry](S3_API.md#object-expiry).

| Name | Direction | Value |
|---|---|---|
| `x-amz-meta-pepperx-ttl-seconds` | Request | Whole seconds, greater than zero: expire this long after the write |
| `x-amz-meta-pepperx-expires-utc` | Request | ISO 8601 time in the future: expire then |
| `x-amz-meta-pepperx-no-expiry` | Request | `true`: never expire, overriding the bucket's default TTL |
| `x-pepperx-ttl-seconds`, `x-pepperx-expires-utc`, `x-pepperx-no-expiry` | Request | The same, as plain headers, for clients that set raw headers |
| `x-amz-meta-pepperx-expires-utc` | `GetObject`, `HeadObject` response | The object's expiry (ISO 8601 UTC), when it has one |

At most one may be sent; more than one, or a malformed or past value, is `400 InvalidArgument`. With none, the
container's default TTL applies. An expired object reads as missing (`404 NoSuchKey`) and is left out of listings.

### Reserved metadata names

User metadata names that begin `pepperx-` belong to PepperX. `pepperx-ttl-seconds`, `pepperx-expires-utc`, and
`pepperx-no-expiry` set the expiry and are not stored; `pepperx-value-type` is output only and ignored on a write; any
other `pepperx-` name is `400 InvalidArgument`.

### Lifecycle configuration onto container settings

`PutBucketLifecycleConfiguration` does not store rules. It maps the subset it accepts onto the container's own
settings, which REST reports and changes too, and `GetBucketLifecycleConfiguration` renders them back as one rule named
`pepperx-lifecycle`. See [Lifecycle configuration](S3_API.md#lifecycle-configuration).

| Lifecycle element | Container setting |
|---|---|
| `NoncurrentVersionExpiration/NoncurrentDays` | `NoncurrentVersionExpirationDays` |
| `NoncurrentVersionExpiration/NewerNoncurrentVersions` | `NewerNoncurrentVersions` |
| `Expiration/ExpiredObjectDeleteMarker` | `ExpiredObjectDeleteMarkerCleanup` |
| `AbortIncompleteMultipartUpload/DaysAfterInitiation` | `MultipartUploadExpiryDays` |

### Settings that change S3 answers

These controller settings, in the `S3` section, have no Amazon S3 counterpart. All are in
[Listener settings](S3_API.md#listener-settings).

| Setting | Effect on the protocol |
|---|---|
| `AllowAnonymous` (default `true`) | Whether signatures are checked at all |
| `StaticAccessKey`, `StaticSecretKey` | The one credential pair checked when `AllowAnonymous` is false |
| `AttestEncryptionAtRest` (default `false`) | With `true`, `x-amz-server-side-encryption: AES256` is accepted and every object write and read reports `AES256`; the controller encrypts nothing itself |
| `DefaultChecksumAlgorithm` (default `Crc64Nvme`) | The checksum stored for a write that carries none, also for strings written over REST, WebSockets, and MCP |
| `CorsOrigins` | The one CORS policy for every bucket |
| `BaseDomains` | Turns on virtual-hosted-style addressing |
| `MultipartEnabled`, `MultipartMinPartBytes`, `MultipartMaxParts`, `MultipartUploadExpiryDays` | Multipart limits; with `MultipartEnabled` false the multipart operations are `501` |
| `BehindWarden` | Accept Warden's mark that it verified a POST form's policy, and never read `x-amz-*` headers from a presigned URL's query |

### Internal headers

| Header | Meaning |
|---|---|
| `x-pepperx-post-policy-verified` | Sent by Warden to a controller with `S3.BehindWarden` true, from an address in `S3.TrustedProxies`, to say that Warden verified a POST form's policy. Warden removes it from a client's request; a controller ignores it from any other peer. Not for applications |

---

## Through Warden

PepperX.Warden's S3 listener authenticates every request with Signature Version 4 and a Warden credential, maps
buckets onto the tenant's containers, and applies the same operation allowlist and header table before it forwards a
request, so every `501` above is answered by Warden too. What changes is in [Through Warden](S3_API.md#through-warden).
Warden has no rule of its own for snapshot reads yet: it authorizes a request that names a snapshot as the S3 operation
it is, and the controller answers it as described above.

---

## See also

- [`S3_API.md`](S3_API.md): the full S3 reference
- [`RESP_COMPATIBILITY.md`](RESP_COMPATIBILITY.md): the same summary for RESP
- [`VERSIONING.md`](VERSIONING.md) · [`DATA_TYPES.md`](DATA_TYPES.md) · [`REST_API.md`](REST_API.md) · [`WARDEN.md`](WARDEN.md)
