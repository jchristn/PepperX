/**
 * S3 through Warden (S22): endpoints, copy-paste client snippets, documentation links, and the S3 names the audit and
 * request history filters offer. Pure functions, so the Connect page, the tenant and credential dialogs, and the tests
 * share one source.
 *
 * A client reaches S3 through Warden's S3 listener (`s3Url` in `config.json`, port 8001 by default) with a Warden
 * credential: the access key and its secret. Path-style (`{endpoint}/{bucket}/{key}`) always works. Virtual-hosted
 * style (`{bucket}.{base domain}`) works once a base domain is set: a shared one in `dataPlane.s3Protocol.baseDomains`
 * (Settings) or the tenant's own `s3BaseDomain` (Tenants), with a wildcard DNS name pointing at Warden.
 */

/** Warden's default S3 signing region (`dataPlane.s3Protocol.regions`). */
export const DEFAULT_REGION = 'us-west-1';

/** Placeholders shown until the caller types real names. */
export const SAMPLE_BUCKET = 'my-bucket';
export const SAMPLE_KEY = 'reports/2026/summary.csv';

/** The snippet languages, in the order the Connect page shows them. */
export const S3_CLIENTS = ['awsCli', 'boto3', 'jsV3', 'dotnet'];

/** The snippet topics: everyday reads and writes, a presigned URL, and a presigned POST (browser form upload). */
export const S3_TOPICS = ['basics', 'presignedUrl', 'presignedPost'];

/** Anchors in `docs/S3_API.md` the dashboard links to. */
export const S3_DOC_ANCHORS = Object.freeze({
  connecting: 'connecting',
  virtualHosted: 'virtual-hosted-style-addressing',
  presigned: 'presigned-urls',
  postUploads: 'browser-based-post-uploads',
  chunkSignatures: 'chunk-and-trailer-signatures',
  throughWarden: 'through-warden',
  errors: 'errors',
});

/** A link to a section of `docs/S3_API.md` in the repository (`repositoryUrl` from `config.json`). */
export function s3DocsUrl(repositoryUrl, anchor) {
  const base = String(repositoryUrl || 'https://github.com/jchristn/PepperX').replace(/\/+$/, '');
  return `${base}/blob/main/docs/S3_API.md${anchor ? `#${anchor}` : ''}`;
}

/** Lowercase, no leading `*.`, no trailing dot: how Warden stores a base domain. Empty for nothing usable. */
export function normalizeDomain(value) {
  let domain = String(value ?? '').trim().toLowerCase();
  if (domain.startsWith('*.')) domain = domain.slice(2);
  while (domain.endsWith('.')) domain = domain.slice(0, -1);
  return domain;
}

/**
 * Whether a base domain is one Warden accepts: a host name with at least one dot, labels of letters, digits, and
 * hyphens (1 to 63 characters, no leading or trailing hyphen), no scheme, port, or path. The server decides; this is
 * for the form's hint.
 */
export function isValidDomain(value) {
  const domain = normalizeDomain(value);
  if (!domain || domain.length > 253 || !domain.includes('.')) return false;
  return domain.split('.').every((label) => /^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$/.test(label));
}

/** Parse the S3 listener URL; falls back to `http://127.0.0.1:8001`. */
function parseEndpoint(s3Url) {
  try {
    const url = new URL(s3Url || 'http://127.0.0.1:8001');
    return { protocol: url.protocol, hostname: url.hostname, port: url.port };
  } catch {
    return { protocol: 'http:', hostname: '127.0.0.1', port: '8001' };
  }
}

/** `http://host:port` with the listener's scheme and port and another host. */
function withHost(s3Url, host) {
  const { protocol, port } = parseEndpoint(s3Url);
  return `${protocol}//${host}${port ? `:${port}` : ''}`;
}

