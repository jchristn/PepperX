/**
 * The dashboard's single point of backend access.
 *
 * Views call named methods here rather than building URLs or calling fetch directly, so paging,
 * filtering, and error shapes stay consistent across the app. PepperX is unauthenticated, so there
 * are no credentials to attach.
 */

import { encodeBase64, keyBody, keyQuery, resolveKey } from './keys.js';
import { toFileHold, toReleaseResult } from './fileHolds.js';
import { REST_USER_METADATA_PREFIX } from './objectAttributes.js';

export { keyQuery };

/**
 * The query string of a `/command` call: a non-empty text key stays in `?key=` as before M24; the empty
 * key and binary keys travel in the body (see {@link commandBody}), because a query parameter cannot tell
 * `""` from "no key".
 */
export function commandQuery(key) {
  const resolved = resolveKey(key);
  return resolved && resolved.text !== undefined && resolved.text !== '' ? `?${keyQuery(resolved.text)}` : '';
}

/**
 * The body of a `/command` call: `{ Command, Arguments, ArgumentEncoding? }` plus `"Key": ""` for the empty
 * key or `KeyBase64` for a binary key (M24.6). A keyless command (null key) carries neither.
 */
export function commandBody(key, command, args = [], { argumentEncoding } = {}) {
  const body = { Command: command, Arguments: args };
  if (argumentEncoding) body.ArgumentEncoding = argumentEncoding;
  const resolved = resolveKey(key);
  if (resolved && !(resolved.text !== undefined && resolved.text !== '')) Object.assign(body, keyBody(key));
  return body;
}

/**
 * A transaction command or watch entry with its key fields in wire form: an entry that gives `key` (any
 * key reference) gets `Key` or `KeyBase64` in its place; an entry already in wire form is unchanged.
 */
export function normalizeKeyFields(entry) {
  if (!entry || !Object.prototype.hasOwnProperty.call(entry, 'key')) return entry;
  const { key, ...rest } = entry;
  return { ...rest, ...keyBody(key) };
}

/** A normalized API error carrying the server's typed classification. */
export class ApiError extends Error {
  constructor(status, errorType, message, body = null) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.errorType = errorType;
    this.body = body;
    /** True when the server answered `x-pepperx-delete-marker: true` (a delete marker read by its version ID). */
    this.deleteMarker = undefined;
    /** The numbers and names behind a refusal (`Context` of a 409), so a dialog can say them in the reader's language. */
    this.context = null;
  }

  /** Whether the failure looks like the server being unreachable rather than rejecting a request. */
  get isNetworkError() {
    return this.status === 0;
  }
}

/**
 * Request headers for the optional write-time expiry. At most one option may be set; the server
 * rejects a write carrying more than one with 400, so callers pass only the one the operator chose.
 */
export function expiryHeaders({ ttlSeconds, expiresUtc, noExpiry } = {}) {
  const headers = {};
  if (ttlSeconds !== undefined && ttlSeconds !== null) headers['x-pepperx-ttl-seconds'] = String(ttlSeconds);
  if (expiresUtc) headers['x-pepperx-expires-utc'] = expiresUtc;
  if (noExpiry) headers['x-pepperx-no-expiry'] = 'true';
  return headers;
}

/** Build a query string from a plain object, dropping empty values. */
export function buildQuery(params = {}) {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value === undefined || value === null || value === '') continue;
    search.append(key, String(value));
  }
  const text = search.toString();
  return text ? `?${text}` : '';
}

/**
 * Normalize the server's enumeration envelope into one paging shape used by every table.
 */
function toPage(payload) {
  return {
    items: payload?.Objects ?? [],
    totalCount: payload?.TotalRecords ?? 0,
    remaining: payload?.RecordsRemaining ?? 0,
    continuationToken: payload?.ContinuationToken ?? null,
    endOfResults: payload?.EndOfResults ?? true,
    maxResults: payload?.MaxResults ?? 100,
  };
}

/** Translate the dashboard's filter state into the server's enumeration query body. */
export function toEnumerationBody(filters = {}) {
  const body = {
    MaxResults: filters.pageSize ?? 25,
    Skip: filters.skip ?? 0,
    Ordering: filters.ordering ?? 'CreatedDescending',
    CaseInsensitive: filters.caseInsensitive ?? false,
  };
  if (filters.prefix) body.Prefix = filters.prefix;
  if (filters.suffix) body.Suffix = filters.suffix;
  if (filters.labels?.length) body.Labels = filters.labels;
  if (filters.tags && Object.keys(filters.tags).length > 0) body.Tags = filters.tags;
  if (filters.containers?.length) body.Containers = filters.containers;
  if (filters.createdAfterUtc) body.CreatedAfterUtc = filters.createdAfterUtc;
  if (filters.createdBeforeUtc) body.CreatedBeforeUtc = filters.createdBeforeUtc;
  if (filters.valueTypes?.length) body.ValueTypes = filters.valueTypes;
  return body;
}

/** Content type of a structured-value envelope (D12): the JSON a read of a hash, list, stream, ... returns. */
export const ENVELOPE_CONTENT_TYPE = 'application/vnd.pepperx.value+json';

/** How many bytes of a string value the object viewer reads; the rest is offered as a download. */
export const STRING_PREVIEW_BYTES = 65536;

/**
 * Whether an error is the server saying it does not know a command (for example `FT.SEARCH` on a node
 * built before the Query Engine was integrated). Views use this to explain rather than show raw text.
 */
export function isUnknownCommandError(error) {
  return Boolean(
    error && error.errorType === 'CommandError' && /unknown command/i.test(String(error.message || '')),
  );
}

/**
 * Whether an error is the server refusing FT.CREATE because the container maps to a RESP database other
 * than 0 (Redis's "Cannot create index on db != 0").
 */
export function isIndexDbZeroError(error) {
  return Boolean(error && /cannot create index on db != 0/i.test(String(error.message || '')));
}

/** Whether an error means the route itself does not exist on this node (an older build). */
export function isMissingRouteError(error) {
  if (!error) return false;
  if (error.status === 405) return true;
  return error.status === 404 && /no matching route/i.test(String(error.message || ''));
}

/**
 * Normalize the backup listing envelope (same shape as the object enumeration) into the paging shape
 * every table uses, keeping the continuation token for the next page.
 */
function toBackupPage(payload) {
  return {
    items: payload?.Objects ?? [],
    totalCount: payload?.TotalRecords ?? 0,
    remaining: payload?.RecordsRemaining ?? 0,
    continuationToken: payload?.ContinuationToken ?? null,
    endOfResults: payload?.EndOfResults ?? true,
  };
}

/** The rules by which the 0.7.0 upgrade renamed a key (F20), in the order the server applies them. */
export const KEY_RENAME_RULES = ['LeadingSlash', 'EmptySegment', 'DotSegment', 'NulByte', 'LongComponent', 'FileDirectoryClash', 'TargetTaken'];

/** Versioning states a container can be in (S3_VERSIONING_PLAN.md D5). */
export const VERSIONING_STATES = ['Unversioned', 'Enabled', 'Suspended'];

/** Retention bounds the server enforces (S3_VERSIONING_PLAN.md, Appendix: REST contract). */
export const RETENTION_LIMITS = {
  noncurrentDays: { min: 1, max: 36500 },
  newerNoncurrentVersions: { min: 1, max: 100 },
};

/** Whether a container keeps versions: enabled, or suspended (its older versions are still there). */
export function isVersioned(container) {
  const state = container?.VersioningState;
  return state === 'Enabled' || state === 'Suspended';
}

/**
 * The query-string suffix for a version ID (`&versionId=...`), or nothing. A null version is addressed by the
 * literal `null`, as on S3, so a caller passes the string `'null'` for it; `undefined` and `''` mean "the current
 * version".
 */
export function versionQuery(versionId) {
  if (versionId === undefined || versionId === '') return '';
  return `&versionId=${encodeURIComponent(versionId === null ? 'null' : versionId)}`;
}

/** The version ID a listing row is addressed by: its `VersionId`, or the literal `null` for a null version. */
export function versionIdOf(version) {
  const id = version?.VersionId;
  return id === undefined || id === null || id === '' ? 'null' : String(id);
}

/**
 * Whether an error is the server refusing to read a delete marker by its version ID: `405` with
 * `x-pepperx-delete-marker: true`. Only meaningful for a request that named a version.
 */
export function isDeleteMarkerError(error) {
  return Boolean(error && error.status === 405 && error.deleteMarker !== false);
}

/**
 * Normalize a version page (`GET /containers/{c}/versions`) into the shape the version tables use. The server
 * pages by key and version markers, not by count, so there is no total.
 */
export function toVersionPage(payload) {
  return {
    items: payload?.Versions ?? [],
    commonPrefixes: payload?.CommonPrefixes ?? [],
    isTruncated: Boolean(payload?.IsTruncated),
    nextKeyMarker: payload?.NextKeyMarker ?? null,
    nextVersionIdMarker: payload?.NextVersionIdMarker ?? null,
    maxResults: payload?.MaxResults ?? null,
  };
}

/**
 * Turn whatever `GET /containers/{c}/indexes` answers (an array of names, an array of index objects, or
 * an envelope holding either) into a sorted list of index names.
 */
