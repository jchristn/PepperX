/**
 * How to add storage nodes. It tells and does not do: the dashboard cannot start a process on another machine. A
 * deployment whose storage node runs inside the controller has to move out of it first, which takes other steps.
 */

import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { DISTRIBUTED_SETTINGS_ID } from '@components/DistributedStorageSettings.jsx';
import Modal from '@components/Modal.jsx';
import { orElse } from './loaders.js';

const GUIDE_URL = 'https://github.com/jchristn/PepperX/blob/main/docs/STORAGE.md';

export default function AddStorageNodesDialog({ open, shape, onClose }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [seeds, setSeeds] = useState([]);
  const isSingle = shape === 'SingleNode';

  useEffect(() => {
    if (!open || isSingle) return undefined;
    let active = true;
    void orElse(client.distributedSettings()).then((settings) => {
      if (active) setSeeds(settings?.seeds ?? []);
    });
    return () => {
      active = false;
    };
  }, [open, isSingle, client]);

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={t('cluster.add.title')}
      footer={
        <>
          <a className="link-text footer-link" href={GUIDE_URL} target="_blank" rel="noopener noreferrer">
            {t('cluster.add.guide')}
          </a>
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('common.close')}
          </button>
        </>
      }
    >
      {isSingle ? (
        <ol className="steps">
          {['singleStop', 'singleStart', 'singleSwitch', 'singleMore'].map((step) => (
            <li key={step}>{t(`cluster.add.${step}`)}</li>
          ))}
          <li>
            {t('cluster.add.singlePolicy')} <Link to="/storage/policies">{t('storage.overview.editDefault')}</Link>
          </li>
        </ol>
      ) : (
        <ol className="steps">
          <li>{t('cluster.add.start')}</li>
          <li>
            <p>{t('cluster.add.seeds')}</p>
            {seeds.length ? <p className="muted break-all">{t('cluster.add.currentSeeds', { seeds: formatters.list(seeds) })}</p> : null}
            <Link to={`/node/settings#${DISTRIBUTED_SETTINGS_ID}`}>{t('cluster.add.openSettings')}</Link>
          </li>
          <li>{t('cluster.add.appears')}</li>
          <li>
            {t('cluster.add.rebalance')} <Link to="/storage/rebalance">{t('cluster.add.openRebalance')}</Link>
          </li>
        </ol>
      )}
    </Modal>
  );
}