/** The endpoint a client is configured with: the listener for path-style, the base domain for virtual-hosted style. */
export function clientEndpoint(s3Url, style, baseDomain) {
  const domain = normalizeDomain(baseDomain);
  if (style === 'virtual' && domain) return withHost(s3Url, domain);
  const { protocol, hostname, port } = parseEndpoint(s3Url);
  return `${protocol}//${hostname}${port ? `:${port}` : ''}`;
}

/** The virtual-hosted endpoint of one bucket: `http://{bucket}.{domain}:8001`, or null without a domain. */
export function virtualHostEndpoint(s3Url, baseDomain, bucket = SAMPLE_BUCKET) {
  const domain = normalizeDomain(baseDomain);
  if (!domain) return null;
  return withHost(s3Url, `${bucket || SAMPLE_BUCKET}.${domain}`);
}

/** The URL of one object in either style. */
export function objectUrl(s3Url, style, baseDomain, bucket, key) {
  const path = String(key || SAMPLE_KEY).split('/').map(encodeURIComponent).join('/');
  if (style === 'virtual' && normalizeDomain(baseDomain)) return `${virtualHostEndpoint(s3Url, baseDomain, bucket)}/${path}`;
  return `${clientEndpoint(s3Url, 'path')}/${bucket || SAMPLE_BUCKET}/${path}`;
}

const quote = (value) => JSON.stringify(String(value));

/**
 * Client snippets for one set of connection details. The secret never appears: every snippet reads it from the
 * `AWS_SECRET_ACCESS_KEY` environment variable, the name every AWS SDK and the CLI use.
 *
 * @param {object} options
 * @param {string} options.s3Url Warden's S3 listener as the browser sees it.
 * @param {'path'|'virtual'} [options.style] Addressing style (virtual needs `baseDomain`).
 * @param {string} [options.baseDomain] A shared base domain or the tenant's `s3BaseDomain`.
 * @param {string} [options.region]
 * @param {string} [options.accessKey]
 * @param {string} [options.bucket]
 * @param {string} [options.key]
 * @returns {Record<string, Record<string, string>>} `snippets[client][topic]`.
 */
