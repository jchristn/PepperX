/**
 * POSIX permission bits (design/files/UX.md): `rw-r--r--` with `0644` after it, read out in words, and an editor with a
 * check box per right beside an octal field. Each updates the other.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { PERMISSION_CLASSES, PERMISSION_RIGHTS, SPECIAL_BITS, bitOf, octalMode, parseMode, symbolicMode } from '@utils/files.js';

export default function PermissionBits({ mode }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const bits = parseMode(mode);
  if (bits === null) return <span className="muted">-</span>;
  const rightsOf = (who) => {
    const rights = PERMISSION_RIGHTS.filter((right) => bits & bitOf(who, right)).map((right) => t(`permissions.${right}`));
    return rights.length > 0 ? formatters.list(rights) : t('permissions.none');
  };
  const spoken = t('permissions.spoken', { owner: rightsOf('owner'), group: rightsOf('group'), others: rightsOf('others') });
  return (
    <span className="permission-bits" title={spoken}>
      <span className="mono" aria-hidden="true">
        {symbolicMode(bits)}
      </span>{' '}
      <span className="mono muted">{octalMode(bits)}</span>
      <span className="visually-hidden">{spoken}</span>
    </span>
  );
}

/** Edit `value`, a number. `onChange` gets a number, or null while the octal field does not hold permission bits. */
export function PermissionEditor({ id, legend, value, onChange, disabled = false }) {
  const { t } = useTranslation();
  const [octal, setOctal] = useState(() => (value === null ? '' : octalMode(value)));

  // The boxes, or the parent, changed the bits: the field follows. While it is being typed in, it is left alone.
  useEffect(() => {
    if (value === null) return;
    setOctal((typed) => (parseMode(typed) === value ? typed : octalMode(value)));
  }, [value]);

  const bits = value ?? 0;
  const invalid = value === null;
  const special = SPECIAL_BITS.some(({ bit }) => bits & bit);

  return (
    <fieldset className="plain-fieldset permission-editor" disabled={disabled}>
      <legend>{legend}</legend>
      <div className="permission-grid">
        {PERMISSION_CLASSES.map((who) => (
          <div key={who} role="group" aria-label={`${legend}, ${t(`permissions.${who}`)}`} className="permission-row">
            <span className="permission-class">{t(`permissions.${who}`)}</span>
            {PERMISSION_RIGHTS.map((right) => (
              <label key={right} className="checkbox-row" htmlFor={`${id}-${who}-${right}`}>
                <input id={`${id}-${who}-${right}`} type="checkbox" checked={Boolean(bits & bitOf(who, right))} onChange={() => onChange(bits ^ bitOf(who, right))} />
                <span>{t(`permissions.${right}`)}</span>
              </label>
            ))}
          </div>
        ))}
      </div>
      <details open={special || undefined}>
        <summary>{t('permissions.special')}</summary>
        <div className="permission-row">
          {SPECIAL_BITS.map(({ key, bit }) => (
            <label key={key} className="checkbox-row" htmlFor={`${id}-${key}`}>
              <input id={`${id}-${key}`} type="checkbox" checked={Boolean(bits & bit)} onChange={() => onChange(bits ^ bit)} />
              <span>{t(`permissions.${key}`)}</span>
            </label>
          ))}
        </div>
      </details>
      <div className="form-field permission-octal">
        <label htmlFor={`${id}-octal`}>{t('permissions.octal')}</label>
        <input
          id={`${id}-octal`}
          type="text"
          className="mono"
          inputMode="numeric"
          maxLength={4}
          spellCheck={false}
          autoComplete="off"
          value={octal}
          aria-invalid={invalid || undefined}
          aria-describedby={invalid ? `${id}-octal-error` : undefined}
          onChange={(event) => {
            setOctal(event.target.value);
            onChange(parseMode(event.target.value));
          }}
        />
        {invalid ? (
          <p className="field-error" id={`${id}-octal-error`} role="alert">
            {t('permissions.invalidOctal')}
          </p>
        ) : null}
      </div>
    </fieldset>
  );
}
