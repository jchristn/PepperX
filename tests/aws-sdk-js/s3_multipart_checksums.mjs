#!/usr/bin/env node
// AWS SDK for JavaScript v3 multipart checksums check for PepperX (S3_IMPROVEMENTS_PLAN.md S11).
//
// The lib-storage Upload helper uploads a large object in parts at the SDK's default checksum settings and with each
// ChecksumAlgorithm forced; the object is read back with ChecksumMode ENABLED (the SDK validates a full-object checksum
// and skips a composite one, which ends in -N) and compared byte for byte, part 2 is read with PartNumber and its
// checksum checked (a COMPOSITE upload's part has its own; a FULL_OBJECT one, which CRC64NVME always is, has none), and the low-level CreateMultipartUpload with ChecksumType FULL_OBJECT gets a combined CRC that the
// SDK validates on download.
//
// Usage (versions are pinned by package-lock.json):
//   cd tests/aws-sdk-js && npm ci
//   node tests/aws-sdk-js/s3_multipart_checksums.mjs --endpoint http://127.0.0.1:8001 [--size-mib 200]
//
// Keys come from PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default pepperx and pepperx). A private CA for the
// endpoint's certificate goes in NODE_EXTRA_CA_CERTS. Exits 0 when every check passes, 1 on a failure, 2 on bad
// arguments, and 3 when the SDK is not installed.

import { createHash, randomBytes, randomUUID } from "node:crypto";
import process from "node:process";

let sdk;
let storage;
try {
  sdk = await import("@aws-sdk/client-s3");
  storage = await import("@aws-sdk/lib-storage");
} catch (e) {
  console.error("SKIP: @aws-sdk/client-s3 is not installed: cd tests/aws-sdk-js && npm ci (" + e.message + ")");
  process.exit(3);
}

const {
  S3Client, CreateBucketCommand, DeleteBucketCommand, DeleteObjectCommand, GetObjectCommand, HeadObjectCommand,
  CreateMultipartUploadCommand, UploadPartCommand, CompleteMultipartUploadCommand, ListPartsCommand
} = sdk;

const args = { endpoint: "http://127.0.0.1:8001", region: "us-west-1", sizeMib: 200 };
const argv = process.argv.slice(2);
for (let i = 0; i < argv.length; i++) {
  if (argv[i] === "--endpoint" && i + 1 < argv.length) args.endpoint = argv[++i].replace(/\/+$/, "");
  else if (argv[i] === "--region" && i + 1 < argv.length) args.region = argv[++i];
  else if (argv[i] === "--size-mib" && i + 1 < argv.length) args.sizeMib = Number(argv[++i]);
  else {
    console.error("Usage: node s3_multipart_checksums.mjs [--endpoint URL] [--region REGION] [--size-mib N]");
    process.exit(2);
  }
}
if (!(args.sizeMib >= 11)) {
  console.error("--size-mib must be at least 11 (three parts)");
  process.exit(2);
}

const client = new S3Client({
  endpoint: args.endpoint,
  region: args.region,
  forcePathStyle: true,
  credentials: {
    accessKeyId: process.env.PEPPERX_S3_ACCESS_KEY || "pepperx",
    secretAccessKey: process.env.PEPPERX_S3_SECRET_KEY || "pepperx"
  }
});

let passed = 0;
let failed = 0;
function check(name, ok, detail) {
  if (ok) {
    passed++;
    console.log("PASS " + name);
  } else {
    failed++;
    console.log("FAIL " + name + (detail ? ": " + detail : ""));
  }
}

async function readAll(body) {
  const chunks = [];
  for await (const chunk of body) chunks.push(chunk);
  return Buffer.concat(chunks);
}

function sha256(buffer) {
  return createHash("sha256").update(buffer).digest("hex");
}

const bucket = "s11js" + randomUUID().replace(/-/g, "").slice(0, 12);
const size = args.sizeMib * 1024 * 1024;
const partSize = Math.max(5 * 1024 * 1024, Math.ceil(size / 20));
const data = randomBytes(size);
const digest = sha256(data);
const keys = [];