export function s3Snippets({ s3Url, style = 'path', baseDomain = '', region = DEFAULT_REGION, accessKey = '', bucket = SAMPLE_BUCKET, key = SAMPLE_KEY } = {}) {
  const virtual = style === 'virtual' && Boolean(normalizeDomain(baseDomain));
  const endpoint = clientEndpoint(s3Url, virtual ? 'virtual' : 'path', baseDomain);
  const access = accessKey || 'YOUR_ACCESS_KEY';
  const signingRegion = region || DEFAULT_REGION;
  const b = bucket || SAMPLE_BUCKET;
  const k = key || SAMPLE_KEY;
  const prefix = k.includes('/') ? `${k.slice(0, k.lastIndexOf('/') + 1)}` : '';

  const cliEnv = [
    `export AWS_ACCESS_KEY_ID=${access}`,
    'export AWS_SECRET_ACCESS_KEY=...   # shown once when the credential was created or rotated',
    `export AWS_DEFAULT_REGION=${signingRegion}`,
    ...(virtual ? ['aws configure set default.s3.addressing_style virtual'] : []),
  ].join('\n');
  const cli = `aws --endpoint-url ${endpoint}`;

  const botoClient = [
    'import os',
    'import boto3',
    'from botocore.config import Config',
    '',
    's3 = boto3.client(',
    '    "s3",',
    `    endpoint_url=${quote(endpoint)},`,
    `    region_name=${quote(signingRegion)},`,
    `    aws_access_key_id=${quote(access)},`,
    '    aws_secret_access_key=os.environ["AWS_SECRET_ACCESS_KEY"],',
    `    config=Config(s3={"addressing_style": ${quote(virtual ? 'virtual' : 'path')}}),`,
    ')',
  ].join('\n');

  const jsClient = (imports) =>
    [
      `import { S3Client, ${imports} } from '@aws-sdk/client-s3';`,
      '',
      'const s3 = new S3Client({',
      `  endpoint: '${endpoint}',`,
      `  region: '${signingRegion}',`,
      `  forcePathStyle: ${virtual ? 'false' : 'true'},`,
      `  credentials: { accessKeyId: '${access}', secretAccessKey: process.env.AWS_SECRET_ACCESS_KEY },`,
      '});',
    ].join('\n');

  const dotnetClient = [
    'using Amazon.S3;',
    'using Amazon.S3.Model;',
    '',
    'AmazonS3Config config = new AmazonS3Config',
    '{',
    `    ServiceURL = ${quote(endpoint)},`,
    `    ForcePathStyle = ${virtual ? 'false' : 'true'},`,
    `    AuthenticationRegion = ${quote(signingRegion)}`,
    '};',
    '',
    `using AmazonS3Client s3 = new AmazonS3Client(${quote(access)}, Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY"), config);`,
  ].join('\n');

  return {
    awsCli: {
      basics: [
        cliEnv,
        '',
        `${cli} s3 cp ./summary.csv s3://${b}/${k}`,
        `${cli} s3 ls s3://${b}/${prefix}`,
        `${cli} s3 cp s3://${b}/${k} ./downloaded.csv`,
      ].join('\n'),
      presignedUrl: [cliEnv, '', `# A GET link that works for 10 minutes, no credentials needed to use it.`, `${cli} s3 presign s3://${b}/${k} --expires-in 600`].join('\n'),
      presignedPost: [
        '# The AWS CLI has no presigned POST; sign the form with an SDK (see boto3 or JavaScript v3).',
        '# The form posts to:',
        `#   ${virtual ? virtualHostEndpoint(s3Url, baseDomain, b) : `${endpoint}/${b}`}`,
      ].join('\n'),
    },
    boto3: {
      basics: [
        botoClient,
        '',
        `s3.put_object(Bucket=${quote(b)}, Key=${quote(k)}, Body=b"id,total\\n1,42\\n", ContentType="text/csv")`,
        `print(s3.get_object(Bucket=${quote(b)}, Key=${quote(k)})["Body"].read())`,
        `for item in s3.list_objects_v2(Bucket=${quote(b)}, Prefix=${quote(prefix)}).get("Contents", []):`,
        '    print(item["Key"], item["Size"])',
      ].join('\n'),
      presignedUrl: [
        botoClient,
        '',
        `url = s3.generate_presigned_url("get_object", Params={"Bucket": ${quote(b)}, "Key": ${quote(k)}}, ExpiresIn=600)`,
        'print(url)',
      ].join('\n'),
      presignedPost: [
        botoClient,
        '',
        'post = s3.generate_presigned_post(',
        `    ${quote(b)},`,
        `    ${quote(`${prefix}\${filename}`)},`,
        `    Conditions=[["starts-with", "$key", ${quote(prefix)}], ["content-length-range", 1, 10485760]],`,
        '    ExpiresIn=600,',
        ')',
        '# post["url"] and post["fields"] go into the page\'s <form>, with <input type="file" name="file"> last.',
        'print(post)',
      ].join('\n'),
    },
    jsV3: {
      basics: [
        jsClient('GetObjectCommand, ListObjectsV2Command, PutObjectCommand'),
        '',
        `await s3.send(new PutObjectCommand({ Bucket: '${b}', Key: '${k}', Body: 'id,total\\n1,42\\n', ContentType: 'text/csv' }));`,
        `const object = await s3.send(new GetObjectCommand({ Bucket: '${b}', Key: '${k}' }));`,
        'console.log(await object.Body.transformToString());',
        `const listing = await s3.send(new ListObjectsV2Command({ Bucket: '${b}', Prefix: '${prefix}' }));`,
        'console.log(listing.Contents?.map((item) => item.Key));',
      ].join('\n'),
      presignedUrl: [
        "import { getSignedUrl } from '@aws-sdk/s3-request-presigner';",
        jsClient('GetObjectCommand'),
        '',
        `const url = await getSignedUrl(s3, new GetObjectCommand({ Bucket: '${b}', Key: '${k}' }), { expiresIn: 600 });`,
        'console.log(url);',
      ].join('\n'),
      presignedPost: [
        "import { createPresignedPost } from '@aws-sdk/s3-presigned-post';",
        jsClient('HeadBucketCommand'),
        '',
        'const { url, fields } = await createPresignedPost(s3, {',
        `  Bucket: '${b}',`,
        `  Key: '${prefix}\${filename}',`,
        `  Conditions: [['starts-with', '$key', '${prefix}'], ['content-length-range', 1, 10485760]],`,
        '  Expires: 600,',
        '});',
        '// url and fields go into the page\'s <form>, with <input type="file" name="file"> last.',
        'console.log(url, fields);',
      ].join('\n'),
    },
    dotnet: {
      basics: [
        dotnetClient,
        '',
        `await s3.PutObjectAsync(new PutObjectRequest { BucketName = ${quote(b)}, Key = ${quote(k)}, ContentBody = "id,total\\n1,42\\n", ContentType = "text/csv" });`,
        `using GetObjectResponse response = await s3.GetObjectAsync(${quote(b)}, ${quote(k)});`,
        `ListObjectsV2Response listing = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = ${quote(b)}, Prefix = ${quote(prefix)} });`,
      ].join('\n'),
      presignedUrl: [
        dotnetClient,
        '',
        'string url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest',
        '{',
        `    BucketName = ${quote(b)},`,
        `    Key = ${quote(k)},`,
        '    Verb = HttpVerb.GET,',
        '    Expires = DateTime.UtcNow.AddMinutes(10),',
        `    Protocol = ${endpoint.startsWith('https:') ? 'Protocol.HTTPS' : 'Protocol.HTTP'}`,
        '});',
      ].join('\n'),
      presignedPost: [
        dotnetClient,
        '',
        'CreatePresignedPostResponse post = await s3.CreatePresignedPostAsync(new CreatePresignedPostRequest',
        '{',
        `    BucketName = ${quote(b)},`,
        `    Key = ${quote(`${prefix}\${filename}`)},`,
        '    Expires = DateTime.UtcNow.AddMinutes(10),',
        `    Conditions = { S3PostCondition.StartsWith("key", ${quote(prefix)}), S3PostCondition.ContentLengthRange(1, 10485760) }`,
        '});',
        '// post.Url and post.Fields go into the page\'s <form>, with <input type="file" name="file"> last.',
      ].join('\n'),
    },
  };
}

