#!/usr/bin/env node
// AWS SDK for JavaScript v3 upload modes check for PepperX (S3_IMPROVEMENTS_PLAN.md S05).
//
// The SDK at its default settings sends a CRC32 checksum with every upload. Over plain HTTP a Buffer body is signed
// and its checksum sent in a header; a stream body, and every body over HTTPS, is sent as aws-chunked with the
// checksum in a trailer (x-amz-content-sha256 STREAMING-UNSIGNED-PAYLOAD-TRAILER), a stream body inside HTTP
// Transfer-Encoding: chunked. This script uploads a Buffer, a stream, and a multipart lib-storage Upload, reads each
// object back byte for byte, and records the x-amz-content-sha256 values the SDK sent. With --expect-trailer it also
// requires that a trailer mode was used.
//
// Usage (versions are pinned by package-lock.json):
//   cd tests/aws-sdk-js && npm ci
//   node tests/aws-sdk-js/s3_trailers.mjs --endpoint https://127.0.0.1:9000 --expect-trailer
//
// Virtual-hosted addressing (S17), with a base domain of s3.localhost and no DNS for it:
//   node tests/aws-sdk-js/s3_trailers.mjs --endpoint https://s3.localhost:9000 --addressing virtual --resolve-loopback
//
// Keys come from PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default pepperx and pepperx). A private CA for the
// endpoint's certificate goes in NODE_EXTRA_CA_CERTS. Exits 0 when every check passes, 1 on a failure, 2 on bad
// arguments, and 3 when the SDK is not installed.

import { randomBytes, randomUUID } from "node:crypto";
import dns from "node:dns";
import http from "node:http";
import https from "node:https";
import process from "node:process";
import { Readable } from "node:stream";

let sdk;
let storage;
try {
  sdk = await import("@aws-sdk/client-s3");
  storage = await import("@aws-sdk/lib-storage");
} catch (e) {
  console.error("SKIP: @aws-sdk/client-s3 is not installed: cd tests/aws-sdk-js && npm ci (" + e.message + ")");
  process.exit(3);
}

const { S3Client, CreateBucketCommand, DeleteBucketCommand, PutObjectCommand, GetObjectCommand, DeleteObjectCommand } = sdk;

const args = { endpoint: "http://127.0.0.1:8001", region: "us-west-1", expectTrailer: false, addressing: "path", resolveLoopback: false };
const argv = process.argv.slice(2);
for (let i = 0; i < argv.length; i++) {
  if (argv[i] === "--endpoint" && i + 1 < argv.length) args.endpoint = argv[++i].replace(/\/+$/, "");
  else if (argv[i] === "--region" && i + 1 < argv.length) args.region = argv[++i];
  else if (argv[i] === "--expect-trailer") args.expectTrailer = true;
  else if (argv[i] === "--addressing" && i + 1 < argv.length && ["path", "virtual"].includes(argv[i + 1])) args.addressing = argv[++i];
  else if (argv[i] === "--resolve-loopback") args.resolveLoopback = true;
  else {
    console.error("Usage: node s3_trailers.mjs [--endpoint URL] [--region REGION] [--expect-trailer] [--addressing path|virtual] [--resolve-loopback]");
    process.exit(2);
  }
}

// S17: with --resolve-loopback, the endpoint's host and every {bucket}.{host} connect to 127.0.0.1 (a test resolver).
const base = new URL(args.endpoint).hostname.toLowerCase();
function lookup(hostname, options, callback) {
  if (typeof options === "function") { callback = options; options = {}; }
  const name = String(hostname).toLowerCase();
  if (name !== base && !name.endsWith("." + base)) return dns.lookup(hostname, options, callback);
  if (options && options.all) return callback(null, [{ address: "127.0.0.1", family: 4 }]);
  return callback(null, "127.0.0.1", 4);
}

