/**
 * Typed client for PepperX.Warden's management API (accounts, administrators, tenants, users, credentials, roles,
 * permissions, assignments, sessions, audit, request history, the container registry, file protocols (NFS settings,
 * client certificates, Kerberos realms), and settings).
 *
 * The management API listens on its own port (9000 by default), separate from Warden's data-plane ports. It accepts
 * every authentication mode of {@link PepperXAuthOptions} plus an administrator API key (`x-api-key`).
 */

import { PepperXAuthenticator, TokenRoutes, toTokenDetails, type PepperXAuthOptions, type TokenDetails, type TokenResult } from './auth.js';
import { bytesToBase64 } from './base64.js';
import { PepperXError, errorTypeForStatus } from './errors.js';
import type { ApiError } from './types.js';
import type {
  WardenAccount,
  WardenAccountRequest,
  WardenAdministrator,
  WardenAdministratorRequest,
  WardenAuditListQuery,
  WardenAuditQuery,
  WardenAuditRecord,
  WardenClientCertificate,
  WardenClientCertificateRequest,
  WardenContainer,
  WardenContainerFileAccess,
  WardenFileProtocolsConnect,
  WardenCredential,
  WardenCredentialRequest,
  WardenCredentialScopeAssignment,
  WardenCredentialScopeAssignmentRequest,
  WardenCredentialSecret,
  WardenEffectivePermissions,
  WardenEnumerationQuery,
  WardenFieldError,
  WardenEnumerationResult,
  WardenFilesSettings,
  WardenFilesSettingsUpdate,
  WardenHealth,
  WardenKerberosPrincipalMap,
  WardenKerberosPrincipalMapRequest,
  WardenKerberosRealm,
  WardenKerberosRealmRequest,
  WardenListQuery,
  WardenNfsSettings,
  WardenNfsSettingsUpdate,
  WardenPermission,
  WardenPermissionRequest,
  WardenReadiness,
  WardenProtectionPolicyPublication,
  WardenProtectionPolicyPublicationRequest,
  WardenReconcileFinding,
  WardenRequestHistoryEntry,
  WardenRequestHistoryFilter,
  WardenRequestHistoryListQuery,
  WardenRequestHistoryQuery,
  WardenRequestHistorySummary,
  WardenRole,
  WardenRolePermissionMap,
  WardenRolePermissionMapRequest,
  WardenRoleRequest,
  WardenS3ProtocolSettings,
  WardenS3ProtocolSettingsUpdate,
  WardenSession,
  WardenSettingsUpdateResult,
  WardenSmbSettings,
  WardenSmbSettingsUpdate,
  WardenTenant,
  WardenFileHold,
  WardenFileHoldListQuery,
  WardenFileHoldQuery,
  WardenFileHoldReleaseRequest,
  WardenFileHoldReleaseResult,
  WardenTenantFileProtocols,
  WardenTenantFileProtocolsRequest,
  WardenTenantNukeResult,
  WardenTenantProtectionPolicy,
  WardenTenantRequest,
  WardenUser,
  WardenUserNukeResult,
  WardenUserRequest,
  WardenUserRoleAssignment,
  WardenUserRoleAssignmentRequest,
  WardenUserRoleMap,
  WardenUserRoleMapRequest,
} from './warden-types.js';

// ------------------------------------------------------------------------------------- errors

/** The error classification for an HTTP status, as {@link WardenError} reports it in `errorType`. */
export function wardenErrorType(statusCode: number): ApiError {
  return errorTypeForStatus(statusCode);
}

/**
 * Thrown when Warden's management API returns an error.
 *
 * `code` is Warden's stable error code (for example `Forbidden`, `AuthorizationDenied`, `Protected`,
 * `ConfirmationRequired`, or `TenantNukeIncomplete`); `errorType` is derived from the status code.
 */
export class WardenError extends PepperXError {
  /** Warden's error code (the response's `error` field). */
  readonly code: string;

  /** The request ID Warden assigned, for correlating with its logs and audit records. */
  readonly requestId: string | null;

  /** The trace ID, when tracing is on. */
  readonly traceId: string | null;

  /** Extra detail, as raw JSON (for example the denial reason, or a partial tenant nuke result). */
  readonly details: unknown;

  /**
   * @param statusCode HTTP status code.
   * @param code Warden's error code.
   * @param message Human-readable message.
   * @param requestId Request ID, when reported.
   * @param traceId Trace ID, when reported.
   * @param details Extra detail, when reported.
   * @param body Raw response body.
   */
  constructor(
    statusCode: number,
    code: string,
    message: string,
    requestId: string | null = null,
    traceId: string | null = null,
    details: unknown = null,
    body: string | null = null,
  ) {
    super(wardenErrorType(statusCode), statusCode, message, body);
    this.name = 'WardenError';
    this.code = code;
    this.requestId = requestId;
    this.traceId = traceId;
    this.details = details;
  }

  /**
   * The refused fields of a `400 InvalidSettings` answer (`details[]`, each with `field` and `message`, for example
   * `DataPlane.S3Protocol.BaseDomains`); empty for any other error.
   */
  get fieldErrors(): WardenFieldError[] {
    if (!Array.isArray(this.details)) return [];
    return this.details
      .filter((d): d is Record<string, unknown> => d !== null && typeof d === 'object' && typeof (d as Record<string, unknown>).field === 'string')
      .map((d) => ({ field: String(d.field), message: d.message == null ? '' : String(d.message) }));
  }

  /** For a `TenantNukeIncomplete` error, what the nuke deleted and which containers remain; otherwise null. */
  get tenantNukeResult(): WardenTenantNukeResult | null {
    if (this.code !== 'TenantNukeIncomplete' || !this.details || typeof this.details !== 'object') return null;
    return reviveDates(this.details) as WardenTenantNukeResult;
  }

  /** Build the error for a failed response. */
  static async fromResponse(response: Response): Promise<WardenError> {
    const body = await response.text().catch(() => '');
    let code = wardenErrorType(response.status) as string;
    let message = `Request failed with status ${response.status}.`;
    let requestId: string | null = response.headers.get('x-request-id');
    let traceId: string | null = null;
    let details: unknown = null;
    if (body) {
      try {
        const parsed = JSON.parse(body);
        if (parsed && typeof parsed === 'object') {
          const error = parsed.error ?? parsed.Error;
          const text = parsed.message ?? parsed.Message;
          if (error) code = String(error);
          if (text) message = String(text);
          requestId = parsed.requestId ?? parsed.RequestId ?? requestId;
          traceId = parsed.traceId ?? parsed.TraceId ?? null;
          details = parsed.details ?? parsed.Details ?? null;
        }
      } catch {
        // Not a typed error payload; keep the status-derived code and message.
      }
    }
    return new WardenError(response.status, code, message, requestId, traceId, details, body || null);
  }
}

