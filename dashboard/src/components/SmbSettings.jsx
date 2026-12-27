/**
 * Settings, SMB section (archive/FILE_PROTOCOLS_PLAN.md FP8.4, design/files/UX.md "Settings", `#smb-settings`): the SMB listener
 * (on or off, port, lowest and highest dialect, server name, connection limit) and guest and account rules. Each field
 * says whether it applies at once or at the next start, as the S3 card does; validation matches the server's, which
 * checks again. The listener address, the account key, and the accounts from pepperx.json are shown for reference.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useLocation } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import { withSavedWhere } from '@utils/clusterSettings.js';
import { SMB_DIALECTS, SMB_UNENCRYPTED_DIALECTS } from '@utils/smb.js';
import { SMB_FIELDS, isLive, smbUpdate, toSmbDraft, validateSmbDraft } from '@utils/smbSettings.js';
import { Card } from './PageHeader.jsx';
import { Badge } from './Badges.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

function LiveBadge({ live }) {
  const { t } = useTranslation();
  return <Badge tone={live ? 'success' : 'warning'}>{live ? t('settings.appliesLive') : t('settings.needsRestart')}</Badge>;
}

/** The card's anchor, which `SMB_SETTINGS_PATH` links to. */
export const SMB_SETTINGS_ID = 'smb-settings';

const SENT_AS = Object.fromEntries(SMB_FIELDS.map((field) => [field.name, field.update]));
const BOUNDS = Object.fromEntries(SMB_FIELDS.map((field) => [field.name, field]));

/** A dialect with the note that SMB 2 cannot encrypt. */
function dialectLabel(t, dialect) {
  return SMB_UNENCRYPTED_DIALECTS.includes(dialect) ? `${dialect} (${t('fileSettings.dialectNoEncryption')})` : dialect;
}

export default function SmbSettings({ settings, onSaved }) {
  const { t } = useTranslation();
  const { notify } = useApp();
  const scope = useSettingsScope();
  const lockProps = useLockProps();

  const [edited, setDraft] = useState(() => toSmbDraft(settings));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [report, setReport] = useState(null);
  const saveLabel = useSaveLabel(saving);
  const draft = withSavedWhere((name) => scope.lockOf(SENT_AS[name]), edited, toSmbDraft(settings));

  useEffect(() => {
    setDraft(toSmbDraft(settings));
    setErrors({});
  }, [settings]);

  // A link to this card (the SMB off banner): the browser cannot scroll to it by itself, because it is drawn after the
  // settings have loaded.
  const { hash } = useLocation();
  const anchor = useRef(null);
  // The form is drawn one render after the settings arrive.
  const isDrawn = Boolean(settings?.Smb && draft);
  useEffect(() => {
    if (isDrawn && hash === `#${SMB_SETTINGS_ID}`) anchor.current?.scrollIntoView?.({ block: 'start' });
  }, [isDrawn, hash]);

  // A node without the Smb block (an older build) shows nothing rather than an empty form.
  if (!isDrawn) return null;
  const smb = settings.Smb;

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const update = smbUpdate(settings, draft);
  const changed = Object.keys(update).length > 0;

  const save = async () => {
    const found = validateSmbDraft(draft);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await scope.save('smb', update, { saved: t('fileSettings.smbSaved') });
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
      {t(`fileSettings.smbField.${name}`)} <LiveBadge live={isLive(name)} />
    </>
  );
  const checkbox = (name, hint = null) => (
    <ScopedField name={SENT_AS[name]} id={`smb-${name}`} label={label(name)} hint={hint}>
      <label className="checkbox-row" htmlFor={`smb-${name}-input`}>
        <input id={`smb-${name}-input`} type="checkbox" checked={draft[name]} onChange={(event) => set(name, event.target.checked)} {...lockProps(SENT_AS[name])} />
        <span>{t('common.yes')}</span>
      </label>
    </ScopedField>
  );
  const number = (name, hint = null) => (
    <ScopedField name={SENT_AS[name]} id={`smb-${name}`} label={label(name)} hint={hint} error={errorText(name)}>
      <input
        id={`smb-${name}`}
        type="number"
        min={BOUNDS[name].min}
        max={BOUNDS[name].max}
        step="1"
        value={draft[name]}
        onChange={(event) => set(name, event.target.value)}
        {...lockProps(SENT_AS[name])}
      />
    </ScopedField>
  );
  const dialect = (name) => (
    <ScopedField name={SENT_AS[name]} id={`smb-${name}`} label={label(name)} error={errorText(name)}>
      <select id={`smb-${name}`} value={draft[name]} onChange={(event) => set(name, event.target.value)} {...lockProps(SENT_AS[name])}>
        {SMB_DIALECTS.map((value) => (
          <option key={value} value={value}>
            {dialectLabel(t, value)}
          </option>
        ))}
      </select>
    </ScopedField>
  );

  return (
    <section id={SMB_SETTINGS_ID} ref={anchor}>
      <Card
        title={t('fileSettings.smbTitle')}
        help={t('fileSettings.smbSubtitle')}
        actions={
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed || !scope.isReady}>
            {saveLabel}
          </KeepFocusButton>
        }
      >
        <dl className="detail-grid card-padded">
          <dt>{t('fileSettings.listenAddress')}</dt>
          <dd className="mono">{`${smb.Hostname}:${smb.Port}`}</dd>
          <dt>{t('fileSettings.effectiveServerName')}</dt>
          <dd className="mono">{smb.EffectiveServerName || t('common.unknown')}</dd>
          <dt>{t('fileSettings.accountKey')}</dt>
          <dd>
            <Badge tone={smb.AccountKeySet ? 'success' : 'neutral'}>{smb.AccountKeySet ? t('fileSettings.accountKeySet') : t('fileSettings.accountKeyNotSet')}</Badge>{' '}
            <span className="muted">{t('fileSettings.accountKeyHint')}</span>
          </dd>
          <dt>{t('fileSettings.settingsAccounts')}</dt>
          <dd className="mono break-all">{smb.Accounts?.length ? smb.Accounts.join(', ') : <span className="muted">{t('common.none')}</span>}</dd>
        </dl>

        <div className="settings-form">
          {checkbox('Enabled', t('fileSettings.smbHint.Enabled'))}
          {number('Port', t('fileSettings.smbHint.Port'))}
          {dialect('MinDialect')}
          {dialect('MaxDialect')}
          <ScopedField name={SENT_AS.ServerName} id="smb-ServerName" label={label('ServerName')} hint={t('fileSettings.smbHint.ServerName')} error={errorText('ServerName')}>
            <input
              id="smb-ServerName"
              type="text"
              maxLength={15}
              spellCheck={false}
              placeholder={smb.EffectiveServerName || ''}
              value={draft.ServerName}
              onChange={(event) => set('ServerName', event.target.value)}
              {...lockProps(SENT_AS.ServerName)}
            />
          </ScopedField>
          {number('MaxConnections')}
          {number('MaxCredits', t('fileSettings.smbHint.MaxCredits'))}
          {checkbox('AllowGuest', t('fileSettings.smbHint.AllowGuest'))}
          {draft.AllowGuest && !smb.AllowGuest ? (
            <p className="banner banner-warning" role="alert">
              {t('fileSettings.allowGuestWarning')}
            </p>
          ) : null}
          {number('GuestUid')}
          {number('GuestGid')}
          {checkbox('PreviousVersions', t('fileSettings.smbHint.PreviousVersions'))}
          {number('MinAccountPasswordLength', t('fileSettings.smbHint.MinAccountPasswordLength'))}
        </div>

        <ScopeOutcome section="smb" />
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
    </section>
  );
}
