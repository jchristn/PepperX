# PepperX S3 API

PepperX 0.6.0 (alpha) speaks enough of the S3 API that existing S3 tooling (the AWS CLI, the AWS
SDKs, the MinIO client, `s3cmd`, `rclone`) works against it unchanged for the operations it supports. The
point is not S3 compatibility for its own sake; it is that you do not have to write a PepperX client to use
PepperX from a language that already has an S3 one.

The surface covers buckets, objects, tags, multipart uploads, versioning, user metadata, checksums,
conditional requests, presigned URLs, and browser POST uploads. Configuration S3 models that PepperX has no
use for (bucket policies, replication, website hosting, and the like) is refused with `501`, never accepted
and ignored; [What is not implemented](#what-is-not-implemented) lists it with the reasons.
[`S3_COMPATIBILITY.md`](S3_COMPATIBILITY.md) summarizes the support of every S3 operation and lists every
extension beyond S3, such as snapshot reads with `x-pepperx-snapshot` or `?snapshot=`.

Default port: **8001**. The S3 surface works the same in Durable and Memory mode (see
[`MEMORY_MODE.md`](MEMORY_MODE.md)).

---

## Contents

- [Mapping onto PepperX concepts](#mapping-onto-pepperx-concepts)
- [Listener settings](#listener-settings)
- [Connecting](#connecting)
- [Supported operations](#supported-operations)
- [Structured values](#structured-values)
- [Object metadata and headers](#object-metadata-and-headers)
- [Integrity](#integrity)
- [Conditional requests](#conditional-requests)
- [Reading by part](#reading-by-part)
- [Addressing](#addressing)
- [Authentication](#authentication)
- [Presigned URLs and POST uploads](#presigned-urls-and-post-uploads)
- [ACLs and Object Ownership](#acls-and-object-ownership)
- [Headers PepperX refuses](#headers-pepperx-refuses)
- [Versioning](#versioning)
- [Snapshots](#snapshots)
- [What is not implemented](#what-is-not-implemented)
- [Errors](#errors)
- [Monitoring](#monitoring)
- [Through Warden](#through-warden)
- [Performance](#performance)
- [Client conformance](#client-conformance)

---

## Mapping onto PepperX concepts

| S3 | PepperX |
|---|---|
| Bucket | Container |
| Object key | Object key |
| Object body | A string's payload, or a structured value's JSON envelope |
| Object tagging | Object tags |
| User metadata (`x-amz-meta-*`), `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Cache-Control`, `Expires` | The object's [user metadata and content headers](#user-metadata-and-content-headers), dedicated fields apart from the metadata object |
| Bucket tagging | Container tags |
| ETag | MD5 of the payload; a multipart ETag, or for content written in place a change-counter tag ([A note on ETags](#a-note-on-etags)) |

Container names already follow S3 bucket naming rules (3 to 63 characters, lowercase letters, digits,
and hyphens), so a container created over REST is immediately addressable as a bucket, and the
reverse. This is one namespace, not two: an object written over REST, RESP, WebSockets, or MCP is
readable over S3 with the same key and the same bytes.

PepperX labels and the freeform metadata object have no S3 equivalent. They are preserved on objects
written over S3 (as empty and null respectively) and are fully visible over REST. If you need them,
write over REST or use tags, which S3 does model.

### Keys S3 cannot address

PepperX keys are byte strings, as in Redis (see [`RESP_API.md`](RESP_API.md#keys-and-values)). S3
carries keys as text in the request path and in XML, so it reaches only some of them:

- **Keys that are not valid UTF-8** cannot be addressed over S3. Use REST with `?keyBase64=`, the
  command interface, or RESP.
- **The empty key `""`** cannot be addressed over S3 (an empty key is the bucket itself).
- **`ListObjects` and `ListObjectsV2` omit** keys that are not valid UTF-8, keys containing a
  character XML 1.0 cannot carry (U+0000 to U+0008, U+000B, U+000C, U+000E to U+001F, U+FFFE, and
  U+FFFF), and the empty key, so the listing is always valid XML. The controller counts the omitted keys in
  a debug log line. A REST listing shows every key.
- **A key containing NUL is refused** on `PutObject`, `CopyObject` (destination), and
  `CreateMultipartUpload` with `400 InvalidArgument`.

### ETag is MD5, not SHA-256

PepperX checksums payloads with SHA-256 and exposes that as `x-pepperx-sha256`. The S3 surface
additionally computes MD5 for the `ETag`, because the AWS SDKs validate `ETag` against their own MD5
of the uploaded bytes and reject the response otherwise. Treat `ETag` as an S3 protocol detail;
`x-pepperx-sha256` over REST is the real integrity check.

---

## Listener settings

The `S3` section of the controller's settings file:

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | Whether the S3 listener starts |
| `Hostname`, `Port` | `*`, `8001` | Bind address and port (`PEPPERX_S3_PORT` overrides the port) |
| `Ssl` | `false` | Leave `false`. The controller has no setting for a certificate, so with `true` it refuses to start, with an error that names the setting. Terminate TLS in front of the controller, at a load balancer or at Warden ([`WARDEN.md`](WARDEN.md#listener-tls)) |
| `Region` | `us-west-1` | The region `GetBucketLocation` reports |
| `AllowAnonymous` | `true` | With `false`, every request must be signed with the static credentials; see [`S3.AllowAnonymous`](#s3allowanonymous). `PEPPERX_S3_ALLOW_ANONYMOUS` sets it (a value that is not a boolean stops the controller) |
| `StaticAccessKey`, `StaticSecretKey` | `pepperx`, `pepperx` | The credential pair; see [Authentication](#authentication). `PEPPERX_S3_STATIC_ACCESS_KEY` and `PEPPERX_S3_STATIC_SECRET_KEY` set them. With `AllowAnonymous` false, a controller still using the default secret logs a warning at startup |
| `BehindWarden` | `false` | Set it to `true` on a controller whose S3 port only Warden reaches. The controller then accepts Warden's mark that it verified a POST form's policy (from an address in `TrustedProxies`) and never reads `x-amz-*` headers from a presigned URL's query, which Warden has already applied. `PEPPERX_S3_BEHIND_WARDEN` sets it. See [Through Warden](#through-warden) |
| `VerifyChunkSignatures` | `true` | With `AllowAnonymous` false, verify every chunk signature and the trailer signature of a signed streaming upload as it streams; with `false` only the seed signature is checked. No effect while `AllowAnonymous` is `true`. `PEPPERX_S3_VERIFY_CHUNK_SIGNATURES` sets it. See [Chunk and trailer signatures](#chunk-and-trailer-signatures) |
| `AttestEncryptionAtRest` | `false` | Set it to `true` only when the volume under the controller is encrypted. Then `x-amz-server-side-encryption: AES256` is accepted and every object write and read reports `AES256`, as Amazon S3 does for its default encryption; with `false` the header is refused. `PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST` sets it. See [Headers PepperX refuses](#headers-pepperx-refuses) |
| `DefaultChecksumAlgorithm` | `Crc64Nvme` | The checksum a controller computes and stores for a `PutObject` or `CopyObject` that carries none, as Amazon S3 has done since December 2024, and for a string written over REST, WebSockets, or MCP, so every object has one whatever the protocol: `Crc64Nvme`, or `None` to compute nothing. A checksum the client sends is verified and stored either way. `PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM` (`CRC64NVME` or `None`) sets it. See [Flexible checksums](#flexible-checksums) |
| `MultipartEnabled` | `true` | With `false`, the multipart operations answer `501 NotImplemented` |
| `MultipartUploadExpiryDays` | `7` | 1 to 365; see [Multipart upload](#multipart-upload) |
| `MultipartMinPartBytes` | `5242880` (5 MiB) | Minimum size of every part but the last; `0` turns the check off |
| `MultipartMaxParts` | `10000` | 1 to 10,000 |
| `BaseDomains` | `[]` | Host names under which a request is [virtual-hosted style](#virtual-hosted-style-addressing) (`{bucket}.s3.example.com`). Empty: every request is path-style. `PEPPERX_S3_BASE_DOMAINS` (comma-separated) sets it |
| `CorsOrigins` | `[]` | Origins a browser page may call the S3 listener from (`https://app.example.com`, or `*` for any). Empty: no CORS headers and no preflight answers, as on an Amazon S3 bucket without a CORS configuration. Each entry is `*` or `scheme://host[:port]`, checked at startup. `PEPPERX_S3_CORS_ORIGINS` (comma-separated) sets it. See [Browser access (CORS)](#browser-access-cors) |
| `TrustedProxies` | `[]` | Addresses or CIDR ranges of the load balancers in front of the controller. A request from one of them may carry the client's address in `X-Forwarded-For`, which analytics then records; from any other peer the header is ignored. `PEPPERX_S3_TRUSTED_PROXIES` (comma-separated) sets it. See [`HIGH_AVAILABILITY.md`](HIGH_AVAILABILITY.md#forwarded-client-addresses-on-http) |

The largest single `PutObject` is `Storage.MaxObjectBytes`; see [Multipart upload](#multipart-upload).

---

## Connecting

The examples use path-style addressing (`http://127.0.0.1:8001/telemetry/...`), which works on every controller.
Virtual-hosted style (`http://telemetry.s3.example.com:8001/...`) needs a base domain and a wildcard DNS name; see
[Virtual-hosted style](#virtual-hosted-style-addressing).

### AWS CLI

```bash
aws configure set aws_access_key_id pepperx
aws configure set aws_secret_access_key pepperx
aws configure set region us-west-1

alias pxs3='aws --endpoint-url http://127.0.0.1:8001 s3'

pxs3 mb s3://telemetry
pxs3 cp ./cpu.json s3://telemetry/metrics/cpu.json
pxs3 ls s3://telemetry/
pxs3 cp s3://telemetry/metrics/cpu.json ./downloaded.json
pxs3 rm s3://telemetry/metrics/cpu.json
```

### boto3

```python
import boto3
from botocore.config import Config

s3 = boto3.client(
    "s3",
    endpoint_url="http://127.0.0.1:8001",
    aws_access_key_id="pepperx",
    aws_secret_access_key="pepperx",
    region_name="us-west-1",
    # Path-style, as 127.0.0.1 is not a base domain; see "Virtual-hosted-style
    # addressing" for {bucket}.s3.example.com.
    config=Config(s3={"addressing_style": "path"}),
)

s3.create_bucket(Bucket="telemetry")
s3.put_object(
    Bucket="telemetry",
    Key="metrics/cpu.json",
    Body=b'{"cpu":0.42}',
    ContentType="application/json",
    Tagging="resolution=1m&host=web-01",
)
print(s3.get_object(Bucket="telemetry", Key="metrics/cpu.json")["Body"].read())
```

### AWS SDK for .NET

```csharp
AmazonS3Config config = new AmazonS3Config
{
    ServiceURL = "http://127.0.0.1:8001",
    ForcePathStyle = true,
    AuthenticationRegion = "us-west-1"
};

using AmazonS3Client client = new AmazonS3Client("pepperx", "pepperx", config);
await client.PutBucketAsync("telemetry");
```

### rclone

```ini
# ~/.config/rclone/rclone.conf
[pepperx]
type = s3
provider = Other
access_key_id = pepperx
secret_access_key = pepperx
region = us-west-1
endpoint = http://127.0.0.1:8001
force_path_style = true
```

```bash
rclone sync ./backups pepperx:backups/host-01
rclone check ./backups pepperx:backups/host-01
```

rclone keeps a file's modification time in `x-amz-meta-mtime` on its own, and PepperX stores it, so a re-run uploads
only what changed and a restore gets the original times back. No `--metadata` flag is needed for that.

---

## Supported operations

Every operation below works on a controller in Durable and Memory mode and through Warden. The tables say what each one
supports; the sections after them cover the parts with more to say: upload modes, `CopyObject`, multipart uploads,
listings, and ETags. Metadata, checksums, conditions, part reads, versions, and ACLs have sections of their own.

### Service

| Operation | Notes |
|---|---|
| `ListBuckets` | Every container, in name order (UTF-8 byte order), in one response or in pages; see below |

`ListBuckets` without arguments returns every bucket at once. `max-buckets` (1 to 10,000; anything else is
`400 InvalidArgument`) pages the list: a truncated page carries an opaque `ContinuationToken`, which goes back as
`continuation-token` for the next page. A token the controller did not issue is `400 InvalidArgument` ("The continuation
token provided is incorrect"), and a `continuation-token` without `max-buckets` returns the rest of the list. `prefix`
keeps the buckets whose names start with it and is echoed as `Prefix`.

As in Amazon S3, a request with any of `prefix`, `max-buckets`, `continuation-token`, or `bucket-region` gives each
bucket a `BucketRegion` (`S3.Region`), and a request with none of them leaves it out. `bucket-region` equal to
`S3.Region` lists the buckets. Amazon S3 serves `bucket-region` only at that region's own endpoint, so any other value
is `400 InvalidArgument`: "Requests with bucket-region specified must be made to the corresponding regional endpoint"
when it looks like an AWS region name (it matches `^[a-z]{2}(-[a-z]+)+-\d+$`, such as `eu-west-3` or
`us-gov-west-1`), and "Argument value <value> is not a valid AWS Region" otherwise. PepperX keeps no list of AWS
regions, so a well-formed name that AWS does not have gets the first message.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api list-buckets --max-buckets 100 --prefix team-
```

### Buckets

| Operation | Notes |
|---|---|
| `CreateBucket` | Subject to container naming rules |
| `HeadBucket` | Existence check |
| `ListObjects` / `ListObjectsV2` | `prefix`, `delimiter` with `CommonPrefixes`, `max-keys` (at most 1000), `encoding-type=url`; v2 `continuation-token` and `start-after`, v1 `marker` and `NextMarker`. Lists keys of every type, except keys S3 [cannot carry](#keys-s3-cannot-address). See [Listing](#listing) |
| `GetBucketLocation` | Returns the configured `S3.Region`; a bucket that does not exist is `404 NoSuchBucket` |
| `DeleteBucket` | Fails if the bucket is not empty, matching S3 |
| `GetBucketTagging` / `PutBucketTagging` / `DeleteBucketTagging` | Container tags. `GetBucketTagging` on a bucket without tags fails with `404 NoSuchTagSet`, as in Amazon S3 |
| `GetBucketVersioning` / `PutBucketVersioning` | `Enabled` and `Suspended`; see [Versioning](#versioning) |
| `ListObjectVersions` | Every version and delete marker; see [Listing versions](#listing-versions) |
| `GetBucketLifecycleConfiguration` / `PutBucketLifecycleConfiguration` / `DeleteBucketLifecycle` | The version retention and multipart expiry subset; see [Lifecycle configuration](#lifecycle-configuration) |
| `GetBucketAcl` / `PutBucketAcl` | The owner with `FULL_CONTROL`; only an ACL that says the same is accepted. See [ACLs and Object Ownership](#acls-and-object-ownership) |
| `GetBucketOwnershipControls` / `PutBucketOwnershipControls` | Always `BucketOwnerEnforced` (ACLs disabled); see [ACLs and Object Ownership](#acls-and-object-ownership) |

### Objects

| Operation | Notes |
|---|---|
| `PutObject` | Streams the body; supports AWS chunked/streaming signatures; replies with the `ETag`. With the envelope content type, writes a [structured value](#structured-values). Supports `If-None-Match: *` and `If-Match` ([Conditional writes](#conditional-writes)) |
| `CopyObject` | Server-side copy within or across buckets; see [CopyObject](#copyobject) |
| `GetObject` | Supports `Range`, `partNumber` ([reading by part](#reading-by-part)), `versionId`, the [conditional headers](#conditional-reads), and the [`response-*` overrides](#response--overrides); returns the [user metadata and content headers](#user-metadata-and-content-headers) and `Last-Modified`. A structured value returns its JSON envelope |
| `HeadObject` | Metadata without the payload (length, `ETag`, `Last-Modified`, `Content-Type`, the [user metadata and content headers](#user-metadata-and-content-headers), expiry); supports `partNumber` ([reading by part](#reading-by-part)), `versionId`, the [conditional headers](#conditional-reads), and the [`response-*` overrides](#response--overrides) |
| `PostObject` | A browser form upload (`POST /{bucket}`, `multipart/form-data`) under a signed policy; see [Browser-based POST uploads](#browser-based-post-uploads) |
| `DeleteObject` | Any type. `204` whether or not the key exists, as in Amazon S3 (see below). In a versioned bucket, adds a delete marker, or with `versionId` removes that version. Supports `If-Match` ([Conditional writes](#conditional-writes)) |
| `DeleteObjects` | Batch delete, with or without a `VersionId` per entry |
| `GetObjectTagging` / `PutObjectTagging` / `DeleteObjectTagging` | Object tags; support `versionId` |
| `GetObjectAcl` / `PutObjectAcl` | As for buckets; support `versionId`. See [ACLs and Object Ownership](#acls-and-object-ownership) |

`DeleteObject` is idempotent, as in Amazon S3: deleting a key that does not exist, was already deleted, or has
expired answers `204 No Content`, so a retried or repeated delete succeeds. Only a missing bucket is an error
(`404 NoSuchBucket`). In an unversioned bucket nothing changes and no keyspace notification is published for a key
that was not there. In a bucket whose versioning is `Enabled` or `Suspended`, a delete without a version ID adds a
delete marker even when the key has no current version (a new marker each time when `Enabled`, the one `null` marker
when `Suspended`), and replies `x-amz-delete-marker: true` with the marker's version ID, as Amazon S3 does.
`DeleteObject` with a well-formed `versionId` the key does not have (another key's version, a key that does not
exist, or `null` when nothing is stored as `null`, in any bucket) is idempotent too: `204` with the version ID
echoed in `x-amz-version-id`, nothing removed and no marker added, which is what Amazon S3 was observed to answer.
`DeleteObjects` reports such an entry as deleted.

`PutObject` and `UploadPart` accept every upload mode current SDKs use at their defaults (see
[Upload modes](#upload-modes)). The chunk framing is decoded before the payload is stored, so an object uploaded
by an SDK is byte-identical to the same object uploaded by `curl` over REST.

### Upload modes

A client says how it sends a body with `x-amz-content-sha256`. Current SDKs (AWSSDK.S3 v4, boto3 1.36 and later,
the AWS SDK for JavaScript v3, the AWS CLI v2) add a CRC checksum to every upload by default: in an
`x-amz-checksum-*` header for a body sent whole, or in a trailer after an `aws-chunked` body.

| `x-amz-content-sha256` | Body | Sent by (defaults) | What the controller does |
|---|---|---|---|
| a SHA-256 hex digest | As is; its hash is in the signature | `aws s3api put-object`, boto3 over HTTP | Streams and stores it. With `S3.AllowAnonymous` false, the hash is checked as the body streams: a mismatch is `400 XAmzContentSHA256Mismatch` and stores nothing |
| absent | As is; its hash is in the signature | Hand-signed Signature Version 4 requests | Stores it. With `S3.AllowAnonymous` false, S3Server reads it whole to check the hash (at most 2,147,483,591 bytes) |
| `UNSIGNED-PAYLOAD` | As is, not signed | Presigned URLs | Streams and stores it |
| `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` | `aws-chunked`, signed chunks | AWSSDK.S3 with checksums off | Decodes while streaming; with `S3.AllowAnonymous` false, verifies each chunk signature |
| `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` | `aws-chunked`, signed chunks, signed trailer | AWSSDK.S3 v4 (HTTP and HTTPS) | Decodes while streaming; reads the trailer; with `S3.AllowAnonymous` false, verifies each chunk signature and the trailer signature |
| `STREAMING-UNSIGNED-PAYLOAD-TRAILER` | `aws-chunked`, unsigned chunks, trailer | `aws s3 cp` (HTTP and HTTPS), boto3 and the JavaScript SDK over HTTPS, AWSSDK.S3 with `DisablePayloadSigning` | Decodes while streaming; reads the trailer |
| `STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD`, `-TRAILER` | Signature Version 4A | Multi-Region Access Point clients | Refused: `501 NotImplemented` |
| Any other `STREAMING-` value | | | Refused: `400 InvalidArgument` |

Every streaming mode works with `S3.AllowAnonymous` true and false, on `PutObject` and `UploadPart`, and through
Warden. A streaming body:

- must decode to the length in `x-amz-decoded-content-length` when that header is sent (every SDK sends it);
  a body that decodes to more or fewer bytes is refused with `400 IncompleteBody`, and a value that is not a
  non-negative integer with `400 InvalidArgument`;
- may end with a trailer (`name:value` lines after the zero-length chunk, named by `x-amz-trailer`). PepperX reads it
  and verifies the checksum it carries ([Flexible checksums](#flexible-checksums)); a trailer line that is not a
  `name:value` field, a repeated field, or more than 16 fields is `400 InvalidArgument`. A trailer line may end with
  CRLF or with a bare LF: the AWS SDKs and the AWS CLI send CRLF, and the MinIO client's `mc cp --checksum`
  (minio-go 7.4) a bare LF, which a controller and Warden accept. Chunk headers and the line end after each chunk's data
  must be CRLF;
- is stored decoded: `aws-chunked` is a transfer framing, not a property of the object, and Amazon S3 removes it from
  the stored `Content-Encoding`. PepperX removes it too: `Content-Encoding: aws-chunked, gzip` is stored as `gzip`,
  and `aws-chunked` alone stores no `Content-Encoding` (see
  [User metadata and content headers](#user-metadata-and-content-headers)).

Nothing refused is stored.

A body may also be sent with HTTP `Transfer-Encoding: chunked` and no `Content-Length`, in any of these modes: the
AWS SDK for JavaScript v3 sends a stream `Body` as `aws-chunked` with a CRC32 trailer inside HTTP chunking. The controller
removes the HTTP chunking first, then decodes the `aws-chunked` body, and stores only the payload. An HTTP chunked
body that ends before its zero-length chunk is `400 IncompleteBody`. (S3Server removes the HTTP chunking since
8.2.0; Amazon S3 refuses a plain chunked body without `aws-chunked` with `501 NotImplemented`, which the controller accepts on
purpose: S3Server 8.3's `RejectChunkedTransferEncoding` is left off, so stream uploads from clients that send plain
chunking keep working.)

### CopyObject

`PUT /{bucket}/{key}` with `x-amz-copy-source: {source-bucket}/{source-key}` (URL-encoded, leading slash
optional) copies an object on the server, within a bucket or across buckets, and replies `200` with a
`CopyObjectResult` holding the new object's `ETag` and `LastModified` (the values `HeadObject` then
reports).

- **Strings** are copied byte for byte. The copy's ETag is the MD5 of its bytes, so the copy of a
  multipart-assembled object has a plain MD5 ETag, as in Amazon S3.
- **Structured values** are copied as structured values of the same type, exactly as RESP `COPY ... REPLACE`
  copies them (members, expiry, labels, and tags; the copy is independent of the source). The types
  RESP `COPY` refuses (vector sets, Bloom and Cuckoo filters, Count-min sketches, Top-K, and t-digest)
  are refused with `501 NotImplemented`. The ETag is that of the copy's JSON envelope.
- **`x-amz-metadata-directive`.** `COPY` (the default) keeps the source's content type, labels, metadata
  object, expiry (the same absolute time; none stays none), and [user metadata and content
  headers](#user-metadata-and-content-headers). `REPLACE` takes the content type, the user metadata and content
  headers, and the [expiry user metadata](#object-expiry) from the request, exactly as `PutObject` does, so a `REPLACE` with
  no expiry metadata gets the destination bucket's default TTL, if it has one. A structured value always
  keeps its envelope content type.
- **`x-amz-tagging-directive`.** `COPY` (the default) keeps the source's tags; `REPLACE` takes them from
  `x-amz-tagging`. A structured value's copy cannot be given new tags (`501 NotImplemented`). Any other
  value of either directive fails with `InvalidArgument`.
- **Copying onto itself** (same bucket and key) requires `x-amz-metadata-directive: REPLACE`, as in
  Amazon S3; without it the request fails with `400 InvalidRequest` and Amazon S3's message ("This copy
  request is illegal because it is trying to copy an object to itself without changing the object's
  metadata, storage class, website redirect location or encryption attributes."). With it, the bytes (or the
  structured value) stay and the new metadata and expiry apply.
- **Conditions.** `x-amz-copy-source-if-match`, `-if-none-match`, `-if-modified-since`, and
  `-if-unmodified-since` follow the same rules as [conditional reads](#conditional-reads), evaluated by the same code,
  except that every failure is `412 PreconditionFailed`; the ETag compared is the one `HeadObject` reports for the
  source.
- **Versions.** `x-amz-copy-source: {bucket}/{key}?versionId={id}` copies that version, and the reply carries
  `x-amz-copy-source-version-id`. Copying an older version onto its own key restores it as a new current version
  (no `REPLACE` needed when a version is named). An unknown version is `404 NoSuchVersion`; a delete marker cannot
  be copied (`400 InvalidRequest`). In a versioned destination bucket the reply carries the new `x-amz-version-id`.
  A structured version can be the source as well: onto its own key it is restored, and onto another key its
  envelope, labels, and tags are written as a new structured value.
- The destination must be an existing bucket (`NoSuchBucket`), and its key is checked as for any write
  (`Storage.MaxKeyBytes`). A refused copy writes nothing.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3 cp s3://telemetry/metrics/cpu.json s3://archive/cpu.json
aws --endpoint-url http://127.0.0.1:8001 s3api copy-object --bucket archive --key cpu.json \
  --copy-source telemetry/metrics/cpu.json --metadata-directive REPLACE \
  --content-type application/json --metadata pepperx-ttl-seconds=86400
```

### Multipart upload

| Operation | Notes |
|---|---|
| `CreateMultipartUpload` | Returns an opaque `UploadId`; records `x-amz-checksum-algorithm` and `x-amz-checksum-type` ([multipart checksums](#multipart-checksums)) |
| `UploadPart` | Per-part ETag is the part's MD5; verifies, stores, and returns the part's checksum |
| `UploadPartCopy` | Copies a part from an existing object (whole, or the `x-amz-copy-source-range` bytes) and replies with `CopyPartResult` (with the part's checksum when the upload has an algorithm); honors the `x-amz-copy-source-if-*` conditions |
| `CompleteMultipartUpload` | Assembles the parts into one object; checks the listed part checksums and stores the object's |
| `AbortMultipartUpload` | Discards staged parts |
| `ListParts` | Paginated (`max-parts`, `part-number-marker`); reports `ChecksumAlgorithm`, `ChecksumType`, and each part's checksum |
| `ListMultipartUploads` | Paginated (`max-uploads`, `key-marker`, `upload-id-marker`) |

The AWS CLI and every AWS SDK switch to multipart automatically once an upload crosses their threshold
(8 MiB for `aws s3 cp` by default), so a large upload needs nothing special:

```bash
aws --endpoint-url http://127.0.0.1:8001 s3 cp ./4gb.bin s3://telemetry/4gb.bin
```

A single `PutObject` may be as large as any object, `Storage.MaxObjectBytes` (5 GiB by default);
larger requests fail with `EntityTooLarge`. (PepperX 0.2.0 capped a single `PutObject` at 128 MiB.) Every upload
mode streams, a signed payload hash included, so a large single `PutObject` does not cost the controller its size in
memory. The one exception, a header-signed request with no `x-amz-content-sha256` on a controller that checks signatures,
is described under [Signature Version 4 in the header](#signature-version-4-in-the-header).

Semantics:

- **Always a string.** A multipart upload produces a string, whatever its content type. To write a
  structured value, use a single `PutObject` with the envelope content type.
- **Parts stage on shared storage** and are assembled into a single immutable object when the upload
  completes. Because completion runs through the ordinary write path, a multipart-assembled object is
  indistinguishable from one written in a single `PutObject`: it reads, caches, and rebuilds the same
  way.
- **Part size.** Every part except the last must be at least 5 MiB (`S3.MultipartMinPartBytes`,
  matching S3). An upload may have up to 10,000 parts (`S3.MultipartMaxParts`).
- **ETag.** The per-part ETag is the part's MD5. The completed object's ETag is
  `hex(MD5(concatenation of the raw part MD5s)) + "-" + partCount`, the standard S3 multipart form, and
  it is returned on `GetObject`, `HeadObject`, and `ListObjects` alike.
- **UploadPartCopy.** `x-amz-copy-source` is URL-decoded (`bucket/key`, leading slash optional). The
  range `bytes=first-last` must lie inside the source object (`InvalidRange` otherwise, never clamped).
  The `x-amz-copy-source-if-match`, `-if-none-match`, `-if-modified-since`, and `-if-unmodified-since`
  conditions follow Amazon S3 ([conditional reads](#conditional-reads), the same code): a passing `if-match`
  overrides a failing `if-unmodified-since`, and a present `if-none-match` decides alone (a passing one overrides a
  failing `if-modified-since`); every failure replies `412 PreconditionFailed`.
  A `versionId` in the copy source copies from that version (`404 NoSuchVersion` when unknown,
  `400 InvalidRequest` for a delete marker), and the reply carries `x-amz-copy-source-version-id`. The source
  must hold a string (bytes); a structured value is refused with `InvalidArgument`. The copied part's
  ETag is its MD5, exactly as if its bytes had been uploaded with `UploadPart`.
- **Multi-node.** In Durable mode parts and their metadata are shared cluster-wide, so a client may
  upload parts against one controller and complete against another.
- **Memory mode.** Parts are held in memory and count against `Storage.Memory.MaxMemoryBytes`. A
  completion refused for lack of memory fails with `SlowDown` and keeps the upload, so it can be
  completed again once memory is available.
- **Expiry.** An upload that is never completed or aborted is reclaimed after the container's
  `MultipartUploadExpiryDays` when set, otherwise the system-wide `S3.MultipartUploadExpiryDays`
  (default 7). A full `rehydrate --mode Rebuild` abandons in-flight uploads (they have no object yet);
  their staged parts are then reclaimed by the `multipart-expiry` schedule.
- In-progress uploads are also visible over REST at
  `GET /v1.0/containers/{container}/multipart-uploads` (see [`REST_API.md`](REST_API.md#multipart-uploads)).

**Downloading large objects.** `GetObject` returns the whole object, and a `Range` request returns the
requested bytes with `206 Partial Content` and a `Content-Range: bytes start-end/total` header that
carries the full object size. The body is streamed from storage as it is sent, whole, as a range, and by
`versionId`, in Durable and Memory mode, so any object up to `Storage.MaxObjectBytes` is readable with one
`GetObject` and the controller's memory use does not grow with the object's size (a 3 GiB and a 6 GiB `GetObject` add
a few MiB to the controller's working set). The object's read lease (or read lock) is held while the body is being sent
and released when the send ends, including when the client disconnects partway. Large-object downloads that use
ranged or multipart transfer (`aws s3 cp`, the AWS SDKs, and `mc cp`) work byte for byte too.

### Listing

`ListObjects` (v1) and `ListObjectsV2` (`list-type=2`) follow Amazon S3:

- **Order.** Keys are returned in the byte order of their UTF-8 form (`B` before `a`, `~` before `é`), in
  both modes.
- **Delimiter.** With `delimiter`, a key that contains the delimiter after the prefix is rolled up into
  one `CommonPrefixes` entry (the key up to and including the first delimiter after the prefix), so
  `aws s3 ls s3://bucket/dir/` shows `PRE sub/` for nested keys and lists only the keys directly under
  `dir/`. Each common prefix counts once against `max-keys`, and `KeyCount` (v2) is the number of keys
  plus common prefixes in the page.
- **Paging, v2.** A truncated page carries `NextContinuationToken`, an opaque token to pass back as
  `continuation-token`; the request's token and `start-after` are echoed as `ContinuationToken` and
  `StartAfter`. `start-after` is exclusive and is ignored when a token is given.
- **Paging, v1.** `marker` is exclusive and always echoed. A truncated page carries `NextMarker` when a
  delimiter was given (the last key or common prefix); without a delimiter, resume from the last key,
  as Amazon S3 documents.
- **Encoding.** With `encoding-type=url`, keys, prefixes, and markers in the reply are URL-encoded and
  `EncodingType` is `url`, as the AWS CLI requests.
- `max-keys` above 1000 is treated as 1000; `max-keys=0` returns no keys.
- **Keys S3 cannot carry** (not valid UTF-8, an XML-invalid character, or `""`; see
  [Keys S3 cannot address](#keys-s3-cannot-address)) are left out: they do not count against `max-keys`,
  form no `CommonPrefixes`, and never become a token or marker, but paging still moves past them.

### A note on ETags

An object's S3 ETag is derived from its MD5: a plain MD5 hex for a single-`PutObject` object, and the
`<hex>-N` multipart form for a completed multipart object. PepperX also records each object's SHA-256 (its
native content hash), surfaced over REST as the `md5` and `sha256` fields on object metadata. `GetObject`,
`HeadObject`, and `ListObjects` all report the same MD5-based ETag for a given object. An object written by a
version of PepperX that did not record MD5 reports its SHA-256 as its ETag until its MD5 is known: the first
`GetObject` of such an object records its MD5 in the background (never while answering), and later requests
report the MD5.

`PutObject` replies with an `ETag` header: the quoted MD5 hex of the stored bytes, the same value
`HeadObject`, `GetObject`, and `ListObjects` report afterwards, so SDKs that check the ETag against
their own MD5 of the upload (and tools such as `rclone` and `s3cmd`) accept it. A `PutObject` with the
value envelope content type (`application/vnd.pepperx.value+json`), which stores a structured value,
replies with the MD5 of the envelope bytes the client sent. A structured value's `GetObject` and
`HeadObject` ETag is the MD5 of the envelope PepperX renders, so the two agree when the client sent the
envelope in that rendered form (for example, one it read back); with other spacing or member order they
differ, while the value is the same.

**Content written in place.** An object whose bytes were written in place through the file data path (a partial write,
a truncation, or a write past the end, as a file protocol writes) has no whole-object MD5 to report. Its ETag is a tag of
the object ID and change counter: 32 lowercase hex digits followed by `-0`, for example
`"000000000000004e0000000000000007-0"`. The `-0` suffix marks it as not an MD5, so clients that compare an ETag with
their own MD5 of a download (`rclone`, `s3cmd`, the AWS CLI) do not, as with a multipart ETag. The tag is the same on
`GetObject`, `HeadObject`, `ListObjects`, `ListObjectsV2`, and the REST and WebSocket surfaces, and drives `If-Match`
and `If-None-Match` like any other ETag:

| Change | ETag after it |
|---|---|
| A write in place (any size, inline or a piece list) | A new change-counter tag |
| `PutObject` or a completed multipart upload over it | The MD5, or the multipart ETag |
| A tag, metadata, or file attribute change (`PutObjectTagging`, a REST metadata update, a mode change) | Unchanged |
| Compaction of its pieces into fewer extents (background work, the bytes do not change) | Unchanged |
| A write in place into a multipart object | A new change-counter tag (part reads then follow the new layout) |

`CopyObject` of such an object writes the copy whole, so the copy's ETag is the MD5 of its bytes. A conditional write
(`If-Match`) compares against the change-counter tag the same way.

---

## Structured values

Since 0.2.0 a key can hold a structured value (a hash, list, set, sorted set, stream, JSON document,
Bloom or Cuckoo filter, Count-min sketch, Top-K, t-digest, time series, or vector set) as well as a
string. S3 reads and writes them as a JSON value envelope, the same document REST returns. What the
envelope contains for each type is in [`DATA_TYPES.md`](DATA_TYPES.md#envelopes-by-type).

**Reading.** `GetObject` on a structured value returns its envelope with
`Content-Type: application/vnd.pepperx.value+json`. `Content-Length`, `ETag`, and `Range` all describe
the JSON body, and two reads of an unchanged value return identical bytes and the same ETag. Every
`GetObject` and `HeadObject` response carries the value type as user metadata:

```
x-amz-meta-pepperx-value-type: Hash
```

so SDKs surface it in their metadata collection (`pepperx-value-type`). A string reports `String`. S3
has no member paging: a value with more than `Storage.MaxRenderMembers` members (default 100,000) is
returned truncated, with `"Truncated": true` in the envelope. Use REST `?offset=&count=` to page
through a large value ([`REST_API.md`](REST_API.md#structured-values-on-the-object-routes)).

```bash
aws --endpoint-url http://127.0.0.1:8001 s3 cp s3://users/user:42 -
# {"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"}}
```

**Writing.** `PutObject` with `Content-Type: application/vnd.pepperx.value+json` writes the envelope's
`Type` to the key, replacing any existing value of any type, as Redis `SET` replaces a hash. Tags (the
`Tagging` header) and the [expiry metadata](#object-expiry) apply as for a string. An envelope with no
members deletes the key. Any other content type, including plain `application/json`, stores the body
as a string, byte for byte. The value type metadata is reported on reads; it is not read on writes,
where the content type alone decides.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-object \
  --bucket users --key user:42 \
  --content-type application/vnd.pepperx.value+json \
  --body hash.json
```

```python
import json
envelope = {"Type": "SortedSet", "Value": [{"Member": "ada", "Score": 120}, {"Member": "grace", "Score": 99.5}]}
s3.put_object(Bucket="games", Key="leaderboard",
              Body=json.dumps(envelope).encode(),
              ContentType="application/vnd.pepperx.value+json")
```

An envelope larger than `Storage.MaxStructuredWriteBytes` (default 64 MiB) fails with
`EntityTooLarge`; a malformed one fails with `InvalidArgument`.

**Listing.** `ListObjects` and `ListObjectsV2` list keys of every type. For a structured value, `Size`
is its member byte total (`MemberBytes` over REST), not the length of the JSON envelope, and `ETag` is
taken from the stored record. `HeadObject` reports the JSON body's length and ETag, matching
`GetObject`.

---

## Object metadata and headers

An object carries more than its bytes: the user metadata and content headers a client wrote with it, an optional
expiry, and the request-time `response-*` overrides that change how a read is labelled. They are stored as dedicated
fields of the object, apart from the freeform metadata object REST exposes, so S3's rules (lowercase names, a 2 KB
limit) never collide with what a REST client put there.

### User metadata and content headers

`PutObject`, `CreateMultipartUpload`, and `CopyObject` with `x-amz-metadata-directive: REPLACE` store the request's
user metadata (`x-amz-meta-*`) and its content headers: `Cache-Control`, `Content-Disposition`, `Content-Encoding`,
`Content-Language`, and `Expires`. `GetObject` and `HeadObject` return them, user metadata as lowercase
`x-amz-meta-*` headers, so SDKs surface it in their metadata collection and tools such as `rclone --metadata` and
`s3cmd --preserve` keep a file's modification time and attributes across a round trip. They belong to one version
of an object: a read by `versionId` returns that version's, and a copy from a version carries them.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3 cp report.csv.gz s3://telemetry/report.csv.gz \
  --metadata mtime=1700000000 --content-encoding gzip --cache-control max-age=60 \
  --content-disposition 'attachment; filename="report.csv"'
aws --endpoint-url http://127.0.0.1:8001 s3api head-object --bucket telemetry --key report.csv.gz
# "CacheControl": "max-age=60", "ContentDisposition": "attachment; filename=\"report.csv\"",
# "ContentEncoding": "gzip", "Metadata": { "mtime": "1700000000", "pepperx-value-type": "String" }
```

- **Names.** A user metadata name is stored lowercase, as Amazon S3 stores it. Names beginning `pepperx-` are
  PepperX's own: `pepperx-ttl-seconds`, `pepperx-expires-utc`, and `pepperx-no-expiry` set the
  [object's expiry](#object-expiry) and are not stored, `pepperx-value-type` is output only and ignored on a write
  (so a client that copies the metadata it read back is not refused), and any other `pepperx-` name is
  `400 InvalidArgument`. A name must be HTTP header name characters, and a value may hold no control character
  other than tab.
- **Size.** User metadata is at most `Storage.MaxUserMetadataBytes` (2048 by default, the Amazon S3 limit),
  counting the UTF-8 bytes of every name (without `x-amz-meta-`) and value. More is `400 MetadataTooLarge`, and
  nothing is written.
- **Values that are not US-ASCII.** HTTP headers carry ASCII. The SDKs send such a value RFC 2047 encoded
  (`=?UTF-8?B?...?=`); PepperX stores it as sent and returns it as sent, so the SDK that encoded it decodes it.
  A stored value that is not printable ASCII is returned RFC 2047 encoded, as Amazon S3 returns it.
- **`Content-Encoding`.** `aws-chunked`, which only describes an upload's framing, is removed from the stored value,
  as Amazon S3 does (`gzip,aws-chunked` stores `gzip`; `aws-chunked` alone stores nothing). The stored bytes are
  returned as they were uploaded: PepperX never compresses or decompresses.
- **`Expires`** is stored verbatim, even when it is not a valid date, as Amazon S3 does. It is unrelated to
  PepperX's own [object expiry](#object-expiry).
- **Overwrites and copies.** A `PutObject` replaces the object, and its user metadata and content headers with it.
  `CopyObject` with `COPY` (the default) keeps the source's; with `REPLACE` it takes the request's, and a `REPLACE`
  without any leaves the copy with none. A self-copy with `REPLACE` is how a client changes them in place.
- **Structured values** take none of them: a structured write (`PutObject` with the envelope content type, or a
  `CopyObject` `REPLACE` of a structured value) that carries one is `400 InvalidArgument`, and the message names the
  header. Their bytes over S3 are a rendered envelope, not stored bytes, so a `Content-Encoding` would describe
  something that does not exist. `Cache-Control` and `Expires` are the exception: HTTP clients send them as request
  directives on their own (Postman and Newman send `Cache-Control: no-cache` on every request), so a structured write
  ignores them, neither refusing nor storing them.
- **Other protocols.** The fields belong to the object, not to S3: a REST copy (version restore), RESP `COPY` and
  `RENAME`, backups, and rehydrate keep them. REST, WebSockets, and MCP read and set them too (on a raw REST
  `PUT`, user metadata is sent as `x-pepperx-user-<name>` headers; see [`REST_API.md`](REST_API.md)).

### File attributes

Every object has file attributes (permission bits, owner, group, times, Windows attributes; see
[REST_API.md](REST_API.md#file-attributes)), because the same object is a file over NFS and SMB.

- `PutObject` and `CreateMultipartUpload` take `x-pepperx-file-mode` (four octal digits), `x-pepperx-file-uid`,
  `x-pepperx-file-gid`, and `x-pepperx-file-mtime` (ISO 8601 UTC). They are committed with the write (for a multipart upload,
  with its completion), and a bad value is `400 InvalidArgument` before the body is read. Without them a new key takes the
  bucket's default attributes and an overwrite keeps the object's own.
- `CopyObject` makes the copy with the source's mode and Windows attributes; the same headers override them. Owner and group come
  only from the headers, else a new key takes the destination bucket's defaults and an existing key keeps its own. The metadata
  directive does not affect them.
- `GetObject` and `HeadObject` return `x-pepperx-object-id`, the four `x-pepperx-file-*` headers, and `x-pepperx-change-counter`.

### `response-*` overrides

`GetObject` and `HeadObject` take the query parameters `response-content-type`, `response-content-language`,
`response-expires`, `response-cache-control`, `response-content-disposition`, and `response-content-encoding`. Each
one given replaces the response header of the same name for that response only, whatever the object stores. The
common use is a presigned link that downloads under a chosen file name:

```python
url = s3.generate_presigned_url("get_object", ExpiresIn=300, Params={
    "Bucket": "telemetry", "Key": "report.csv",
    "ResponseContentDisposition": 'attachment; filename="q4.csv"'})
```

Amazon S3 honors them only on signed requests (`400 InvalidRequest` on an anonymous one). A controller does not tell a
signed request from an unsigned one when `S3.AllowAnonymous` is true, so it honors them on every request; through
Warden every request is signed. A value holding a control character is `400 InvalidArgument`, so an override can
never split a response header.

### Object expiry

S3 has no per-object expiry of its own (lifecycle rules are bucket-wide and run on a daily schedule),
and PepperX does not fake one with lifecycle rules (it accepts only the
[version retention subset](#lifecycle-configuration)). It uses user metadata, which every S3 client
can send and read without anything PepperX-specific:

| User metadata (request header) | Value | Meaning |
|---|---|---|
| `x-amz-meta-pepperx-ttl-seconds` | Whole seconds, greater than zero | Expire this long after the write |
| `x-amz-meta-pepperx-expires-utc` | ISO 8601, for example `2026-12-31T23:59:59Z` | Expire at this time (must be in the future) |
| `x-amz-meta-pepperx-no-expiry` | `true` | Never expire, overriding the bucket's default TTL |

The controller reads them on `PutObject` (strings and structured values) and `CreateMultipartUpload` (for a
multipart upload the TTL runs from completion). Send at most one; more than one, or a malformed or
past value, fails with `InvalidArgument`. With none, the container's default TTL applies, if it has
one. The plain `x-pepperx-ttl-seconds` / `x-pepperx-expires-utc` / `x-pepperx-no-expiry` headers are
accepted as well, for clients that set raw headers.

`GetObject` and `HeadObject` return the expiry as `x-amz-meta-pepperx-expires-utc` (ISO 8601 UTC)
when the object has one, so SDKs surface it in their user-metadata collection:

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-object \
  --bucket sessions --key user-42 --body session.json \
  --metadata pepperx-ttl-seconds=3600

aws --endpoint-url http://127.0.0.1:8001 s3api head-object --bucket sessions --key user-42
# "Metadata": { "pepperx-expires-utc": "2026-12-05T18:44:16.800Z", "pepperx-value-type": "String" }
```

```python
s3.put_object(Bucket="sessions", Key="user-42", Body=data,
              Metadata={"pepperx-ttl-seconds": "3600"})
```

An expired object behaves exactly like a missing one: `GetObject` and `HeadObject` return
`NoSuchKey`/`404`, and `ListObjects` omits it, before it has been physically removed.

S3 has no operation to change an existing object's expiry without rewriting it. To change or clear
an expiry in place, use REST (`PUT /v1.0/containers/{bucket}/object/expiry`), RESP (`EXPIRE`,
`PERSIST`), WebSockets, or MCP; the S3 view reflects the change immediately. To set a bucket-wide
default, use `PUT /v1.0/containers/{bucket}/default-ttl`. See [`REST_API.md`](REST_API.md#expiry).

### Limits

The limits that apply to an object over S3 are controller settings, most of them in the `Storage` section and shared with
every other protocol:

| Limit | Setting | Default | Over it |
|---|---|---|---|
| Object size, however it was written (one `PutObject`, `PostObject`, or a completed multipart upload) | `Storage.MaxObjectBytes` | 5 GiB | `400 EntityTooLarge` |
| Key length, UTF-8 bytes | `Storage.MaxKeyBytes` | 1024 | `400 KeyTooLongError`, with `MaxSizeAllowed` |
| Tags on an object | `Storage.MaxTags` | 64 | `400 InvalidTag` |
| User metadata, names and values | `Storage.MaxUserMetadataBytes` | 2048 bytes | `400 MetadataTooLarge` |
| A structured value's envelope on a write | `Storage.MaxStructuredWriteBytes` | 64 MiB | `400 EntityTooLarge` |
| Members rendered in a structured value's envelope | `Storage.MaxRenderMembers` | 100,000 | The envelope is truncated (`"Truncated": true`) |
| Parts in a multipart upload | `S3.MultipartMaxParts` | 10,000 | `400 InvalidArgument` |
| Size of every part but the last | `S3.MultipartMinPartBytes` | 5 MiB | `400 EntityTooSmall` at completion |

In Memory mode a string is also capped at `Storage.Memory.MaxObjectBytes`, 512 MiB by default
([`MEMORY_MODE.md`](MEMORY_MODE.md)). Amazon S3 allows 10 tags on an object; PepperX allows `Storage.MaxTags`.

---

## Integrity

PepperX checks every integrity value a client sends and refuses the write when one does not match, before anything
is committed: a `Content-MD5`, an `x-amz-checksum-*` header or trailer, a multipart part checksum, and, on a controller with
`S3.AllowAnonymous` false, the `x-amz-content-sha256` hash. It also stores a checksum with every string object, the
client's or, when the client sent none, a CRC64NVME it computes itself (`S3.DefaultChecksumAlgorithm`, default
`Crc64Nvme`; `None` turns the default off). Amazon S3 has done the same since December 2024, and current SDKs
validate that stored checksum on download.

### Content-MD5

A request that sends `Content-MD5` (the base64 MD5 of its body, RFC 1864) has it checked, as Amazon S3 does, on every
operation that carries a body:

- `PutObject` (a string, an `aws-chunked` upload, or a [structured value](#structured-values)) and `UploadPart`. The
  body is hashed as it streams, with no second pass and no extra buffering, and compared when it ends, before the
  object or part is committed. For an `aws-chunked` body the digest is of the decoded payload, not the framing; for
  a structured value it is of the envelope bytes sent.
- `DeleteObjects`, `PutObjectTagging`, `PutBucketTagging`, `PutBucketVersioning`,
  `PutBucketLifecycleConfiguration`, `CompleteMultipartUpload`, `PutBucketAcl`, `PutObjectAcl`,
  `PutBucketOwnershipControls`, and `CreateBucket` (with a `CreateBucketConfiguration`). The XML body is checked
  before the operation runs.
- A [POST upload](#browser-based-post-uploads)'s `Content-MD5` field, against the file.

A value that is not the base64 encoding of 16 bytes is `400 InvalidDigest`, refused before the body is read. A
digest that does not match the body is `400 BadDigest`. Either way nothing changes: no object, no staged part (a part
already staged under the same number is kept), no deleted key, no tag, and no configuration. The header is
optional everywhere, so a client that does not send it is unaffected, and a request without a body (`GetObject`,
`HeadObject`, `CopyObject`, `UploadPartCopy`) ignores it.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-object --bucket my-bucket --key report.pdf \
  --body report.pdf --content-md5 "$(openssl dgst -md5 -binary report.pdf | openssl base64)"
```

The flexible checksums (`x-amz-checksum-*`) that current SDKs send instead of `Content-MD5` are verified too
([Flexible checksums](#flexible-checksums)); a request may carry both, and both are checked.

### Flexible checksums

Current SDKs and the AWS CLI send a CRC32, CRC32C, CRC64NVME, SHA1, or SHA256 checksum with every upload, and validate
one returned on download. On `PutObject` the controller:

- reads the checksum from its `x-amz-checksum-<algorithm>` header (`x-amz-checksum-crc32`, `-crc32c`,
  `-crc64nvme`, `-sha1`, `-sha256`), or from the `aws-chunked` trailer that `x-amz-trailer` names
  ([Upload modes](#upload-modes)). `x-amz-sdk-checksum-algorithm`, when sent, must name the same algorithm;
- computes the checksum of the bytes as they stream (the decoded payload for an `aws-chunked` body) and compares it
  when the body ends, before the object is committed. A mismatch is `400 BadDigest` with Amazon S3's message ("The
  CRC32 you specified did not match the calculated checksum.") and stores nothing; an overwrite leaves the object as
  it was;
- stores the checksum with the object as a full-object checksum and returns it: `PutObject` replies with
  `x-amz-checksum-<algorithm>` and `x-amz-checksum-type: FULL_OBJECT`;
- with no checksum sent, computes and stores CRC64NVME, as Amazon S3 does (`S3.DefaultChecksumAlgorithm`,
  [Listener settings](#listener-settings), turns this off).

`GetObject` and `HeadObject` with `x-amz-checksum-mode: ENABLED` return the stored checksum and its type for a
whole-object read; a ranged `GetObject` returns none, as Amazon S3 does, since the checksum describes the whole
object. Without the header nothing is returned. An SDK at its default settings sends the header and validates the
body it reads against the checksum.

`CopyObject` keeps the source's checksum. With `x-amz-checksum-algorithm` it computes a new checksum of that
algorithm over the copied bytes; a source without a checksum (one written by PepperX before 0.3.0, or with the default
off) gets CRC64NVME. The `CopyObjectResult` carries the checksum (`ChecksumCRC64NVME` and the others, and `ChecksumType`).

| Request | Answer |
|---|---|
| A checksum that does not match the body | `400 BadDigest`, nothing stored |
| A value that is not base64 of the algorithm's digest length (4 bytes for the CRC32s, 8 for CRC64NVME, 20 for SHA1, 32 for SHA256) | `400 InvalidRequest` ("Value for x-amz-checksum-crc32 header is invalid."), before the body is read |
| More than one checksum (two headers, or a header and a trailer) | `400 InvalidRequest` |
| `x-amz-sdk-checksum-algorithm` naming no algorithm, another algorithm, or one with no value sent | `400 InvalidRequest` |
| `x-amz-trailer` naming a checksum on a body that is not `aws-chunked` | `400 InvalidRequest` |
| An `aws-chunked` body without the trailer `x-amz-trailer` names (absent, or another checksum in its place) | `400 MalformedTrailerError` |
| `CopyObject` with an `x-amz-checksum-algorithm` that names no algorithm | `400 InvalidRequest` |

A [structured value](#structured-values) keeps no checksum (its bytes over S3 are a rendered envelope): a checksum sent
with a structured `PutObject` is verified against the envelope bytes (`400 BadDigest` on a mismatch) but not stored
or returned, and none is computed for it. Over REST the stored checksum appears in the object's metadata
(`ChecksumAlgorithm`, `ChecksumValue`, `ChecksumType`; [`REST_API.md`](REST_API.md)), and a string written over REST,
WebSockets, or MCP gets the same default CRC64NVME a `PutObject` gets (`S3.DefaultChecksumAlgorithm` governs both), so
`GetObject` with `x-amz-checksum-mode` returns it whatever protocol wrote the object. Multipart uploads are described
in [Multipart checksums](#multipart-checksums).

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-object --bucket my-bucket --key report.pdf \
  --body report.pdf --checksum-algorithm SHA256
aws --endpoint-url http://127.0.0.1:8001 s3api head-object --bucket my-bucket --key report.pdf --checksum-mode ENABLED
```

### Multipart checksums

A multipart upload carries checksums too, as on Amazon S3; `aws s3 cp`, AWSSDK.S3 `TransferUtility`, boto3
`upload_file`, and the JavaScript v3 `Upload` helper use them at their default settings.

- **`CreateMultipartUpload`** takes `x-amz-checksum-algorithm` (CRC32, CRC32C, CRC64NVME, SHA1, SHA256) and
  `x-amz-checksum-type`: `COMPOSITE` (a checksum of the part checksums) or `FULL_OBJECT` (the checksum of the whole
  object). `FULL_OBJECT` is for CRC32, CRC32C, and CRC64NVME only, and `COMPOSITE` for every algorithm but CRC64NVME.
  Without a type, CRC64NVME is `FULL_OBJECT` and the others `COMPOSITE`. The answer carries both headers.
- **`UploadPart`** verifies a part's checksum (an `x-amz-checksum-<algorithm>` header or an `aws-chunked` trailer, as
  for [`PutObject`](#flexible-checksums)): a mismatch is `400 BadDigest` and leaves any part already staged under that
  number; a checksum of another algorithm than the upload's is `400 InvalidRequest`. A part sent without one gets the
  upload's algorithm computed. The checksum is stored with the part and returned. **`UploadPartCopy`** computes the
  part's checksum over the copied bytes and returns it in `CopyPartResult`.
- **`ListParts`** reports `ChecksumAlgorithm`, `ChecksumType`, and each part's `Checksum<ALGORITHM>`.
- **`CompleteMultipartUpload`** compares each `<Checksum<ALGORITHM>>` the body lists with the stored part checksum: a
  mismatch is `400 InvalidPart`, and a `COMPOSITE` upload must list every part's (`400 InvalidRequest` naming the
  missing part); a `FULL_OBJECT` upload may leave them out. The object checksum is then:
  - `COMPOSITE`: the algorithm over the concatenated binary part checksums, in base64, with `-N` (N parts), for
    example `HN6BDA==-1`;
  - `FULL_OBJECT`: the part CRCs combined into the CRC of the whole object (no second read of the bytes), so it equals
    the checksum of a single `PutObject` of the same bytes, and an SDK validates a whole download against it.

  An `x-amz-checksum-<algorithm>` header on the request is the expected whole-object checksum (`400 BadDigest` "The
  crc32 you specified did not match the calculated checksum." when it differs, the algorithm in lower case as Amazon
  S3 words it; for `COMPOSITE` with or without `-N`); `x-amz-checksum-type` must be the upload's, and a header of another
  algorithm is `400 InvalidRequest`. Any refusal leaves the upload open, so it can be completed again. The result
  carries `Checksum<ALGORITHM>` and `ChecksumType`.
- **Reading.** `HeadObject` and `GetObject` with `x-amz-checksum-mode: ENABLED` return the object's checksum and type
  (an SDK does not validate a `-N` value, as for Amazon S3 composite checksums); with `partNumber` they return the
  part's own checksum and `x-amz-checksum-type: COMPOSITE` for a `COMPOSITE` object, and no checksum and no type for
  a `FULL_OBJECT` one, as Amazon S3 does ([reading by part](#reading-by-part)). Over REST the object's metadata carries the checksum
  (`ChecksumValue` with its `-N`, `ChecksumType` `Composite` or `FullObject`) and `PartCount`.
- **An upload without an algorithm** verifies a part checksum that is sent (`BadDigest` on a mismatch) but stores none,
  so a completion that lists any part checksum (whatever its algorithm or value) is `400 InvalidPart`, as on Amazon
  S3. The object gets the [default CRC64NVME](#flexible-checksums)
  (`FULL_OBJECT`, computed as the parts are assembled), or the whole-object checksum the completion request names,
  verified the same way. A multipart upload completed over REST gets the default CRC64NVME too.
- **`CopyObject`** of a `COMPOSITE` object writes a single-part object with a `FULL_OBJECT` checksum of the same
  algorithm, as Amazon S3 does.

`ListMultipartUploads` does not report an upload's `ChecksumAlgorithm` and `ChecksumType`, and `GetObjectAttributes`
is not implemented ([What is not implemented](#how-a-controller-answers-them)).

```bash
aws --endpoint-url http://127.0.0.1:8001 s3 cp ./big.bin s3://my-bucket/big.bin            # CRC64NVME FULL_OBJECT
aws --endpoint-url http://127.0.0.1:8001 s3 cp ./big.bin s3://my-bucket/big.bin --checksum-algorithm SHA256
aws --endpoint-url http://127.0.0.1:8001 s3api head-object --bucket my-bucket --key big.bin --checksum-mode ENABLED
aws --endpoint-url http://127.0.0.1:8001 s3api get-object --bucket my-bucket --key big.bin --part-number 2 \
  --checksum-mode ENABLED part2.bin
```

---

## Conditional requests

Reads and writes take the HTTP conditional headers as Amazon S3 does. A read uses them to revalidate a cached copy
(`304 Not Modified`) or to make sure it is reading the version it expects (`412 Precondition Failed`); a write uses
`If-None-Match: *` to create a key only once and `If-Match` to compare and swap. The same evaluator serves REST, so a
validator taken over one protocol works on the other.

### Conditional reads

`GetObject` (whole or with `Range`, of the current object or of a `versionId`) and `HeadObject` evaluate `If-Match`,
`If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` as Amazon S3 does, in the order of RFC 9110 section
13.2.2, before any byte of the object is read and before a `Range` is checked:

| Step | Header | Fails when | Answer |
|---|---|---|---|
| 1 | `If-Match` | no listed ETag equals the object's (`*` matches any object) | `412 PreconditionFailed` |
| 2 | `If-Unmodified-Since`, only when `If-Match` is absent | the object was written after the date | `412 PreconditionFailed` |
| 3 | `If-None-Match` | a listed ETag equals the object's (`*` matches any object) | `304 Not Modified` |
| 4 | `If-Modified-Since`, only when `If-None-Match` is absent and the date is not later than the server's clock | the object was not written after the date | `304 Not Modified` |

So the pairs Amazon S3 documents hold: a true `If-Match` with a false `If-Unmodified-Since` is `200` (or `206`), and
an `If-None-Match` that matches (the condition is false) with a true `If-Modified-Since` is `304`. Both `412`
conditions are checked before either `304` one.

- **`304 Not Modified`** carries `ETag` and `Last-Modified` (and `x-amz-version-id` in a versioned bucket) and no body
  or `Content-Type`.
- **`412 PreconditionFailed`** is the S3 XML error with a `Condition` element naming the header that failed
  (`If-Match` or `If-Unmodified-Since`). A `HEAD` gets the status without a body, as every `HEAD` error does.
- **Comparison.** ETags compare with or without quotes, a `W/` prefix is ignored, and a comma-separated list matches
  when any entry does. Dates compare at whole seconds, the resolution of an HTTP date; `If-Modified-Since` equal to
  `Last-Modified` is `304`. A date that is not a valid HTTP date is ignored (RFC 9110), so the read proceeds.
- **`Last-Modified`** is the time the object's bytes were last written: by `PutObject`, `CompleteMultipartUpload`,
  `CopyObject` (onto the destination), or a restore of a version. Changing its tags (`PutObjectTagging`,
  `DeleteObjectTagging`) or its metadata over REST does not change it, as a tag change does not in Amazon S3.
  `GetObject`, `HeadObject`, and `ListObjects` report the same value, and a named version reports its own.
- **A structured value** compares the ETag of its rendered JSON envelope, the one `HeadObject` and `GetObject`
  report; any change to the value changes it. Its `Last-Modified` is the time of its last write.
- **A missing key** is `404 NoSuchKey` (and a delete marker's version ID `405 MethodNotAllowed`) whatever the
  conditions, as in Amazon S3.
- **Over REST too.** REST `GET` and `HEAD` of an object send the same `ETag` and `Last-Modified` and evaluate the same
  headers with the same evaluator, so a validator taken from one protocol revalidates on the other; REST answers a
  `412` with its JSON error body (`PreconditionFailed`). See
  [`REST_API.md`](REST_API.md#conditional-reads).

```bash
# Revalidate a cached copy: 304 with no body while the object is unchanged.
aws --endpoint-url http://127.0.0.1:8001 s3api get-object --bucket my-bucket --key report.pdf \
  --if-none-match '"5d41402abc4b2a76b9719d911017c592"' report.pdf
```

### Conditional writes

`PutObject`, `CompleteMultipartUpload`, and `CopyObject` (for the destination key) take `If-None-Match: *` and
`If-Match`, and `DeleteObject` takes `If-Match`, as Amazon S3 does. The condition is checked against the key's
current object, and checked again when the write commits, so it holds atomically against every other writer of
the key, on one controller or across a cluster:

| Header | Writes when | Otherwise |
|---|---|---|
| `If-None-Match: *` | the key has no current object (none, deleted, expired, or a delete marker as the latest version) | `412 PreconditionFailed` |
| `If-Match: <etag>` | the current object's ETag is one of those listed (`*` matches any object) | `412 PreconditionFailed`, or `404 NoSuchKey` when the key has no current object |

- **`412 PreconditionFailed`** carries a `Condition` element naming the header (`If-None-Match` or `If-Match`). Nothing
  is written; the body of a `PutObject` is not stored.
- **`409 ConditionalRequestConflict`** answers a write whose condition held when it was checked but not when it
  committed, because another write or delete of the same key committed in between. Retry the request (read the
  object again first for `If-Match`). Of concurrent `If-None-Match: *` writers exactly one succeeds; each other one
  gets `412` or `409`.
- **ETags** compare as for [conditional reads](#conditional-reads): quoted or not, `W/` ignored, a list matches when
  any entry does. A structured value compares the ETag of its JSON envelope, the one `HeadObject` reports, and any
  change to the value (a member, its tags, or its expiry) makes that ETag stale for the write.
- **`CompleteMultipartUpload`** checks the condition at completion, not at `CreateMultipartUpload`. A `412` leaves
  the upload open, so it can be completed again with a condition that holds (or aborted); a `409` consumes the
  upload and its parts, as Amazon S3 requires the upload to be started again.
- **`CopyObject`**: `If-None-Match` and `If-Match` are the destination's conditions; the source's are the
  `x-amz-copy-source-if-*` headers ([CopyObject](#copyobject)). A structured-value source with a destination
  condition is `501 NotImplemented`.
- **`DeleteObject`** with `If-Match` deletes (or, in a versioned bucket, adds a delete marker) only when the current
  object matches; a key with no current object is `404 NoSuchKey`, where an unconditional delete is `204`.
  `If-Match` together with `versionId`, and `If-None-Match` on a delete, are `501 NotImplemented`.
  `DeleteObjects` does not take per-object ETag conditions.
- **Not write conditions.** `If-None-Match` with an ETag rather than `*` is `501 NotImplemented`, as in Amazon S3.
  `If-Modified-Since` and `If-Unmodified-Since` are not conditions on a write and are ignored.
- **REST** `PUT` and `POST` on `/v1.0/containers/{container}/object` take the same headers with the same results
  ([REST conditional writes](REST_API.md#conditional-writes)).

```bash
# Create a key only if it does not exist (a lock, a one-time initialisation).
aws --endpoint-url http://127.0.0.1:8001 s3api put-object --bucket my-bucket --key lock \
  --body lock.json --if-none-match '*'

# Compare and swap: write only if nobody changed the object since it was read.
aws --endpoint-url http://127.0.0.1:8001 s3api put-object --bucket my-bucket --key counter \
  --body next.txt --if-match '"5d41402abc4b2a76b9719d911017c592"'
```

```python
try:
    s3.put_object(Bucket="my-bucket", Key="counter", Body=b"6", IfMatch=etag)
except s3.exceptions.ClientError as e:
    if e.response["Error"]["Code"] in ("PreconditionFailed", "ConditionalRequestConflict"):
        pass  # somebody else wrote first: read again and retry
```

---

## Reading by part

`GetObject?partNumber=N` and `HeadObject?partNumber=N` address one part of an object, as Amazon S3 does, so
part-based downloaders (the AWS SDK for Java v2 transfer manager, AWSSDK.S3 `TransferUtility` with
`MultipartDownloadType.PART`) fetch an object by the boundaries it was uploaded with:

- **A multipart object** (completed with `CompleteMultipartUpload`) answers part `N` with `206 Partial Content`, that
  part's bytes, `Content-Range: bytes start-end/total` (the whole object's size), `Content-Length` of the part,
  `x-amz-mp-parts-count` (its number of parts), and the whole object's `ETag`. `HeadObject` answers the same headers
  without a body.
- **A single-part object** (a `PutObject`, a `CopyObject`, a structured value's envelope) has one part: `partNumber=1`
  answers `206` with the whole object and no `x-amz-mp-parts-count`. An empty object's part 1 is a `200` with an empty
  body (no range of bytes can describe it).
- **A part past the last** is `416 InvalidPartNumber`, with `PartNumberRequested` and `ActualPartCount` in the XML
  error (no body on `HEAD`). A value that is not a whole number from 1 to 10,000 is `400 InvalidArgument`.
- **`partNumber` with a `Range` header** is `400 InvalidRequest` ("Cannot specify both Range header and partNumber
  query parameter"), checked before the object is looked up.
- **With `versionId`**, the part comes from that version, which keeps its own layout; the answer names the version.
- **With the [conditional headers](#conditional-reads)**, the conditions compare the whole object's `ETag` and
  `Last-Modified` and are evaluated before the part number, so a failing condition is `412` or `304` even for a part
  past the last.
- **`x-amz-checksum-mode: ENABLED`** reports the object's checksum for part 1 of a single-part object (it is the whole
  object). For a part of a multipart object with a `COMPOSITE` checksum it reports that part's own checksum and
  `x-amz-checksum-type: COMPOSITE` ([multipart checksums](#multipart-checksums)); a part of a `FULL_OBJECT` object, or
  of an upload that named no algorithm, reports no checksum and no type, as Amazon S3 does.
- **[`response-*` overrides](#response--overrides)**, user metadata, and content headers apply as on a whole read.
- **The layout** is recorded when a multipart upload completes. A multipart object completed by a PepperX older than 0.3.0
  (schema migration 9, "Object attributes", added the stored layout) has none and reads as a single-part object: `partNumber=1` is the
  whole object. Its `-N` ETag is unchanged. A `CopyObject` of a multipart object writes a single-part object, as
  Amazon S3 does.

```bash
# The parts count and the first part, then the rest by number.
aws --endpoint-url http://127.0.0.1:8001 s3api head-object --bucket my-bucket --key big.bin --part-number 1
aws --endpoint-url http://127.0.0.1:8001 s3api get-object --bucket my-bucket --key big.bin --part-number 2 part2.bin
```

---

## Addressing

A request names its bucket in the path (path-style, `/{bucket}/{key}`) or in the host name (virtual-hosted style,
`{bucket}.{base domain}/{key}`). Path-style works on every controller with no setting, against an IP address or any host
name, and it is what the examples in this document use. The SDKs default to virtual-hosted style for Amazon S3, and
some tools cannot be switched, so a controller answers that style too once it knows its base domains.

### Virtual-hosted-style addressing

```json
"S3": { "BaseDomains": [ "s3.example.com" ] }
```

or `PEPPERX_S3_BASE_DOMAINS=s3.example.com`. Then:

- A request whose `Host` is `{bucket}.s3.example.com` (any port) is virtual-hosted: the bucket is the first label and
  the path is the key. `photos.s3.example.com/2026/a.jpg` is bucket `photos`, key `2026/a.jpg`.
- A request to `s3.example.com` itself, to an IP address, or to any other name is path-style. Both styles
  work on the same listener at once.
- Several base domains may be listed; the longest one that matches wins. A name is written without a scheme, port,
  path, or wildcard (`*.s3.example.com` and a trailing dot are accepted and normalized). Bucket names in PepperX have
  no dots, so a host two labels under the base domain (`a.b.s3.example.com`) is `404 NoSuchBucket`.
- With no base domains (the default) nothing changes: every request is path-style, whatever its host.

Answers follow the request's style: the `Location` of `CompleteMultipartUpload` is an absolute URL, as Amazon S3
returns it, `{scheme}://{host}/{key}` on a virtual-hosted request and `{scheme}://{host}/{bucket}/{key}` on a
path-style one, where the host is the request's `Host` and the key is percent-encoded (`/` as `%2F`); through Warden
the scheme and host are the ones the client addressed. The `Resource` of an error is `/{key}` or `/{bucket}/{key}`
in the same way. Presigned URLs work in both styles, with Signature Version 4 and Version 2 (Version 2 signs `/{bucket}/{key}` either way).

What the deployment provides:

- **DNS.** A wildcard record, `*.s3.example.com`, pointing at the controller or its load balancer, and one for
  `s3.example.com` if path-style clients use that name. A bucket created later needs no new record.
- **TLS.** A certificate for `*.s3.example.com` (and `s3.example.com`) on whatever terminates TLS: a controller's S3 listener
  has none, so that is the load balancer or [Warden](#through-warden). A wildcard covers one label, which is why bucket
  names without dots matter.
- **The `Host` header unchanged.** A proxy in front of the controller must pass the client's `Host`, as signatures cover it
  anyway.

Clients:

```bash
# AWS CLI: ~/.aws/config
[default]
s3 =
    addressing_style = virtual
aws --endpoint-url http://s3.example.com:8001 s3 ls s3://photos/
```

```python
s3 = boto3.client("s3", endpoint_url="http://s3.example.com:8001",
                  config=Config(s3={"addressing_style": "virtual"}), ...)
```

For the AWS SDK for .NET, leave `ForcePathStyle` false and set `ServiceURL` to the base domain; for the AWS SDK for
JavaScript v3, leave `forcePathStyle` false. On one machine, `*.localhost` resolves to the loopback address on most
systems, so `S3.BaseDomains: [ "s3.localhost" ]` and `http://s3.localhost:8001` try it without DNS.

---

## Authentication

By default a controller's S3 surface does not authenticate, consistent with PepperX being unauthenticated
infrastructure. It accepts unsigned requests and requests signed with any access key and any secret,
Signature Version 4 or 2, and it does not verify signatures.

Static credentials exist (`S3.StaticAccessKey` / `S3.StaticSecretKey`, both `pepperx` by default) because
most S3 clients refuse to send an unsigned request; the AWS SDKs in particular will not construct one. With the
default settings, configure any client with them (or with any other pair). They are a client-compatibility
affordance there, not a security control.

### `S3.AllowAnonymous`

`S3.AllowAnonymous` (default `true`) decides whether the controller checks requests at all:

| `AllowAnonymous` | Unsigned request | Signed with `StaticAccessKey` and `StaticSecretKey` | Signed with another secret | Signed with another access key |
|---|---|---|---|---|
| `true` (default) | Accepted | Accepted | Accepted | Accepted |
| `false` | `403 AccessDenied` | Accepted | `403 SignatureDoesNotMatch` | `403 AccessDenied` |

With `false`, the controller verifies each request's signature against its one static credential pair, so the pair is
then a shared secret: change `StaticSecretKey` from the default, and give it only to the clients that may use the
controller. A controller refuses to start with `false` and an empty `StaticAccessKey` or `StaticSecretKey`. A refused request
runs nothing, and authentication comes first: an unsigned request for an
[unsupported subresource](#how-a-controller-answers-them) gets `403`, not `501`.

What `false` does not do:

- **It is one credential, not users or permissions.** Every client holding the pair can do everything the S3
  surface allows, in every bucket. For per-tenant, per-role S3 access, put [Warden](#through-warden) in front of
  the controller.
- **It applies to S3 only.** REST, RESP, WebSockets, and MCP stay unauthenticated, so the same data is reachable
  there unless the network keeps clients away from those ports.
- **Leave it `true` on a controller behind Warden.** Warden checks its clients' signatures with their own credentials
  and forwards the request unchanged, so the controller would see signatures made with secrets it does not have.

### Signature Version 4 in the header

With `S3.AllowAnonymous` false, a request signed in its `Authorization` header with `AWS4-HMAC-SHA256` is checked
against the static pair before it runs. The credential scope's region is not restricted (the signature covers it),
so a client configured for any region works. How the body is checked depends on its [upload mode](#upload-modes).
Only the last case below holds the body in memory:

- **A signed payload hash** (`x-amz-content-sha256` a SHA-256 hex digest) is hashed as the body streams and compared
  when it ends, before anything is committed: a mismatch is `400 XAmzContentSHA256Mismatch`.
- **`UNSIGNED-PAYLOAD`** and **`STREAMING-UNSIGNED-PAYLOAD-TRAILER`** (what `aws s3 cp` sends at its defaults, even
  over HTTP) are checked by the header signature alone; the trailer's checksum is verified, not signed.
- **The two signed streaming modes** have their seed signature checked in the header and every chunk and trailer
  signature checked as the body streams ([Chunk and trailer signatures](#chunk-and-trailer-signatures)).
- **No `x-amz-content-sha256` at all** (the AWS SDKs and CLI always send one; some generic signers do not) is still
  signed over the body's hash, which S3Server computes by reading the body into one array. Such a request may carry
  at most 2,147,483,591 bytes; a larger one is `400 EntityTooLarge`, before anything is read or stored.

### Presigned URLs

With `S3.AllowAnonymous` false, a controller verifies presigned URLs against its static credential pair, so a URL made
by `aws s3 presign`, an AWS SDK (`GetPreSignedURL`, boto3 `generate_presigned_url`), or any other S3 signer works
for the operation, bucket, and key it was signed for, `GET`, `HEAD`, `PUT`, and the rest alike. With `true` (the
default) a presigned URL is accepted like any other request, without being checked.

- **Signature Version 4** (`X-Amz-Algorithm`, `X-Amz-Credential`, `X-Amz-Date`, `X-Amz-Expires`,
  `X-Amz-SignedHeaders`, `X-Amz-Signature` in the query) is verified by S3Server: the URL is valid from its
  `X-Amz-Date`, less 15 minutes of clock skew, until `X-Amz-Expires` seconds later, and `X-Amz-Expires` must be at
  most 604800 (7 days); `X-Amz-Expires=0` is an expired URL (`403 AccessDenied`, "Request has expired"), as Amazon S3
  answers it. The credential must have the five parts `<access key>/<date>/<region>/<service>/aws4_request`;
  its region is not restricted (it is covered by the signature), as for a signed header. A scope naming another
  service, or a date other than `X-Amz-Date`'s, gets `400 AuthorizationQueryParametersError` with Amazon S3's
  message ("Error parsing the X-Amz-Credential parameter; incorrect service ..." and "Invalid credential date ...").
- **Signature Version 2** query signing (`AWSAccessKeyId`, `Expires`, `Signature`; what boto3's
  `generate_presigned_url` makes by default for a custom endpoint) is verified too, by S3Server, since a controller
  accepts Signature Version 2 in the `Authorization` header (Warden refuses both forms). `Expires` is a Unix time;
  a URL past it gets `403 AccessDenied` "Request has expired", with no clock skew allowed. The sub-resources and
  [`response-*` overrides](#response--overrides) in the query are signed with their decoded values, as Amazon S3
  signs them, so a boto3 link that downloads under a chosen file name works.
- The payload of a presigned `PUT` is not signed (`UNSIGNED-PAYLOAD`), as with Amazon S3.
- **`x-amz-*` headers in the query** of a Signature Version 4 URL apply as if they were sent as headers, as on Amazon
  S3: `x-amz-meta-*`, `x-amz-tagging`, `x-amz-acl`, `x-amz-checksum-*`, `x-amz-copy-source`, and the rest. The AWS SDK
  for JavaScript v3 puts them there. The URL's signature covers them, so the value in the query replaces an unsigned
  header of the same name.

**JavaScript v3 uploads that fail with `400 BadDigest`.** `getSignedUrl` for a `PutObjectCommand` without a body adds,
by default, the CRC32 of an *empty* body (`x-amz-checksum-crc32=AAAAAA==`) to the URL. The upload's real bytes then do
not match it, and the upload is refused, as Amazon S3 refuses it. Create the client that presigns with
`requestChecksumCalculation: "WHEN_REQUIRED"`.

| Presigned URL | Code | HTTP |
|---|---|---|
| Expired, or `X-Amz-Expires=0` (`Request has expired`, either signature version), or signed more than 15 minutes in the future (`Request is not valid yet`) | `AccessDenied` | 403 |
| An access key other than `S3.StaticAccessKey` | `AccessDenied` | 403 |
| Signed with another secret, or changed after signing (another method, key, signature, or an added query parameter) | `SignatureDoesNotMatch` | 403 |
| Missing or malformed presign parameters, an algorithm other than `AWS4-HMAC-SHA256`, a negative `X-Amz-Expires` or one over 604800, or a credential scope naming another service or a date other than `X-Amz-Date`'s | `AuthorizationQueryParametersError` | 400 |
| An `Authorization` header with presign parameters of either version ("Only one auth mechanism allowed; ...") | `InvalidArgument` | 400 |

A refused presigned request runs nothing: a refused presigned `PUT` stores nothing.

### Chunk and trailer signatures

In the two signed streaming modes each chunk carries a `chunk-signature`, chained from the seed signature in the
`Authorization` header: chunk *n* signs its own data and chunk *n-1*'s signature, and the terminal zero-length chunk
is signed the same way. With `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` the trailer is signed too
(`x-amz-trailer-signature`, chained from the terminal chunk's signature), so the trailing checksum is protected
against tampering, not only against corruption.

A controller with `S3.AllowAnonymous` false and `S3.VerifyChunkSignatures` true (the default) verifies the whole chain while
the body streams, on `PutObject` and `UploadPart`, without holding the body in memory: each chunk's signature is
checked when its last byte has been read, the terminal chunk's before the trailer, and the trailer's before the
trailing checksum ([Flexible checksums](#flexible-checksums)). Any of these is refused with
`403 SignatureDoesNotMatch`, and nothing is stored (an existing object is left as it was, and a refused part is not
recorded):

- a chunk whose data or signature was changed after signing, or that has no `chunk-signature`;
- a changed, added, or removed trailer field, a changed or missing `x-amz-trailer-signature`;
- any trailer on `STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, which signs none;
- a signed streaming mode on a request not signed with `AWS4-HMAC-SHA256` in the `Authorization` header.

The same chain is verified on every request whose body is an XML document sent signed streaming: `PutObjectTagging`,
`PutBucketTagging`, `DeleteObjects`, `CompleteMultipartUpload`, `CreateBucket`, `PutBucketAcl`, `PutObjectAcl`,
`PutBucketOwnershipControls`, `PutBucketLifecycleConfiguration`, and `PutBucketVersioning`. A tampered document is
`403 SignatureDoesNotMatch` before the operation runs, so nothing changes.

A body cut short is `400 IncompleteBody`, as above. After a failed signature the controller reads and discards up to 64 MiB
of the rest of the body, so a client still sending gets the `403`; past that the connection is closed without an
answer. `STREAMING-UNSIGNED-PAYLOAD-TRAILER` has no chunk signatures (its trailing checksum is verified, not signed),
and with `S3.AllowAnonymous` true nothing is checked. Through Warden, Warden verifies the same chain with the
credential's signing key as it forwards the body, holding each chunk until it verifies
([Through Warden](#through-warden)).

### Signature Version 2

A controller accepts Signature Version 2 (`Authorization: AWS <access key>:<signature>`, the `AWSAccessKeyId`, `Expires`,
and `Signature` query parameters, and a POST form's `AWSAccessKeyId` and `signature`) and, with `S3.AllowAnonymous`
false, verifies it against the static pair as it does Version 4. Older clients, and boto3's presigned URLs and POST
forms against a custom endpoint, still sign that way, and on a controller there is no reason to break them. Warden refuses
every Version 2 form with `400 InvalidRequest` and accepts only Version 4 ([Through Warden](#through-warden)), so a
client that moves from a controller to Warden may need its signature version set, boto3 with
`Config(signature_version="s3v4")`. The signed streaming modes are Version 4 only: one on a request signed with
Version 2 is `403 SignatureDoesNotMatch`.

---

## Presigned URLs and POST uploads

A presigned URL lets someone without credentials run one request: a server signs the operation, bucket, and key,
and hands the link to a browser, a `curl` script, or another service. A controller verifies it when `S3.AllowAnonymous` is
false ([Presigned URLs](#presigned-urls) has the rules and the answers); with the default `true` every request is
accepted anyway, so the link works without being checked.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3 presign s3://telemetry/report.csv.gz --expires-in 300
curl -o report.csv.gz "<the URL it printed>"
```

A presigned download can also choose how the browser saves the file, with the
[`response-*` overrides](#response--overrides) (`ResponseContentDisposition` in boto3, for example), which are part
of what is signed. Uploading from a page is the other half: a presigned `PUT` for a script, or a POST form for a
plain HTML page, below. Either one needs [CORS](#browser-access-cors) when the page reads the answer.

### Browser-based POST uploads

A web page can upload a file straight to a bucket with an HTML form (`POST /{bucket}`, `multipart/form-data`), under a
policy a server signed: the "presigned POST" of boto3's `generate_presigned_post`, the AWS SDK for JavaScript's
`createPresignedPost` (`@aws-sdk/s3-presigned-post`), and the AWS SDK for .NET's `CreatePresignedPostAsync`. The form's
fields come first and the file last, as Amazon S3 requires; fields after the file are ignored.

```python
post = s3.generate_presigned_post("photos", "uploads/${filename}",
                                  Conditions=[["starts-with", "$key", "uploads/"], ["content-length-range", 1, 10485760]],
                                  ExpiresIn=600)
# post["url"] and post["fields"] go into the page's <form>, with <input type="file" name="file"> last.
```

- **The policy** (the base64 `policy` field) is evaluated as Amazon S3 documents it: `expiration`, then every
  condition, `eq` (an object `{"field": "value"}`, every property of it, or `["eq", "$field", "value"]`),
  `starts-with` (an empty value matches anything; `Content-Type` is checked for each comma-separated value), and
  `content-length-range` (the file's size, in bytes, inclusive). Field names match without regard to case; values
  are compared exactly. `$bucket` is compared with the bucket posted to. Every form field must be covered by a
  condition, apart from `policy`, `x-amz-signature`, `signature`, `AWSAccessKeyId`, `file`, and `x-ignore-*`
  (`403 AccessDenied` "Extra input fields: ..."). A failed condition is `403 AccessDenied` naming it ("Invalid
  according to Policy: Policy Condition failed: ..."), an expired policy `403 AccessDenied` ("Policy expired."), a
  policy that does not decode `400 InvalidPolicyDocument`, and a file outside `content-length-range`
  `400 EntityTooLarge` or `400 EntityTooSmall` (checked while the file streams; nothing is stored). The policy is
  always enforced; a form with no policy on a controller with `S3.AllowAnonymous` true has no conditions.
- **The signature.** With `S3.AllowAnonymous` false the policy's signature is verified: Signature Version 4
  (`x-amz-algorithm`, `x-amz-credential`, `x-amz-date`, `x-amz-signature`) or Version 2 (`AWSAccessKeyId`,
  `signature`) with the controller's static keys, and an unsigned form is refused (`403 AccessDenied`). With
  `S3.AllowAnonymous` true the signature is not checked, as for every other request. A Signature Version 4
  `x-amz-credential` that is not `<access key>/<date>/<region>/<service>/aws4_request`, or that names a service other
  than `s3`, is `400 InvalidArgument` with Amazon S3's message; an `x-amz-date` on another day than the scope date is
  accepted, as Amazon S3 accepts it.
- **`${filename}`** in any field is replaced with the name of the file the browser sent, without its directories
  (`C:\fakepath\photo.png` gives `photo.png`). Conditions are evaluated against the fields after the
  substitution, as Amazon S3 does (an `eq` on `$key` sees `uploads/photo.png`, not `uploads/${filename}`).
- **The policy's conditions.** An object condition names exactly one field (`{"acl":"private"}`); one with none or
  more than one, and an operator other than `eq`, `starts-with`, and `content-length-range`, are
  `400 InvalidPolicyDocument` with Amazon S3's message.
- **What is stored.** The file, with the form's `Content-Type` field (else `binary/octet-stream`, as Amazon S3
  stores it; the file part's own `Content-Type` is not used), the content
  headers (`Cache-Control`, `Content-Disposition`, `Content-Encoding`, `Content-Language`, `Expires`), the
  `x-amz-meta-*` user metadata ([User metadata and content headers](#user-metadata-and-content-headers);
  the [expiry](#object-expiry) fields such as `x-amz-meta-pepperx-ttl-seconds` too), tags from a `tagging` field
  (the `<Tagging>` XML of `PutObjectTagging`; `400 MalformedXML` otherwise), and a checksum
  ([Flexible checksums](#flexible-checksums)): a `x-amz-checksum-*` field is verified against the file
  (`400 BadDigest`), `x-amz-checksum-algorithm` alone computes that algorithm, and with neither the default
  (`S3.DefaultChecksumAlgorithm`) is computed. `Content-MD5` is verified. An `acl` field and the
  `x-amz-server-side-encryption`, `x-amz-storage-class`, and other request headers sent as fields follow the same
  rules as on `PutObject` ([ACLs and Object Ownership](#acls-and-object-ownership),
  [Headers PepperX refuses](#headers-pepperx-refuses)). In a versioned bucket a new version is added and the answer
  carries `x-amz-version-id`.
- **Structured values** cannot be written by a form: the envelope `Content-Type` is `400 InvalidArgument`
  ([Structured values](#structured-values)).
- **The answer.** With `success_action_redirect`, `303 See Other` to that URL with `bucket`, `key`, and `etag` added
  to its query. Otherwise `success_action_status`: `200` or `204` with no body, `201` with a `PostResponse`
  (`Location`, `Bucket`, `Key`, `ETag`); any other value, or none, is `204`. The `200`, `201`, and `204` answers carry `ETag` and
  `Location`.
- **Limits.** The fields before the file may total 20 KB (`400 MaxPostPreDataLengthExceeded`). A form without a
  file or without `key` is `400 InvalidArgument`; a body that is not a form `400 MalformedPOSTRequest`.
- **CORS.** A plain HTML form posts by navigating, which needs no CORS. A page that uploads with `fetch` or
  `XMLHttpRequest` and reads the answer needs CORS: list its origin in `S3.CorsOrigins`
  ([Browser access (CORS)](#browser-access-cors)), and the controller answers the preflight (if the page sends one) and
  lets the page read the `204`, the `201` `PostResponse`, `ETag`, `Location`, and any refusal. Through Warden,
  Warden's CORS policy applies ([Through Warden](#through-warden)).

### Browser access (CORS)

A web page on another origin can call a controller's S3 listener directly (the AWS SDK for JavaScript in the browser,
`fetch`, a [POST upload](#browser-based-post-uploads)) once its origin is listed in `S3.CorsOrigins`:

```json
"S3": { "CorsOrigins": [ "https://app.example.com", "http://127.0.0.1:5173" ] }
```

or `PEPPERX_S3_CORS_ORIGINS=https://app.example.com,http://127.0.0.1:5173`. `*` allows any origin. An entry must be
`*` or `scheme://host[:port]` with `http` or `https` and no path; anything else stops the controller at startup naming
`S3.CorsOrigins`. Empty, the default, the listener sends no CORS headers at all. The setting applies to the
S3 listener only; the REST listener has its own CORS, which allows any origin. A controller behind Warden leaves it empty:
Warden answers CORS itself ([Through Warden](#through-warden)). The rules are Warden's (they share
`PepperX.Core.S3.S3Cors`), with one policy for every bucket rather than a per-bucket CORS configuration
([What is not implemented](#what-is-not-implemented)).

- **Preflight.** An `OPTIONS` request with `Origin` and `Access-Control-Request-Method` is answered by the controller before
  any authentication, so it needs no signature even with `S3.AllowAnonymous` false. When the origin is listed, the
  method is `GET`, `PUT`, `POST`, `DELETE`, or `HEAD`, and every header in `Access-Control-Request-Headers` is an S3
  request header (`Authorization`, `Range`, `Cache-Control`, `Expires`, `Accept`, `Accept-Language`,
  `X-Requested-With`, and any `Content-*`, `x-amz-*`, `If-*`, or `amz-sdk-*` header, which covers signing, checksums,
  user metadata, conditional requests, and the JavaScript SDK's own headers), the answer is `200` with
  `Access-Control-Allow-Origin` (the origin, or `*`), `Access-Control-Allow-Methods: GET, PUT, POST, DELETE, HEAD`,
  `Access-Control-Allow-Headers` (the requested headers, or the common S3 request headers when none are named),
  `Access-Control-Max-Age: 600`, `Access-Control-Expose-Headers`, and
  `Vary: Origin, Access-Control-Request-Headers, Access-Control-Request-Method`. Otherwise the answer is
  `403 AccessForbidden` with Amazon S3's message and no CORS headers:

  ```xml
  <Error><Code>AccessForbidden</Code><Message>CORSResponse: This CORS request is not allowed. This is usually because the evalution of Origin, request method / Access-Control-Request-Method or Access-Control-Request-Headers are not whitelisted by the resource's CORS spec.</Message><Method>PATCH</Method><RequestId>...</RequestId></Error>
  ```

  An `OPTIONS` without both headers is not a preflight and is handled like any other request (an `OPTIONS` matches no
  S3 operation, so `400 InvalidRequest`, or `403` first when the controller checks signatures).
- **Every other answer** to a listed origin, errors included (`403 AccessDenied` for an unsigned request, `404`,
  a POST policy refusal), carries `Access-Control-Allow-Origin`, `Vary: Origin` (not with `*`), and
  `Access-Control-Expose-Headers`: `ETag`, `x-amz-request-id`, `x-amz-id-2`, `x-amz-version-id`,
  `x-amz-delete-marker`, `Last-Modified`, `Content-Length`, `Content-Range`, `Accept-Ranges`, the content headers,
  the `x-amz-checksum-*` headers with `x-amz-checksum-type` and `x-amz-checksum-algorithm`, `x-amz-mp-parts-count`,
  `x-amz-expiration`, `x-amz-bucket-region`, `x-amz-server-side-encryption`, `Location`, and the object's own
  `x-amz-meta-*` names on `GetObject` and `HeadObject` (CORS has no wildcard for a prefix). A request from an
  unlisted origin is still served, without CORS headers, so the browser keeps the answer from the page: CORS is not
  authorization.
- **Credentials.** Requests are authenticated by signatures, not cookies, so `Access-Control-Allow-Credentials` is
  not sent.

---

## ACLs and Object Ownership

Some tools read a bucket's ACL or ownership settings before they do anything else, and stop when the answer is
`501`. For those probes a controller gives the answer that is true, in the form Amazon S3 already uses for it, rather than
refusing the operation.

A PepperX bucket presents itself as an Amazon S3 bucket with Object Ownership `BucketOwnerEnforced`, which is to say
with ACLs disabled. That is the true state of a PepperX bucket: whoever may use it (anyone with the controller's key, or
through Warden whoever the tenant's roles allow) may use all of it, and no ACL changes that. Amazon S3 has created new
buckets this way since 2023, so tools that probe ACLs before working (Terraform, s3cmd, Cyberduck, backup tools)
already know the answers:

- **Reads.** `GetBucketAcl` and `GetObjectAcl` return an `AccessControlPolicy` naming the owner, with one grant:
  `FULL_CONTROL` to the owner, a `CanonicalUser`. A controller's owner is `pepperx` (ID and display name), the same owner
  `ListObjects`, `ListObjectVersions`, and the multipart listings report. `GetBucketOwnershipControls` returns one rule,
  `BucketOwnerEnforced`.
- **Writes that change nothing succeed.** `PutBucketAcl` and `PutObjectAcl` accept the canned ACLs `private` and
  `bucket-owner-full-control` (`x-amz-acl`), or an `AccessControlPolicy` body whose grants are all `FULL_CONTROL` to
  the `CanonicalUser` its `Owner/ID` names (the policy a read returns, written back). `PutBucketOwnershipControls`
  accepts `BucketOwnerEnforced`. None of them changes anything.
- **Other writes are refused.** Any other canned ACL, any `x-amz-grant-*` header, or a policy that grants anything
  else (a group such as `AllUsers`, another account, an email address, a lesser permission, or nothing) is
  `400 AccessControlListNotSupported`, as Amazon S3 answers on a bucket with ACLs disabled. `ObjectWriter` and
  `BucketOwnerPreferred` ownership are `400 InvalidRequest`.
- **ACL headers on writes.** `PutObject`, `CopyObject`, `CreateMultipartUpload`, and `CreateBucket` take
  `x-amz-acl` and `x-amz-grant-*` under the same rule, and `CreateBucket` takes `x-amz-object-ownership` (only
  `BucketOwnerEnforced`). The check runs before the operation, so a refused write stores nothing, starts no upload,
  and creates no bucket. A canned ACL Amazon S3 does not define (`x-amz-acl: everyone`), or an ownership value it does
  not define, is `400 InvalidArgument`. `UploadPart` takes no ACL in Amazon S3, and a controller ignores one there as Amazon
  S3 does.
- **Malformed requests.** A policy body that does not parse, or has no `Owner/ID` or `AccessControlList`, is
  `400 MalformedACLError`; an ownership body that does not parse, has no single rule, or names an undefined value is
  `400 MalformedXML`. `PutBucketAcl` or `PutObjectAcl` with both an ACL header and a body is `400 UnexpectedContent`,
  with both a canned ACL and a grant header `400 InvalidRequest`, and with neither `400 MissingSecurityHeader` (naming
  `x-amz-acl`), as Amazon S3 answers. `Content-MD5` is not required; when sent, it is
  [checked](#content-md5).
- **Missing things.** A missing bucket is `404 NoSuchBucket` and a missing key `404 NoSuchKey`, for reads and writes
  alike. `GetObjectAcl` and `PutObjectAcl` take `versionId`: an unknown version is `404 NoSuchVersion`, a delete marker
  `405 MethodNotAllowed`.
- `DeleteBucketOwnershipControls` is not supported (`501 NotImplemented`): a PepperX bucket cannot be without it.

Where this differs from Amazon S3: the owner ID in a policy body is not compared with the controller's own, because through
Warden the owner is the tenant ([Through Warden](#through-warden)), which a controller does not know. The policy must still
grant `FULL_CONTROL` to the owner it names and to nobody else.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api get-bucket-acl --bucket docs
# { "Owner": { "DisplayName": "pepperx", "ID": "pepperx" },
#   "Grants": [ { "Grantee": { "DisplayName": "pepperx", "ID": "pepperx", "Type": "CanonicalUser" }, "Permission": "FULL_CONTROL" } ] }
aws --endpoint-url http://127.0.0.1:8001 s3api put-object --bucket docs --key a.txt --body a.txt --acl public-read
# An error occurred (AccessControlListNotSupported) when calling the PutObject operation: The bucket does not allow ACLs ...
```

---

## Headers PepperX refuses

A request header that asks for a guarantee PepperX does not give is refused, never ignored: a silent ignore of
SSE-C or object lock would tell the client its data is protected when it is not. The check runs before anything
else in the request (no body is read, nothing is stored, staged, or created) on every operation that takes the
header in Amazon S3. A controller and Warden decide from the same table (`PepperX.Core.S3.S3HeaderPolicy`).

| Header | Operations | Answer |
|---|---|---|
| `x-amz-server-side-encryption: aws:kms` or `aws:kms:dsse`; `x-amz-server-side-encryption-aws-kms-key-id`; `x-amz-server-side-encryption-context`; `x-amz-server-side-encryption-bucket-key-enabled: true` | `PutObject`, `CopyObject`, `CreateMultipartUpload` | `501 NotImplemented` |
| `x-amz-server-side-encryption: AES256` | The same | `501 NotImplemented`, unless `S3.AttestEncryptionAtRest` is `true` ([Listener settings](#listener-settings)): then accepted |
| `x-amz-server-side-encryption` with any other value | The same | `400 InvalidArgument` |
| `x-amz-server-side-encryption-customer-algorithm`, `-customer-key`, `-customer-key-MD5` (SSE-C) | `PutObject`, `CopyObject`, `CreateMultipartUpload`, `UploadPart`, `UploadPartCopy`, `CompleteMultipartUpload`, `GetObject`, `HeadObject` | `501 NotImplemented` |
| `x-amz-copy-source-server-side-encryption-customer-*` | `CopyObject`, `UploadPartCopy` | `501 NotImplemented` |
| `x-amz-storage-class` | `PutObject`, `CopyObject`, `CreateMultipartUpload` | `STANDARD` is accepted (and every object is listed and reported as `STANDARD`); any other value, in any case, is `400 InvalidStorageClass` |
| `x-amz-object-lock-mode`, `x-amz-object-lock-retain-until-date`, `x-amz-object-lock-legal-hold` | `PutObject`, `CopyObject`, `CreateMultipartUpload` | `501 NotImplemented` |
| `x-amz-website-redirect-location` | `PutObject`, `CopyObject`, `CreateMultipartUpload` | `501 NotImplemented` |
| `x-amz-bucket-object-lock-enabled: true` | `CreateBucket` | `501 NotImplemented` (`false` is accepted) |
| `x-amz-expected-bucket-owner` | Every bucket and object operation (not `ListBuckets` or `CreateBucket`) | Compared with the owner ID: `pepperx` on a controller, the tenant GUID through Warden. A different value is `403 AccessDenied` |
| `x-amz-source-expected-bucket-owner` | `CopyObject`, `UploadPartCopy` | The same, for the source bucket |
| `x-amz-acl`, `x-amz-grant-*` | | Not decided here: see [ACLs and Object Ownership](#acls-and-object-ownership) (anything other than the owner's full control is `400 AccessControlListNotSupported`) |
| `x-amz-request-payer`, `x-amz-sdk-*`, `x-amz-user-agent`, `x-amz-security-token` on a controller | Any | Ignored: they ask for nothing PepperX would have to honor |

A header on an operation that does not take it in Amazon S3 is ignored there, as Amazon S3 ignores it (a storage
class on `GetObject`, SSE-C on `DeleteObject`).

With `S3.AttestEncryptionAtRest` set, the responses to `PutObject`, `CopyObject`, `CreateMultipartUpload`,
`UploadPart`, `UploadPartCopy`, `CompleteMultipartUpload`, `GetObject`, and `HeadObject` carry
`x-amz-server-side-encryption: AES256`, whether or not the request asked for it, because every object on the controller
is on the encrypted volume. That is what Amazon S3 reports for its default encryption. The controller does not encrypt
anything itself: the setting is the operator's statement about the volume, so leave it `false` unless it is true.

The error body names the header, for example:

```xml
<?xml version="1.0" encoding="utf-8"?><Error><Code>NotImplemented</Code><Message>PepperX does not implement server-side encryption with AWS KMS keys. Header: x-amz-server-side-encryption.</Message><RequestId>req_...</RequestId><HostId>trace_...</HostId></Error>
```

Differences from Amazon S3: it answers SSE-C over plain HTTP with `400 InvalidRequest` and object lock headers on a
bucket without object lock with `400 InvalidRequest`; PepperX answers `501 NotImplemented`, the code for "a header
you provided implies functionality that is not implemented", because the feature does not exist at all. An
`x-amz-expected-bucket-owner` that is not a 12-digit account ID is compared like any other value.

Through Warden, the same table is applied before the request is forwarded, and each refusal is audited (an
`AuthorizationDenied` record naming the header). Warden leaves `AES256` to the controller, which knows whether its volume
is encrypted. Warden compares the expected bucket owner headers with the tenant GUID, the owner ID it reports, and
then does not forward them, so the controller's own owner ID (`pepperx`) never decides a request through Warden.

---

## Versioning

A bucket starts unversioned. `PutBucketVersioning` with `Enabled` makes every write a new version with its own
version ID and every delete without a version ID a delete marker; `Suspended` stops making new versions (a write
replaces the `null` version) and keeps the ones there are. As in Amazon S3, a bucket never returns to unversioned:
a configuration without a `Status` is `400 IllegalVersioningConfigurationException` ("The Versioning element must be
specified"), and any `Status` other than `Enabled` or `Suspended` (`Unversioned` included) is `400 MalformedXML`, as
Amazon S3 answers them.
`MfaDelete` is not implemented: `MfaDelete` `Enabled`, or an `x-amz-mfa` header, is `501 NotImplemented`
(`Disabled` is accepted, since it is already so), checked after the `Status` (a body without one is
`IllegalVersioningConfigurationException` either way). `GetBucketVersioning` returns an empty `VersioningConfiguration`
for a bucket that was never versioned. The same state is the container's `VersioningState` over REST.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-bucket-versioning --bucket docs \
  --versioning-configuration Status=Enabled
aws --endpoint-url http://127.0.0.1:8001 s3api put-object --bucket docs --key a.txt --body a.txt
# { "ETag": "\"...\"", "VersionId": "..." }
aws --endpoint-url http://127.0.0.1:8001 s3api list-object-versions --bucket docs
aws --endpoint-url http://127.0.0.1:8001 s3api get-object --bucket docs --key a.txt --version-id <VersionId> out.txt
```

Structured values keep every version in a versioned bucket, as strings do: each command that changes a hash, a
list, or another Redis type keeps a copy of the value as it was. `GetObject` and `HeadObject` with the `versionId`
of a structured version return its JSON envelope, content type, and ETag, exactly as a read of the current value
does ([how](VERSIONING.md#structured-values-keep-every-version)).

**Version IDs on object operations.** `GetObject`, `HeadObject`, `DeleteObject`, and the three object tagging
operations take `versionId`; `CopyObject` and `UploadPartCopy` take it in `x-amz-copy-source`. A read of a version ID
PepperX does not have is `404 NoSuchVersion` (a `DeleteObject` of one is `204`, see above); an empty one is
`400 InvalidArgument`, and so is a malformed one, anything other than `null` or a 32-character PepperX version ID
(lowercase letters and digits), with the message "Invalid version id specified" and `ArgumentName` `versionId`, as
Amazon S3 answers a malformed version ID. A version ID in `x-amz-copy-source` or in a
`DeleteObjects` entry is not checked for shape: an unknown one is `404 NoSuchVersion` or reported deleted. `versionId=null` names the `null` version:
the object written while the bucket was unversioned or suspended, which in a never-versioned bucket is simply the
current object. Other operations (`PutObject`, the multipart operations) take no `versionId` and refuse one with
`501 NotImplemented` ([how](#how-a-controller-answers-them)).

**`x-amz-version-id`.** `PutObject`, `CopyObject`, `CompleteMultipartUpload`, `GetObject`, `HeadObject`, and
`DeleteObject` reply with the version they wrote, read, or deleted. A version ID other than `null` is always sent.
The `null` version's ID is sent when the request named `versionId=null`, and when a delete created a `null` delete
marker; otherwise it is left out, so a never-versioned bucket's replies look exactly like Amazon S3's for an unversioned bucket. `CopyObject` and
`UploadPartCopy` also send `x-amz-copy-source-version-id` when the source is a named version.

**Delete markers.**

- `DeleteObject` without a version ID in a versioned bucket adds a delete marker and replies
  `x-amz-delete-marker: true` with the marker's version ID. The key then reads as missing: `GetObject` and
  `HeadObject` answer `404 NoSuchKey` with `x-amz-delete-marker: true` and the marker's `x-amz-version-id`, and
  `ListObjects` and `ListObjectsV2` leave the key out.
- `GetObject` or `HeadObject` with a marker's version ID answers `405 MethodNotAllowed` with
  `x-amz-delete-marker: true`, the marker's `x-amz-version-id`, and its `Last-Modified`. The tagging operations
  answer the same.
- `DeleteObject` with a version ID removes that version permanently; removing the latest one makes the next newest
  current. Removing a delete marker this way undeletes the key, and the reply carries `x-amz-delete-marker: true`.
- `DeleteObjects` takes a `VersionId` per entry with the same meaning. Each `Deleted` result names its `VersionId`,
  and `DeleteMarker` with `DeleteMarkerVersionId` when the entry created or removed a marker.

**Tagging.** `GetObjectTagging` reads any version's tags. `PutObjectTagging` and `DeleteObjectTagging` change the
current version's tags by key, or any version's tags by its version ID: a noncurrent version's tags change in place and
it keeps its version ID. Naming a delete marker is `405 MethodNotAllowed`.

Removing versions through Warden needs its own permission; see
[`WARDEN.md`](WARDEN.md#object-versions). How versioning works across every protocol, including what
RESP deletes and TTL expiry do in a versioned bucket, is in [`VERSIONING.md`](VERSIONING.md).

### Listing versions

`GET /{bucket}?versions` (`ListObjectVersions`) lists every version and delete marker: by key, and newest first within
a key, as `Version` and `DeleteMarker` elements with `Key`, `VersionId`, `IsLatest`, `LastModified`, and `Owner`
(versions add `ETag`, `Size`, and `StorageClass`). It takes `prefix`, `delimiter` (with `CommonPrefixes`),
`key-marker`, `version-id-marker` (which needs `key-marker`; `400 InvalidArgument` otherwise), `max-keys` (at most
1000), and `encoding-type=url`. A truncated page sets `NextKeyMarker` and `NextVersionIdMarker` for the next request.
An unversioned bucket lists its objects as version `null`. Keys S3 [cannot carry](#keys-s3-cannot-address) are left
out, as in `ListObjects`.

### Lifecycle configuration

PepperX accepts the part of S3 lifecycle configuration it can carry out: version retention and incomplete multipart
uploads, for the whole bucket. `PutBucketLifecycleConfiguration` maps its rules onto the container's settings, which
REST reports and changes too:

| Lifecycle element | Container setting |
|---|---|
| `NoncurrentVersionExpiration/NoncurrentDays` (1 to 36500) | `NoncurrentVersionExpirationDays` |
| `NoncurrentVersionExpiration/NewerNoncurrentVersions` (1 to 100) | `NewerNoncurrentVersions` |
| `Expiration/ExpiredObjectDeleteMarker` | `ExpiredObjectDeleteMarkerCleanup` |
| `AbortIncompleteMultipartUpload/DaysAfterInitiation` (1 to 365) | `MultipartUploadExpiryDays` |

- Every rule must apply to the whole bucket (an empty `Filter`, an empty `Filter/Prefix`, or the legacy empty
  `Prefix`) and have `Status` `Enabled`. Each action may appear in one rule only; a rule needs at least one.
- Anything else is `501 NotImplemented` naming the element: a prefix, tag, size, or `And` filter, `Status`
  `Disabled`, `Transition`, `NoncurrentVersionTransition`, `Expiration` by `Days` or `Date`, and so on. A value out of
  range is `400 InvalidArgument`; a body that does not parse is `400 MalformedXML`. A refused configuration changes
  nothing.
- Before those rules, a configuration gets Amazon S3's own checks: no body is `400 MissingRequestBodyError`; no rule,
  a rule with both or neither of `Filter` and `Prefix`, or more than one form of `Expiration` is `400 MalformedXML`;
  a rule `ID` over 255 characters or used twice is `400 InvalidArgument`. The `PUT` response carries
  `x-amz-transition-default-minimum-object-size` (`all_storage_classes_128K` unless the request names
  `varies_by_storage_class`), as Amazon S3's does.
- A configuration replaces the previous one: a setting it leaves out is cleared. `Content-MD5` is not required;
  when sent, it is [checked](#content-md5).
- `GetBucketLifecycleConfiguration` renders the settings as one rule with the ID `pepperx-lifecycle` (rule IDs are
  not kept), or answers `404 NoSuchLifecycleConfiguration` when none is set. `DeleteBucketLifecycle` clears them.

```bash
aws --endpoint-url http://127.0.0.1:8001 s3api put-bucket-lifecycle-configuration --bucket docs \
  --lifecycle-configuration '{"Rules":[{"ID":"retention","Filter":{},"Status":"Enabled",
    "NoncurrentVersionExpiration":{"NoncurrentDays":30,"NewerNoncurrentVersions":3},
    "Expiration":{"ExpiredObjectDeleteMarker":true}}]}'
```

---

## Snapshots

A bucket's [snapshots](SNAPSHOTS.md) can be read over S3. Name the snapshot
(its name or `snp_` identifier) in the `x-pepperx-snapshot` header, or in the `snapshot` query parameter for
clients that cannot add headers; the header wins when both are given.

```bash
curl 'http://127.0.0.1:8001/reports/2026/a.txt?snapshot=before-migration'
curl -H 'x-pepperx-snapshot: before-migration' 'http://127.0.0.1:8001/reports?list-type=2&prefix=2026/'
```

- `GetObject` and `HeadObject` return the object as the snapshot holds it, with the same headers, ranges,
  conditional reads, and structured-value envelopes as a live read. `versionId` reads a version the snapshot
  holds; a version that is a delete marker is `405 MethodNotAllowed` with `x-amz-delete-marker: true`.
- `ListObjects` and `ListObjectsV2` list the snapshot's current objects, with prefix, delimiter, and paging as in
  [Listing](#listing).
- Each of these responses carries `x-pepperx-snapshot` with the snapshot's identifier.
- Snapshot reads return the object's user metadata, content headers, and (when asked for, on a whole read) its
  stored checksum, as live reads do.
- `HeadBucket` that names a snapshot is `200` when the bucket has that snapshot ready, `403` when it is not ready, and `404` when
  there is none. Every
  other operation that names a snapshot is `405 MethodNotAllowed`: a snapshot is read-only. `partNumber` with a
  snapshot is `400 InvalidArgument`.
- An unknown snapshot is `404 NoSuchKey` and a snapshot that is not ready is `403 InvalidObjectState`, each with
  PepperX's message. A `versionId` the snapshot does not hold is `404 NoSuchVersion`.
- Memory mode has snapshots too; they live in process memory and are lost when the node restarts.

---

## What is not implemented

PepperX leaves out the parts of S3 that have no meaning on it, or that another part of PepperX already does better.
Each one is refused with `501 NotImplemented` (or, for the ACL and ownership probes, the
[compatibility answer](#acls-and-object-ownership)), never accepted and ignored, so a client
always learns that it did not get what it asked for.

| Feature | Why not |
|---|---|
| Lifecycle rules other than the [version retention and multipart subset](#lifecycle-configuration) | Per-object [expiry](#object-expiry) and a bucket's default TTL cover the common case, and a transition rule has no storage class to move to. |
| Bucket policies, real ACLs, Public Access Block | Authorization belongs to Warden's roles. A controller has no principals to grant anything to. |
| Encryption at rest (SSE-S3, SSE-KMS, SSE-C) | Encrypt the volume. The headers are [refused](#headers-pepperx-refuses), except `AES256` on a controller whose operator sets `S3.AttestEncryptionAtRest`. |
| Object lock, retention, legal hold, MFA delete | No compliance mode. The headers are refused, and so is `MfaDelete` `Enabled` on [versioning](#versioning). Backups are a REST feature ([`BACKUPS.md`](BACKUPS.md)). |
| Replication, inventory, analytics, metrics configurations, intelligent tiering | PepperX has its own [high availability](HIGH_AVAILABILITY.md) and [analytics](ANALYTICS.md); these configurations mean nothing on it. |
| Per-bucket CORS configuration (`?cors`) | One policy for every bucket: [`S3.CorsOrigins`](#browser-access-cors) on a controller, `management.corsOrigins` on Warden, with the same rules. |
| Website hosting, event notifications, request payment, logging, transfer acceleration | Not storage behavior. Keyspace notifications cover change events on the other protocols. |
| `GetObjectAttributes` | A candidate for later. Everything it returns is stored already (the checksum and its type, the part layout, each part's checksum), so it would be a read-only addition. |
| `SelectObjectContent`, `RestoreObject`, torrents | No consumer has needed them. |
| Signature Version 4A, STS session credentials | Multi-region signing does not apply. Warden credentials cover temporary access. |
| TLS on a controller's S3 listener | A decision for every HTTP listener of a controller, not an S3 one. Warden and load balancers terminate TLS. |
| Directory buckets, `RenameObject`, S3 Express One Zone | An Amazon-specific bucket class. |
| Changing one member of a structured value | S3 reads and writes whole values. Use RESP or the REST [command interface](REST_API.md#command-interface). |

When something here matters to you, the REST API is usually the better surface: it covers labels, the metadata
object, paging through large values, and the data-type commands, none of which S3 can express.

### How a controller answers them

A controller and Warden decide from the same allowlist of the subresources PepperX implements, per method and level
(`PepperX.Core.S3.S3Operations`). Any other subresource, that is any query parameter that selects an S3 operation
(`?cors`, `?policy`, `?website`, and the rest of the table below), gets `501 Not Implemented` with this
body, and nothing runs: the request never falls back to the plain operation for its method and path. The
`RequestId` and `HostId` vary:

```xml
<?xml version="1.0" encoding="utf-8"?><Error><Code>NotImplemented</Code><Message>PepperX does not implement the S3 operation selected by 'cors'.</Message><RequestId>req_...</RequestId><HostId>trace_...</HostId></Error>
```

The allowlist:

| Level | Method | Subresources that select an operation |
|---|---|---|
| Service (`/`) | `GET` | None (`ListBuckets`) |
| Bucket | `GET` | `?location`, `?tagging`, `?uploads`, `?versioning`, `?versions`, `?lifecycle`, `?acl`, `?ownershipControls`; none for `ListObjects`, and `list-type=2` for `ListObjectsV2` |
| Bucket | `PUT` | `?tagging`, `?versioning`, `?lifecycle`, `?acl`, `?ownershipControls`; none for `CreateBucket` |
| Bucket | `DELETE` | `?tagging`, `?lifecycle`; none for `DeleteBucket` |
| Bucket | `POST` | `?delete` (`DeleteObjects`) |
| Bucket | `HEAD` | None (`HeadBucket`) |
| Object | `GET` | `?tagging`, `?uploadId` (`ListParts`), `?acl`; none for `GetObject` |
| Object | `PUT` | `?tagging`, `?uploadId` with `partNumber` (`UploadPart`, `UploadPartCopy`), `?acl`; none for `PutObject` and `CopyObject` |
| Object | `POST` | `?uploads` (`CreateMultipartUpload`), `?uploadId` (`CompleteMultipartUpload`) |
| Object | `DELETE` | `?tagging`, `?uploadId` (`AbortMultipartUpload`); none for `DeleteObject` |
| Object | `HEAD` | None (`HeadObject`) |

Everything else is refused, for example:

| Subresource | Requests |
|---|---|
| `?acl` on `DELETE` or `HEAD` | No ACL operation uses them |
| `?cors`, `?policy`, `?encryption`, `?replication`, `?object-lock` | Their `Get`, `Put`, and `Delete` operations: `DELETE /{bucket}?cors` does not delete an empty bucket, and `PUT /{bucket}?cors` does not create one |
| `?website`, `?logging`, `?notification`, `?requestPayment`, `?publicAccessBlock`, `?accelerate`, `?analytics`, `?inventory`, `?metrics`, `?intelligent-tiering` | The bucket configuration operations |
| `DELETE ?ownershipControls` | `DeleteBucketOwnershipControls` |
| `?retention`, `?legal-hold` | `GetObjectRetention`, `PutObjectRetention`, `GetObjectLegalHold`, `PutObjectLegalHold` |
| `?select`, `?restore`, `?torrent`, `?attributes` | `SelectObjectContent`, `RestoreObject`, `GetObjectTorrent`, `GetObjectAttributes` |

Two subresources together are refused, and so is a subresource the method does not use (`GET /{bucket}?delete`,
`PUT /{bucket}/{key}?uploadId` without `partNumber`). Subresource names are matched without regard to case for
refusal (`?CORS` is refused), while only the exact spelling selects a supported one. Query parameters that select
no operation (`prefix`, `max-keys`, `x-id`, `response-content-type`, the presigned `X-Amz-*` parameters) are not
affected.

A bucket subresource named on an object URL is the bucket request, as on Amazon S3: `GET /{bucket}/{key}?versioning`
is `GetBucketVersioning`, `DELETE /{bucket}/{key}?lifecycle` is `DeleteBucketLifecycle`, and the key is ignored (an
unsupported one, such as `DELETE /{bucket}/{key}?cors`, is still `501` and changes nothing). The object subresources
(`acl`, `attributes`, `legal-hold`, `renameObject`, `restore`, `retention`, `select`, `tagging`, `torrent`,
`uploads`, and `uploadId`) stay object requests. A `POST /{bucket}` without a subresource is a browser form upload
([Browser-based POST uploads](#browser-based-post-uploads)); a body that is not `multipart/form-data` gets Amazon
S3's `412 PreconditionFailed`.

**`versionId`.** `GetObject`, `HeadObject`, `DeleteObject`, the object tagging operations, `GetObjectAcl`, and
`PutObjectAcl` take `versionId`, and
`CopyObject` and `UploadPartCopy` take it in `x-amz-copy-source` ([Versioning](#versioning)). On any other object
request (`PutObject`, the multipart operations) a `versionId` is refused with `501 NotImplemented`, so it is never
ignored.

The multipart operations also answer `501` when `S3.MultipartEnabled` is `false`. Through Warden the same requests
get the same `501`, after authentication, and are never forwarded ([Through Warden](#through-warden)).

A request whose method and path match no S3 operation at all (`PUT /`, `POST /{bucket}/{key}`
without `?uploads` or `?uploadId`, `PATCH`) gets `400 InvalidRequest`.

---

## Errors

Errors are S3 XML with Amazon S3's codes, so S3 clients handle them as they would from Amazon S3: the SDKs map them to
their exception types and retry the retryable ones. The table lists every code a controller answers with and when. A `HEAD`
gets the status without a body, as every `HEAD` error does. Warden adds a few of its own
([Through Warden](#through-warden)).

| PepperX condition | S3 code | HTTP |
|---|---|---|
| `S3.AllowAnonymous` false: an unsigned request, or one signed with an access key other than `S3.StaticAccessKey` | `AccessDenied` | 403 |
| `S3.AllowAnonymous` false: a request signed with another secret, or changed after signing | `SignatureDoesNotMatch` | 403 |
| A presigned URL that has expired or is not valid yet | `AccessDenied` | 403 |
| A presigned URL with missing or malformed parameters ([Presigned URLs](#presigned-urls)) | `AuthorizationQueryParametersError` | 400 |
| A presigned URL that also carries an `Authorization` header | `InvalidArgument` | 400 |
| `ListBuckets` with a bad `max-buckets`, a `continuation-token` the controller did not issue, or a `bucket-region` other than `S3.Region` | `InvalidArgument` | 400 |
| Container not found | `NoSuchBucket` | 404 |
| Object not found or expired (except `DeleteObject`, which answers `204` for a missing key) | `NoSuchKey` | 404 |
| A [snapshot](#snapshots) that does not exist | `NoSuchKey` | 404 |
| A [snapshot](#snapshots) that is not ready | `InvalidObjectState` | 403 |
| A write or any operation other than `GetObject`, `HeadObject`, `ListObjects`, `ListObjectsV2`, or `HeadBucket` that names a [snapshot](#snapshots) | `MethodNotAllowed` | 405 |
| Bucket already exists | `BucketAlreadyExists` | 409 |
| Bucket not empty | `BucketNotEmpty` | 409 |
| Payload over `Storage.MaxObjectBytes`, or envelope over `Storage.MaxStructuredWriteBytes` ([Limits](#limits)) | `EntityTooLarge` | 400 |
| A key over `Storage.MaxKeyBytes` ([Limits](#limits)) | `KeyTooLongError` | 400 |
| More tags than `Storage.MaxTags` ([Limits](#limits)) | `InvalidTag` | 400 |
| `S3.AllowAnonymous` false: a header-signed body over 2,147,483,591 bytes without `x-amz-content-sha256` | `EntityTooLarge` | 400 |
| `S3.AllowAnonymous` false: a body that does not match its `x-amz-content-sha256` hex digest (nothing stored) | `XAmzContentSHA256Mismatch` | 400 |
| A key containing NUL on `PutObject`, `CopyObject`, or `CreateMultipartUpload` | `InvalidArgument` | 400 |
| A key that cannot be a file path (PepperX `InvalidKey`): an empty part between two slashes, a leading `/`, a `.` or `..` part, a part over 255 bytes, a folder that is a file or the reverse, or content under a key ending in `/`. Refused before the body is read; the message is PepperX's (`Key 'a//b' cannot be a file path: ...`), see [File-path errors](REST_API.md#file-path-errors) | `InvalidObjectName` | 400 |
| A key that differs only in case from a name in the same folder of a case-insensitive container (PepperX `NameCaseConflict`), with PepperX's message. S3 has no closer code | `OperationAborted` | 409 |
| `GetObject`, `PutObject`, `CopyObject`, `CompleteMultipartUpload`, or a delete of an object that an NFS or SMB client has open without sharing the access (PepperX `ShareModeConflict`); retry after it is closed | `OperationAborted` | 409 |
| Malformed request (a bad expiry or directive value, a malformed `x-amz-copy-source`, a bad `max-keys`), malformed envelope (`InvalidValueEnvelope`), or invalid expiry metadata | `InvalidArgument` | 400 |
| User metadata over `Storage.MaxUserMetadataBytes` (2 KB by default) on `PutObject`, `CopyObject` `REPLACE`, or `CreateMultipartUpload` | `MetadataTooLarge` | 400 |
| A malformed or reserved (`pepperx-`) user metadata name, a control character in a value, user metadata or a content header on a structured write (the message names the header), or a control character in a `response-*` parameter | `InvalidArgument` | 400 |
| An `aws-chunked` body that ends before its terminal zero-length chunk (nothing is stored) | `IncompleteBody` | 400 |
| With `S3.AllowAnonymous` false, a chunk or trailer changed after signing, or a missing chunk or trailer signature, in a signed streaming upload ([Chunk and trailer signatures](#chunk-and-trailer-signatures); nothing is stored) | `SignatureDoesNotMatch` | 403 |
| An `aws-chunked` body with broken framing: a chunk size that is not hexadecimal, or a chunk not followed by CRLF (nothing is stored) | `InvalidArgument` | 400 |
| A `Content-MD5` that is not the base64 encoding of 16 bytes (nothing is read or changed) | `InvalidDigest` | 400 |
| A `Content-MD5` that does not match the body (nothing is stored or changed; see [Content-MD5](#content-md5)) | `BadDigest` | 400 |
| An `x-amz-checksum-*` header or trailer that does not match the body (nothing is stored; see [Flexible checksums](#flexible-checksums)) | `BadDigest` | 400 |
| A malformed checksum value, more than one checksum, an `x-amz-sdk-checksum-algorithm` that does not match, or a `CopyObject` `x-amz-checksum-algorithm` that names no algorithm | `InvalidRequest` | 400 |
| An `aws-chunked` body without the checksum trailer `x-amz-trailer` names (`PutObject`, `UploadPart`) | `MalformedTrailerError` | 400 |
| An `aws-chunked` body that decodes to a length other than `x-amz-decoded-content-length` (nothing is stored) | `IncompleteBody` | 400 |
| A body sent with `Transfer-Encoding: chunked` that ends before its zero-length chunk (nothing is stored) | `IncompleteBody` | 400 |
| `x-amz-decoded-content-length` that is not a non-negative integer, a trailer line that is not a `name:value` field, a repeated trailer field, or more than 16 trailer fields | `InvalidArgument` | 400 |
| `x-amz-content-sha256` names a `STREAMING-` mode Amazon S3 does not define | `InvalidArgument` | 400 |
| Signature Version 4A streaming (`STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD`, `-TRAILER`) | `NotImplemented` | 501 |
| Memory mode: the write needs more memory than `Storage.Memory.MaxMemoryBytes` allows and nothing can be evicted | `SlowDown` | 503 |
| The controller's write-back buffer is full and cannot be flushed (`Files.WriteBackMaxBytes`) | `SlowDown` | 503 |
| Range outside the object or envelope | `InvalidRange` | 416 |
| `GetObject` or `HeadObject` with a `partNumber` past the object's last part ([reading by part](#reading-by-part)) | `InvalidPartNumber` | 416 |
| `GetObject` or `HeadObject` with both `partNumber` and a `Range` header | `InvalidRequest` | 400 |
| A `partNumber` that is not a whole number from 1 to 10,000 | `InvalidArgument` | 400 |
| Unknown/expired multipart upload | `NoSuchUpload` | 404 |
| Part missing, ETag mismatch, a listed part checksum that is not the stored one, or any part checksum listed for an upload created without an algorithm, on complete ([multipart checksums](#multipart-checksums)) | `InvalidPart` | 400 |
| `CreateMultipartUpload` with a checksum type the algorithm does not allow, a type without an algorithm, or a malformed value; `UploadPart` with a checksum of another algorithm than the upload's; `CompleteMultipartUpload` missing a `COMPOSITE` part checksum or naming another type or algorithm | `InvalidRequest` | 400 |
| `CompleteMultipartUpload` with an `x-amz-checksum-<algorithm>` header that is not the object's checksum | `BadDigest` | 400 |
| Parts not in ascending order | `InvalidPartOrder` | 400 |
| Non-final part below the minimum size | `EntityTooSmall` | 400 |
| `UploadPartCopy` source missing | `NoSuchKey` | 404 |
| `UploadPartCopy` range outside the source object | `InvalidRange` | 416 |
| `GetObject` or `HeadObject`: `If-Match` or `If-Unmodified-Since` failed (see [Conditional reads](#conditional-reads)) | `PreconditionFailed` | 412 |
| `GetObject` or `HeadObject`: `If-None-Match` or `If-Modified-Since` failed (no body; not an error to clients) | `NotModified` | 304 |
| `UploadPartCopy` copy-source condition failed | `PreconditionFailed` | 412 |
| `UploadPartCopy` from a structured-value source | `InvalidArgument` | 400 |
| `CopyObject` source missing | `NoSuchKey` | 404 |
| `CopyObject` copy-source condition failed | `PreconditionFailed` | 412 |
| `PutObject`, `CompleteMultipartUpload`, `CopyObject`, or `DeleteObject`: `If-None-Match: *` or `If-Match` failed (see [Conditional writes](#conditional-writes)) | `PreconditionFailed` | 412 |
| The same with `If-Match` on a key with no current object | `NoSuchKey` | 404 |
| A conditional write or delete whose key changed between the check and the commit; retry it | `ConditionalRequestConflict` | 409 |
| `If-None-Match` with an ETag on a write, `If-None-Match` on `DeleteObject`, `If-Match` with a `versionId` on `DeleteObject`, or a destination condition on `CopyObject` of a structured value | `NotImplemented` | 501 |
| `CopyObject` onto itself without `x-amz-metadata-directive: REPLACE` | `InvalidRequest` | 400 |
| `GetBucketTagging` on a bucket without tags | `NoSuchTagSet` | 404 |
| `ListObjectsV2` with a malformed `continuation-token` | `InvalidArgument` | 400 |
| A `versionId` (on an object read or in a copy source) that names no version; `DeleteObject` answers `204` instead | `NoSuchVersion` | 404 |
| An empty `versionId`, or one that is neither `null` nor a PepperX version ID ("Invalid version id specified") | `InvalidArgument` | 400 |
| `GetObject`, `HeadObject`, object tagging, or an object ACL with a delete marker's version ID | `MethodNotAllowed` | 405 |
| `CopyObject` or `UploadPartCopy` from a delete marker's version ID | `InvalidRequest` | 400 |
| `PutBucketVersioning` without a `Status` | `IllegalVersioningConfigurationException` | 400 |
| `PutBucketVersioning` with a `Status` other than `Enabled` or `Suspended` (`Unversioned` included) | `MalformedXML` | 400 |
| `PutBucketVersioning` with `MfaDelete` `Enabled` or `x-amz-mfa` | `NotImplemented` | 501 |
| `ListObjectVersions` with `version-id-marker` but no `key-marker` | `InvalidArgument` | 400 |
| `GetBucketLifecycleConfiguration` with none set | `NoSuchLifecycleConfiguration` | 404 |
| A lifecycle rule outside the [subset](#lifecycle-configuration) (filter, transition, `Expiration` by days or date, `Disabled`) | `NotImplemented` | 501 |
| A request XML document that does not parse (tagging, `DeleteObjects`, `CompleteMultipartUpload`, versioning, lifecycle) | `MalformedXML` | 400 |
| A lifecycle configuration with no rule, a rule with both or neither of `Filter` and `Prefix`, or more than one form of `Expiration` | `MalformedXML` | 400 |
| A lifecycle value out of range, or a rule `ID` over 255 characters or used twice | `InvalidArgument` | 400 |
| `CopyObject` of a type RESP `COPY` refuses, or new tags for a structured copy | `NotImplemented` | 501 |
| An ACL other than the owner's full control: a canned ACL other than `private` or `bucket-owner-full-control`, any `x-amz-grant-*`, or a policy granting anything else ([ACLs and Object Ownership](#acls-and-object-ownership)) | `AccessControlListNotSupported` | 400 |
| A canned ACL, or an `x-amz-object-ownership`, that Amazon S3 does not define | `InvalidArgument` | 400 |
| Object Ownership other than `BucketOwnerEnforced` (`PutBucketOwnershipControls`, `x-amz-object-ownership` on `CreateBucket`) | `InvalidRequest` | 400 |
| An ACL policy body that does not parse, or lacks `Owner/ID` or `AccessControlList` | `MalformedACLError` | 400 |
| An ownership controls body that does not parse, has no single rule, or names an undefined value | `MalformedXML` | 400 |
| `PutBucketAcl` or `PutObjectAcl` with both an ACL header and a body | `UnexpectedContent` | 400 |
| `PutBucketAcl` or `PutObjectAcl` with neither an ACL header nor a body | `MissingSecurityHeader` | 400 |
| `PutBucketAcl` or `PutObjectAcl` with both `x-amz-acl` and an `x-amz-grant-*` header | `InvalidRequest` | 400 |
| `PutBucketOwnershipControls` or `PutBucketLifecycleConfiguration` without a body | `MissingRequestBodyError` | 400 |
| A subresource PepperX does not implement, or a `versionId` on an operation that takes none ([list](#how-a-controller-answers-them)) | `NotImplemented` | 501 |
| A header asking for encryption (KMS, SSE-C, or `AES256` without `S3.AttestEncryptionAtRest`), object lock, or a website redirect ([list](#headers-pepperx-refuses)) | `NotImplemented` | 501 |
| `x-amz-server-side-encryption` with a value that is not an encryption method | `InvalidArgument` | 400 |
| `x-amz-storage-class` other than `STANDARD` | `InvalidStorageClass` | 400 |
| `x-amz-expected-bucket-owner` or `x-amz-source-expected-bucket-owner` that is not the owner ID | `AccessDenied` | 403 |
| A method and path that match no S3 operation | `InvalidRequest` | 400 |
| A CORS preflight from an unlisted origin, or for a method or header the policy does not allow ([CORS](#browser-access-cors)) | `AccessForbidden` | 403 |
| POST upload: a policy condition that fails, an expired policy, a form field no condition covers, or (with `S3.AllowAnonymous` false) an unsigned form ([POST uploads](#browser-based-post-uploads)) | `AccessDenied` | 403 |
| POST upload: a policy that does not decode, or a condition PepperX cannot evaluate | `InvalidPolicyDocument` | 400 |
| POST upload: a file outside `content-length-range` | `EntityTooLarge`, `EntityTooSmall` | 400 |
| POST upload: fields before the file over 20 KB | `MaxPostPreDataLengthExceeded` | 400 |
| POST upload: a body that is not a well-formed form | `MalformedPOSTRequest` | 400 |
| POST upload: no file, no `key`, a malformed `x-amz-credential`, or the envelope `Content-Type` | `InvalidArgument` | 400 |
| `POST /{bucket}` whose body is not `multipart/form-data` | `PreconditionFailed` | 412 |
| An unexpected failure inside the controller (logged) | `InternalError` | 500 |

`SlowDown` is what S3 clients already treat as retryable back-pressure: the AWS SDKs retry it with
backoff, which gives eviction or expiry time to free memory. Under the `noeviction` policy memory is
only freed by deletes and expiry, so retries succeed only once something else removes data.

---

## Monitoring

Every S3 request is recorded in analytics under its operation name (see [`ANALYTICS.md`](ANALYTICS.md)) and in the
`pepperx_s3_*` telemetry. Beyond operation rates, errors, and latency, the telemetry counts what clients run into:
conditional outcomes (`304`, `412`, `409`), checksum and `Content-MD5` verdicts by algorithm (including the default
CRC64NVME the controller computes), chunk signature failures, headers refused by family, `304` as its own status class, how
each request authenticated (header, presigned URL, POST upload, anonymous), and the bytes `GetObject` streamed. The
`PepperX - S3` Grafana dashboard shows them in its "Integrity and Conditional Requests" row, and Warden counts the
same as `warden_s3_*` (chunk signatures as `warden_s3_chunk_signatures_total`, the ones Warden itself verified). See S3 outcomes in [`TELEMETRY.md`](TELEMETRY.md).

A `GetObject` or `HeadObject` with `partNumber` is the operation `ObjectReadPart` or `ObjectExistsPart`.

---

## Through Warden

PepperX.Warden ([`WARDEN.md`](WARDEN.md)) puts authentication and tenants in front of the S3 surface. Through
Warden's S3 port (8001 by default), the static credentials and anonymous access above no longer apply. Warden's
listeners can also terminate TLS ([`WARDEN.md`](WARDEN.md#listener-tls)), which a controller's S3 listener cannot.

- **Every request is signed** with AWS Signature Version 4 (`AWS4-HMAC-SHA256`), either in the
  `Authorization` header or as a presigned URL, using a Warden credential's access key and secret key. The
  credential's mode must be `SignedRequest` or `Hybrid`. Anonymous requests get `403 AccessDenied`, and
  Signature Version 2 gets `400 InvalidRequest`.
- **The tenant comes from the credential.** Access keys are unique across tenants, so a client names no
  tenant. A `x-tenant-guid` header, if sent, must name the credential's own tenant (`400 InvalidRequest`
  otherwise).
- **Region and service.** The credential scope must name an accepted region (`DataPlane.S3Protocol.Regions`,
  `us-west-1` by default) and the service `s3`. Any other region gets `400 AuthorizationHeaderMalformed`
  with the expected region in the message.
- **Clock skew** is 15 minutes, as in Amazon S3: a request signed further from Warden's clock gets
  `403 RequestTimeTooSkewed`. Presigned URLs are valid from their `X-Amz-Date` (less the same skew) until
  `X-Amz-Expires` seconds later, at most 7 days; after that they get `403 AccessDenied` ("Request has
  expired").
- **Streaming uploads** (the three `STREAMING-` [upload modes](#upload-modes), what the SDKs send by default)
  are checked by their seed signature and forwarded byte for byte; the controller decodes them. In the two signed modes
  (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD` and `-TRAILER`) Warden also verifies every chunk signature and the trailer
  signature while it forwards the body, with the credential's signing key and the decoder a controller uses
  ([Chunk and trailer signatures](#chunk-and-trailer-signatures)); the controller behind Warden cannot, since it holds no
  tenant secrets. Each chunk (its header, data, and CRLF) is held at Warden until its signature verifies and only then
  passed on, the terminal chunk and the trailer until theirs do, so the controller never receives a byte of a chunk that
  fails. A failure is `403 SignatureDoesNotMatch` naming the chunk, audited: Warden aborts the upstream request, so the
  controller sees a body cut short and stores nothing (an existing object or a recorded part is left as it was). A body that
  ends before its terminal chunk is `400 IncompleteBody`. A signed streaming mode on a presigned request has no chain
  to verify and is refused with `403 SignatureDoesNotMatch`. The held bytes count against
  `DataPlane.HookBufferBudgetBytes`; when it is spent the upload is `503 SlowDown` with `Retry-After`, and a single
  chunk over 64 MiB is `400 InvalidArgument` (the AWS SDKs send 64 KiB to 1 MiB). Over HTTP/1.1 Warden reads and
  discards up to 64 MiB or 5 seconds of the rest of a refused body before answering, so a client still sending reads
  the `403`. `STREAMING-UNSIGNED-PAYLOAD-TRAILER` has no chunk signatures and is forwarded unchanged; the controller checks
  its trailing checksum. `dataPlane.s3Protocol.verifyChunkSignatures` (default `true`,
  `PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES`) set to `false` checks only the seed signature. Warden refuses a Signature Version 4A payload hash
  (`STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD`) or any other unknown value at authentication with
  `400 InvalidArgument`, where a controller without Warden answers `501 NotImplemented`. Every `x-amz-*` header must be
  signed (`403 AccessDenied` otherwise), and `x-amz-content-sha256` is required on a header-signed request
  (`400 InvalidRequest` when missing, `400 XAmzContentSHA256Mismatch` when it does not match the body). A body up to
  1 MiB is hashed before the decision; a larger one is hashed as Warden forwards it, holding back the last 64 KiB it
  read until the hash is known, so a mismatch is refused (`400 XAmzContentSHA256Mismatch`) before the controller has the
  whole body, and nothing is stored. That buffer counts against `DataPlane.HookBufferBudgetBytes` (`503 SlowDown` when
  it is full).
- **A `Content-Type` a proxy dropped.** Switchboard before 7.2.2 forwards a request without a body without the
  client's content headers. The Docker stack's edge runs 7.6.1, which keeps them; its request header rule in
  `docker/warden/edge/sb.json` also copies the client's `Content-Type` into `X-Forwarded-Content-Type`, for a proxy
  that drops it. Warden checks the signature of a body-less request that arrived without `Content-Type` against
  that value, only when the request comes from an address in the S3 listener's `trustedProxies`. A load balancer of
  your own that drops content headers can do the same, but the controller still receives no `Content-Type` on such a
  request, so `CreateMultipartUpload`, an empty `PutObject`, and a `CopyObject` with
  `x-amz-metadata-directive: REPLACE` through it store `application/octet-stream` instead of the type the client sent.
- **A `Content-Length: 0` a proxy dropped.** The AWS Common Runtime (the transfer client `aws s3 cp` uses) signs
  `Content-Length: 0` on a ranged `GetObject`. Switchboard does not forward a `Content-Length` for a request without
  a body, so Warden checks the signature of a body-less request that arrived with neither `Content-Length` nor
  `Transfer-Encoding` as if it carried `Content-Length: 0`. The value is what the request carries, so no trusted
  proxy is needed.
- **Browser-based POST uploads** ([Browser-based POST uploads](#browser-based-post-uploads)) are signed in the
  form, not in a header: Warden reads the form (up to `DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes`, 4 MiB by
  default and at most 64 MiB; a larger form gets `400 EntityTooLarge`), verifies the policy's Signature Version 4
  with the secret of the credential `x-amz-credential` names (its scope's region and service `s3`; a malformed
  credential or another service is `400 InvalidArgument` with Amazon S3's message; an `x-amz-date` on another day than
  the scope is accepted, as on Amazon S3), resolves the bucket in that credential's tenant, authorizes
  `Object:Update` on it, and evaluates the policy against the bucket name the page used. An unsigned form, a wrong
  signature, or a form without a policy gets `403 AccessDenied`, a Signature Version 2 form `400 InvalidRequest`.
  Warden then forwards the form with `x-pepperx-post-policy-verified: true`, which tells the controller not to evaluate
  the policy again (it would compare `$bucket` with the backend name). The controller honors that header only from an
  address in its `S3.TrustedProxies` and only with `S3.BehindWarden` true, so **the controller needs both settings** for POST
  uploads through Warden; Warden removes the header from a client's request. Answers carry the frontend bucket name
  (`PostResponse`, `Location`, and a `success_action_redirect` URL's `bucket`) and Warden's origin. The audit
  operation is `PostObject`.
- **`x-amz-*` headers in a presigned URL's query** are applied by Warden after it verifies the signature: it authorizes
  the operation they ask for, forwards them as headers, and removes them from the query, so a copy source there is
  resolved in the caller's tenant like any other. **Set `S3.BehindWarden` on every controller behind Warden, and upgrade
  Warden no later than its controllers**: a Warden from before this change forwards the query as it came, and a controller without
  the setting would act on it.
- **Failures do not say why.** A wrong secret, an unknown access key, and a disabled credential, owner, or
  tenant all get `403 AccessDenied` with the message "Authentication failed." Repeated failures from one
  address or access key get `503 SlowDown` with `Retry-After`.

Buckets are per tenant. Tenants A and B can each own a bucket named `images`; Warden stores each under its
own backend container and rewrites the name in the path, in `x-amz-copy-source`, and in responses
(`ListObjects`, multipart results, error bodies, and `Location`), so a client never sees the backend name.
`ListBuckets` is answered by Warden and lists only the tenant's buckets that the caller may read. It takes the same
`max-buckets`, `continuation-token`, `prefix`, and `bucket-region` arguments as a controller; a page holds buckets the caller
may read, `BucketRegion` (only on a request with one of those arguments) is the first `DataPlane.S3Protocol.Regions`
entry, a `bucket-region` that is not one of the `DataPlane.S3Protocol.Regions` entries is `400 InvalidArgument` with
the same two messages (an entry other than the first lists nothing, since every bucket reports the first), and a
continuation token is bound to the tenant that received it (another tenant's token is `400 InvalidArgument`).

The owner is the tenant. Every response that carries an owner (`ListBuckets`, the ACLs, `ListObjects`,
`ListObjectVersions`, `ListParts`, and `ListMultipartUploads`, in `Owner`, `Initiator`, and `Grantee`) names the
tenant GUID as the `ID` and the tenant name as the `DisplayName`, never the controller's `pepperx`. A policy read through
Warden can therefore be written back with `PutBucketAcl` or `PutObjectAcl`; the controller accepts it because it grants
`FULL_CONTROL` to the owner it names and nobody else ([ACLs and Object Ownership](#acls-and-object-ownership)).
`CreateBucket` and `DeleteBucket` also update Warden's record of the tenant's buckets.

Each operation is authorized against the caller's roles: object reads (`GetObject`, `HeadObject`,
`ListObjects`, `ListObjectsV2`, `GetObjectTagging`, `ListParts`, `ListMultipartUploads`) need `Object:Read` on
the bucket; object writes (`PutObject`, `PostObject`, `CopyObject`, `PutObjectTagging`, `DeleteObjectTagging`, and the
multipart writes) need `Object:Update`; `DeleteObject` and `DeleteObjects` need `Object:Delete`; `HeadBucket`,
`GetBucketLocation`, `GetBucketTagging`, `GetBucketAcl`, and `GetBucketOwnershipControls` need `Container:Read`;
`PutBucketTagging`, `DeleteBucketTagging`, `PutBucketAcl`, and `PutBucketOwnershipControls` need
`Container:Update`; `GetObjectAcl` needs `Object:Read` and `PutObjectAcl` `Object:Update`; and `CreateBucket` and
`DeleteBucket` need `Container:Create` and `Container:Delete`. `CopyObject` and `UploadPartCopy` also need `Object:Read` on the source bucket. A
denied request gets `403 AccessDenied` and an audit record. A bucket the tenant does not have gets
`404 NoSuchBucket`, whether or not another tenant uses the name (a caller whose roles do not allow the
operation at all gets `403 AccessDenied` first).

CORS follows Warden's management port policy (`management.corsOrigins`, read live), not per-bucket CORS
configuration, with the origin rules and S3 header lists a controller uses for [`S3.CorsOrigins`](#browser-access-cors): Warden answers a preflight (`OPTIONS` with `Origin` and `Access-Control-Request-Method`) itself,
applies the policy to every answer it builds, and replaces the controller's own CORS headers on forwarded responses, so
a browser sees one set. Warden decides a preflight by the same rules as a controller: `200` when the origin is listed, the
method is `GET`, `PUT`, `POST`, `DELETE`, or `HEAD`, and every header in `Access-Control-Request-Headers` is an S3
request header (`Authorization`, `Range`, `Cache-Control`, `Expires`, `Accept`, `Accept-Language`,
`X-Requested-With`, and any `Content-*`, `x-amz-*`, `If-*`, or `amz-sdk-*` name), with the requested headers echoed;
otherwise `403 AccessForbidden` with Amazon S3's message and no CORS headers (see [Browser access (CORS)](#browser-access-cors)).
`Retry-After` is exposed as well. `ETag`, `x-amz-request-id`, `x-amz-version-id`, `x-amz-delete-marker`, `Cache-Control`,
`Content-Disposition`, `Content-Encoding`, `Content-Language`, `Expires`, the `x-amz-checksum-*` headers,
`x-amz-checksum-type`, and the [part read](#reading-by-part) headers `Content-Range` and `x-amz-mp-parts-count` are
exposed to scripts, and so is every
`x-amz-meta-*` header a response carries (CORS has no wildcard for a prefix, so Warden names each one). A preflight
that names no headers allows the content headers along with the signing headers. The preflight allows `Content-MD5`,
and Warden forwards it unchanged, so the controller [checks it](#content-md5) through Warden as it does directly. It also
allows `If-Match`, `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since`, which Warden forwards unchanged
(they are not `x-amz-*` headers, so they need not be signed), so [conditional reads](#conditional-reads) answer `304`
and `412`, and [conditional writes](#conditional-writes) `412`, `404`, and `409`, through Warden as they do on a controller; `Last-Modified` is readable by scripts as a CORS-safelisted header. The
same holds for the [flexible checksums](#flexible-checksums): a preflight that names no headers also allows the
`x-amz-checksum-*` headers, `x-amz-sdk-checksum-algorithm`, `x-amz-checksum-algorithm`, `x-amz-checksum-type`,
`x-amz-checksum-mode`, `x-amz-trailer`, and `x-amz-decoded-content-length`, and `x-amz-checksum-algorithm` is exposed
with `x-amz-checksum-type`, so a page can run a [multipart upload with checksums](#multipart-checksums). Those headers, like every `x-amz-*` header, must be signed
(`403 AccessDenied` otherwise), so `x-amz-trailer` is covered by the seed signature, and the trailer's own value by
the trailer signature, which Warden verifies in `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` as a controller with
`S3.AllowAnonymous` false does.

User metadata and content headers pass through Warden unchanged. `x-amz-meta-*` headers must be signed like every
`x-amz-*` header (`403 AccessDenied` otherwise), which the SDKs do. The `response-*` overrides on a presigned URL are
part of what is signed.

What Warden refuses on top of the [unsupported list](#what-is-not-implemented). Warden refuses every S3
subresource PepperX does not implement from the [allowlist a controller uses](#how-a-controller-answers-them), so the two
answer the same requests with `501 NotImplemented`:

| Request | Code | HTTP |
|---|---|---|
| Unsigned request | `AccessDenied` | 403 |
| Signature Version 2, or a header and a presigned signature together | `InvalidRequest` | 400 |
| `x-tenant-guid` naming another tenant, or `x-amz-content-sha256` missing | `InvalidRequest` | 400 |
| `x-amz-content-sha256` not matching the body | `XAmzContentSHA256Mismatch` | 400 |
| Malformed `Authorization`, wrong region or service, scope date not the signing date | `AuthorizationHeaderMalformed` | 400 |
| Malformed or too long presigned parameters | `AuthorizationQueryParametersError` | 400 |
| Signing time more than 15 minutes off | `RequestTimeTooSkewed` | 403 |
| Expired presigned URL, an unsigned `x-amz-*` header, failed authentication, denied operation | `AccessDenied` | 403 |
| An operation PepperX does not implement (a subresource such as `?policy`, `?cors`, or `?website`; a `versionId` on an operation that takes none; `ListObjects` with a `list-type` other than `2`; a method with no S3 operation): answered by Warden after authentication, audited, never forwarded | `NotImplemented` | 501 |
| A [header PepperX refuses](#headers-pepperx-refuses) (except `AES256`, which the controller decides): answered by Warden after authentication, audited, never forwarded | `NotImplemented`, `InvalidStorageClass`, `InvalidArgument` | 501, 400 |
| `x-amz-expected-bucket-owner` or `x-amz-source-expected-bucket-owner` other than the tenant GUID | `AccessDenied` | 403 |
| A `CopyObject` or `UploadPartCopy` whose `x-amz-copy-source` does not parse, or names an access point | `AccessDenied` | 403 |
| A request on a tenant's `s3BaseDomain` (path-style or virtual-hosted) signed with another tenant's credential | `InvalidRequest` | 400 |
| A [browser POST upload](#browser-based-post-uploads) while `dataPlane.s3Protocol.postObjectEnabled` is false: audited, never forwarded | `AccessDenied` | 403 |
| A chunk or trailer of a signed streaming upload changed after signing, a missing chunk or trailer signature, a trailer on `STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, or a signed streaming mode on a presigned request: audited; the upstream request is aborted and nothing is stored | `SignatureDoesNotMatch` | 403 |
| A signed streaming upload that ends before its terminal chunk | `IncompleteBody` | 400 |
| A signed streaming upload with a chunk over 64 MiB, or broken `aws-chunked` framing | `InvalidArgument` | 400 |
| `CreateBucket` with a name that breaks the bucket naming rules | `InvalidBucketName` | 400 |
| `CreateBucket` with a name the tenant already uses | `BucketAlreadyOwnedByYou` | 409 |
| `DeleteBucket` while another `DeleteBucket` of the same bucket is in progress | `OperationAborted` | 409 |
| A key with a `.` or `..` path segment (refused on purpose: a controller that resolved such a segment could reach outside the tenant's bucket) | `InvalidArgument` | 400 |
| Too many failed attempts, or a signed streaming upload while the hook buffer budget is spent | `SlowDown` | 503 |

Both path-style and [virtual-hosted-style](#virtual-hosted-style-addressing) addressing work through Warden. A
request is virtual-hosted when its host is `{bucket}.{domain}` for a domain in `DataPlane.S3Protocol.BaseDomains`
(`PEPPERX_WARDEN_S3_BASE_DOMAINS`, comma-separated; shared by every tenant, the bucket name is the tenant's own) or
for the `s3BaseDomain` of the credential's tenant. Warden checks the signature against the host the client sent,
then forwards the request path-style with the bucket's backend name, so the controllers need no base domains of their own.
On a tenant's `s3BaseDomain`, a credential of another tenant is a tenant conflict (`400 InvalidRequest`). Warden's S3
listener can terminate TLS with a wildcard certificate ([`WARDEN.md`](WARDEN.md#listener-tls)).

`dataPlane.s3Protocol.baseDomains`, `dataPlane.s3Protocol.postObjectEnabled` (default `true`;
`PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED`), and `dataPlane.s3Protocol.verifyChunkSignatures` (default `true`;
`PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES`) can be changed through the management API's `PUT /v1.0/settings`
([`WARDEN_REST_API.md`](WARDEN_REST_API.md#s3-data-plane-settings)) and apply at once, with no restart.

In the Warden dashboard, a system administrator sets these in the S3 card of System > Settings, and a tenant's own
base domain on its record under Tenants, whose S3 endpoint column shows the virtual-hosted endpoint it gives
(`{bucket}.{domain}` on the S3 port). Data > Connect, and the "S3 connection" action on a tenant or a credential,
list the endpoints (path-style, and virtual-hosted for each base domain the tenant can use) with copy-paste snippets
for the AWS CLI, boto3, the AWS SDK for JavaScript v3, and AWSSDK.S3, each with a presigned URL and a presigned POST.
The Audit page filters by protocol, request type (each S3 operation is audited under its logical request type, such
as `ObjectWrite` for `PutObject` and `PostObject`), and status code.

Point a client at Warden's S3 port with the tenant credential:

```bash
aws configure set aws_access_key_id access_...
aws configure set aws_secret_access_key ...
aws configure set region us-west-1
aws --endpoint-url http://127.0.0.1:8001 s3 ls
```

On a first run Warden puts a bucket `example` holding `hello.txt` in the tenant `default`
([`WARDEN.md`](WARDEN.md#example-data)). With a credential of that tenant that may read it:

```bash
aws --endpoint-url http://127.0.0.1:8001 s3 cp s3://example/hello.txt -
```

S3 has no sign-in of its own: the bootstrap administrator (`admin@pepperx`, password `password` until you change
it) signs in on the management API and creates the credential there.

---

## Performance

Measured with `bench/s3.sh` on an Apple M5 Max (18 CPUs, 128 GiB, macOS 26.6, .NET 10.0.14),
every process native on `127.0.0.1`, controllers in Durable mode with Disk extents and PostgreSQL 17 in Docker Desktop.
`before` is commit `4f7d1814`, the last before the S3 work. Round 1 measured `497508e1`; round 2 measured
`60f90c66`, after a round of performance work, on a busier host. Medians of three runs; one 1 GiB object at a time;
small writes from one client. `before` was measured again in each round, so compare within a column pair. The
method, every hypothesis, and the full results are in [bench/README.md](../bench/README.md#s3-s27), with the raw runs
in `bench/results/s3-497508e1-*.json` and `bench/results/s3-60f90c66-*.json`.

| Workload | `before` (round 1) | `after` (round 1) | `before` (round 2) | `after` (round 2) |
|---|---:|---:|---:|---:|
| `GetObject`, 1 GiB, controller's peak memory during the read | +2,043 MiB | +3 MiB | +2,043 MiB | +3 MiB |
| `GetObject`, 1 GiB | 2,726 MiB/s | 3,698 MiB/s | 2,408 MiB/s | 3,315 MiB/s |
| `PutObject`, 1 GiB, no checksum sent (`after` computes CRC64NVME) | 492 MiB/s | 378 MiB/s | 483 MiB/s | 595 MiB/s |
| `PutObject`, 1 GiB, default CRC64NVME against `None` (same group) | | 377 / 490 MiB/s | | 694 / 683 MiB/s |
| `PutObject`, 1 GiB, with `x-amz-checksum-crc32` | 496 MiB/s | 481 MiB/s | 430 MiB/s | 632 MiB/s |
| `PutObject`, 1 GiB, with `x-amz-checksum-crc32c` | 444 MiB/s | 451 MiB/s | 427 MiB/s | 584 MiB/s |
| `PutObject`, 1 GiB, with `x-amz-checksum-sha256` | 493 MiB/s | 423 MiB/s | 370 MiB/s | 579 MiB/s |
| `PutObject`, 1 GiB, signed chunks, verified / not verified | 364 MiB/s | 278 / 321 MiB/s | 419 MiB/s | 694 / 700 MiB/s |
| Multipart, 256 MiB in 16 parts, no checksum: `CompleteMultipartUpload` | 548 ms | 668 ms | 524 ms | 377 ms |
| `PutObject`, 1 KiB, new key, p50 | 8.9 ms | 10.2 ms | 9.5 ms | 9.4 ms |
| The same with `If-None-Match: *` (a `before` controller ignores the header) | | 13.5 ms | | 10.8 ms |
| `PutObject`, 1 KiB, overwrite, p50 | 9.4 ms | 9.6 ms | 12.9 ms | 9.7 ms |
| The same with `If-Match` (a compare-and-swap loop) | | 14.2 ms | | 9.2 ms |

What to take from it:

- **Large downloads no longer cost memory.** A `before` controller buffered the object twice; an `after` controller streams it,
  and is faster doing so.
- **Uploads are faster than before the S3 work, checksum included.** Every upload is hashed with MD5 (the ETag) and
  SHA-256, and gets a checksum (the client's, or the default CRC64NVME). Since round 2 the CRCs run at about 30 GB/s
  (carry-less multiplication) and MD5, the slowest of the three, runs on its own thread beside the rest, so an
  upload is bound by MD5 alone. The default CRC64NVME and a SHA256 header no longer cost anything measurable, and
  `S3.DefaultChecksumAlgorithm` `None` buys nothing in throughput.
- **Chunk-signature verification costs about 1 percent**, and the `aws-chunked` decoder is 67 percent faster than
  `before`'s: it no longer reads chunk headers one byte at a time.
- **A conditional write costs about one PostgreSQL round trip** (reading the current row before the body), about
  0.6 ms on this host. Small-write p50s moved by 1 to 3 ms between runs in round 2, so the measured differences
  (from -1.4 to +2.3 ms over eight runs; +0.2 ms for `If-None-Match: *` and +1.0 ms for `If-Match` with the runs
  pooled) are at the limit of what this host can resolve.

Not measured: Memory mode, a Linux host, several controllers, and parallel large transfers. The round 2 numbers are why
the defaults stay as they are: CRC64NVME computed for every upload, and `S3.VerifyChunkSignatures` `true`.

---

## Client conformance

`tests/S3ConformanceMatrix.sh` (`.bat` on Windows) runs every real S3 client PepperX is tested with against a controller
and through Warden, and prints one table. With no arguments it builds the controller and Warden (Release), then for each
stack (a Memory controller, a Durable controller when PostgreSQL answers on `PEPPERX_TEST_DB_*`, and a Warden with two
provisioned tenants in front of a controller):

1. on a controller, the reference-probe gate: `tests/s3-reference/s3_reference_probe.py` sends the recorded Amazon S3
   probes to the controller and compares the answers with `aws-observed.json`, allowing only what
   `accepted-differences.json` lists. It does not contact AWS;
2. builds two shared fixtures: a 3 GiB object and 1,005 buckets under one prefix;
3. runs the AWS CLI (`AwsCliTest`), the MinIO client (`MinioClientTest`), rclone (`RcloneClientTest`), s3cmd
   (`S3cmdClientTest`), boto3, and the AWS SDK for JavaScript v3 (`tests/boto3`, `tests/aws-sdk-js`: the
   conformance, multipart checksum, POST upload, and upload mode scripts);
4. removes the fixtures and stops what it started.

```bash
tests/S3ConformanceMatrix.sh                                   # every stack, every client
tests/S3ConformanceMatrix.sh --stacks memory --large-gib 0     # quick: no 3 GiB object
tests/S3ConformanceMatrix.sh --stacks node --node-endpoint http://127.0.0.1:8001
tests/S3ConformanceMatrix.sh --help
```

Each controller it starts verifies signatures (`S3.AllowAnonymous` false) on free ports on `127.0.0.1`. mc, rclone, and
s3cmd come from the PATH or their images pinned in `tests/clients.env`; boto3 and the JavaScript SDK are installed
at their pinned versions into `~/.cache/pepperx-clients` (`PEPPERX_CLIENT_CACHE`). A client whose tool is missing
fails the run unless `--allow-skip` is given. The script uses generated keys only and never
contacts AWS.

What each client covers (the conformance script of each; "n/a" where the client cannot express the request):

| Feature | AWS CLI | mc | rclone | s3cmd | boto3 | JS v3 |
|---|---|---|---|---|---|---|
| User metadata round trip | `--metadata`, `head-object` | `--attr`, `stat` | `--metadata-set`, `lsjson --metadata` | `--add-header`, `info` | yes | yes |
| Conditional `GET` | `--if-match`, `--if-none-match` | `-H` | `--header-download` | n/a: no option for it | yes | yes |
| Conditional `PUT` | `--if-match`, `--if-none-match` | `-H` | `--header-upload` | `--add-header` | yes | yes |
| Checksum upload, validated download | every algorithm, `--checksum-mode` | `cp --checksum CRC32` (a trailer with bare LF line ends, see [Upload modes](#upload-modes)), the checksum from `stat` | `Content-MD5`, `md5sum`, `check --download` | signed SHA-256, a wrong `Content-MD5` refused, MD5 checked on `get` | SHA256 and the default CRC, validated | the default CRC32, validated |
| `DeleteObject` of a missing key, twice | yes | n/a: mc looks the key up first and never sends it | `delete --no-traverse --s3-no-head-object` | `del` | yes | yes |
| `ListBuckets` past 1,000 buckets | in one call and paged (`--page-size`) | `ls` | `lsd` | `ls` | in one call and paged | in one call and paged |
| 3 GiB `GetObject` in one request | `s3api get-object` | `cat` | `cat` | `get -` | `get_object` | `GetObject` |

Through Warden, boto3's default Signature Version 2 presigned URLs and POST forms are refused (Warden accepts only
Signature Version 4), and the boto3 scripts check that refusal instead. The MinIO client has no region setting: it
signs `ListBuckets`, `GetBucketLocation`, and `CreateBucket` for `us-east-1`, so a Warden that mc talks to must list
`us-east-1` in `dataPlane.s3Protocol.regions` (the matrix's Warden accepts `us-west-1` and `us-east-1`). A controller
needs no setting for it.

---

## See also

- [`S3_COMPATIBILITY.md`](S3_COMPATIBILITY.md): S3 compatibility by operation, and every extension beyond S3
- [`DATA_TYPES.md`](DATA_TYPES.md): envelopes for every type
- [`REST_API.md`](REST_API.md): the complete surface, including labels, metadata objects, paging, and
  the command interface
- [`MEMORY_MODE.md`](MEMORY_MODE.md): Memory mode and its memory limit
- [`VERSIONING.md`](VERSIONING.md): object versioning across every protocol
- [`RESP_API.md`](RESP_API.md) · [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md) · [`MCP_API.md`](MCP_API.md)