// ------------------------------------------------------------------------------------- wire helpers

const ISO_UTC = /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?([zZ]|[+-]\d\d:?\d\d)?$/;

function utcDate(value: string): Date {
  return new Date(/([zZ]|[+-]\d\d:?\d\d)$/.test(value) ? value : value + 'Z');
}

/**
 * Convert every string field whose name ends in `Utc` (at any depth) into a `Date`. Timestamps without a zone are
 * read as UTC. Everything else is returned unchanged.
 */
export function reviveDates<T = unknown>(value: unknown): T {
  if (Array.isArray(value)) return value.map((v) => reviveDates(v)) as T;
  if (value === null || typeof value !== 'object' || value instanceof Date) return value as T;
  const out: Record<string, unknown> = {};
  for (const [key, v] of Object.entries(value as Record<string, unknown>)) {
    if (typeof v === 'string' && key.endsWith('Utc') && ISO_UTC.test(v)) out[key] = utcDate(v);
    else if (key === 'requestHeaders' || key === 'responseHeaders' || key === 'details') out[key] = v;
    else out[key] = reviveDates(v);
  }
  return out as T;
}

/** The JSON body for a request object: unset (`undefined` or `null`) fields are left out and dates become ISO strings. */
export function wardenRequestBody(request: object | null | undefined): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  if (!request) return out;
  for (const [key, value] of Object.entries(request)) {
    if (value === undefined || value === null) continue;
    out[key] = value instanceof Date ? value.toISOString() : value;
  }
  return out;
}

/** A query string (with the leading `?`, or empty) from an object; unset fields are left out and dates become ISO strings. */
export function wardenQueryString(query: object | null | undefined): string {
  if (!query) return '';
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(query)) {
    if (value === undefined || value === null || value === '') continue;
    if (Array.isArray(value)) params.set(key, value.join(','));
    else params.set(key, value instanceof Date ? value.toISOString() : String(value));
  }
  const text = params.toString();
  return text ? '?' + text : '';
}

function toPage<T>(data: any): WardenEnumerationResult<T> {
  const revived: Record<string, any> = data ?? {};
  return {
    success: revived.success !== false,
    maxResults: Number(revived.maxResults ?? 0),
    skip: Number(revived.skip ?? 0),
    continuationToken: revived.continuationToken ?? null,
    endOfResults: revived.endOfResults === true,
    totalRecords: Number(revived.totalRecords ?? 0),
    recordsRemaining: Number(revived.recordsRemaining ?? 0),
    totalMs: Number(revived.totalMs ?? 0),
    objects: (revived.objects ?? []) as T[],
  };
}

const enc = encodeURIComponent;

/** Map `dataPlane.s3Protocol` from Warden's settings, with Warden's defaults for missing fields. */
export function toS3ProtocolSettings(data: Record<string, any>): WardenS3ProtocolSettings {
  const strings = (value: unknown, fallback: string[]): string[] => (Array.isArray(value) ? value.map(String) : fallback);
  const number = (value: unknown, fallback: number): number => (typeof value === 'number' ? value : fallback);
  return {
    regions: strings(data.regions, ['us-west-1']),
    service: typeof data.service === 'string' ? data.service : 's3',
    clockSkewSeconds: number(data.clockSkewSeconds, 900),
    maxPresignedExpirySeconds: number(data.maxPresignedExpirySeconds, 604800),
    listBufferLimitBytes: number(data.listBufferLimitBytes, 8388608),
    errorBufferLimitBytes: number(data.errorBufferLimitBytes, 65536),
    deleteObjectsBodyLimitBytes: number(data.deleteObjectsBodyLimitBytes, 4194304),
    baseDomains: strings(data.baseDomains, []),
    postObjectEnabled: data.postObjectEnabled !== false,
  };
}

/** Map `files` from Warden's settings, with Warden's defaults for missing fields. */
export function toFilesSettings(data: Record<string, any>): WardenFilesSettings {
  return {
    allowedNfsMethods: Array.isArray(data.allowedNfsMethods) ? data.allowedNfsMethods.map(String) : ['tls', 'kerberos'],
    allowedSmbMethods: Array.isArray(data.allowedSmbMethods) ? data.allowedSmbMethods.map(String) : ['accessKey', 'password', 'kerberos'],
    enforceModeBits: data.enforceModeBits === true,
    posixIdFirst: typeof data.posixIdFirst === 'number' ? data.posixIdFirst : 100000,
    posixIdLast: typeof data.posixIdLast === 'number' ? data.posixIdLast : 2147483646,
  };
}

/** Map `dataPlane.nfs` from Warden's settings, with Warden's defaults for missing fields. */
export function toNfsSettings(data: Record<string, any>): WardenNfsSettings {
  const number = (value: unknown, fallback: number): number => (typeof value === 'number' ? value : fallback);
  const text = (value: unknown): string | null => (typeof value === 'string' ? value : null);
  const proxy = (data.proxyProtocol ?? {}) as Record<string, any>;
  return {
    enabled: data.enabled === true,
    hostname: typeof data.hostname === 'string' ? data.hostname : '*',
    serverHostnames: Array.isArray(data.serverHostnames) ? data.serverHostnames.map(String) : [],
    port: number(data.port, 2049),
    mountPort: number(data.mountPort, 20048),
    lockManagerPort: number(data.lockManagerPort, 32803),
    rpcBindPort: number(data.rpcBindPort, 111),
    nsmPort: number(data.nsmPort, 0),
    enableNsmUdp: data.enableNsmUdp === true,
    enableV3: data.enableV3 !== false,
    enableV40: data.enableV40 !== false,
    enableV41: data.enableV41 !== false,
    enableV42: data.enableV42 !== false,
    pemCertificateFile: text(data.pemCertificateFile),
    pemPrivateKeyFile: text(data.pemPrivateKeyFile),
    clientCaPemFile: text(data.clientCaPemFile),
    requireTls: data.requireTls === true,
    maxConnections: number(data.maxConnections, 1024),
    maxIoBytes: number(data.maxIoBytes, 1048576),
    attributeCacheMs: number(data.attributeCacheMs, 1000),
    nodeTimeoutMs: number(data.nodeTimeoutMs, 30000),
    nodeConnections: number(data.nodeConnections, 64),
    lockClientTimeoutSeconds: number(data.lockClientTimeoutSeconds, 600),
    snapshotDirectory: data.snapshotDirectory !== false,
    proxyProtocol: {
      enabled: proxy.enabled === true,
      trustedProxies: Array.isArray(proxy.trustedProxies) ? proxy.trustedProxies.map(String) : [],
      headerTimeoutMs: number(proxy.headerTimeoutMs, 5000),
    },
  };
}

