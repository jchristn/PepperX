/**
 * A user's SMB password (FP10.2a): set or replace it, or remove it. SMB clients sign in with the user's ID and this
 * password, which is separate from the login password (the server refuses the same text) and is never shown again.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { SMB_PASSWORD_MAX, SMB_PASSWORD_MIN, smbPasswordProblem } from '../fileProtocols.js';
import { FailureState } from './UnavailableState.jsx';

/**
 * @param {object} props
 * @param {object} props.api
 * @param {string} props.tenantId
 * @param {object} props.user
 * @param {string} props.name How the user is shown.
 * @param {Function} props.notify
 * @param {Function} props.onChanged
 * @param {Function} props.onClose
 */
export default function SmbPasswordDialog({ api, tenantId, user, name, notify, onChanged, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const [password, setPassword] = useState('');
  const [again, setAgain] = useState('');
  const [touched, setTouched] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState(null);
  const [removing, setRemoving] = useState(false);
  const problem = smbPasswordProblem(password, again);

  const save = async (event) => {
    event.preventDefault();
    setTouched(true);
    if (problem) return;
    setBusy(true);
    setFailure(null);
    try {
      await api.setSmbPassword(tenantId, user.id, password);
      notify(t('warden.smb.passwordSaved'), 'success');
      await onChanged();
      onClose();
    } catch (caught) {
      setFailure(caught);
      setBusy(false);
    }
  };

  const remove = async () => {
    setRemoving(false);
    try {
      await api.removeSmbPassword(tenantId, user.id);
      notify(t('warden.smb.passwordRemoved'), 'success');
      await onChanged();
      onClose();
    } catch (caught) {
      setFailure(caught);
    }
  };

  return (
    <>
      <Modal
        open
        onClose={onClose}
        title={t('warden.smb.passwordTitle', { name })}
        footer={
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('warden.common.close')}
          </button>
        }
      >
        <form className="stack" onSubmit={(event) => void save(event)}>
          <p className="muted">{t('warden.smb.passwordDialogHelp')}</p>
          <p>
            {t('warden.smb.userName')} <CopyableId value={user.id} />
          </p>
          <p>{user.smbPasswordSetUtc ? t('warden.smb.passwordSetOn', { date: formatters.dateTime(user.smbPasswordSetUtc) }) : t('warden.smb.passwordNone')}</p>
          {failure ? <FailureState error={failure} /> : null}
          <div className="form-field">
            <label htmlFor="smb-password-new">{t('warden.smb.newPassword')}</label>
            <input id="smb-password-new" type="password" autoComplete="new-password" value={password} disabled={busy} onChange={(event) => setPassword(event.target.value)} />
            <p className="field-hint">{t('warden.smb.passwordLength', { min: SMB_PASSWORD_MIN, max: SMB_PASSWORD_MAX })}</p>
          </div>
          <div className="form-field">
            <label htmlFor="smb-password-again">{t('warden.smb.repeatPassword')}</label>
            <input id="smb-password-again" type="password" autoComplete="new-password" value={again} disabled={busy} onChange={(event) => setAgain(event.target.value)} />
            {touched && problem ? (
              <p className="field-error" role="alert">
                {t(`warden.smb.${problem}`, { min: SMB_PASSWORD_MIN, max: SMB_PASSWORD_MAX })}
              </p>
            ) : null}
          </div>
          <div className="row">
            <KeepFocusButton type="submit" className="button-primary" disabled={busy}>
              {busy ? t('warden.common.saving') : t('warden.smb.savePassword')}
            </KeepFocusButton>
            {user.smbPasswordSetUtc ? (
              <button type="button" className="button-danger" disabled={busy} onClick={() => setRemoving(true)}>
                {t('warden.smb.removePassword')}
              </button>
            ) : null}
          </div>
        </form>
      </Modal>
      <ConfirmModal
        open={removing}
        danger
        title={t('warden.smb.removePasswordTitle', { name })}
        message={t('warden.smb.removePasswordMessage')}
        confirmLabel={t('warden.smb.removePassword')}
        onConfirm={remove}
        onCancel={() => setRemoving(false)}
      />
    </>
  );
}
