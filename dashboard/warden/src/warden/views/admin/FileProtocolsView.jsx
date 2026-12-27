/**
 * Access > File protocols (FP9, FP10): how the active tenant's NFS and SMB clients get in through Warden.
 *
 * - NFS settings (`GET` and `PUT /v1.0/tenants/{tenantGuid}/file-protocols`): on or off, mutual TLS and Kerberos each
 *   off, allowed, or required, and the weakest Kerberos flavor accepted. A choice the system does not allow
 *   (`files.allowedNfsMethods`) is disabled and says why; turning NFS on with neither method is refused before saving,
 *   because AUTH_SYS alone is never accepted.
 * - SMB settings (`SmbSettingsCard`): on or off, the sign-in methods, and the encryption policy.
 * - What the system allows: the methods, whether Warden's NFS listener is on, and the host names and port clients mount.
 * - Kerberos realms (`/kerberos-realms`): a record table with the realm's keytab (upload, entries without keys, remove)
 *   and its explicit principal mappings.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../../auth/AuthContext.jsx';
import { enumLabel, enumList } from '../../format.js';
import ResourcePage from '../../components/ResourcePage.jsx';
import SmbSettingsCard from '../../components/SmbSettingsCard.jsx';
import { ChooseTenantState, FailureState, UnavailableState } from '../../components/UnavailableState.jsx';
import UserPicker from '../../components/UserPicker.jsx';
import {
  KERBEROS_FLAVORS,
  MAPPING_RULES,
  NFS_METHODS,
  NFS_MODES,
  flavorsFrom,
  methodAllowed,
  mountHosts,
  nfsChanges,
  nfsDraft,
  nfsProblem,
  normalizeMode,
  publicPort,
  readKeytab,
  smbHosts,
} from '../../fileProtocols.js';

const MODE_TONES = { off: 'neutral', allowed: 'info', required: 'success' };

/** The page's route, for the "not available on this server" state. */
const ROUTE = 'GET /v1.0/tenants/{tenantGuid}/file-protocols';

// ------------------------------------------------------------------------------------------- keytab

/**
 * The keytab's service principals clients will ask for: `nfs/<host>@REALM` and `cifs/<host>@REALM` for each named host.
 *
 * @param {string} realm
 * @param {{nfs?: string[], smb?: string[]}} hosts The host names by protocol; none for one that takes no Kerberos.
 */
export function expectedPrincipals(realm, { nfs = [], smb = [] } = {}) {
  return [...nfs.map((host) => `nfs/${host}@${realm}`), ...smb.map((host) => `cifs/${host}@${realm}`)];
}

