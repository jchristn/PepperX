/**
 * The tenant's SMB settings on Access > File protocols (FP10.2c): on or off, the sign-in methods, and the encryption
 * policy for SMB 3. A method the system does not allow, or Kerberos with a Warden that cannot accept it, is disabled and
 * says why.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import { Card } from '@components/PageHeader.jsx';
import { SMB_ENCRYPTION, SMB_METHODS, smbChanges, smbDraft, smbMethodAllowed, smbProblem } from '../fileProtocols.js';
import { enumLabel } from '../format.js';
import { FailureState } from './UnavailableState.jsx';

/**
 * @param {object} props
 * @param {object} props.api
 * @param {string} props.tenantId
 * @param {object} props.answer The `TenantFileProtocols` answer.
 * @param {boolean} props.canChange
 * @param {Function} props.notify
 * @param {Function} props.onSaved Takes the new answer.
 */
export default function SmbSettingsCard({ api, tenantId, answer, canChange, notify, onSaved }) {
  const { t } = useTranslation();
  const original = useMemo(() => smbDraft(answer), [answer]);
  const [draft, setDraft] = useState(original);
  const [saving, setSaving] = useState(false);
  const [failure, setFailure] = useState(null);
  const system = answer.system;
  const changes = smbChanges(original, draft);
  const dirty = Object.keys(changes).length > 0;
  const problem = smbProblem(original, draft, system);
  const locked = !canChange || saving;

  // By value: saving the NFS card gives a new answer with the same SMB settings, which must not discard edits here.
  const saved = JSON.stringify(original);
  useEffect(() => setDraft(JSON.parse(saved)), [saved]);

  const set = (key, value) => setDraft((previous) => ({ ...previous, [key]: value }));

  const save = async () => {
    setSaving(true);
    setFailure(null);
    try {
      onSaved(await api.updateSmbSettings(tenantId, changes));
      notify(t('warden.toasts.saved'), 'success');
    } catch (caught) {
      setFailure(caught);
    } finally {
      setSaving(false);
    }
  };

  return (
    <Card
      title={t('warden.smb.title')}
      help={t('warden.smb.help')}
      actions={
        canChange ? (
          <>
            <button type="button" className="button-secondary" disabled={!dirty || saving} onClick={() => setDraft(original)}>
              {t('warden.smb.discard')}
            </button>
            <KeepFocusButton className="button-primary" disabled={!dirty || saving || Boolean(problem)} onClick={() => void save()}>
              {saving ? t('warden.common.saving') : t('warden.smb.save')}
            </KeepFocusButton>
          </>
        ) : null
      }
    >
      <div className="stack">
        {failure ? <FailureState error={failure} /> : null}
        {!system?.smbListening ? (
          <div className="banner banner-warning" role="status">
            {t('warden.smb.listenerOff')}
          </div>
        ) : null}
        {problem ? (
          <div className="banner banner-warning" role="alert">
            {t(`warden.smb.${problem}`)}
          </div>
        ) : null}
        <label className="checkbox-row" htmlFor="smb-enabled">
          <input id="smb-enabled" type="checkbox" checked={draft.enabled} disabled={locked} onChange={(event) => set('enabled', event.target.checked)} />
          <span>{t('warden.smb.enabled')}</span>
        </label>
        {SMB_METHODS.map((method) => {
          const allowed = smbMethodAllowed(system, method);
          return (
            <div key={method} className="form-field">
              <label className="checkbox-row" htmlFor={`smb-${method}`}>
                <input id={`smb-${method}`} type="checkbox" checked={draft[method]} disabled={locked || (!allowed && !draft[method])} onChange={(event) => set(method, event.target.checked)} />
                <span>{enumLabel(t, 'smbMethod', method)}</span>
              </label>
              <p className="field-hint">{allowed ? t(`warden.smb.${method}Help`) : t(`warden.smb.${method}NotAllowed`)}</p>
            </div>
          );
        })}
        <div className="form-field">
          <label htmlFor="smb-encryption">{t('warden.smb.encryption')}</label>
          <select id="smb-encryption" value={draft.encryption} disabled={locked} onChange={(event) => set('encryption', event.target.value)}>
            {SMB_ENCRYPTION.map((policy) => (
              <option key={policy} value={policy}>
                {enumLabel(t, 'smbEncryption', policy)}
              </option>
            ))}
          </select>
          <p className="field-hint">{t('warden.smb.encryptionHelp')}</p>
        </div>
        <div className="row">
          <span className="muted">{t('warden.fileProtocols.current')}</span>
          <Badge tone={original.enabled ? 'success' : 'neutral'}>{original.enabled ? t('warden.fileProtocols.on') : t('warden.fileProtocols.off')}</Badge>
        </div>
      </div>
    </Card>
  );
}