/** Map `dataPlane.smb` from Warden's settings, with Warden's defaults for missing fields. */
export function toWardenSmbSettings(data: Record<string, any>): WardenSmbSettings {
  const proxy = (data.proxyProtocol ?? {}) as Record<string, any>;
  const number = (value: unknown, fallback: number): number => (typeof value === 'number' ? value : fallback);
  const text = (value: unknown, fallback: string): string => (typeof value === 'string' ? value : fallback);
  return {
    enabled: data.enabled === true,
    hostname: text(data.hostname, '*'),
    serverHostnames: Array.isArray(data.serverHostnames) ? data.serverHostnames.map(String) : [],
    port: number(data.port, 445),
    minDialect: text(data.minDialect, '2.0.2'),
    maxDialect: text(data.maxDialect, '3.1.1'),
    maxConnections: number(data.maxConnections, 1024),
    nodeTimeoutMs: number(data.nodeTimeoutMs, 30000),
    nodeConnections: number(data.nodeConnections, 64),
    previousVersions: data.previousVersions !== false,
    proxyProtocol: {
      enabled: proxy.enabled === true,
      trustedProxies: Array.isArray(proxy.trustedProxies) ? proxy.trustedProxies.map(String) : [],
      headerTimeoutMs: number(proxy.headerTimeoutMs, 5000),
    },
  };
}

/**
 * Walk every page of an enumeration, following `continuationToken`. Stops on `endOfResults`, a missing or repeated
 * token, or an empty page, so it never loops forever.
 */
export async function* wardenPages<T, Q extends { continuationToken?: string; skip?: number }>(
  fetchPage: (query: Q) => Promise<WardenEnumerationResult<T>>,
  query: Q,
): AsyncGenerator<T, void, undefined> {
  let current: Q = { ...query };
  const seen = new Set<string>();
  for (;;) {
    const page = await fetchPage(current);
    for (const item of page.objects) yield item;
    const token = page.continuationToken;
    if (page.endOfResults || !token || page.objects.length === 0 || seen.has(token)) return;
    seen.add(token);
    current = { ...current, continuationToken: token, skip: undefined };
  }
}

// ------------------------------------------------------------------------------------- transport

/**
 * Sends management requests; shared by the client, its collections, and its tenant scopes. Internal: use
 * {@link WardenManagementClient}.
 */
export class WardenTransport {
  constructor(
    readonly baseUrl: string,
    readonly fetchImpl: typeof globalThis.fetch,
    readonly authenticator: PepperXAuthenticator | null,
    private readonly apiKey: string | null,
    private readonly timeoutMs: number,
  ) {}

  async send(method: string, path: string, json?: unknown, authenticate = true): Promise<Response> {
    const headers: Record<string, string> = {};
    let body: string | undefined;
    if (json !== undefined) {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(json);
    }
    const url = this.baseUrl + path;
    let sentToken: string | null = null;
    if (authenticate) {
      if (this.apiKey) headers['x-api-key'] = this.apiKey;
      if (this.authenticator) {
        const auth = await this.authenticator.headersFor(method, url, body);
        Object.assign(headers, auth);
        sentToken = auth['x-token'] ?? (auth['Authorization']?.startsWith('Bearer ') ? auth['Authorization'].slice(7) : null);
      }
    }
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), this.timeoutMs);
    try {
      const response = await this.fetchImpl(url, { method, headers, body, signal: controller.signal });
      if (response.status === 401 && this.authenticator) this.authenticator.invalidate(sentToken);
      return response;
    } finally {
      clearTimeout(timer);
    }
  }

  /** Send and parse a JSON answer, throwing {@link WardenError} for a failure. */
  async json<T>(method: string, path: string, body?: unknown): Promise<T> {
    const response = await this.send(method, path, body);
    if (!response.ok) throw await WardenError.fromResponse(response);
    const text = await response.text();
    return reviveDates<T>(text ? JSON.parse(text) : null);
  }

  /** Send and expect no answer body, throwing {@link WardenError} for a failure. */
  async empty(method: string, path: string, body?: unknown): Promise<void> {
    const response = await this.send(method, path, body);
    if (!response.ok) throw await WardenError.fromResponse(response);
    await response.arrayBuffer().catch(() => undefined);
  }

  /** GET that resolves null on 404. */
  async readOrNull<T>(path: string): Promise<T | null> {
    const response = await this.send('GET', path);
    if (response.status === 404) {
      await response.arrayBuffer().catch(() => undefined);
      return null;
    }
    if (!response.ok) throw await WardenError.fromResponse(response);
    return reviveDates<T>(await response.json());
  }

  async page<T>(method: string, path: string, body?: unknown): Promise<WardenEnumerationResult<T>> {
    return toPage<T>(await this.json<unknown>(method, path, body));
  }
}

// ------------------------------------------------------------------------------------- collections

/** A collection that can be listed and enumerated: `GET <path>`, `POST <path>/enumerate`. */
export class WardenListCollection<T, TList extends object = WardenListQuery, TEnum extends WardenEnumerationQuery = WardenEnumerationQuery> {
  /** @internal */
  constructor(
    /** @internal */ protected readonly transport: WardenTransport,
    /** The collection's path, for example `/v1.0/tenants/ten_1/users`. */
    readonly path: string,
  ) {}

  /** One page with `GET <collection>` and query parameters. */
  list(query?: TList): Promise<WardenEnumerationResult<T>> {
    return this.transport.page<T>('GET', this.path + wardenQueryString(query));
  }

  /** One page with `POST <collection>/enumerate`. */
  enumerate(query?: TEnum): Promise<WardenEnumerationResult<T>> {
    return this.transport.page<T>('POST', this.path + '/enumerate', wardenRequestBody(query ?? {}));
  }

  /** Every record, page by page through `POST <collection>/enumerate`, following the continuation token. */
  all(query?: TEnum): AsyncGenerator<T, void, undefined> {
    return wardenPages<T, TEnum>((q) => this.enumerate(q), (query ?? {}) as TEnum);
  }
}

/** A collection whose records can also be read by ID. */
export class WardenReadCollection<
  T,
  TList extends object = WardenListQuery,
  TEnum extends WardenEnumerationQuery = WardenEnumerationQuery,
> extends WardenListCollection<T, TList, TEnum> {
  /** Read one record, or null when it does not exist (or belongs to another tenant). */
  read(id: string): Promise<T | null> {
    return this.transport.readOrNull<T>(`${this.path}/${enc(id)}`);
  }
}

/** A collection with create (`PUT <collection>`), update (`PUT <collection>/{id}`), and delete. */
export class WardenCollection<T, TRequest extends object, TCreated = T> extends WardenReadCollection<T> {
  /** Create a record (`PUT <collection>`). Unset fields are left out. */
  create(request: TRequest): Promise<TCreated> {
    return this.transport.json<TCreated>('PUT', this.path, wardenRequestBody(request));
  }

