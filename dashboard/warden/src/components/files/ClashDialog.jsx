/**
 * A name that is taken, during an upload or a move: what to do about it, once or for every other clash. Nothing is
 * replaced unless it is chosen here. `answer` gets `{ choice, forAll }`; `cancel` stops the whole operation.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import Modal from '@components/Modal.jsx';

export default function ClashDialog({ name, path, newName = '', others = 0, choices, cancelLabel = null, answer }) {
  const { t } = useTranslation();
  // Never the one that loses something.
  const [choice, setChoice] = useState(choices.find((entry) => entry !== 'replace'));
  const [forAll, setForAll] = useState(false);
  const labels = { replace: t('files.clashReplace'), keepBoth: t('files.clashKeepBoth', { newName }), skip: t('files.clashSkip') };

  return (
    <Modal
      open
      size="small"
      onClose={() => answer({ choice: 'cancel', forAll: false })}
      title={t('files.clashTitle', { name, path })}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={() => answer({ choice: 'cancel', forAll: false })}>
            {cancelLabel ?? t('files.clashStop')}
          </button>
          <button type="button" className={choice === 'replace' ? 'button-danger' : 'button-primary'} onClick={() => answer({ choice, forAll })}>
            {t('files.clashGoOn')}
          </button>
        </>
      }
    >
      <fieldset className="plain-fieldset">
        <legend className="visually-hidden">{t('files.clashChoices')}</legend>
        <div className="radio-stack">
          {choices.map((value) => (
            <label key={value} className="checkbox-row" htmlFor={`clash-${value}`}>
              <input id={`clash-${value}`} type="radio" name="clash" checked={choice === value} onChange={() => setChoice(value)} />
              <span className="break-all">{labels[value]}</span>
            </label>
          ))}
        </div>
      </fieldset>
      {others > 0 ? (
        <label className="checkbox-row" htmlFor="clash-all">
          <input id="clash-all" type="checkbox" checked={forAll} onChange={(event) => setForAll(event.target.checked)} />
          <span>{t('files.clashAll')}</span>
        </label>
      ) : null}
    </Modal>
  );
}