export function toIndexNames(payload) {
  const list = Array.isArray(payload) ? payload : payload?.Indexes ?? payload?.Objects ?? payload?.Reply ?? [];
  return list
    .map((entry) =>
      typeof entry === 'string' ? entry : entry?.Name ?? entry?.IndexName ?? entry?.index_name ?? null,
    )
    .filter((name) => typeof name === 'string' && name.length > 0)
    .sort((a, b) => a.localeCompare(b));
}

/**
 * The dev-only analytics mock scenario, or null. On in a development build when
 * `localStorage['pepperx.analyticsMock']` is set (`true`/`data`, `empty`, `disabled`, `partial`,
 * `nokeys`), `?analyticsMock=` is in the page URL, or `VITE_PEPPERX_ANALYTICS_MOCK` is set. A production
 * build compiles this to `null`, so the mock module is never bundled.
 */
export function analyticsMockScenario() {
  if (!import.meta.env.DEV) return null;
  let value = null;
  try {
    value = new URLSearchParams(window.location.search).get('analyticsMock') || window.localStorage.getItem('pepperx.analyticsMock');
  } catch {
    value = null;
  }
  value = value || import.meta.env.VITE_PEPPERX_ANALYTICS_MOCK || null;
  if (!value || value === '0' || value === 'false' || value === 'off') return null;
  return value === 'true' || value === '1' ? 'data' : value;
}

/** The body of a schedule: empty keep rules are left out. */
function scheduleBody({ cron, keepLast, keepHourly, keepDaily, keepWeekly, enabled = true }) {
  const body = { Cron: cron, Enabled: Boolean(enabled) };
  const keep = { KeepLast: keepLast, KeepHourly: keepHourly, KeepDaily: keepDaily, KeepWeekly: keepWeekly };
  for (const [field, value] of Object.entries(keep)) {
    if (value !== undefined && value !== null && value !== '') body[field] = Number(value);
  }
  return body;
}

/** Client for a single PepperX node. */
export default class ApiClient {
  constructor(baseUrl) {
    this.baseUrl = (baseUrl || '').replace(/\/+$/, '');
  }

  // ------------------------------------------------------------------ core

  async _request(method, path, { body, headers = {}, raw = false, signal } = {}) {
    const init = { method, headers: { ...headers }, signal };

    // ArrayBuffer.isView, not instanceof Uint8Array: a byte array from another realm (a worker, a test
    // environment) must still go out as bytes rather than be serialized as JSON.
    if (body !== undefined && body !== null && !(body instanceof Blob) && !ArrayBuffer.isView(body)) {
      init.headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    } else if (body !== undefined && body !== null) {
      init.body = body;
    }

    let response;
    try {
      response = await fetch(this.baseUrl + path, init);
    } catch (error) {
      throw new ApiError(0, 'Unreachable', `Could not reach ${this.baseUrl}: ${error.message}`);
    }

    if (!response.ok) {
      const text = await response.text().catch(() => '');
      let errorType = 'InternalError';
      let message = `Request failed with status ${response.status}.`;
      let context = null;
      try {
        const parsed = JSON.parse(text);
        if (parsed?.Error) errorType = parsed.Error;
        if (parsed?.Message) message = parsed.Message;
        if (parsed?.Context && typeof parsed.Context === 'object') context = parsed.Context;
      } catch {
        // Not a typed payload; keep the status-derived message.
      }
      const error = new ApiError(response.status, errorType, message, text || null);
      error.context = context;
      const marker = response.headers?.get?.('x-pepperx-delete-marker');
      if (marker !== null && marker !== undefined) error.deleteMarker = marker.toLowerCase() === 'true';
      throw error;
    }

    if (raw) return response;
    if (response.status === 204) return null;

    const text = await response.text();
    return text ? JSON.parse(text) : null;
  }

  /** The bytes at one of this client's own URLs ({@link objectUrl}, {@link snapshotObjectUrl}), to save as a file. */
  async fetchBlob(url) {
    const response = await this._request('GET', url.slice(this.baseUrl.length), { raw: true });
    return response.blob();
  }

  // ---------------------------------------------------------------- health

  /** Validate that the configured URL points at a live PepperX node. */
  async validate() {
    const info = await this._request('GET', '/');
    if (!info || info.Name !== 'PepperX') {
      throw new ApiError(0, 'Unreachable', 'That URL responded, but it is not a PepperX node.');
    }
    return info;
  }

  serverInfo() {
    return this._request('GET', '/');
  }

  // --------------------------------------------------------------- storage

  /** One page of an administration list: `pageSize` and `skip` beside the filters that the route names. */
  async _storageList(path, { pageSize = 25, skip = 0, ...filters } = {}) {
    return toPage(await this._request('GET', `${path}${buildQuery({ maxResults: pageSize, skip: skip || undefined, ...filters })}`));
  }

  _storageAction(kind, id, action) {
    return this._request('POST', `/v1.0/admin/storage/${kind}/${encodeURIComponent(id)}/${action}`);
  }

  /** Controllers and storage nodes; `role` is `Controller` or `StorageNode`. */
  clusterMembers(query = {}) {
    return this._storageList('/v1.0/admin/cluster', query);
  }

  /** Whether stored data is safe, and the numbers behind the answer. */
  storageHealth() {
    return this._request('GET', '/v1.0/admin/storage/health');
  }

  storageNodes(query = {}) {
    return this._storageList('/v1.0/admin/storage/nodes', query);
  }

  storageNode(id) {
    return this._request('GET', `/v1.0/admin/storage/nodes/${encodeURIComponent(id)}`);
  }

  storageVolumes(query = {}) {
    return this._storageList('/v1.0/admin/storage/volumes', query);
  }

  /** Drain a storage node (`nodes`) or a volume (`volumes`); answers the job that moves its data. */
  drainStorage(kind, id) {
    return this._storageAction(kind, id, 'drain');
  }

  /** Take a storage node or volume back into use. It also stops a drain. */
  undrainStorage(kind, id) {
    return this._storageAction(kind, id, 'undrain');
  }

  /**
   * Remove a storage node or volume for good. Without `confirmDataLoss` the server refuses with
   * `DataLossConfirmationRequired` and the numbers when data on it is not rebuilt elsewhere.
   */
  retireStorage(kind, id, { confirmDataLoss = false } = {}) {
    return this._storageAction(kind, id, `retire${confirmDataLoss ? '?confirmDataLoss=true' : ''}`);
  }

  protectionPolicies(query = {}) {
    return this._storageList('/v1.0/admin/storage/policies', query);
  }

  createProtectionPolicy(policy) {
    return this._request('POST', '/v1.0/admin/storage/policies', { body: policy });
  }

  /** Change the given fields; `Reprotect: true` also rewrites what is stored already. */
  updateProtectionPolicy(id, fields) {
    return this._request('PUT', `/v1.0/admin/storage/policies/${encodeURIComponent(id)}`, { body: fields });
  }

  deleteProtectionPolicy(id) {
    return this._request('DELETE', `/v1.0/admin/storage/policies/${encodeURIComponent(id)}`);
  }