  /** Update a record (`PUT <collection>/{id}`). Fields left unset keep their values. */
  update(id: string, request: TRequest): Promise<T> {
    return this.transport.json<T>('PUT', `${this.path}/${enc(id)}`, wardenRequestBody(request));
  }

  /** Delete a record. Throws {@link WardenError} when it does not exist. */
  delete(id: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(id)}`);
  }
}

/** Tenants (`/v1.0/tenants`), with the tenant nuke. */
export class WardenTenantCollection extends WardenCollection<WardenTenant, WardenTenantRequest> {
  /**
   * Delete a tenant and everything in it: its containers on the node, users, credentials, sessions, roles,
   * permissions, assignments, request history, and audit records (`DELETE /v1.0/tenants/{id}/nuke?confirm=...`).
   * System administrators only. Cannot be undone.
   * @param tenantId The tenant to delete.
   * @param confirm The tenant's ID again, as confirmation. It is never filled in for you; an empty string sends no
   * confirmation, which the server refuses with `ConfirmationRequired`.
   * @throws {WardenError} `TenantNukeIncomplete` (503) when containers remain; see {@link WardenError.tenantNukeResult}.
   */
  nuke(tenantId: string, confirm: string): Promise<WardenTenantNukeResult> {
    return this.transport.json<WardenTenantNukeResult>('DELETE', `${this.path}/${enc(tenantId)}/nuke${wardenQueryString({ confirm })}`);
  }
}

/** A tenant's users, with nuke, session revocation, and effective permissions. */
export class WardenUserCollection extends WardenCollection<WardenUser, WardenUserRequest> {
  /**
   * Delete a user with its credentials, sessions, assignments, and request history (`DELETE users/{id}/nuke`).
   * System administrators and the tenant's `isTenantAdmin` users may nuke; nobody may nuke itself.
   */
  nuke(userId: string): Promise<WardenUserNukeResult> {
    return this.transport.json<WardenUserNukeResult>('DELETE', `${this.path}/${enc(userId)}/nuke`);
  }

  /** Revoke every session of a user (`DELETE users/{id}/sessions`). */
  revokeSessions(userId: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(userId)}/sessions`);
  }

  /**
   * Set or replace a user's SMB password (`PUT users/{id}/smb-password`): 12 to 256 characters, and not the login
   * password. It is never returned. SMB sessions made with the password before it end.
   */
  setSmbPassword(userId: string, password: string): Promise<WardenUser> {
    return this.transport.json<WardenUser>('PUT', `${this.path}/${enc(userId)}/smb-password`, { password });
  }

  /** Remove a user's SMB password (`DELETE users/{id}/smb-password`). SMB sessions made with it end. */
  removeSmbPassword(userId: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(userId)}/smb-password`);
  }

  /** A user's effective roles and grants. */
  permissions(userId: string): Promise<WardenEffectivePermissions> {
    return this.transport.json<WardenEffectivePermissions>('GET', `${this.path}/${enc(userId)}/permissions`);
  }
}

/**
 * The TLS client certificates of one credential (`/v1.0/tenants/{tenantId}/credentials/{credentialId}/certificates`),
 * for NFS over RPC-with-TLS. Create needs `certificatePem` (a certificate, never a private key); update changes only
 * `name` and `active`. At most 16 per credential; a thumbprint registered anywhere is refused with 409.
 */
export class WardenClientCertificateCollection extends WardenCollection<WardenClientCertificate, WardenClientCertificateRequest> {}

/** A tenant's credentials. Create and rotate return the secret key, which is never shown again. */
export class WardenCredentialCollection extends WardenCollection<WardenCredential, WardenCredentialRequest, WardenCredentialSecret> {
  /** The TLS client certificates registered on a credential. Sends no request. */
  certificates(credentialId: string): WardenClientCertificateCollection {
    if (!credentialId) throw new TypeError('credentialId is required');
    return new WardenClientCertificateCollection(this.transport, `${this.path}/${enc(credentialId)}/certificates`);
  }

  /** Issue a new secret key for a credential; the old one stops working. */
  rotate(credentialId: string): Promise<WardenCredentialSecret> {
    return this.transport.json<WardenCredentialSecret>('POST', `${this.path}/${enc(credentialId)}/rotate`);
  }

  /** A credential's effective roles and grants (capped by its owner's). */
  permissions(credentialId: string): Promise<WardenEffectivePermissions> {
    return this.transport.json<WardenEffectivePermissions>('GET', `${this.path}/${enc(credentialId)}/permissions`);
  }
}

/** A tenant's sessions: list them and revoke one. */
export class WardenSessionCollection extends WardenListCollection<WardenSession> {
  /** Revoke a session (`DELETE sessions/{id}`). */
  revoke(sessionId: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(sessionId)}`);
  }
}

/** A tenant's roles, with the built-in roles and cloning. */
export class WardenRoleCollection extends WardenCollection<WardenRole, WardenRoleRequest> {
  /** The built-in roles (`GET roles/builtin`), for example TenantAdmin, Editor, and Viewer. */
  builtIn(): Promise<WardenRole[]> {
    return this.transport.json<WardenRole[]>('GET', `${this.path}/builtin`);
  }

  /** Copy a role and its permissions into a new role (`POST roles/{id}/clone`). */
  clone(roleId: string, request: WardenRoleRequest): Promise<WardenRole> {
    return this.transport.json<WardenRole>('POST', `${this.path}/${enc(roleId)}/clone`, wardenRequestBody(request));
  }
}

