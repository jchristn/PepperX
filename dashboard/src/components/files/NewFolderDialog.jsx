/** New folder: one name, checked with the server's rules; what the server refuses lands under the field. */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { nameProblem, rootedPath } from '@utils/files.js';
import { errorText } from '@utils/storage.js';

/** A refused name as a sentence: it is taken, or taken in another spelling, or whatever the server said. */
export function nameRefusal(t, error, name) {
  if (error.errorType === 'AlreadyExists') return t('files.nameExists', { name });
  if (error.errorType === 'NameCaseConflict') return t('files.nameCaseClash', { name });
  return errorText(t, error);
}

export default function NewFolderDialog({ path, onClose, onCreate }) {
  const { t } = useTranslation();
  const [name, setName] = useState('');
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);

  const submit = async () => {
    if (busy) return;
    const problem = nameProblem(name);
    if (problem) {
      setError(t(...problem));
      return;
    }
    setBusy(true);
    try {
      await onCreate(name);
    } catch (caught) {
      setError(nameRefusal(t, caught, name));
      setBusy(false);
    }
  };

  return (
    <Modal
      open
      onClose={onClose}
      isBusy={busy}
      size="small"
      title={t('files.newFolderTitle', { path: rootedPath(path) })}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy}>
            {busy ? t('common.loading') : t('common.create')}
          </KeepFocusButton>
        </>
      }
    >
      <Field id="new-folder-name" label={t('common.name')} hint={t('files.nameHint')} error={error}>
        <input
          id="new-folder-name"
          type="text"
          value={name}
          spellCheck={false}
          autoComplete="off"
          onChange={(event) => {
            setName(event.target.value);
            setError(null);
          }}
          onKeyDown={(event) => {
            if (event.key === 'Enter') void submit();
          }}
        />
      </Field>
    </Modal>
  );
}
