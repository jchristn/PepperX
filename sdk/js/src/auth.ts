/**
 * Authentication for PepperX.Warden's data plane.
 *
 * Everything here is optional and off by default: a client without `auth` sends no credentials, which is what a bare
 * PepperX node expects. With `auth`, a client can send a fixed bearer token, hold a session token that it issues and
 * refreshes through Warden's token routes, send a credential's access key and secret key, or sign each request with
 * the secret key. The signing functions reproduce Warden's `RequestSigner` byte for byte.
 */

import { PepperXError, createPepperXError, parseRetryAfter } from './errors.js';

/** How a client authenticates. */
export type PepperXAuthMode = 'none' | 'bearerToken' | 'sessionToken' | 'accessKey' | 'signedRequest';

/** Authentication options. */
export interface PepperXAuthOptions {
  /**
   * The mode. When omitted it is inferred: `token` alone is `bearerToken`, `email` and `password` (or `token` with
   * `tokenExpiresUtc`) is `sessionToken`, `accessKey` and `secretKey` is `accessKey`, or `signedRequest` when
   * `sign` is true.
   */
  mode?: PepperXAuthMode;
  /** Session token: required for `bearerToken`; for `sessionToken` it seeds the session. */
  token?: string;
  /** Expiry of a seeding `token`. */
  tokenExpiresUtc?: Date | string;
  /** Send the token in `x-token` instead of `Authorization: Bearer`. Default false. */
  useXTokenHeader?: boolean;
  /** Credential access key. */
  accessKey?: string;
  /** Credential secret key. Signed requests use it only to compute signatures. */
  secretKey?: string;
  /** With `accessKey` and `secretKey` and no `mode`, sign requests instead of sending the secret. */
  sign?: boolean;
  /** With `accessKey` and `secretKey` and no `mode`, exchange them for a session token. */
  exchange?: boolean;
  /** Email for a session sign-in. */
  email?: string;
  /** Password for a session sign-in. */
  password?: string;
  /**
   * Tenant GUID, sent as `x-tenant-guid` on every request. Required for signed requests; leave unset for an
   * administrator's sign-in.
   */
  tenantId?: string;
  /** How long before expiry a session token is refreshed, in milliseconds. Default 60000. */
  refreshBeforeExpiryMs?: number;
  /** Hash request bodies into `x-content-sha256` when signing. Default true; streams are always `UNSIGNED-PAYLOAD`. */
  signPayload?: boolean;
  /** Host to sign when a proxy changes the `Host` header. Default: the request URL's host without the port. */
  signingHost?: string;
  /**
   * Base URL of Warden's REST data port (or management port) for the token routes. Defaults to the REST client's base
   * URL; a WebSocket client with a session needs it.
   */
  tokenBaseUrl?: string;
}

/** A session token issued or refreshed by Warden. */
export interface TokenResult {
  token: string;
  expiresUtc: Date;
  sessionId: string;
  principalType: string;
  tenantId: string | null;
}

/** One effective grant in a `whoami` answer. */
export interface TokenPermission {
  name: string;
  type: string;
  resourceTypes: string[];
  operationTypes: string[];
  scope: string;
  resourceId: string | null;
  role: string | null;
}

/** The caller as Warden sees it (`GET /v1.0/token/details` and `GET /v1.0/whoami`). */
export interface TokenDetails {
  principalType: string | null;
  principalId: string | null;
  scheme: string | null;
  sessionId: string | null;
  userId: string | null;
  email: string | null;
  tenantId: string | null;
  tenantName: string | null;
  accountId: string | null;
  isAdmin: boolean;
  isTenantAdmin: boolean;
  expiresUtc: Date | null;
  issuedUtc: Date | null;
  fullAccess: boolean;
  roles: string[];
  permissions: TokenPermission[];
}

/** The `x-content-sha256` value for a body that is not hashed. */
export const UNSIGNED_PAYLOAD = 'UNSIGNED-PAYLOAD';

/** SHA-256 of an empty body, lowercase hex. */
export const EMPTY_SHA256 = 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855';

const encoder = new TextEncoder();

// ------------------------------------------------------------------------------------- signing