/** Audit records, system-wide (`/v1.0/audit`) or for one tenant (`/v1.0/tenants/{id}/audit`). */
export class WardenAuditCollection extends WardenReadCollection<WardenAuditRecord, WardenAuditListQuery, WardenAuditQuery> {
  /** Delete one audit record. */
  delete(auditId: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(auditId)}`);
  }

  /** Delete every record matching a query (`POST .../delete`); resolves to the number deleted. */
  async deleteMatching(query: WardenAuditQuery): Promise<number> {
    const answer = await this.transport.json<{ deletedCount?: number }>('POST', `${this.path}/delete`, wardenRequestBody(query));
    return Number(answer?.deletedCount ?? 0);
  }

  /** Delete every record older than a time (`POST .../prune`); resolves to the number deleted. */
  async prune(olderThanUtc: Date | string): Promise<number> {
    const answer = await this.transport.json<{ deletedCount?: number }>('POST', `${this.path}/prune`, wardenRequestBody({ olderThanUtc }));
    return Number(answer?.deletedCount ?? 0);
  }
}

/** A tenant's containers in Warden's registry, with adopt, release, the RESP index, and file access. */
export class WardenContainerCollection extends WardenReadCollection<WardenContainer> {
  /** Register an existing node container with this tenant (`POST containers/adopt`). */
  adopt(backendName: string, name: string): Promise<WardenContainer> {
    return this.transport.json<WardenContainer>('POST', `${this.path}/adopt`, { backendName, name });
  }

  /** Remove a container from the registry without deleting it on the node (`POST containers/{id}/release`). */
  release(containerId: string): Promise<void> {
    return this.transport.empty('POST', `${this.path}/${enc(containerId)}/release`);
  }

  /** Set the container's RESP database index (`PUT containers/{id}/resp-index`). */
  setRespIndex(containerId: string, index: number): Promise<WardenContainer> {
    return this.transport.json<WardenContainer>('PUT', `${this.path}/${enc(containerId)}/resp-index`, { index });
  }

  /**
   * Offer the container to NFS and SMB clients, withdraw it, or let them only read (`PUT containers/{id}/file-access`).
   * Fields left unset keep their values; at least one is needed. Connected clients follow. Needs Update on the container.
   */
  setFileAccess(containerId: string, access: Partial<WardenContainerFileAccess>): Promise<WardenContainer> {
    return this.transport.json<WardenContainer>('PUT', `${this.path}/${enc(containerId)}/file-access`, wardenRequestBody(access));
  }
}

/** The protection policies a tenant may choose (`/v1.0/tenants/{id}/protection-policies`). */
export class WardenProtectionPolicyCollection extends WardenListCollection<WardenTenantProtectionPolicy> {}

/**
 * The files that NFS and SMB clients have open in a tenant's containers and the byte ranges they have locked
 * (`/v1.0/tenants/{tenantId}/file-protocols/holds`), the oldest first, and their release. Container names are the
 * tenant's; what a client holds elsewhere is neither listed nor released. Needs Admin on Tenant.
 */
export class WardenFileHoldCollection extends WardenListCollection<WardenFileHold, WardenFileHoldListQuery, WardenFileHoldQuery> {
  /**
   * Release one open file or lock (`id`), or everything a client holds in the tenant's containers (`clientId`)
   * (`POST .../release`).
   *
   * Meant for a client that is known to be gone: nothing checks that it is. A client that is still there loses its lock
   * or open file without being asked, and another client may change the file. An open takes its locks along. The call
   * takes up to about 10 seconds; what the server that serves the client has not answered by then is `pending`, and
   * that server does it when it can. Audited as `fileHoldsReleased`.
   * @throws {WardenError} The request names neither or both of the two, or the client ID of 32 zeros (400); nothing in
   * the tenant's containers matches any more (404); or no node answered (503), and the release may have been done.
   */
  release(request: WardenFileHoldReleaseRequest): Promise<WardenFileHoldReleaseResult> {
    return this.transport.json<WardenFileHoldReleaseResult>('POST', this.path + '/release', wardenRequestBody(request));
  }
}

/** A tenant's file-protocol settings (`/v1.0/tenants/{tenantId}/file-protocols`). */
export class WardenFileProtocols {
  /** Open files and locks of NFS and SMB clients in the tenant's containers. */
  readonly holds: WardenFileHoldCollection;

  /** @internal */
  constructor(
    private readonly transport: WardenTransport,
    /** The settings' path, for example `/v1.0/tenants/ten_1/file-protocols`. */
    readonly path: string,
  ) {
    this.holds = new WardenFileHoldCollection(transport, path + '/holds');
  }

  /** The tenant's NFS and SMB settings and what the system allows (`GET`). */
  get(): Promise<WardenTenantFileProtocols> {
    return this.transport.json<WardenTenantFileProtocols>('GET', this.path);
  }

  /** What connecting needs (`GET .../connect`): the methods in force, hosts, ports. Any principal of the tenant may read it. */
  getConnect(): Promise<WardenFileProtocolsConnect> {
    return this.transport.json<WardenFileProtocolsConnect>('GET', this.path + '/connect');
  }

  /**
   * Change the tenant's NFS and SMB settings (`PUT`); fields left unset keep their values.
   * @throws {WardenError} `BadRequest` (400) when NFS would be on with only AUTH_SYS, SMB would be on without a sign-in
   * method, or a method the system does not allow would be turned on.
   */
  update(request: WardenTenantFileProtocolsRequest): Promise<WardenTenantFileProtocols> {
    const body: Record<string, unknown> = {};
    if (request?.nfs) body.nfs = wardenRequestBody(request.nfs);
    if (request?.smb) body.smb = wardenRequestBody(request.smb);
    return this.transport.json<WardenTenantFileProtocols>('PUT', this.path, body);
  }
}

/** The principal mappings of one Kerberos realm (`.../kerberos-realms/{realmId}/principals`); there is no update. */
export class WardenKerberosPrincipalMapCollection extends WardenReadCollection<WardenKerberosPrincipalMap> {
  /**
   * Map a principal (without its realm) to a user (`PUT`).
   * @throws {WardenError} `Conflict` (409) when the principal is mapped already, `NotFound` (404) for an unknown user.
   */
  create(request: WardenKerberosPrincipalMapRequest): Promise<WardenKerberosPrincipalMap> {
    return this.transport.json<WardenKerberosPrincipalMap>('PUT', this.path, wardenRequestBody(request));
  }

  /** Remove a mapping. Throws {@link WardenError} when it does not exist. */
  delete(mapId: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(mapId)}`);
  }
}

/**
 * A tenant's Kerberos realms (`/v1.0/tenants/{tenantId}/kerberos-realms`), with the service keytab and principal
 * mappings. The keytab is never returned; a realm lists its entries instead.
 */
export class WardenKerberosRealmCollection extends WardenCollection<WardenKerberosRealm, WardenKerberosRealmRequest> {
  /**
   * Upload the realm's service keytab (`PUT .../keytab`, sent base64-encoded). An MIT keytab of at most 1 MiB that
   * holds an AES key of an `nfs/` or `cifs/` principal of the realm; it replaces any earlier keytab.
   */
  uploadKeytab(realmId: string, keytab: Uint8Array | ArrayBuffer): Promise<WardenKerberosRealm> {
    const bytes = keytab instanceof Uint8Array ? keytab : new Uint8Array(keytab);
    return this.uploadKeytabBase64(realmId, bytesToBase64(bytes));
  }

  /** Upload the realm's service keytab already encoded as base64. */
  uploadKeytabBase64(realmId: string, keytabBase64: string): Promise<WardenKerberosRealm> {
    return this.transport.json<WardenKerberosRealm>('PUT', `${this.path}/${enc(realmId)}/keytab`, { keytabBase64 });
  }

