/**
 * Keys are byte strings (D39), and the empty key is a key (D40). The server carries a key in JSON as
 * `Key` (text) or, when its bytes are not valid UTF-8, as `Key: null` plus `KeyBase64` (M24.6). These
 * helpers turn that pair into what the dashboard shows and sends.
 *
 * A "key reference" is what every object call in `api.js` accepts: a string (a text key, `""` included),
 * a `Uint8Array` of the key's bytes, or an object carrying `Key` and `KeyBase64` (a listing row, object
 * metadata, a top-keys entry). Text keys stay plain strings so React dependencies on them are stable.
 */

import { bytesToBase64, utf8OrNull } from './valueTypes.js';

/** The server's refusal of the empty key on object routes (D40). */
export const EMPTY_KEY_MESSAGE = 'Keys must be file paths, so the empty key is refused on every protocol.';

/**
 * Bytes of a base64 string in the standard or URL-safe alphabet, padding optional. Returns null when the
 * text is not base64.
 */
export function decodeBase64(value) {
  if (value === null || value === undefined) return null;
  let text = String(value).replace(/\s+/g, '').replace(/-/g, '+').replace(/_/g, '/');
  if (/[^A-Za-z0-9+/=]/.test(text)) return null;
  text = text.replace(/=+$/, '');
  if (text.length % 4 === 1) return null;
  text += '='.repeat((4 - (text.length % 4)) % 4);
  try {
    const binary = atob(text);
    return Uint8Array.from(binary, (character) => character.charCodeAt(0));
  } catch {
    return null;
  }
}

/** Standard base64 (with padding) of a byte array. */
export function encodeBase64(bytes) {
  return bytesToBase64(isBytes(bytes) ? bytes : new Uint8Array(bytes ?? []));
}

/** UTF-8 bytes of a text key. */
export function textToBytes(text) {
  return new TextEncoder().encode(String(text));
}

/** Whether a value is a byte array (any realm, so `TextEncoder` output in tests counts). */
export function isBytes(value) {
  return value instanceof Uint8Array || (ArrayBuffer.isView(value) && value.BYTES_PER_ELEMENT === 1 && !(value instanceof DataView));
}

const NAMED_ESCAPES = { 0x5c: '\\\\', 0x22: '\\"', 0x0a: '\\n', 0x0d: '\\r', 0x09: '\\t', 0x07: '\\a', 0x08: '\\b' };

/**
 * A byte string in redis-cli's quoted form: printable ASCII as is, `\\` and `\"` escaped, `\n`, `\r`,
 * `\t`, `\a`, `\b` by name, and every other byte as `\xNN` (lowercase hex).
 */
export function quoteBytes(bytes) {
  let out = '"';
  for (const byte of bytes ?? []) {
    if (NAMED_ESCAPES[byte]) out += NAMED_ESCAPES[byte];
    else if (byte >= 0x20 && byte <= 0x7e) out += String.fromCharCode(byte);
    else out += `\\x${byte.toString(16).padStart(2, '0')}`;
  }
  return `${out}"`;
}

/**
 * How to show a key given the server's `Key` and `KeyBase64`. Returns `{ text, kind }` where `kind` is
 * `text` (the key as is), `binary` (redis-cli quoted form of its bytes), or `empty` (`""`).
 */
export function formatKey(key, keyBase64 = null) {
  if (typeof key === 'string') {
    return key === '' ? { text: '""', kind: 'empty' } : { text: key, kind: 'text' };
  }
  if (keyBase64 !== null && keyBase64 !== undefined) {
    const bytes = decodeBase64(keyBase64);
    if (bytes === null) return { text: String(keyBase64), kind: 'binary' };
    if (bytes.length === 0) return { text: '""', kind: 'empty' };
    const text = utf8OrNull(bytes);
    // A server may send KeyBase64 for a key that happens to be text; show it as text.
    if (text !== null) return { text, kind: 'text' };
    return { text: quoteBytes(bytes), kind: 'binary' };
  }
  return { text: '', kind: 'text' };
}

/** {@link formatKey} for any key reference (string, bytes, or an object with `Key`/`KeyBase64`). */
export function formatKeyRef(ref) {
  if (isBytes(ref)) return formatKey(null, encodeBase64(ref));
  if (ref && typeof ref === 'object') return formatKey(ref.Key ?? null, ref.KeyBase64 ?? null);
  return formatKey(ref ?? null, null);
}

/**
 * The key reference of a server model (listing row, metadata, top-keys entry, event): its `Key` when it
 * is text (`""` included), otherwise `{ KeyBase64 }`. Returns null when the model carries no key.
 */
export function objectKeyOf(item) {
  if (!item) return null;
  if (typeof item.Key === 'string') return item.Key;
  if (typeof item.KeyBase64 === 'string') return { Key: null, KeyBase64: item.KeyBase64 };
  return null;
}

/**
 * Normalize a key reference to `{ text }` for a text key or `{ base64 }` for one that is not valid UTF-8.
 * Returns null for null or undefined (no key).
 */
