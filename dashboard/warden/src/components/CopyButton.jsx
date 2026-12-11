/**
 * Copy-to-clipboard control: one icon button used everywhere a value can be copied.
 *
 * Container names, object keys, and IDs are all things operators paste into a terminal, so they get a
 * copy affordance rather than asking people to select text out of a table cell. The button is an icon
 * only (its label is the tooltip and the accessible name) and turns into a green check for a moment
 * after a copy.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { CheckIcon, CopyIcon } from './Icons.jsx';

/** The dialog a copy should happen inside: focus traps pull focus back out of anything outside it. */
function dialogHost(active) {
  const selector = 'dialog[open], [role="dialog"], [role="alertdialog"], [aria-modal="true"]';
  const focused = active && typeof active.closest === 'function' ? active.closest(selector) : null;
  if (focused) return focused;
  const open = document.querySelectorAll(selector);
  return open.length ? open[open.length - 1] : document.body;
}

/**
 * Copy with a hidden textarea and `document.execCommand('copy')`. Synchronous, so it must run inside the
 * click that asked for it. Focus and any text selection are put back afterwards.
 */
export function legacyCopy(text) {
  if (typeof document === 'undefined' || !document.body) return false;

  const active = document.activeElement;
  const selection = typeof document.getSelection === 'function' ? document.getSelection() : null;
  const ranges = [];
  if (selection) {
    for (let index = 0; index < selection.rangeCount; index += 1) ranges.push(selection.getRangeAt(index));
  }

  const scratch = document.createElement('textarea');
  scratch.value = text;
  // Read-only keeps the on-screen keyboard closed on touch devices; 12pt stops iOS zooming in.
  scratch.setAttribute('readonly', '');
  scratch.setAttribute('aria-hidden', 'true');
  scratch.setAttribute('tabindex', '-1');
  Object.assign(scratch.style, {
    position: 'fixed',
    top: '0',
    left: '0',
    width: '1px',
    height: '1px',
    padding: '0',
    border: '0',
    margin: '0',
    opacity: '0',
    fontSize: '12pt',
    pointerEvents: 'none',
  });

  dialogHost(active).appendChild(scratch);

  let copied = false;
  try {
    scratch.focus({ preventScroll: true });
    scratch.select();
    // iOS Safari ignores select() on a read-only field; an explicit range selects the text there.
    scratch.setSelectionRange(0, text.length);
    copied = document.execCommand('copy');
  } catch {
    copied = false;
  } finally {
    scratch.remove();
    if (active && typeof active.focus === 'function' && active !== document.body) {
      try {
        active.focus({ preventScroll: true });
      } catch {
        // The element went away during the copy; nothing to restore.
      }
    }
    if (selection) {
      try {
        selection.removeAllRanges();
        ranges.forEach((range) => selection.addRange(range));
      } catch {
        // Selection APIs differ across engines; losing the old selection is harmless.
      }
    }
  }
  return Boolean(copied);
}

/** True where the async clipboard API can be used: it is missing or refused on insecure origins. */
function asyncClipboardAvailable() {
  if (typeof navigator === 'undefined' || typeof navigator.clipboard?.writeText !== 'function') return false;
  return typeof window === 'undefined' || window.isSecureContext !== false;
}

/**
 * Copy text. Resolves to true when the text reached the clipboard.
 *
 * On plain http to a host other than 127.0.0.1 the browser offers no `navigator.clipboard`, so the
 * textarea fallback runs at once, still inside the user's click. Where the async API exists it is tried
 * first, and the fallback runs if it refuses.
 */
export function copyToClipboard(value) {
  const text = String(value ?? '');
  if (!asyncClipboardAvailable()) return Promise.resolve(legacyCopy(text));

  try {
    return navigator.clipboard.writeText(text).then(
      () => true,
      () => legacyCopy(text),
    );
  } catch {
    return Promise.resolve(legacyCopy(text));
  }
}

export default function CopyButton({ value, title, size = 14, className = '' }) {
  const { t } = useTranslation();
  const [copied, setCopied] = useState(false);
  const timer = useRef(null);

  useEffect(() => () => window.clearTimeout(timer.current), []);

  const handleClick = useCallback(
    async (event) => {
      // Copy buttons frequently live inside clickable rows.
      event.stopPropagation();
      const ok = await copyToClipboard(value);
      if (!ok) return;

      setCopied(true);
      window.clearTimeout(timer.current);
      timer.current = window.setTimeout(() => setCopied(false), 1600);
    },
    [value],
  );

  // Enter and Space on the button must not also reach a row's keyboard handler.
  const stopKeys = useCallback((event) => {
    if (event.key === 'Enter' || event.key === ' ') event.stopPropagation();
  }, []);

  const label = copied ? t('common.copied') : title || t('common.copy');

  return (
    <button
      type="button"
      className={`copy-button${copied ? ' is-copied' : ''}${className ? ` ${className}` : ''}`}
      onClick={handleClick}
      onKeyDown={stopKeys}
      title={label}
      aria-label={label}
      data-copied={copied ? 'true' : undefined}
    >
      {copied ? <CheckIcon size={size} /> : <CopyIcon size={size} />}
    </button>
  );
}

/** A monospaced identifier with a copy button beside it. */
export function CopyableId({ value, truncate = 0, title, className = '' }) {
  if (value === null || value === undefined || value === '') return <span className="muted">-</span>;

  const text = String(value);
  const shown = truncate > 0 && text.length > truncate ? `${text.slice(0, truncate)}…` : text;

  return (
    <span className={`copyable-id${className ? ` ${className}` : ''}`}>
      <code className="mono" title={text}>{shown}</code>
      <CopyButton value={text} title={title} />
    </span>
  );
}
