/** A link that saves an object under its own name (`utils/download.js`). Without a plain click it is an ordinary link. */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { downloadName, saveObject } from '@utils/download.js';
import { snapshotErrorText } from '@utils/snapshots.js';
import { DownloadIcon } from './Icons.jsx';

export default function DownloadLink({ url, objectKey, sizeBytes = 0, isEnvelope = false }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [busy, setBusy] = useState(false);
  const name = downloadName(objectKey, { isEnvelope });

  const save = async (event) => {
    if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    try {
      await saveObject(client, url, name, sizeBytes);
    } catch (caught) {
      notify(t('objects.downloadFailed', { message: snapshotErrorText(t, caught) }), 'danger');
    } finally {
      setBusy(false);
    }
  };

  return (
    <a className="button-secondary" href={url} download={name} target="_blank" rel="noreferrer" aria-busy={busy || undefined} onClick={(event) => void save(event)}>
      <DownloadIcon size={16} />
      {isEnvelope ? t('viewer.downloadEnvelope') : t('objects.downloadPayload')}
    </a>
  );
}
