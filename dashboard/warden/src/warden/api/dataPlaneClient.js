/**
 * The PepperX REST client, pointed at Warden's REST data plane (W8, W16.6).
 *
 * The copied PepperX views call `ApiClient` (`@utils/api.js`) with PepperX's own paths. Through Warden those paths
 * stay the same; every request only gains the session token (`Authorization: Bearer`) and the active tenant
 * (`x-tenant-guid`, which a system administrator needs and a tenant principal may send). Warden's own refusals answer
 * camelCase `ErrorResponse` (`error`, `message`) where PepperX answers PascalCase, so both are read. A 401 ends the
 * session through the same `auth:unauthorized` event the management client raises.
 */

import ApiClient, { ApiError } from '@utils/api.js';
import { UNAUTHORIZED_EVENT } from './transport.js';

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

  /** The API Explorer's raw execution, with the same headers unless the caller set its own `Authorization`. */
  executeExplorer(request) {
    const headers = { ...(request.headers || {}) };
    const hasAuth = Object.keys(headers).some((name) => name.toLowerCase() === 'authorization');
    const extra = this.authHeaders();
    if (hasAuth) delete extra.Authorization;
    return super.executeExplorer({ ...request, headers: { ...extra, ...headers } });
  }
}
