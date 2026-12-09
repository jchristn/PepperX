/**
 * One object, three tabs: its value (the viewer for its type), its details (metadata, expiry, labels,
 * tags), and a command console bound to its key. Opened from the Objects view and from the top-keys
 * table.
 *
 * The empty key (D40) cannot be read over object routes, so its value tab and download are disabled and
 * the modal opens on the console, which sends `"Key": ""`. A binary key (D39) is addressed by its
 * `KeyBase64` everywhere.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import Modal from '../Modal.jsx';
import { CopyableId } from '../CopyButton.jsx';
import KeyLabel from '../KeyLabel.jsx';
import { emptyKeyGate, formatKeyRef, isEmptyKey, keyId, objectKeyOf } from '@utils/keys.js';
import { DownloadIcon } from '../Icons.jsx';
import { ObjectDetailBody } from '../ObjectModals.jsx';
import CommandConsole from './CommandConsole.jsx';
import ValueViewer from './ValueViewer.jsx';

const TABS = ['value', 'details', 'console'];

export default function ObjectValueModal({
  detail,
  container,
  initialTab = null,
  onClose,
  onDelete = null,
  onEditValue = null,
  onExpiryChanged = null,
  onChanged = null,
}) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [tab, setTab] = useState('value');
  const [loaded, setLoaded] = useState(null);
  const [revision, setRevision] = useState(0);

  // One stable reference per key, so the viewers do not re-read on every render for a binary key.
  const identity = keyId(objectKeyOf(detail));
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const objectKey = useMemo(() => objectKeyOf(detail), [identity]);
  const emptyKey = isEmptyKey(objectKey);

  useEffect(() => {
    setTab(emptyKey ? 'console' : initialTab ?? 'value');
    setLoaded(null);
  }, [identity, container, emptyKey, initialTab]);

  if (!detail) return null;

  const gate = emptyKeyGate(objectKey, t);
  // The empty key never shows the value tab, even on the render before the effect above moves it.
  const activeTab = emptyKey && tab === 'value' ? 'console' : tab;

  const structured = detail.ValueType && detail.ValueType !== 'String';

  return (
    <Modal
      open={Boolean(detail)}
      onClose={onClose}
      title={t('objects.detailTitle')}
      subtitle={
        formatKeyRef(objectKey).kind === 'text' ? <CopyableId value={detail.Key} /> : <KeyLabel item={objectKey} />
      }
      size="full"
      footer={
        <>
          {structured && onEditValue && loaded?.kind === 'envelope' ? (
            <button type="button" className="button-secondary" onClick={() => onEditValue(detail)}>
              {t('editor.editValue')}
            </button>
          ) : null}
          {emptyKey ? (
            <button type="button" className="button-secondary" {...gate}>
              <DownloadIcon size={16} />
              {structured ? t('viewer.downloadEnvelope') : t('objects.downloadPayload')}
            </button>
          ) : typeof client.downloadObject === 'function' ? (
            // Warden: a client that downloads with its own credentials gets a button; a plain link would answer 401.
            <button
              type="button"
              className="button-secondary"
              onClick={() => void client.downloadObject(container, objectKey).catch((caught) => notify(caught.message, 'danger'))}
            >
              <DownloadIcon size={16} />
              {structured ? t('viewer.downloadEnvelope') : t('objects.downloadPayload')}
            </button>
          ) : (
            <a className="button-secondary" href={client.objectUrl(container, objectKey)} target="_blank" rel="noreferrer">
              <DownloadIcon size={16} />
              {structured ? t('viewer.downloadEnvelope') : t('objects.downloadPayload')}
            </a>
          )}
          {onDelete ? (
            <button type="button" className="button-danger" onClick={() => onDelete(detail)} {...gate}>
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
            aria-selected={activeTab === name}
            aria-controls={`object-panel-${name}`}
            className={`tab${activeTab === name ? ' is-active' : ''}`}
            onClick={() => setTab(name)}
            {...(name === 'value' ? gate : {})}
          >
            {t(`viewer.tab.${name}`)}
          </button>
        ))}
      </div>

      <div className="tab-panel is-flush" role="tabpanel" id={`object-panel-${activeTab}`} aria-labelledby={`object-tab-${activeTab}`}>
        {activeTab === 'value' ? (
          <ValueViewer
            key={revision}
            container={container}
            objectKey={objectKey}
            valueType={detail.ValueType ?? null}
            onLoaded={setLoaded}
          />
        ) : null}
        {activeTab === 'details' ? <ObjectDetailBody detail={detail} container={container} onExpiryChanged={onExpiryChanged} /> : null}
        {activeTab === 'console' ? (
          <CommandConsole
            container={container}
            objectKey={objectKey}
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
