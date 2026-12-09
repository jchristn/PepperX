/**
 * The administration pages (W16.7). Most are a `ResourcePage` over a configuration in `resources.jsx`; Assignments,
 * Audit, the Container registry, Proxy, and Effective permissions add the pieces a plain record table lacks.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import DataTable from '@components/DataTable.jsx';
import EmptyState, { LoadingState } from '@components/EmptyState.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../../auth/AuthContext.jsx';
import { enumLabel, enumList } from '../../format.js';
import ResourcePage from '../../components/ResourcePage.jsx';
import { ChooseTenantState, FailureState, UnavailableState } from '../../components/UnavailableState.jsx';
import {
  accountsConfig,
  administratorsConfig,
  auditConfig,
  credentialScopeAssignmentsConfig,
  credentialsConfig,
  findingsConfig,
  permissionsConfig,
  registryConfig,
  rolePermissionsConfig,
  rolesConfig,
  sessionsConfig,
  tenantsConfig,
  userRoleAssignmentsConfig,
  userRoleMapsConfig,
  usersConfig,
} from './resources.jsx';

export const TenantsView = () => <ResourcePage config={tenantsConfig} />;
export const AccountsView = () => <ResourcePage config={accountsConfig} />;
export const AdministratorsView = () => <ResourcePage config={administratorsConfig} />;
export const UsersView = () => <ResourcePage config={usersConfig} />;
export const CredentialsView = () => <ResourcePage config={credentialsConfig} />;
export const RolesView = () => <ResourcePage config={rolesConfig} />;
export const PermissionsView = () => <ResourcePage config={permissionsConfig} />;
export const RolePermissionsView = () => <ResourcePage config={rolePermissionsConfig} />;
export const SessionsView = () => <ResourcePage config={sessionsConfig} />;

/** Audit: the active tenant's records, or every tenant's for a system administrator with no tenant chosen. */
export function AuditView() {
  const { tenantId, allows } = useAuth();
  const allTenants = allows('globalAdmin') && !tenantId;
  const config = useMemo(() => auditConfig(allTenants), [allTenants]);
  return <ResourcePage key={allTenants ? 'all' : 'tenant'} config={config} />;
}

const ASSIGNMENT_TABS = [
  { id: 'users', config: userRoleAssignmentsConfig },
  { id: 'userRoleMaps', config: userRoleMapsConfig },
  { id: 'credentials', config: credentialScopeAssignmentsConfig },
];

/** Assignments: user role assignments (tenant or resource scope), plain user role maps, and credential scopes. */
export function AssignmentsView() {
  const { t } = useTranslation();
  const [searchParams, setSearchParams] = useSearchParams();
  const active = ASSIGNMENT_TABS.find((tab) => tab.id === searchParams.get('tab')) ?? ASSIGNMENT_TABS[0];

  return (
    <div className="page">
      <PageHeader title={t('warden.nav.assignments')} subtitle={t('warden.pages.assignments.summary')} />
      <div className="tabs" role="tablist" aria-label={t('warden.nav.assignments')}>
        {ASSIGNMENT_TABS.map((tab) => (
          <button
            key={tab.id}
            type="button"
            role="tab"
            aria-selected={tab.id === active.id}
            className={`tab${tab.id === active.id ? ' is-active' : ''}`}
            onClick={() => setSearchParams({ tab: tab.id }, { replace: true })}
          >
            {t(`warden.pages.${tab.config.id}.title`)}
          </button>
        ))}
      </div>
      <div role="tabpanel" className="tab-panel">
        <ResourcePage key={active.id} config={active.config} embedded />
      </div>
    </div>
  );
}

