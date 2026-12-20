/**
 * The cluster behind Warden (ST24.3), for system administrators: the copied PepperX `ClusterView` and `StorageNodeView`
 * through the admin routes that Warden forwards to them unchanged. Draining a storage node here moves its data. Draining
 * a controller, which stops client traffic, is on the Proxy page, and the note links there.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import ClusterView from '@views/ClusterView.jsx';
import StorageNodeView from '@views/StorageNodeView.jsx';
import { nodePage } from '../../components/DataPlane.jsx';
import NodeScopeNote from '../../components/NodeScopeNote.jsx';
import { pathFor } from '../../navigation.js';

function ClusterNote() {
  const { t } = useTranslation();
  return (
    <NodeScopeNote>
      {t('warden.nodePages.clusterNote')} <Link to={pathFor('proxy')}>{t('warden.nodePages.proxyLink')}</Link>
    </NodeScopeNote>
  );
}

export function WardenClusterView() {
  return (
    <div className="page">
      <ClusterNote />
      <ClusterView />
    </div>
  );
}

export function WardenStorageNodeView() {
  return (
    <div className="page">
      <ClusterNote />
      <StorageNodeView />
    </div>
  );
}

export const ClusterPage = nodePage(WardenClusterView);
export const StorageNodePage = nodePage(WardenStorageNodeView);
