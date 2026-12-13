#!/usr/bin/env node
// AWS SDK for JavaScript v3 S3 conformance check for PepperX (S3_IMPROVEMENTS_PLAN.md S01.3).
//
// Drives the S3 listener with @aws-sdk/client-s3 and @aws-sdk/lib-storage at their default settings, which is what
// consumers run: since early 2025 the client sends a CRC32 checksum with every upload (in a header, or as a trailer
// over an aws-chunked body) and validates a checksum on download when the server returns one. Nothing here turns
// those defaults off.
//
// Two kinds of check:
//   PASS checks are behavior PepperX supports today. A failure is a regression.
//   GAP checks record today's behavior for a gap in S3_IMPROVEMENTS_PLAN.md (the item ID is printed). They pass
//   while today's behavior holds. When an item changes the behavior, its check fails with "behavior changed", and
//   the item flips the check into a PASS check for the new behavior.
//
// Usage (versions are pinned by package-lock.json):
//   cd tests/aws-sdk-js && npm ci
//   node tests/aws-sdk-js/s3_conformance.mjs --endpoint http://127.0.0.1:8001
//
// Virtual-hosted addressing (S17), against a node with S3.BaseDomains ["s3.localhost"]:
//   node tests/aws-sdk-js/s3_conformance.mjs --endpoint http://s3.localhost:8001 --addressing virtual --resolve-loopback
//
// Keys come from the environment, never the command line: PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default
// pepperx and pepperx). Every bucket starts with a random prefix and is deleted at the end. Exits 0 when every check
// passes, 1 on a failure, 2 on bad arguments, and 3 when the SDK is not installed.

import { createHash, randomBytes, randomUUID } from "node:crypto";
import dns from "node:dns";
import http from "node:http";
import https from "node:https";
import process from "node:process";
import { Readable } from "node:stream";

let sdk;
let storage;
let presigner;
try {
  sdk = await import("@aws-sdk/client-s3");
  storage = await import("@aws-sdk/lib-storage");
  presigner = await import("@aws-sdk/s3-request-presigner");
} catch (e) {
  console.error("SKIP: @aws-sdk/client-s3 is not installed: cd tests/aws-sdk-js && npm ci (" + e.message + ")");
  process.exit(3);
}

const {
  S3Client, CreateBucketCommand, DeleteBucketCommand, HeadBucketCommand, ListBucketsCommand, PutObjectCommand,
  GetObjectCommand, HeadObjectCommand, CopyObjectCommand, ListObjectsV2Command, DeleteObjectCommand,
  DeleteObjectsCommand, PutObjectTaggingCommand, GetObjectTaggingCommand, GetBucketVersioningCommand,
  ListObjectVersionsCommand, ListMultipartUploadsCommand, AbortMultipartUploadCommand, GetBucketAclCommand,
  GetBucketOwnershipControlsCommand, PutBucketAclCommand,
} = sdk;

function usage(code) {
  console.log("Usage: node s3_conformance.mjs [--endpoint URL] [--region REGION] [--addressing path|virtual] [--resolve-loopback] [--verbose]");
  console.log("  --endpoint URL         S3 endpoint (default http://127.0.0.1:8001)");
  console.log("  --region REGION        Region (default us-west-1)");
  console.log("  --addressing STYLE     path (default) or virtual (S17: needs a node with S3.BaseDomains set to the");
  console.log("                         endpoint's host, and DNS for *.<that host>)");
  console.log("  --resolve-loopback     Resolve the endpoint's host and every name under it to 127.0.0.1 (a test");
  console.log("                         resolver for --addressing virtual without DNS)");
  console.log("  --large-object BUCKET/KEY --large-size BYTES --large-sha256 HEX");
  console.log("                         S26: read this fixture with one GetObject, streaming, and check its length and");
  console.log("                         SHA-256 (3 GiB in tests/s3-conformance/s3_conformance_matrix.py, S02)");
  console.log("  --bucket-fixture PREFIX --bucket-fixture-count N");
  console.log("                         S26: ListBuckets without MaxBuckets returns all N buckets under PREFIX, and");
  console.log("                         paginateListBuckets with MaxBuckets 100 returns them too, in order (S04)");
  process.exit(code);
}