/** Container registry: the tenant's containers and their PepperX names; findings and adoption for system admins. */
export function RegistryView() {
  const { t } = useTranslation();
  const { allows, api, tenantId } = useAuth();
  const { notify } = useApp();
  const [adopting, setAdopting] = useState(false);
  const [form, setForm] = useState({ backendName: '', name: '' });
  const [failure, setFailure] = useState(null);
  const [generation, setGeneration] = useState(0);
  const admin = allows('globalAdmin');

  const adopt = async () => {
    setFailure(null);
    try {
      await api.adoptContainer(tenantId, form);
      notify(t('warden.toasts.adopted', { name: form.name }), 'success');
      setAdopting(false);
      setForm({ backendName: '', name: '' });
      setGeneration((value) => value + 1);
    } catch (error) {
      setFailure(error);
    }
  };

  const config = useMemo(
    () => ({
      ...registryConfig,
      headerActions: () =>
        admin && tenantId ? (
          <button type="button" className="button-secondary" onClick={() => setAdopting(true)}>
            {t('warden.actions.adopt')}
          </button>
        ) : null,
    }),
    [admin, tenantId, t],
  );

  return (
    <>
      <ResourcePage key={generation} config={config} />
      {admin ? (
        <div className="page warden-follow-on">
          <ResourcePage config={findingsConfig} embedded />
        </div>
      ) : null}
      <Modal
        open={adopting}
        onClose={() => setAdopting(false)}
        title={t('warden.pages.registry.adoptTitle')}
        footer={
          <>
            <button type="button" className="button-secondary" onClick={() => setAdopting(false)}>
              {t('warden.common.cancel')}
            </button>
            <button type="button" className="button-primary" disabled={!form.backendName.trim() || !form.name.trim()} onClick={() => void adopt()}>
              {t('warden.actions.adopt')}
            </button>
          </>
        }
      >
        <div className="stack">
          <p className="muted">{t('warden.pages.registry.adoptHelp')}</p>
          {failure ? <FailureState error={failure} /> : null}
          <div className="form-field">
            <label htmlFor="adopt-backend">{t('warden.fields.backendName')}</label>
            <input id="adopt-backend" className="mono" value={form.backendName} onChange={(event) => setForm({ ...form, backendName: event.target.value })} />
          </div>
          <div className="form-field">
            <label htmlFor="adopt-name">{t('warden.fields.name')}</label>
            <input id="adopt-name" className="mono" value={form.name} onChange={(event) => setForm({ ...form, name: event.target.value })} />
          </div>
        </div>
      </Modal>
    </>
  );
}

