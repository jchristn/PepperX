/**
 * The API Explorer's credential.
 *
 * PepperX itself has no authentication, but a gateway in front of it (Switchboard, or any other) can
 * require one: a bearer token, Basic credentials, or an API key in a header or the query string. The
 * explorer attaches it to every request it runs. Headers typed in the explorer's Headers box win over it.
 *
 * The credential is kept in sessionStorage: it survives navigating between pages and reloads, and is
 * gone when the browser tab closes.
 */

export const AUTH_TYPES = ['none', 'bearer', 'basic', 'apiKeyHeader', 'apiKeyQuery'];

export const DEFAULT_AUTH = Object.freeze({
  type: 'none',
  token: '',
  username: '',
  password: '',
  keyName: 'x-api-key',
  keyValue: '',
});

const STORAGE_KEY = 'pepperx.explorer.auth';

/** The stored credential, or the default when there is none or it cannot be read. */
export function loadAuth(storage = globalThis.sessionStorage) {
  try {
    const raw = storage?.getItem(STORAGE_KEY);
    if (!raw) return { ...DEFAULT_AUTH };
    const parsed = JSON.parse(raw);
    const auth = { ...DEFAULT_AUTH, ...parsed };
    if (!AUTH_TYPES.includes(auth.type)) auth.type = 'none';
    return auth;
  } catch {
    return { ...DEFAULT_AUTH };
  }
}

/** Store the credential; "none" clears it. */
export function saveAuth(auth, storage = globalThis.sessionStorage) {
  try {
    if (!auth || auth.type === 'none') storage?.removeItem(STORAGE_KEY);
    else storage?.setItem(STORAGE_KEY, JSON.stringify(auth));
  } catch {
    // Storage can be unavailable (private mode, quota); the credential then lasts for this page only.
  }
}

/** Base64 of a string's UTF-8 bytes, as Basic authentication expects. */
export function base64Utf8(text) {
  const bytes = new TextEncoder().encode(text);
  let binary = '';
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary);
}

function hasHeader(headers, name) {
  const lower = name.toLowerCase();
  return Object.keys(headers).some((key) => key.toLowerCase() === lower);
}

/**
 * The headers and query a request is sent with once the credential is applied. Headers and query
 * parameters the caller already set are kept and win.
 */
export function applyAuth(auth, headers = {}, query = {}) {
  const outHeaders = { ...headers };
  const outQuery = { ...query };
  if (!auth) return { headers: outHeaders, query: outQuery };

  if (auth.type === 'bearer' && auth.token && !hasHeader(outHeaders, 'Authorization')) {
    outHeaders.Authorization = `Bearer ${auth.token}`;
  } else if (auth.type === 'basic' && (auth.username || auth.password) && !hasHeader(outHeaders, 'Authorization')) {
    outHeaders.Authorization = `Basic ${base64Utf8(`${auth.username}:${auth.password}`)}`;
  } else if (auth.type === 'apiKeyHeader' && auth.keyName && auth.keyValue && !hasHeader(outHeaders, auth.keyName)) {
    outHeaders[auth.keyName] = auth.keyValue;
  } else if (auth.type === 'apiKeyQuery' && auth.keyName && auth.keyValue && !outQuery[auth.keyName]) {
    outQuery[auth.keyName] = auth.keyValue;
  }
  return { headers: outHeaders, query: outQuery };
}

/** Whether the credential would add anything to a request. */
export function isAuthActive(auth) {
  if (!auth) return false;
  switch (auth.type) {
    case 'bearer':
      return Boolean(auth.token);
    case 'basic':
      return Boolean(auth.username || auth.password);
    case 'apiKeyHeader':
    case 'apiKeyQuery':
      return Boolean(auth.keyName && auth.keyValue);
    default:
      return false;
  }
}
