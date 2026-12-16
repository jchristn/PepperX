// Presigned PutObject and CopyObject URLs made by @aws-sdk/s3-request-presigner, which moves x-amz-* headers into the
// query. Usage: node s3_presigned_headers.mjs <endpoint> <accessKey> <secretKey> [region]
import assert from "node:assert/strict";
import {
  CopyObjectCommand, CreateBucketCommand, DeleteBucketCommand, DeleteObjectCommand, GetObjectTaggingCommand,
  HeadObjectCommand, PutObjectCommand, S3Client,
} from "@aws-sdk/client-s3";
import { getSignedUrl } from "@aws-sdk/s3-request-presigner";

const [endpoint, accessKeyId, secretAccessKey, region = "us-west-1"] = process.argv.slice(2);
const base = { endpoint, region, forcePathStyle: true, credentials: { accessKeyId, secretAccessKey } };
const s3 = new S3Client({ ...base, requestChecksumCalculation: "WHEN_REQUIRED" });
const Bucket = "presigned-headers-" + Date.now();
const body = "hello from a browser";

async function put(client, command, payload) {
  const url = await getSignedUrl(client, command, { expiresIn: 300 });
  const response = await fetch(url, { method: "PUT", body: payload });
  return { status: response.status, text: await response.text(), url };
}

await s3.send(new CreateBucketCommand({ Bucket }));
try {
  let r = await put(s3, new PutObjectCommand({ Bucket, Key: "a", Metadata: { owner: "ada" }, Tagging: "team=a" }), body);
  assert.ok(/x-amz-meta-owner=ada/.test(r.url), "the presigner puts metadata in the query: " + r.url);
  assert.equal(r.status, 200, r.text);
  assert.equal((await s3.send(new HeadObjectCommand({ Bucket, Key: "a" }))).Metadata.owner, "ada");
  assert.equal((await s3.send(new GetObjectTaggingCommand({ Bucket, Key: "a" }))).TagSet.length, 1);

  r = await put(s3, new CopyObjectCommand({ Bucket, Key: "b", CopySource: Bucket + "/a" }));
  assert.equal(r.status, 200, r.text);
  assert.equal((await s3.send(new HeadObjectCommand({ Bucket, Key: "b" }))).ContentLength, body.length);

  // The SDK's default adds the CRC32 of an empty body, which the upload does not match.
  r = await put(new S3Client(base), new PutObjectCommand({ Bucket, Key: "c" }), body);
  assert.ok(/x-amz-checksum-crc32=AAAAAA/.test(r.url), r.url);
  assert.equal(r.status, 400, r.text);
  assert.match(r.text, /<Code>BadDigest<\/Code>/);
} finally {
  for (const Key of ["a", "b", "c"]) await s3.send(new DeleteObjectCommand({ Bucket, Key }));
  await s3.send(new DeleteBucketCommand({ Bucket }));
}

console.log("ok");
