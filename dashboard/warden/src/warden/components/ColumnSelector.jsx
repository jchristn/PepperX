/**
 * "Select columns" for a table (DASHBOARD_STYLE_AND_USABILITY.md, Required Table Behavior). Pinned columns are
 * always shown and cannot be unticked. The choice is stored per table.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { ColumnsIcon } from './WardenIcons.jsx';

const storageKey = (tableId) => `warden.columns.${tableId}`;

/** The visible column keys for a table: stored, else every column not hidden by default. */
export function initialColumns(tableId, columns) {
  try {
    const stored = JSON.parse(window.localStorage.getItem(storageKey(tableId)) || 'null');
    if (Array.isArray(stored)) return new Set([...stored, ...columns.filter((column) => column.pinned).map((column) => column.key)]);
  } catch {
    // Fall through to the defaults.
  }
  return new Set(columns.filter((column) => !column.defaultHidden).map((column) => column.key));
}

export default function ColumnSelector({ tableId, columns, visible, onChange }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const rootRef = useRef(null);

  useEffect(() => {
    if (!open) return undefined;
    const close = (event) => {
      if (rootRef.current && !rootRef.current.contains(event.target)) setOpen(false);
    };
    const escape = (event) => {
      if (event.key === 'Escape') setOpen(false);
    };
    window.addEventListener('mousedown', close);
    window.addEventListener('keydown', escape);
    return () => {
      window.removeEventListener('mousedown', close);
      window.removeEventListener('keydown', escape);
    };
  }, [open]);

  const toggle = (key) => {
    const next = new Set(visible);
    if (next.has(key)) next.delete(key);
    else next.add(key);
    try {
      window.localStorage.setItem(storageKey(tableId), JSON.stringify([...next]));
    } catch {
      // Preference only.
    }
    onChange(next);
  };

  return (
    <div className="warden-column-selector" ref={rootRef}>
      <button
        type="button"
        className="button-icon"
        aria-haspopup="true"
        aria-expanded={open}
        title={t('warden.table.columns')}
        aria-label={t('warden.table.columns')}
        onClick={() => setOpen((previous) => !previous)}
      >
        <ColumnsIcon size={16} />
      </button>
      {open ? (
        <div className="warden-column-menu" role="group" aria-label={t('warden.table.columns')}>
          {columns.map((column) => (
            <label key={column.key} className="checkbox-row">
              <input type="checkbox" checked={column.pinned || visible.has(column.key)} disabled={column.pinned} onChange={() => toggle(column.key)} />
              <span>{column.label}</span>
            </label>
          ))}
        </div>
      ) : null}
    </div>
  );
}
