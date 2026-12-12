/**
 * The PepperX REST client, pointed at Warden's REST data plane (W8, W16.6).
 *
 * The copied PepperX views call `ApiClient` (`@utils/api.js`) with PepperX's own paths. Through Warden those paths
 * stay the same; every request only gains the session token (`Authorization: Bearer`) and the active tenant
 * (`x-tenant-guid`, which a system administrator needs and a tenant principal may send). Warden's own refusals answer
 * camelCase `ErrorResponse` (`error`, `message`) where PepperX answers PascalCase, so both are read. A 401 ends the
 * session through the same `auth:unauthorized` event the management client raises.
 */

import ApiClient, { ApiError, keyQuery, versionQuery } from '@utils/api.js';
import { downloadBlob } from '@utils/chartExport.js';
import { resolveKey } from '@utils/keys.js';
import { UNAUTHORIZED_EVENT } from './transport.js';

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
 * refuse replaced by `_`, or `object` for a binary, empty, or dots-only key.
 * @param {string|object|Uint8Array|null} key
 * @returns {string}
 */
export function downloadFileName(key) {
  const text = resolveKey(key)?.text;
  if (!text) return 'object';
  const segment = text.split('/').filter((part) => part.length > 0).pop() || '';
  const cleaned = segment.replace(UNSAFE_FILE_CHARACTERS, '_').trim();
  if (cleaned.length === 0 || /^\.+$/.test(cleaned)) return 'object';
  return cleaned.slice(0, 200);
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
    const name = downloadFileName(key);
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

  /** The API Explorer's raw execution, with the same headers unless the caller set its own `Authorization`. */
  executeExplorer(request) {
    const headers = { ...(request.headers || {}) };
    const hasAuth = Object.keys(headers).some((name) => name.toLowerCase() === 'authorization');
    const extra = this.authHeaders();
    if (hasAuth) delete extra.Authorization;
    return super.executeExplorer({ ...request, headers: { ...extra, ...headers } });
  }
}
