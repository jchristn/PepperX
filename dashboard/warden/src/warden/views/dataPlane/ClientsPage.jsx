/**
 * Clients (W16.6), for system administrators: the copied PepperX `ClientsView` through the node routes Warden
 * forwards to system administrators unchanged (`GET /v1.0/admin/settings` for the listeners). The listeners are the
 * node's own; in a Warden stack nodes publish no port (D12), so the note says that clients connect to Warden's data
 * plane with a Warden credential instead. The REST snippets already point at Warden's data plane.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import ClientsView from '@views/ClientsView.jsx';
import { nodePage } from '../../components/DataPlane.jsx';
import NodeScopeNote from '../../components/NodeScopeNote.jsx';

export function WardenClientsView() {
  const { t } = useTranslation();
  return (
    <div className="page">
      <NodeScopeNote>{t('warden.nodePages.clientsNote')}</NodeScopeNote>
      <ClientsView />
    </div>
  );
}

export default nodePage(WardenClientsView);
