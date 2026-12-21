/**
 * Confirmation for actions that cannot be undone.
 *
 * `requireText` exists for container deletion, where the blast radius is every object inside: making
 * someone type the name turns a misclick into a deliberate act.
 *
 * `children` is rendered between the message and the typed confirmation, for facts that need more than a sentence.
 * `resetKey` empties the typed field when it changes (the dialog asks again about something worse), and
 * `describedBy` is the ID of a refusal shown inside, which then describes the confirming button.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import KeepFocusButton from './KeepFocusButton.jsx';
import Modal from './Modal.jsx';

export default function ConfirmModal({
  open,
  title,
  message,
  detail = null,
  confirmLabel,
  cancelLabel,
  danger = false,
  requireText = null,
  requireTextLabel = null,
  resetKey = null,
  describedBy = undefined,
  confirmDisabled = false,
  children = null,
  onConfirm,
  onCancel,
}) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (open) {
      setTyped('');
      setBusy(false);
    }
  }, [open]);

  // The dialog asks again: start over, on the field or on Cancel, never on the button that was just pressed.
  const fieldRef = useRef(null);
  const cancelRef = useRef(null);
  const askedKey = useRef(resetKey);
  useEffect(() => {
    if (askedKey.current === resetKey || busy) return;
    askedKey.current = resetKey;
    setTyped('');
    (fieldRef.current ?? cancelRef.current)?.focus();
  }, [resetKey, busy]);

  const satisfied = (!requireText || typed === requireText) && !confirmDisabled;

  const handleConfirm = async () => {
    if (!satisfied || busy) return;
    setBusy(true);
    try {
      await onConfirm?.();
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onCancel}
      title={title}
      size="small"
      closable={!busy}
      footer={
        <>
          <button ref={cancelRef} type="button" className="button-secondary" onClick={onCancel} disabled={busy}>
            {cancelLabel || t('common.cancel')}
          </button>
          <KeepFocusButton
            className={danger ? 'button-danger' : 'button-primary'}
            onClick={handleConfirm}
            disabled={!satisfied || busy}
            aria-describedby={describedBy}
          >
            {busy ? t('common.loading') : confirmLabel || t('common.confirm')}
          </KeepFocusButton>
        </>
      }
    >
      <p className="confirm-message">{message}</p>
      {detail ? <p className="confirm-detail">{detail}</p> : null}
      {children}

      {requireText ? (
        <div className="form-field">
          <label htmlFor="confirm-text" className="as-typed">{requireTextLabel || t('common.confirm')}</label>
          <input
            ref={fieldRef}
            id="confirm-text"
            type="text"
            value={typed}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => setTyped(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') void handleConfirm();
            }}
          />
        </div>
      ) : null}
    </Modal>
  );
}
