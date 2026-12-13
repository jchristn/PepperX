/**
 * S3 client snippets for the Connect page (S3_IMPROVEMENTS_PLAN.md S23.5, S17.6): the AWS CLI, boto3, the AWS SDK for
 * JavaScript v3, and AWSSDK.S3, each configured for this node (virtual-hosted when `S3.BaseDomains` is set, path-style
 * otherwise), with the node's checksum default, user metadata and content headers on upload, a validated download,
 * and a presigned download with a file name.
 *
 * Pure so the exact text is testable; the view fills in the node's S3 listener, region, and settings.
 */

/** The S3 snippet languages, in tab order. */
export const S3_SNIPPET_LANGUAGES = ['awsCli', 'boto3', 'jsV3', 'dotnet'];

/** The S3 snippet topics, in order. */
export const S3_SNIPPET_TOPICS = ['configure', 'upload', 'download', 'presign'];

function shellQuote(text) {
  const value = String(text);
  return /^[A-Za-z0-9._/:=,@-]+$/.test(value) ? value : `'${value.replace(/'/g, "'\\''")}'`;
}

function pyString(text) {
  return JSON.stringify(String(text));
}

function jsString(text) {
  return `'${String(text).replace(/\\/g, '\\\\').replace(/'/g, "\\'")}'`;
}

function csString(text) {
  return JSON.stringify(String(text));
}

/**
 * Where an S3 client should point: `{ endpoint, virtualHosted, baseDomain }`. With base domains configured (S17) the
 * endpoint is the first base domain, on the listener's scheme and port, and clients use virtual-hosted addressing;
 * otherwise it is the node's S3 listener, path-style.
 */
export function s3Endpoint({ s3Url = 'http://localhost:8001', baseDomains = [] } = {}) {
  const base = String(s3Url).replace(/\/+$/, '');
  const domain = (baseDomains ?? []).find(Boolean);
  if (!domain) return { endpoint: base, virtualHosted: false, baseDomain: null };
  let scheme = 'http';
  let port = '';
  try {
    const parsed = new URL(base);
    scheme = parsed.protocol.replace(':', '');
    port = parsed.port;
  } catch {
    // Keep the defaults.
  }
  return { endpoint: `${scheme}://${domain}${port ? `:${port}` : ''}`, virtualHosted: true, baseDomain: domain };
}

/**
 * Build every S3 snippet. `s3Url` is the node's S3 listener, `region` `S3.Region`, `baseDomains` `S3.BaseDomains`,
 * `defaultChecksum` `S3.DefaultChecksumAlgorithm`, `allowAnonymous` `S3.AllowAnonymous`, and `bucket` the container the
 * examples address. Returns `{ [language]: { [topic]: text } }`.
 */
