/**
 * The copy control: the async clipboard path on secure origins, the textarea fallback on insecure ones
 * (plain http to a host other than 127.0.0.1, where `navigator.clipboard` does not exist), and the button's
 * icon-only, green-check behavior.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import i18n from '../../i18n/index.js';
import CopyButton, { CopyableId, copyToClipboard, legacyCopy } from '../CopyButton.jsx';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

const clipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
const secureDescriptor = Object.getOwnPropertyDescriptor(window, 'isSecureContext');

function setClipboard(value) {
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value });
}

function setSecure(value) {
  Object.defineProperty(window, 'isSecureContext', { configurable: true, value });
}

beforeEach(async () => {
  await i18n.changeLanguage('en');
  document.execCommand = vi.fn(() => true);
});

afterEach(() => {
  if (clipboardDescriptor) Object.defineProperty(navigator, 'clipboard', clipboardDescriptor);
  else delete navigator.clipboard;
  if (secureDescriptor) Object.defineProperty(window, 'isSecureContext', secureDescriptor);
  else delete window.isSecureContext;
  delete document.execCommand;
  vi.useRealTimers();
});

describe('copyToClipboard on a secure origin', () => {
  it('uses navigator.clipboard and skips the fallback', async () => {
    const writeText = vi.fn(() => Promise.resolve());
    setClipboard({ writeText });
    setSecure(true);

    await expect(copyToClipboard('tenant-123')).resolves.toBe(true);
    expect(writeText).toHaveBeenCalledWith('tenant-123');
    expect(document.execCommand).not.toHaveBeenCalled();
  });

  it('falls back to the textarea when the async API refuses', async () => {
    setClipboard({ writeText: vi.fn(() => Promise.reject(new Error('denied'))) });
    setSecure(true);

    await expect(copyToClipboard('abc')).resolves.toBe(true);
    expect(document.execCommand).toHaveBeenCalledWith('copy');
  });
});

describe('copyToClipboard on an insecure origin', () => {
  it('runs the fallback synchronously, before the promise settles, when navigator.clipboard is missing', () => {
    setClipboard(undefined);
    setSecure(false);
    let copiedText = null;
    document.execCommand = vi.fn(() => {
      const scratch = document.querySelector('textarea');
      copiedText = scratch.value.slice(scratch.selectionStart, scratch.selectionEnd);
      return true;
    });

    const pending = copyToClipboard('http-only-id');
    // Still inside the click: execCommand has already run.
    expect(document.execCommand).toHaveBeenCalledWith('copy');
    expect(copiedText).toBe('http-only-id');
    expect(document.querySelector('textarea')).toBeNull();
    return expect(pending).resolves.toBe(true);
  });

  it('does not call navigator.clipboard when the context is not secure', async () => {
    const writeText = vi.fn(() => Promise.resolve());
    setClipboard({ writeText });
    setSecure(false);

    await expect(copyToClipboard('x')).resolves.toBe(true);
    expect(writeText).not.toHaveBeenCalled();
    expect(document.execCommand).toHaveBeenCalledWith('copy');
  });

  it('resolves false when execCommand fails', async () => {
    setClipboard(undefined);
    document.execCommand = vi.fn(() => {
      throw new Error('blocked');
    });
    await expect(copyToClipboard('x')).resolves.toBe(false);
  });
});

describe('legacyCopy', () => {
  it('puts the textarea inside the focused dialog and restores focus afterwards', () => {
    const dialog = document.createElement('div');
    dialog.setAttribute('role', 'dialog');
    dialog.setAttribute('aria-modal', 'true');
    const button = document.createElement('button');
    dialog.appendChild(button);
    document.body.appendChild(dialog);
    button.focus();

    let parent = null;
    document.execCommand = vi.fn(() => {
      parent = document.querySelector('textarea').parentElement;
      return true;
    });

    expect(legacyCopy('in-modal')).toBe(true);
    expect(parent).toBe(dialog);
    expect(document.activeElement).toBe(button);
    expect(dialog.querySelector('textarea')).toBeNull();
    dialog.remove();
  });

  it('selects the whole value with setSelectionRange (iOS) and uses the body without a dialog', () => {
    const spy = vi.spyOn(HTMLTextAreaElement.prototype, 'setSelectionRange');
    let parent = null;
    document.execCommand = vi.fn(() => {
      parent = document.querySelector('textarea').parentElement;
      return true;
    });

    expect(legacyCopy('0123456789')).toBe(true);
    expect(spy).toHaveBeenCalledWith(0, 10);
    expect(parent).toBe(document.body);
    spy.mockRestore();
  });

  it('restores an existing text selection', () => {
    const paragraph = document.createElement('p');
    paragraph.textContent = 'keep me selected';
    document.body.appendChild(paragraph);
    const range = document.createRange();
    range.selectNodeContents(paragraph);
    const selection = document.getSelection();
    selection.removeAllRanges();
    selection.addRange(range);

    legacyCopy('other');
    expect(document.getSelection().toString()).toBe('keep me selected');
    paragraph.remove();
  });
});

describe('CopyButton', () => {
  it('is icon only, with an accessible name, and shows the copied state after a click', async () => {
    vi.useFakeTimers();
    setClipboard(undefined);
    render(<CopyButton value="abc" />);

    const button = screen.getByRole('button', { name: 'Copy' });
    expect(button).toHaveAttribute('title', 'Copy');
    expect(button.textContent).toBe('');
    expect(button.querySelector('svg')).not.toBeNull();

    await act(async () => {
      fireEvent.click(button);
    });
    expect(button).toHaveClass('is-copied');
    expect(button).toHaveAccessibleName('Copied');

    await act(async () => {
      vi.advanceTimersByTime(2000);
    });
    expect(button).not.toHaveClass('is-copied');
  });

  it('does not trigger a clickable parent', async () => {
    setClipboard(undefined);
    const onRow = vi.fn();
    render(
      <div onClick={onRow} onKeyDown={onRow} role="presentation">
        <CopyButton value="abc" />
      </div>,
    );
    const button = screen.getByRole('button');
    await act(async () => {
      fireEvent.click(button);
      fireEvent.keyDown(button, { key: 'Enter' });
    });
    expect(onRow).not.toHaveBeenCalled();
  });
});

describe('CopyableId', () => {
  it('renders the value in code with a copy button, and "-" when empty', () => {
    const { container, rerender } = render(<CopyableId value="11111111-2222-3333-4444-555555555555" truncate={8} />);
    expect(container.querySelector('code')).toHaveAttribute('title', '11111111-2222-3333-4444-555555555555');
    expect(screen.getByRole('button', { name: 'Copy' })).toBeInTheDocument();

    rerender(<CopyableId value="" />);
    expect(container.textContent).toBe('-');
  });
});

describe('copied color', () => {
  it('is the success token, which both themes define', () => {
    // Vitest stubs CSS imports, so the stylesheets are read from disk (tests run from the dashboard root).
    const components = readFileSync(resolve(process.cwd(), 'src/styles/components.css'), 'utf8');
    const tokens = readFileSync(resolve(process.cwd(), 'src/index.css'), 'utf8');
    expect(components).toMatch(/\.copy-button\.is-copied,[^{]*\{\s*color: var\(--color-success\);/);
    const darkAt = tokens.indexOf("[data-theme='dark']");
    expect(darkAt).toBeGreaterThan(0);
    expect(tokens.slice(0, darkAt)).toMatch(/--color-success: #[0-9a-f]{6};/i);
    expect(tokens.slice(darkAt)).toMatch(/--color-success: #[0-9a-f]{6};/i);
  });
});
