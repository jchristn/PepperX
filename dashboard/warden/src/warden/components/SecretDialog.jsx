/**
 * The one-time secret dialog (W16.7, D10): a credential's secret is shown once, at creation or rotation, and is
 * redacted to its last four characters afterwards. Closing needs an explicit acknowledgement.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { CopyableId } from '@components/CopyButton.jsx';
import Modal from '@components/Modal.jsx';

export default function SecretDialog({ accessKey, secretKey, onClose }) {
  const { t } = useTranslation();
  const [acknowledged, setAcknowledged] = useState(false);

  return (
    <Modal
      open
      onClose={() => acknowledged && onClose()}
      title={t('warden.secret.title')}
      size="medium"
      footer={
        <button type="button" className="button-primary" disabled={!acknowledged} onClick={onClose}>
          {t('warden.common.done')}
        </button>
      }
    >
      <div className="stack">
        <p className="banner banner-warning" role="alert">
          {t('warden.secret.warning')}
        </p>
        <dl className="detail-grid">
          <dt>{t('warden.fields.accessKey')}</dt>
          <dd>
            <CopyableId value={accessKey} title={t('warden.secret.copyAccessKey')} />
          </dd>
          <dt>{t('warden.fields.secretKey')}</dt>
          <dd>
            <CopyableId value={secretKey} title={t('warden.secret.copySecret')} />
          </dd>
        </dl>
        <label className="checkbox-row">
          <input type="checkbox" checked={acknowledged} onChange={(event) => setAcknowledged(event.target.checked)} />
          <span>{t('warden.secret.acknowledge')}</span>
        </label>
      </div>
    </Modal>
  );
}
