/**
 * The signed-in session (W16.3): server URLs, token, the `whoami` answer, the active tenant, and the management
 * server's health.
 *
 * - Login calls `POST /v1.0/token` with `x-email` and `x-password` (plus `x-tenant-guid` when a tenant is named), or
 *   with `x-access-key` and `x-secret-key`, then `GET /v1.0/whoami` for roles and effective permissions.
 * - The token rides on every call as `Authorization: Bearer`, read through a ref so a refresh needs no new client.
 * - The token is refreshed (`POST /v1.0/token/refresh`) a minute before it expires, or at 80 percent of its life when
 *   that is sooner. A failed refresh ends the session.
 * - Any authenticated call answered 401 raises `auth:unauthorized`; the session ends and login says why.
 * - Logout revokes the session (`DELETE /v1.0/token`), clears local state, and keeps the chosen language.
 *
 * The session lives in localStorage so a reload stays signed in (FRONTEND_ARCHITECTURE.md, AuthContext pattern).
 */

import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';

import WardenApi from '../api/wardenApi.js';
import { UNAUTHORIZED_EVENT } from '../api/transport.js';
import { currentLocale } from '../../i18n/index.js';
import { wardenConfig } from '../config.js';
import { allows, can, isGlobalAdmin, roleBadge } from './access.js';

export const SESSION_KEY = 'warden.session';
export const TENANT_KEY = 'warden.activeTenant';
export const SERVERS_KEY = 'warden.servers';

/** Refresh this long before expiry. */
const REFRESH_MARGIN_MS = 60_000;
/** Never schedule a refresh sooner than this, so a clock skew cannot spin. */
const MIN_REFRESH_DELAY_MS = 5_000;
/** How often the topbar re-checks `/v1.0/api/health`. */
export const HEALTH_INTERVAL_MS = 15_000;

const AuthContext = createContext(null);

function readJson(key) {
  try {
    const raw = window.localStorage.getItem(key);
    return raw ? JSON.parse(raw) : null;
  } catch {
    return null;
  }
}

function writeJson(key, value) {
  try {
    if (value === null || value === undefined) window.localStorage.removeItem(key);
    else window.localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // Private browsing or a full quota: the session still works until the tab closes.
  }
}

/** Server URLs to prefill on the login page: the last ones used, else the runtime configuration. */
export function rememberedServers() {
  const config = wardenConfig();
  const saved = readJson(SERVERS_KEY) || {};
  return {
    managementUrl: saved.managementUrl || config.managementUrl,
    dataUrl: saved.dataUrl || config.dataUrl,
  };
}

/** The longest delay `setTimeout` accepts. */
const MAX_TIMER_MS = 2_147_483_647;

/** Delay before refreshing a token that expires at `expiresUtc`, given it was issued at `issuedMs`. */
export function refreshDelay(expiresUtc, now = Date.now(), issuedMs = now) {
  const expires = new Date(expiresUtc).getTime();
  if (!Number.isFinite(expires)) return null;
  const lifetime = Math.max(0, expires - issuedMs);
  const byMargin = expires - REFRESH_MARGIN_MS;
  const byFraction = issuedMs + lifetime * 0.8;
  // setTimeout holds a signed 32-bit delay; a longer one would fire at once. Re-check after the cap instead.
  return Math.min(MAX_TIMER_MS, Math.max(MIN_REFRESH_DELAY_MS, Math.min(byMargin, byFraction) - now));
}

const trimUrl = (url) => String(url || '').trim().replace(/\/+$/, '');