  /** Remove the realm's service keytab (`DELETE .../keytab`). */
  removeKeytab(realmId: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(realmId)}/keytab`);
  }

  /** The principal mappings of a realm. Sends no request. */
  principals(realmId: string): WardenKerberosPrincipalMapCollection {
    if (!realmId) throw new TypeError('realmId is required');
    return new WardenKerberosPrincipalMapCollection(this.transport, `${this.path}/${enc(realmId)}/principals`);
  }
}

/** Request history (`/v1.0/api/request-history`). */
export class WardenRequestHistoryCollection {
  /** The collection's path. */
  readonly path = '/v1.0/api/request-history';

  /** @internal */
  constructor(private readonly transport: WardenTransport) {}

  /** One page with `GET` and query parameters. */
  list(query?: WardenRequestHistoryListQuery): Promise<WardenEnumerationResult<WardenRequestHistoryEntry>> {
    return this.transport.page('GET', this.path + wardenQueryString(query));
  }

  /** One page with `POST .../enumerate`. */
  enumerate(query?: WardenRequestHistoryQuery): Promise<WardenEnumerationResult<WardenRequestHistoryEntry>> {
    return this.transport.page('POST', this.path + '/enumerate', wardenRequestBody(query ?? {}));
  }

  /** Every matching entry, page by page. */
  all(query?: WardenRequestHistoryQuery): AsyncGenerator<WardenRequestHistoryEntry, void, undefined> {
    return wardenPages((q: WardenRequestHistoryQuery) => this.enumerate(q), query ?? {});
  }

  /** Read one entry, or null when it does not exist. */
  read(id: string): Promise<WardenRequestHistoryEntry | null> {
    return this.transport.readOrNull(`${this.path}/${enc(id)}`);
  }

  /** Delete one entry. */
  delete(id: string): Promise<void> {
    return this.transport.empty('DELETE', `${this.path}/${enc(id)}`);
  }

  /** Delete every matching entry; resolves to the number deleted. */
  async deleteMatching(filter: WardenRequestHistoryFilter = {}): Promise<number> {
    const answer = await this.transport.json<{ deletedCount?: number }>('DELETE', this.path + wardenQueryString(filter));
    return Number(answer?.deletedCount ?? 0);
  }

  /**
   * Counts and average duration in time buckets.
   * @param bucketMinutes Bucket width in minutes.
   * @param fromUtc Start of the window (required by the server).
   * @param toUtc End of the window (required by the server).
   * @param filter Other filters.
   */
  summary(
    bucketMinutes: number,
    fromUtc: Date | string,
    toUtc: Date | string,
    filter: Omit<WardenRequestHistoryFilter, 'fromUtc' | 'toUtc'> = {},
  ): Promise<WardenRequestHistorySummary> {
    return this.transport.json('GET', `${this.path}/summary${wardenQueryString({ ...filter, bucketMinutes, fromUtc, toUtc })}`);
  }
}

/** The tenant-scoped collections of one tenant (`/v1.0/tenants/{tenantId}/...`). */
export class WardenTenantScope {
  /** Users. */
  readonly users: WardenUserCollection;
  /** Credentials. */
  readonly credentials: WardenCredentialCollection;
  /** Sessions. */
  readonly sessions: WardenSessionCollection;
  /** Roles. */
  readonly roles: WardenRoleCollection;
  /** Permissions. */
  readonly permissions: WardenCollection<WardenPermission, WardenPermissionRequest>;
  /** Role-permission maps. */
  readonly rolePermissionMaps: WardenCollection<WardenRolePermissionMap, WardenRolePermissionMapRequest>;
  /** User role assignments. */
  readonly userRoleAssignments: WardenCollection<WardenUserRoleAssignment, WardenUserRoleAssignmentRequest>;
  /** User role maps. */
  readonly userRoleMaps: WardenCollection<WardenUserRoleMap, WardenUserRoleMapRequest>;
  /** Credential scope assignments. */
  readonly credentialScopeAssignments: WardenCollection<WardenCredentialScopeAssignment, WardenCredentialScopeAssignmentRequest>;
  /** The tenant's audit records. */
  readonly audit: WardenAuditCollection;
  /** The tenant's containers in Warden's registry. */
  readonly containers: WardenContainerCollection;
  /** The protection policies the tenant may choose for its containers. */
  readonly protectionPolicies: WardenProtectionPolicyCollection;
  /** The tenant's file-protocol (NFS) settings. */
  readonly fileProtocols: WardenFileProtocols;
  /** The tenant's Kerberos realms, keytabs, and principal mappings. */
  readonly kerberosRealms: WardenKerberosRealmCollection;

  /** @internal */
  constructor(
    transport: WardenTransport,
    /** The tenant's ID. */
    readonly tenantId: string,
  ) {
    const base = `/v1.0/tenants/${enc(tenantId)}`;
    this.users = new WardenUserCollection(transport, base + '/users');
    this.credentials = new WardenCredentialCollection(transport, base + '/credentials');
    this.sessions = new WardenSessionCollection(transport, base + '/sessions');
    this.roles = new WardenRoleCollection(transport, base + '/roles');
    this.permissions = new WardenCollection(transport, base + '/permissions');
    this.rolePermissionMaps = new WardenCollection(transport, base + '/rolepermissionmaps');
    this.userRoleAssignments = new WardenCollection(transport, base + '/userroleassignments');
    this.userRoleMaps = new WardenCollection(transport, base + '/userrolemaps');
    this.credentialScopeAssignments = new WardenCollection(transport, base + '/credentialscopeassignments');
    this.audit = new WardenAuditCollection(transport, base + '/audit');
    this.containers = new WardenContainerCollection(transport, base + '/containers');
    this.protectionPolicies = new WardenProtectionPolicyCollection(transport, base + '/protection-policies');
    this.fileProtocols = new WardenFileProtocols(transport, base + '/file-protocols');
    this.kerberosRealms = new WardenKerberosRealmCollection(transport, base + '/kerberos-realms');
  }
}

// ------------------------------------------------------------------------------------- client

/** Options for {@link WardenManagementClient}. */
export interface WardenManagementClientOptions {
  /**
   * Authentication: options, or an authenticator shared with another client. Token routes are called on the
   * management base URL unless `tokenBaseUrl` says otherwise. Mutually exclusive with `apiKey`.
   */
  auth?: PepperXAuthOptions | PepperXAuthenticator;
  /** An administrator API key, sent as `x-api-key` (management port only). Mutually exclusive with `auth`. */
  apiKey?: string;
  /** Request timeout in milliseconds. Default 100000. */
  timeoutMs?: number;
  /** Custom fetch implementation, for environments without a global one. */
  fetch?: typeof globalThis.fetch;
}

/**
 * Typed client for PepperX.Warden's management API.
 *
 * Failures raise {@link WardenError} (a {@link PepperXError}); reads of missing records resolve to `null`.
 *
 * @example
 * ```ts
 * const warden = new WardenManagementClient('http://127.0.0.1:9000', { auth: { email, password } });
 * const tenant = await warden.tenants.create({ name: 'acme' });
 * const users = warden.tenant(tenant.id).users;
 * for await (const user of users.all()) console.log(user.email);
 * ```
 */
export class WardenManagementClient {
  /** Base URL of the management API. */
  readonly baseUrl: string;
  /** The authenticator applied to every request, or null (API key or no credentials). */
  readonly authenticator: PepperXAuthenticator | null;
  /** Accounts (`/v1.0/accounts`). */
  readonly accounts: WardenCollection<WardenAccount, WardenAccountRequest>;
  /** System administrators (`/v1.0/admins`). */
  readonly administrators: WardenCollection<WardenAdministrator, WardenAdministratorRequest>;
  /** Tenants (`/v1.0/tenants`). */
  readonly tenants: WardenTenantCollection;
  /** System-wide audit records (`/v1.0/audit`). */
  readonly audit: WardenAuditCollection;
  /** Request history (`/v1.0/api/request-history`). */
  readonly requestHistory: WardenRequestHistoryCollection;

  private readonly transport: WardenTransport;

  /**
   * @param baseUrl Management base URL, for example `http://127.0.0.1:9000`.
   * @param options Authentication (`auth` or `apiKey`), timeout, and fetch overrides.
   */
  constructor(baseUrl: string, options: WardenManagementClientOptions = {}) {
    if (!baseUrl) throw new Error('baseUrl is required.');
    if (options.auth && options.apiKey) throw new Error('Pass auth or apiKey, not both.');
    this.baseUrl = baseUrl.replace(/\/+$/, '');
    const impl = options.fetch ?? globalThis.fetch;
    if (!impl) throw new Error('No fetch implementation is available; pass one via options.fetch.');
    const fetchImpl = impl.bind(globalThis);
    if (options.auth instanceof PepperXAuthenticator) {
      this.authenticator = options.auth;
    } else if (options.auth) {
      const authenticator = new PepperXAuthenticator(options.auth, { fetch: fetchImpl, tokenBaseUrl: this.baseUrl });
      this.authenticator = authenticator.mode === 'none' ? null : authenticator;
    } else {
      this.authenticator = null;
    }
    this.transport = new WardenTransport(this.baseUrl, fetchImpl, this.authenticator, options.apiKey ?? null, options.timeoutMs ?? 100000);
    this.accounts = new WardenCollection(this.transport, '/v1.0/accounts');
    this.administrators = new WardenCollection(this.transport, '/v1.0/admins');
    this.tenants = new WardenTenantCollection(this.transport, '/v1.0/tenants');
    this.audit = new WardenAuditCollection(this.transport, '/v1.0/audit');
    this.requestHistory = new WardenRequestHistoryCollection(this.transport);
  }