/** RFC 3986 encoding, as .NET's `Uri.EscapeDataString`: everything but `A-Z a-z 0-9 - . _ ~` is percent-encoded. */
export function rfc3986(value: string): string {
  return encodeURIComponent(value).replace(/[!'()*]/g, (c) => '%' + c.charCodeAt(0).toString(16).toUpperCase());
}

/**
 * Parse a query string (without the leading `?`) the way Warden's data plane does: split on `&` and the first `=`
 * without decoding, merge names that differ only in case (the first spelling wins) joining their values with commas,
 * and leave out a lone name without `=`.
 */
export function parseSigningQuery(rawQuery: string | null | undefined): Array<[string, string]> {
  if (!rawQuery) return [];
  const groups = new Map<string, { name: string; values: Array<string | null> }>();
  for (const part of rawQuery.split('&')) {
    if (part.length === 0) continue;
    const eq = part.indexOf('=');
    const name = eq < 0 ? part : part.slice(0, eq);
    const value = eq < 0 ? null : part.slice(eq + 1);
    const key = name.toLowerCase();
    let group = groups.get(key);
    if (!group) {
      group = { name, values: [] };
      groups.set(key, group);
    }
    group.values.push(value);
  }

  const result: Array<[string, string]> = [];
  for (const group of groups.values()) {
    if (group.values.length === 1 && group.values[0] === null) continue;
    result.push([group.name, group.values.map((v) => v ?? '').join(',')]);
  }
  return result;
}

/** The host Warden signs: the `Host` header without the port, and an IPv6 address without brackets. */
export function hostWithoutPort(host: string | null | undefined): string | null {
  if (!host || !host.trim()) return null;
  const h = host.trim();
  if (h.startsWith('[')) {
    const end = h.indexOf(']');
    return end > 0 ? h.slice(1, end) : h;
  }
  const first = h.indexOf(':');
  if (first < 0) return h;
  return first === h.lastIndexOf(':') ? h.slice(0, first) : h;
}

/**
 * Build the canonical string from Warden's view of a request (the same function as Warden's
 * `RequestSigner.Canonical`): uppercase method, path as sent, sorted RFC 3986 `name=value` pairs, lowercase host,
 * `x-date`, `x-nonce`, `x-tenant-guid`, and `x-content-sha256`, one per line.
 */
export function canonicalString(
  method: string,
  path: string,
  query: Iterable<[string, string]> | Record<string, string> | null | undefined,
  host: string | null | undefined,
  date: string,
  nonce: string,
  tenantId: string,
  contentSha256: string,
): string {
  const entries: Iterable<[string, string]> =
    query == null ? [] : Symbol.iterator in Object(query) ? (query as Iterable<[string, string]>) : Object.entries(query);
  const pairs: string[] = [];
  for (const [name, value] of entries) pairs.push(rfc3986(name) + '=' + rfc3986(value ?? ''));
  pairs.sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
  return [
    (method ?? '').toUpperCase(),
    path ? path : '/',
    pairs.join('&'),
    (host ?? '').toLowerCase(),
    date,
    nonce,
    tenantId,
    contentSha256,
  ].join('\n');
}

/** Build the canonical string for a request as sent: `pathAndQuery` exactly as on the wire, `host` with or without the port. */
export function canonicalForUrl(
  method: string,
  pathAndQuery: string,
  host: string | null | undefined,
  date: string,
  nonce: string,
  tenantId: string,
  contentSha256: string,
): string {
  const q = pathAndQuery.indexOf('?');
  const path = q < 0 ? pathAndQuery : pathAndQuery.slice(0, q);
  const rawQuery = q < 0 ? null : pathAndQuery.slice(q + 1);
  return canonicalString(method, path, parseSigningQuery(rawQuery), hostWithoutPort(host), date, nonce, tenantId, contentSha256);
}

let subtlePromise: Promise<SubtleCrypto> | null = null;

export async function subtle(): Promise<SubtleCrypto> {
  const global = (globalThis as any).crypto;
  if (global?.subtle) return global.subtle as SubtleCrypto;
  if (!subtlePromise) {
    subtlePromise = import('node:crypto').then((m: any) => m.webcrypto.subtle as SubtleCrypto);
  }
  return subtlePromise;
}

function toHex(bytes: ArrayBuffer): string {
  return Array.from(new Uint8Array(bytes), (b) => b.toString(16).padStart(2, '0')).join('');
}

/** Lowercase hex HMAC-SHA256 of a canonical string under the UTF-8 secret key. */
export async function signCanonical(canonical: string, secretKey: string): Promise<string> {
  const s = await subtle();
  const keyBytes = encoder.encode(secretKey);
  // WebCrypto refuses an empty HMAC key; HMAC pads short keys with zeros, so one zero byte is equivalent.
  const key = await s.importKey('raw', keyBytes.length ? keyBytes : new Uint8Array(1), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
  return toHex(await s.sign('HMAC', key, encoder.encode(canonical)));
}

/** Lowercase hex SHA-256 of a body (a string is hashed as UTF-8). */
export async function sha256Hex(body: Uint8Array | ArrayBuffer | string | null | undefined): Promise<string> {
  if (body == null) return EMPTY_SHA256;
  const bytes = typeof body === 'string' ? encoder.encode(body) : body instanceof Uint8Array ? body : new Uint8Array(body);
  if (bytes.length === 0) return EMPTY_SHA256;
  return toHex(await (await subtle()).digest('SHA-256', bytes as BufferSource));
}

/** Format an `x-date` value: ISO 8601 UTC to the second, for example `2026-12-09T15:04:05Z`. */
export function formatSigningDate(date: Date): string {
  return date.toISOString().slice(0, 19) + 'Z';
}

/** A new random `x-nonce`: 32 lowercase hex characters (Warden accepts 16 to 128). */
export function newNonce(): string {
  const bytes = new Uint8Array(16);
  const global = (globalThis as any).crypto;
  if (global?.getRandomValues) global.getRandomValues(bytes);
  else for (let i = 0; i < bytes.length; i++) bytes[i] = Math.floor(Math.random() * 256);
  return toHex(bytes.buffer);
}

/** Inputs for {@link signatureHeaders}. */
export interface SignatureInput {
  method: string;
  /** Path and query exactly as sent. */
  pathAndQuery: string;
  /** Host, with or without the port. */
  host: string | null | undefined;
  accessKey: string;
  secretKey: string;
  tenantId: string;
  /** Body hash or {@link UNSIGNED_PAYLOAD}. */
  contentSha256: string;
  date?: Date;
  nonce?: string;
}

/** The headers that sign one request: `x-access-key`, `x-signature`, `x-date`, `x-nonce`, `x-tenant-guid`, `x-content-sha256`. */
export async function signatureHeaders(input: SignatureInput): Promise<Record<string, string>> {
  const date = formatSigningDate(input.date ?? new Date());
  const nonce = input.nonce ?? newNonce();
  const canonical = canonicalForUrl(input.method, input.pathAndQuery, input.host, date, nonce, input.tenantId, input.contentSha256);
  return {
    'x-access-key': input.accessKey,
    'x-signature': await signCanonical(canonical, input.secretKey),
    'x-date': date,
    'x-nonce': nonce,
    'x-tenant-guid': input.tenantId,
    'x-content-sha256': input.contentSha256,
  };
}

/** Hash a fetch body for signing; streams and form bodies are not hashed. */
export async function bodySha256(body: unknown): Promise<string> {
  if (body === undefined || body === null) return EMPTY_SHA256;
  if (typeof body === 'string') return sha256Hex(body);
  if (body instanceof Uint8Array) return sha256Hex(body);
  if (body instanceof ArrayBuffer) return sha256Hex(body);
  if (ArrayBuffer.isView(body)) {
    const view = body as ArrayBufferView;
    return sha256Hex(new Uint8Array(view.buffer, view.byteOffset, view.byteLength));
  }
  if (typeof Blob !== 'undefined' && body instanceof Blob) return sha256Hex(await body.arrayBuffer());
  return UNSIGNED_PAYLOAD;
}

// ------------------------------------------------------------------------------------- tokens

function utcDate(value: unknown): Date | null {
  if (typeof value !== 'string' || !value) return null;
  const zoned = /([zZ]|[+-]\d\d:?\d\d)$/.test(value) ? value : value + 'Z';
  return new Date(zoned);
}

function toTokenResult(data: Record<string, any>): TokenResult {
  return {
    token: data.token ?? data.Token ?? '',
    expiresUtc: utcDate(data.expiresUtc ?? data.ExpiresUtc) ?? new Date(0),
    sessionId: data.sessionId ?? data.SessionId ?? '',
    principalType: data.principalType ?? data.PrincipalType ?? '',
    tenantId: data.tenantId ?? data.TenantId ?? null,
  };
}

/** Map a token details or whoami body. */
export function toTokenDetails(data: Record<string, any>): TokenDetails {
  const pick = (camel: string): any => data[camel] ?? data[camel.charAt(0).toUpperCase() + camel.slice(1)];
  const permissions: any[] = pick('permissions') ?? [];
  return {
    principalType: pick('principalType') ?? null,
    principalId: pick('principalId') ?? null,
    scheme: pick('scheme') ?? null,
    sessionId: pick('sessionId') ?? null,
    userId: pick('userId') ?? null,
    email: pick('email') ?? null,
    tenantId: pick('tenantId') ?? null,
    tenantName: pick('tenantName') ?? null,
    accountId: pick('accountId') ?? null,
    isAdmin: pick('isAdmin') === true,
    isTenantAdmin: pick('isTenantAdmin') === true,
    expiresUtc: utcDate(pick('expiresUtc')),
    issuedUtc: utcDate(pick('issuedUtc')),
    fullAccess: pick('fullAccess') === true,
    roles: pick('roles') ?? [],
    permissions: permissions.map((p) => ({
      name: p.name ?? p.Name ?? '',
      type: p.type ?? p.Type ?? '',
      resourceTypes: p.resourceTypes ?? p.ResourceTypes ?? [],
      operationTypes: p.operationTypes ?? p.OperationTypes ?? [],
      scope: p.scope ?? p.Scope ?? '',
      resourceId: p.resourceId ?? p.ResourceId ?? null,
      role: p.role ?? p.Role ?? null,
    })),
  };
}

/** Throw a {@link PepperXError} for a failed response (Warden's camelCase errors or PepperX's PascalCase ones). */
export async function throwForResponse(response: Response): Promise<void> {
  if (response.ok) return;
  const body = await response.text().catch(() => '');
  let errorType: string | null = null;
  let message = `Request failed with status ${response.status}.`;
  if (body) {
    try {
      const parsed = JSON.parse(body);
      const error = parsed?.Error ?? parsed?.error;
      const text = parsed?.Message ?? parsed?.message;
      if (error) errorType = String(error);
      if (text) message = String(text);
    } catch {
      // Not a typed error payload; keep the status-derived message.
    }
  }
  throw createPepperXError(errorType, response.status, message, body || null, parseRetryAfter(response.headers?.get('Retry-After')));
}

/** Raw calls to Warden's token routes. */
export class TokenRoutes {
  constructor(
    private readonly baseUrl: string,
    private readonly fetchImpl: typeof globalThis.fetch,
  ) {}

  /** `POST /v1.0/token` with `x-email` and `x-password`. */
  issueWithPassword(email: string, password: string, tenantId?: string | null): Promise<TokenResult> {
    const headers: Record<string, string> = { 'x-email': email, 'x-password': password };
    if (tenantId) headers['x-tenant-guid'] = tenantId;
    return this.post('/v1.0/token', headers);
  }

  /** `POST /v1.0/token` with `x-access-key` and `x-secret-key`. */
  issueWithKeys(accessKey: string, secretKey: string, tenantId?: string | null): Promise<TokenResult> {
    const headers: Record<string, string> = { 'x-access-key': accessKey, 'x-secret-key': secretKey };
    if (tenantId) headers['x-tenant-guid'] = tenantId;
    return this.post('/v1.0/token', headers);
  }

  /** `POST /v1.0/token/refresh`. */
  refresh(token: string): Promise<TokenResult> {
    return this.post('/v1.0/token/refresh', { Authorization: `Bearer ${token}` });
  }

  /** `DELETE /v1.0/token`. */
  async revoke(token: string): Promise<void> {
    const response = await this.fetchImpl(this.baseUrl + '/v1.0/token', { method: 'DELETE', headers: { Authorization: `Bearer ${token}` } });
    await throwForResponse(response);
  }

  /** `GET /v1.0/token`: true when valid, false on 401. */
  async validate(token: string): Promise<boolean> {
    const response = await this.fetchImpl(this.baseUrl + '/v1.0/token', { method: 'GET', headers: { Authorization: `Bearer ${token}` } });
    if (response.status === 401) return false;
    await throwForResponse(response);
    return true;
  }

  /** `GET /v1.0/token/details`. */
  async details(token: string): Promise<TokenDetails> {
    const response = await this.fetchImpl(this.baseUrl + '/v1.0/token/details', { method: 'GET', headers: { Authorization: `Bearer ${token}` } });
    await throwForResponse(response);
    return toTokenDetails(await response.json());
  }

  private async post(path: string, headers: Record<string, string>): Promise<TokenResult> {
    const response = await this.fetchImpl(this.baseUrl + path, { method: 'POST', headers });
    await throwForResponse(response);
    const result = toTokenResult(await response.json());
    if (!result.token) throw new PepperXError('InternalError', response.status, 'The token response carried no token.');
    return result;
  }
}

// ------------------------------------------------------------------------------------- authenticator

function inferMode(options: PepperXAuthOptions): PepperXAuthMode {
  if (options.mode) return options.mode;
  if (options.email && options.password) return 'sessionToken';
  if (options.accessKey && options.secretKey) return options.sign ? 'signedRequest' : options.exchange ? 'sessionToken' : 'accessKey';
  if (options.token) return options.tokenExpiresUtc ? 'sessionToken' : 'bearerToken';
  return 'none';
}

/**
 * Applies {@link PepperXAuthOptions} to requests and manages a session token: it signs in on first use, refreshes the
 * token before it expires, and signs in again (when it holds credentials) once refresh can no longer extend the
 * session. One instance may be shared by a REST client and a WebSocket client.
 */
export class PepperXAuthenticator {
  /** The resolved mode. */
  readonly mode: PepperXAuthMode;
  /** The options in use. */
  readonly options: Readonly<PepperXAuthOptions>;

  private readonly routes: TokenRoutes | null;
  private currentToken: string | null = null;
  private expires: Date | null = null;
  private lifetimeMs: number | null = null;
  private exhausted = false;
  private pending: Promise<string | null> | null = null;

  /**
   * @param options Authentication options.
   * @param settings The fetch implementation and the default token base URL (a REST client passes its own).
   */
  constructor(options: PepperXAuthOptions, settings: { fetch?: typeof globalThis.fetch; tokenBaseUrl?: string } = {}) {
    this.options = { ...options };
    this.mode = inferMode(options);
    validate(this.mode, options);
    const base = options.tokenBaseUrl ?? settings.tokenBaseUrl;
    const impl = settings.fetch ?? globalThis.fetch;
    this.routes = base && impl ? new TokenRoutes(base.replace(/\/+$/, ''), impl.bind(globalThis)) : null;
    if (this.mode === 'sessionToken' && options.token) {
      this.currentToken = options.token;
      this.expires = options.tokenExpiresUtc ? utcDate(options.tokenExpiresUtc instanceof Date ? options.tokenExpiresUtc.toISOString() : options.tokenExpiresUtc) : null;
    }
  }

  /** The current session token, or null. */
  get token(): string | null {
    return this.currentToken;
  }

  /** Expiry of {@link token}, or null when unknown. */
  get tokenExpiresUtc(): Date | null {
    return this.expires;
  }

  /** The token to send now, signing in or refreshing first when needed; null in modes without one. */
  async getToken(): Promise<string | null> {
    if (this.mode === 'bearerToken') return this.options.token ?? null;
    if (this.mode !== 'sessionToken') return null;
    const fresh = this.freshToken();
    if (fresh) return fresh;
    if (!this.pending) {
      this.pending = this.ensureSession().finally(() => {
        this.pending = null;
      });
    }
    return this.pending;
  }

  /** Sign in now with the configured credentials, replacing any current token. */
  async signIn(): Promise<TokenResult> {
    const routes = this.requireRoutes();
    let issued: TokenResult;
    if (this.options.email && this.options.password) {
      issued = await routes.issueWithPassword(this.options.email, this.options.password, this.options.tenantId);
    } else if (this.options.accessKey && this.options.secretKey) {
      issued = await routes.issueWithKeys(this.options.accessKey, this.options.secretKey, this.options.tenantId);
    } else {
      throw new Error('No email and password or access key and secret key are configured to sign in.');
    }
    this.store(issued, false);
    return issued;
  }

  /** Refresh the current session token now. */
  async refresh(): Promise<TokenResult> {
    if (!this.currentToken) throw new Error('There is no session token to refresh.');
    const refreshed = await this.requireRoutes().refresh(this.currentToken);
    this.store(refreshed, true);
    return refreshed;
  }

  /** Revoke the current session (log out) and forget the token. */
  async signOut(): Promise<void> {
    const current = this.currentToken;
    if (!current) return;
    await this.requireRoutes().revoke(current);
    if (this.currentToken === current) {
      this.currentToken = null;
      this.expires = null;
      this.lifetimeMs = null;
      this.exhausted = false;
    }
  }

  /** Forget a token the server rejected (a 401) so the next request signs in again. */
  invalidate(rejected?: string | null): void {
    if (this.mode !== 'sessionToken' || !this.currentToken) return;
    if (rejected && rejected !== this.currentToken) return;
    if (!this.hasCredentials()) return;
    this.currentToken = null;
    this.expires = null;
  }

  /**
   * The authentication headers for one request.
   * @param method HTTP method.
   * @param url Absolute URL as sent.
   * @param body The request body (hashed for a signed request), or undefined.
   */
  async headersFor(method: string, url: string, body?: unknown): Promise<Record<string, string>> {
    const headers: Record<string, string> = {};
    switch (this.mode) {
      case 'bearerToken':
      case 'sessionToken': {
        const token = await this.getToken();
        if (token) {
          if (this.options.useXTokenHeader) headers['x-token'] = token;
          else headers['Authorization'] = `Bearer ${token}`;
        }
        break;
      }
      case 'accessKey':
        headers['x-access-key'] = this.options.accessKey!;
        headers['x-secret-key'] = this.options.secretKey!;
        break;
      case 'signedRequest': {
        const parsed = new URL(url);
        const contentSha256 = this.options.signPayload === false && body !== undefined && body !== null ? UNSIGNED_PAYLOAD : await bodySha256(body);
        Object.assign(
          headers,
          await signatureHeaders({
            method,
            pathAndQuery: parsed.pathname + parsed.search,
            host: this.options.signingHost ?? parsed.host,
            accessKey: this.options.accessKey!,
            secretKey: this.options.secretKey!,
            tenantId: this.options.tenantId!,
            contentSha256,
          }),
        );
        break;
      }
      default:
        return headers;
    }
    if (this.options.tenantId) headers['x-tenant-guid'] = this.options.tenantId;
    return headers;
  }

  private hasCredentials(): boolean {
    return !!(this.options.email && this.options.password) || !!(this.options.accessKey && this.options.secretKey);
  }

  private marginMs(): number {
    let margin = Math.max(0, Math.min(this.options.refreshBeforeExpiryMs ?? 60000, 3600000));
    if (this.lifetimeMs !== null) margin = Math.min(margin, this.lifetimeMs / 2);
    return margin;
  }

  private freshToken(): string | null {
    if (!this.currentToken) return null;
    if (!this.expires) return this.currentToken;
    const remaining = this.expires.getTime() - Date.now();
    if (remaining > this.marginMs()) return this.currentToken;
    if (this.exhausted && !this.hasCredentials() && remaining > 0) return this.currentToken;
    return null;
  }

  private async ensureSession(): Promise<string | null> {
    const current = this.currentToken;
    let alive = current !== null && (this.expires === null || this.expires.getTime() > Date.now());
    if (alive && !this.exhausted) {
      try {
        const refreshed = await this.refresh();
        const fresh = this.freshToken();
        if (fresh) return fresh;
        if (!this.hasCredentials()) return refreshed.token;
      } catch (error) {
        if (!(error instanceof PepperXError && error.statusCode === 401)) throw error;
        alive = false;
      }
    }
    if (this.hasCredentials()) return (await this.signIn()).token;
    if (alive && this.currentToken) return this.currentToken;
    throw new Error('The session token expired and no credentials are configured to sign in again.');
  }

  private store(issued: TokenResult, refreshed: boolean): void {
    const now = Date.now();
    if (refreshed) {
      // Refresh never passes the session's maximum lifetime; once it stops extending the expiry, signing in again is
      // the only way to keep going.
      this.exhausted = this.expires !== null && issued.expiresUtc.getTime() <= this.expires.getTime() + 1000;
      if (this.lifetimeMs === null && !this.exhausted) this.lifetimeMs = issued.expiresUtc.getTime() - now;
    } else {
      this.exhausted = false;
      this.lifetimeMs = issued.expiresUtc.getTime() - now;
    }
    this.currentToken = issued.token;
    this.expires = issued.expiresUtc;
  }

  private requireRoutes(): TokenRoutes {
    if (!this.routes) throw new Error("Set tokenBaseUrl to Warden's REST data port to issue or refresh session tokens.");
    return this.routes;
  }
}

function validate(mode: PepperXAuthMode, o: PepperXAuthOptions): void {
  const keys = !!(o.accessKey && o.secretKey);
  switch (mode) {
    case 'bearerToken':
      if (!o.token) throw new Error('bearerToken mode needs token.');
      break;
    case 'sessionToken':
      if (!o.token && !(o.email && o.password) && !keys) {
        throw new Error('sessionToken mode needs email and password, accessKey and secretKey, or a token to seed it.');
      }
      break;
    case 'accessKey':
      if (!keys) throw new Error('accessKey mode needs accessKey and secretKey.');
      break;
    case 'signedRequest':
      if (!keys) throw new Error('signedRequest mode needs accessKey and secretKey.');
      if (!o.tenantId) throw new Error('signedRequest mode needs tenantId.');
      break;
    default:
      break;
  }
}
