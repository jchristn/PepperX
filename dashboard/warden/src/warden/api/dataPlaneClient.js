/**
 * The PepperX REST client, pointed at Warden's REST data plane (W8, W16.6).
 *
 * The copied PepperX views call `ApiClient` (`@utils/api.js`) with PepperX's own paths. Through Warden those paths
 * stay the same; every request only gains the session token (`Authorization: Bearer`) and the active tenant
 * (`x-tenant-guid`, which a system administrator needs and a tenant principal may send). Warden's own refusals answer
 * camelCase `ErrorResponse` (`error`, `message`) where PepperX answers PascalCase, so both are read. A 401 ends the
 * session through the same `auth:unauthorized` event the management client raises.
 */

import ApiClient, { ApiError, ENVELOPE_CONTENT_TYPE, buildQuery, keyQuery, versionQuery } from '@utils/api.js';
import { downloadBlob } from '@utils/chartExport.js';
import { resolveKey } from '@utils/keys.js';
import i18n from '../../i18n/index.js';
import { UNAUTHORIZED_EVENT } from './transport.js';

/**
 * The paging shape every table uses, from the node's enumeration envelope (`Objects`, `TotalRecords`,
 * `RecordsRemaining`, `ContinuationToken`, `EndOfResults`).
 * @param {object} payload
 */
export function toSnapshotPage(payload) {
  return {
    items: payload?.Objects ?? [],
    totalCount: payload?.TotalRecords ?? 0,
    remaining: payload?.RecordsRemaining ?? 0,
    continuationToken: payload?.ContinuationToken ?? null,
    endOfResults: payload?.EndOfResults ?? true,
  };
}

/** Containers per page when listing them for the summary cards. */
const STATS_PAGE_SIZE = 100;

/** Containers whose objects are counted for the summary cards; past this the object total is unknown. */
export const STATS_CONTAINER_LIMIT = 200;

/** Containers listed in a tenant's analytics catalog (the toolbar's container filter). */
export const CATALOG_CONTAINER_LIMIT = 1000;

/** Object counts requested at once. */
const STATS_CONCURRENCY = 6;

