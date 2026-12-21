/**
 * The tabs of one container's pages: Objects (`/data/containers/:c`), Snapshots (`.../snapshots`, and every snapshot
 * page under it), and Lineage (`.../lineage`). Links, one URL each, like the section tabs above them.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import SectionTabs from '../SectionTabs.jsx';
import { containerTabPath } from '@utils/snapshots.js';

export default function ContainerTabs({ container }) {
  const { t } = useTranslation();
  if (!container) return null;
  const tabs = [
    { key: 'objects', to: containerTabPath(container), label: t('nav.objects'), end: true },
    { key: 'snapshots', to: containerTabPath(container, 'snapshots'), label: t('snapshots.tab') },
    { key: 'lineage', to: containerTabPath(container, 'lineage'), label: t('snapshots.lineageTab') },
  ];
  return <SectionTabs className="is-sub" label={t('snapshots.containerTabs', { container })} tabs={tabs} />;
}
