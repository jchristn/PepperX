/**
 * Add, edit, or duplicate an SMB share (design/files/UX.md "SMB share: add, edit, duplicate"). The name is checked as
 * typed against the rules Windows applies; settings that weaken protection (any address, guest with write, encryption
 * off) show a warning beside the field (U11). Guest choices that the controller refuses while `Smb.AllowGuest` is off
 * are disabled with the reason and a link to the setting. A refusal from the server that names a field
 * (`Context.Field`) is shown under that field; any other at the top.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import FolderPicker from '@components/files/FolderPicker.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import { folderPath } from '@utils/nfsExports.js';
import {
  SMB_ENCRYPTION,
  SMB_GUEST_ACCESS,
  fieldOfError,
  guestAllowed,
  isAnyAddress,
  parseNetworks,
  shareDraft,
  shareNameError,
  shareRequest,
  smbListener,
  validateShareDraft,
} from '@utils/smb.js';
import { SettingsLink } from './SmbBanners.jsx';

/** The most accounts the dialog lists to choose from. */
const ACCOUNT_CHOICES = 1000;

const FIELDS = ['Name', 'ContainerName', 'Path', 'ClientNetworks', 'Accounts', 'GuestAccess', 'Encryption'];

/** A refusal as `{ field, text }`: the field it names, or null for the top of the dialog. */
export function shareRefusal(t, error) {
  if (error?.isNetworkError) return { field: null, text: t('errors.unreachable') };
  const field = fieldOfError(error);
  if (error?.errorType === 'Conflict' && !field) return { field: 'Name', text: null };
  if (error?.errorType === 'NotADirectory') return { field: 'Path', text: error.message };
  if (field && FIELDS.includes(field)) return { field, text: error.message };
  return { field: null, text: error?.message || t('common.error') };
}

/**
 * @param {object} props
 * @param {'add'|'edit'|'duplicate'|null} props.mode Null keeps the dialog closed.
 * @param {object|null} props.share The share to edit or duplicate.
 * @param {string} props.container A new share's container.
 * @param {object|null} props.settings The settings response, for guest access and the host name.
 */
