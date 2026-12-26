/**
 * Delete files and folders (design/files/UX.md U12). A folder is counted first, so the dialog says what goes before it
 * asks; above a thousand entries it asks for the name to be typed. The server deletes (`POST .../fs/delete`); the dialog
 * shows how far it is and what could not be deleted, and can stop it. Closing the dialog while it deletes is off.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import FileName from '@components/files/FileName.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { TYPED_DELETE_ABOVE, countEntries, deleteFiles, entryId, isFolder, isTypeable, nameRef, rootedPath } from '@utils/files.js';
import { errorText } from '@utils/storage.js';

/** Names listed in the dialog; the rest are a number. */
const NAMES_SHOWN = 5;

/** Names that could not be deleted that are listed. */
const FAILURES_SHOWN = 50;

export default function DeleteFilesDialog({ client, container, folder, entries, versioned = false, onClose, onDeleted }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const hasFolder = entries.some(isFolder);
  const single = entries.length === 1 ? entries[0] : null;

  const [count, setCount] = useState(null);
  const [counting, setCounting] = useState(null);
  const [countError, setCountError] = useState(null);
  const [typed, setTyped] = useState('');
  const [progress, setProgress] = useState(null);
  const [ended, setEnded] = useState(null);
  const stop = useRef(null);

  useEffect(() => {
    const walk = new AbortController();
    countEntries(client, container, entries, { signal: walk.signal, onProgress: (so) => !walk.signal.aborted && setCounting(so) }).then(
      (result) => !walk.signal.aborted && setCount(result),
      (error) => !walk.signal.aborted && setCountError(error),
    );
    return () => walk.abort();
  }, [client, container, entries]);

  const total = count ? count.files + count.folders : 0;
  // A name with spaces at its ends, or not made of text, cannot be typed with confidence: the number is asked for then.
  const word = single && isTypeable(nameRef(single)) ? single.Name : String(total);
  const needsTyping = Boolean(count) && (count.isMore || total > TYPED_DELETE_ABOVE);
  const ready = Boolean(count) && (!needsTyping || typed === word) && !progress && !ended;

  const run = async () => {
    if (!ready) return;
    stop.current = new AbortController();
    setProgress({ done: 0 });
    const result = await deleteFiles(client, container, folder, entries, {
      signal: stop.current.signal,
      onProgress: (done) => setProgress((previous) => ({ ...previous, done })),
    });
    if (result.failed === 0 && !result.isStopped && !result.error) {
      await onDeleted(result.deleted);
      return;
    }
    setProgress(null);
    setEnded(result);
  };

  const close = () => {
    if (ended) void onDeleted(ended.deleted, true);
    else onClose();
  };

  const countText = (value) =>
    t('files.deleteCounted', {
      files: t('files.countFiles', { count: value.files }),
      folders: t('files.countFolders', { count: value.folders }),
      bytes: formatters.bytes(value.bytes),
    });

  const title = single ? (isFolder(single) ? t('files.deleteFolderTitle', { name: single.Name }) : t('files.deleteFileTitle', { name: single.Name })) : t('files.deleteManyTitle', { count: entries.length });

  return (
    <Modal
      open
      onClose={close}
      isBusy={Boolean(progress)}
      size="small"
      title={title}
      footer={
        ended ? (
          <button type="button" className="button-secondary" onClick={close}>
            {t('common.close')}
          </button>
        ) : progress ? (
          <button
            type="button"
            className="button-secondary"
            disabled={progress.isStopping}
            onClick={() => {
              setProgress((previous) => ({ ...previous, isStopping: true }));
              stop.current.abort();
            }}
          >
            {t('files.deleteStop')}
          </button>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={close}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-danger" onClick={() => void run()} disabled={!ready}>
              {t('common.delete')}
            </KeepFocusButton>
          </>
        )
      }
    >
      <ul className="delete-names">
        {entries.slice(0, NAMES_SHOWN).map((entry) => (
          <li key={entryId(entry)} className="mono" dir="ltr">
            /{folder.path.length > 0 ? `${rootedPath(folder.path).slice(1)}/` : ''}
            <FileName name={nameRef(entry)} />
          </li>
        ))}
        {entries.length > NAMES_SHOWN ? <li className="muted">{t('files.andMore', { count: entries.length - NAMES_SHOWN })}</li> : null}
      </ul>

      {hasFolder ? (
        <p role="status">
          {count ? (
            <strong>{count.isMore ? t('files.deleteCountedMore', { counted: countText(count) }) : countText(count)}</strong>
          ) : countError ? (
            t('files.deleteCountFailed', { message: errorText(t, countError) })
          ) : (
            <>
              {t('files.deleteCounting')} {counting ? countText(counting) : null}
            </>
          )}
        </p>
      ) : null}

      <p>{versioned ? t('files.deleteVersioned') : t('files.deleteText', { count: hasFolder ? 2 : entries.length })}</p>

      {needsTyping && !progress && !ended ? (
        <div className="form-field">
          <label htmlFor="delete-files-word" className="as-typed">
            {t('files.deleteTypeToConfirm', { name: word })}
          </label>
          <input
            id="delete-files-word"
            type="text"
            value={typed}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => setTyped(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') void run();
            }}
          />
        </div>
      ) : null}

      {progress ? (
        <div role="status">
          <progress className="file-progress" max={count.isMore ? undefined : total} value={count.isMore ? undefined : progress.done} aria-label={t('files.deleting')} />
          <p>{count.isMore ? t('files.deleteProgressMore', { done: formatters.number(progress.done) }) : t('files.deleteProgress', { done: formatters.number(progress.done), total: formatters.number(total) })}</p>
          <p className="muted">{t('files.deleteGoesOn')}</p>
        </div>
      ) : null}

      {ended ? (
        <div className={`banner ${ended.isStopped && ended.failed === 0 ? 'banner-warning' : 'banner-danger'}`} role="alert">
          <span className="break-all">
            {ended.isStopped ? `${t('files.deleteStoppedByYou')} ` : null}
            {ended.error ? `${t('files.deleteEndedEarly', { reason: errorText(t, ended.error) })} ` : null}
            {t('files.deleteDone', { count: ended.deleted })} {ended.failed > 0 ? t('files.deleteFailed', { count: ended.failed }) : null}
          </span>
        </div>
      ) : null}
      {ended?.failures.length > 0 ? (
        <ul className="upload-failures">
          {ended.failures.slice(0, FAILURES_SHOWN).map((failure) => (
            <li key={failure.PathBase64 ?? failure.Path}>
              <span className="mono break-all" dir="ltr">
                {rootedPath(failure.Path)}
              </span>
              <span className="muted">{errorText(t, { errorType: failure.Error, message: failure.Message })}</span>
            </li>
          ))}
          {ended.failed > Math.min(ended.failures.length, FAILURES_SHOWN) ? <li className="muted">{t('files.andMore', { count: ended.failed - Math.min(ended.failures.length, FAILURES_SHOWN) })}</li> : null}
        </ul>
      ) : null}
    </Modal>
  );
}
