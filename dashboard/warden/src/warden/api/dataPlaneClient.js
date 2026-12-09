/**
 * The PepperX REST client, pointed at Warden's REST data plane (W8, W16.6).
 *
 * The copied PepperX views call `ApiClient` (`@utils/api.js`) with PepperX's own paths. Through Warden those paths
 * stay the same; every request only gains the session token (`Authorization: Bearer`) and the active tenant
 * (`x-tenant-guid`, which a system administrator needs and a tenant principal may send). Warden's own refusals answer
 * camelCase `ErrorResponse` (`error`, `message`) where PepperX answers PascalCase, so both are read. A 401 ends the
 * session through the same `auth:unauthorized` event the management client raises.
 */

import ApiClient, { ApiError, keyQuery } from '@utils/api.js';
import { downloadBlob } from '@utils/chartExport.js';
import { resolveKey } from '@utils/keys.js';
import { UNAUTHORIZED_EVENT } from './transport.js';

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
  constructor(baseUrl, { getToken, getTenantId = () => null }) {
    super(baseUrl);
    this.getToken = getToken;
    this.getTenantId = getTenantId;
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
   * Download an object's payload through the data plane and save it as a file. A plain link to `objectUrl` carries
   * no token, and Warden's REST data plane takes credentials only in headers, so the link answers 401; the payload is
   * fetched with the session headers instead and saved from a blob.
   * @param {string} container
   * @param {string|object|Uint8Array} key
   * @param {Document} [doc]
   * @returns {Promise<string>} The file name used.
   */
  async downloadObject(container, key, doc = document) {
    const path = `/v1.0/containers/${encodeURIComponent(container)}/object?${keyQuery(key)}`;
    const response = await this._request('GET', path, { raw: true });
    const blob = await response.blob();
    const name = downloadFileName(key);
    downloadBlob(blob, name, doc);
    return name;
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
