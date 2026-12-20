/**
 * A button that does not lose the focus when it turns off under it.
 *
 * Browsers drop the focus to the page when the focused button becomes `disabled`, which is what Save does to itself
 * while it saves. While this button has the focus it is off with `aria-disabled` and ignores clicks; once the focus
 * has moved on, it is `disabled` like any other.
 */

import React, { useReducer, useRef } from 'react';

export default function KeepFocusButton({ disabled = false, onClick, onBlur, className = '', type = 'button', ...rest }) {
  const ref = useRef(null);
  const [, refresh] = useReducer((count) => count + 1, 0);
  const isHeld = Boolean(disabled) && ref.current !== null && ref.current === document.activeElement;
  return (
    <button
      {...rest}
      ref={ref}
      type={type}
      className={`${className}${isHeld ? ' is-held' : ''}`}
      disabled={Boolean(disabled) && !isHeld}
      aria-disabled={isHeld || undefined}
      onClick={(event) => {
        if (disabled) {
          // A submit button would send its form.
          event.preventDefault();
          return;
        }
        onClick?.(event);
      }}
      onBlur={(event) => {
        if (isHeld) refresh();
        onBlur?.(event);
      }}
    />
  );
}