/** The realm's keytab: its entries (never a key), a new upload from a file read in the browser, and removal. */
function KeytabDialog({ api, tenantId, realm: initial, hosts, canChange, notify, onChanged, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const [realm, setRealm] = useState(initial);
  const [file, setFile] = useState(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState(null);
  const [fileProblem, setFileProblem] = useState(null);
  const [removing, setRemoving] = useState(false);

  const entries = realm.keytabEntries || [];
  const expected = expectedPrincipals(realm.realm, hosts);
  const missing = realm.hasKeytab ? expected.filter((principal) => !entries.some((entry) => entry.supported && entry.principal === principal)) : [];

  const upload = async (event) => {
    event.preventDefault();
    if (!file) return;
    setBusy(true);
    setFailure(null);
    setFileProblem(null);
    try {
      const keytabBase64 = await readKeytab(file);
      const answer = await api.uploadKeytab(tenantId, realm.id, keytabBase64);
      setRealm(answer || realm);
      setFile(null);
      notify(t('warden.kerberos.keytabUploaded'), 'success');
      await onChanged();
    } catch (caught) {
      if (caught?.code === 'tooLarge' || caught?.code === 'empty') setFileProblem(t(`warden.kerberos.keytab_${caught.code}`));
      else setFailure(caught);
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    try {
      await api.removeKeytab(tenantId, realm.id);
      setRemoving(false);
      setRealm({ ...realm, hasKeytab: false, keytabEntries: [], keytabUploadedUtc: null });
      notify(t('warden.kerberos.keytabRemoved'), 'success');
      await onChanged();
    } catch (caught) {
      setRemoving(false);
      notify(caught?.message || t('warden.states.failed'), 'danger');
    }
  };

  const columns = [
    { key: 'principal', label: t('warden.kerberos.principal'), cellClass: 'mono break-all', required: true, render: (item) => item.principal },
    { key: 'keyVersion', label: t('warden.kerberos.keyVersion'), render: (item) => formatters.number(item.keyVersion ?? 0) },
    { key: 'encryptionTypeName', label: t('warden.kerberos.encryptionType'), cellClass: 'mono', render: (item) => item.encryptionTypeName || String(item.encryptionType ?? '') },
    {
      key: 'supported',
      label: t('warden.kerberos.supported'),
      render: (item) => (item.supported ? <Badge tone="success">{t('warden.common.yes')}</Badge> : <Badge tone="warning">{t('warden.kerberos.unsupported')}</Badge>),
    },
  ];

  return (
    <>
      <Modal
        open
        size="large"
        onClose={onClose}
        title={t('warden.kerberos.keytabTitle', { realm: realm.realm })}
        footer={
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('warden.common.close')}
          </button>
        }
      >
        <div className="stack">
          <p className="muted">{t('warden.kerberos.keytabHelp', { realm: realm.realm })}</p>
          {expected.length ? (
            <p className="field-hint">
              {t('warden.kerberos.expected')} <span className="mono">{expected.join(', ')}</span>
            </p>
          ) : null}
          {realm.hasKeytab ? (
            <p>
              {t('warden.kerberos.keytabStored', { date: realm.keytabUploadedUtc ? formatters.dateTime(realm.keytabUploadedUtc) : t('warden.common.unknown') })}
            </p>
          ) : (
            <div className="banner banner-warning" role="status">
              {t('warden.kerberos.noKeytab')}
            </div>
          )}
          {missing.length ? (
            <div className="banner banner-warning" role="status">
              {t('warden.kerberos.missingPrincipals', { principals: missing.join(', ') })}
            </div>
          ) : null}
          {realm.hasKeytab ? <DataTable columns={columns} items={entries} rowId={(item) => `${item.principal}|${item.keyVersion}|${item.encryptionType}`} emptyMessage={t('warden.kerberos.noEntries')} columnsKey="warden.keytabEntries" /> : null}

          {canChange ? (
            <form className="stack" onSubmit={(event) => void upload(event)}>
              <h3 className="detail-heading">{realm.hasKeytab ? t('warden.kerberos.replaceKeytab') : t('warden.kerberos.uploadKeytab')}</h3>
              {failure ? <FailureState error={failure} /> : null}
              <div className="form-field">
                <label htmlFor="keytab-file">{t('warden.kerberos.keytabFile')}</label>
                <input
                  id="keytab-file"
                  type="file"
                  accept=".keytab,application/octet-stream"
                  disabled={busy}
                  onChange={(event) => {
                    setFile(event.target.files?.[0] || null);
                    setFileProblem(null);
                  }}
                />
                <p className="field-hint">{t('warden.kerberos.keytabFileHelp')}</p>
                {fileProblem ? (
                  <p className="field-error" role="alert">
                    {fileProblem}
                  </p>
                ) : null}
              </div>
              <div className="row">
                <KeepFocusButton type="submit" className="button-primary" disabled={busy || !file}>
                  {busy ? t('warden.common.saving') : t('warden.kerberos.upload')}
                </KeepFocusButton>
                {realm.hasKeytab ? (
                  <button type="button" className="button-danger" disabled={busy} onClick={() => setRemoving(true)}>
                    {t('warden.kerberos.removeKeytab')}
                  </button>
                ) : null}
              </div>
            </form>
          ) : null}
        </div>
      </Modal>
      <ConfirmModal
        open={removing}
        danger
        title={t('warden.kerberos.removeKeytabTitle', { realm: realm.realm })}
        message={t('warden.kerberos.removeKeytabMessage')}
        confirmLabel={t('warden.kerberos.removeKeytab')}
        onConfirm={remove}
        onCancel={() => setRemoving(false)}
      />
    </>
  );
}

// ------------------------------------------------------------------------------------------- principal mappings

/** Why a principal cannot be mapped as typed, as an i18n key, or null. It is written without its realm. */
export function principalProblem(text) {
  const value = String(text ?? '').trim();
  if (!value) return 'warden.form.required';
  if (value.includes('@')) return 'warden.kerberos.principalHasRealm';
  if (/\s/.test(value)) return 'warden.kerberos.principalInvalid';
  return null;
}

/** The realm's explicit mappings, principal to user: list, add, delete (a mapping is never edited). */
function PrincipalMapsDialog({ api, tenantId, realm, canChange, notify, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const [items, setItems] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [principal, setPrincipal] = useState('');
  const [userId, setUserId] = useState('');
  const [touched, setTouched] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState(null);
  const [removing, setRemoving] = useState(null);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setItems(await api.principalMaps(tenantId, realm.id));
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [api, tenantId, realm.id]);

  useEffect(() => {
    void load();
  }, [load]);

  const problem = principalProblem(principal);

  const add = async (event) => {
    event.preventDefault();
    setTouched(true);
    if (problem || !userId.trim()) return;
    setBusy(true);
    setFailure(null);
    try {
      await api.mapPrincipal(tenantId, realm.id, { principal: principal.trim(), userId: userId.trim() });
      notify(t('warden.kerberos.mapped'), 'success');
      setPrincipal('');
      setUserId('');
      setTouched(false);
      await load();
    } catch (caught) {
      setFailure(caught);
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    const map = removing;
    try {
      await api.unmapPrincipal(tenantId, realm.id, map.id);
      setRemoving(null);
      notify(t('warden.kerberos.unmapped'), 'success');
      await load();
    } catch (caught) {
      setRemoving(null);
      notify(caught?.message || t('warden.states.failed'), 'danger');
    }
  };

  const columns = [
    { key: 'principal', label: t('warden.kerberos.principal'), cellClass: 'mono', required: true, render: (item) => `${item.principal}@${realm.realm}` },
    { key: 'userId', label: t('warden.fields.user'), cellClass: 'mono', render: (item) => <CopyableId value={item.userId} /> },
    { key: 'createdUtc', label: t('warden.fields.created'), render: (item) => (item.createdUtc ? <span title={formatters.dateTime(item.createdUtc)}>{formatters.relative(item.createdUtc)}</span> : t('warden.common.none')) },
    {
      key: '__actions',
      label: <span className="visually-hidden">{t('warden.table.actions')}</span>,
      style: { width: 48 },
      render: (item) => (
        <ActionMenu
          label={t('warden.table.actionsFor', { name: item.principal })}
          items={[{ key: 'unmap', label: t('warden.kerberos.unmap'), variant: 'danger', hidden: !canChange, onClick: () => setRemoving(item) }]}
        />
      ),
    },
  ];

  return (
    <>
      <Modal
        open
        size="large"
        onClose={onClose}
        title={t('warden.kerberos.mapsTitle', { realm: realm.realm })}
        footer={
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('warden.common.close')}
          </button>
        }
      >
        <div className="stack">
          <p className="muted">{t('warden.kerberos.mapsHelp', { rule: enumLabel(t, 'kerberosMappingRule', realm.mappingRule) })}</p>
          {error?.isMissingRoute ? <UnavailableState route="GET /v1.0/tenants/{tenantGuid}/kerberos-realms/{realmGuid}/principals" planItem="FP9" /> : null}
          {error && !error.isMissingRoute ? <FailureState error={error} onRetry={() => void load()} /> : null}
          {!error ? <DataTable columns={columns} items={items} loading={loading} emptyMessage={t('warden.kerberos.noMaps')} columnsKey="warden.principalMaps" /> : null}
          {canChange && !error ? (
            <form className="stack" onSubmit={(event) => void add(event)}>
              <h3 className="detail-heading">{t('warden.kerberos.addMap')}</h3>
              {failure ? <FailureState error={failure} /> : null}
              <div className="form-field">
                <label htmlFor="map-principal">{t('warden.kerberos.principal')}</label>
                <input
                  id="map-principal"
                  className="mono"
                  value={principal}
                  autoComplete="off"
                  spellCheck={false}
                  disabled={busy}
                  placeholder={t('warden.kerberos.principalPlaceholder')}
                  onChange={(event) => setPrincipal(event.target.value)}
                />
                <p className="field-hint">{t('warden.kerberos.principalHelp', { realm: realm.realm })}</p>
                {touched && problem ? <p className="field-error">{t(problem)}</p> : null}
              </div>
              <div className="form-field">
                <label htmlFor="map-user">{t('warden.fields.user')}</label>
                <UserPicker id="map-user" value={userId} disabled={busy} className="mono" onChange={setUserId} />
                {touched && !userId.trim() ? <p className="field-error">{t('warden.form.required')}</p> : null}
              </div>
              <div className="row">
                <KeepFocusButton type="submit" className="button-primary" disabled={busy}>
                  {busy ? t('warden.common.saving') : t('warden.kerberos.map')}
                </KeepFocusButton>
              </div>
            </form>
          ) : null}
        </div>
      </Modal>
      <ConfirmModal
        open={Boolean(removing)}
        danger
        title={t('warden.kerberos.unmapTitle')}
        message={t('warden.kerberos.unmapMessage', { principal: removing ? `${removing.principal}@${realm.realm}` : '' })}
        confirmLabel={t('warden.kerberos.unmap')}
        onConfirm={remove}
        onCancel={() => setRemoving(null)}
      />
    </>
  );
}

// ------------------------------------------------------------------------------------------- realms table

const options = (values) => values.map((value) => ({ value }));

/** Why a realm's mapping domain is refused: `nameAtDomain` needs one. */
export function mappingDomainProblem(value, values) {
  return String(values?.mappingRule || '').toLowerCase() === 'nameatdomain' && !String(value ?? '').trim() ? 'warden.kerberos.mappingDomainRequired' : null;
}

/** The realms table (`ResourcePage`), with the keytab and principal mappings as row actions. */
export function kerberosRealmsConfig(hosts) {
  return {
    id: 'kerberosRealms',
    collection: 'kerberosRealms',
    tenantScoped: true,
    routeLabel: '/v1.0/tenants/{tenantGuid}/kerberos-realms',
    planItem: 'FP9',
    titleOf: (item) => item?.realm,
    duplicable: false,
    defaults: { mappingRule: 'explicit', active: true, kdcs: [] },
    deleteDetailKey: 'warden.kerberos.deleteDetail',
    // The server upper-cases the realm too; doing it here keeps the confirmation and the table in step.
    createBody: (body) => ({ ...body, realm: String(body.realm || '').toUpperCase() }),
    columns: (ctx) => [
      { key: 'realm', label: ctx.t('warden.kerberos.realm'), pinned: true, cellClass: 'mono', render: (item) => <strong>{item.realm}</strong> },
      { key: 'kdcs', label: ctx.t('warden.kerberos.kdcs'), cellClass: 'mono', render: (item) => (item.kdcs?.length ? item.kdcs.join(', ') : ctx.t('warden.kerberos.kdcsDns')) },
      {
        key: 'mappingRule',
        label: ctx.t('warden.kerberos.mappingRule'),
        render: (item) => (item.mappingDomain ? `${enumLabel(ctx.t, 'kerberosMappingRule', item.mappingRule)} (${item.mappingDomain})` : enumLabel(ctx.t, 'kerberosMappingRule', item.mappingRule)),
      },
      {
        key: 'hasKeytab',
        label: ctx.t('warden.kerberos.keytab'),
        render: (item) =>
          item.hasKeytab ? (
            <Badge tone="success">{ctx.t('warden.kerberos.keytabEntries', { count: item.keytabEntries?.length || 0 })}</Badge>
          ) : (
            <Badge tone="warning">{ctx.t('warden.kerberos.keytabMissing')}</Badge>
          ),
      },
      {
        key: 'active',
        label: ctx.t('warden.fields.status'),
        render: (item) => (item.active === false ? <Badge tone="neutral">{ctx.t('warden.common.inactive')}</Badge> : <Badge tone="success">{ctx.t('warden.common.active')}</Badge>),
      },
      { key: 'id', label: ctx.t('warden.fields.id'), cellClass: 'mono', defaultHidden: true, render: (item) => <CopyableId value={item.id} truncate={18} /> },
      {
        key: 'createdUtc',
        label: ctx.t('warden.fields.created'),
        render: (item) => <span title={item.createdUtc ? ctx.formatters.dateTime(item.createdUtc) : undefined}>{item.createdUtc ? ctx.formatters.relative(item.createdUtc) : ctx.t('warden.common.none')}</span>,
      },
    ],
    fields: [
      { name: 'realm', labelKey: 'warden.kerberos.realm', type: 'text', required: true, createOnly: true, mono: true, helpKey: 'warden.kerberos.realmHelp' },
      { name: 'kdcs', labelKey: 'warden.kerberos.kdcs', type: 'lines', mono: true, helpKey: 'warden.kerberos.kdcsHelp' },
      { name: 'mappingRule', labelKey: 'warden.kerberos.mappingRule', type: 'select', required: true, enumFamily: 'kerberosMappingRule', options: options(MAPPING_RULES), helpKey: 'warden.kerberos.mappingRuleHelp' },
      { name: 'mappingDomain', labelKey: 'warden.kerberos.mappingDomain', type: 'text', mono: true, sendEmpty: true, helpKey: 'warden.kerberos.mappingDomainHelp', validate: mappingDomainProblem },
      { name: 'active', labelKey: 'warden.fields.active', type: 'checkbox', defaultValue: true },
    ],
    rowActions: (item, ctx) => [
      {
        key: 'keytab',
        label: ctx.t('warden.kerberos.keytabAction'),
        onClick: () =>
          ctx.openDialog(
            <KeytabDialog
              api={ctx.api}
              tenantId={ctx.tenantId}
              realm={item}
              hosts={hosts}
              canChange={ctx.allows('tenantAdmin')}
              notify={ctx.notify}
              onChanged={ctx.reload}
              onClose={() => ctx.openDialog(null)}
            />,
          ),
      },
      {
        key: 'principals',
        label: ctx.t('warden.kerberos.mapsAction'),
        onClick: () =>
          ctx.openDialog(<PrincipalMapsDialog api={ctx.api} tenantId={ctx.tenantId} realm={item} canChange={ctx.allows('tenantAdmin')} notify={ctx.notify} onClose={() => ctx.openDialog(null)} />),
      },
    ],
  };
}

// ------------------------------------------------------------------------------------------- settings

/** One method's mode: a select whose non-off choices are disabled when the system does not allow the method. */
function ModeField({ method, value, allowed, disabled, onChange }) {
  const { t } = useTranslation();
  const id = `nfs-${method}`;
  return (
    <div className="form-field">
      <label htmlFor={id}>{t(`warden.fileProtocols.${method}`)}</label>
      <select id={id} value={value} disabled={disabled} onChange={(event) => onChange(event.target.value)}>
        {NFS_MODES.map((mode) => (
          <option key={mode} value={mode} disabled={!allowed && mode !== 'off' && mode !== value}>
            {enumLabel(t, 'fileAuthMode', mode)}
          </option>
        ))}
      </select>
      <p className="field-hint">{t(`warden.fileProtocols.${method}Help`)}</p>
      {!allowed ? <p className="field-hint">{t(`warden.fileProtocols.${method}NotAllowed`)}</p> : null}
    </div>
  );
}

function SystemLimits({ system }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return (
    <Card title={t('warden.fileProtocols.systemTitle')} help={t('warden.fileProtocols.systemHelp')}>
      <dl className="detail-grid">
        <dt>{t('warden.fileProtocols.listener')}</dt>
        <dd>{system?.nfsListening ? <Badge tone="success">{t('warden.fileProtocols.listening')}</Badge> : <Badge tone="warning">{t('warden.fileProtocols.notListening')}</Badge>}</dd>
        <dt>{t('warden.fileProtocols.allowedMethods')}</dt>
        <dd>{system?.allowedNfsMethods?.length ? enumList(t, formatters, 'nfsMethod', system.allowedNfsMethods) : t('warden.fileProtocols.noMethods')}</dd>
        <dt>{t('warden.fileProtocols.hostnames')}</dt>
        <dd className="mono break-all">{system?.nfsHostnames?.length ? system.nfsHostnames.join(', ') : t('warden.common.none')}</dd>
        <dt>{t('warden.fileProtocols.port')}</dt>
        <dd className="mono">{system?.nfsPort ? publicPort('nfs', system) : t('warden.common.none')}</dd>
        <dt>{t('warden.smb.listener')}</dt>
        <dd>{system?.smbListening ? <Badge tone="success">{t('warden.fileProtocols.listening')}</Badge> : <Badge tone="warning">{t('warden.fileProtocols.notListening')}</Badge>}</dd>
        <dt>{t('warden.smb.allowedMethods')}</dt>
        <dd>{system?.allowedSmbMethods?.length ? enumList(t, formatters, 'smbMethod', system.allowedSmbMethods) : t('warden.fileProtocols.noMethods')}</dd>
        <dt>{t('warden.smb.hostnames')}</dt>
        <dd className="mono break-all">{system?.smbHostnames?.length ? system.smbHostnames.join(', ') : t('warden.common.none')}</dd>
        <dt>{t('warden.smb.port')}</dt>
        <dd className="mono">{system?.smbPort ? publicPort('smb', system) : t('warden.common.none')}</dd>
        <dt>{t('warden.smb.minDialect')}</dt>
        <dd className="mono">{system?.smbMinDialect || t('warden.common.none')}</dd>
      </dl>
    </Card>
  );
}

export default function FileProtocolsView() {
  const { t } = useTranslation();
  const { notify } = useApp();
  const { api, tenantId, allows } = useAuth();
  const canChange = allows('tenantAdmin');
  const [answer, setAnswer] = useState(null);
  const [draft, setDraft] = useState(null);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const [failure, setFailure] = useState(null);

  const load = useCallback(async () => {
    if (!tenantId) return;
    setError(null);
    try {
      const next = await api.fileProtocols(tenantId);
      setAnswer(next);
      setDraft(nfsDraft(next));
    } catch (caught) {
      setError(caught);
    }
  }, [api, tenantId]);

  useEffect(() => {
    setAnswer(null);
    setDraft(null);
    void load();
  }, [load]);

  const system = answer?.system;
  const original = useMemo(() => (answer ? nfsDraft(answer) : null), [answer]);
  // Where Kerberos is on, or everywhere while it is off for both: a keytab may be made before.
  const hosts = useMemo(() => {
    if (!system) return {};
    const nfsOn = Boolean(answer?.nfs?.kerberos) && normalizeMode(answer.nfs.kerberos) !== 'off';
    const smbOn = Boolean(answer?.smb?.kerberos);
    return { nfs: nfsOn || !smbOn ? mountHosts(system, api.baseUrl) : [], smb: smbOn || !nfsOn ? smbHosts(system, api.baseUrl) : [] };
  }, [answer, system, api.baseUrl]);
  const realmsConfig = useMemo(() => kerberosRealmsConfig(hosts), [hosts]);
  const changes = original && draft ? nfsChanges(original, draft) : {};
  const dirty = Object.keys(changes).length > 0;
  const problem = draft ? nfsProblem(draft, system) : null;

  const save = async () => {
    setSaving(true);
    setFailure(null);
    try {
      const next = await api.updateFileProtocols(tenantId, changes);
      setAnswer(next);
      setDraft(nfsDraft(next));
      notify(t('warden.toasts.saved'), 'success');
    } catch (caught) {
      setFailure(caught);
    } finally {
      setSaving(false);
    }
  };

  const set = (key, value) => setDraft((previous) => ({ ...previous, [key]: value }));

  const header = <PageHeader title={t('warden.nav.fileProtocols')} subtitle={t('warden.pages.fileProtocols.summary')} />;

  if (!tenantId) {
    return (
      <div className="page">
        {header}
        <ChooseTenantState />
      </div>
    );
  }

  if (error?.isMissingRoute) {
    return (
      <div className="page">
        {header}
        <UnavailableState route={ROUTE} planItem="FP9" />
      </div>
    );
  }

  const flavors = draft ? flavorsFrom(draft.kerberosMinimumFlavor) : [];

  return (
    <div className="page">
      {header}
      {error ? <FailureState error={error} onRetry={() => void load()} /> : null}
      {!answer && !error ? <LoadingState /> : null}

      {answer && draft ? (
        <>
          {!system?.nfsListening ? (
            <div className="banner banner-warning" role="status">
              {t('warden.fileProtocols.listenerOff')}
            </div>
          ) : null}
          <Card
            title={t('warden.fileProtocols.nfsTitle')}
            help={t('warden.fileProtocols.nfsHelp')}
            actions={
              canChange ? (
                <>
                  <button type="button" className="button-secondary" disabled={!dirty || saving} onClick={() => setDraft(original)}>
                    {t('warden.settings.discard')}
                  </button>
                  <KeepFocusButton className="button-primary" disabled={!dirty || saving || Boolean(problem)} onClick={() => void save()}>
                    {saving ? t('warden.common.saving') : t('warden.common.save')}
                  </KeepFocusButton>
                </>
              ) : null
            }
          >
            <div className="stack">
              {failure ? <FailureState error={failure} /> : null}
              {problem ? (
                <div className="banner banner-warning" role="alert">
                  {t(`warden.fileProtocols.${problem}`)}
                </div>
              ) : null}
              <label className="checkbox-row" htmlFor="nfs-enabled">
                <input id="nfs-enabled" type="checkbox" checked={draft.enabled} disabled={!canChange || saving} onChange={(event) => set('enabled', event.target.checked)} />
                <span>{t('warden.fileProtocols.enabled')}</span>
              </label>
              <p className="field-hint">{t('warden.fileProtocols.enabledHelp')}</p>
              <div className="form-grid">
                {NFS_METHODS.map((method) => (
                  <ModeField key={method} method={method} value={draft[method]} allowed={methodAllowed(system, method)} disabled={!canChange || saving} onChange={(value) => set(method, value)} />
                ))}
                <div className="form-field">
                  <label htmlFor="nfs-flavor">{t('warden.fileProtocols.minimumFlavor')}</label>
                  <select
                    id="nfs-flavor"
                    value={draft.kerberosMinimumFlavor}
                    disabled={!canChange || saving || draft.kerberos === 'off'}
                    onChange={(event) => set('kerberosMinimumFlavor', event.target.value)}
                  >
                    {KERBEROS_FLAVORS.map((flavor) => (
                      <option key={flavor} value={flavor}>
                        {enumLabel(t, 'kerberosFlavor', flavor)}
                      </option>
                    ))}
                  </select>
                  <p className="field-hint">
                    {draft.kerberos === 'off' ? t('warden.fileProtocols.flavorOff') : t('warden.fileProtocols.flavorHelp', { flavors: flavors.join(', ') })}
                  </p>
                </div>
              </div>
              <div className="row">
                <span className="muted">{t('warden.fileProtocols.current')}</span>
                <Badge tone={answer.nfs?.enabled ? 'success' : 'neutral'}>{answer.nfs?.enabled ? t('warden.fileProtocols.on') : t('warden.fileProtocols.off')}</Badge>
                {NFS_METHODS.map((method) => (
                  <Badge key={method} tone={MODE_TONES[original[method]]}>
                    {t(`warden.fileProtocols.${method}`)}: {enumLabel(t, 'fileAuthMode', original[method])}
                  </Badge>
                ))}
              </div>
            </div>
          </Card>
          <SmbSettingsCard api={api} tenantId={tenantId} answer={answer} canChange={canChange} notify={notify} onSaved={setAnswer} />
          <SystemLimits system={system} />
        </>
      ) : null}

      {answer ? <ResourcePage config={realmsConfig} embedded /> : null}
    </div>
  );
}
