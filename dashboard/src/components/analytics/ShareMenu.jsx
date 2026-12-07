/**
 * A chart's share menu: an icon button (`aria-haspopup="menu"`) that opens a `role="menu"` with
 * "Download CSV" and "Download PNG". Focus moves to the first item on open; Up/Down/Home/End move
 * between items; Escape closes and returns focus to the button; Tab or a click outside closes.
 *
 * Downloads only: no Web Share API and no clipboard, both of which need a secure context, so the menu
 * works over plain http on any host.
 */

import React, { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { ShareIcon } from '@components/Icons.jsx';

export default function ShareMenu({ items }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [position, setPosition] = useState({ top: 0, left: 0 });
  const buttonRef = useRef(null);
  const menuRef = useRef(null);
  const menuId = useId();
  const visible = items.filter(Boolean);

  const focusItem = (index) => {
    const elements = menuRef.current ? [...menuRef.current.querySelectorAll('[role="menuitem"]')] : [];
    if (!elements.length) return;
    elements[(index + elements.length) % elements.length].focus({ preventScroll: true });
  };

  // Fixed position from the button, so a frame's `overflow: hidden` never clips the menu.
  useLayoutEffect(() => {
    if (!open || !buttonRef.current) return;
    const rect = buttonRef.current.getBoundingClientRect();
    const width = 200;
    const height = 84;
    const left = Math.max(8, Math.min(rect.right - width, window.innerWidth - width - 8));
    const top = window.innerHeight - rect.bottom < height + 8 ? rect.top - height - 4 : rect.bottom + 4;
    setPosition({ top, left });
  }, [open]);

  useEffect(() => {
    if (!open) return undefined;
    focusItem(0);
    const onScroll = () => setOpen(false);
    const onPointerDown = (event) => {
      if (buttonRef.current?.contains(event.target) || menuRef.current?.contains(event.target)) return;
      setOpen(false);
    };
    window.addEventListener('mousedown', onPointerDown);
    window.addEventListener('touchstart', onPointerDown);
    window.addEventListener('scroll', onScroll, true);
    window.addEventListener('resize', onScroll);
    return () => {
      window.removeEventListener('mousedown', onPointerDown);
      window.removeEventListener('touchstart', onPointerDown);
      window.removeEventListener('scroll', onScroll, true);
      window.removeEventListener('resize', onScroll);
    };
  }, [open]);

  if (!visible.length) return null;

  const close = (refocus = true) => {
    setOpen(false);
    if (refocus) buttonRef.current?.focus();
  };

  const onMenuKeyDown = (event) => {
    const elements = [...menuRef.current.querySelectorAll('[role="menuitem"]')];
    const index = elements.indexOf(document.activeElement);
    if (event.key === 'ArrowDown') focusItem(index + 1);
    else if (event.key === 'ArrowUp') focusItem(index - 1);
    else if (event.key === 'Home') focusItem(0);
    else if (event.key === 'End') focusItem(elements.length - 1);
    else if (event.key === 'Escape') close(true);
    else if (event.key === 'Tab') {
      setOpen(false);
      return;
    } else return;
    event.preventDefault();
    event.stopPropagation();
  };

  return (
    <div className="share-menu">
      <button
        ref={buttonRef}
        type="button"
        className="button-icon share-menu-trigger"
        aria-label={t('analytics.share.label')}
        title={t('analytics.share.label')}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => setOpen((value) => !value)}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault();
            setOpen(true);
          }
        }}
      >
        <ShareIcon size={16} />
      </button>
      {open ? (
        <div ref={menuRef} id={menuId} className="action-menu share-menu-list" role="menu" aria-label={t('analytics.share.label')} onKeyDown={onMenuKeyDown} style={{ position: 'fixed', top: position.top, left: position.left, width: 200 }}>
          {visible.map((item) => (
            <button
              key={item.key}
              type="button"
              role="menuitem"
              tabIndex={-1}
              className="action-menu-item"
              onClick={() => {
                close(true);
                item.onSelect();
              }}
            >
              {item.label}
            </button>
          ))}
        </div>
      ) : null}
    </div>
  );
}
