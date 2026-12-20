/**
 * Object editor (M16-06): create or replace a structured value from its envelope, the same JSON a read
 * returns. Problems are listed by JSON path before anything is sent (`$.Value[0].Score`), and a 400
 * from the server is shown with the path it names, so a malformed envelope never needs guesswork.
 *
 * Replacing is a whole-value write: the members in the editor become the value, as PUT /object does.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { VALUE_TYPES, envelopeForWrite, envelopeTemplate, serverIssuePath, validateEnvelope } from '@utils/valueTypes.js';
import Modal from '../Modal.jsx';
import { Field } from '../FilterBar.jsx';
import { formatKeyRef } from '@utils/keys.js';
import { useValueTypeLabel } from '../DataTypePanels.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';

/** Types the editor offers as templates; strings are uploaded as payloads instead. */
const EDITABLE_TYPES = VALUE_TYPES.filter((type) => type !== 'String');

export default function EnvelopeEditor({ open, container, objectKey = null, envelope = null, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const typeLabel = useValueTypeLabel();

  const replacing = objectKey !== null && objectKey !== undefined && envelope !== null;
  const [key, setKey] = useState('');
  const [type, setType] = useState('Hash');
  const [text, setText] = useState('');
  const [issues, setIssues] = useState([]);
  const [serverError, setServerError] = useState(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!open) return;
    // A binary key (D39) is shown in its quoted form; replacing writes to the key reference itself.
    setKey(objectKey === null || objectKey === undefined ? '' : formatKeyRef(objectKey).text);
    const start = envelope ? envelopeForWrite(envelope) : envelopeTemplate('Hash');
    setType(start?.Type ?? 'Hash');
    setText(JSON.stringify(start, null, 2));
    setIssues([]);
    setServerError(null);
  }, [open, objectKey, envelope]);

  const pickTemplate = (next) => {
    setType(next);
    setText(JSON.stringify(envelopeTemplate(next), null, 2));
    setIssues([]);
    setServerError(null);
  };

  const save = async () => {
    const found = validateEnvelope(text);
    setIssues(found);
    setServerError(null);
    if (found.length > 0 || !key.trim()) return;

    const target = replacing ? objectKey : key.trim();
    const shown = replacing ? key : key.trim();
    setBusy(true);
    try {
      const result = await client.writeEnvelope(container, target, text);
      notify(result?.Deleted ? t('editor.deleted', { key: shown }) : t('editor.saved', { key: shown }), 'success');
      onSaved?.(target, result);
    } catch (caught) {
      setServerError({ message: caught.message, path: serverIssuePath(caught.message) });
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={replacing ? t('editor.replaceTitle', { key }) : t('editor.createTitle', { container })}
      subtitle={t('editor.subtitle')}
      size="large"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <button type="button" className="button-secondary" onClick={() => setIssues(validateEnvelope(text))} disabled={busy}>
            {t('editor.validate')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={busy || !key.trim()}>
            {busy ? t('common.loading') : replacing ? t('editor.replace') : t('common.create')}
          </KeepFocusButton>
        </>
      }
    >
      <Field id="envelope-key" label={t('objects.key')}>
        <input
          id="envelope-key"
          type="text"
          value={key}
          spellCheck={false}
          disabled={replacing}
          onChange={(event) => setKey(event.target.value)}
        />
      </Field>

      {replacing ? null : (
        <Field id="envelope-type" label={t('objects.valueType')} hint={t('editor.templateHint')}>
          <select id="envelope-type" value={type} onChange={(event) => pickTemplate(event.target.value)}>
            {EDITABLE_TYPES.map((name) => (
              <option key={name} value={name}>
                {typeLabel(name)}
              </option>
            ))}
          </select>
        </Field>
      )}

      <Field id="envelope-text" label={t('editor.envelope')} hint={t('editor.envelopeHint')}>
        <textarea
          id="envelope-text"
          className="settings-raw-editor"
          rows={18}
          value={text}
          spellCheck={false}
          aria-invalid={issues.length > 0 || Boolean(serverError)}
          onChange={(event) => {
            setText(event.target.value);
            setIssues([]);
            setServerError(null);
          }}
        />
      </Field>

      {issues.length > 0 ? (
        <ul className="issue-list" role="alert">
          {issues.map((issue) => (
            <li key={`${issue.path}:${issue.code}`}>
              <code>{issue.path}</code> {t(`editor.issue.${issue.code}`, issue.params)}
            </li>
          ))}
        </ul>
      ) : null}
      {serverError ? (
        <ul className="issue-list" role="alert">
          <li>
            {serverError.path ? <code>{serverError.path}</code> : null} {serverError.message}
          </li>
        </ul>
      ) : null}
    </Modal>
  );
}