  /** The collections of one tenant. */
  tenant(tenantId: string): WardenTenantScope {
    if (!tenantId) throw new Error('tenantId is required.');
    return new WardenTenantScope(this.transport, tenantId);
  }

  // --------------------------------------------------------------------- health

  /** `GET /v1.0/api/health` (no authentication). */
  async health(): Promise<WardenHealth> {
    const response = await this.transport.send('GET', '/v1.0/api/health', undefined, false);
    if (!response.ok) throw await WardenError.fromResponse(response);
    return reviveDates<WardenHealth>(await response.json());
  }

  /** `GET /v1.0/api/ready` (no authentication). Resolves on 503 too; check `ready`. */
  async ready(): Promise<WardenReadiness> {
    const response = await this.transport.send('GET', '/v1.0/api/ready', undefined, false);
    if (!response.ok && response.status !== 503) throw await WardenError.fromResponse(response);
    return reviveDates<WardenReadiness>(await response.json());
  }

  /** The OpenAPI document (`GET /openapi.json`), as raw JSON. */
  async openApi(): Promise<Record<string, unknown>> {
    const response = await this.transport.send('GET', '/openapi.json', undefined, false);
    if (!response.ok) throw await WardenError.fromResponse(response);
    return (await response.json()) as Record<string, unknown>;
  }

  // --------------------------------------------------------------------- tokens

  /** Issue a session token with an email and password. Pass the tenant for a user; omit it for an administrator. */
  issueToken(email: string, password: string, tenantId?: string): Promise<TokenResult> {
    return this.tokenRoutes().issueWithPassword(email, password, tenantId);
  }

  /** Exchange a credential's keys for a session token. */
  issueCredentialToken(accessKey: string, secretKey: string, tenantId?: string): Promise<TokenResult> {
    return this.tokenRoutes().issueWithKeys(accessKey, secretKey, tenantId);
  }

  /** Refresh a session token; the old token stops working. */
  refreshToken(token: string): Promise<TokenResult> {
    return this.tokenRoutes().refresh(token);
  }

  /** Revoke a session token's session. */
  revokeToken(token: string): Promise<void> {
    return this.tokenRoutes().revoke(token);
  }

  /** Check a session token: true when valid, false on 401. */
  validateToken(token: string): Promise<boolean> {
    return this.tokenRoutes().validate(token);
  }

  /** Describe a session token's principal, tenant, and expiry. */
  tokenDetails(token: string): Promise<TokenDetails> {
    return this.tokenRoutes().details(token);
  }

  /** Describe the caller as this client authenticates (`GET /v1.0/whoami`). */
  async whoAmI(): Promise<TokenDetails> {
    const response = await this.transport.send('GET', '/v1.0/whoami');
    if (!response.ok) throw await WardenError.fromResponse(response);
    return toTokenDetails(await response.json());
  }

  /** Revoke this client's managed session, if any, and forget its token. */
  async logout(): Promise<void> {
    if (this.authenticator) await this.authenticator.signOut();
  }

  // --------------------------------------------------------------------- system

  /**
   * Reconciliation findings (`GET /v1.0/containers/findings`): differences between Warden's container registry and
   * the node.
   * @param refresh Run a reconciliation pass first.
   */
  containerFindings(query?: WardenListQuery, refresh?: boolean): Promise<WardenEnumerationResult<WardenReconcileFinding>> {
    return this.transport.page('GET', '/v1.0/containers/findings' + wardenQueryString({ ...(query ?? {}), refresh }));
  }

  /** Every reconciliation finding, page by page. `refresh` applies to the first page only. */
  allContainerFindings(query?: WardenListQuery, refresh?: boolean): AsyncGenerator<WardenReconcileFinding, void, undefined> {
    let first = true;
    return wardenPages((q: WardenListQuery) => {
      const page = this.containerFindings(q, first ? refresh : undefined);
      first = false;
      return page;
    }, query ?? {});
  }

