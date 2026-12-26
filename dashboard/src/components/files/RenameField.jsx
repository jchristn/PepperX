/**
 * Rename in place: the name turns into a field with the name selected up to its extension. Enter saves, Escape and
 * leaving the field cancel. The name is sent as typed, spaces included.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { nameProblem, stemLength } from '@utils/files.js';

export default function RenameField({ name, isFolder = false, onSave, onCancel }) {
  const { t } = useTranslation();
  const [value, setValue] = useState(name);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);
  const ref = useRef(null);
  const saving = useRef(false);

  useEffect(() => {
    ref.current?.focus();
    ref.current?.setSelectionRange(0, isFolder ? name.length : stemLength(name));
  }, [name, isFolder]);

  const save = async () => {
    if (saving.current) return;
    if (value === name) {
      onCancel();
      return;
    }
    const problem = nameProblem(value);
    if (problem) {
      setError(t(...problem));
      return;
    }
    saving.current = true;
    setBusy(true);
    const refusal = await onSave(value);
    saving.current = false;
    if (refusal) {
      setError(refusal);
      setBusy(false);
      ref.current?.focus();
    }
  };

  return (
    // A click in the field must not open the row.
    <span className="rename-field" onClick={(event) => event.stopPropagation()}>
      <input
        ref={ref}
        type="text"
        value={value}
        readOnly={busy}
        spellCheck={false}
        autoComplete="off"
        aria-label={t('files.renameLabel', { name })}
        aria-invalid={error ? true : undefined}
        aria-describedby={error ? 'rename-error' : 'rename-hint'}
        onChange={(event) => {
          setValue(event.target.value);
          setError(null);
        }}
        onKeyDown={(event) => {
          event.stopPropagation();
          // The Enter that ends an input method's composition is not this field's.
          if (event.key === 'Enter' && !event.nativeEvent.isComposing) void save();
          if (event.key === 'Escape') onCancel();
        }}
        onBlur={() => {
          if (!saving.current && !error) onCancel();
        }}
      />
      {error ? (
        <span className="field-error" id="rename-error" role="alert">
          {error}
        </span>
      ) : (
        <span className="field-hint" id="rename-hint">
          {t('files.renameHint')}
        </span>
      )}
    </span>
  );
}