/** Proxy: PepperX nodes as Warden's embedded Switchboard sees them, Warden replicas, and node drain. */
export function ProxyView() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { api } = useAuth();
  const { notify } = useApp();
  const [state, setState] = useState({ loading: true, nodes: [], instances: [], error: null });
  const [json, setJson] = useState(null);
  const [drain, setDrain] = useState(null);

  const load = useCallback(async () => {
    setState((previous) => ({ ...previous, loading: true, error: null }));
    try {
      const [nodes, instances] = await Promise.all([api.proxyNodes(), api.proxyInstances()]);
      setState({ loading: false, nodes: nodes?.objects ?? nodes ?? [], instances: instances?.objects ?? instances ?? [], error: null });
    } catch (error) {
      setState({ loading: false, nodes: [], instances: [], error });
    }
  }, [api]);

  useEffect(() => {
    void load();
  }, [load]);

  const bool = (value, yes, no) => (value ? <Badge tone="success">{yes}</Badge> : <Badge tone="danger">{no}</Badge>);
  const nodeColumns = [
    { key: 'id', label: t('warden.fields.node'), cellClass: 'mono', render: (item) => item.id || item.hostname },
    { key: 'address', label: t('warden.fields.address'), cellClass: 'mono', render: (item) => (item.hostname ? `${item.hostname}${item.port ? `:${item.port}` : ''}` : t('warden.common.none')) },
    { key: 'healthy', label: t('warden.fields.health'), render: (item) => bool(item.healthy, t('warden.health.healthy'), t('warden.health.unhealthy')) },
    { key: 'draining', label: t('warden.fields.draining'), render: (item) => (item.draining ? <Badge tone="warning">{t('warden.pages.proxy.draining')}</Badge> : <span className="muted">{t('warden.common.no')}</span>) },
    { key: 'lastCheckUtc', label: t('warden.fields.lastCheck'), render: (item) => (item.lastCheckUtc ? formatters.relative(item.lastCheckUtc) : t('warden.common.none')) },
    {
      key: 'actions',
      label: <span className="visually-hidden">{t('warden.table.actions')}</span>,
      render: (item) => (
        <span className="row">
          <button type="button" className="button-secondary button-small" onClick={() => setDrain(item)}>
            {item.draining ? t('warden.actions.undrain') : t('warden.actions.drain')}
          </button>
          <button type="button" className="button-secondary button-small" onClick={() => setJson(item)}>
            {t('warden.actions.viewJson')}
          </button>
        </span>
      ),
    },
  ];
  const instanceColumns = [
    { key: 'id', label: t('warden.fields.instance'), cellClass: 'mono', render: (item) => item.id || item.hostname },
    { key: 'version', label: t('warden.fields.version'), render: (item) => item.version || t('warden.common.none') },
    { key: 'draining', label: t('warden.fields.draining'), render: (item) => (item.draining ? t('warden.common.yes') : t('warden.common.no')) },
    { key: 'lastHeartbeatUtc', label: t('warden.fields.lastHeartbeat'), render: (item) => (item.lastHeartbeatUtc ? formatters.relative(item.lastHeartbeatUtc) : t('warden.common.none')) },
  ];

  const refresh = (
    <button type="button" className="button-icon" onClick={() => void load()} title={t('warden.common.refresh')} aria-label={t('warden.common.refresh')}>
      <RefreshIcon size={16} />
    </button>
  );

  return (
    <div className="page">
      <PageHeader title={t('warden.nav.proxy')} subtitle={t('warden.pages.proxy.summary')} actions={refresh} />
      {state.error?.isMissingRoute ? (
        <UnavailableState route="GET /v1.0/proxy/nodes" planItem="W14" />
      ) : state.loading ? (
        <LoadingState />
      ) : (
        <>
          {state.error ? <FailureState error={state.error} onRetry={() => void load()} /> : null}
          <Card title={t('warden.pages.proxy.nodes')} help={t('warden.pages.proxy.nodesHelp')}>
            <DataTable columns={nodeColumns} items={state.nodes} rowId={(item) => item.id || item.hostname} emptyMessage={t('warden.pages.proxy.noNodes')} />
          </Card>
          <Card title={t('warden.pages.proxy.instances')} help={t('warden.pages.proxy.instancesHelp')}>
            <DataTable columns={instanceColumns} items={state.instances} rowId={(item) => item.id || item.hostname} emptyMessage={t('warden.pages.proxy.noInstances')} />
          </Card>
        </>
      )}
      <Modal open={Boolean(json)} onClose={() => setJson(null)} title={t('warden.actions.viewJson')} size="large">
        <JsonViewer value={json} />
      </Modal>
      <ConfirmModal
        open={Boolean(drain)}
        danger={!drain?.draining}
        title={drain?.draining ? t('warden.confirm.undrainTitle') : t('warden.confirm.drainTitle')}
        message={t(drain?.draining ? 'warden.confirm.undrainMessage' : 'warden.confirm.drainMessage', { node: drain?.id || drain?.hostname || '' })}
        confirmLabel={drain?.draining ? t('warden.actions.undrain') : t('warden.actions.drain')}
        onCancel={() => setDrain(null)}
        onConfirm={async () => {
          try {
            await api.drainNode(drain.id, !drain.draining);
            notify(t('warden.toasts.saved'), 'success');
          } catch (error) {
            notify(error?.message || t('warden.states.failed'), 'danger');
          }
          setDrain(null);
          await load();
        }}
      />
    </div>
  );
}

function GrantTable({ permissions }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const columns = [
    { key: 'name', label: t('warden.fields.name'), render: (item) => item.name },
    {
      key: 'type',
      label: t('warden.fields.effect'),
      render: (item) => <Badge tone={String(item.type).toLowerCase() === 'deny' ? 'danger' : 'success'}>{enumLabel(t, 'permissionType', item.type)}</Badge>,
    },
    { key: 'resourceTypes', label: t('warden.fields.resourceTypes'), render: (item) => enumList(t, formatters, 'resourceType', item.resourceTypes) },
    { key: 'operationTypes', label: t('warden.fields.operationTypes'), render: (item) => enumList(t, formatters, 'operationType', item.operationTypes) },
    { key: 'scope', label: t('warden.fields.scope'), render: (item) => (item.resourceId ? `${enumLabel(t, 'scope', item.scope)}: ${item.resourceId}` : enumLabel(t, 'scope', item.scope)) },
    { key: 'role', label: t('warden.fields.role'), render: (item) => item.role || t('warden.pages.effectivePermissions.direct') },
  ];
  return <DataTable columns={columns} items={permissions || []} rowId={(item) => `${item.name}-${item.role}-${item.resourceId}`} emptyMessage={t('warden.pages.effectivePermissions.none')} />;
}

