/**
 * The note above a copied PepperX page that shows the node itself rather than a tenant (Clients, Node settings,
 * Capacity for system administrators): which node answered, in which mode, through which Warden data plane, and what
 * that means for the page. The node's identity comes from `GET /` through Warden (`serverInfo` in the data plane
 * context: `Name`, `Version`, `Mode`).
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { InfoIcon } from '@components/Icons.jsx';
import { useApp } from '@context/AppContext.jsx';

export default function NodeScopeNote({ children = null }) {
  const { t } = useTranslation();
  const { serverInfo, endpoint, mode } = useApp();
  const unknown = t('warden.common.unknown');
  return (
    <div className="banner banner-info warden-node-note" role="note">
      <InfoIcon size={16} />
      <span>
        <strong>
          {t('warden.nodePages.answeredBy', {
            name: serverInfo?.Name || unknown,
            version: serverInfo?.Version || unknown,
            mode: mode || unknown,
            url: endpoint || unknown,
          })}
        </strong>{' '}
        {children}
      </span>
    </div>
  );
}