const args = { endpoint: "http://127.0.0.1:8001", region: "us-west-1", verbose: false, addressing: "path", resolveLoopback: false,
  largeObject: null, largeSize: 0, largeSha256: null, bucketFixture: null, bucketFixtureCount: 0 };
const argv = process.argv.slice(2);
for (let i = 0; i < argv.length; i++) {
  if (argv[i] === "--endpoint" && i + 1 < argv.length) args.endpoint = argv[++i].replace(/\/+$/, "");
  else if (argv[i] === "--region" && i + 1 < argv.length) args.region = argv[++i];
  else if (argv[i] === "--verbose") args.verbose = true;
  else if (argv[i] === "--addressing" && i + 1 < argv.length && ["path", "virtual"].includes(argv[i + 1])) args.addressing = argv[++i];
  else if (argv[i] === "--resolve-loopback") args.resolveLoopback = true;
  else if (argv[i] === "--large-object" && i + 1 < argv.length) args.largeObject = argv[++i];
  else if (argv[i] === "--large-size" && i + 1 < argv.length) args.largeSize = Number(argv[++i]);
  else if (argv[i] === "--large-sha256" && i + 1 < argv.length) args.largeSha256 = argv[++i];
  else if (argv[i] === "--bucket-fixture" && i + 1 < argv.length) args.bucketFixture = argv[++i];
  else if (argv[i] === "--bucket-fixture-count" && i + 1 < argv.length) args.bucketFixtureCount = Number(argv[++i]);
  else if (argv[i] === "--help" || argv[i] === "-h") usage(0);
  else { console.error("Unknown argument: " + argv[i]); usage(2); }
}
if (args.largeObject && (!args.largeObject.includes("/") || !(args.largeSize > 0) || !args.largeSha256)) {
  console.error("--large-object needs BUCKET/KEY, --large-size, and --large-sha256");
  usage(2);
}
if (args.bucketFixture && !(args.bucketFixtureCount > 0)) {
  console.error("--bucket-fixture needs --bucket-fixture-count");
  usage(2);
}

const credentials = {
  accessKeyId: process.env.PEPPERX_S3_ACCESS_KEY || "pepperx",
  secretAccessKey: process.env.PEPPERX_S3_SECRET_KEY || "pepperx",
};
// S17: with --resolve-loopback, the endpoint's host and every {bucket}.{host} connect to 127.0.0.1 (a test resolver).
const base = new URL(args.endpoint).hostname.toLowerCase();
function lookup(hostname, options, callback) {
  if (typeof options === "function") { callback = options; options = {}; }
  const name = String(hostname).toLowerCase();
  if (name !== base && !name.endsWith("." + base)) return dns.lookup(hostname, options, callback);
  if (options && options.all) return callback(null, [{ address: "127.0.0.1", family: 4 }]);
  return callback(null, "127.0.0.1", 4);
}
const agents = args.resolveLoopback
  ? { httpAgent: new http.Agent({ keepAlive: true, lookup }), httpsAgent: new https.Agent({ keepAlive: true, lookup }) }
  : null;
const s3 = new S3Client({
  endpoint: args.endpoint, region: args.region, forcePathStyle: args.addressing === "path", credentials, maxAttempts: 1,
  ...(agents ? { requestHandler: agents } : {}),
});

class Mismatch extends Error {}

function eq(label, actual, expected) {
  const a = JSON.stringify(actual);
  const e = JSON.stringify(expected);
  if (a !== e) throw new Mismatch(label + ": expected " + e + ", got " + a);
}

function truthy(label, value) {
  if (!value) throw new Mismatch(label + ": expected a true value, got " + JSON.stringify(value));
}

async function errorOf(fn) {
  try {
    await fn();
  } catch (e) {
    return [e.$metadata?.httpStatusCode ?? null, e.name ?? e.Code ?? null];
  }
  return null;
}

async function bytes(stream) {
  return Buffer.from(await stream.transformToByteArray());
}

