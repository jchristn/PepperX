/**
 * HTTP transport for the Warden management API.
 *
 * The only place in the Warden code that calls `fetch` (the API Explorer's raw execution aside, which goes through
 * `executeRaw` here too). It adds the session token, the tenant hint, `Accept-Language`, and a correlation ID; turns
 * every failure into one `WardenApiError`; and announces a 401 on an authenticated call with an `auth:unauthorized`
 * window event so the session can end in one place.
 */

/** The window event a rejected session raises. `AuthContext` listens for it. */
export const UNAUTHORIZED_EVENT = 'auth:unauthorized';

/**
 * A failed call, normalized from Warden's `ErrorResponse { error, message, requestId, traceId, details? }` and the
 * authorization failure fields (`reason`, `requiredPermission`, `requestType`, `tenantGuid`, `resourceGuid`).
 */
export class WardenApiError extends Error {
  /**
   * @param {object} init
   * @param {number} init.status HTTP status, 0 when the server could not be reached.
   * @param {string} init.code Stable error code (`NotAuthorized`, `NotFound`, `BadRequest`, `TooManyRequests`, ...).
   * @param {string} init.message Server message, or a transport message.
   */
  constructor({ status, code, message, requestId = null, traceId = null, details = null, body = null, retryAfterSeconds = null }) {
    super(message);
    this.name = 'WardenApiError';
    this.status = status;
    this.code = code;
    this.requestId = requestId;
    this.traceId = traceId;
    this.details = details;
    this.body = body;
    this.retryAfterSeconds = retryAfterSeconds;
  }

  /** The server could not be reached at all (DNS, refused, CORS, offline). */
  get isNetworkError() {
    return this.status === 0;
  }

  /**
   * The route does not exist on this server: Warden's default route answers `404 NotFound` with "No route matches",
   * and Watson answers 405 for a known path with another method. Pages use this to say "not available on this
   * server yet" (the W14 proxy routes) instead of "not found".
   */
  get isMissingRoute() {
    if (this.status === 405) return true;
    return this.status === 404 && /no route matches/i.test(String(this.message || ''));
  }
}

/** Generate a correlation ID for one call. */
function correlationId() {
  try {
    return globalThis.crypto.randomUUID();
  } catch {
    return `wd-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
  }
}

/** Build a query string from a plain object, dropping empty values. Arrays repeat the parameter. */
export function buildQuery(params = {}) {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value === undefined || value === null || value === '') continue;
    if (Array.isArray(value)) value.forEach((entry) => search.append(key, String(entry)));
    else search.append(key, String(value));
  }
  const text = search.toString();
  return text ? `?${text}` : '';
}

/** Replace `{name}` segments in a route template, encoding each value. Throws when a value is missing. */
export function fillPath(template, params = {}) {
  return template.replace(/\{(\w+)\}/g, (_, name) => {
    const value = params[name];
    if (value === undefined || value === null || value === '') throw new Error(`Missing route parameter ${name} for ${template}.`);
    return encodeURIComponent(String(value));
  });
}

async function errorFrom(response) {
  const text = await response.text().catch(() => '');
  let parsed = null;
  try {
    parsed = text ? JSON.parse(text) : null;
  } catch {
    parsed = null;
  }
  const retryAfter = Number(response.headers?.get?.('Retry-After'));
  return new WardenApiError({
    status: response.status,
    code: parsed?.error || parsed?.Error || `Http${response.status}`,
    message: parsed?.message || parsed?.Message || `Request failed with status ${response.status}.`,
    requestId: parsed?.requestId ?? null,
    traceId: parsed?.traceId ?? null,
    details: parsed?.details ?? (parsed?.reason ? parsed : null),
    body: text || null,
    retryAfterSeconds: Number.isFinite(retryAfter) && retryAfter > 0 ? retryAfter : null,
  });
}

/**
 * Create a transport bound to one server.
 *
 * @param {object} options
 * @param {string} options.baseUrl Server root, for example `http://127.0.0.1:9000`.
 * @param {() => (string|null)} [options.getToken] Current session token, read on every call so a refresh needs no new transport.
 * @param {() => (string|null)} [options.getTenantId] Tenant hint sent as `x-tenant-guid`, or null.
 * @param {() => string} [options.getLocale] Active locale for `Accept-Language`.
 * @param {typeof fetch} [options.fetchImpl] Injected for tests.
 */
export function createTransport({ baseUrl, getToken = () => null, getTenantId = () => null, getLocale = () => 'en', fetchImpl = null }) {
  const root = String(baseUrl || '').replace(/\/+$/, '');
  const doFetch = (...args) => (fetchImpl || globalThis.fetch)(...args);

  /**
   * Send one request and parse JSON.
   *
   * @param {string} method
   * @param {string} path Path with any query already appended, or use `query`.
   * @param {object} [options]
   * @param {object} [options.query] Query parameters.
   * @param {*} [options.body] JSON body.
   * @param {object} [options.headers] Extra headers; they win over the defaults.
   * @param {boolean} [options.authenticated=true] Send the token and raise `auth:unauthorized` on 401.
   * @param {boolean} [options.tenantHint=false] Send `x-tenant-guid` from `getTenantId`.
   * @param {AbortSignal} [options.signal]
   */
  async function request(method, path, { query, body, headers = {}, authenticated = true, tenantHint = false, signal } = {}) {
    const init = { method, headers: { Accept: 'application/json', 'Accept-Language': getLocale(), 'x-correlation-id': correlationId() }, signal };
    const token = authenticated ? getToken() : null;
    if (token) init.headers.Authorization = `Bearer ${token}`;
    const tenant = tenantHint ? getTenantId() : null;
    if (tenant) init.headers['x-tenant-guid'] = tenant;
    if (body !== undefined && body !== null) {
      init.headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    }
    Object.assign(init.headers, headers);

    let response;
    try {
      response = await doFetch(root + path + buildQuery(query), init);
    } catch (error) {
      if (error?.name === 'AbortError') throw error;
      throw new WardenApiError({ status: 0, code: 'Unreachable', message: `Could not reach ${root}: ${error?.message || error}` });
    }

    if (!response.ok) {
      const failure = await errorFrom(response);
      if (failure.status === 401 && authenticated && token && typeof window !== 'undefined') {
        window.dispatchEvent(new CustomEvent(UNAUTHORIZED_EVENT, { detail: { path, code: failure.code } }));
      }
      throw failure;
    }

    if (response.status === 204) return null;
    const text = await response.text();
    if (!text) return null;
    try {
      return JSON.parse(text);
    } catch {
      return text;
    }
  }

  /**
   * Run an arbitrary request for the API Explorer and return the raw `Response`, so the caller can show status,
   * headers, timing, and the body exactly as received. The session token is attached unless a header named
   * `Authorization` is already present.
   */
  function executeRaw({ method, path, query, headers = {}, body, signal }) {
    const init = { method, headers: { 'Accept-Language': getLocale(), ...headers }, signal };
    const hasAuth = Object.keys(init.headers).some((name) => name.toLowerCase() === 'authorization');
    const token = getToken();
    if (token && !hasAuth) init.headers.Authorization = `Bearer ${token}`;
    if (body !== undefined && body !== null && body !== '') {
      init.body = body;
      if (!Object.keys(init.headers).some((name) => name.toLowerCase() === 'content-type')) init.headers['Content-Type'] = 'application/json';
    }
    return doFetch(root + path + buildQuery(query), init);
  }

  return { baseUrl: root, request, executeRaw };
}