export default function ShareDialog({ mode, share = null, container = '', settings = null, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, endpoint } = useApp();
  const open = Boolean(mode);
  const [draft, setDraft] = useState(() => shareDraft());
  const [errors, setErrors] = useState({});
  const [refusal, setRefusal] = useState(null);
  const [busy, setBusy] = useState(false);
  const [accounts, setAccounts] = useState([]);
  const [picking, setPicking] = useState(false);

  useEffect(() => {
    if (!open) return;
    setDraft(mode === 'add' ? shareDraft(null, { container }) : shareDraft(share, { duplicate: mode === 'duplicate' }));
    setErrors({});
    setRefusal(null);
    setPicking(false);
  }, [open, mode, share, container]);

  useEffect(() => {
    if (!open || !client) return undefined;
    let isCurrent = true;
    client
      .listSmbAccounts({ pageSize: ACCOUNT_CHOICES })
      .then((page) => {
        if (isCurrent) setAccounts(page.items.map((account) => account.Name));
      })
      .catch(() => {
        if (isCurrent) setAccounts([]);
      });
    return () => {
      isCurrent = false;
    };
  }, [open, client]);

  if (!open) return null;

  const set = (field, value) => {
    setDraft((previous) => {
      const next = { ...previous, [field]: value };
      // A new share is named after its container until the name is typed.
      if (field === 'ContainerName' && !previous.nameTouched) next.Name = value;
      if (field === 'Name') next.nameTouched = true;
      return next;
    });
    setErrors((previous) => ({ ...previous, [field]: undefined }));
    setRefusal(null);
  };

  const toggleAccount = (name, checked) => {
    const next = checked ? [...draft.Accounts, name] : draft.Accounts.filter((entry) => entry !== name);
    set('Accounts', next);
  };

  const save = async () => {
    const found = validateShareDraft(draft);
    setErrors(Object.fromEntries(Object.entries(found).map(([field, [key, params]]) => [field, t(key, params)])));
    if (Object.keys(found).length > 0) return;
    setBusy(true);
    setRefusal(null);
    const request = shareRequest(draft);
    try {
      const saved = mode === 'edit' ? await client.updateSmbShare(share.Id, request) : await client.createSmbShare(request);
      onSaved?.(saved, mode);
    } catch (caught) {
      const { field, text } = shareRefusal(t, caught);
      if (field) setErrors({ [field]: text ?? t('shares.nameTaken', { name: request.Name }) });
      else setRefusal(text);
    } finally {
      setBusy(false);
    }
  };

  const { host } = smbListener(settings, endpoint);
  const chosenContainer = String(draft.ContainerName ?? '').trim();
  const guestOff = guestAllowed(settings) === false;
  const savedGuest = mode === 'edit' ? share?.GuestAccess : null;
  const nameError = errors.Name ?? (draft.Name && draft.nameTouched ? (shareNameError(draft.Name) ? t(...shareNameError(draft.Name)) : null) : null);
  const networks = parseNetworks(draft.ClientNetworks);
  const anyAddress = networks.filter(isAnyAddress);
  const accountChoices = [...new Set([...accounts, ...draft.Accounts])].sort((a, b) => a.localeCompare(b));
  const title =
    mode === 'edit' ? t('shares.editTitle', { name: share?.Name }) : mode === 'duplicate' ? t('shares.duplicateTitle', { name: share?.Name }) : t('shares.addTitle');

  return (
    <Modal
      open
      onClose={onClose}
      isBusy={busy}
      title={title}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={busy} aria-describedby={refusal ? 'share-refusal' : undefined}>
            {busy ? t('common.loading') : t('common.save')}
          </KeepFocusButton>
        </>
      }
    >
      {refusal ? <DialogBanner id="share-refusal">{refusal}</DialogBanner> : null}

      <div className="form-columns">
        <Field id="share-container" label={t('shares.container')} error={errors.ContainerName}>
          <ContainerNameInput id="share-container" value={draft.ContainerName} onChange={(value) => set('ContainerName', value)} />
        </Field>
        <Field id="share-path" label={t('shares.folder')} hint={t('shares.folderHint')} error={errors.Path}>
          <div className="input-prefix">
            <input
              id="share-path"
              type="text"
              dir="ltr"
              spellCheck={false}
              placeholder="/"
              value={draft.Path}
              onChange={(event) => set('Path', event.target.value)}
              aria-invalid={errors.Path ? true : undefined}
              aria-describedby={errors.Path ? 'share-path-error' : undefined}
            />
            <button
              type="button"
              className="button-secondary"
              onClick={() => setPicking(true)}
              disabled={busy || !client || !chosenContainer}
              title={chosenContainer ? undefined : t('shares.containerRequired')}
            >
              {t('exports.chooseFolder')}
            </button>
          </div>
        </Field>
      </div>

      <Field id="share-name" label={t('shares.name')} hint={draft.Name ? t('shares.nameHint', { host, name: draft.Name }) : t('shares.nameRules')} error={nameError}>
        <input id="share-name" type="text" spellCheck={false} maxLength={80} value={draft.Name} onChange={(event) => set('Name', event.target.value)} />
      </Field>

      <Field id="share-networks" label={t('shares.clientNetworks')} hint={t('shares.clientNetworksHint')} error={errors.ClientNetworks}>
        <textarea id="share-networks" rows={3} dir="ltr" spellCheck={false} placeholder="10.0.4.0/24" value={draft.ClientNetworks} onChange={(event) => set('ClientNetworks', event.target.value)} />
      </Field>
      {anyAddress.length ? (
        <p className="field-warning" role="note">
          {t('shares.anyAddressWarning')}
        </p>
      ) : null}

      <fieldset className="form-field plain-fieldset">
        <legend>{t('shares.access')}</legend>
        <label className="checkbox-row" htmlFor="share-readonly">
          <input id="share-readonly" type="checkbox" checked={draft.ReadOnly} onChange={(event) => set('ReadOnly', event.target.checked)} />
          <span>{t('shares.readOnly')}</span>
        </label>
      </fieldset>

      <fieldset className="form-field plain-fieldset" aria-describedby={errors.Accounts ? 'share-accounts-error' : undefined}>
        <legend>{t('shares.accounts')}</legend>
        <label className="checkbox-row" htmlFor="share-accounts-all">
          <input id="share-accounts-all" type="radio" name="share-accounts" checked={draft.AccountsMode === 'all'} onChange={() => set('AccountsMode', 'all')} />
          <span>{t('shares.accountsAll')}</span>
        </label>
        <label className="checkbox-row" htmlFor="share-accounts-only">
          <input id="share-accounts-only" type="radio" name="share-accounts" checked={draft.AccountsMode === 'only'} onChange={() => set('AccountsMode', 'only')} />
          <span>{t('shares.accountsOnly')}</span>
        </label>
        {draft.AccountsMode === 'only' ? (
          accountChoices.length ? (
            <div className="smb-check-grid" role="group" aria-label={t('shares.accountsOnly')}>
              {accountChoices.map((name) => (
                <label key={name} className="checkbox-row" htmlFor={`share-account-${name}`}>
                  <input id={`share-account-${name}`} type="checkbox" checked={draft.Accounts.includes(name)} onChange={(event) => toggleAccount(name, event.target.checked)} />
                  <span className="mono">{name}</span>
                </label>
              ))}
            </div>
          ) : (
            <p className="field-hint">{t('shares.noAccountsYet')}</p>
          )
        ) : null}
        {errors.Accounts ? (
          <p className="field-error" role="alert" id="share-accounts-error">
            {errors.Accounts}
          </p>
        ) : null}
      </fieldset>

      <Field id="share-guest" label={t('shares.guest')} error={errors.GuestAccess}>
        <select id="share-guest" value={draft.GuestAccess} onChange={(event) => set('GuestAccess', event.target.value)}>
          {SMB_GUEST_ACCESS.map((value) => (
            <option key={value} value={value} disabled={guestOff && value !== 'None' && value !== savedGuest}>
              {t(`shares.guest${value}`)}
            </option>
          ))}
        </select>
      </Field>
      {guestOff ? (
        <p className="field-hint">
          {t('shares.guestOff')} <SettingsLink />
        </p>
      ) : null}
      {draft.GuestAccess === 'ReadWrite' ? (
        <p className="field-warning" role="note">
          {t('shares.guestWriteWarning')}
        </p>
      ) : null}

      <Field id="share-encryption" label={t('shares.encryption')} error={errors.Encryption}>
        <select id="share-encryption" value={draft.Encryption} onChange={(event) => set('Encryption', event.target.value)}>
          {SMB_ENCRYPTION.map((value) => (
            <option key={value} value={value}>
              {t(`shares.encryption${value}`)}
            </option>
          ))}
        </select>
      </Field>
      {draft.Encryption === 'Required' ? <p className="field-hint">{t('shares.encryptionRequiredHint')}</p> : null}
      {draft.Encryption === 'Off' ? (
        <p className="field-warning" role="note">
          {t('shares.encryptionOffWarning')}
        </p>
      ) : null}
      {draft.Encryption === 'Required' && draft.GuestAccess !== 'None' ? <p className="field-hint">{t('shares.encryptionGuestHint')}</p> : null}

      <fieldset className="form-field plain-fieldset">
        <legend>{t('shares.durability')}</legend>
        <label className="checkbox-row" htmlFor="share-write-through">
          <input id="share-write-through" type="checkbox" checked={draft.WriteThroughAlways} onChange={(event) => set('WriteThroughAlways', event.target.checked)} aria-describedby="share-write-through-hint" />
          <span>{t('shares.writeThrough')}</span>
        </label>
        <p className="field-hint" id="share-write-through-hint">
          {t('shares.writeThroughHint')}
        </p>
      </fieldset>

      {picking ? (
        <FolderPicker
          container={chosenContainer}
          path={folderPath(draft.Path)}
          onClose={() => setPicking(false)}
          onChoose={(folder) => {
            set('Path', folder);
            setPicking(false);
          }}
        />
      ) : null}
    </Modal>
  );
}