async function unsignedStatus(url) {
  if (agents) {
    const target = new URL(url);
    const client = target.protocol === "https:" ? https : http;
    return new Promise((resolve, reject) => {
      const request = client.get(target, { agent: target.protocol === "https:" ? agents.httpsAgent : agents.httpAgent }, (res) => {
        res.resume();
        res.on("end", () => resolve(res.statusCode));
      });
      request.on("error", reject);
    });
  }
  const response = await fetch(url);
  await response.arrayBuffer();
  return response.status;
}

let passed = 0;
let failed = 0;
const failures = [];
const buckets = [];

async function check(label, fn) {
  try {
    await fn();
    passed++;
    console.log("[PASS] " + label);
  } catch (e) {
    failed++;
    failures.push(label);
    console.log("[FAIL] " + label);
    console.log("       " + (e.message || e.name || String(e)).split("\n")[0]);
    if (args.verbose) console.log(e);
  }
}

async function gap(item, label, fn) {
  try {
    await fn();
    passed++;
    console.log("[PASS] [GAP " + item + "] " + label);
  } catch (e) {
    failed++;
    failures.push(label + " (" + item + ")");
    console.log("[FAIL] [GAP " + item + "] " + label + ": behavior changed; " + item + " should flip this check");
    console.log("       " + (e.message || e.name || String(e)).split("\n")[0]);
  }
}

async function newBucket() {
  const name = "jsv3" + randomUUID().replaceAll("-", "").slice(0, 12);
  await s3.send(new CreateBucketCommand({ Bucket: name }));
  buckets.push(name);
  return name;
}

async function cleanup() {
  for (const bucket of buckets) {
    try {
      const versions = await s3.send(new ListObjectVersionsCommand({ Bucket: bucket }));
      for (const v of [...(versions.Versions ?? []), ...(versions.DeleteMarkers ?? [])]) {
        await s3.send(new DeleteObjectCommand({ Bucket: bucket, Key: v.Key, VersionId: v.VersionId }));
      }
      const uploads = await s3.send(new ListMultipartUploadsCommand({ Bucket: bucket }));
      for (const u of uploads.Uploads ?? []) {
        await s3.send(new AbortMultipartUploadCommand({ Bucket: bucket, Key: u.Key, UploadId: u.UploadId }));
      }
      await s3.send(new DeleteBucketCommand({ Bucket: bucket }));
    } catch {
      // cleanup is best effort
    }
  }
}

