/**
 * The active tenant in the topbar. Tenant principals see their tenant; system administrators get a picker filled
 * from `GET /v1.0/tenants` (W15), every page of it. When that list cannot be read, the picker accepts a typed tenant ID, so tenant-scoped
 * pages still work.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useAuth } from '../auth/AuthContext.jsx';
import { isGlobalAdmin } from '../auth/access.js';
import { listAll } from '../api/enumeration.js';

const ALL = '';

export default function TenantSwitcher() {
  const { t } = useTranslation();
  const { api, whoami, tenantId, tenantName, setActiveTenant } = useAuth();
  const admin = isGlobalAdmin(whoami);
  const [tenants, setTenants] = useState(null);
  const [typed, setTyped] = useState(tenantId || '');
  // A tenant selected elsewhere (the setup wizard creates one) that the loaded list does not have yet reloads it.
  const unknown = Boolean(tenantId && Array.isArray(tenants) && !tenants.some((tenant) => tenant.id === tenantId));

  useEffect(() => {
    if (!admin) return undefined;
    let alive = true;
    listAll(api.collection('tenants').list, { ordering: 'NameAscending' })
      .then((items) => alive && setTenants(items))
      .catch(() => alive && setTenants(false));
    return () => {
      alive = false;
    };
  }, [admin, api, unknown]);

  if (!admin) {
    return (
      <span className="warden-chip" data-tour="tenant" title={tenantId || ''}>
        <span className="warden-chip-label">{t('warden.shell.tenant')}</span>
        <span className="warden-chip-value">{tenantName || tenantId || t('warden.common.none')}</span>
      </span>
    );
  }

  if (tenants === false) {
    return (
      <form
        className="warden-chip warden-tenant-form"
        data-tour="tenant"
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
    <label className="warden-chip" data-tour="tenant" htmlFor="warden-tenant-select">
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
