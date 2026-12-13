/**
 * Using PepperX's S3 surface from JavaScript with the AWS SDK (`@aws-sdk/client-s3`), against a node or through
 * PepperX.Warden: user metadata, content headers, and a SHA256 checksum; conditional writes as a lock and as compare
 * and swap; a conditional read; a presigned URL; and, when a PepperX REST client is configured, the same object read
 * through the PepperX SDK (one namespace).
 *
 * The AWS SDK packages are development dependencies of this repository; in your own project install
 * `@aws-sdk/client-s3` and `@aws-sdk/s3-request-presigner`. Then:
 *   node examples/s3.mjs        (or npm run example:s3)
 *
 * Configuration:
 *   PEPPERX_S3_URL         S3 endpoint, default http://127.0.0.1:8001
 *   PEPPERX_S3_ACCESS_KEY  access key (default PEPPERX_ACCESS_KEY; any value on an anonymous node)
 *   PEPPERX_S3_SECRET_KEY  secret key (default PEPPERX_SECRET_KEY; any value on an anonymous node)
 *   PEPPERX_S3_REGION      region, default us-west-1
 *   PEPPERX_S3_ADDRESSING  path (default) or virtual (bucket in the host name: needs S3.BaseDomains on the node, or
 *                          Warden's dataPlane.s3Protocol.baseDomains, and an endpoint on that domain)
 *   PEPPERX_URL            optional: a PepperX REST endpoint for the last step (build the SDK first with npm run
 *                          build); through Warden also set PEPPERX_ACCESS_KEY, PEPPERX_SECRET_KEY, and PEPPERX_TENANT
 */

import {
  CreateBucketCommand,
  DeleteBucketCommand,
  DeleteObjectCommand,
  GetObjectCommand,
  HeadObjectCommand,
  PutObjectCommand,
  S3Client,
} from '@aws-sdk/client-s3';
import { getSignedUrl } from '@aws-sdk/s3-request-presigner';
import { pathToFileURL } from 'node:url';

/** The HTTP status of an AWS SDK error, or undefined. */
function statusOf(error) {
  return error?.$metadata?.httpStatusCode;
}

/** Run `action` and return the HTTP status it failed with; throw if it succeeded or failed otherwise. */
async function expectStatus(status, action) {
  try {
    await action();
  } catch (error) {
    if (statusOf(error) === status) return status;
    throw error;
  }
  throw new Error(`Expected HTTP ${status}, but the request succeeded.`);
}

/**
 * Run the walkthrough and return what it observed.
 * @param {object} [options]
 * @param {string} [options.endpoint] S3 endpoint, for example `http://127.0.0.1:8001`.
 * @param {string} [options.accessKey] Access key (a Warden credential's through Warden; anything on an anonymous node).
 * @param {string} [options.secretKey] Secret key.
 * @param {string} [options.region] Region, default `us-west-1`.
 * @param {'path' | 'virtual'} [options.addressing] Path-style (default) or virtual-hosted addressing.
 * @param {string} [options.bucket] Bucket name; a unique one by default.
 * @param {object | null} [options.pepperx] A `PepperXClient` on the same namespace, for the last step; null to skip it.
 * @param {(line: string) => void} [options.log] Where to write the narration, default `console.log`.
 */
