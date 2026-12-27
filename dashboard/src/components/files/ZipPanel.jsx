/**
 * How a zip download is going, docked at the bottom of the window so browsing goes on: the bytes so far, as the size is
 * not known before the end.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';

export default function ZipPanel({ zip, onCancel }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!zip) return null;
  return (
    <section className="upload-panel" aria-label={t('files.zipPanel')}>
      <header>
        <strong className="break-all">{t('files.zipTitle', { name: zip.name })}</strong>
        <button type="button" className="button-secondary button-small" onClick={onCancel}>
          {t('common.cancel')}
        </button>
      </header>
      <progress className="file-progress" aria-label={t('files.zipPanel')} />
      <p>{t('files.zipProgress', { bytes: formatters.bytes(zip.bytes) })}</p>
    </section>
  );
}