async function run() {
  const authenticated = (await unsignedStatus(args.endpoint + "/")) === 403;
  console.log("@aws-sdk/client-s3 against " + args.endpoint + " (" + (authenticated ? "authenticated" : "anonymous") + ")");
  const bucket = await newBucket();
  const body = Buffer.from("hello pepperx over the JavaScript SDK\n");
  const md5 = '"' + createHash("md5").update(body).digest("hex") + '"';
  const big = randomBytes(20 * 1024 * 1024);

  await check("ListBuckets lists the bucket", async () => {
    const out = await s3.send(new ListBucketsCommand({}));
    truthy("listed", out.Buckets.some((b) => b.Name === bucket));
  });
  await check("HeadBucket", async () => { await s3.send(new HeadBucketCommand({ Bucket: bucket })); });

  await check("PutObject at default checksum settings returns the MD5 ETag", async () => {
    const put = await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "hello.txt", Body: body, ContentType: "text/x-pepperx" }));
    eq("ETag", put.ETag, md5);
  });

  await check("GetObject at default checksum validation returns the bytes", async () => {
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "hello.txt" }));
    eq("body", (await bytes(got.Body)).equals(body), true);
    eq("ContentType", got.ContentType, "text/x-pepperx");
  });

  await check("HeadObject ETag and length", async () => {
    const head = await s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "hello.txt" }));
    eq("head", [head.ETag, head.ContentLength], [md5, body.length]);
  });

  await check("GetObject with Range", async () => {
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "hello.txt", Range: "bytes=0-4" }));
    eq("ranged body", (await bytes(got.Body)).toString(), "hello");
    eq("ContentRange", got.ContentRange, "bytes 0-4/" + body.length);
  });

  await check("CopyObject", async () => {
    await s3.send(new CopyObjectCommand({ Bucket: bucket, Key: "copy.txt", CopySource: bucket + "/hello.txt" }));
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "copy.txt" }));
    eq("copy body", (await bytes(got.Body)).equals(body), true);
  });

  await check("ListObjectsV2 with prefix and delimiter", async () => {
    await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "dir/a.txt", Body: "a" }));
    await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "dir/sub/b.txt", Body: "b" }));
    const page = await s3.send(new ListObjectsV2Command({ Bucket: bucket, Prefix: "dir/", Delimiter: "/" }));
    eq("keys", (page.Contents ?? []).map((o) => o.Key), ["dir/a.txt"]);
    eq("prefixes", (page.CommonPrefixes ?? []).map((p) => p.Prefix), ["dir/sub/"]);
  });

  await check("PutObjectTagging and GetObjectTagging", async () => {
    await s3.send(new PutObjectTaggingCommand({ Bucket: bucket, Key: "hello.txt", Tagging: { TagSet: [{ Key: "env", Value: "prod" }] } }));
    const tags = await s3.send(new GetObjectTaggingCommand({ Bucket: bucket, Key: "hello.txt" }));
    eq("tags", tags.TagSet, [{ Key: "env", Value: "prod" }]);
  });

  await check("DeleteObjects", async () => {
    const out = await s3.send(new DeleteObjectsCommand({ Bucket: bucket, Delete: { Objects: [{ Key: "dir/a.txt" }, { Key: "dir/sub/b.txt" }] } }));
    eq("deleted", (out.Deleted ?? []).map((d) => d.Key).sort(), ["dir/a.txt", "dir/sub/b.txt"]);
  });

  await check("GetBucketVersioning and ListObjectVersions on an unversioned bucket", async () => {
    const v = await s3.send(new GetBucketVersioningCommand({ Bucket: bucket }));
    eq("unversioned status", v.Status ?? null, null);
    const versions = await s3.send(new ListObjectVersionsCommand({ Bucket: bucket, Prefix: "hello.txt" }));
    eq("null version", versions.Versions.map((x) => x.VersionId), ["null"]);
  });

  // lib-storage Upload: 5 MiB Buffer parts, each signed with its payload hash and a CRC32 header over plain HTTP.
  await check("lib-storage Upload at defaults (20 MiB, multipart with CRC32 per part) round trip", async () => {
    const done = await new storage.Upload({ client: s3, params: { Bucket: bucket, Key: "big.bin", Body: big } }).done();
    truthy("multipart ETag ends -4", done.ETag.endsWith('-4"'));
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "big.bin" }));
    eq("bytes", (await bytes(got.Body)).equals(big), true);
  });

  // big.bin is four parts of 5 MiB (the Upload above): read it part by part, as a part-based downloader does.
  await check("S14: GetObject and HeadObject with PartNumber read each part of a multipart object (PartsCount, ContentRange), and PartNumber 5 of 4 is 416 InvalidPartNumber", async () => {
    const parts = [];
    let count = 0;
    for (let n = 1; n === 1 || n <= count; n++) {
      const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "big.bin", PartNumber: n }));
      if (n === 1) count = got.PartsCount;
      parts.push(await bytes(got.Body));
    }
    eq("PartsCount", count, 4);
    eq("the parts reassemble the object", Buffer.concat(parts).equals(big), true);
    const head = await s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "big.bin", PartNumber: 2 }));
    eq("HeadObject PartNumber 2", [head.PartsCount, head.ContentLength, head.ContentRange], [4, 5242880, "bytes 5242880-10485759/20971520"]);
    eq("PartNumber 5", (await errorOf(() => s3.send(new GetObjectCommand({ Bucket: bucket, Key: "big.bin", PartNumber: 5 }))))?.join(" "), "416 InvalidPartNumber");
  });

  // A stream Body is sent as aws-chunked with a trailing CRC32 (x-amz-content-sha256
  // STREAMING-UNSIGNED-PAYLOAD-TRAILER) inside an HTTP Transfer-Encoding: chunked body. The node removes both layers
  // (S05), on an anonymous and an authenticated node alike.
  await check("PutObject with a stream Body (aws-chunked with a CRC32 trailer inside HTTP chunking) stores exactly the payload", async () => {
    const payload = Buffer.concat([Buffer.from("abc"), randomBytes(100000)]);
    await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "stream.bin", Body: Readable.from([payload.subarray(0, 3), payload.subarray(3)]), ContentLength: payload.length }));
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "stream.bin" }));
    eq("bytes", (await bytes(got.Body)).equals(payload), true);
  });

  await check("DeleteObject of a missing key is 204, twice in a row (S03)", async () => {
    for (const attempt of [1, 2]) {
      const got = await s3.send(new DeleteObjectCommand({ Bucket: bucket, Key: "missing" }));
      eq("status, attempt " + attempt, got.$metadata.httpStatusCode, 204);
    }
  });

  await check("S12: GetObject and HeadObject with a matching IfNoneMatch are 304, with a stale IfMatch 412 PreconditionFailed", async () => {
    const stale = '"0123456789abcdef0123456789abcdef"';
    eq("GetObject IfNoneMatch", (await errorOf(() => s3.send(new GetObjectCommand({ Bucket: bucket, Key: "hello.txt", IfNoneMatch: md5 }))))?.[0], 304);
    eq("HeadObject IfNoneMatch", (await errorOf(() => s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "hello.txt", IfNoneMatch: md5 }))))?.[0], 304);
    eq("GetObject IfMatch stale", (await errorOf(() => s3.send(new GetObjectCommand({ Bucket: bucket, Key: "hello.txt", IfMatch: stale }))))?.join(" "), "412 PreconditionFailed");
    eq("HeadObject IfMatch stale", (await errorOf(() => s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "hello.txt", IfMatch: stale }))))?.[0], 412);
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "hello.txt", IfMatch: md5 }));
    eq("body when IfMatch holds", (await bytes(got.Body)).equals(body), true);
  });

  await check("S13: PutObject IfNoneMatch * on an existing key and a stale IfMatch are 412, IfMatch on a missing key 404, and an IfMatch compare-and-swap loop loses no update", async () => {
    const stale = '"0123456789abcdef0123456789abcdef"';
    eq("PutObject IfNoneMatch * on an existing key", (await errorOf(() => s3.send(new PutObjectCommand({ Bucket: bucket, Key: "hello.txt", Body: "overwritten", IfNoneMatch: "*" }))))?.join(" "), "412 PreconditionFailed");
    const kept = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "hello.txt" }));
    eq("the key is unchanged", (await bytes(kept.Body)).equals(body), true);
    eq("PutObject IfMatch stale", (await errorOf(() => s3.send(new PutObjectCommand({ Bucket: bucket, Key: "hello.txt", Body: "overwritten", IfMatch: stale }))))?.join(" "), "412 PreconditionFailed");
    eq("PutObject IfMatch on a missing key", (await errorOf(() => s3.send(new PutObjectCommand({ Bucket: bucket, Key: "cas-missing.txt", Body: "x", IfMatch: md5 }))))?.[0], 404);
    // A compare-and-swap loop: read the counter and its ETag, write the next value only if the ETag still holds.
    await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "cas.txt", Body: "0", IfNoneMatch: "*" }));
    let etag = null;
    for (let i = 0; i < 5; i++) {
      const current = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "cas.txt" }));
      etag = current.ETag;
      const next = String(Number((await bytes(current.Body)).toString()) + 1);
      await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "cas.txt", Body: next, IfMatch: etag }));
    }
    const counter = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "cas.txt" }));
    eq("the counter after five swaps", (await bytes(counter.Body)).toString(), "5");
    eq("a swap with a stale ETag", (await errorOf(() => s3.send(new PutObjectCommand({ Bucket: bucket, Key: "cas.txt", Body: "x", IfMatch: etag }))))?.join(" "), "412 PreconditionFailed");
    await s3.send(new DeleteObjectCommand({ Bucket: bucket, Key: "cas.txt" }));
  });

  await check("S08: x-amz-meta-* and Content-Disposition are stored and returned", async () => {
    await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "meta.txt", Body: "m", Metadata: { color: "blue" }, ContentDisposition: "attachment" }));
    const head = await s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "meta.txt" }));
    eq("metadata color", head.Metadata?.color ?? null, "blue");
    eq("metadata value type", head.Metadata?.["pepperx-value-type"] ?? null, "String");
    eq("ContentDisposition", head.ContentDisposition ?? null, "attachment");
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "meta.txt", ResponseContentDisposition: "attachment; filename=\"m.txt\"" }));
    eq("response-content-disposition", got.ContentDisposition ?? null, "attachment; filename=\"m.txt\"");
    await bytes(got.Body);
  });

  await check("the default CRC32 checksum is verified, stored, and returned, and a wrong one is BadDigest (S10)", async () => {
    const put = await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "ck.txt", Body: "checksum me" }));
    const crc = put.ChecksumCRC32 ?? null;
    eq("ChecksumCRC32 in the PutObject response", crc === null, false);
    const head = await s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "ck.txt", ChecksumMode: "ENABLED" }));
    eq("ChecksumCRC32 on HeadObject", head.ChecksumCRC32 ?? null, crc);
    eq("ChecksumType on HeadObject", head.ChecksumType ?? null, "FULL_OBJECT");
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: "ck.txt", ChecksumMode: "ENABLED" }));
    eq("GetObject bytes (validated by the SDK)", Buffer.from(await bytes(got.Body)).toString("utf8"), "checksum me");
    eq("a wrong checksum", await errorOf(() => s3.send(new PutObjectCommand({ Bucket: bucket, Key: "wrong.txt", Body: "checksum me", ChecksumCRC32: "AAAAAA==" }))), [400, "BadDigest"]);
  });

  await check("a presigned GET (SigV4) is served" + (authenticated ? ", and a tampered one refused with 403" : "") + " (S18)", async () => {
    const url = await presigner.getSignedUrl(s3, new GetObjectCommand({ Bucket: bucket, Key: "hello.txt" }), { expiresIn: 300 });
    eq("status", await unsignedStatus(url), 200);
    if (authenticated) {
      const at = url.indexOf("X-Amz-Signature=") + "X-Amz-Signature=".length;
      const tampered = url.slice(0, at) + (url[at] === "0" ? "1" : "0") + url.slice(at + 1);
      eq("tampered status", await unsignedStatus(tampered), 403);
    }
  });

  await check("GetBucketAcl is the owner with FULL_CONTROL, ownership BucketOwnerEnforced, and a public-read PutObject is AccessControlListNotSupported (S16)", async () => {
    // S16: a bucket with ACLs disabled (Object Ownership BucketOwnerEnforced), as Amazon S3 answers for one.
    const acl = await s3.send(new GetBucketAclCommand({ Bucket: bucket }));
    eq("one grant", acl.Grants.length, 1);
    eq("FULL_CONTROL to the owner", [acl.Grants[0].Permission, acl.Grants[0].Grantee.ID], ["FULL_CONTROL", acl.Owner.ID]);
    const ownership = await s3.send(new GetBucketOwnershipControlsCommand({ Bucket: bucket }));
    eq("ownership", ownership.OwnershipControls.Rules[0].ObjectOwnership, "BucketOwnerEnforced");
    await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "private.txt", Body: "x", ACL: "bucket-owner-full-control" }));
    await s3.send(new PutBucketAclCommand({ Bucket: bucket, ACL: "private" }));
    eq("public-read", await errorOf(() => s3.send(new PutObjectCommand({ Bucket: bucket, Key: "public.txt", Body: "x", ACL: "public-read" }))), [400, "AccessControlListNotSupported"]);
  });

  await check("ListBuckets pages with MaxBuckets and a ContinuationToken, filters by Prefix, and reports BucketRegion (S04)", async () => {
    // S04: two buckets under a fresh prefix, paged one at a time.
    const prefix = "jsv3" + randomUUID().replaceAll("-", "").slice(0, 8);
    for (const suffix of ["a", "b"]) {
      await s3.send(new CreateBucketCommand({ Bucket: prefix + suffix }));
      buckets.push(prefix + suffix);
    }
    const first = await s3.send(new ListBucketsCommand({ MaxBuckets: 1, Prefix: prefix }));
    eq("first page", first.Buckets.map((b) => b.Name), [prefix + "a"]);
    eq("Prefix echoed", first.Prefix, prefix);
    eq("BucketRegion", first.Buckets[0].BucketRegion, args.region);
    truthy("a ContinuationToken", first.ContinuationToken);
    const second = await s3.send(new ListBucketsCommand({ MaxBuckets: 1, Prefix: prefix, ContinuationToken: first.ContinuationToken }));
    eq("second page", second.Buckets.map((b) => b.Name), [prefix + "b"]);
    eq("no token on the last page", second.ContinuationToken ?? null, null);
  });

  await check("S15: aws:kms, GLACIER, object lock, and a wrong expected bucket owner are refused; STANDARD is accepted", async () => {
    const put = (extra) => s3.send(new PutObjectCommand({ Bucket: bucket, Key: "sse.txt", Body: "x", ...extra }));
    eq("aws:kms", await errorOf(() => put({ ServerSideEncryption: "aws:kms" })), [501, "NotImplemented"]);
    eq("GLACIER", await errorOf(() => put({ StorageClass: "GLACIER" })), [400, "InvalidStorageClass"]);
    eq("object lock", await errorOf(() => put({ ObjectLockLegalHoldStatus: "ON" })), [501, "NotImplemented"]);
    eq("wrong expected bucket owner", await errorOf(() => put({ ExpectedBucketOwner: "111122223333" })), [403, "AccessDenied"]);
    eq("nothing stored", (await errorOf(() => s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "sse.txt" }))))[0], 404);
    const stored = await put({ StorageClass: "STANDARD" });
    eq("ServerSideEncryption echoed", stored.ServerSideEncryption ?? null, null);
    const head = await s3.send(new HeadObjectCommand({ Bucket: bucket, Key: "sse.txt" }));
    eq("StorageClass reported", head.StorageClass, "STANDARD");
  });

  if (args.bucketFixture) {
    await check("S26/S04: ListBuckets returns all " + args.bucketFixtureCount + " fixture buckets in one call, and paginateListBuckets (MaxBuckets 100) pages through them", async () => {
      const prefix = args.bucketFixture;
      const expected = Array.from({ length: args.bucketFixtureCount }, (_, i) => prefix + String(i).padStart(4, "0"));
      const everything = await s3.send(new ListBucketsCommand({}));
      eq("no ContinuationToken without MaxBuckets", everything.ContinuationToken ?? null, null);
      eq("ListBuckets without MaxBuckets", (everything.Buckets ?? []).map((b) => b.Name).filter((n) => n.startsWith(prefix)).sort(), expected);
      const paged = [];
      let pages = 0;
      for await (const page of sdk.paginateListBuckets({ client: s3, pageSize: 100 }, { Prefix: prefix })) {
        pages++;
        for (const b of page.Buckets ?? []) paged.push(b.Name);
      }
      eq("paginateListBuckets with MaxBuckets 100", paged, expected);
      eq("pages", pages, Math.ceil(args.bucketFixtureCount / 100));
    });
  }

  if (args.largeObject) {
    await check("S26/S02: GetObject of the " + (args.largeSize / 1073741824).toFixed(1) + " GiB fixture streams it in one request with the right SHA-256", async () => {
      const slash = args.largeObject.indexOf("/");
      const got = await s3.send(new GetObjectCommand({ Bucket: args.largeObject.slice(0, slash), Key: args.largeObject.slice(slash + 1) }));
      eq("ContentLength", got.ContentLength, args.largeSize);
      const digest = createHash("sha256");
      let total = 0;
      for await (const chunk of got.Body) {
        digest.update(chunk);
        total += chunk.length;
      }
      eq("bytes read", total, args.largeSize);
      eq("SHA-256", digest.digest("hex"), args.largeSha256);
    });
  }
}

try {
  await run();
} catch (e) {
  failed++;
  failures.push("unexpected error: " + (e.message || String(e)));
  console.log("[FAIL] unexpected error: " + (e.message || String(e)));
} finally {
  await cleanup();
}
console.log();
console.log(passed + " passed, " + failed + " failed");
for (const f of failures) console.log("  - " + f);
process.exit(failed === 0 ? 0 : 1);
