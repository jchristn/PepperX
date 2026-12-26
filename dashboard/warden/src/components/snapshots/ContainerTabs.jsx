/**
 * The tabs of one container's pages: Objects (`/dashboard/data/containers/:container`) and Files (`.../files`, the same
 * data as folders). Snapshots have their own page in Warden. The node's copy has more tabs.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import SectionTabs from '../SectionTabs.jsx';
import { containerPath } from '@utils/containerPaths.js';

export default function ContainerTabs({ container }) {
  const { t } = useTranslation();
  if (!container) return null;
  const tabs = [
    { key: 'objects', to: containerPath(container), label: t('nav.objects'), end: true },
    { key: 'files', to: `${containerPath(container)}/files`, label: t('files.tab') },
  ];
  return <SectionTabs className="is-sub" label={t('snapshots.containerTabs', { container })} tabs={tabs} />;
}
