/**
 * The active tenant in the topbar. Tenant principals see their tenant; system administrators get a picker filled
 * from `GET /v1.0/tenants` (W15). Until that route exists, the picker accepts a typed tenant ID, so tenant-scoped
 * pages can still be exercised against a server that has W4 only.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useAuth } from '../auth/AuthContext.jsx';
import { isGlobalAdmin } from '../auth/access.js';

const ALL = '';

export default function TenantSwitcher() {
  const { t } = useTranslation();
  const { api, whoami, tenantId, tenantName, setActiveTenant } = useAuth();
  const admin = isGlobalAdmin(whoami);
  const [tenants, setTenants] = useState(null);
  const [typed, setTyped] = useState(tenantId || '');

  useEffect(() => {
    if (!admin) return undefined;
    let alive = true;
    api
      .collection('tenants')
      .list({ page: 1, pageSize: 100, ordering: 'NameAscending' })
      .then((page) => alive && setTenants(page.items))
      .catch(() => alive && setTenants(false));
    return () => {
      alive = false;
    };
  }, [admin, api]);

  if (!admin) {
    return (
      <span className="warden-chip" title={tenantId || ''}>
        <span className="warden-chip-label">{t('warden.shell.tenant')}</span>
        <span className="warden-chip-value">{tenantName || tenantId || t('warden.common.none')}</span>
      </span>
    );
  }

  if (tenants === false) {
    return (
      <form
        className="warden-chip warden-tenant-form"
        onSubmit={(event) => {
          event.preventDefault();
          setActiveTenant(typed.trim() || null);
        }}
      >
        <label className="warden-chip-label" htmlFor="warden-tenant-id">
          {t('warden.shell.tenant')}
        </label>
        <input
          id="warden-tenant-id"
          className="mono"
          value={typed}
          placeholder={t('warden.shell.tenantIdPlaceholder')}
          title={t('warden.shell.tenantTypedHelp')}
          onChange={(event) => setTyped(event.target.value)}
          onBlur={() => setActiveTenant(typed.trim() || null)}
        />
      </form>
    );
  }

  return (
    <label className="warden-chip" htmlFor="warden-tenant-select">
      <span className="warden-chip-label">{t('warden.shell.tenant')}</span>
      <select
        id="warden-tenant-select"
        value={tenantId || ALL}
        onChange={(event) => setActiveTenant(event.target.value || null)}
        title={t('warden.shell.switchTenant')}
      >
        <option value={ALL}>{t('warden.shell.noTenant')}</option>
        {(tenants || []).map((tenant) => (
          <option key={tenant.id} value={tenant.id}>
            {tenant.name}
          </option>
        ))}
        {tenantId && tenants && !tenants.some((tenant) => tenant.id === tenantId) ? <option value={tenantId}>{tenantId}</option> : null}
      </select>
    </label>
  );
}