/** Characters a file system refuses in a file name (control characters included). */
// eslint-disable-next-line no-control-regex
const UNSAFE_FILE_CHARACTERS = /[\\/:*?"<>|\u0000-\u001f]/g;

/**
 * The file name a downloaded object is saved under: the last segment of a text key, with characters file systems
 * refuse replaced by `_`, or `object` for a binary, empty, or dots-only key. The envelope of a structured value is JSON.
 * @param {string|object|Uint8Array|null} key
 * @param {object} [options]
 * @param {boolean} [options.isEnvelope]
 * @returns {string}
 */
export function downloadFileName(key, { isEnvelope = false } = {}) {
  const segment = (resolveKey(key)?.text || '').split('/').filter((part) => part.length > 0).pop() || '';
  const cleaned = segment.replace(UNSAFE_FILE_CHARACTERS, '_').trim();
  const name = cleaned.length === 0 || /^\.+$/.test(cleaned) ? 'object' : cleaned.slice(0, 200);
  return isEnvelope && !name.toLowerCase().endsWith('.json') ? `${name}.json` : name;
}

/** Whether an answer is a structured value's JSON envelope, not a string's own bytes. */
function isEnvelopeAnswer(response) {
  const type = response.headers.get('x-pepperx-value-type');
  return (Boolean(type) && type !== 'String') || (response.headers.get('Content-Type') || '').toLowerCase().startsWith(ENVELOPE_CONTENT_TYPE);
}

export default class WardenDataClient extends ApiClient {
  /**
   * @param {string} baseUrl Warden's REST data plane, for example `http://127.0.0.1:8000`.
   * @param {object} options
   * @param {() => (string|null)} options.getToken
   * @param {() => (string|null)} [options.getTenantId]
   */
  constructor(baseUrl, { getToken, getTenantId = () => null, nodeScope = false, systemAdmin = false }) {
    super(baseUrl);
    this.getToken = getToken;
    this.getTenantId = getTenantId;
    /** Node pages (Capacity for system administrators, Clients, Node settings) read the node's own figures. */
    this.nodeScope = Boolean(nodeScope);
    /** Whether the caller is a system administrator, who may read the node-wide analytics views. */
    this.systemAdmin = Boolean(systemAdmin);
    /** A plain link to this client's URLs carries no session and would be refused (`@utils/download.js`). */
    this.signsRequests = true;
  }

  /**
   * True on the tenant's data pages: what the copied views show is the active tenant's, and node-wide choices (a
   * whole-node backup, say) are not offered.
   */
  get tenantScoped() {
    return !this.nodeScope;
  }

  /** The headers Warden needs on every data plane call. */
  authHeaders() {
    const headers = {};
    const token = this.getToken?.();
    const tenant = this.getTenantId?.();
    if (token) headers.Authorization = `Bearer ${token}`;
    if (tenant) headers['x-tenant-guid'] = tenant;
    return headers;
  }

  async _request(method, path, options = {}) {
    try {
      return await super._request(method, path, { ...options, headers: { ...this.authHeaders(), ...(options.headers || {}) } });
    } catch (error) {
      if (error instanceof ApiError && error.body) {
        try {
          const parsed = JSON.parse(error.body);
          if (!parsed?.Error && parsed?.error) error.errorType = parsed.error;
          if (!parsed?.Message && parsed?.message) error.message = parsed.message;
          if (parsed?.details) error.details = parsed.details;
          // Every page shows this message; Warden's own says that the request is refused, and only `details` says why.
          if (error.status === 403 && parsed?.details?.requiredPermission) error.message = i18n.t('warden.dataPlane.denied', { permission: parsed.details.requiredPermission });
        } catch {
          // Not JSON: keep what the base client derived.
        }
      }
      if (error?.status === 401 && typeof window !== 'undefined') {
        window.dispatchEvent(new CustomEvent(UNAUTHORIZED_EVENT, { detail: { path, code: error.errorType } }));
      }
      throw error;
    }
  }

  /**
   * Tenant-scoped statistics for the summary cards of the copied views (Containers, Objects, Uploads), in the shape of
   * PepperX's `/v1.0/admin/stats`. Warden refuses that route to tenants, and for a system administrator it counts the
   * whole node rather than the selected tenant, so the figures come from the data plane instead: the containers the
   * caller can see, and each one's object count (an object enumeration of one row). The data plane reports no byte
   * totals or free storage per tenant, so `TotalBytes` and `StorageFreeBytes` are null and the cards show `-`. Object
   * counts stop at `STATS_CONTAINER_LIMIT` containers; past that, and when any count fails, the total is null.
   * On a node with versioning each row also carries the container record's `VersioningState`,
   * `NoncurrentVersionCount`, `NoncurrentBytes`, and `DeleteMarkerCount`.
   * @returns {Promise<{ContainerCount: number, ObjectCount: (number|null), TotalBytes: null, StorageFreeBytes: null,
   *   Containers: {Name: string, ObjectCount: (number|null), TotalBytes: null}[], TenantScoped: true}>}
   */
  statistics() {
    return this.nodeScope ? super.statistics() : this.tenantStatistics();
  }

  /**
   * The tenant figures above for the active tenant, whatever the page (the Capacity page's tenant view calls it).
   * @returns {Promise<object>}
   */
  async tenantStatistics() {
    const containers = [];
    let containerCount = 0;
    for (let skip = 0; ; ) {
      const page = await this.enumerateContainers({ pageSize: STATS_PAGE_SIZE, skip });
      containerCount = Math.max(page.totalCount, skip + page.items.length);
      containers.push(...page.items);
      skip += page.items.length;
      if (page.items.length === 0 || page.endOfResults || skip >= page.totalCount || containers.length >= STATS_CONTAINER_LIMIT) break;
    }

    const counted = containers.slice(0, STATS_CONTAINER_LIMIT);
    // A node with versioning carries the noncurrent counters on the container record (S3_VERSIONING_PLAN.md D8).
    const rows = counted.map((container) => ({
      Name: container.Name,
      ObjectCount: null,
      TotalBytes: null,
      ...(container.VersioningState === undefined
        ? {}
        : {
            VersioningState: container.VersioningState,
            NoncurrentVersionCount: container.NoncurrentVersionCount ?? null,
            NoncurrentBytes: container.NoncurrentBytes ?? null,
            DeleteMarkerCount: container.DeleteMarkerCount ?? null,
          }),
    }));
    let next = 0;
    const worker = async () => {
      while (next < rows.length) {
        const row = rows[next];
        next += 1;
        try {
          const page = await this.enumerateObjects(row.Name, { pageSize: 1 });
          row.ObjectCount = page.totalCount;
        } catch {
          row.ObjectCount = null;
        }
      }
    };
    await Promise.all(Array.from({ length: Math.min(STATS_CONCURRENCY, rows.length) }, worker));

    const complete = counted.length === containerCount && rows.every((row) => row.ObjectCount !== null);
    return {
      ContainerCount: containerCount,
      ObjectCount: complete ? rows.reduce((sum, row) => sum + row.ObjectCount, 0) : null,
      TotalBytes: null,
      StorageFreeBytes: null,
      Containers: rows,
      TenantScoped: true,
    };
  }

  /**
   * Download an object's payload through the data plane and save it as a file. A plain link to `objectUrl` carries
   * no token, and Warden's REST data plane takes credentials only in headers, so the link answers 401; the payload is
   * fetched with the session headers instead and saved from a blob.
   * With `versionId` the download is that version of the object (a delete marker's version ID answers 405).
   * @param {string} container
   * @param {string|object|Uint8Array} key
   * @param {Document} [doc]
   * @param {{versionId?: string}} [options]
   * @returns {Promise<string>} The file name used.
   */
  async downloadObject(container, key, doc = document, { versionId } = {}) {
    const path = `/v1.0/containers/${encodeURIComponent(container)}/object?${keyQuery(key)}${versionQuery(versionId)}`;
    const response = await this._request('GET', path, { raw: true });
    const blob = await response.blob();
    const name = downloadFileName(key, { isEnvelope: isEnvelopeAnswer(response) });
    downloadBlob(blob, name, doc);
    return name;
  }

  /**
   * The analytics catalog. Warden answers `/v1.0/admin/analytics/catalog` to system administrators only, because it
   * lists every container on the node and node-wide operation counts. For anyone else the catalog is built here
   * from what the tenant may see: its containers (the toolbar's container filter) and no operations, nodes, or
   * storage figures. `TenantScoped` marks it, and `Enabled` is unknown (null) so no "recording is off" banner shows.
   * @param {object} [query]
   * @returns {Promise<object>}
   */
  async analyticsCatalog(query = {}) {
    if (this.systemAdmin) return super.analyticsCatalog(query);
    const containers = [];
    for (let skip = 0; containers.length < CATALOG_CONTAINER_LIMIT; ) {
      const page = await this.enumerateContainers({ pageSize: STATS_PAGE_SIZE, skip });
      containers.push(...page.items);
      skip += page.items.length;
      if (page.items.length === 0 || page.endOfResults || skip >= page.totalCount) break;
    }
    return {
      Enabled: null,
      CaptureKeys: true,
      Protocols: [],
      Operations: [],
      Containers: containers.map((container) => ({ Id: container.Id, Name: container.Name })),
      Tiers: [],
      Nodes: [],
      TenantScoped: true,
    };
  }

  // ------------------------------------------------------------- snapshots (SN13)
  //
  // Warden serves the node's snapshot routes on its data plane with the same paths; container names are the tenant's
  // names. A snapshot is named in a path by its identifier (`snp_...`) or its name. Every list answers the
  // enumeration envelope, normalized here into the paging shape the tables use.

  _snapshotPath(container, snapshot = null) {
    const base = `/v1.0/containers/${encodeURIComponent(container)}/snapshots`;
    return snapshot ? `${base}/${encodeURIComponent(snapshot)}` : base;
  }

  /** One page of a container's snapshots, newest first (deleted containers' snapshots by the old name too). */
  async listSnapshots(container, { maxResults = 100, continuationToken, skip, kind } = {}) {
    return toSnapshotPage(await this._request('GET', `${this._snapshotPath(container)}${buildQuery({ maxResults, continuationToken, skip, kind })}`));
  }

  /**
   * One page of every snapshot the caller may read in the tenant, deleted containers included. `container` keeps one
   * container's; `containers` (an array) several.
   */
  async listAllSnapshots({ maxResults = 100, continuationToken, skip, kind, container, containers } = {}) {
    const names = Array.isArray(containers) && containers.length ? containers.join(',') : undefined;
    return toSnapshotPage(await this._request('GET', `/v1.0/snapshots${buildQuery({ maxResults, continuationToken, skip, kind, container, containers: names })}`));
  }

  /** Take a snapshot. `retentionDays` or `expiresUtc` (ISO 8601), never both; neither keeps it until deleted. */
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

  readSnapshotById(id) {
    return this._request('GET', `/v1.0/snapshots/${encodeURIComponent(id)}`);
  }

  deleteSnapshot(container, snapshot) {
    return this._request('DELETE', this._snapshotPath(container, snapshot));
  }

  deleteSnapshotById(id) {
    return this._request('DELETE', `/v1.0/snapshots/${encodeURIComponent(id)}`);
  }

  /** One page of a snapshot's objects in key order; `includeVersions` adds noncurrent versions and delete markers. */
  async listSnapshotObjects(container, snapshot, { maxResults = 100, continuationToken, prefix, includeVersions } = {}) {
    const query = buildQuery({ maxResults, continuationToken, prefix, includeVersions: includeVersions ? 'true' : undefined });
    return toSnapshotPage(await this._request('GET', `${this._snapshotPath(container, snapshot)}/objects${query}`));
  }

  /** The record of one object as the snapshot holds it (no payload). */
  readSnapshotObjectMetadata(container, snapshot, key, { versionId } = {}) {
    return this._request('GET', `${this._snapshotPath(container, snapshot)}/object/metadata?${keyQuery(key)}${versionQuery(versionId)}`);
  }

  /** An object as the snapshot holds it, in the shape of `readValue` (`ValueViewer`'s `read`). */
  readSnapshotValue(container, snapshot, key, options = {}) {
    return this._readValueAt(`${this._snapshotPath(container, snapshot)}/object`, key, options);
  }

  /**
   * Download an object as the snapshot holds it and save it as a file, with the session headers as
   * {@link downloadObject}. A structured value downloads as its JSON envelope.
   * @returns {Promise<string>} The file name used.
   */
  async downloadSnapshotObject(container, snapshot, key, { versionId } = {}, doc = document) {
    const path = `${this._snapshotPath(container, snapshot)}/object?${keyQuery(key)}${versionQuery(versionId)}`;
    const response = await this._request('GET', path, { raw: true });
    const blob = await response.blob();
    const name = downloadFileName(key, { isEnvelope: isEnvelopeAnswer(response) });
    downloadBlob(blob, name, doc);
    return name;
  }

  /**
   * What a rollback to the snapshot would do now, changing nothing: the rollback result's counts, plus
   * `Changes` (`{ Key, Change: 'Restore' | 'Delete' }`, at most 1000), and `ChangesTruncated`. An estimate, since
   * writers go on.
   */
  previewRollback(container, snapshot, { signal } = {}) {
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/rollback/preview`, { signal });
  }

  /** Make the container match the snapshot; `preserveCurrent` (default true) takes a safety snapshot first. */
  rollbackSnapshot(container, snapshot, { preserveCurrent = true, safetySnapshotName } = {}) {
    const body = { PreserveCurrent: Boolean(preserveCurrent) };
    if (safetySnapshotName) body.SafetySnapshotName = safetySnapshotName;
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/rollback`, { body });
  }

  /**
   * Restore `keys` (at most 1000), a `prefix`, or everything (`all: true`; the controller refuses a restore that names
   * none of them), into the container or `targetContainer`.
   */
  restoreSnapshot(container, snapshot, { keys, prefix, all = false, targetContainer, overwrite = true } = {}) {
    const body = { Overwrite: Boolean(overwrite) };
    if (keys?.length) body.Keys = keys;
    if (prefix) body.Prefix = prefix;
    if (all) body.All = true;
    if (targetContainer) body.TargetContainer = targetContainer;
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/restore`, { body });
  }

  /** Create container `name` as a full copy of the snapshot. Answers the clone record (`State` Copying unless `wait`). */
  cloneSnapshot(container, snapshot, { name, wait = false } = {}) {
    return this._request('POST', `${this._snapshotPath(container, snapshot)}/clone`, { body: { Name: name, Wait: Boolean(wait) } });
  }

  /** Create container `name` as a full copy of the container now, through an implicit snapshot. */
  cloneContainer(container, { name, keepSnapshot = false, wait = false } = {}) {
    return this._request('POST', `/v1.0/containers/${encodeURIComponent(container)}/clone`, {
      body: { Name: name, KeepSnapshot: Boolean(keepSnapshot), Wait: Boolean(wait) },
    });
  }

  /** The clone record of a container made by a clone. */
  readClone(container) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/clone`);
  }

  /** Live bytes, bytes only the container's snapshots hold, and bytes they share with live data. */
  readSnapshotSpace(container) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/snapshot-space`);
  }

  /** What the container was cloned from, and the clones made from it (Warden leaves out other tenants' rows). */
  readLineage(container) {
    return this._request('GET', `/v1.0/containers/${encodeURIComponent(container)}/lineage`);
  }

  _schedulePath(container, schedule = null) {
    const base = `/v1.0/containers/${encodeURIComponent(container)}/snapshot-schedules`;
    return schedule ? `${base}/${encodeURIComponent(schedule)}` : base;
  }

  async listSnapshotSchedules(container, { maxResults = 100, continuationToken } = {}) {
    return toSnapshotPage(await this._request('GET', `${this._schedulePath(container)}${buildQuery({ maxResults, continuationToken })}`));
  }

  _scheduleBody({ cron, keepLast, keepHourly, keepDaily, keepWeekly, enabled = true } = {}) {
    const count = (value) => (value === undefined || value === null || value === '' ? null : Number(value));
    return { Cron: cron, KeepLast: count(keepLast), KeepHourly: count(keepHourly), KeepDaily: count(keepDaily), KeepWeekly: count(keepWeekly), Enabled: Boolean(enabled) };
  }

  /**
   * Create or replace a schedule: `cron`, the keep rules (null leaves one out), and `enabled`. With `createOnly` a name
   * already in use answers 409 `Conflict` and changes nothing.
   */
  putSnapshotSchedule(container, name, { createOnly = false, ...schedule } = {}) {
    const body = this._scheduleBody(schedule);
    if (createOnly) body.CreateOnly = true;
    return this._request('PUT', this._schedulePath(container, name), { body });
  }

  /**
   * What the next run of a schedule would keep and delete, saving nothing: `{ Kept, Deleted, FreedBytes, Snapshots }`.
   * It counts the snapshot that run takes; `FreedBytes` is at least what is freed.
   */
  previewSnapshotSchedule(container, name, schedule, { signal } = {}) {
    return this._request('POST', `${this._schedulePath(container, name)}/preview`, { body: this._scheduleBody(schedule), signal });
  }

  readSnapshotSchedule(container, name) {
    return this._request('GET', this._schedulePath(container, name));
  }

  deleteSnapshotSchedule(container, name) {
    return this._request('DELETE', this._schedulePath(container, name));
  }

  /** The API Explorer's raw execution, with the same headers unless the caller set its own `Authorization`. */
  executeExplorer(request) {
    const headers = { ...(request.headers || {}) };
    const hasAuth = Object.keys(headers).some((name) => name.toLowerCase() === 'authorization');
    const extra = this.authHeaders();
    if (hasAuth) delete extra.Authorization;
    return super.executeExplorer({ ...request, headers: { ...extra, ...headers } });
  }
}