try {
  await client.send(new CreateBucketCommand({ Bucket: bucket }));

  for (const algorithm of [undefined, "CRC32", "CRC32C", "SHA1", "SHA256", "CRC64NVME"]) {
    const label = algorithm || "default";
    const key = "upload-" + label.toLowerCase();
    keys.push(key);
    const params = { Bucket: bucket, Key: key, Body: data };
    if (algorithm) params.ChecksumAlgorithm = algorithm;
    try {
      await new storage.Upload({ client, params, partSize, queueSize: 4 }).done();
      const head = await client.send(new HeadObjectCommand({ Bucket: bucket, Key: key, ChecksumMode: "ENABLED" }));
      const name = Object.keys(head).find((k) => /^Checksum(CRC|SHA)/.test(k) && head[k]);
      check(label + ": Upload stores a checksum", !!name, JSON.stringify(head));
      if (algorithm) check(label + ": of the forced algorithm", name === "Checksum" + algorithm, name);
      check(label + ": with its type", head.ChecksumType === "COMPOSITE" || head.ChecksumType === "FULL_OBJECT", head.ChecksumType);
      const get = await client.send(new GetObjectCommand({ Bucket: bucket, Key: key, ChecksumMode: "ENABLED" }));
      check(label + ": GetObject (validated) returns the bytes", sha256(await readAll(get.Body)) === digest);
      {
        const part = await client.send(new GetObjectCommand({ Bucket: bucket, Key: key, PartNumber: 2, ChecksumMode: "ENABLED" }));
        const bytes = await readAll(part.Body);
        check(label + ": part 2 (validated) is the second part", bytes.equals(data.subarray(partSize, partSize + bytes.length)) && bytes.length > 0);
        const partName = Object.keys(part).find((k) => /^Checksum(CRC|SHA)/.test(k) && part[k]);
        if (head.ChecksumType === "FULL_OBJECT") {
          // CRC64NVME is always FULL_OBJECT, and Amazon S3 returns no checksum for a part of a FULL_OBJECT object (S01.4
          // probe MPC-6).
          check(label + ": part 2 of a FULL_OBJECT upload reports no checksum (MPC-6)", !partName, JSON.stringify(partName ? part[partName] : null));
        } else {
          check(label + ": part 2 reports its own checksum", !!partName && !String(part[partName]).includes("-"), JSON.stringify(partName ? part[partName] : null));
        }
      }
    } catch (e) {
      check(label + ": Upload and download", false, e.name + ": " + e.message);
    }
  }

  // Low level: a FULL_OBJECT CRC upload gets the combined whole-object CRC, which the SDK validates on download.
  for (const algorithm of ["CRC32", "CRC32C", "CRC64NVME"]) {
    const key = "full-" + algorithm.toLowerCase();
    keys.push(key);
    try {
      const created = await client.send(new CreateMultipartUploadCommand({ Bucket: bucket, Key: key, ChecksumAlgorithm: algorithm, ChecksumType: "FULL_OBJECT" }));
      check(algorithm + " FULL_OBJECT: CreateMultipartUpload returns the type", created.ChecksumType === "FULL_OBJECT" && created.ChecksumAlgorithm === algorithm, created.ChecksumType + " " + created.ChecksumAlgorithm);
      const parts = [];
      const cuts = [0, 5 * 1024 * 1024, 10 * 1024 * 1024 + 7, 11 * 1024 * 1024];
      for (let i = 0; i < 3; i++) {
        const up = await client.send(new UploadPartCommand({ Bucket: bucket, Key: key, UploadId: created.UploadId, PartNumber: i + 1, Body: data.subarray(cuts[i], cuts[i + 1]), ChecksumAlgorithm: algorithm }));
        const part = { PartNumber: i + 1, ETag: up.ETag };
        part["Checksum" + algorithm] = up["Checksum" + algorithm];
        parts.push(part);
      }
      const listed = await client.send(new ListPartsCommand({ Bucket: bucket, Key: key, UploadId: created.UploadId }));
      check(algorithm + " FULL_OBJECT: ListParts reports the algorithm, type, and part checksums",
        listed.ChecksumAlgorithm === algorithm && listed.ChecksumType === "FULL_OBJECT" && listed.Parts.every((p, i) => p["Checksum" + algorithm] === parts[i]["Checksum" + algorithm]),
        JSON.stringify({ a: listed.ChecksumAlgorithm, t: listed.ChecksumType }));
      const done = await client.send(new CompleteMultipartUploadCommand({ Bucket: bucket, Key: key, UploadId: created.UploadId, MultipartUpload: { Parts: parts } }));
      const value = done["Checksum" + algorithm];
      check(algorithm + " FULL_OBJECT: CompleteMultipartUpload returns a whole-object CRC", !!value && !value.includes("-") && done.ChecksumType === "FULL_OBJECT", value + " " + done.ChecksumType);
      const get = await client.send(new GetObjectCommand({ Bucket: bucket, Key: key, ChecksumMode: "ENABLED" }));
      const bytes = await readAll(get.Body);
      check(algorithm + " FULL_OBJECT: GetObject validates the combined CRC", bytes.equals(data.subarray(0, cuts[3])) && get["Checksum" + algorithm] === value);
    } catch (e) {
      check(algorithm + " FULL_OBJECT", false, e.name + ": " + e.message);
    }
  }
} finally {
  for (const key of keys) {
    try { await client.send(new DeleteObjectCommand({ Bucket: bucket, Key: key })); } catch (e) { /* best effort */ }
  }
  try { await client.send(new DeleteBucketCommand({ Bucket: bucket })); } catch (e) { /* best effort */ }
}

console.log(passed + " passed, " + failed + " failed");
process.exit(failed === 0 ? 0 : 1);
