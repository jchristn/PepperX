/**
 * Node settings (W16.6, Q9), for system administrators: the copied PepperX `SettingsView` through the node routes
 * Warden forwards to system administrators unchanged (`GET` and `PUT /v1.0/admin/settings`, `/settings/cluster`, and `/settings/raw`,
 * `POST /v1.0/admin/restart`, the analytics settings and reset). It edits the PepperX node, not Warden: Warden's own
 * settings are on the Settings page. Theme and language are in the topbar, so the copied view's Appearance card is
 * left out here (PARITY.md). A node that serves NFS or SMB itself lets clients past Warden, so the page says so.
 */

import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import SettingsView from '@views/SettingsView.jsx';
import { nodePage } from '../../components/DataPlane.jsx';
import NodeScopeNote from '../../components/NodeScopeNote.jsx';
import { pathFor } from '../../navigation.js';

export function WardenNodeSettingsView() {
  const { t } = useTranslation();
  const { client } = useApp();
  const [bypassed, setBypassed] = useState(false);
  useEffect(() => {
    let isCurrent = true;
    client
      ?.serverSettings?.()
      .then((settings) => isCurrent && setBypassed(Boolean(settings?.Nfs?.Enabled || settings?.Smb?.Enabled)))
      .catch(() => {});
    return () => {
      isCurrent = false;
    };
  }, [client]);
  return (
    <div className="page">
      <NodeScopeNote>
        {t('warden.nodePages.settingsNote')} <Link to={pathFor('settings')}>{t('warden.nodePages.wardenSettingsLink')}</Link>
      </NodeScopeNote>
      {bypassed ? (
        <div className="banner banner-danger" role="alert">
          {t('warden.nodePages.filesBypassWarden')}
        </div>
      ) : null}
      <SettingsView />
    </div>
  );
}

export default nodePage(WardenNodeSettingsView);
