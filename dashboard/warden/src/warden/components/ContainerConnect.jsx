/**
 * How to connect to one container through Warden: its REST and S3 addresses, then SMB and NFS, with the commands of the
 * Connect page for this container and the methods the tenant allows. Shown in the container's details, and in a dialog
 * from its menu and from the Objects page.
 */

import React, { useContext, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import Modal from '@components/Modal.jsx';
import { ContainerUrls, useS3Base } from '@components/ObjectUrls.jsx';
import { restContainerUrl, s3ContainerUrl } from '@utils/objectUrls.js';
import AuthContext from '../auth/AuthContext.jsx';
import { pathFor } from '../navigation.js';
import NfsConnect from './NfsConnect.jsx';
import SmbConnect from './SmbConnect.jsx';

export default function ContainerConnect({ container }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const auth = useContext(AuthContext);
  const s3Base = useS3Base();
  const [protocol, setProtocol] = useState('SMB');
  const tabs = ['SMB', 'NFS'];
  // Without a sign-in there is no tenant to ask about; the addresses still hold.
  const shared = auth ? { api: auth.api, tenantId: auth.tenantId, allows: auth.allows, initialContainer: container, embedded: true } : null;

  return (
    <div className="container-connect">
      <ContainerUrls restUrl={restContainerUrl(client, container)} s3Url={s3ContainerUrl(s3Base, container)} />
      <p className="field-hint">{t('objectUrls.restHintWarden')}</p>
      <div className="tabs" role="tablist" aria-label={t('warden.shares.howToConnect')}>
        {tabs.map((name) => (
          <button key={name} type="button" role="tab" aria-selected={protocol === name} className={`tab${protocol === name ? ' is-active' : ''}`} onClick={() => setProtocol(name)}>
            {name}
          </button>
        ))}
      </div>
      {shared && protocol === 'SMB' ? <SmbConnect key={container} {...shared} whoami={auth.whoami} /> : null}
      {shared && protocol === 'NFS' ? <NfsConnect key={container} {...shared} /> : null}
      <p className="field-hint">
        <Link to={`${pathFor('connect')}?container=${encodeURIComponent(container)}`}>{t('clients.allClients')}</Link>
      </p>
    </div>
  );
}

/** The same in a dialog, for a container's menu and the Objects page. `container` is null when closed. */
export function ContainerConnectModal({ container, onClose }) {
  const { t } = useTranslation();
  return (
    <Modal
      open={Boolean(container)}
      onClose={onClose}
      title={t('warden.shares.howToConnect')}
      subtitle={container}
      size="large"
      footer={
        <button type="button" className="button-secondary" onClick={onClose}>
          {t('common.close')}
        </button>
      }
    >
      <ContainerConnect container={container} />
    </Modal>
  );
}
