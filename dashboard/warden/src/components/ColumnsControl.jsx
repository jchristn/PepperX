/**
 * "Columns": a button in a table's paging strip that opens a list of the table's columns, each with a checkbox. The
 * state is `useColumnVisibility`'s. Columns that cannot be hidden are listed checked and off, with the reason. The
 * list is portaled and fixed-positioned, like `ActionMenu`, so it escapes the table's scrolling wrapper; a click
 * outside, Escape, scrolling, or resizing closes it.
 */

import React, { createContext, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';

import { ColumnsIcon } from './Icons.jsx';

/**
 * A place in a paging strip for the Columns control of a table rendered further down, for a strip and a table that are
 * not built together (the value viewer pages a collection whose table its viewer draws). `DataTable` portals its control
 * into the node, and draws no strip of its own.
 */
export const ColumnsSlotContext = createContext(null);

const PANEL_WIDTH = 240;
const VIEWPORT_MARGIN = 8;

export default function ColumnsControl({ state, disabled = false }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [position, setPosition] = useState({ top: 0, left: 0 });
  const triggerRef = useRef(null);
  const panelRef = useRef(null);
  const panelId = useId();

  useLayoutEffect(() => {
    if (!open || !triggerRef.current) return;
    const rect = triggerRef.current.getBoundingClientRect();
    const height = panelRef.current?.offsetHeight || 240;
    const openUpward = window.innerHeight - rect.bottom < height + 16 && rect.top > height + 16;
    let left = rect.right - PANEL_WIDTH;
    if (left < VIEWPORT_MARGIN) left = VIEWPORT_MARGIN;
    if (left + PANEL_WIDTH > window.innerWidth - VIEWPORT_MARGIN) left = window.innerWidth - PANEL_WIDTH - VIEWPORT_MARGIN;
    setPosition({ top: openUpward ? rect.top - height - 4 : rect.bottom + 4, left });
  }, [open]);

  useEffect(() => {
    if (!open) return undefined;
    const handlePointerDown = (event) => {
      if (triggerRef.current?.contains(event.target) || panelRef.current?.contains(event.target)) return;
      setOpen(false);
    };
    const close = (event) => {
      if (event?.type === 'scroll' && panelRef.current?.contains(event.target)) return;
      setOpen(false);
    };
    window.addEventListener('mousedown', handlePointerDown);
    window.addEventListener('scroll', close, true);
    window.addEventListener('resize', close);
    return () => {
      window.removeEventListener('mousedown', handlePointerDown);
      window.removeEventListener('scroll', close, true);
      window.removeEventListener('resize', close);
    };
  }, [open]);

  useEffect(() => {
    if (open) panelRef.current?.querySelector('input:not(:disabled), button:not(:disabled)')?.focus({ preventScroll: true });
  }, [open]);

  if (!state) return null;
  const listed = state.columns.filter((column) => column.name !== null);
  const label = state.hiddenCount ? t('table.columnsHidden', { count: state.hiddenCount }) : t('table.columns');

  return (
    <>
      <button
        ref={triggerRef}
        type="button"
        className={`button-secondary button-small columns-control-trigger${state.hiddenCount ? ' has-hidden' : ''}`}
        onClick={(event) => {
          event.stopPropagation();
          setOpen((previous) => !previous);
        }}
        disabled={disabled}
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        title={t('table.columnsTooltip')}
      >
        <ColumnsIcon size={14} />
        <span>{label}</span>
      </button>

      {open
        ? createPortal(
            <div
              ref={panelRef}
              id={panelId}
              className="columns-control"
              role="dialog"
              aria-label={t('table.columnsTooltip')}
              style={{ position: 'fixed', top: position.top, left: position.left, width: PANEL_WIDTH }}
              onKeyDown={(event) => {
                if (event.key === 'Escape') {
                  event.stopPropagation();
                  event.nativeEvent.stopImmediatePropagation?.();
                  event.preventDefault();
                  setOpen(false);
                  triggerRef.current?.focus();
                }
              }}
            >
              <div className="columns-control-title">{t('table.columnsTitle')}</div>
              <ul className="columns-control-list">
                {listed.map((column) => (
                  <li key={column.key}>
                    <label
                      className={`checkbox-row columns-control-item${column.required ? ' is-required' : ''}`}
                      title={column.required ? t('table.columnRequired', { name: column.name }) : t(column.shown ? 'table.columnHide' : 'table.columnShow', { name: column.name })}
                    >
                      <input
                        type="checkbox"
                        checked={column.shown}
                        disabled={column.required}
                        onChange={(event) => state.setShown(column.key, event.target.checked)}
                      />
                      <span>{column.name}</span>
                      {column.required ? <span className="columns-control-note">{t('table.columnAlways')}</span> : null}
                    </label>
                  </li>
                ))}
              </ul>
              <div className="columns-control-footer">
                <button type="button" className="button-secondary button-small" onClick={state.reset} title={t('table.columnsResetTooltip')}>
                  {t('table.columnsReset')}
                </button>
              </div>
            </div>,
            document.body,
          )
        : null}
    </>
  );
}
