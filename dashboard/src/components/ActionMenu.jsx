/**
 * Per-row action menu.
 *
 * The dropdown is portaled and fixed-positioned so it escapes the table's `overflow: auto` wrapper.
 * Scroll and resize close it rather than repositioning it: cheaper, and a menu that follows the
 * page while it scrolls reads as stuck.
 *
 * Keyboard: the menu takes focus when it opens, the arrow keys, Home, and End move through it, and Escape or Tab
 * closes it and returns focus to its button. An item that is off and has a `reason` stays reachable, because the
 * reason is the useful part: it is written under the label and describes the item.
 */

import React, { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';

import { MoreIcon } from './Icons.jsx';

const MENU_WIDTH = 190;
const ITEM_HEIGHT = 34;
const MENU_PADDING = 8;
const VIEWPORT_MARGIN = 8;

export default function ActionMenu({ items = [], label }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [position, setPosition] = useState({ top: 0, left: 0 });
  const triggerRef = useRef(null);
  const menuRef = useRef(null);
  const menuId = useId();

  const visible = items.filter((item) => !item.hidden);

  useLayoutEffect(() => {
    if (!open || !triggerRef.current) return;

    const rect = triggerRef.current.getBoundingClientRect();
    // Measured before the first paint; the estimate serves where nothing is laid out.
    const height = menuRef.current?.offsetHeight || visible.length * ITEM_HEIGHT + MENU_PADDING;
    const openUpward = window.innerHeight - rect.bottom < height + 16;

    let left = rect.right - MENU_WIDTH;
    if (left < VIEWPORT_MARGIN) left = VIEWPORT_MARGIN;
    if (left + MENU_WIDTH > window.innerWidth - VIEWPORT_MARGIN) {
      left = window.innerWidth - MENU_WIDTH - VIEWPORT_MARGIN;
    }

    setPosition({ top: openUpward ? Math.max(VIEWPORT_MARGIN, rect.top - height - 4) : rect.bottom + 4, left });
  }, [open, visible.length]);

  useEffect(() => {
    if (!open) return undefined;

    const handlePointerDown = (event) => {
      if (triggerRef.current?.contains(event.target)) return;
      if (menuRef.current?.contains(event.target)) return;
      setOpen(false);
    };
    const close = () => {
      // The menu goes away with the focus in it, which would otherwise fall back to the page.
      if (menuRef.current?.contains(document.activeElement)) triggerRef.current?.focus({ preventScroll: true });
      setOpen(false);
    };

    window.addEventListener('mousedown', handlePointerDown);
    // Capture phase so scrolling inside any ancestor container closes the menu, not just the window.
    window.addEventListener('scroll', close, true);
    window.addEventListener('resize', close);
    return () => {
      window.removeEventListener('mousedown', handlePointerDown);
      window.removeEventListener('scroll', close, true);
      window.removeEventListener('resize', close);
    };
  }, [open]);

  useEffect(() => {
    if (open) menuRef.current?.querySelector('[role="menuitem"]:not(:disabled)')?.focus({ preventScroll: true });
  }, [open]);

  const handleMenuKeyDown = (event) => {
    const entries = Array.from(menuRef.current?.querySelectorAll('[role="menuitem"]:not(:disabled)') ?? []);
    const index = entries.indexOf(document.activeElement);
    const moves = { ArrowDown: index + 1, ArrowUp: index - 1, Home: 0, End: entries.length - 1 };
    if (event.key === 'Escape' || event.key === 'Tab') {
      // The menu is open over a page, not over a dialog's Escape handler.
      event.stopPropagation();
      event.nativeEvent.stopImmediatePropagation?.();
      if (event.key === 'Escape') event.preventDefault();
      setOpen(false);
      triggerRef.current?.focus();
    } else if (event.key in moves && entries.length) {
      event.preventDefault();
      entries[(moves[event.key] + entries.length) % entries.length].focus();
    }
  };

  const handleTriggerClick = useCallback((event) => {
    event.stopPropagation();
    setOpen((previous) => !previous);
  }, []);

  if (visible.length === 0) return null;

  return (
    <>
      <button
        ref={triggerRef}
        type="button"
        className="button-icon action-menu-trigger"
        onClick={handleTriggerClick}
        aria-haspopup="menu"
        aria-expanded={open}
        title={label || t('common.actions')}
        aria-label={label || t('common.actions')}
      >
        <MoreIcon size={16} />
      </button>

      {open
        ? createPortal(
            <div
              ref={menuRef}
              className="action-menu"
              role="menu"
              tabIndex={-1}
              aria-label={label || t('common.actions')}
              onKeyDown={handleMenuKeyDown}
              style={{ position: 'fixed', top: position.top, left: position.left, width: MENU_WIDTH }}
            >
              {visible.map((item, index) => (
                <button
                  key={item.key ?? index}
                  type="button"
                  role="menuitem"
                  className={`action-menu-item${item.variant === 'danger' ? ' is-danger' : ''}`}
                  title={item.title}
                  disabled={item.disabled && !item.reason}
                  aria-disabled={item.disabled && item.reason ? true : undefined}
                  aria-describedby={item.disabled && item.reason ? `${menuId}-${index}` : undefined}
                  onClick={(event) => {
                    event.stopPropagation();
                    if (item.disabled) return;
                    setOpen(false);
                    // A dialog that the item opens returns focus to what had it, so give it the button.
                    triggerRef.current?.focus();
                    item.onClick?.();
                  }}
                >
                  {item.disabled && item.reason ? (
                    <span className="action-menu-stack">
                      <span>{item.label}</span>
                      <span className="action-menu-reason" id={`${menuId}-${index}`}>
                        {item.reason}
                      </span>
                    </span>
                  ) : (
                    item.label
                  )}
                </button>
              ))}
            </div>,
            document.body,
          )
        : null}
    </>
  );
}
