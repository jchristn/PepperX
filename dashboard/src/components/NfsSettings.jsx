/**
 * Settings, NFS section (design/files/UX.md, "Settings"): whether the NFS listener runs, its ports, versions, TLS,
 * grace period, PROXY protocol, and limits, and whether permission bits are enforced for every file protocol
 * (`Files.EnforceModeBits`). Each field says whether it applies at once or at the
 * next start and names its setting; validation matches the server's, which checks again. Other pages link to it at
 * `#nfs-settings`.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useLocation } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { withSavedWhere } from '@utils/clusterSettings.js';
import { NFS_SETTINGS_ID } from '@utils/nfsExports.js';
import { NFS_FIELD, NFS_VERSIONS, hasField, nfsUpdate, toNfsDraft, validateNfsDraft } from '@utils/nfsSettings.js';
import { Card } from './PageHeader.jsx';
import { Badge } from './Badges.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

function LiveBadge({ live }) {
  const { t } = useTranslation();
  return <Badge tone={live ? 'success' : 'warning'}>{live ? t('settings.appliesLive') : t('settings.needsRestart')}</Badge>;
}

const LABELS = {
  Enabled: 'fileSettings.enabled',
  Hostname: 'fileSettings.hostname',
  Port: 'fileSettings.port',
  MountPort: 'fileSettings.mountPort',
  LockManagerPort: 'fileSettings.lockManagerPort',
  RpcBindPort: 'fileSettings.rpcBindPort',
  NsmPort: 'fileSettings.nsmPort',
  EnableNsmUdp: 'fileSettings.nsmUdp',
  ServerHostnames: 'fileSettings.serverHostnames',
  GracePeriodSeconds: 'fileSettings.gracePeriod',
  SnapshotDirectory: 'fileSettings.snapshotDirectory',
  TlsPemCertificateFile: 'fileSettings.tlsCertificate',
  TlsPemPrivateKeyFile: 'fileSettings.tlsPrivateKey',
  TlsRequired: 'fileSettings.tlsRequired',
  ProxyProtocolEnabled: 'fileSettings.proxyProtocol',
  TrustedProxies: 'fileSettings.trustedProxies',
  ProxyHeaderTimeoutMs: 'fileSettings.proxyHeaderTimeout',
  MaxConnections: 'fileSettings.maxConnections',
  MaxIoBytes: 'fileSettings.maxIoBytes',
  EnforceModeBits: 'fileSettings.enforceModeBits',
  MaxLinkCount: 'fileSettings.maxLinkCount',
  MaxSymlinkDepth: 'fileSettings.maxSymlinkDepth',
};

export default function NfsSettings({ settings, onSaved }) {
  const { t } = useTranslation();
  const { notify } = useApp();
  const formatters = useFormatters();
  const scope = useSettingsScope();
  const lockProps = useLockProps();

  const [edited, setDraft] = useState(() => toNfsDraft(settings));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [report, setReport] = useState(null);
  const saveLabel = useSaveLabel(saving);
  const draft = withSavedWhere((name) => scope.lockOf(NFS_FIELD[name]?.update), edited, toNfsDraft(settings));

  useEffect(() => {
    setDraft(toNfsDraft(settings));
    setErrors({});
  }, [settings]);

  // A link to this card: the browser cannot scroll to it by itself, because it is drawn after the settings have loaded.
  const { hash } = useLocation();
  const anchor = useRef(null);
  // The form is drawn one render after the settings arrive.
  const isDrawn = Boolean(settings?.Nfs && draft);
  useEffect(() => {
    if (isDrawn && hash === `#${NFS_SETTINGS_ID}`) anchor.current?.scrollIntoView?.({ block: 'start' });
  }, [isDrawn, hash]);

  // A node without the Nfs block (an older build) shows nothing rather than an empty form.
  if (!isDrawn) return null;

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const update = nfsUpdate(settings, draft);
  const changed = Object.keys(update).length > 0;

  const save = async () => {
    const found = validateNfsDraft(draft, settings);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await scope.save('nfs', update, { saved: t('fileSettings.nfsSaved') });
      setReport(result?.Cluster ? null : { live: result?.AppliedLive ?? [], restart: result?.RestartRequired ?? [] });
      onSaved?.(result);
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  const errorText = (name) => (errors[name] ? t(errors[name].code, errors[name].params) : null);
  const label = (name) => (
    <>
      {t(LABELS[name])} <LiveBadge live={NFS_FIELD[name].live} />
    </>
  );
  const settingHint = (name, text = null) => (text ? `${text} (${NFS_FIELD[name].setting})` : NFS_FIELD[name].setting);

  const numberField = (name, extraHint = null) => {
    const field = NFS_FIELD[name];
    const id = `nfs-${name}`;
    return (
      <ScopedField name={field.update} id={id} label={label(name)} hint={settingHint(name, extraHint)} error={errorText(name)}>
        <input id={id} type="number" min={field.min} max={field.max} step="1" value={draft[name]} onChange={(event) => set(name, event.target.value)} {...lockProps(field.update)} />
      </ScopedField>
    );
  };

  const checkField = (name, extraHint = null) => {
    const field = NFS_FIELD[name];
    const id = `nfs-${name}`;
    return (
      <ScopedField name={field.update} id={id} label={label(name)} hint={settingHint(name, extraHint)}>
        <label className="checkbox-row" htmlFor={`${id}-input`}>
          <input id={`${id}-input`} type="checkbox" checked={draft[name]} onChange={(event) => set(name, event.target.checked)} {...lockProps(field.update)} />
          <span>{t('common.yes')}</span>
        </label>
      </ScopedField>
    );
  };

  const textField = (name, extraHint = null) => {
    const field = NFS_FIELD[name];
    const id = `nfs-${name}`;
    return (
      <ScopedField name={field.update} id={id} label={label(name)} hint={settingHint(name, extraHint)} error={errorText(name)}>
        <input id={id} type="text" className="mono" dir="ltr" spellCheck={false} autoComplete="off" value={draft[name]} onChange={(event) => set(name, event.target.value)} {...lockProps(field.update)} />
      </ScopedField>
    );
  };

  const listField = (name, extraHint, placeholder) => {
    const field = NFS_FIELD[name];
    const id = `nfs-${name}`;
    return (
      <ScopedField name={field.update} id={id} label={label(name)} hint={settingHint(name, extraHint)} error={errorText(name)}>
        <textarea id={id} className="mono" dir="ltr" rows={3} spellCheck={false} placeholder={placeholder} value={draft[name]} onChange={(event) => set(name, event.target.value)} {...lockProps(field.update)} />
      </ScopedField>
    );
  };

  const maxIo = Number(draft.MaxIoBytes);

  return (
    <div id={NFS_SETTINGS_ID} ref={anchor}>
      <Card
        title={t('fileSettings.nfsTitle')}
        help={t('fileSettings.nfsSubtitle')}
        actions={
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed || !scope.isReady}>
            {saveLabel}
          </KeepFocusButton>
        }
      >
        <div className="settings-form">
          {checkField('Enabled')}
          {textField('Hostname', t('fileSettings.hostnameHint'))}
          {numberField('Port')}
          {numberField('MountPort')}
          {numberField('LockManagerPort')}
          {numberField('RpcBindPort')}
          {hasField(settings, NFS_FIELD.NsmPort) ? numberField('NsmPort', t('fileSettings.nsmPortHint')) : null}
          {hasField(settings, NFS_FIELD.EnableNsmUdp) ? checkField('EnableNsmUdp', t('fileSettings.nsmUdpHint')) : null}
          {hasField(settings, NFS_FIELD.ServerHostnames) ? listField('ServerHostnames', t('fileSettings.serverHostnamesHint'), 'files.example.com') : null}

          <fieldset className="form-field plain-fieldset">
            <legend>
              {t('fileSettings.versions')} <LiveBadge live={false} />
            </legend>
            <div className="radio-stack">
              {NFS_VERSIONS.map(({ name, label: versionLabel }) => (
                <label key={name} className="checkbox-row" htmlFor={`nfs-${name}`} title={NFS_FIELD[name].setting}>
                  <input id={`nfs-${name}`} type="checkbox" checked={draft[name]} onChange={(event) => set(name, event.target.checked)} {...lockProps(NFS_FIELD[name].update)} />
                  <span>{versionLabel}</span>
                </label>
              ))}
            </div>
          </fieldset>

          {numberField('GracePeriodSeconds', t('fileSettings.gracePeriodHint'))}
          {checkField('SnapshotDirectory', t('fileSettings.snapshotDirectoryHint'))}

          <fieldset className="form-field plain-fieldset">
            <legend>{t('fileSettings.tls')}</legend>
            {textField('TlsPemCertificateFile')}
            {textField('TlsPemPrivateKeyFile')}
            {checkField('TlsRequired')}
          </fieldset>

          <fieldset className="form-field plain-fieldset">
            <legend>{t('fileSettings.proxyProtocol')}</legend>
            {checkField('ProxyProtocolEnabled')}
            {listField('TrustedProxies', t('fileSettings.trustedProxiesHint'), '10.0.0.0/8')}
            {numberField('ProxyHeaderTimeoutMs', t('fileSettings.proxyHeaderTimeoutHint'))}
          </fieldset>

          {numberField('MaxConnections')}
          {numberField('MaxIoBytes', Number.isInteger(maxIo) && maxIo > 0 ? formatters.bytes(maxIo) : null)}

          <p className="field-hint">{t('fileSettings.fileHandleSecretHint')}</p>

          {hasField(settings, NFS_FIELD.MaxLinkCount) ? numberField('MaxLinkCount', t('fileSettings.maxLinkCountHint')) : null}
          {hasField(settings, NFS_FIELD.MaxSymlinkDepth) ? numberField('MaxSymlinkDepth', t('fileSettings.maxSymlinkDepthHint')) : null}
          {hasField(settings, NFS_FIELD.EnforceModeBits) ? checkField('EnforceModeBits', t('fileSettings.enforceModeBitsOffHint')) : null}
          {hasField(settings, NFS_FIELD.EnforceModeBits) && !draft.EnforceModeBits ? (
            <p className="banner banner-warning" role="status">
              {t('fileSettings.enforceModeBitsOffHint')}
            </p>
          ) : null}
        </div>

        <ScopeOutcome section="nfs" />
        {report ? (
          <div className="card-padded settings-report" role="status">
            {report.live.length ? (
              <p>
                <LiveBadge live /> {report.live.join(', ')}
              </p>
            ) : null}
            {report.restart.length ? (
              <p>
                <LiveBadge live={false} /> {report.restart.join(', ')}
              </p>
            ) : null}
          </div>
        ) : null}
      </Card>
    </div>
  );
}