/**
 * The request types an S3 request is audited under (`OperationScopeMap.BuildS3`): the logical operation shared with
 * REST, WebSockets, and MCP, so one filter finds a denial whatever the protocol. `operations` lists the S3 names.
 */
export const S3_REQUEST_TYPES = Object.freeze([
  { value: 'ContainerList', operations: ['ListBuckets'] },
  { value: 'ContainerCreate', operations: ['CreateBucket'] },
  { value: 'ContainerExists', operations: ['HeadBucket'] },
  { value: 'ContainerRead', operations: ['GetBucketLocation', 'GetBucketTagging'] },
  { value: 'ContainerDelete', operations: ['DeleteBucket'] },
  { value: 'ContainerUpdateTags', operations: ['PutBucketTagging', 'DeleteBucketTagging'] },
  { value: 'ContainerVersioningRead', operations: ['GetBucketVersioning'] },
  { value: 'ContainerVersioningUpdate', operations: ['PutBucketVersioning'] },
  { value: 'ContainerRetentionRead', operations: ['GetBucketLifecycleConfiguration'] },
  { value: 'ContainerRetentionUpdate', operations: ['PutBucketLifecycleConfiguration', 'DeleteBucketLifecycle'] },
  { value: 'ContainerAclRead', operations: ['GetBucketAcl'] },
  { value: 'ContainerAclUpdate', operations: ['PutBucketAcl'] },
  { value: 'ContainerOwnershipRead', operations: ['GetBucketOwnershipControls'] },
  { value: 'ContainerOwnershipUpdate', operations: ['PutBucketOwnershipControls'] },
  { value: 'ObjectList', operations: ['ListObjects', 'ListObjectsV2'] },
  { value: 'ObjectVersionList', operations: ['ListObjectVersions'] },
  { value: 'ObjectWrite', operations: ['PutObject', 'PostObject'] },
  { value: 'ObjectCopy', operations: ['CopyObject'] },
  { value: 'ObjectRead', operations: ['GetObject'] },
  { value: 'ObjectExists', operations: ['HeadObject'] },
  { value: 'ObjectDelete', operations: ['DeleteObject', 'DeleteObjects'] },
  { value: 'ObjectVersionDelete', operations: ['DeleteObject?versionId', 'DeleteObjects (with a version)'] },
  { value: 'ObjectReadMetadata', operations: ['GetObjectTagging'] },
  { value: 'ObjectUpdateMetadata', operations: ['PutObjectTagging', 'DeleteObjectTagging'] },
  { value: 'ObjectAclRead', operations: ['GetObjectAcl'] },
  { value: 'ObjectAclUpdate', operations: ['PutObjectAcl'] },
  { value: 'MultipartInitiate', operations: ['CreateMultipartUpload'] },
  { value: 'MultipartUploadPart', operations: ['UploadPart'] },
  { value: 'MultipartUploadPartCopy', operations: ['UploadPartCopy'] },
  { value: 'MultipartComplete', operations: ['CompleteMultipartUpload'] },
  { value: 'MultipartAbort', operations: ['AbortMultipartUpload'] },
  { value: 'MultipartListParts', operations: ['ListParts'] },
  { value: 'MultipartList', operations: ['ListMultipartUploads'] },
]);