  containerProtection(name) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(name)}/protection`);
  }

  /** Replace the protection of a container: always send the policy (null follows the default) and the flag together. */
  updateContainerProtection(name, { PolicyId = null, Volatile = false, Reprotect = false } = {}) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/protection`, { body: { PolicyId, Volatile, Reprotect } });
  }

  storageJobs(query = {}) {
    return this._storageList('/v1.0/admin/storage/jobs', query);
  }

  storageJob(id) {
    return this._request('GET', `/v1.0/admin/storage/jobs/${encodeURIComponent(id)}`);
  }

  retryStorageJob(id) {
    return this._storageAction('jobs', id, 'retry');
  }

  cancelStorageJob(id) {
    return this._storageAction('jobs', id, 'cancel');
  }

  // ------------------------------------------------------------------ jobs

  /** One page of jobs of every kind: `kind`, `state`, `container` (a name), `parentJobId`, and `scheduleId` filter them. */
  jobs(query = {}) {
    return this._storageList('/v1.0/admin/jobs', query);
  }

  /** The same list from a `JobQuery` body; empty fields are left out, because the server refuses unknown ones. */
  async enumerateJobs({ kind, state, container, tenantId, parentJobId, scheduleId, pageSize = 25, skip = 0, continuationToken, ordering, createdAfterUtc, createdBeforeUtc } = {}) {
    const fields = {
      Kind: kind,
      State: state,
      Container: container,
      TenantId: tenantId,
      ParentJobId: parentJobId,
      ScheduleId: scheduleId,
      MaxResults: pageSize,
      Skip: skip,
      ContinuationToken: continuationToken,
      Ordering: ordering,
      CreatedAfterUtc: createdAfterUtc,
      CreatedBeforeUtc: createdBeforeUtc,
    };
    const body = Object.fromEntries(Object.entries(fields).filter(([, value]) => value !== undefined && value !== null && value !== ''));
    return toPage(await this._request('POST', '/v1.0/admin/jobs/enumerate', { body }));
  }

  /** Pending and failed jobs, the lag, and the same per kind with units per second. */
  jobSummary() {
    return this._request('GET', '/v1.0/admin/jobs/summary');
  }

  /** Every kind of job: its unit, whether it can be cancelled or retried, and whether it is a data protection kind. */
  jobKinds() {
    return this._request('GET', '/v1.0/admin/jobs/kinds');
  }

  job(id) {
    return this._request('GET', `/v1.0/admin/jobs/${encodeURIComponent(id)}`);
  }

  /** 409 Conflict when the kind cannot be cancelled or the job has ended. */
  cancelJob(id) {
    return this._request('POST', `/v1.0/admin/jobs/${encodeURIComponent(id)}/cancel`);
  }

  /** Queue a Failed job again (202); any other state answers 409 Conflict. */
  retryJob(id) {
    return this._request('POST', `/v1.0/admin/jobs/${encodeURIComponent(id)}/retry`);
  }

  jobSchedules() {
    return this._request('GET', '/v1.0/admin/jobs/schedules');
  }

  /** One schedule, by its ID (`jsc_...`) or its name. */
  jobSchedule(idOrName) {
    return this._request('GET', `/v1.0/admin/jobs/schedules/${encodeURIComponent(idOrName)}`);
  }

  /**
   * Change a schedule: `{ Enabled }`, `{ IntervalSeconds }` (1 to 2592000), `{ Cron }`, or `{ Reset: true }` (back to its
   * defaults). An interval and a cron expression are never sent together.
   */
  updateJobSchedule(idOrName, request) {
    return this._request('PUT', `/v1.0/admin/jobs/schedules/${encodeURIComponent(idOrName)}`, { body: request });
  }

  /** Enqueue the schedule's job now; answers the job (202). */
  runJobSchedule(idOrName) {
    return this._request('POST', `/v1.0/admin/jobs/schedules/${encodeURIComponent(idOrName)}/run`);
  }

  /** The loops that drive background work, with their last tick and failures. */
  livenessLoops() {
    return this._request('GET', '/v1.0/admin/jobs/liveness');
  }

  /** Objects that cannot be read now; `isLost` tells those that cannot return from the others. */
  unreadableObjects(query = {}) {
    return this._storageList('/v1.0/admin/storage/unreadable', query);
  }

  /** Files on storage nodes that no database row names. */
  orphanShards(query = {}) {
    return this._storageList('/v1.0/admin/storage/orphans', query);
  }

  /**
   * Delete such files. Without `confirm` nothing happens: the server refuses, and the refusal carries how many
   * files and bytes match (`context.Files`, `context.Bytes`).
   */
  purgeOrphans({ storageNodeId, olderThanHours, confirm = false }) {
    const body = { OlderThanHours: olderThanHours, Confirm: confirm };
    if (storageNodeId) body.StorageNodeId = storageNodeId;
    return this._request('POST', '/v1.0/admin/storage/orphans/purge', { body });
  }

  rebalancePlans(query = {}) {
    return this._storageList('/v1.0/admin/storage/rebalance/plans', query);
  }

  rebalancePlan(id) {
    return this._request('GET', `/v1.0/admin/storage/rebalance/plans/${encodeURIComponent(id)}`);
  }

  createRebalancePlan({ tolerancePercent } = {}) {
    return this._request('POST', '/v1.0/admin/storage/rebalance/plans', { body: tolerancePercent ? { TolerancePercent: tolerancePercent } : {} });
  }

  /** `execute`, `pause`, `resume`, `cancel`, or `retry`. */
  rebalancePlanAction(id, action) {
    return this._storageAction('rebalance/plans', id, action);
  }

  rebalanceMoves(id, query = {}) {
    return this._storageList(`/v1.0/admin/storage/rebalance/plans/${encodeURIComponent(id)}/moves`, query);
  }

  /** The storage settings that the pages need, of the controller that answers. */
  async distributedSettings() {
    const distributed = (await this.serverSettings())?.Distributed;
    return distributed ? { seeds: distributed.Seeds ?? [], orphanGraceSeconds: distributed.OrphanGraceSeconds, rebalanceTolerancePercent: distributed.RebalanceTolerancePercent } : null;
  }

  // ------------------------------------------------------------ containers

  /**
   * `files` holds the file settings, fixed at creation: `PieceBytes`, `NameCase`, `DefaultUid`, `DefaultGid`,
   * `DefaultFileMode`, `DefaultDirectoryMode`. One left out follows the controller's `Files` settings.
   */
  createContainer(name, tags, cache, respIndex, multipartExpiryDays, defaultTtlSeconds, protection, files) {
    const body = { Name: name, ...files };
    if (tags && Object.keys(tags).length > 0) body.Tags = tags;
    // Omitting Cache lets the server apply its own defaults; the create modal sends one explicitly so
    // the operator sees and controls what those defaults are.
    if (cache) body.Cache = cache;
    // A RESP database index is optional; only send it when the operator picked one. `null`/undefined
    // leaves the container unaddressable by an explicit SELECT index.
    if (respIndex !== undefined && respIndex !== null) body.RespDatabaseIndex = respIndex;
    // The multipart-upload expiry is optional; only send it when the operator set one. `null`/undefined
    // leaves the container inheriting the system-wide default.
    if (multipartExpiryDays !== undefined && multipartExpiryDays !== null) {
      body.MultipartUploadExpiryDays = multipartExpiryDays;
    }
    // The default object TTL is optional; `null`/undefined leaves objects in the container without a
    // default expiry.
    if (defaultTtlSeconds !== undefined && defaultTtlSeconds !== null) {
      body.DefaultTtlSeconds = defaultTtlSeconds;
    }
    // Left out, the container follows the cluster's default protection policy.
    if (protection?.PolicyId) body.ProtectionPolicyId = protection.PolicyId;
    if (protection?.Volatile) body.Volatile = true;
    return this._request('PUT', '/v1.0/containers', { body });
  }

  readContainer(name) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(name)}`);
  }

  async enumerateContainers(filters = {}) {
    const payload = await this._request('POST', '/v1.0/containers/enumerate', {
      body: toEnumerationBody(filters),
    });
    return toPage(payload);
  }

  updateContainerTags(name, tags) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/tags`, { body: tags });
  }

  deleteContainer(name, force = false) {
    return this._request(
      'DELETE',
      `/v1.0/containers/${encodeURIComponent(name)}${force ? '?force=true' : ''}`,
    );
  }

  /** Read a container's cache settings together with its live per-node statistics. */
  containerCache(name) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(name)}/cache`);
  }

  /** Replace a container's cache settings, returning the updated settings and statistics. */
  updateContainerCache(name, settings) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/cache`, { body: settings });
  }

  /**
   * Claim or clear a container's RESP (Redis) database index. Pass an integer to claim that index, or
   * `null` to clear it. Returns the updated container. Fails 409 if another container already holds
   * the index, 400 if it is negative.
   */
  updateContainerRespIndex(name, index) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/resp-index`, {
      body: { Index: index },
    });
  }

  /**
   * Set or clear a container's multipart-upload expiry override. Pass an integer (1..365) to override
   * the system-wide default with that many days, or `null` to clear the override so the container
   * inherits the system default. Returns the updated container.
   */
  updateContainerMultipartExpiry(name, days) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/multipart-expiry`, {
      body: { Days: days },
    });
  }

  /**
   * Set or clear a container's default object TTL. Pass a whole number of seconds to give writes that
   * carry no expiry of their own that lifetime, or `null` (or 0) to clear it. Only writes made after the
   * change are affected. Returns the updated container.
   */
  updateContainerDefaultTtl(name, seconds) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/default-ttl`, {
      body: { Seconds: seconds },
    });
  }

  /** Read a container's versioning state: `{ State: 'Unversioned' | 'Enabled' | 'Suspended' }`. */
  getVersioning(name) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(name)}/versioning`);
  }

  /**
   * Enable or suspend versioning (`'Enabled'` or `'Suspended'`). Resolves to `{ State }`. A container that has been
   * enabled cannot return to `Unversioned`: the server answers 400 `InvalidVersioningTransition`.
   */
  setVersioning(name, state) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/versioning`, { body: { State: state } });
  }

  /**
   * Read a container's version retention: `{ NoncurrentVersionExpirationDays, NewerNoncurrentVersions,
   * ExpiredObjectDeleteMarkerCleanup }` (the two numbers are null when not set).
   */
  getRetention(name) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(name)}/retention`);
  }

  /**
   * Replace a container's version retention. `NoncurrentVersionExpirationDays` (1..36500) and
   * `NewerNoncurrentVersions` (1..100) are cleared by null; `ExpiredObjectDeleteMarkerCleanup` is a boolean.
   * Resolves to the stored values; 400 when a value is out of range.
   */
  setRetention(name, { NoncurrentVersionExpirationDays = null, NewerNoncurrentVersions = null, ExpiredObjectDeleteMarkerCleanup = false } = {}) {
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(name)}/retention`, {
      body: {
        NoncurrentVersionExpirationDays,
        NewerNoncurrentVersions,
        ExpiredObjectDeleteMarkerCleanup: Boolean(ExpiredObjectDeleteMarkerCleanup),
      },
    });
  }

  /**
   * One page of a container's versions and delete markers, in key order and newest first within a key. Page with
   * the previous page's `nextKeyMarker` and `nextVersionIdMarker`. Resolves to {@link toVersionPage}'s shape.
   */
  async listVersions(name, { prefix, delimiter, keyMarker, versionIdMarker, maxResults } = {}) {
    const payload = await this._request(
      'GET',
      `/v1.0/containers/${encodeURIComponent(name)}/versions${buildQuery({ prefix, delimiter, keyMarker, versionIdMarker, maxResults })}`,
    );
    return toVersionPage(payload);
  }

  /** {@link listVersions} through `POST .../versions/enumerate`, for prefixes and markers too long for a URL. */
  async enumerateVersions(name, { prefix, delimiter, keyMarker, versionIdMarker, maxResults } = {}) {
    const body = {};
    if (prefix) body.Prefix = prefix;
    if (delimiter) body.Delimiter = delimiter;
    if (keyMarker) body.KeyMarker = keyMarker;
    if (versionIdMarker) body.VersionIdMarker = versionIdMarker;
    if (maxResults) body.MaxResults = maxResults;
    const payload = await this._request('POST', `/v1.0/containers/${encodeURIComponent(name)}/versions/enumerate`, { body });
    return toVersionPage(payload);
  }

  /**
   * List a container's in-progress multipart uploads: those initiated but never completed or
   * aborted. Returns the server's envelope ({ uploads, isTruncated, nextKeyMarker, nextUploadIdMarker });
   * the cap is high enough that the console shows every upload without paging. Fails 404 if the
   * container does not exist.
   */
  containerMultipartUploads(name) {
    return this._request(
      'GET',
      `/v1.0/containers/${encodeURIComponent(name)}/multipart-uploads?maxUploads=1000`,
    );
  }

  /**
   * Abort an in-progress multipart upload, discarding any parts already staged. Idempotent: aborting
   * an upload that no longer exists still succeeds (204).
   */
  abortMultipartUpload(name, uploadId) {
    return this._request(
      'DELETE',
      `/v1.0/containers/${encodeURIComponent(name)}/multipart-uploads/${encodeURIComponent(uploadId)}`,
    );
  }

  /**
   * List the parts already staged for one in-progress multipart upload. Returns the server's envelope
   * ({ Parts, IsTruncated, NextPartNumberMarker }); the cap is high enough that the console shows every
   * part without paging. Fails 404 if the container or upload does not exist.
   */
  multipartUploadParts(name, uploadId) {
    return this._request(
      'GET',
      `/v1.0/containers/${encodeURIComponent(name)}/multipart-uploads/${encodeURIComponent(uploadId)}/parts?maxParts=1000`,
    );
  }

  /**
   * Read a single staged part's metadata (PartNumber, ETag, Md5, Sha256, SizeBytes, CreatedUtc). Fails
   * 404 if the container, upload, or part does not exist.
   */
  multipartUploadPart(name, uploadId, partNumber) {
    return this._request(
      'GET',
      `/v1.0/containers/${encodeURIComponent(name)}/multipart-uploads/${encodeURIComponent(uploadId)}/parts/${encodeURIComponent(partNumber)}`,
    );
  }

  /**
   * Delete a single staged part, discarding its data. Completing the upload will fail until the part is
   * re-uploaded. Fails 404 if the container, upload, or part does not exist.
   */
  deleteMultipartUploadPart(name, uploadId, partNumber) {
    return this._request(
      'DELETE',
      `/v1.0/containers/${encodeURIComponent(name)}/multipart-uploads/${encodeURIComponent(uploadId)}/parts/${encodeURIComponent(partNumber)}`,
    );
  }

  // --------------------------------------------------------------- objects

  /** The URL of an object's payload, or of one version of it when `versionId` is given. */
  objectUrl(container, key, versionId) {
    return `${this.baseUrl}/v1.0/containers/${encodeURIComponent(container)}/object?${keyQuery(key)}${versionQuery(versionId)}`;
  }

  /**
   * Read an object's payload, or one version of it, as the raw `Response` (headers included:
   * `x-pepperx-version-id`). A delete marker's version ID fails 405 ({@link isDeleteMarkerError}); an unknown one 404.
   */
  readObject(container, key, { versionId, signal } = {}) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/object?${keyQuery(key)}${versionQuery(versionId)}`, {
      raw: true,
      signal,
    });
  }

  /**
   * Write an object with a raw `PUT`. Besides labels, tags, the metadata object, and expiry, a string takes the
   * S3 fields of S07: `userMetadata` (`{ name: value }`, sent as `x-pepperx-user-<name>`; values already safe for
   * a header, see `encodeHeaderValue`), and `contentDisposition`, `cacheControl`, `contentEncoding`,
   * `contentLanguage`, and `expiresHeader` (the stored `Expires` header, not the object's expiry).
   */
  writeObject(
    container,
    key,
    data,
    {
      contentType,
      labels,
      tags,
      metadataObject,
      noOverwrite,
      ttlSeconds,
      expiresUtc,
      noExpiry,
      userMetadata,
      contentDisposition,
      cacheControl,
      contentEncoding,
      contentLanguage,
      expiresHeader,
      signal,
    } = {},
  ) {
    const headers = {
      'Content-Type': contentType || 'application/octet-stream',
      ...expiryHeaders({ ttlSeconds, expiresUtc, noExpiry }),
    };
    if (contentDisposition) headers['Content-Disposition'] = contentDisposition;
    if (cacheControl) headers['Cache-Control'] = cacheControl;
    if (contentEncoding) headers['Content-Encoding'] = contentEncoding;
    if (contentLanguage) headers['Content-Language'] = contentLanguage;
    if (expiresHeader) headers.Expires = expiresHeader;
    for (const [name, value] of Object.entries(userMetadata ?? {})) {
      headers[`${REST_USER_METADATA_PREFIX}${name.toLowerCase()}`] = value;
    }
    if (labels?.length) headers['x-pepperx-labels'] = labels.join(',');
    if (tags && Object.keys(tags).length > 0) {
      headers['x-pepperx-tags'] = Object.entries(tags)
        .map(([k, v]) => `${encodeURIComponent(k)}=${encodeURIComponent(v)}`)
        .join('&');
    }
    if (metadataObject !== undefined && metadataObject !== null) {
      headers['x-pepperx-object'] = btoa(unescape(encodeURIComponent(JSON.stringify(metadataObject))));
    }

    const path =
      `/v1.0/containers/${encodeURIComponent(container)}/object?${keyQuery(key)}` +
      (noOverwrite ? '&nooverwrite=true' : '');

    return this._request('PUT', path, { body: data, headers, signal });
  }

  /** An object's metadata, or one version's when `versionId` is given (with `VersionId`, `IsLatest`, `IsDeleteMarker`). */
  readObjectMetadata(container, key, { versionId } = {}) {
    return this._request(
      'GET',
      `/v1.0/containers/${encodeURIComponent(container)}/object/metadata?${keyQuery(key)}${versionQuery(versionId)}`,
    );
  }

  /** {@link readObjectMetadata} under the name the versioning plan gives it. */
  readMetadata(container, key, options = {}) {
    return this.readObjectMetadata(container, key, options);
  }

  updateObjectMetadata(container, key, update) {
    return this._request(
      'PUT',
      `/v1.0/containers/${encodeURIComponent(container)}/object/metadata?${keyQuery(key)}`,
      { body: update },
    );
  }

  /**
   * Set, change, or clear an object's expiry. `request` is the server's UpdateExpiryRequest: give
   * `ExpiresUtc` or `TtlSeconds` (not both) to set it, neither to clear it, plus an optional `Condition`.
   * Resolves to { Applied, PreviousExpiresUtc?, ExpiresUtc?, ... }; fails 404 when the object is
   * missing or has already expired.
   */
  updateObjectExpiry(container, key, request = {}) {
    return this._request(
      'PUT',
      `/v1.0/containers/${encodeURIComponent(container)}/object/expiry?${keyQuery(key)}`,
      { body: request },
    );
  }

  /**
   * Delete an object. In a versioned container this leaves a delete marker. With `versionId` it permanently removes
   * that version or delete marker; removing the latest marker undeletes the key.
   */
  deleteObject(container, key, { versionId } = {}) {
    return this._request(
      'DELETE',
      `/v1.0/containers/${encodeURIComponent(container)}/object?${keyQuery(key)}${versionQuery(versionId)}`,
    );
  }

  /**
   * Copy a version to a new current version (the "undo" of an overwrite or a delete). Resolves to
   * `{ Key, SourceVersionId, VersionId }`.
   */
  restoreVersion(container, key, versionId) {
    return this._request(
      'POST',
      `/v1.0/containers/${encodeURIComponent(container)}/object/restore?${keyQuery(key)}${versionQuery(versionId ?? null)}`,
    );
  }

  async enumerateObjects(container, filters = {}) {
    const payload = await this._request(
      'POST',
      `/v1.0/containers/${encodeURIComponent(container)}/objects/enumerate`,
      { body: toEnumerationBody(filters) },
    );
    return toPage(payload);
  }

  async search(filters = {}) {
    const payload = await this._request('POST', '/v1.0/objects/enumerate', {
      body: toEnumerationBody(filters),
    });
    return toPage(payload);
  }

  /**
   * Read an object as the viewer needs it. A structured value resolves to
   * `{ kind: 'envelope', envelope, valueType, version, memberCount }`, paged by `offset` and `count`
   * members. A string resolves to `{ kind: 'string', bytes, contentType, totalBytes, truncated, ... }`; only
   * the first `previewBytes` are read when the caller already knows it is a string.
   */
  readValue(container, key, options = {}) {
    return this._readValueAt(`/v1.0/containers/${encodeURIComponent(container)}/object`, key, options);
  }

  /** {@link readValue} at an object route (`.../object` of a container or of a snapshot). */
  async _readValueAt(base, key, { offset, count, valueType, previewBytes = STRING_PREVIEW_BYTES, signal, versionId } = {}) {
    const paging = buildQuery({ offset, count });
    const path = `${base}?${keyQuery(key)}${versionQuery(versionId)}${paging ? `&${paging.slice(1)}` : ''}`;
    const headers = {};
    if (valueType === 'String' && previewBytes > 0) headers.Range = `bytes=0-${previewBytes - 1}`;

    let response;
    try {
      response = await this._request('GET', path, { headers, raw: true, signal });
    } catch (caught) {
      // An empty string cannot satisfy a range; read it again without one.
      if (caught.status === 416 && headers.Range) return this._readValueAt(base, key, { offset, count, signal, versionId, previewBytes: 0 });
      throw caught;
    }

    const contentType = response.headers.get('Content-Type') || '';
    const type = response.headers.get('x-pepperx-value-type') || null;
    const versionHeader = response.headers.get('x-pepperx-version');
    const version = versionHeader === null ? null : Number(versionHeader);
    const memberHeader = response.headers.get('x-pepperx-member-count');

    if (contentType.toLowerCase().startsWith(ENVELOPE_CONTENT_TYPE)) {
      const envelope = JSON.parse(await response.text());
      return {
        kind: 'envelope',
        envelope,
        valueType: envelope?.Type ?? type,
        version,
        memberCount: memberHeader !== null ? Number(memberHeader) : envelope?.Count ?? null,
      };
    }

    let bytes = new Uint8Array(await response.arrayBuffer());
    const range = response.headers.get('Content-Range');
    const total = range && range.includes('/') ? Number(range.split('/')[1]) : bytes.length;
    // A route that ignores Range (a snapshot's string read answers 200 with every byte) is cut to the preview here.
    if (headers.Range && !range && bytes.length > previewBytes) bytes = bytes.slice(0, previewBytes);
    return {
      kind: 'string',
      bytes,
      contentType,
      valueType: type ?? 'String',
      version,
      totalBytes: Number.isFinite(total) ? total : bytes.length,
      truncated: Number.isFinite(total) && total > bytes.length,
    };
  }

  /**
   * Create or replace a structured value from its envelope (an object, or the JSON text of one). The
   * server validates it and answers 400 InvalidValueEnvelope naming the JSON path of the first problem.
   */
  writeEnvelope(container, key, envelope, { ttlSeconds, expiresUtc, noExpiry } = {}) {
    const text = typeof envelope === 'string' ? envelope : JSON.stringify(envelope);
    return this._request(
      'PUT',
      `/v1.0/containers/${encodeURIComponent(container)}/object?${keyQuery(key)}`,
      {
        body: new TextEncoder().encode(text),
        headers: { 'Content-Type': ENVELOPE_CONTENT_TYPE, ...expiryHeaders({ ttlSeconds, expiresUtc, noExpiry }) },
      },
    );
  }

  // -------------------------------------------------------------- commands

  /**
   * Run one data-type command (D13). `key` may be null for a keyless command such as `FT.SEARCH`; `""`
   * is the empty key (D40) and a binary key travels as `KeyBase64` (M24.6), both in the body.
   * Resolves to `{ Reply, ReplyEncoding? }`; a Redis error rejects with errorType `CommandError` and the
   * Redis text as the message.
   */
  command(container, key, command, args = [], { argumentEncoding } = {}) {
    return this._request('POST', `/v1.0/containers/${encodeURIComponent(container)}/command${commandQuery(key)}`, {
      body: commandBody(key, command, args, { argumentEncoding }),
    });
  }

  /**
   * Run commands as one MULTI/EXEC. `commands` are `{ Key, Command, Arguments }` (or `{ KeyBase64, ... }`
   * for a binary key; `"Key": ""` is the empty key); `watch` is an optional list of `{ Key, Version }` or
   * `{ KeyBase64, Version }`. Entries may instead give `key` as any key reference, which is turned into
   * `Key` or `KeyBase64` (M24.6). Resolves to `{ Executed, Replies }`.
   */
  transaction(container, commands, watch = null) {
    const body = { Commands: commands.map(normalizeKeyFields) };
    if (watch?.length) body.Watch = watch.map(normalizeKeyFields);
    return this._request('POST', `/v1.0/containers/${encodeURIComponent(container)}/transaction`, { body });
  }

  // ---------------------------------------------------------------- search

  /**
   * The search index names of a container. Uses `GET /containers/{c}/indexes` and falls back to
   * `FT._LIST` through the command endpoint on a node that has no such route.
   */
  async listIndexes(container) {
    try {
      return toIndexNames(await this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/indexes`));
    } catch (caught) {
      if (!isMissingRouteError(caught)) throw caught;
      const result = await this.command(container, null, 'FT._LIST');
      return toIndexNames(result?.Reply ?? []);
    }
  }

  /** One index's `FT.INFO` fields as JSON, with the same fallback as {@link listIndexes}. */
  async indexInfo(container, name) {
    try {
      return await this._request(
        'GET',
        `/v1.0/containers/${encodeURIComponent(container)}/indexes/${encodeURIComponent(name)}`,
      );
    } catch (caught) {
      if (!isMissingRouteError(caught)) throw caught;
      const result = await this.command(container, null, 'FT.INFO', [name]);
      return result?.Reply ?? null;
    }
  }

  /**
   * `FT.CREATE name ...definition` through the command endpoint, where `definition` is everything after
   * the name (`ON HASH PREFIX 1 doc: SCHEMA title TEXT`). The server refuses a container mapped to a RESP
   * database other than 0 with Redis's "Cannot create index on db != 0" (see {@link isIndexDbZeroError}).
   */
  createIndex(container, name, definition = []) {
    return this.command(container, null, 'FT.CREATE', [name, ...definition]);
  }

  /** `FT.DROPINDEX name [DD]`; `deleteDocuments` also deletes the indexed keys. */
  dropIndex(container, name, { deleteDocuments = false } = {}) {
    return this.command(container, null, 'FT.DROPINDEX', deleteDocuments ? [name, 'DD'] : [name]);
  }

  /** `FT.SEARCH index query ...options` through the command endpoint. */
  searchIndex(container, index, query, options = []) {
    return this.command(container, null, 'FT.SEARCH', [index, query, ...options]);
  }

  /** `FT.AGGREGATE index query ...pipeline` through the command endpoint. */
  aggregateIndex(container, index, query, pipeline = []) {
    return this.command(container, null, 'FT.AGGREGATE', [index, query, ...pipeline]);
  }

  // --------------------------------------------------------------- backups

  /** One page of backups, newest first. Memory mode rejects with 409 NotSupportedInMode. */
  async listBackups({ maxResults = 100, continuationToken, container } = {}) {
    const payload = await this._request(
      'GET',
      `/v1.0/backups${buildQuery({ maxResults, continuationToken, container })}`,
    );
    return toBackupPage(payload);
  }

  /**
   * Create a backup of one container (`container`) or the whole node (no container); `includeVersions` keeps every
   * version and delete marker of a versioned container, not only the current objects. With `async` the
   * server answers 202 at once with the backup in state Creating; poll {@link readBackup} for progress.
   */
  createBackup({ name, container, retentionDays, includeVersions = false } = {}, { async: runAsync = false } = {}) {
    const body = {};
    if (name) body.Name = name;
    if (container) body.Container = container;
    // Noncurrent versions and delete markers are left out unless asked for (S3_VERSIONING_PLAN.md V5).
    if (includeVersions) body.IncludeVersions = true;
    if (retentionDays !== undefined && retentionDays !== null && retentionDays !== '') {
      body.RetentionDays = Number(retentionDays);
    }
    return this._request('POST', `/v1.0/backups${runAsync ? '?async=true' : ''}`, { body });
  }

  readBackup(id) {
    return this._request('GET', `/v1.0/backups/${encodeURIComponent(id)}`);
  }

  deleteBackup(id) {
    return this._request('DELETE', `/v1.0/backups/${encodeURIComponent(id)}`);
  }

  /**
   * Restore a backup. No `targetContainer` restores each object into the container it came from;
   * `sourceContainer` picks one container of a whole-node backup; `clearTarget` empties each target first.
   * Resolves to the restore summary (ObjectsRestored, StructuredRestored, ExpiredSkipped, Failed, ...).
   */
  restoreBackup(id, { targetContainer, sourceContainer, clearTarget = false } = {}) {
    const body = { ClearTarget: Boolean(clearTarget) };
    if (targetContainer) body.TargetContainer = targetContainer;
    if (sourceContainer) body.SourceContainer = sourceContainer;
    return this._request('POST', `/v1.0/backups/${encodeURIComponent(id)}/restore`, { body });
  }

  // ------------------------------------------------------------- snapshots

  /** `/v1.0/containers/{container}/snapshots[/{snapshot}]`: a snapshot is addressed by its name or its `snp_` ID. */
  _snapshotPath(container, snapshot) {
    const base = `/v1.0/containers/${encodeURIComponent(container)}/snapshots`;
    return snapshot === undefined || snapshot === null ? base : `${base}/${encodeURIComponent(snapshot)}`;
  }

  /** One page of a container's snapshots, newest first; `kind` is Manual, Scheduled, Implicit, or Safety. */
  async listSnapshots(container, { maxResults = 100, continuationToken, kind } = {}) {
    return toBackupPage(await this._request('GET', `${this._snapshotPath(container)}${buildQuery({ maxResults, continuationToken, kind })}`));
  }

  /** One page of every container's snapshots (`/v1.0/snapshots`), optionally of one container name. */
  async listAllSnapshots({ maxResults = 100, continuationToken, kind, container } = {}) {
    return toBackupPage(await this._request('GET', `/v1.0/snapshots${buildQuery({ maxResults, continuationToken, kind, container })}`));
  }

  /**
   * Take a snapshot. Give `retentionDays` or `expiresUtc` (ISO 8601), not both; neither keeps it until deleted. The
   * server answers 201 once the snapshot is ready.
   */
  createSnapshot(container, { name, description, retentionDays, expiresUtc } = {}) {
    const body = {};
    if (name) body.Name = name;
    if (description) body.Description = description;
    if (retentionDays !== undefined && retentionDays !== null && retentionDays !== '') body.RetentionDays = Number(retentionDays);
    if (expiresUtc) body.ExpiresUtc = expiresUtc;
    return this._request('POST', this._snapshotPath(container), { body });
  }

  readSnapshot(container, snapshot) {
    return this._request('GET', this._snapshotPath(container, snapshot));
  }

  /** Delete a snapshot. 409 CloneInProgress while a clone still copies from it. */
  deleteSnapshot(container, snapshot) {
    return this._request('DELETE', this._snapshotPath(container, snapshot));
  }

  readSnapshotById(id) {
    return this._request('GET', `/v1.0/snapshots/${encodeURIComponent(id)}`);
  }

  deleteSnapshotById(id) {
    return this._request('DELETE', `/v1.0/snapshots/${encodeURIComponent(id)}`);
  }

  /** One page of a snapshot's object records in key order; `includeVersions` adds noncurrent versions and delete markers. */
  async listSnapshotObjects(container, snapshot, { maxResults = 100, continuationToken, prefix, includeVersions = false } = {}) {
    const query = buildQuery({ maxResults, continuationToken, prefix, includeVersions: includeVersions ? 'true' : undefined });
    return toBackupPage(await this._request('GET', `${this._snapshotPath(container, snapshot)}/objects${query}`));
  }

  /** The record of one object as the snapshot holds it (no payload). */
  readSnapshotObjectMetadata(container, snapshot, key, { versionId } = {}) {
    return this._request('GET', `${this._snapshotPath(container, snapshot)}/object/metadata?${keyQuery(key)}${versionQuery(versionId)}`);
  }

  /** An object as the snapshot holds it, in the shape of {@link readValue}. */
  readSnapshotValue(container, snapshot, key, options = {}) {
    return this._readValueAt(`${this._snapshotPath(container, snapshot)}/object`, key, options);
  }

  /** The URL of an object's payload in a snapshot, for a download link. */
  snapshotObjectUrl(container, snapshot, key, versionId) {
    return `${this.baseUrl}${this._snapshotPath(container, snapshot)}/object?${keyQuery(key)}${versionQuery(versionId)}`;
  }

  /**
   * Make the container match the snapshot. `preserveCurrent` (default true) takes a safety snapshot first, named
   * `safetySnapshotName` when given. Resolves to the rollback result (KeysRestored, KeysDeleted, SafetySnapshotId, ...).
   */
  rollbackSnapshot(container, snapshot, { preserveCurrent = true, safetySnapshotName } = {}) {
    const body = { PreserveCurrent: Boolean(preserveCurrent) };
    if (preserveCurrent && safetySnapshotName) body.SafetySnapshotName = safetySnapshotName;
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/rollback`, { body });
  }

  /**
   * What a rollback now would do, changing nothing: the rollback result's counts, with `Changes`
   * (`{ Key, Change: 'Restore' | 'Delete' }`, at most 1000) and `ChangesTruncated`.
   */
  previewRollback(container, snapshot) {
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/rollback/preview`);
  }

  /**
   * Restore some or all of a snapshot's objects: `keys` and `keysBase64` (at most 1000 together), or `prefix`, or
   * `all: true` for everything (the server refuses a restore that names none of them); into the container or
   * `targetContainer` (created when missing). `overwrite: false` skips keys that exist.
   */
  restoreSnapshot(container, snapshot, { keys, keysBase64, prefix, all = false, targetContainer, overwrite = true } = {}) {
    const body = { Overwrite: Boolean(overwrite) };
    if (keys?.length) body.Keys = keys;
    if (keysBase64?.length) body.KeysBase64 = keysBase64;
    if (prefix) body.Prefix = prefix;
    if (all) body.All = true;
    if (targetContainer) body.TargetContainer = targetContainer;
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/restore`, { body });
  }

  /** Clone a snapshot into a new container `name`. Without `wait` the server answers 202 at once; follow {@link readClone}. */
  cloneSnapshot(container, snapshot, { name, wait = false } = {}) {
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/clone`, { body: { Name: name, Wait: Boolean(wait) } });
  }

  /** Clone a container as it is now into a new container `name`; `keepSnapshot` keeps the implicit snapshot. */
  cloneContainer(container, { name, keepSnapshot = false, wait = false } = {}) {
    return this._request('POST', `/v1.0/containers/${encodeURIComponent(container)}/clone`, {
      body: { Name: name, KeepSnapshot: Boolean(keepSnapshot), Wait: Boolean(wait) },
    });
  }

  /** The clone record of a container made by a clone (state, progress); 404 for a container that is not a clone. */
  readClone(container) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/clone`);
  }

  /** How a container's space divides: LiveBytes, SnapshotExclusiveBytes, SharedBytes, SnapshotCount. */
  snapshotSpace(container) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/snapshot-space`);
  }

  /** What a container was cloned from (`ClonedFrom`) and the clones made from it (`Clones`). */
  containerLineage(container) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/lineage`);
  }

  async listSnapshotSchedules(container, { maxResults = 100, continuationToken } = {}) {
    const path = `/v1.0/containers/${encodeURIComponent(container)}/snapshot-schedules${buildQuery({ maxResults, continuationToken })}`;
    return toBackupPage(await this._request('GET', path));
  }

  /**
   * Create or replace a schedule: `{ cron, keepLast, keepHourly, keepDaily, keepWeekly, enabled }`; empty keep rules are
   * left out. With `createOnly` a name that exists is refused (409 Conflict) and nothing changes.
   */
  putSnapshotSchedule(container, name, { createOnly = false, ...schedule } = {}) {
    const body = scheduleBody(schedule);
    if (createOnly) body.CreateOnly = true;
    return this._request('PUT', `/v1.0/containers/${encodeURIComponent(container)}/snapshot-schedules/${encodeURIComponent(name)}`, { body });
  }

  /** What the next run of a schedule with these rules would delete: `{ Kept, Deleted, FreedBytes, Snapshots }`. Saves nothing. */
  previewSnapshotSchedule(container, name, schedule = {}) {
    return this._request('POST', `/v1.0/containers/${encodeURIComponent(container)}/snapshot-schedules/${encodeURIComponent(name)}/preview`, { body: scheduleBody(schedule) });
  }

  readSnapshotSchedule(container, name) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/snapshot-schedules/${encodeURIComponent(name)}`);
  }

  deleteSnapshotSchedule(container, name) {
    return this._request('DELETE', `/v1.0/containers/${encodeURIComponent(container)}/snapshot-schedules/${encodeURIComponent(name)}`);
  }

  // ----------------------------------------------------------- key renames

  /**
   * One page of the keys the 0.7.0 upgrade renamed so every key is a valid file path (F20):
   * `GET /v1.0/admin/key-renames`. `container` is a name; `rule` one of {@link KEY_RENAME_RULES}. A record whose old key
   * was not text (not UTF-8, or with a NUL byte) has `OldKey` null and `OldKeyBase64` set.
   */
  async listKeyRenames({ container, rule, maxResults = 100, continuationToken } = {}) {
    return toBackupPage(await this._request('GET', `/v1.0/admin/key-renames${buildQuery({ container, rule, maxResults, continuationToken })}`));
  }

  /** Every rename that matches the filters as CSV text, unpaged (`Accept: text/csv`). */
  async exportKeyRenamesCsv({ container, rule } = {}) {
    const response = await this._request('GET', `/v1.0/admin/key-renames${buildQuery({ container, rule })}`, {
      headers: { Accept: 'text/csv' },
      raw: true,
    });
    return response.text();
  }

  // ------------------------------------------------------------ NFS exports

  /**
   * One page of the controller's NFS exports, ordered by name (`GET /v1.0/admin/nfs/exports`). `container` is a
   * container name and `prefix` the start of an export name.
   */
  async listNfsExports({ container, prefix, maxResults = 100, continuationToken } = {}) {
    return toBackupPage(await this._request('GET', `/v1.0/admin/nfs/exports${buildQuery({ container, prefix, maxResults, continuationToken })}`));
  }

  /** One export by its `nfx_` ID. */
  readNfsExport(id) {
    return this._request('GET', `/v1.0/admin/nfs/exports/${encodeURIComponent(id)}`);
  }

  /** Create an export; the answer carries `Warnings` (NFS off, any address, squash None). */
  createNfsExport(request) {
    return this._request('POST', '/v1.0/admin/nfs/exports', { body: request });
  }

  /** Replace an export (every field of `NfsExportRequest`); the answer carries `Warnings`. */
  updateNfsExport(id, request) {
    return this._request('PUT', `/v1.0/admin/nfs/exports/${encodeURIComponent(id)}`, { body: request });
  }

  /** Delete an export. The files stay. */
  deleteNfsExport(id) {
    return this._request('DELETE', `/v1.0/admin/nfs/exports/${encodeURIComponent(id)}`);
  }

  // ------------------------------------------------------ Folders of a container

  /**
   * What a path of a container names (docs/FILESYSTEM_API.md): `{ Path, ParentId, Name, Object }`. `path` is text or bytes;
   * the empty path is the root.
   */
  resolveFilePath(container, path, { followSymlinks } = {}) {
    const named = path && typeof path !== 'string' ? { pathBase64: encodeBase64(path) } : { path };
    return this._request('GET', `${this._fs(container)}/resolve${buildQuery({ ...named, followSymlinks }) || '?path='}`);
  }

  /**
   * One page of what is in a folder, by object ID or `root`: files, folders, and links, each with its `Kind`. `prefix`
   * keeps the names that start with it. `includeAttributes: false` leaves out sizes, times, and permissions.
   */
  async listFolderEntries(container, folderId = 'root', { maxResults = 1000, continuationToken, prefix, includeAttributes = true } = {}) {
    return toPage(
      await this._request(
        'GET',
        `${this._fs(container)}/objects/${encodeURIComponent(folderId)}/entries${buildQuery({ maxResults, continuationToken, prefix, includeAttributes: includeAttributes || undefined })}`,
      ),
    );
  }

  /** An object's `FileObject` by its ID or `root`: kind, size, ETag, link target, and `FileAttributes`. */
  readFileObject(container, objectId) {
    return this._request('GET', `${this._fs(container)}/objects/${encodeURIComponent(objectId)}`);
  }

  /** Change `Mode` (octal text), `Uid`, `Gid`, or `DosAttributes` of an object; what is left out stays. */
  updateFileAttributes(container, objectId, changes) {
    return this._request('PATCH', `${this._fs(container)}/objects/${encodeURIComponent(objectId)}`, { body: changes });
  }

  /** Make a folder in the folder `parentId`. A name that exists is `409 AlreadyExists` or `NameCaseConflict`. */
  createFolder(container, parentId, name) {
    return this._request('POST', `${this._fs(container)}/objects/${encodeURIComponent(parentId)}/entries`, { body: { Name: name, Kind: 'Directory' } });
  }

  /**
   * Delete files, links, and folders with everything in them (`POST .../fs/delete`): up to 1000 `FileEntryReference`
   * rows. Answers the `FileDeleteStatus`; a delete that takes longer goes on by itself and is read by its `JobId`.
   */
  deleteFiles(container, entries) {
    return this._request('POST', `${this._fs(container)}/delete`, { body: { Entries: entries } });
  }

  /** How far a delete is. */
  readFileDelete(container, jobId) {
    return this._request('GET', `${this._fs(container)}/delete/${encodeURIComponent(jobId)}`);
  }

  /** Stop a delete. What is gone stays gone. */
  cancelFileDelete(container, jobId) {
    return this._request('DELETE', `${this._fs(container)}/delete/${encodeURIComponent(jobId)}`);
  }

  /** Files and folders as one zip archive (`POST .../fs/zip`): the `Response`, whose body arrives while it is written. */
  openZip(container, entries, { signal } = {}) {
    return this._request('POST', `${this._fs(container)}/zip`, { body: { Entries: entries }, raw: true, signal });
  }

  /**
   * Rename or move the name `entry` of the folder `sourceId` to `name` in the folder `targetId`. The folder IDs are
   * numbers. `name` is text; without it the entry keeps its own, whatever its bytes.
   */
  renameFolderEntry(container, { sourceId, entry, targetId = sourceId, name, replace = false }) {
    const body = { SourceParentId: sourceId, TargetParentId: targetId, Replace: replace };
    if (entry.NameBase64) body.SourceNameBase64 = entry.NameBase64;
    else body.SourceName = entry.Name;
    if (name !== undefined) body.TargetName = name;
    else if (entry.NameBase64) body.TargetNameBase64 = entry.NameBase64;
    else body.TargetName = entry.Name;
    return this._request('POST', `${this._fs(container)}/rename`, { body });
  }

  _fs(container) {
    return `/v1.0/containers/${encodeURIComponent(container)}/fs`;
  }

  // ------------------------------------------------------ SMB shares and accounts

  /**
   * One page of SMB shares, ordered by name ignoring case (archive/FILE_PROTOCOLS_PLAN.md FP8.2): `GET /v1.0/admin/smb/shares`.
   * `container` is a container name; `prefix` filters on the share name, ignoring case.
   */
  async listSmbShares({ container, prefix, pageSize = 25, skip = 0, continuationToken } = {}) {
    return toPage(
      await this._request('GET', `/v1.0/admin/smb/shares${buildQuery({ container, prefix, maxResults: pageSize, skip: skip || undefined, continuationToken })}`),
    );
  }

  /** One share by ID (`shr_...`), with its folder's current path and the last client that connected. */
  readSmbShare(id) {
    return this._request('GET', `/v1.0/admin/smb/shares/${encodeURIComponent(id)}`);
  }

  /** Create a share from an `SmbShareRequest`. The answer may carry `Warnings` (SMB off, guests off, Memory mode). */
  createSmbShare(request) {
    return this._request('POST', '/v1.0/admin/smb/shares', { body: request });
  }

  /** Replace a share; a field left out takes its default, so send the whole request. */
  updateSmbShare(id, request) {
    return this._request('PUT', `/v1.0/admin/smb/shares/${encodeURIComponent(id)}`, { body: request });
  }

  /** Delete a share. The files stay. */
  deleteSmbShare(id) {
    return this._request('DELETE', `/v1.0/admin/smb/shares/${encodeURIComponent(id)}`);
  }

  /**
   * One page of SMB accounts, ordered by name ignoring case: `GET /v1.0/admin/smb/accounts`. `source` is `Api` (made
   * here) or `Settings` (`Smb.Accounts`, read-only).
   */
  async listSmbAccounts({ source, prefix, pageSize = 25, skip = 0, continuationToken } = {}) {
    return toPage(
      await this._request('GET', `/v1.0/admin/smb/accounts${buildQuery({ source, prefix, maxResults: pageSize, skip: skip || undefined, continuationToken })}`),
    );
  }

  readSmbAccount(name) {
    return this._request('GET', `/v1.0/admin/smb/accounts/${encodeURIComponent(name)}`);
  }

  /** Create an account: `{ Name, Uid, Gid, Groups, Password? }`. Without a password it cannot sign in until one is set. */
  createSmbAccount(request) {
    return this._request('POST', '/v1.0/admin/smb/accounts', { body: request });
  }

  /** Replace an account's `Uid`, `Gid`, and `Groups`; the password is kept. */
  updateSmbAccount(name, { Uid, Gid, Groups }) {
    return this._request('PUT', `/v1.0/admin/smb/accounts/${encodeURIComponent(name)}`, { body: { Uid, Gid, Groups } });
  }

  deleteSmbAccount(name) {
    return this._request('DELETE', `/v1.0/admin/smb/accounts/${encodeURIComponent(name)}`);
  }

  /**
   * Set an account's password: `{ password }`, or `{ generate: true }` for one the server makes. A generated password is
   * in the answer's `Password` once and never again.
   */
  setSmbAccountPassword(name, { password, generate = false } = {}) {
    const body = generate ? { Generate: true } : { Password: password };
    return this._request('PUT', `/v1.0/admin/smb/accounts/${encodeURIComponent(name)}/password`, { body });
  }

  // ----------------------------------------------------- open files and locks

  /**
   * One page of what NFS and SMB clients hold, the oldest first (FP16.6): `GET /v1.0/admin/files/holds`. `kind` is `Open`
   * or `Lock`, `protocol` is `Nfs` or `Smb`, and `container` is a container name.
   */
  async listFileHolds({ kind, protocol, clientId, container, pageSize = 25, skip = 0 } = {}) {
    const page = toPage(await this._request('GET', `/v1.0/admin/files/holds${buildQuery({ kind, protocol, clientId, container, maxResults: pageSize, skip: skip || undefined })}`));
    return { ...page, items: page.items.map(toFileHold) };
  }

  /** Release one (`{ Id }`) or everything a client holds (`{ ClientId }`), with an optional `Reason`. Takes up to about 10 s. */
  async releaseFileHolds(request) {
    return toReleaseResult(await this._request('POST', '/v1.0/admin/files/holds/release', { body: request }));
  }

  // ----------------------------------------------------------------- admin

  statistics() {
    return this._request('GET', '/v1.0/admin/stats');
  }

  nodes() {
    return this._request('GET', '/v1.0/admin/nodes');
  }

  serverSettings() {
    return this._request('GET', '/v1.0/admin/settings');
  }

  /** The node's function libraries: `{ Enabled, Libraries }`; `withCode` adds each library's source. */
  functionLibraries({ withCode = false } = {}) {
    return this._request('GET', `/v1.0/admin/functions${withCode ? '?withCode=true' : ''}`);
  }

  /** Save a partial settings update, for this controller or with `scope: 'cluster'` for every one (the answer then has `Cluster`). */
  updateServerSettings(update, { scope = null } = {}) {
    return this._request('PUT', `/v1.0/admin/settings${buildQuery({ scope })}`, { body: update });
  }

  /** The settings with one value for the whole cluster, and the state of each controller. 409 in Memory mode. */
  clusterSettings() {
    return this._request('GET', '/v1.0/admin/settings/cluster');
  }

  /** Let each controller have its own value of a setting again. Answers what the cluster still has. */
  releaseClusterSetting(name) {
    return this._request('DELETE', `/v1.0/admin/settings/cluster/${encodeURIComponent(name)}`);
  }

  /** The complete settings document, every field, for full editing. */
  rawServerSettings() {
    return this._request('GET', '/v1.0/admin/settings/raw');
  }

  /** Replace the entire settings document. `settings` is a complete settings object. */
  updateRawServerSettings(settings) {
    return this._request('PUT', '/v1.0/admin/settings/raw', { body: settings });
  }

  /**
   * Ask the node to exit so a container restart policy brings it back up on the new settings. A
   * Memory-mode node discards every key, so it refuses (409 DataLossConfirmationRequired, with the keys
   * and bytes it would discard) unless `confirmDataLoss` is true.
   */
  restartServer({ confirmDataLoss = false } = {}) {
    return this._request('POST', `/v1.0/admin/restart${confirmDataLoss ? '?confirmDataLoss=true' : ''}`, {
      body: {},
    });
  }

  /**
   * The memory report. A Memory-mode node reports its limit, usage, policy, per-type and per-container
   * usage, and counters; a Durable node answers with `Applicable: false`.
   */
  memoryStats() {
    return this._request('GET', '/v1.0/admin/memory');
  }

  /** Change the memory limit, eviction policy, or sampling at once (Memory mode only; 409 in Durable). */
  updateMemory(update) {
    return this._request('PUT', '/v1.0/admin/memory', { body: update });
  }

  /** The largest keys by accounted bytes, largest first (Memory mode; `Applicable: false` in Durable). */
  memoryTopKeys({ count = 20, container, valueType } = {}) {
    return this._request('GET', `/v1.0/admin/memory/top-keys${buildQuery({ count, container, valueType })}`);
  }

  rehydrate(mode) {
    return this._request('POST', '/v1.0/admin/rehydrate', { body: { Mode: mode } });
  }

  // -------------------------------------------------------- request history

  requestHistory(filters = {}) {
    return this._request(
      'GET',
      `/v1.0/api/request-history${buildQuery({
        method: filters.method,
        statusCode: filters.statusCode,
        outcome: filters.outcome,
        pathContains: filters.pathContains,
        fromUtc: filters.fromUtc,
        toUtc: filters.toUtc,
        pageNumber: filters.pageNumber ?? 1,
        pageSize: filters.pageSize ?? 25,
      })}`,
    );
  }

  requestHistorySummary({ fromUtc, toUtc, bucketMinutes, ...filters } = {}) {
    return this._request(
      'GET',
      `/v1.0/api/request-history/summary${buildQuery({
        fromUtc,
        toUtc,
        bucketMinutes,
        method: filters.method,
        statusCode: filters.statusCode,
        outcome: filters.outcome,
        pathContains: filters.pathContains,
      })}`,
    );
  }

  requestHistoryEntry(id) {
    return this._request('GET', `/v1.0/api/request-history/${encodeURIComponent(id)}`);
  }

  deleteRequestHistoryEntry(id) {
    return this._request('DELETE', `/v1.0/api/request-history/${encodeURIComponent(id)}`);
  }

  deleteRequestHistoryBulk(filters = {}) {
    return this._request(
      'DELETE',
      `/v1.0/api/request-history${buildQuery({
        method: filters.method,
        statusCode: filters.statusCode,
        outcome: filters.outcome,
        pathContains: filters.pathContains,
        fromUtc: filters.fromUtc,
        toUtc: filters.toUtc,
      })}`,
    );
  }

  // -------------------------------------------------------------- analytics

  /**
   * Every analytics read (M25.6) goes through here: `GET /v1.0/admin/analytics/{route}` with the
   * common query parameters. In the dev-only mock mode the answer comes from `analyticsMock.js`
   * instead, shaped exactly like the contract, so the page works against a node without the routes.
   */
  async _analytics(method, route, query = {}) {
    const path = `/v1.0/admin/analytics${route ? `/${route}` : ''}${buildQuery(query)}`;
    const scenario = analyticsMockScenario();
    if (import.meta.env.DEV && scenario) {
      const { mockAnalyticsResponse } = await import('./analyticsMock.js');
      if (!this._mockMode) {
        // `pepperx.analyticsMockMode` (Durable or Memory) lets one node exercise both modes' panels.
        let forced = null;
        try {
          forced = window.localStorage.getItem('pepperx.analyticsMockMode');
        } catch {
          forced = null;
        }
        const info = forced ? null : await this.serverInfo().catch(() => null);
        this._mockMode = (forced || info?.Mode) === 'Memory' ? 'Memory' : 'Durable';
      }
      // A short delay so loading states are visible and request ordering behaves like a network.
      await new Promise((resolve) => setTimeout(resolve, 60));
      const { status, body } = mockAnalyticsResponse(method, path, { mode: this._mockMode, scenario });
      if (status >= 400) throw new ApiError(status, body?.Error ?? 'InternalError', body?.Message ?? `Request failed with status ${status}.`, JSON.stringify(body));
      return body;
    }
    return this._request(method, path);
  }

  /** `GET /admin/analytics/series?metric=requests|errors|latency|throughput` (AnalyticsSeriesResponse). */
  analyticsSeries(query = {}) {
    return this._analytics('GET', 'series', query);
  }

  /** `GET /admin/analytics/breakdown?groupBy=&orderBy=&limit=` (AnalyticsBreakdownResponse). */
  analyticsBreakdown(query = {}) {
    return this._analytics('GET', 'breakdown', query);
  }

  /** `GET /admin/analytics/histogram?measure=ttfb|total|requestBytes|responseBytes`. */
  analyticsHistogram(query = {}) {
    return this._analytics('GET', 'histogram', query);
  }

  /** `GET /admin/analytics/gauges?metric=<AnalyticsGaugeEnum>[,...]&groupBy=` (AnalyticsGaugeResponse). */
  analyticsGauges(query = {}) {
    return this._analytics('GET', 'gauges', query);
  }

  /** `GET /admin/analytics/live` (AnalyticsLiveResponse): connections, uploads, capacity, read now. */
  analyticsLive(query = {}) {
    return this._analytics('GET', 'live', query);
  }

  /** `GET /admin/analytics/slow-requests?limit=` (AnalyticsSlowRequestPage). */
  analyticsSlowRequests(query = {}) {
    return this._analytics('GET', 'slow-requests', query);
  }

  /** `GET /admin/analytics/top-keys?container=&limit=` (AnalyticsTopKeysResponse). */
  analyticsTopKeys(query = {}) {
    return this._analytics('GET', 'top-keys', query);
  }

  /** `GET /admin/analytics/catalog` (AnalyticsCatalog): filter lists, tiers, storage, settings. */
  analyticsCatalog(query = {}) {
    return this._analytics('GET', 'catalog', query);
  }

  /** `DELETE /admin/analytics?confirm=true`: clears every tier. Without `confirm` the server answers 400. */
  resetAnalytics({ confirm = false } = {}) {
    return this._analytics('DELETE', '', confirm ? { confirm: 'true' } : {});
  }

  /**
   * The Analytics settings block (`AnalyticsSettingsView` on `GET /admin/settings`), or null on a node
   * that does not report one. In mock mode the defaults of M25.8 stand in.
   */
  async analyticsSettings() {
    const settings = await this.serverSettings().catch(() => null);
    if (settings?.Analytics) return settings.Analytics;
    if (import.meta.env.DEV && analyticsMockScenario()) {
      if (!this._mockSettings) {
        const { MOCK_SETTINGS } = await import('./analyticsMock.js');
        this._mockSettings = { ...MOCK_SETTINGS };
      }
      return this._mockSettings;
    }
    return null;
  }

  /**
   * Save Analytics settings through the flat optional fields on `UpdateSettingsRequest`
   * (`AnalyticsEnabled`, `AnalyticsFlushIntervalSeconds`, ...), with the options of `updateServerSettings`. Returns the settings with the
   * new `Analytics` block.
   */
  async updateAnalyticsSettings(values, options) {
    const flat = {};
    for (const [name, value] of Object.entries(values)) flat[`Analytics${name}`] = value;
    if (import.meta.env.DEV && analyticsMockScenario()) {
      const current = await this.analyticsSettings();
      this._mockSettings = { ...current, ...values };
      return { Analytics: this._mockSettings };
    }
    return this.updateServerSettings(flat, options);
  }

  // --------------------------------------------------------------- openapi

  openApiSpec() {
    return this._request('GET', '/openapi.json');
  }

  /**
   * Execute an arbitrary request for the API Explorer, returning the raw Response so the caller can
   * inspect status, headers, and timing.
   */
  executeExplorer({ method, path, query, headers, body }) {
    const url = this.baseUrl + path + buildQuery(query);
    const init = { method, headers: { ...(headers || {}) } };
    if (body !== undefined && body !== null && body !== '') {
      init.body = body;
      if (!init.headers['Content-Type']) init.headers['Content-Type'] = 'application/json';
    }
    return fetch(url, init);
  }
}
