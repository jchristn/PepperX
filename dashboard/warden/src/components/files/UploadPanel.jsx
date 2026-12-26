/**
 * How an upload is going, docked at the bottom of the window so browsing goes on: how many files and bytes, which file,
 * and what failed and why. It stays after a failure until it is closed.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { rootedPath } from '@utils/files.js';

/** Failures listed; a folder that cannot be written may fail a thousand times for one reason. */
const FAILURES_SHOWN = 50;

export const UPLOAD_PANEL_ID = 'upload-progress';

export default function UploadPanel({ upload, onCancel, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!upload) return null;
  const path = rootedPath(upload.path);
  const progress = t('files.uploadProgress', { done: formatters.number(upload.done), total: formatters.number(upload.total), bytes: formatters.bytes(upload.bytes) });
  return (
    <section className="upload-panel" id={UPLOAD_PANEL_ID} tabIndex={-1} aria-label={t('files.uploadPanel')}>
      <header>
        <strong className="break-all">{t('files.uploadingTitle', { count: upload.total, path })}</strong>
        {upload.isDone ? (
          <button type="button" className="button-secondary button-small" onClick={onClose}>
            {t('common.close')}
          </button>
        ) : (
          <button type="button" className="button-secondary button-small" onClick={onCancel}>
            {t('common.cancel')}
          </button>
        )}
      </header>
      <progress className="file-progress" max={upload.total} value={upload.done} aria-label={t('files.uploadPanel')} />
      <p>{upload.isPreparing ? t('files.uploadPreparing') : progress}</p>
      {upload.current ? (
        <p className="mono muted break-all" dir="ltr">
          {upload.current}
        </p>
      ) : null}
      {upload.isStopped ? <p>{t('files.uploadCancelled', { done: formatters.number(upload.uploaded), total: formatters.number(upload.total) })}</p> : null}
      {upload.failed.length > 0 ? (
        <details open={upload.isDone || undefined}>
          <summary>{t('files.uploadFailed', { count: upload.failed.length })}</summary>
          <ul className="upload-failures">
            {upload.failed.slice(0, FAILURES_SHOWN).map((failure) => (
              <li key={failure.path}>
                <span className="mono break-all" dir="ltr">
                  {failure.path}
                </span>
                <span className="muted">{failure.message}</span>
              </li>
            ))}
            {upload.failed.length > FAILURES_SHOWN ? <li className="muted">{t('files.andMore', { count: upload.failed.length - FAILURES_SHOWN })}</li> : null}
          </ul>
        </details>
      ) : null}
    </section>
  );
}
