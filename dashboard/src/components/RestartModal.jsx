/**
 * Restart confirmation (M16-09). A Durable node keeps everything across a restart, so a plain
 * confirmation is enough. A Memory-mode node discards every key (D14): the modal reads the live key
 * count and bytes, states exactly what will be lost, and needs `restart` typed before it sends
 * `?confirmDataLoss=true`.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import ConfirmModal from './ConfirmModal.jsx';

/** The word a Memory-mode restart needs typed. Not translated: it is what the operator must type. */
export const RESTART_WORD = 'restart';

export default function RestartModal({ open, onClose }) {
  const { t } = useTranslation();
  const { client, mode, notify } = useApp();
  const formatters = useFormatters();
  const [discard, setDiscard] = useState(null);

  const memory = mode === 'Memory';

  useEffect(() => {
    if (!open || !memory || !client) return undefined;
    let cancelled = false;
    setDiscard(null);
    const read = () =>
      client
        .memoryStats()
        .then((report) => !cancelled && setDiscard({ keys: report?.Keys ?? 0, bytes: report?.UsedBytes ?? 0 }))
        .catch(() => !cancelled && setDiscard({ keys: null, bytes: null }));
    void read();
    // Keep the counts live while the modal is open: writes may still be arriving.
    const timer = window.setInterval(read, 3000);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [open, memory, client]);

  const restart = async () => {
    try {
      await client.restartServer({ confirmDataLoss: memory });
      notify(t('settings.restarting'), 'info');
    } catch (caught) {
      // The node may drop the connection mid-response as it exits; that is success, not failure.
      if (!caught.isNetworkError) notify(caught.message, 'danger');
      else notify(t('settings.restarting'), 'info');
    }
    onClose();
  };

  const memoryMessage =
    discard && discard.keys !== null
      ? t('restart.memoryDiscard', { keys: formatters.number(discard.keys), bytes: formatters.bytes(discard.bytes) })
      : t('restart.memoryDiscardUnknown');

  return (
    <ConfirmModal
      open={open}
      danger
      title={t('settings.restart')}
      message={memory ? memoryMessage : t('settings.restartConfirm')}
      detail={memory ? t('restart.memoryDetail') : null}
      requireText={memory ? RESTART_WORD : null}
      requireTextLabel={memory ? t('restart.typeToConfirm', { word: RESTART_WORD }) : null}
      confirmLabel={memory ? t('restart.discardAndRestart') : t('settings.restart')}
      onConfirm={restart}
      onCancel={onClose}
    />
  );
}