export function s3Snippets({
  s3Url = 'http://localhost:8001',
  region = 'us-west-1',
  baseDomains = [],
  defaultChecksum = 'Crc64Nvme',
  allowAnonymous = true,
  bucket = 'demo',
} = {}) {
  const { endpoint, virtualHosted, baseDomain } = s3Endpoint({ s3Url, baseDomains });
  const key = 'report.pdf';
  const disposition = 'attachment; filename="report.pdf"';
  const credentialNote = allowAnonymous
    ? 'This node accepts unsigned requests (S3.AllowAnonymous), so any key pair works.'
    : 'Sign with S3.StaticAccessKey and S3.StaticSecretKey from the node settings.';
  const addressingNote = virtualHosted
    ? `Virtual-hosted: buckets are reached as <bucket>.${baseDomain}, so *.${baseDomain} must resolve to the node.`
    : 'Path-style: this node has no S3.BaseDomains, so the bucket is the first path segment.';
  const checksumNote =
    defaultChecksum === 'None'
      ? 'An upload without a checksum gets none on this node (S3.DefaultChecksumAlgorithm None); a checksum you send is verified and stored.'
      : 'An upload without a checksum gets CRC64NVME (S3.DefaultChecksumAlgorithm); a checksum you send is verified and stored.';
  const presignNote = allowAnonymous
    ? 'This node accepts the URL with or without a signature; through Warden it must be signed.'
    : 'The node verifies the URL signature and expiry.';
  const hash = (text) => `# ${text}`;
  const slash = (text) => `// ${text}`;
  const b = shellQuote(bucket);

  return {
    awsCli: {
      configure: [
        hash(addressingNote),
        hash(credentialNote),
        'export AWS_ACCESS_KEY_ID=pepperx AWS_SECRET_ACCESS_KEY=pepperx',
        `export AWS_DEFAULT_REGION=${shellQuote(region)}`,
        `export AWS_ENDPOINT_URL_S3=${shellQuote(endpoint)}`,
        `aws configure set default.s3.addressing_style ${virtualHosted ? 'virtual' : 'path'}`,
        'aws s3 ls',
      ].join('\n'),
      upload: [
        hash(checksumNote),
        `aws s3api put-object --bucket ${b} --key ${key} --body ${key} \\`,
        `  --content-type application/pdf --content-disposition ${shellQuote(disposition)} \\`,
        "  --cache-control 'max-age=3600' --metadata owner=ada,source=ingest \\",
        '  --checksum-algorithm CRC64NVME',
      ].join('\n'),
      download: [
        `aws s3api head-object --bucket ${b} --key ${key} --checksum-mode ENABLED`,
        `aws s3api get-object --bucket ${b} --key ${key} --checksum-mode ENABLED ${key}`,
        `aws s3api get-object --bucket ${b} --key ${key} --part-number 1 part-1.bin`,
      ].join('\n'),
      presign: [hash(presignNote), `aws s3 presign ${shellQuote(`s3://${bucket}/${key}`)} --expires-in 3600`].join('\n'),
    },
    boto3: {
      configure: [
        'import boto3',
        'from botocore.config import Config',
        '',
        hash(addressingNote),
        hash(credentialNote),
        's3 = boto3.client(',
        '    "s3",',
        `    endpoint_url=${pyString(endpoint)},`,
        `    region_name=${pyString(region)},`,
        '    aws_access_key_id="pepperx",',
        '    aws_secret_access_key="pepperx",',
        `    config=Config(s3={"addressing_style": "${virtualHosted ? 'virtual' : 'path'}"}),`,
        ')',
      ].join('\n'),
      upload: [
        hash(checksumNote),
        `with open(${pyString(key)}, "rb") as body:`,
        '    s3.put_object(',
        `        Bucket=${pyString(bucket)},`,
        `        Key=${pyString(key)},`,
        '        Body=body,',
        '        ContentType="application/pdf",',
        `        ContentDisposition=${pyString(disposition)},`,
        '        CacheControl="max-age=3600",',
        '        Metadata={"owner": "ada", "source": "ingest"},',
        '        ChecksumAlgorithm="CRC32",',
        '    )',
      ].join('\n'),
      download: [
        `head = s3.head_object(Bucket=${pyString(bucket)}, Key=${pyString(key)}, ChecksumMode="ENABLED")`,
        'print(head["Metadata"], head.get("ChecksumCRC32"), head.get("ChecksumType"))',
        `obj = s3.get_object(Bucket=${pyString(bucket)}, Key=${pyString(key)}, ChecksumMode="ENABLED")`,
        'data = obj["Body"].read()  # validated against the stored checksum',
      ].join('\n'),
      presign: [
        hash(presignNote),
        'url = s3.generate_presigned_url(',
        '    "get_object",',
        `    Params={"Bucket": ${pyString(bucket)}, "Key": ${pyString(key)}, "ResponseContentDisposition": ${pyString(disposition)}},`,
        '    ExpiresIn=3600,',
        ')',
      ].join('\n'),
    },
    jsV3: {
      configure: [
        "import { S3Client } from '@aws-sdk/client-s3';",
        '',
        slash(addressingNote),
        slash(credentialNote),
        'const s3 = new S3Client({',
        `  endpoint: ${jsString(endpoint)},`,
        `  region: ${jsString(region)},`,
        `  forcePathStyle: ${virtualHosted ? 'false' : 'true'},`,
        "  credentials: { accessKeyId: 'pepperx', secretAccessKey: 'pepperx' },",
        '});',
      ].join('\n'),
      upload: [
        "import { PutObjectCommand } from '@aws-sdk/client-s3';",
        "import { readFile } from 'node:fs/promises';",
        '',
        slash(checksumNote),
        'await s3.send(new PutObjectCommand({',
        `  Bucket: ${jsString(bucket)},`,
        `  Key: ${jsString(key)},`,
        `  Body: await readFile(${jsString(key)}),`,
        "  ContentType: 'application/pdf',",
        `  ContentDisposition: ${jsString(disposition)},`,
        "  CacheControl: 'max-age=3600',",
        "  Metadata: { owner: 'ada', source: 'ingest' },",
        "  ChecksumAlgorithm: 'CRC32',",
        '}));',
      ].join('\n'),
      download: [
        "import { GetObjectCommand } from '@aws-sdk/client-s3';",
        '',
        `const object = await s3.send(new GetObjectCommand({ Bucket: ${jsString(bucket)}, Key: ${jsString(key)}, ChecksumMode: 'ENABLED' }));`,
        'console.log(object.Metadata, object.ChecksumCRC32, object.ChecksumType);',
        'const bytes = await object.Body.transformToByteArray(); // validated against the stored checksum',
      ].join('\n'),
      presign: [
        "import { GetObjectCommand } from '@aws-sdk/client-s3';",
        "import { getSignedUrl } from '@aws-sdk/s3-request-presigner';",
        '',
        slash(presignNote),
        'const url = await getSignedUrl(',
        '  s3,',
        `  new GetObjectCommand({ Bucket: ${jsString(bucket)}, Key: ${jsString(key)}, ResponseContentDisposition: ${jsString(disposition)} }),`,
        '  { expiresIn: 3600 },',
        ');',
      ].join('\n'),
    },
    dotnet: {
      configure: [
        'using Amazon.S3;',
        'using Amazon.S3.Model;',
        '',
        slash(addressingNote),
        slash(credentialNote),
        'var s3 = new AmazonS3Client("pepperx", "pepperx", new AmazonS3Config',
        '{',
        `    ServiceURL = ${csString(endpoint)},`,
        `    AuthenticationRegion = ${csString(region)},`,
        `    ForcePathStyle = ${virtualHosted ? 'false' : 'true'},`,
        '});',
      ].join('\n'),
      upload: [
        slash(checksumNote),
        'var put = new PutObjectRequest',
        '{',
        `    BucketName = ${csString(bucket)},`,
        `    Key = ${csString(key)},`,
        `    FilePath = ${csString(key)},`,
        '    ContentType = "application/pdf",',
        '    ChecksumAlgorithm = ChecksumAlgorithm.CRC32,',
        '};',
        `put.Headers.ContentDisposition = ${csString(disposition)};`,
        'put.Headers.CacheControl = "max-age=3600";',
        'put.Metadata.Add("owner", "ada");',
        'await s3.PutObjectAsync(put);',
      ].join('\n'),
      download: [
        'var get = await s3.GetObjectAsync(new GetObjectRequest',
        '{',
        `    BucketName = ${csString(bucket)},`,
        `    Key = ${csString(key)},`,
        '    ChecksumMode = ChecksumMode.ENABLED, // validated against the stored checksum',
        '});',
        'Console.WriteLine(get.Metadata["owner"] + " " + get.ChecksumCRC32);',
      ].join('\n'),
      presign: [
        slash(presignNote),
        'var request = new GetPreSignedUrlRequest',
        '{',
        `    BucketName = ${csString(bucket)},`,
        `    Key = ${csString(key)},`,
        '    Verb = HttpVerb.GET,',
        '    Expires = DateTime.UtcNow.AddHours(1),',
        ...(endpoint.startsWith('http:') ? ['    Protocol = Protocol.HTTP,'] : []),
        '};',
        `request.ResponseHeaderOverrides.ContentDisposition = ${csString(disposition)};`,
        'string url = s3.GetPreSignedURL(request);',
      ].join('\n'),
    },
  };
}
