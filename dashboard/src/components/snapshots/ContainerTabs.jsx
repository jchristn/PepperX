/**
 * The tabs of one container's pages: Objects (`/data/containers/:c`), Files (`.../files`, the same data as folders), Snapshots (`.../snapshots`, and every snapshot
 * page under it), Lineage (`.../lineage`), and Renamed keys (`.../key-renames`, design/files/UX.md U13), which is shown
 * only when the 0.7.0 upgrade renamed keys in this container. Links, one URL each, like the section tabs above them.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import SectionTabs from '../SectionTabs.jsx';
import { containerTabPath } from '@utils/snapshots.js';
import { containerHasKeyRenames, containerKeyRenamesPath } from '@utils/keyRenames.js';

export default function ContainerTabs({ container, showKeyRenames = false }) {
  const { t } = useTranslation();
  const { client, mode, serverInfo } = useApp();
  const [hasRenames, setHasRenames] = useState(false);

  // A Memory controller starts empty and has nothing to rename, so it is not asked; nor is a controller whose mode is
  // not known yet.
  const known = Boolean(serverInfo);
  useEffect(() => {
    let isCurrent = true;
    setHasRenames(false);
    if (!client || !container || !known || mode === 'Memory') return undefined;
    containerHasKeyRenames(client, container).then((value) => {
      if (isCurrent) setHasRenames(value);
    });
    return () => {
      isCurrent = false;
    };
  }, [client, container, known, mode]);

  if (!container) return null;
  const tabs = [
    { key: 'objects', to: containerTabPath(container), label: t('nav.objects'), end: true },
    { key: 'files', to: containerTabPath(container, 'files'), label: t('files.tab') },
    { key: 'snapshots', to: containerTabPath(container, 'snapshots'), label: t('snapshots.tab') },
    { key: 'lineage', to: containerTabPath(container, 'lineage'), label: t('snapshots.lineageTab') },
  ];
  // The Renamed keys page itself keeps its tab while the answer is on its way.
  if (hasRenames || showKeyRenames) tabs.push({ key: 'key-renames', to: containerKeyRenamesPath(container), label: t('nav.filesKeyRenames') });
  return <SectionTabs className="is-sub" label={t('snapshots.containerTabs', { container })} tabs={tabs} />;
}