export function resolveKey(ref) {
  if (ref === null || ref === undefined) return null;
  if (typeof ref === 'string') return { text: ref };
  if (isBytes(ref)) {
    const text = utf8OrNull(ref);
    return text !== null ? { text } : { base64: encodeBase64(ref) };
  }
  if (typeof ref === 'object') {
    if (typeof ref.Key === 'string') return { text: ref.Key };
    if (typeof ref.KeyBase64 === 'string') return { base64: ref.KeyBase64 };
  }
  return null;
}

/** Whether a key reference is the empty key. */
export function isEmptyKey(ref) {
  const resolved = resolveKey(ref);
  if (!resolved) return false;
  if (resolved.text !== undefined) return resolved.text === '';
  const bytes = decodeBase64(resolved.base64);
  return bytes !== null && bytes.length === 0;
}

/** Whether a key reference is a key whose bytes are not valid UTF-8. */
export function isBinaryKey(ref) {
  return formatKeyRef(ref).kind === 'binary';
}

/** A stable string identity for a key reference, for React keys and dependency lists. */
export function keyId(ref) {
  const resolved = resolveKey(ref);
  if (!resolved) return '';
  return resolved.text !== undefined ? `t:${resolved.text}` : `b:${resolved.base64}`;
}

/**
 * The query parameter that addresses a key on a REST object route: `key=<text>` or
 * `keyBase64=<standard base64>`, already encoded. The empty key is sent as `key=` and the server refuses
 * it (D40); callers disable those actions first.
 */
export function keyQuery(ref) {
  const resolved = resolveKey(ref) ?? { text: '' };
  if (resolved.text !== undefined) return `key=${encodeURIComponent(resolved.text)}`;
  return `keyBase64=${encodeURIComponent(resolved.base64)}`;
}

/**
 * The key fields of a command-interface body (`/command`, a transaction command, or a `Watch` entry):
 * `{ Key }` for text (`""` is the empty key), `{ KeyBase64 }` for binary, `{}` for keyless.
 */
export function keyBody(ref) {
  const resolved = resolveKey(ref);
  if (!resolved) return {};
  return resolved.text !== undefined ? { Key: resolved.text } : { KeyBase64: resolved.base64 };
}

const SINGLE_ESCAPES = { n: 0x0a, r: 0x0d, t: 0x09, b: 0x08, a: 0x07 };

/**
 * Split a typed command line into byte arguments the way redis-cli does: whitespace separates,
 * double quotes take `\xNN`, `\n`, `\r`, `\t`, `\b`, `\a`, `\\`, and `\"` escapes, single quotes take only
 * `\'`, and `""` is an empty argument. Returns an array of `Uint8Array`, or null for an unterminated quote.
 */
export function tokenizeCommandBytes(line) {
  const encoder = new TextEncoder();
  const text = String(line ?? '');
  const tokens = [];
  let current = [];
  let inToken = false;
  let quote = null;
  const pushText = (value) => {
    for (const byte of encoder.encode(value)) current.push(byte);
  };

  for (let index = 0; index < text.length; index += 1) {
    const character = text[index];
    if (quote === '"') {
      if (character === '\\' && index + 1 < text.length) {
        const next = text[index + 1];
        const hex = text.slice(index + 2, index + 4);
        if (next === 'x' && /^[0-9a-fA-F]{2}$/.test(hex)) {
          current.push(parseInt(hex, 16));
          index += 3;
        } else if (SINGLE_ESCAPES[next] !== undefined) {
          current.push(SINGLE_ESCAPES[next]);
          index += 1;
        } else {
          pushText(next);
          index += 1;
        }
      } else if (character === '"') {
        quote = null;
      } else {
        pushText(character);
      }
    } else if (quote === "'") {
      if (character === '\\' && text[index + 1] === "'") {
        current.push(0x27);
        index += 1;
      } else if (character === "'") {
        quote = null;
      } else {
        pushText(character);
      }
    } else if (character === '"' || character === "'") {
      quote = character;
      inToken = true;
    } else if (/\s/.test(character)) {
      if (inToken) tokens.push(Uint8Array.from(current));
      current = [];
      inToken = false;
    } else {
      // Keep surrogate pairs together so an emoji is one character.
      const code = text.codePointAt(index);
      const whole = String.fromCodePoint(code);
      pushText(whole);
      index += whole.length - 1;
      inToken = true;
    }
  }
  if (quote) return null;
  if (inToken) tokens.push(Uint8Array.from(current));
  return tokens;
}

/**
 * Arguments for a command body: plain strings when every argument is valid UTF-8, otherwise every
 * argument in base64 with `ArgumentEncoding: "Base64"`. Returns `{ args, argumentEncoding }`.
 */
export function encodeArguments(byteArgs) {
  const texts = byteArgs.map((bytes) => utf8OrNull(bytes));
  if (texts.every((value) => value !== null)) return { args: texts, argumentEncoding: null };
  return { args: byteArgs.map((bytes) => encodeBase64(bytes)), argumentEncoding: 'Base64' };
}

/**
 * Gate an action that needs a REST object route: the empty key cannot be addressed there (D40), so the
 * action is disabled with a tooltip saying keys must be file paths (F15). Returns `{ disabled, title }` to
 * spread onto an ActionMenu item or a button (empty for any other key).
 */
export function emptyKeyGate(ref, t) {
  return isEmptyKey(ref) ? { disabled: true, title: t('keys.emptyActionHint') } : {};
}