function PermissionSummary({ summary }) {
  const { t } = useTranslation();
  return (
    <div className="stack">
      <div className="row">
        {summary.fullAccess ? <Badge tone="warning">{t('warden.pages.effectivePermissions.fullAccess')}</Badge> : null}
        {summary.bypass ? <Badge tone="info">{t('warden.pages.effectivePermissions.bypass', { reason: summary.bypass })}</Badge> : null}
        {(summary.roles || []).map((role) => (
          <Badge key={role} tone="info">
            {role}
          </Badge>
        ))}
      </div>
      {summary.fullAccess ? <p className="muted">{t('warden.pages.effectivePermissions.fullAccessHelp')}</p> : null}
      <GrantTable permissions={summary.permissions} />
    </div>
  );
}

/** Effective permissions: the caller's own (from `whoami`) and any user's or credential's in the tenant (W15). */
export function EffectivePermissionsView() {
  const { t } = useTranslation();
  const { whoami, api, tenantId, allows } = useAuth();
  const [searchParams, setSearchParams] = useSearchParams();
  const type = searchParams.get('type') === 'Credential' ? 'Credential' : 'User';
  const [principalId, setPrincipalId] = useState(searchParams.get('id') || '');
  const [state, setState] = useState({ loading: false, summary: null, error: null });
  const canInspect = allows('tenantAdmin');
  const queried = searchParams.get('id');

  useEffect(() => {
    if (!queried || !canInspect || !tenantId) return undefined;
    let alive = true;
    setState({ loading: true, summary: null, error: null });
    api
      .effectivePermissions(tenantId, type, queried)
      .then((summary) => alive && setState({ loading: false, summary, error: null }))
      .catch((error) => alive && setState({ loading: false, summary: null, error }));
    return () => {
      alive = false;
    };
  }, [api, tenantId, type, queried, canInspect]);

  return (
    <div className="page">
      <PageHeader title={t('warden.nav.effectivePermissions')} subtitle={t('warden.pages.effectivePermissions.summary')} />

      <Card title={t('warden.pages.effectivePermissions.self')} help={t('warden.pages.effectivePermissions.selfHelp')}>
        {whoami ? <PermissionSummary summary={whoami} /> : <LoadingState />}
      </Card>

      {canInspect ? (
        <Card title={t('warden.pages.effectivePermissions.other')} help={t('warden.pages.effectivePermissions.otherHelp')}>
          {!tenantId ? (
            <ChooseTenantState />
          ) : (
            <div className="stack">
              <form
                className="inline-form"
                onSubmit={(event) => {
                  event.preventDefault();
                  if (principalId.trim()) setSearchParams({ type, id: principalId.trim() });
                }}
              >
                <label className="visually-hidden" htmlFor="effective-type">
                  {t('warden.fields.principalType')}
                </label>
                <select id="effective-type" value={type} onChange={(event) => setSearchParams({ type: event.target.value, ...(queried ? { id: queried } : {}) })}>
                  <option value="User">{enumLabel(t, 'principalType', 'User')}</option>
                  <option value="Credential">{enumLabel(t, 'principalType', 'Credential')}</option>
                </select>
                <label className="visually-hidden" htmlFor="effective-id">
                  {t('warden.fields.principal')}
                </label>
                <input id="effective-id" className="mono" value={principalId} placeholder={t('warden.pages.effectivePermissions.idPlaceholder')} onChange={(event) => setPrincipalId(event.target.value)} />
                <button type="submit" className="button-primary" disabled={!principalId.trim()}>
                  {t('warden.actions.inspect')}
                </button>
              </form>
              {state.loading ? <LoadingState /> : null}
              {state.error?.isMissingRoute ? <UnavailableState route={`GET /v1.0/tenants/{tenantGuid}/${type === 'Credential' ? 'credentials' : 'users'}/{id}/permissions`} /> : null}
              {state.error && !state.error.isMissingRoute ? <FailureState error={state.error} /> : null}
              {state.summary ? <PermissionSummary summary={state.summary} /> : null}
              {!queried && !state.loading ? <EmptyState title={t('warden.pages.effectivePermissions.pickTitle')} message={t('warden.pages.effectivePermissions.pickMessage')} /> : null}
            </div>
          )}
        </Card>
      ) : null}
    </div>
  );
}
