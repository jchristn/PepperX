/** Where the keyboard focus goes: the Tab trap of a dialog, and buttons that turn off while they work. */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import ConfirmModal from '../ConfirmModal.jsx';
import KeepFocusButton from '../KeepFocusButton.jsx';
import Modal from '../Modal.jsx';

beforeEach(async () => {
  await i18n.changeLanguage('en');
});

afterEach(cleanup);

describe('Modal', () => {
  const radios = (checked) => ['none', 'all', 'some'].map((value) => <input key={value} type="radio" name="scope" aria-label={value} checked={value === checked} onChange={() => {}} />);
  const open = (checked) =>
    render(
      <>
        <button type="button">Behind</button>
        <Modal open onClose={() => {}} title="Publish">
          {radios(checked)}
        </Modal>
      </>,
    );

  it('keeps Tab inside when the last stop is a group of radio buttons whose last one is not checked', async () => {
    const user = userEvent.setup();
    open('none');
    act(() => screen.getByRole('radio', { name: 'none' }).focus());
    await user.tab();
    expect(screen.getByRole('button', { name: 'Close' })).toHaveFocus();
    await user.tab({ shift: true });
    expect(screen.getByRole('radio', { name: 'none' })).toHaveFocus();
  });

  it('keeps Tab inside when no radio button of the group is checked', async () => {
    const user = userEvent.setup();
    open(null);
    act(() => screen.getByRole('radio', { name: 'none' }).focus());
    await user.tab();
    expect(screen.getByRole('button', { name: 'Close' })).toHaveFocus();
  });
});

describe('KeepFocusButton', () => {
  it('stays focusable while it has the focus, ignores clicks, and is disabled once the focus has left', () => {
    const onClick = vi.fn();
    const view = (disabled) => (
      <>
        <KeepFocusButton disabled={disabled} onClick={onClick}>
          Save
        </KeepFocusButton>
        <button type="button">Other</button>
      </>
    );
    const { rerender } = render(view(false));
    const button = screen.getByRole('button', { name: 'Save' });
    act(() => button.focus());
    rerender(view(true));
    expect(button).toHaveFocus();
    expect(button).toHaveAttribute('aria-disabled', 'true');
    expect(button).not.toHaveAttribute('disabled');
    fireEvent.click(button);
    expect(onClick).not.toHaveBeenCalled();

    act(() => screen.getByRole('button', { name: 'Other' }).focus());
    expect(button).toBeDisabled();
    rerender(view(false));
    fireEvent.click(button);
    expect(onClick).toHaveBeenCalledTimes(1);
  });

  it('does not submit its form while it is off', async () => {
    const onSubmit = vi.fn((event) => event.preventDefault());
    const view = (disabled) => (
      <form onSubmit={onSubmit}>
        <KeepFocusButton type="submit" disabled={disabled}>
          Save
        </KeepFocusButton>
      </form>
    );
    const { rerender } = render(view(false));
    act(() => screen.getByRole('button').focus());
    rerender(view(true));
    fireEvent.click(screen.getByRole('button'));
    expect(onSubmit).not.toHaveBeenCalled();
  });
});

describe('ConfirmModal', () => {
  it('keeps the focus on the confirming button while it works and after a refusal, and runs once', async () => {
    const user = userEvent.setup();
    let finish;
    const onConfirm = vi.fn(() => new Promise((resolve) => { finish = resolve; }));
    render(<ConfirmModal open title="Drain" message="?" confirmLabel="Drain" onConfirm={onConfirm} onCancel={() => {}} />);
    const button = screen.getByRole('button', { name: 'Drain' });
    await user.click(button);
    expect(button).toHaveFocus();
    expect(button).toHaveAttribute('aria-disabled', 'true');
    await user.click(button);
    expect(onConfirm).toHaveBeenCalledTimes(1);
    await act(async () => finish());
    await waitFor(() => expect(button).not.toHaveAttribute('aria-disabled'));
    expect(button).toHaveFocus();
  });
});
