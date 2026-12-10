/**
 * The multi-delete pieces `DataTable` draws when it is given `bulkDelete`: the bar that appears once rows are
 * selected, and the result panel that names every row a delete could not remove and why.
 *
 * The selection state and the delete itself live in `DataTable`, so every table (paged in a `TableFrame` or
 * standing alone in a card) behaves the same way.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { CloseIcon } from './Icons.jsx';

export function BulkActionBar({ count, actionLabel, progress, onClear, onDelete, standalone = false }) {
  const { t } = useTranslation();
  const running = Boolean(progress);
  return (
    <div className={`bulk-action-bar${standalone ? ' is-standalone' : ''}`} role="region" aria-label={t('table.bulkActions')}>
      <span aria-live="polite">
        {running ? t('table.bulkProgress', { done: progress.done, total: progress.total }) : t('table.selected', { count })}
      </span>
      <div className="row">
        <button type="button" className="button-secondary button-small" onClick={onClear} disabled={running}>
          {t('table.clearSelection')}
        </button>
        <button type="button" className="button-danger button-small" onClick={onDelete} disabled={running}>
          {actionLabel || t('table.deleteSelected')}
        </button>
      </div>
    </div>
  );
}

/** What the last multi-delete did: every failed row by name with its reason. Successes alone go to a toast. */
export function BulkResult({ result, onDismiss, standalone = false }) {
  const { t } = useTranslation();
  if (!result || result.failed.length === 0) return null;
  return (
    <div className={`bulk-result${standalone ? ' is-standalone' : ''}`} role="alert">
      <div className="bulk-result-header">
        <strong>{t('table.bulkPartial', { deleted: result.deleted, total: result.total, failed: result.failed.length })}</strong>
        <button type="button" className="button-icon" onClick={onDismiss} title={t('common.close')} aria-label={t('common.close')}>
          <CloseIcon size={14} />
        </button>
      </div>
      <ul className="bulk-result-list">
        {result.failed.map((entry) => (
          <li key={entry.id}>
            <span className="bulk-result-name">{entry.label}</span>
            <span className="muted">{entry.message || t('table.bulkUnknownError')}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}