const s3 = new S3Client({
  endpoint: args.endpoint,
  region: args.region,
  forcePathStyle: args.addressing === "path",
  ...(args.resolveLoopback ? { requestHandler: { httpAgent: new http.Agent({ lookup }), httpsAgent: new https.Agent({ lookup }) } } : {}),
  maxAttempts: 1,
  credentials: {
    accessKeyId: process.env.PEPPERX_S3_ACCESS_KEY || "pepperx",
    secretAccessKey: process.env.PEPPERX_S3_SECRET_KEY || "pepperx",
  },
});

const modes = [];
s3.middlewareStack.add((next) => async (input) => {
  const value = input.request && input.request.headers ? input.request.headers["x-amz-content-sha256"] : undefined;
  if (value !== undefined) modes.push(value);
  return next(input);
}, { step: "deserialize", name: "pepperxRecordPayloadMode" });

let passed = 0;
let failed = 0;

async function check(label, fn) {
  try {
    await fn();
    passed++;
    console.log("[PASS] " + label);
  } catch (e) {
    failed++;
    console.log("[FAIL] " + label);
    console.log("       " + (e.message || e.name || String(e)).split("\n")[0]);
  }
}

async function readBack(bucket, key, expected, put) {
  const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: key, ChecksumMode: "ENABLED" }));
  const bytes = Buffer.from(await got.Body.transformToByteArray());
  if (!bytes.equals(expected)) throw new Error("bytes differ: " + bytes.length + " read, " + expected.length + " sent");
  if (put) {
    // S10: the checksum the SDK sent (header or trailer) comes back from PutObject, and GetObject returns the same one,
    // which the SDK validated while reading the body.
    const name = ["ChecksumCRC32", "ChecksumCRC32C", "ChecksumCRC64NVME", "ChecksumSHA1", "ChecksumSHA256"].find((k) => put[k]);
    if (!name) throw new Error("no checksum in the PutObject response (S10)");
    if (got[name] !== put[name]) throw new Error(name + " on GetObject " + got[name] + " differs from PutObject's " + put[name]);
  }
}

const bucket = "jstr" + randomUUID().replaceAll("-", "").slice(0, 12);
const small = randomBytes(1024 * 1024 + 3);
const streamed = randomBytes(300000);
const big = randomBytes(12 * 1024 * 1024 + 5);

try {
  await s3.send(new CreateBucketCommand({ Bucket: bucket }));
  await check("PutObject with a Buffer at defaults round trip, its checksum returned and validated (S10)", async () => {
    const put = await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "small.bin", Body: small }));
    await readBack(bucket, "small.bin", small, put);
  });
  await check("PutObject with a stream Body at defaults round trip, its checksum returned and validated (S10)", async () => {
    const put = await s3.send(new PutObjectCommand({ Bucket: bucket, Key: "stream.bin", Body: Readable.from([streamed.subarray(0, 7), streamed.subarray(7)]), ContentLength: streamed.length }));
    await readBack(bucket, "stream.bin", streamed, put);
  });
  await check("lib-storage Upload at defaults (12 MiB, multipart) round trip", async () => {
    await new storage.Upload({ client: s3, params: { Bucket: bucket, Key: "big.bin", Body: big } }).done();
    await readBack(bucket, "big.bin", big);
  });
  if (args.expectTrailer) {
    await check("a STREAMING-...-TRAILER mode was sent", async () => {
      if (!modes.some((m) => m.startsWith("STREAMING-") && m.endsWith("-TRAILER"))) throw new Error("no trailer mode was sent: " + [...new Set(modes)].join(", "));
    });
  }
} finally {
  try {
    for (const key of ["small.bin", "stream.bin", "big.bin"]) await s3.send(new DeleteObjectCommand({ Bucket: bucket, Key: key }));
    await s3.send(new DeleteBucketCommand({ Bucket: bucket }));
  } catch (e) {
    console.log("cleanup: " + (e.message || e.name));
  }
}

console.log("x-amz-content-sha256 sent: " + [...new Set(modes.map((m) => (m.startsWith("STREAMING-") || m === "UNSIGNED-PAYLOAD" ? m : "<hex digest>")))].sort().join(", "));
console.log(passed + " passed, " + failed + " failed");
process.exit(failed === 0 ? 0 : 1);