/**
 * Status codes and the S3 error codes that come with them (`docs/S3_API.md`, Errors, and the items of
 * `S3_IMPROVEMENTS_PLAN.md`), for the status filters. A status filter matches the code; the names say which errors
 * produce it.
 */
export const S3_STATUS_CODES = Object.freeze([
  { code: 304, errors: ['NotModified'] },
  { code: 400, errors: ['BadDigest', 'InvalidDigest', 'InvalidArgument', 'InvalidRequest', 'XAmzContentSHA256Mismatch', 'IncompleteBody', 'MalformedTrailerError', 'MetadataTooLarge', 'EntityTooLarge', 'EntityTooSmall', 'InvalidPolicyDocument', 'AccessControlListNotSupported', 'InvalidStorageClass'] },
  { code: 403, errors: ['AccessDenied', 'SignatureDoesNotMatch', 'RequestTimeTooSkewed', 'AccessForbidden'] },
  { code: 404, errors: ['NoSuchBucket', 'NoSuchKey', 'NoSuchVersion', 'NoSuchUpload'] },
  { code: 405, errors: ['MethodNotAllowed'] },
  { code: 409, errors: ['ConditionalRequestConflict', 'BucketNotEmpty'] },
  { code: 412, errors: ['PreconditionFailed'] },
  { code: 416, errors: ['InvalidRange', 'InvalidPartNumber'] },
  { code: 501, errors: ['NotImplemented'] },
  { code: 503, errors: ['SlowDown'] },
]);

/** `403: AccessDenied, SignatureDoesNotMatch, ...`, the label of a status option. */
export function statusLabel(entry) {
  return `${entry.code}: ${entry.errors.join(', ')}`;
}

/** `ObjectWrite (PutObject, PostObject)`, the label of a request type option. */
export function requestTypeLabel(entry) {
  return `${entry.value} (${entry.operations.join(', ')})`;
}
