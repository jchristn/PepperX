/**
 * One object as a snapshot holds it: its value (read-only, `ValueViewer`), its record, and a download. The value and
 * the download come from `GET /v1.0/containers/{c}/snapshots/{s}/object` through Warden with the session headers.
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { CopyableId } from '@components/CopyButton.jsx';
import { DownloadIcon } from '@components/Icons.jsx';
import KeyLabel from '@components/KeyLabel.jsx';
import Modal from '@components/Modal.jsx';
import ValueViewer from '@components/values/ValueViewer.jsx';
import { formatKeyRef, isEmptyKey, keyId, objectKeyOf } from '@utils/keys.js';
import { MISSING_VALUE } from '../../../i18n/formatters.js';

const TABS = ['value', 'details'];

/** Whether an object row's value can be read: not a delete marker, and not the empty key (no route addresses it). */
export function isReadable(item) {
  return Boolean(item) && !item.IsDeleteMarker && !isEmptyKey(objectKeyOf(item));
}

/** The version to ask for: a noncurrent version by its ID, the snapshot's current one without. */
export function versionOf(item) {
  return item?.NoncurrentSinceUtc ? item.VersionId : undefined;
}

export default function SnapshotObjectModal({ item, snapshot, onClose }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [tab, setTab] = useState('value');
  const [metadata, setMetadata] = useState(null);
  const [metadataError, setMetadataError] = useState(null);
  const [downloading, setDownloading] = useState(false);
  const tabRefs = useRef({});

  const identity = item ? `${keyId(objectKeyOf(item))}|${item.VersionId ?? ''}` : '';
  // The key keeps its identity across renders, or the viewer would read the value again on each.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const objectKey = useMemo(() => (item ? objectKeyOf(item) : null), [identity]);
  const versionId = versionOf(item);
  const container = snapshot?.ContainerName;
  const id = snapshot?.Id;
  const read = useCallback((options) => client.readSnapshotValue(container, id, objectKey, { ...options, versionId }), [client, container, id, objectKey, versionId]);

  useEffect(() => setTab('value'), [identity]);

  useEffect(() => {
    setMetadata(null);
    setMetadataError(null);
    if (objectKey === null) return undefined;
    let alive = true;
    client
      .readSnapshotObjectMetadata(container, id, objectKey, { versionId })
      .then((record) => alive && setMetadata(record))
      .catch((caught) => alive && setMetadataError(caught.message));
    return () => {
      alive = false;
    };
  }, [client, container, id, objectKey, versionId]);

  if (!item) return null;
  const structured = item.ValueType && item.ValueType !== 'String';

  const download = async () => {
    setDownloading(true);
    try {
      await client.downloadSnapshotObject(container, id, objectKey, { versionId });
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setDownloading(false);
    }
  };

  const moveTab = (event) => {
    if (event.key !== 'ArrowRight' && event.key !== 'ArrowLeft') return;
    event.preventDefault();
    const next = TABS[(TABS.indexOf(tab) + 1) % TABS.length];
    setTab(next);
    tabRefs.current[next]?.focus();
  };

  return (
    <Modal
      open
      onClose={onClose}
      title={t('warden.snapshots.objectTitle', { name: snapshot.Name || snapshot.Id })}
      subtitle={formatKeyRef(objectKey).kind === 'text' ? <CopyableId value={item.Key} /> : <KeyLabel item={objectKey} />}
      size="full"
      footer={
        <button type="button" className="button-secondary" onClick={() => void download()} disabled={downloading}>
          <DownloadIcon size={16} />
          {structured ? t('viewer.downloadEnvelope') : t('objects.downloadPayload')}
        </button>
      }
    >
      <p className="field-hint">{t('warden.snapshots.objectReadOnly', { asOf: snapshot.AsOfUtc ? formatters.dateTime(snapshot.AsOfUtc) : MISSING_VALUE })}</p>
      <div className="tabs is-flush" role="tablist" aria-label={t('warden.snapshots.objectTitle', { name: snapshot.Name || snapshot.Id })}>
        {TABS.map((name) => (
          <button
            key={name}
            ref={(element) => {
              tabRefs.current[name] = element;
            }}
            type="button"
            role="tab"
            id={`snapshot-object-tab-${name}`}
            aria-selected={tab === name}
            aria-controls={`snapshot-object-panel-${name}`}
            tabIndex={tab === name ? 0 : -1}
            className={`tab${tab === name ? ' is-active' : ''}`}
            onClick={() => setTab(name)}
            onKeyDown={moveTab}
          >
            {t(`viewer.tab.${name}`)}
          </button>
        ))}
      </div>
      <div className="tab-panel is-flush" role="tabpanel" id={`snapshot-object-panel-${tab}`} aria-labelledby={`snapshot-object-tab-${tab}`}>
        {tab === 'value' ? <ValueViewer container={container} objectKey={objectKey} valueType={item.ValueType ?? null} read={read} /> : null}
        {tab === 'details' && metadataError ? (
          <p className="field-error" role="alert">
            {metadataError}
          </p>
        ) : null}
        {tab === 'details' && !metadata && !metadataError ? <p className="muted">{t('common.loading')}</p> : null}
        {tab === 'details' && metadata ? (
          <dl className="detail-grid">
            <dt>{t('warden.snapshots.valueType')}</dt>
            <dd>{metadata.ValueType ?? MISSING_VALUE}</dd>
            <dt>{t('containers.size')}</dt>
            <dd>{formatters.bytes(metadata.SizeBytes)}</dd>
            <dt>{t('warden.snapshots.contentType')}</dt>
            <dd>{metadata.ContentType || MISSING_VALUE}</dd>
            <dt>{t('warden.snapshots.etag')}</dt>
            <dd className="mono break-all">{metadata.Etag || MISSING_VALUE}</dd>
            <dt>{t('warden.snapshots.sha256')}</dt>
            <dd className="mono break-all">{metadata.Sha256 || MISSING_VALUE}</dd>
            <dt>{t('warden.snapshots.version')}</dt>
            <dd className="mono">{metadata.VersionId ?? MISSING_VALUE}</dd>
            <dt>{t('warden.snapshots.labels')}</dt>
            <dd>{metadata.Labels?.length ? metadata.Labels.join(', ') : MISSING_VALUE}</dd>
            <dt>{t('warden.snapshots.tags')}</dt>
            <dd className="break-all">
              {metadata.Tags && Object.keys(metadata.Tags).length
                ? Object.entries(metadata.Tags)
                    .map(([name, value]) => `${name}=${value}`)
                    .join(', ')
                : MISSING_VALUE}
            </dd>
            <dt>{t('objects.created')}</dt>
            <dd>{formatters.dateTime(metadata.CreatedUtc)}</dd>
            <dt>{t('warden.snapshots.expires')}</dt>
            <dd>{metadata.ExpiresUtc ? formatters.dateTime(metadata.ExpiresUtc) : t('expiry.never')}</dd>
          </dl>
        ) : null}
      </div>
    </Modal>
  );
}
