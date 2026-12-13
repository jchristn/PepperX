#!/usr/bin/env node
// AWS SDK for JavaScript v3 browser-based POST upload check for PepperX (S3_IMPROVEMENTS_PLAN.md S20).
//
// Builds a form with @aws-sdk/s3-presigned-post createPresignedPost (a key prefix with ${filename}, a size range, a
// Content-Type field) and posts it with fetch and FormData, as a page does: 204 and the file stored, 201 with a
// PostResponse, a file over the size range refused with 400 EntityTooLarge, and a key outside the prefix with 403
// AccessDenied. Every stored object is read back byte for byte.
//
// Usage (versions are pinned by package-lock.json):
//   cd tests/aws-sdk-js && npm ci
//   node tests/aws-sdk-js/s3_post_upload.mjs --endpoint http://127.0.0.1:8001
//
// Keys come from PEPPERX_S3_ACCESS_KEY and PEPPERX_S3_SECRET_KEY (default pepperx and pepperx). Exits 0 when every check
// passes, 1 on a failure, 2 on bad arguments, and 3 when the SDK is not installed.

import { randomBytes, randomUUID } from "node:crypto";
import process from "node:process";

let sdk;
let presigner;
try {
  sdk = await import("@aws-sdk/client-s3");
  presigner = await import("@aws-sdk/s3-presigned-post");
} catch (e) {
  console.error("SKIP: @aws-sdk/client-s3 or @aws-sdk/s3-presigned-post is not installed: cd tests/aws-sdk-js && npm ci (" + e.message + ")");
  process.exit(3);
}

const { S3Client, CreateBucketCommand, DeleteBucketCommand, GetObjectCommand, DeleteObjectCommand, ListObjectsV2Command } = sdk;
const { createPresignedPost } = presigner;

const args = { endpoint: "http://127.0.0.1:8001", region: "us-west-1" };
const argv = process.argv.slice(2);
for (let i = 0; i < argv.length; i++) {
  if (argv[i] === "--endpoint" && i + 1 < argv.length) args.endpoint = argv[++i].replace(/\/+$/, "");
  else if (argv[i] === "--region" && i + 1 < argv.length) args.region = argv[++i];
  else {
    console.error("Usage: node s3_post_upload.mjs [--endpoint URL] [--region REGION]");
    process.exit(2);
  }
}

const s3 = new S3Client({
  endpoint: args.endpoint,
  region: args.region,
  forcePathStyle: true,
  maxAttempts: 1,
  credentials: {
    accessKeyId: process.env.PEPPERX_S3_ACCESS_KEY || "pepperx",
    secretAccessKey: process.env.PEPPERX_S3_SECRET_KEY || "pepperx"
  }
});

const bucket = "jspost" + randomUUID().replace(/-/g, "").slice(0, 12);
const stored = [];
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
    console.log("       " + String(e && e.message ? e.message : e).split("\n")[0]);
  }
}

async function presign(status) {
  const Fields = { "Content-Type": "text/plain" };
  const Conditions = [["starts-with", "$key", "uploads/"], ["content-length-range", 1, 1024], { "Content-Type": "text/plain" }];
  if (status) {
    Fields.success_action_status = status;
    Conditions.push({ success_action_status: status });
  }
  return createPresignedPost(s3, { Bucket: bucket, Key: "uploads/${filename}", Fields, Conditions, Expires: 600 });
}

async function post(form, fields, name, data) {
  const body = new FormData();
  for (const [k, v] of Object.entries(fields)) body.append(k, v);
  body.append("file", new Blob([data]), name);
  const reply = await fetch(form.url, { method: "POST", body, redirect: "manual" });
  return { status: reply.status, text: await reply.text() };
}

async function read(key) {
  const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: key }));
  return { bytes: Buffer.from(await got.Body.transformToByteArray()), contentType: got.ContentType };
}

try {
  await s3.send(new CreateBucketCommand({ Bucket: bucket }));

  await check("createPresignedPost: a SigV4 form, 204, and the file stored with its Content-Type", async () => {
    const form = await presign();
    if (!form.fields["X-Amz-Signature"] && !form.fields["x-amz-signature"]) throw new Error("no SigV4 signature field: " + Object.keys(form.fields).join(", "));
    const data = Buffer.from("posted with the JavaScript SDK");
    const r = await post(form, form.fields, "js.txt", data);
    if (r.status !== 204) throw new Error("expected 204, got " + r.status + ": " + r.text);
    stored.push("uploads/js.txt");
    const got = await read("uploads/js.txt");
    if (!got.bytes.equals(data)) throw new Error("bytes differ");
    if (got.contentType !== "text/plain") throw new Error("ContentType " + got.contentType);
  });

  await check("success_action_status 201 answers with a PostResponse naming the key", async () => {
    const form = await presign("201");
    const r = await post(form, form.fields, "created.txt", Buffer.from("created"));
    stored.push("uploads/created.txt");
    if (r.status !== 201 || !r.text.includes("<PostResponse") || !r.text.includes("<Key>uploads/created.txt</Key>")) throw new Error("expected 201 with a PostResponse, got " + r.status + ": " + r.text);
  });

  await check("a file over content-length-range is 400 EntityTooLarge", async () => {
    const form = await presign();
    const r = await post(form, form.fields, "big.txt", randomBytes(2048));
    if (r.status !== 400 || !r.text.includes("<Code>EntityTooLarge</Code>")) throw new Error("expected 400 EntityTooLarge, got " + r.status + ": " + r.text);
  });

  await check("a key outside the policy's prefix is 403 AccessDenied", async () => {
    const form = await presign();
    const fields = { ...form.fields, key: "elsewhere/${filename}" };
    const r = await post(form, fields, "x.txt", Buffer.from("x"));
    if (r.status !== 403 || !r.text.includes("<Code>AccessDenied</Code>")) throw new Error("expected 403 AccessDenied, got " + r.status + ": " + r.text);
  });

  await check("the refused forms stored nothing", async () => {
    const listed = await s3.send(new ListObjectsV2Command({ Bucket: bucket }));
    const keys = (listed.Contents || []).map((o) => o.Key).sort();
    if (keys.join(",") !== stored.slice().sort().join(",")) throw new Error("stored " + keys.join(", ") + "; expected " + stored.join(", "));
  });
} finally {
  try {
    const listed = await s3.send(new ListObjectsV2Command({ Bucket: bucket }));
    for (const o of listed.Contents || []) await s3.send(new DeleteObjectCommand({ Bucket: bucket, Key: o.Key }));
    await s3.send(new DeleteBucketCommand({ Bucket: bucket }));
  } catch (e) {
    console.log("cleanup: " + e.message);
  }
}

console.log(passed + " passed, " + failed + " failed");
process.exit(failed === 0 ? 0 : 1);
