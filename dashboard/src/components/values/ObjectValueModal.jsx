/**
 * One object, three tabs: its value (the viewer for its type), its details (metadata, expiry, labels,
 * tags), and a command console bound to its key. Opened from the Objects view and from the top-keys
 * table.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import Modal from '../Modal.jsx';
import { CopyableId } from '../CopyButton.jsx';
import { DownloadIcon } from '../Icons.jsx';
import { ObjectDetailBody } from '../ObjectModals.jsx';
import CommandConsole from './CommandConsole.jsx';
import ValueViewer from './ValueViewer.jsx';

const TABS = ['value', 'details', 'console'];

export default function ObjectValueModal({
  detail,
  container,
  onClose,
  onDelete = null,
  onEditValue = null,
  onExpiryChanged = null,
  onChanged = null,
}) {
  const { t } = useTranslation();
  const { client } = useApp();
  const [tab, setTab] = useState('value');
  const [loaded, setLoaded] = useState(null);
  const [revision, setRevision] = useState(0);

  useEffect(() => {
    setTab('value');
    setLoaded(null);
  }, [detail?.Key, container]);

  if (!detail) return null;

  const structured = detail.ValueType && detail.ValueType !== 'String';

  return (
    <Modal
      open={Boolean(detail)}
      onClose={onClose}
      title={t('objects.detailTitle')}
      subtitle={<CopyableId value={detail.Key} />}
      size="large"
      footer={
        <>
          {structured && onEditValue && loaded?.kind === 'envelope' ? (
            <button type="button" className="button-secondary" onClick={() => onEditValue(detail)}>
              {t('editor.editValue')}
            </button>
          ) : null}
          <a className="button-secondary" href={client.objectUrl(container, detail.Key)} target="_blank" rel="noreferrer">
            <DownloadIcon size={16} />
            {structured ? t('viewer.downloadEnvelope') : t('objects.downloadPayload')}
          </a>
          {onDelete ? (
            <button type="button" className="button-danger" onClick={() => onDelete(detail)}>
              {t('common.delete')}
            </button>
          ) : null}
        </>
      }
    >
      <div className="tabs is-flush" role="tablist">
        {TABS.map((name) => (
          <button
            key={name}
            type="button"
            role="tab"
            id={`object-tab-${name}`}
            aria-selected={tab === name}
            aria-controls={`object-panel-${name}`}
            className={`tab${tab === name ? ' is-active' : ''}`}
            onClick={() => setTab(name)}
          >
            {t(`viewer.tab.${name}`)}
          </button>
        ))}
      </div>

      <div className="tab-panel is-flush" role="tabpanel" id={`object-panel-${tab}`} aria-labelledby={`object-tab-${tab}`}>
        {tab === 'value' ? (
          <ValueViewer
            key={revision}
            container={container}
            objectKey={detail.Key}
            valueType={detail.ValueType ?? null}
            onLoaded={setLoaded}
          />
        ) : null}
        {tab === 'details' ? <ObjectDetailBody detail={detail} container={container} onExpiryChanged={onExpiryChanged} /> : null}
        {tab === 'console' ? (
          <CommandConsole
            container={container}
            objectKey={detail.Key}
            onExecuted={() => {
              setRevision((value) => value + 1);
              onChanged?.();
            }}
          />
        ) : null}
      </div>
    </Modal>
  );
}
