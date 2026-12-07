/**
 * Persistent Memory-mode banner (M16-02).
 *
 * A Memory-mode node keeps nothing across a restart and cannot join a cluster (D2, D14). That is the
 * single most important fact about such a node, so the shell states it on every page. It has no close
 * button on purpose: an operator who dismissed it once would later restart the node and lose the data.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { AlertIcon } from './Icons.jsx';

export default function ModeBanner() {
  const { t } = useTranslation();
  const { mode, serverInfo } = useApp();

  if (!serverInfo || mode !== 'Memory') return null;

  return (
    <div className="mode-banner" role="status" aria-live="polite">
      <AlertIcon size={16} />
      <strong>{t('mode.bannerTitle')}</strong>
      <span>{t('mode.bannerText')}</span>
    </div>
  );
}
