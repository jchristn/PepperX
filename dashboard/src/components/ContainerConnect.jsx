/**
 * How to connect to one container: its REST and S3 addresses, then SMB, NFS, and Redis, with the commands of the Connect
 * page for this container's own shares, exports, and database index. A container that is not shared says so and offers to
 * share it. Shown in the container's details, and in a dialog from its menu and from the Objects page.
 */

import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { Command } from '@components/ConnectParts.jsx';
import Modal from '@components/Modal.jsx';
import { ContainerUrls, useS3Base } from '@components/ObjectUrls.jsx';
import NfsConnectCard from '@components/files/NfsConnectCard.jsx';
import SmbConnectCard from '@components/smb/SmbConnectCard.jsx';
import { publicPortOf, restContainerUrl, s3ContainerUrl } from '@utils/objectUrls.js';

function hostOf(endpoint) {
  try {
    return new URL(endpoint).hostname || 'localhost';
  } catch {
    return 'localhost';
  }
}

export default function ContainerConnect({ container, respIndex = null }) {
  const { t } = useTranslation();
  const { client, endpoint } = useApp();
  const s3Base = useS3Base();
  const [state, setState] = useState({ settings: null, failed: false });
  const [protocol, setProtocol] = useState('SMB');

  useEffect(() => {
    if (!client?.serverSettings) return undefined;
    let isCurrent = true;
    client.serverSettings().then(
      (settings) => isCurrent && setState({ settings, failed: false }),
      () => isCurrent && setState({ settings: null, failed: true }),
    );
    return () => {
      isCurrent = false;
    };
  }, [client]);

  const { settings, failed } = state;
  const resp = settings?.Protocols?.find((entry) => entry.Name === 'RESP');
  const hasIndex = respIndex !== null && respIndex !== undefined;
  const tabs = ['SMB', 'NFS', 'Redis'];

  return (
    <div className="container-connect">
      <ContainerUrls restUrl={restContainerUrl(client, container)} s3Url={s3ContainerUrl(s3Base, container)} />
      <div className="tabs" role="tablist" aria-label={t('clients.howToConnect')}>
        {tabs.map((name) => (
          <button key={name} type="button" role="tab" aria-selected={protocol === name} className={`tab${protocol === name ? ' is-active' : ''}`} onClick={() => setProtocol(name)}>
            {name}
          </button>
        ))}
      </div>
      {!settings && !failed ? <p className="muted">{t('common.loading')}</p> : null}
      {(settings || failed) && protocol === 'SMB' ? <SmbConnectCard key={container} container={container} settings={settings} settingsFailed={failed} /> : null}
      {(settings || failed) && protocol === 'NFS' ? (
        <NfsConnectCard key={container} container={container} settings={settings} settingsFailed={failed} onUseSmb={() => setProtocol('SMB')} />
      ) : null}
      {(settings || failed) && protocol === 'Redis' ? (
        <div className="connect-embedded">
          {hasIndex ? (
            <Command label={t('clients.terminal')} value={`redis-cli -h ${hostOf(endpoint)} -p ${publicPortOf(resp) || 6379} -n ${respIndex}`} copyTitle={t('clients.copyCommand', { client: 'redis-cli' })} />
          ) : (
            <p>{t('clients.containerNoRedis')}</p>
          )}
        </div>
      ) : null}
      <p className="field-hint">
        <Link to="/node/clients">{t('clients.allClients')}</Link>
      </p>
    </div>
  );
}

/** The same in a dialog, for a container's menu and the Objects page. `container` is null when closed. */
export function ContainerConnectModal({ container, respIndex = null, onClose }) {
  const { t } = useTranslation();
  return (
    <Modal
      open={Boolean(container)}
      onClose={onClose}
      title={t('clients.howToConnect')}
      subtitle={container}
      size="large"
      footer={
        <button type="button" className="button-secondary" onClick={onClose}>
          {t('common.close')}
        </button>
      }
    >
      <ContainerConnect container={container} respIndex={respIndex} />
    </Modal>
  );
}