  /** Which tenants may choose a protection policy (`GET /v1.0/protection-policies/{id}/publication`); system administrators. */
  getPolicyPublication(policyId: string): Promise<WardenProtectionPolicyPublication> {
    return this.transport.json('GET', `/v1.0/protection-policies/${enc(policyId)}/publication`);
  }

  /** Replace which tenants may choose a protection policy; system administrators. Containers that follow it keep it. */
  publishPolicy(policyId: string, request: WardenProtectionPolicyPublicationRequest): Promise<WardenProtectionPolicyPublication> {
    return this.transport.json('PUT', `/v1.0/protection-policies/${enc(policyId)}/publication`, wardenRequestBody(request));
  }

  /** Warden's settings (`GET /v1.0/settings`), secrets masked, as raw JSON. */
  getSettings(): Promise<Record<string, unknown>> {
    return this.rawJson('GET', '/v1.0/settings');
  }

  /**
   * Change settings (`PUT /v1.0/settings`) with a partial settings object. The answer says which changes applied live
   * and which need a restart.
   */
  async updateSettings(partial: Record<string, unknown>): Promise<WardenSettingsUpdateResult> {
    const response = await this.transport.send('PUT', '/v1.0/settings', partial);
    if (!response.ok) throw await WardenError.fromResponse(response);
    const data = (await response.json()) as Record<string, any>;
    return {
      settings: data.settings ?? {},
      appliedLive: data.appliedLive ?? [],
      restartRequired: data.restartRequired ?? [],
      warnings: data.warnings ?? [],
      persisted: data.persisted === true,
    };
  }

  /**
   * The settings paths that environment variables override (`overriddenFields` in `GET /v1.0/settings`), for example
   * `DataPlane.S3Protocol.BaseDomains` when `PEPPERX_WARDEN_S3_BASE_DOMAINS` is set. A change to one of them is saved
   * but does not take effect while the variable is set.
   */
  async getOverriddenFields(): Promise<string[]> {
    const settings = await this.getSettings();
    const fields = settings.overriddenFields;
    return Array.isArray(fields) ? fields.map(String) : [];
  }

  /** The S3 data plane's settings (`dataPlane.s3Protocol` of `GET /v1.0/settings`). */
  async getS3ProtocolSettings(): Promise<WardenS3ProtocolSettings> {
    const settings = await this.getSettings();
    const dataPlane = (settings.dataPlane ?? {}) as Record<string, unknown>;
    return toS3ProtocolSettings((dataPlane.s3Protocol ?? {}) as Record<string, unknown>);
  }

  /**
   * Change the S3 data plane's settings (`PUT /v1.0/settings` with `{"dataPlane":{"s3Protocol":{...}}}`); only the
   * fields set are sent, and the section applies live.
   * @throws {WardenError} `InvalidSettings` (400) for a refused value; {@link WardenError.fieldErrors} names the field.
   */
  updateS3ProtocolSettings(update: WardenS3ProtocolSettingsUpdate): Promise<WardenSettingsUpdateResult> {
    return this.updateSettings({ dataPlane: { s3Protocol: wardenRequestBody(update) } });
  }

  /** The file-protocol settings (`files` of `GET /v1.0/settings`). */
  async getFilesSettings(): Promise<WardenFilesSettings> {
    const settings = await this.getSettings();
    return toFilesSettings((settings.files ?? {}) as Record<string, unknown>);
  }

  /**
   * Change the file-protocol settings (`PUT /v1.0/settings` with `{"files":{...}}`); only the fields set are sent, and
   * the section applies live.
   * @throws {WardenError} `InvalidSettings` (400) for a refused value; {@link WardenError.fieldErrors} names the field.
   */
  updateFilesSettings(update: WardenFilesSettingsUpdate): Promise<WardenSettingsUpdateResult> {
    return this.updateSettings({ files: wardenRequestBody(update) });
  }

  /** The NFS listener's settings (`dataPlane.nfs` of `GET /v1.0/settings`). */
  async getNfsSettings(): Promise<WardenNfsSettings> {
    const settings = await this.getSettings();
    const dataPlane = (settings.dataPlane ?? {}) as Record<string, unknown>;
    return toNfsSettings((dataPlane.nfs ?? {}) as Record<string, unknown>);
  }

  /**
   * Change the NFS listener's settings (`PUT /v1.0/settings` with `{"dataPlane":{"nfs":{...}}}`); only the fields set
   * are sent. Everything but `serverHostnames` needs a restart.
   * @throws {WardenError} `InvalidSettings` (400) for a refused value; {@link WardenError.fieldErrors} names the field.
   */
  updateNfsSettings(update: WardenNfsSettingsUpdate): Promise<WardenSettingsUpdateResult> {
    const nfs = wardenRequestBody(update);
    if (update.proxyProtocol) nfs.proxyProtocol = wardenRequestBody(update.proxyProtocol);
    return this.updateSettings({ dataPlane: { nfs } });
  }

  /** The SMB listener's settings (`dataPlane.smb` of `GET /v1.0/settings`). */
  async getSmbSettings(): Promise<WardenSmbSettings> {
    const settings = await this.getSettings();
    const dataPlane = (settings.dataPlane ?? {}) as Record<string, unknown>;
    return toWardenSmbSettings((dataPlane.smb ?? {}) as Record<string, unknown>);
  }

  /**
   * Change the SMB listener's settings (`PUT /v1.0/settings` with `{"dataPlane":{"smb":{...}}}`); only the fields set
   * are sent. Everything but `serverHostnames` needs a restart.
   * @throws {WardenError} `InvalidSettings` (400) for a refused value; {@link WardenError.fieldErrors} names the field.
   */
  updateSmbSettings(update: WardenSmbSettingsUpdate): Promise<WardenSettingsUpdateResult> {
    const smb = wardenRequestBody(update);
    if (update.proxyProtocol) smb.proxyProtocol = wardenRequestBody(update.proxyProtocol);
    return this.updateSettings({ dataPlane: { smb } });
  }

  /** Ask Warden to drain and exit (`POST /v1.0/restart`); a supervisor is expected to start it again. */
  restart(): Promise<void> {
    return this.transport.empty('POST', '/v1.0/restart');
  }

  private async rawJson(method: string, path: string): Promise<Record<string, unknown>> {
    const response = await this.transport.send(method, path);
    if (!response.ok) throw await WardenError.fromResponse(response);
    return (await response.json()) as Record<string, unknown>;
  }

  private tokenRoutes(): TokenRoutes {
    const base = this.authenticator?.options.tokenBaseUrl ?? this.baseUrl;
    return new TokenRoutes(base.replace(/\/+$/, ''), this.transport.fetchImpl);
  }
}