export function AuthProvider({ children }) {
  const stored = useMemo(() => readJson(SESSION_KEY), []);
  const [session, setSession] = useState(stored);
  const [whoami, setWhoami] = useState(null);
  const [status, setStatus] = useState(stored?.token ? 'restoring' : 'anonymous');
  const [endReason, setEndReason] = useState(null);
  const [activeTenantId, setActiveTenantState] = useState(() => readJson(TENANT_KEY));
  const [health, setHealth] = useState({ state: 'checking', report: null });

  const tokenRef = useRef(stored?.token || null);
  const issuedRef = useRef(Date.now());

  const managementUrl = session?.managementUrl || rememberedServers().managementUrl;
  const api = useMemo(
    () => new WardenApi({ baseUrl: managementUrl, getToken: () => tokenRef.current, getLocale: currentLocale }),
    [managementUrl],
  );

  // ------------------------------------------------------------------ helpers

  const clear = useCallback((reason) => {
    tokenRef.current = null;
    writeJson(SESSION_KEY, null);
    setSession((previous) => (previous ? { managementUrl: previous.managementUrl, dataUrl: previous.dataUrl } : null));
    setWhoami(null);
    setStatus('anonymous');
    setEndReason(reason);
  }, []);

  const adopt = useCallback((nextSession, me) => {
    tokenRef.current = nextSession.token;
    issuedRef.current = Date.now();
    writeJson(SESSION_KEY, nextSession);
    writeJson(SERVERS_KEY, { managementUrl: nextSession.managementUrl, dataUrl: nextSession.dataUrl });
    setSession(nextSession);
    setWhoami(me);
    setEndReason(null);
    setStatus('authenticated');
    // A tenant principal is always in its own tenant; an administrator keeps the tenant it last switched to.
    if (!isGlobalAdmin(me)) {
      setActiveTenantState(me?.tenantId || null);
      writeJson(TENANT_KEY, null);
    }
  }, []);

  // ------------------------------------------------------------------ restore

  const restore = useCallback(async () => {
    const saved = readJson(SESSION_KEY);
    if (!saved?.token) {
      setStatus('anonymous');
      return;
    }
    setStatus('restoring');
    tokenRef.current = saved.token;
    const client = new WardenApi({ baseUrl: saved.managementUrl, getToken: () => tokenRef.current, getLocale: currentLocale });
    try {
      const me = await client.whoami();
      adopt(saved, me);
    } catch (error) {
      if (error?.isNetworkError) {
        // Keep the stored session: the server may only be restarting. Login offers to try again.
        tokenRef.current = null;
        setStatus('anonymous');
        setEndReason('unreachable');
      } else {
        clear('expired');
      }
    }
  }, [adopt, clear]);

  useEffect(() => {
    if (stored?.token) void restore();
    // Restore once on mount.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // ------------------------------------------------------------------ login and logout

  /**
   * Sign in. Throws a `WardenApiError` on failure, so the login form can show the reason.
   *
   * @param {object} form
   * @param {string} form.managementUrl
   * @param {string} form.dataUrl
   * @param {'password'|'accessKey'} form.method
   * @param {string} [form.email]
   * @param {string} [form.password]
   * @param {string} [form.tenantId]
   * @param {string} [form.accessKey]
   * @param {string} [form.secretKey]
   */
  const login = useCallback(
    async (form) => {
      const servers = { managementUrl: trimUrl(form.managementUrl), dataUrl: trimUrl(form.dataUrl) };
      let token = null;
      const client = new WardenApi({ baseUrl: servers.managementUrl, getToken: () => token, getLocale: currentLocale });
      const issued = await client.issueToken({
        method: form.method,
        email: form.email?.trim(),
        password: form.password,
        tenantId: form.tenantId?.trim() || null,
        accessKey: form.accessKey?.trim(),
        secretKey: form.secretKey,
      });
      token = issued.token;
      const me = await client.whoami();
      adopt(
        {
          ...servers,
          token: issued.token,
          expiresUtc: issued.expiresUtc,
          sessionId: issued.sessionId,
          principalType: issued.principalType,
          tenantId: issued.tenantId ?? me.tenantId ?? null,
        },
        me,
      );
      return me;
    },
    [adopt],
  );

  const logout = useCallback(
    async (reason = 'loggedOut') => {
      if (reason === 'loggedOut' && tokenRef.current) {
        try {
          await api.revokeToken();
        } catch {
          // The session may already be gone; local state is cleared either way.
        }
      }
      clear(reason);
    },
    [api, clear],
  );

  // A 401 on any authenticated call ends the session.
  useEffect(() => {
    const onUnauthorized = () => {
      if (tokenRef.current) clear('expired');
    };
    window.addEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, onUnauthorized);
  }, [clear]);

  // ------------------------------------------------------------------ refresh

  useEffect(() => {
    if (status !== 'authenticated' || !session?.expiresUtc) return undefined;
    const delay = refreshDelay(session.expiresUtc, Date.now(), issuedRef.current);
    if (delay === null) return undefined;
    const timer = window.setTimeout(async () => {
      try {
        const refreshed = await api.refreshToken();
        const next = { ...session, token: refreshed.token, expiresUtc: refreshed.expiresUtc, sessionId: refreshed.sessionId || session.sessionId };
        tokenRef.current = refreshed.token;
        issuedRef.current = Date.now();
        writeJson(SESSION_KEY, next);
        setSession(next);
      } catch {
        clear('expired');
      }
    }, delay);
    return () => window.clearTimeout(timer);
  }, [status, session, api, clear]);

  // ------------------------------------------------------------------ health

  const checkHealth = useCallback(async () => {
    try {
      const report = await api.health();
      setHealth({ state: 'healthy', report });
    } catch (error) {
      setHealth({ state: error?.isNetworkError ? 'unreachable' : 'unhealthy', report: null });
    }
  }, [api]);

  useEffect(() => {
    if (status !== 'authenticated') return undefined;
    void checkHealth();
    const timer = window.setInterval(checkHealth, HEALTH_INTERVAL_MS);
    return () => window.clearInterval(timer);
  }, [status, checkHealth]);

  // ------------------------------------------------------------------ tenant

  const setActiveTenant = useCallback(
    (tenantId) => {
      if (!isGlobalAdmin(whoami)) return;
      setActiveTenantState(tenantId || null);
      writeJson(TENANT_KEY, tenantId || null);
    },
    [whoami],
  );

  // An administrator's remembered tenant can be gone (deleted, or the database was reset): forget it, so tenant pages
  // ask for a tenant instead of answering "Not found" for every request.
  useEffect(() => {
    if (status !== 'authenticated' || !isGlobalAdmin(whoami) || !activeTenantId) return undefined;
    let cancelled = false;
    api
      .collection('tenants')
      .read(activeTenantId)
      .catch((error) => {
        if (cancelled || error?.status !== 404) return;
        setActiveTenantState(null);
        writeJson(TENANT_KEY, null);
      });
    return () => {
      cancelled = true;
    };
  }, [status, whoami, activeTenantId, api]);

  const tenantId = isGlobalAdmin(whoami) ? activeTenantId : whoami?.tenantId || null;
  const getToken = useCallback(() => tokenRef.current, []);

  const value = useMemo(
    () => ({
      status,
      isAuthenticated: status === 'authenticated',
      isRestoring: status === 'restoring',
      endReason,
      session,
      whoami,
      api,
      // The current session token, for clients other than the management API (the data plane, W16.6).
      getToken,
      managementUrl,
      dataUrl: session?.dataUrl || rememberedServers().dataUrl,
      tenantId,
      tenantName: tenantId && tenantId === whoami?.tenantId ? whoami?.tenantName : null,
      setActiveTenant,
      badge: roleBadge(whoami),
      can: (resource, operation) => can(whoami, resource, operation),
      allows: (requires) => allows(whoami, requires),
      health,
      checkHealth,
      login,
      logout,
      restore,
    }),
    [status, endReason, session, whoami, api, getToken, managementUrl, tenantId, setActiveTenant, health, checkHealth, login, logout, restore],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

/** Access the session. Throws outside the provider. */
export function useAuth() {
  const context = useContext(AuthContext);
  if (!context) throw new Error('useAuth must be used within an AuthProvider.');
  return context;
}

export default AuthContext;
