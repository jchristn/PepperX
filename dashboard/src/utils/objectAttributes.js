/**
 * The per-object fields S3 clients set (S3_IMPROVEMENTS_PLAN.md S06, S07, S23): user metadata, the content
 * headers, the flexible checksum, and the part count. Pure, so the detail view, the upload dialog, and the
 * tests agree on names, encodings, and the rules the server applies.
 *
 * The validation mirrors `ObjectAttributesRules.Normalize` on the server: user metadata names are HTTP token
 * characters, stored lowercase, unique without regard to case, and never begin `pepperx-`; values and content
 * headers hold no control characters other than tab; a content header is at most 8 KB; and the UTF-8 bytes of
 * every name and value together stay within `Storage.MaxUserMetadataBytes`. The server checks again, so these
 * rules only spare the operator a round trip.
 */

/** The content headers an object stores, by their object metadata field, REST header, and translation key. */
export const CONTENT_HEADER_FIELDS = [
  { field: 'ContentDisposition', header: 'Content-Disposition', option: 'contentDisposition' },
  { field: 'CacheControl', header: 'Cache-Control', option: 'cacheControl' },
  { field: 'ContentEncoding', header: 'Content-Encoding', option: 'contentEncoding' },
  { field: 'ContentLanguage', header: 'Content-Language', option: 'contentLanguage' },
  { field: 'ExpiresHeader', header: 'Expires', option: 'expiresHeader' },
];

/** REST carries user metadata as `x-pepperx-user-<name>` headers (S07.1). */
export const REST_USER_METADATA_PREFIX = 'x-pepperx-user-';

/** S3 clients see user metadata as `x-amz-meta-<name>` headers. */
export const S3_USER_METADATA_PREFIX = 'x-amz-meta-';

/** Names beginning with this are PepperX's own (D5). */
export const RESERVED_USER_METADATA_PREFIX = 'pepperx-';

/** `ObjectAttributesRules.MaxContentHeaderBytes`. */
export const MAX_CONTENT_HEADER_BYTES = 8192;

/** `Storage.MaxUserMetadataBytes` when the node's settings are not known (the Amazon S3 limit). */
export const DEFAULT_MAX_USER_METADATA_BYTES = 2048;

/** `ChecksumAlgorithmEnum` to the name S3 uses in headers and XML. */
export const CHECKSUM_ALGORITHM_NAMES = {
  Crc32: 'CRC32',
  Crc32c: 'CRC32C',
  Crc64Nvme: 'CRC64NVME',
  Sha1: 'SHA1',
  Sha256: 'SHA256',
};

/** `ChecksumTypeEnum` to the name S3 uses in `x-amz-checksum-type`. */
export const CHECKSUM_TYPE_NAMES = {
  FullObject: 'FULL_OBJECT',
  Composite: 'COMPOSITE',
};

const TOKEN = /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/;
// eslint-disable-next-line no-control-regex
const CONTROL = /[\u0000-\u0008\u000a-\u001f\u007f-\u009f]/;
const NOT_ASCII =/[^ -~\t]/;
const ENCODED_WORD = /=\?([^?]+)\?([bBqQ])\?([^?]*)\?=/g;

/** UTF-8 byte length of a string. */
export function utf8Bytes(text) {
  return new TextEncoder().encode(String(text ?? '')).length;
}

/** The name an S3 client sees for a user metadata entry. */
export function s3MetadataHeader(name) {
  return `${S3_USER_METADATA_PREFIX}${String(name).toLowerCase()}`;
}

/** The REST header that carries a user metadata entry. */
export function restMetadataHeader(name) {
  return `${REST_USER_METADATA_PREFIX}${String(name).toLowerCase()}`;
}

function base64FromBytes(bytes) {
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary);
}

function bytesFromBase64(text) {
  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index += 1) bytes[index] = binary.charCodeAt(index);
  return bytes;
}

/**
 * A header value safe to send: printable US-ASCII as it is, anything else as one RFC 2047 encoded word
 * (`=?UTF-8?B?...?=`), which is what the AWS SDKs send for a non-ASCII `x-amz-meta-*` value and what Amazon S3 returns.
 */
export function encodeHeaderValue(value) {
  const text = String(value ?? '');
  if (!NOT_ASCII.test(text)) return text;
  return `=?UTF-8?B?${base64FromBytes(new TextEncoder().encode(text))}?=`;
}

/**
 * Decode RFC 2047 encoded words (B and Q, UTF-8 or ISO-8859-1) for display. Anything that does not decode is
 * returned as it is, so a stored value is never hidden.
 */
export function decodeHeaderValue(value) {
  const text = String(value ?? '');
  if (!text.includes('=?')) return text;
  try {
    return text.replace(/\?=\s+=\?/g, '?==?').replace(ENCODED_WORD, (whole, charset, encoding, payload) => {
      const label = charset.toLowerCase();
      if (label !== 'utf-8' && label !== 'iso-8859-1' && label !== 'us-ascii') return whole;
      let bytes;
      if (encoding.toLowerCase() === 'b') {
        bytes = bytesFromBase64(payload);
      } else {
        const unescaped = payload.replace(/_/g, ' ').replace(/=([0-9A-Fa-f]{2})/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)));
        bytes = Uint8Array.from(unescaped, (character) => character.charCodeAt(0));
      }
      return new TextDecoder(label === 'utf-8' ? 'utf-8' : 'iso-8859-1', { fatal: true }).decode(bytes);
    });
  } catch {
    return text;
  }
}

