/**
 * Keys as PepperX sees them: arbitrary byte strings, the empty key included, as in Redis.
 *
 * A key is passed to the SDK as a `string` (text, sent as UTF-8) or a `Uint8Array` (exact bytes).
 * On the JSON protocols a text key travels in `Key`. A key given as bytes travels in `KeyBase64`
 * (standard base64), and on REST object routes as `?keyBase64=`, whether or not the bytes happen to
 * be valid UTF-8; the one exception is an empty `Uint8Array`, which is sent as `"Key": ""`.
 *
 * In responses, a key that is not valid UTF-8 arrives with `Key` null and its bytes in `KeyBase64`.
 * Models expose both forms: `key` (the text, or null for a non-text key) and `keyBytes` (the bytes,
 * always present when the server named a key). `""` is the empty key; `null` or `undefined` on the
 * command interface means a keyless command.
 */

import { base64ToBytes, bytesToBase64 } from './base64.js';

/** A key: text (sent as UTF-8) or exact bytes. */
export type ObjectKey = string | Uint8Array;

/** The two forms of a key read from a response. */
export interface KeyFields {
  /** The key as text, or null when it is not valid UTF-8 (or the server named no key). */
  key: string | null;
  /** The key's bytes, or null when the server named no key. */
  keyBytes: Uint8Array | null;
}

const utf8Encoder = new TextEncoder();
const strictDecoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });
const LONE_SURROGATE = /[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]/;

/** The message the server returns when an object route is given the empty key: keys must be file paths, so it is refused on every protocol. */
export const EMPTY_KEY_MESSAGE = 'Keys must be file paths, so the empty key is refused on every protocol.';

/** Whether a value is a key given as bytes. */
export function isKeyBytes(key: unknown): key is Uint8Array {
  return key instanceof Uint8Array;
}

/**
 * Check a text key. A JavaScript string can hold a lone surrogate, which has no UTF-8 form; such a
 * key would silently become U+FFFD, a different key, so it is refused.
 * @throws {TypeError} When the string holds a lone surrogate.
 */
export function assertTextKey(key: string): void {
  if (LONE_SURROGATE.test(key)) {
    throw new TypeError('The key holds a lone surrogate, which has no UTF-8 form; pass the key as a Uint8Array.');
  }
}

/** The bytes of a key: UTF-8 for text, the array itself for bytes. */
export function keyToBytes(key: ObjectKey): Uint8Array {
  if (isKeyBytes(key)) return key;
  assertTextKey(key);
  return utf8Encoder.encode(key);
}

/** Decode key bytes as text, or return null when they are not valid UTF-8. */
export function keyBytesToText(bytes: Uint8Array): string | null {
  try {
    return strictDecoder.decode(bytes);
  } catch {
    return null;
  }
}

/** Whether the key is text on the wire: a string, or bytes that are valid UTF-8. */
export function isTextKey(key: ObjectKey): boolean {
  return isKeyBytes(key) ? keyBytesToText(key) !== null : !LONE_SURROGATE.test(key);
}

/** Whether a key is the empty key, as text or as bytes. */
export function isEmptyKey(key: ObjectKey | null | undefined): boolean {
  return key != null && key.length === 0;
}

/**
 * The JSON fields that carry a key: `{ Key }` for text, `{ KeyBase64 }` for bytes, `{ Key: "" }`
 * for the empty key, and nothing for `null` or `undefined` (a keyless command).
 * @param field The field name, `Key` by default (`DestinationKey`, for example).
 */
export function keyToWire(key: ObjectKey | null | undefined, field = 'Key'): Record<string, string> {
  if (key == null) return {};
  if (isKeyBytes(key)) {
    return key.length === 0 ? { [field]: '' } : { [`${field}Base64`]: bytesToBase64(key) };
  }
  assertTextKey(key);
  return { [field]: key };
}

/**
 * The query parameter that addresses a key on a REST route: `key=<text>` (percent-encoded UTF-8) or
 * `keyBase64=<base64>` for bytes. The empty key gives `key=`, which object routes refuse with a 400.
 */
export function keyToQuery(key: ObjectKey): string {
  if (isKeyBytes(key)) {
    return key.length === 0 ? 'key=' : `keyBase64=${encodeURIComponent(bytesToBase64(key))}`;
  }
  assertTextKey(key);
  return `key=${encodeURIComponent(key)}`;
}

/**
 * Read a key from a response object: `KeyBase64` wins when present (and `key` is then null, or the
 * text when the bytes are valid UTF-8 after all), otherwise `Key`. Both are null when the server
 * named no key.
 * @param field The field name, `Key` by default.
 */
export function readKey(data: Record<string, any> | null | undefined, field = 'Key'): KeyFields {
  const encoded = data?.[`${field}Base64`];
  if (typeof encoded === 'string') {
    const keyBytes = base64ToBytes(encoded);
    return { key: keyBytesToText(keyBytes), keyBytes };
  }
  const text = data?.[field];
  if (typeof text === 'string') return { key: text, keyBytes: utf8Encoder.encode(text) };
  return { key: null, keyBytes: null };
}

/**
 * The key of a model in the form to pass back to the SDK: the text when there is one, otherwise the
 * bytes. Use it to act on a key from a listing, an event, or a top-keys report.
 * @throws {TypeError} When the model names no key.
 */
export function keyOf(model: KeyFields): ObjectKey {
  if (model.key != null) return model.key;
  if (model.keyBytes != null) return model.keyBytes;
  throw new TypeError('The record names no key.');
}

/**
 * A key for display, in redis-cli's quoted form: text keys as they are, the empty key as `""`, and
 * bytes that are not valid UTF-8 quoted with `\xHH` escapes, for example `"\xff\x00abc"`.
 */
export function formatKey(key: ObjectKey | KeyFields | null | undefined): string {
  if (key == null) return '(no key)';
  let value: ObjectKey;
  if (typeof key === 'string' || isKeyBytes(key)) value = key;
  else if (key.key != null) value = key.key;
  else if (key.keyBytes != null) value = key.keyBytes;
  else return '(no key)';

  if (value.length === 0) return '""';
  if (typeof value === 'string' && !LONE_SURROGATE.test(value)) return value;
  const bytes = isKeyBytes(value) ? value : utf8Encoder.encode(value);
  if (keyBytesToText(bytes) !== null) return keyBytesToText(bytes)!;
  return quoteBytes(bytes);
}

/** Quote bytes as redis-cli does (`sdscatrepr`). */
export function quoteBytes(bytes: Uint8Array): string {
  let out = '"';
  for (const b of bytes) {
    switch (b) {
      case 0x5c: out += '\\\\'; break;
      case 0x22: out += '\\"'; break;
      case 0x0a: out += '\\n'; break;
      case 0x0d: out += '\\r'; break;
      case 0x09: out += '\\t'; break;
      case 0x07: out += '\\a'; break;
      case 0x08: out += '\\b'; break;
      default:
        out += b >= 0x20 && b <= 0x7e ? String.fromCharCode(b) : '\\x' + b.toString(16).padStart(2, '0');
    }
  }
  return out + '"';
}
