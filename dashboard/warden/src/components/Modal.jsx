/**
 * Dialog rendered into `document.body`.
 *
 * Portaling matters because modals are opened from inside scrollable table wrappers, which would
 * otherwise clip them. Body scroll is locked while open so the page behind does not drift.
 *
 * Keyboard: focus moves into the dialog when it opens, Tab and Shift+Tab cycle inside it, Escape
 * closes it, and focus goes back to the control that opened it. When a dialog opens over another (a
 * delete confirmation over the value viewer), only the topmost one handles keys.
 *
 * `closable={false}`, or `isBusy` as the node's copy calls it, holds the dialog open while an operation runs: Escape, the backdrop, and the close button do
 * nothing, so the operation's result is not lost.
 */

import React, { useEffect, useRef } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';

import { CloseIcon } from './Icons.jsx';

const FOCUSABLE =
  'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

/** Open dialogs, oldest first. The last entry is the one that owns the keyboard. */
const openStack = [];

/** Elements Tab can reach inside `panel`, in document order, skipping hidden or inert ones. */
function focusableIn(panel) {
  return Array.from(panel.querySelectorAll(FOCUSABLE)).filter((element) => !element.closest('[hidden], [inert]'));
}

/** Radio buttons of one group are a single Tab stop. */
function isSameStop(element, other) {
  if (element === other) return true;
  return element?.type === 'radio' && other?.type === 'radio' && Boolean(element.name) && element.name === other.name && element.form === other.form;
}

/** Where Tab lands in a stop: on the checked radio of a group, otherwise on the element itself. */
function entryOf(stop, focusable) {
  return focusable.find((element) => element.checked && element.type === 'radio' && isSameStop(element, stop)) ?? stop;
}

export default function Modal({
  open,
  onClose,
  title,
  subtitle = null,
  headerMeta = null,
  children,
  footer = null,
  size = 'medium',
  closable: isClosable = true,
  isBusy = false,
}) {
  const { t } = useTranslation();
  const closable = isClosable && !isBusy;
  const panelRef = useRef(null);
  // Held in a ref so a parent passing a new onClose on every render does not re-run the open effect,
  // which would pull focus back to the first field while the operator is typing.
  const onCloseRef = useRef(onClose);
  onCloseRef.current = closable ? onClose : null;

  useEffect(() => {
    if (!open) return undefined;

    const opener = document.activeElement;
    const token = {};
    openStack.push(token);

    const handleKeyDown = (event) => {
      if (openStack[openStack.length - 1] !== token) return;
      const panel = panelRef.current;
      if (event.key === 'Escape') {
        onCloseRef.current?.();
        return;
      }
      if (event.key !== 'Tab' || !panel) return;

      const focusable = focusableIn(panel);
      if (focusable.length === 0) {
        event.preventDefault();
        panel.focus();
        return;
      }
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      const active = document.activeElement;
      const outside = !panel.contains(active) || active === panel;
      if (event.shiftKey && (outside || isSameStop(active, first))) {
        event.preventDefault();
        entryOf(last, focusable).focus();
      } else if (!event.shiftKey && (outside || isSameStop(active, last))) {
        event.preventDefault();
        entryOf(first, focusable).focus();
      }
    };

    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    window.addEventListener('keydown', handleKeyDown);

    // Move focus into the dialog so keyboard users are not still on the trigger behind the overlay.
    // A disabled control (a name that cannot change, a Refresh that is loading) does not take it.
    const focusable = panelRef.current?.querySelector(
      'input:not([disabled]), select:not([disabled]), textarea:not([disabled]), button:not(.modal-close):not([disabled])',
    );
    (focusable ?? panelRef.current)?.focus?.();

    return () => {
      openStack.splice(openStack.indexOf(token), 1);
      if (openStack.length === 0) document.body.style.overflow = previousOverflow;
      window.removeEventListener('keydown', handleKeyDown);
      // Return focus to the opener if it is still on the page (a deleted row's menu button is not).
      if (opener && opener !== document.body && document.contains(opener)) opener.focus?.();
    };
  }, [open]);

  // The control that had the focus may turn off when an operation starts or ends. The dialog takes it then, so that it
  // does not fall to the page behind.
  useEffect(() => {
    const panel = panelRef.current;
    if (!open || !panel) return;
    const active = document.activeElement;
    if (!active || active === document.body || (panel.contains(active) && active.disabled)) panel.focus();
  }, [open, closable]);

  if (!open) return null;

  return createPortal(
    <div className="modal-backdrop" onClick={closable ? onClose : undefined}>
      <div
        ref={panelRef}
        className={`modal modal-${size}`}
        role="dialog"
        aria-modal="true"
        aria-label={typeof title === 'string' ? title : undefined}
        tabIndex={-1}
        onClick={(event) => event.stopPropagation()}
      >
        <header className="modal-header">
          <div className="modal-heading">
            <h2 className="modal-title">{title}</h2>
            {subtitle ? <p className="modal-subtitle">{subtitle}</p> : null}
          </div>
          <div className="modal-header-meta">
            {headerMeta}
            <button
              type="button"
              className="button-icon modal-close"
              onClick={onClose}
              disabled={!closable}
              title={t('common.close')}
              aria-label={t('common.close')}
            >
              <CloseIcon size={16} />
            </button>
          </div>
        </header>

        <div className="modal-body">{children}</div>

        {footer ? <footer className="modal-footer">{footer}</footer> : null}
      </div>
    </div>,
    document.body,
  );
}
