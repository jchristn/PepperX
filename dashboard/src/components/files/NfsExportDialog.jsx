/**
 * Add, edit, or duplicate an NFS export (design/files/UX.md, "NFS export: add, edit, duplicate").
 *
 * The name, the client networks, and the anonymous IDs are checked as typed, with the server's rules; the server checks
 * again, and its refusals land on the field they are about (a taken name, a missing container or folder, a folder that
 * is a file, a network it does not take) or, when they name none, at the top. Choices that weaken protection (squash
 * None, a network open to every address) show a warning beside the field, not a typed confirmation (U11). The server's
 * `Warnings` on the answer go into the toast that says it was saved.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import FolderPicker from '@components/files/FolderPicker.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import {
  MAX_EXPORT_NAME,
  NFS_SQUASH,
  anyAddressFamilies,
  exportErrorField,
  folderPath,
  hasNfsCertificate,
  parseClientNetworks,
  suggestExportName,
  toExportDraft,
  toExportRequest,
  validateExportDraft,
} from '@utils/nfsExports.js';

/** The host clients mount from: the controller's host name as this browser reaches it. */
function hostOf(baseUrl) {
  try {
    return new URL(baseUrl).hostname || 'host';
  } catch {
    return 'host';
  }
}

export default function NfsExportDialog({ open, mode = 'add', record = null, container = '', settings = null, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [draft, setDraft] = useState(() => toExportDraft(record, { mode, container }));
  const [nameTouched, setNameTouched] = useState(false);
  const [errors, setErrors] = useState({});
  const [checked, setChecked] = useState({});
  const [refusal, setRefusal] = useState(null);
  const [busy, setBusy] = useState(false);
  const [picking, setPicking] = useState(false);

  useEffect(() => {
    if (!open) return;
    setDraft(toExportDraft(record, { mode, container }));
    setNameTouched(mode !== 'add' || !container);
    setErrors({});
    setChecked({});
    setRefusal(null);
    setBusy(false);
    setPicking(false);
  }, [open, record, mode, container]);

  const found = useMemo(() => validateExportDraft(draft), [draft]);
  const networks = parseClientNetworks(draft.ClientNetworks);
  const openFamilies = anyAddressFamilies(networks);
  const certificate = hasNfsCertificate(settings);
  const tlsUnavailable = certificate === false && !(mode === 'edit' && record?.RequireTls);
  const host = hostOf(client?.baseUrl);

  if (!open) return null;

  const set = (field, value) => {
    setDraft((previous) => ({ ...previous, [field]: value }));
    setErrors((previous) => ({ ...previous, [field]: undefined }));
  };

  // A name or a network is checked as typed once the operator has left the field; a server refusal stays until it changes.
  const shown = (field) => errors[field] ?? (checked[field] ? found[field] : undefined);
  const errorOf = (field) => {
    const error = shown(field);
    if (!error) return null;
    return typeof error === 'string' ? error : t(...error);
  };
  const leave = (field) => setChecked((previous) => ({ ...previous, [field]: true }));

  const title =
    mode === 'edit'
      ? t('exports.editTitle', { name: `/${record?.Name ?? ''}` })
      : mode === 'duplicate'
        ? t('exports.duplicateTitle', { name: `/${record?.Name ?? ''}` })
        : t('exports.addTitle');

  const submit = async () => {
    setRefusal(null);
    if (Object.keys(found).length > 0) {
      setErrors(found);
      setChecked(Object.fromEntries(Object.keys(found).map((field) => [field, true])));
      return;
    }
    setBusy(true);
    const request = toExportRequest(draft);
    let result;
    try {
      result = mode === 'edit' ? await client.updateNfsExport(record.Id, request) : await client.createNfsExport(request);
    } catch (caught) {
      setBusy(false);
      const placed = exportErrorField(caught, draft);
      if (placed) setErrors({ [placed.field]: placed.message });
      else setRefusal(caught);
      return;
    }
    setBusy(false);
    const name = result?.Name ?? request.Name;
    const done = mode === 'edit' ? t('exports.saved', { name }) : t('exports.created', { name });
    const warnings = (result?.Warnings ?? []).filter(Boolean);
    notify(warnings.length > 0 ? [done, ...warnings].join(' ') : done, warnings.length > 0 ? 'warning' : 'success');
    onClose();
    await onSaved?.(result);
  };

  const chosenContainer = String(draft.ContainerName ?? '').trim();
  const uid = String(draft.AnonymousUid).trim() || '65534';
  const refusalText = refusal ? (refusal.isNetworkError ? t('errors.unreachable') : refusal.message || t('common.error')) : null;

  return (
    <Modal
      open
      onClose={onClose}
      title={title}
      isBusy={busy}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy || !client} aria-describedby={refusal ? 'nfs-export-refusal' : undefined}>
            {busy ? t('common.loading') : t('common.save')}
          </KeepFocusButton>
        </>
      }
    >
      {refusalText ? <DialogBanner id="nfs-export-refusal">{refusalText}</DialogBanner> : null}

      <Field id="nfs-export-container" label={t('exports.container')} error={errorOf('ContainerName')}>
        <ContainerNameInput
          id="nfs-export-container"
          value={draft.ContainerName}
          onChange={(value) => {
            set('ContainerName', value);
            if (!nameTouched) set('Name', suggestExportName(value));
          }}
        />
      </Field>

      <Field id="nfs-export-folder" label={t('exports.folder')} error={errorOf('Path')}>
        <div className="input-prefix">
          <input
            id="nfs-export-folder"
            type="text"
            className="mono"
            dir="ltr"
            spellCheck={false}
            autoComplete="off"
            value={draft.Path}
            onChange={(event) => set('Path', event.target.value)}
            aria-invalid={shown('Path') ? true : undefined}
            aria-describedby={shown('Path') ? 'nfs-export-folder-error' : undefined}
          />
          <button
            type="button"
            className="button-secondary"
            onClick={() => setPicking(true)}
            disabled={busy || !client || !chosenContainer}
            title={chosenContainer ? undefined : t('exports.containerRequired')}
          >
            {t('exports.chooseFolder')}
          </button>
        </div>
      </Field>

      <Field
        id="nfs-export-name"
        label={t('exports.name')}
        hint={
          <>
            {t('exports.nameHint', { host, name: draft.Name || '...' })}
            <br />
            {t('exports.nameRules')}
          </>
        }
        error={errorOf('Name')}
      >
        <div className="input-prefix" dir="ltr">
          <span className="input-prefix-text mono" aria-hidden="true">
            /
          </span>
          <input
            id="nfs-export-name"
            type="text"
            className="mono"
            spellCheck={false}
            autoComplete="off"
            maxLength={MAX_EXPORT_NAME}
            value={draft.Name}
            onChange={(event) => {
              setNameTouched(true);
              set('Name', event.target.value);
            }}
            onBlur={() => leave('Name')}
            aria-invalid={shown('Name') ? true : undefined}
            aria-describedby={shown('Name') ? 'nfs-export-name-error' : undefined}
          />
        </div>
      </Field>

      <Field id="nfs-export-networks" label={t('exports.clientNetworks')} hint={t('exports.clientNetworksHint')} error={errorOf('ClientNetworks')}>
        <textarea
          id="nfs-export-networks"
          className="mono"
          dir="ltr"
          rows={3}
          spellCheck={false}
          placeholder="10.0.4.0/24"
          value={draft.ClientNetworks}
          onChange={(event) => set('ClientNetworks', event.target.value)}
          onBlur={() => leave('ClientNetworks')}
        />
      </Field>
      {openFamilies.map((family) => (
        <p key={family} className="banner banner-warning" role="status">
          {t('exports.anyAddressWarning', { family })}
        </p>
      ))}

      <fieldset className="form-field plain-fieldset">
        <legend>{t('exports.access')}</legend>
        <label className="checkbox-row" htmlFor="nfs-export-readonly">
          <input id="nfs-export-readonly" type="checkbox" checked={draft.ReadOnly} onChange={(event) => set('ReadOnly', event.target.checked)} />
          <span>{t('exports.readOnly')}</span>
        </label>
      </fieldset>

      <fieldset className="form-field plain-fieldset">
        <legend>{t('exports.squash')}</legend>
        <div className="radio-stack">
          {NFS_SQUASH.map((value) => (
            <label key={value} className="checkbox-row" htmlFor={`nfs-export-squash-${value}`}>
              <input id={`nfs-export-squash-${value}`} type="radio" name="nfs-export-squash" value={value} checked={draft.Squash === value} onChange={() => set('Squash', value)} />
              <span>{t(`exports.squash${value}`, { uid })}</span>
            </label>
          ))}
        </div>
        {draft.Squash === 'None' ? (
          <p className="banner banner-warning" role="status">
            {t('exports.squashNoneWarning')}
          </p>
        ) : null}
        {draft.Squash !== 'None' && !draft.ReadOnly ? <p className="field-hint">{t('exports.ownerHint')}</p> : null}
        <div className="form-columns">
          <Field id="nfs-export-uid" label={t('exports.anonymousUid')} error={errorOf('AnonymousUid')}>
            <input id="nfs-export-uid" type="text" inputMode="numeric" value={draft.AnonymousUid} onChange={(event) => set('AnonymousUid', event.target.value)} onBlur={() => leave('AnonymousUid')} />
          </Field>
          <Field id="nfs-export-gid" label={t('exports.anonymousGid')} error={errorOf('AnonymousGid')}>
            <input id="nfs-export-gid" type="text" inputMode="numeric" value={draft.AnonymousGid} onChange={(event) => set('AnonymousGid', event.target.value)} onBlur={() => leave('AnonymousGid')} />
          </Field>
        </div>
      </fieldset>

      <fieldset className="form-field plain-fieldset">
        <legend>{t('exports.security')}</legend>
        <label className="checkbox-row" htmlFor="nfs-export-tls">
          <input
            id="nfs-export-tls"
            type="checkbox"
            checked={draft.RequireTls}
            disabled={tlsUnavailable && !draft.RequireTls}
            aria-describedby="nfs-export-tls-hint"
            aria-invalid={errors.RequireTls ? true : undefined}
            onChange={(event) => set('RequireTls', event.target.checked)}
          />
          <span>{t('exports.requireTls')}</span>
        </label>
        {errors.RequireTls ? (
          <p className="field-error" role="alert">
            {errorOf('RequireTls')}
          </p>
        ) : null}
        <p className="field-hint" id="nfs-export-tls-hint">
          {tlsUnavailable ? t('exports.requireTlsUnavailable') : t('exports.requireTlsHint')}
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
