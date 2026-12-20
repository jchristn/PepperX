/**
 * "Also re-protect data already stored": what it takes or frees, worked out from the space factor before and after.
 * Without enough space the box is off, and says what is missing.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { spaceFactor } from '@utils/storage.js';

/** Bytes on disk that rewriting the stored data needs (above 0) or frees (below 0). */
export function reprotectBytes(storedBytes, before, after) {
  return Math.round(storedBytes * (spaceFactor(after) - spaceFactor(before)));
}

/**
 * @param {object} props
 * @param {{ count: number, bytes: number }} props.stored The extents that would be rewritten.
 * @param {number|null} props.freeBytes Free raw space of the cluster, or null when it is unknown.
 */
export default function ReprotectBox({ id, checked, onChange, stored, before, after, freeBytes }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const change = reprotectBytes(stored.bytes, before, after);
  const hasNoSpace = freeBytes !== null && change > freeBytes;
  const facts = { count: stored.count, bytes: formatters.bytes(stored.bytes) };
  let hint;
  if (hasNoSpace) hint = t('storage.policies.reprotectNoSpace', { needed: formatters.bytes(change), free: formatters.bytes(freeBytes) });
  else if (!checked) hint = t('storage.policies.reprotectOff');
  else if (change < 0) hint = t('storage.policies.reprotectLess', { ...facts, freed: formatters.bytes(-change) });
  else if (change > 0 && freeBytes !== null) hint = t('storage.policies.reprotectMore', { ...facts, needed: formatters.bytes(change), free: formatters.bytes(freeBytes) });
  else hint = t('storage.policies.reprotectSame', facts);
  return (
    <div className="form-field">
      <label className="checkbox-row" htmlFor={id}>
        <input id={id} type="checkbox" checked={checked && !hasNoSpace} disabled={hasNoSpace} aria-describedby={`${id}-hint`} onChange={(event) => onChange(event.target.checked)} />
        <span>{t('storage.policies.reprotect')}</span>
      </label>
      <p className={hasNoSpace ? 'field-error' : 'field-hint'} id={`${id}-hint`} aria-live="polite">
        {hint}
      </p>
    </div>
  );
}

/** Whether a ticked box counts: it does not when there is no space. */
export function canReprotect(stored, before, after, freeBytes) {
  return stored.count > 0 && (freeBytes === null || reprotectBytes(stored.bytes, before, after) <= freeBytes);
}