/** Total user metadata size as the server counts it: UTF-8 bytes of every lowercase name and stored value. */
export function userMetadataBytes(entries) {
  return Object.entries(entries ?? {}).reduce((total, [name, value]) => total + utf8Bytes(String(name).toLowerCase()) + utf8Bytes(value), 0);
}

/**
 * Turn the dialog's rows (`{ name, value }`) into what the REST write sends: lowercase names, values encoded for
 * a header. Blank rows are dropped. Returns `{ metadata, errors, bytes }`; `errors` is keyed by row index plus
 * `total` for the size limit, each `{ code, params }` for `t()`.
 */
export function buildUserMetadata(rows, maxBytes = DEFAULT_MAX_USER_METADATA_BYTES) {
  const metadata = {};
  const errors = {};
  const seen = new Map();
  (rows ?? []).forEach((row, index) => {
    const rawName = String(row?.name ?? '').trim();
    const value = String(row?.value ?? '');
    if (!rawName && !value) return;
    const name = rawName.toLowerCase();
    if (!name) {
      errors[index] = { code: 'objectAttributes.errors.nameEmpty' };
    } else if (!TOKEN.test(name)) {
      errors[index] = { code: 'objectAttributes.errors.nameInvalid', params: { name: rawName } };
    } else if (name.startsWith(RESERVED_USER_METADATA_PREFIX)) {
      errors[index] = { code: 'objectAttributes.errors.nameReserved', params: { prefix: RESERVED_USER_METADATA_PREFIX } };
    } else if (seen.has(name)) {
      errors[index] = { code: 'objectAttributes.errors.nameDuplicate', params: { name } };
    } else if (CONTROL.test(value)) {
      errors[index] = { code: 'objectAttributes.errors.control' };
    }
    if (errors[index]) return;
    seen.set(name, index);
    metadata[name] = encodeHeaderValue(value);
  });
  const bytes = userMetadataBytes(metadata);
  if (bytes > maxBytes) errors.total = { code: 'objectAttributes.errors.tooLarge', params: { bytes, max: maxBytes } };
  return { metadata, errors, bytes };
}

/**
 * Check the dialog's content headers. Returns `{ headers, errors }`: `headers` keyed by the `writeObject` option
 * name with blank values left out, `errors` keyed by the same names. A header value must be printable US-ASCII,
 * because a browser cannot send anything else; a file name outside ASCII goes in `filename*=UTF-8''...`.
 */
export function buildContentHeaders(values) {
  const headers = {};
  const errors = {};
  for (const { option } of CONTENT_HEADER_FIELDS) {
    const value = String(values?.[option] ?? '').trim();
    if (!value) continue;
    if (CONTROL.test(value)) errors[option] = { code: 'objectAttributes.errors.control' };
    else if (NOT_ASCII.test(value)) errors[option] = { code: 'objectAttributes.errors.ascii' };
    else if (utf8Bytes(value) > MAX_CONTENT_HEADER_BYTES) errors[option] = { code: 'objectAttributes.errors.headerTooLong', params: { max: MAX_CONTENT_HEADER_BYTES } };
    else headers[option] = value;
  }
  return { headers, errors };
}

/**
 * The object's checksum as S3 names it, or null: `{ algorithm: 'CRC64NVME', value, type: 'FULL_OBJECT', header:
 * 'x-amz-checksum-crc64nvme' }`. A composite value keeps its `-N` part-count suffix.
 */
export function checksumOf(detail) {
  if (!detail?.ChecksumAlgorithm || !detail?.ChecksumValue) return null;
  const algorithm = CHECKSUM_ALGORITHM_NAMES[detail.ChecksumAlgorithm] ?? String(detail.ChecksumAlgorithm).toUpperCase();
  const type = CHECKSUM_TYPE_NAMES[detail.ChecksumType] ?? CHECKSUM_TYPE_NAMES.FullObject;
  return { algorithm, value: detail.ChecksumValue, type, header: `x-amz-checksum-${algorithm.toLowerCase()}` };
}

/** The content headers an object has, as `[{ header, value }]` in display order. */
export function contentHeadersOf(detail) {
  return CONTENT_HEADER_FIELDS.filter(({ field }) => detail?.[field]).map(({ field, header }) => ({ field, header, value: detail[field] }));
}

/**
 * User metadata rows for display: `[{ name, s3Header, restHeader, value, decoded }]`, sorted by name. `decoded` is
 * the RFC 2047 decoding when it differs from the stored value, otherwise null.
 */
export function userMetadataOf(detail) {
  return Object.entries(detail?.UserMetadata ?? {})
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    .map(([name, value]) => {
      const decoded = decodeHeaderValue(value);
      return { name, s3Header: s3MetadataHeader(name), restHeader: restMetadataHeader(name), value, decoded: decoded === value ? null : decoded };
    });
}

/** Whether the object carries any of the S3 fields, so the detail view can say "none" in one line instead. */
export function hasObjectAttributes(detail) {
  return Boolean(checksumOf(detail) || contentHeadersOf(detail).length || Object.keys(detail?.UserMetadata ?? {}).length || detail?.PartCount);
}