export async function runS3Example(options = {}) {
  const {
    endpoint = 'http://127.0.0.1:8001',
    accessKey = 'pepperx',
    secretKey = 'pepperx',
    region = 'us-west-1',
    addressing = 'path',
    bucket = `s3example${Math.random().toString(36).slice(2, 12)}`,
    pepperx = null,
    log = console.log,
  } = options;
  const step = (message) => log(`> ${message}`);
  const detail = (message) => log(`    ${message}`);
  const summary = { bucket, addressing };

  // 1. A client for PepperX S3: an endpoint, a region, and path-style addressing unless asked otherwise.
  const s3 = new S3Client({
    endpoint,
    region,
    forcePathStyle: addressing !== 'virtual',
    credentials: { accessKeyId: accessKey, secretAccessKey: secretKey },
  });
  const key = 'report.txt';
  const written = [];

  try {
    // 2. A bucket. Through Warden this provisions a container for the credential's tenant.
    step(`Create bucket ${bucket} (${addressing}-style, ${endpoint})`);
    await s3.send(new CreateBucketCommand({ Bucket: bucket }));

    // 3. User metadata, content headers, and a SHA256 checksum that PepperX verifies and stores.
    step('PutObject with user metadata, Content-Disposition, Cache-Control, and a SHA256 checksum');
    const put = await s3.send(
      new PutObjectCommand({
        Bucket: bucket,
        Key: key,
        Body: 'quarterly numbers',
        ContentType: 'text/plain',
        Metadata: { owner: 'ada', project: 's24' },
        ContentDisposition: 'attachment; filename="report.txt"',
        CacheControl: 'max-age=3600',
        ChecksumAlgorithm: 'SHA256',
      }),
    );
    written.push(key);
    detail(`ETag ${put.ETag}, SHA256 ${put.ChecksumSHA256}`);

    const head = await s3.send(new HeadObjectCommand({ Bucket: bucket, Key: key, ChecksumMode: 'ENABLED' }));
    detail(`HeadObject: metadata ${JSON.stringify(head.Metadata)}, ${head.ContentDisposition}, ${head.CacheControl}`);
    detail(`HeadObject: ChecksumSHA256 ${head.ChecksumSHA256}`);
    summary.metadata = head.Metadata;
    summary.contentDisposition = head.ContentDisposition;
    summary.cacheControl = head.CacheControl;
    summary.checksumSha256 = head.ChecksumSHA256;

    // With ChecksumMode ENABLED the AWS SDK checks the returned checksum against the bytes it reads.
    const got = await s3.send(new GetObjectCommand({ Bucket: bucket, Key: key, ChecksumMode: 'ENABLED' }));
    summary.body = await got.Body.transformToString();
    detail(`GetObject (checksum validated): "${summary.body}"`);

    // 4. Conditional writes. If-None-Match: * creates only, so it works as a lock.
    step('A lock: PutObject with IfNoneMatch "*"');
    const lock = await s3.send(new PutObjectCommand({ Bucket: bucket, Key: 'lock', Body: 'held by worker-1', IfNoneMatch: '*' }));
    written.push('lock');
    // No ChecksumAlgorithm here: the AWS SDK adds a CRC32 checksum by default, which PepperX verifies and stores.
    summary.defaultChecksumCrc32 = lock.ChecksumCRC32;
    detail(`lock taken (default checksum CRC32 ${lock.ChecksumCRC32})`);
    summary.lockRefusedStatus = await expectStatus(412, () =>
      s3.send(new PutObjectCommand({ Bucket: bucket, Key: 'lock', Body: 'held by worker-2', IfNoneMatch: '*' })),
    );
    detail('the second taker gets 412 PreconditionFailed: the lock is held');

    // Compare and swap: renew the lock only if it is still the version we read.
    step('Compare and swap: PutObject with IfMatch the ETag we read');
    const stale = (await s3.send(new HeadObjectCommand({ Bucket: bucket, Key: 'lock' }))).ETag;
    const swapped = await s3.send(new PutObjectCommand({ Bucket: bucket, Key: 'lock', Body: 'renewed by worker-1', IfMatch: stale }));
    detail(`swapped: new ETag ${swapped.ETag}`);
    summary.casRefusedStatus = await expectStatus(412, () =>
      s3.send(new PutObjectCommand({ Bucket: bucket, Key: 'lock', Body: 'taken by worker-2', IfMatch: stale })),
    );
    detail('the same stale ETag again gets 412: someone changed it first');

    // 5. A conditional read: the AWS SDK raises an error with status 304, which means "not modified".
    step('Conditional read: GetObject with IfNoneMatch the current ETag');
    try {
      await s3.send(new GetObjectCommand({ Bucket: bucket, Key: key, IfNoneMatch: head.ETag }));
      summary.notModified = false;
    } catch (error) {
      if (statusOf(error) !== 304) throw error;
      summary.notModified = true;
      detail('304: not modified, keep the cached copy');
    }

    // 6. A presigned GET URL (SigV4), fetched with plain fetch and no credentials.
    step('Presigned GET URL');
    const url = await getSignedUrl(s3, new GetObjectCommand({ Bucket: bucket, Key: key }), { expiresIn: 300 });
    const response = await fetch(url);
    summary.presignedStatus = response.status;
    summary.presignedBody = await response.text();
    detail(`${response.status}: "${summary.presignedBody}"`);

    // 7. One namespace: the S3-written object read with the PepperX SDK's REST client.
    if (pepperx) {
      step('Read the same object with the PepperX REST client');
      const metadata = await pepperx.readObjectMetadata(bucket, key);
      summary.pepperx = {
        userMetadata: metadata?.userMetadata ?? null,
        contentDisposition: metadata?.contentDisposition ?? null,
        checksumAlgorithm: metadata?.checksumAlgorithm ?? null,
        checksumValue: metadata?.checksumValue ?? null,
      };
      detail(`userMetadata ${JSON.stringify(summary.pepperx.userMetadata)}, contentDisposition ${summary.pepperx.contentDisposition}`);
      detail(`checksum ${summary.pepperx.checksumAlgorithm} ${summary.pepperx.checksumValue}`);
    } else {
      step('No PepperX REST client configured: skipping the one-namespace step');
      summary.pepperx = null;
    }
    return summary;
  } finally {
    // 8. Clean up.
    for (const name of written) await s3.send(new DeleteObjectCommand({ Bucket: bucket, Key: name })).catch(() => undefined);
    await s3.send(new DeleteBucketCommand({ Bucket: bucket })).catch(() => undefined);
    s3.destroy();
  }
}

/** A PepperX REST client from PEPPERX_URL (and Warden credentials, when set), or null. */
async function pepperxFromEnvironment() {
  const url = process.env.PEPPERX_URL;
  if (!url) return null;
  const { PepperXClient } = await import('../dist/index.js');
  const accessKey = process.env.PEPPERX_ACCESS_KEY;
  const secretKey = process.env.PEPPERX_SECRET_KEY;
  const tenantId = process.env.PEPPERX_TENANT;
  const auth = accessKey && secretKey ? { accessKey, secretKey, ...(tenantId ? { tenantId } : {}) } : undefined;
  return new PepperXClient(url, auth ? { auth } : {});
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const env = (name) => process.env[name] || undefined;
  runS3Example({
    endpoint: env('PEPPERX_S3_URL') ?? 'http://127.0.0.1:8001',
    accessKey: env('PEPPERX_S3_ACCESS_KEY') ?? env('PEPPERX_ACCESS_KEY') ?? 'pepperx',
    secretKey: env('PEPPERX_S3_SECRET_KEY') ?? env('PEPPERX_SECRET_KEY') ?? 'pepperx',
    region: env('PEPPERX_S3_REGION') ?? 'us-west-1',
    addressing: env('PEPPERX_S3_ADDRESSING') === 'virtual' ? 'virtual' : 'path',
    pepperx: await pepperxFromEnvironment(),
  }).catch((error) => {
    console.error(error);
    process.exitCode = 1;
  });
}
