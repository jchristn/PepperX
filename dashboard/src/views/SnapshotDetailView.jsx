/**
 * One snapshot (`/data/containers/:container/snapshots/:snapshot`, archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12): its record,
 * its objects (by prefix, with noncurrent versions and delete markers on request), one object as the snapshot holds it,
 * and the actions: compare with live, roll back, restore (everything, a prefix, or the selected keys), clone, delete.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useLiveContainers from '@hooks/useLiveContainers.js';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import EmptyState, { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import ActionMenu from '@components/ActionMenu.jsx';
import DownloadLink from '@components/DownloadLink.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import Modal from '@components/Modal.jsx';
import KeyLabel from '@components/KeyLabel.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { Badge } from '@components/Badges.jsx';
import { FilterActions } from '@components/FilterBar.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import { useValueTypeLabel } from '@components/DataTypePanels.jsx';
import ValueViewer from '@components/values/ValueViewer.jsx';
import ContainerTabs from '@components/snapshots/ContainerTabs.jsx';
import {
  CloneModal,
  RestoreSnapshotModal,
  RollbackModal,
  SnapshotKindLabel,
  SnapshotStateBadge,
  SnapshotsUnavailable,
} from '@components/snapshots/SnapshotDialogs.jsx';
import { CompareSnapshotModal } from '@components/snapshots/SnapshotChanges.jsx';
import useDeleteDetail from '@components/snapshots/useDeleteDetail.js';
import useDeleteQuestion from '@components/snapshots/useDeleteQuestion.js';
import { downloadName, saveObject } from '@utils/download.js';
import { emptyKeyGate, formatKeyRef, isBinaryKey, isEmptyKey, keyId, objectKeyOf } from '@utils/keys.js';
import { formatPageTitle } from '@utils/pageTitle.js';
import { containerStateOf, containerTabPath, isSnapshotBusy, isSnapshotsUnavailable, noLiveReasonKey, snapshotErrorText } from '@utils/snapshots.js';
import { MISSING_VALUE } from '../i18n/formatters.js';

const POLL_MS = 2000;

export default function SnapshotDetailView() {
  const { t } = useTranslation();
  const { container, snapshot: snapshotRef } = useParams();
  const navigate = useNavigate();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const typeLabel = useValueTypeLabel();

  const [snapshot, setSnapshot] = useState(null);
  const [error, setError] = useState(null);
  const [revision, setRevision] = useState(0);

  const [prefixDraft, setPrefixDraft] = useState('');
  const [prefix, setPrefix] = useState('');
  const [includeVersions, setIncludeVersions] = useState(false);
  const [pageSize, setPageSize] = useState(50);
  const [tokens, setTokens] = useState([null]);
  const [objects, setObjects] = useState(null);
  const [objectsLoading, setObjectsLoading] = useState(false);
  const [objectsError, setObjectsError] = useState(null);
  const [selected, setSelected] = useState(() => new Set());

  const [viewing, setViewing] = useState(null);
  const [compareOpen, setCompareOpen] = useState(false);
  const [rollbackOpen, setRollbackOpen] = useState(false);
  const [restore, setRestore] = useState(null);
  const [cloneOpen, setCloneOpen] = useState(false);
  const [deleteOpen, setDeleteOpen] = useState(false);

  const currentToken = tokens[tokens.length - 1];
  const ready = snapshot?.State === 'Ready';

  const loadSnapshot = useCallback(async () => {
    if (!client) return;
    setError(null);
    try {
      setSnapshot(await client.readSnapshot(container, snapshotRef));
    } catch (caught) {
      setError(caught);
    }
  }, [client, container, snapshotRef]);

  useEffect(() => {
    setSnapshot(null);
    void loadSnapshot();
  }, [loadSnapshot]);

  useEffect(() => {
    if (!isSnapshotBusy(snapshot)) return undefined;
    const timer = window.setInterval(() => void loadSnapshot(), POLL_MS);
    return () => window.clearInterval(timer);
  }, [snapshot, loadSnapshot]);

  const loadObjects = useCallback(async () => {
    if (!client || !ready) return;
    setObjectsLoading(true);
    setObjectsError(null);
    try {
      setObjects(
        await client.listSnapshotObjects(container, snapshotRef, {
          maxResults: pageSize,
          continuationToken: currentToken ?? undefined,
          prefix: prefix || undefined,
          includeVersions,
        }),
      );
    } catch (caught) {
      setObjectsError(caught);
    } finally {
      setObjectsLoading(false);
    }
  }, [client, ready, container, snapshotRef, pageSize, currentToken, prefix, includeVersions]);

  useEffect(() => {
    void loadObjects();
  }, [loadObjects]);

  const known = useLiveContainers([container], revision)(container);
  const containerState = containerStateOf(snapshot, known);
  const isDeleted = containerState === 'deleted';
  const noLiveKey = noLiveReasonKey(containerState);
  const describeDelete = useDeleteDetail();
  const askDelete = useDeleteQuestion();

  // The URL usually has the snapshot's ID, so its name comes with the record.
  const snapshotName = snapshot?.Name;
  useEffect(() => {
    if (snapshotName) document.title = formatPageTitle(t('snapshots.pageTitle', { name: snapshotName, container }));
  }, [snapshotName, container, t]);

  const resetPaging = () => {
    setTokens([null]);
    setSelected(new Set());
  };

  const rowId = (item) => `${keyId(objectKeyOf(item))}|${item.VersionId ?? ''}`;
  const items = useMemo(() => objects?.items ?? [], [objects]);
  // Only text keys can be named in a restore; a binary key or the empty key is restored with "everything" or a prefix.
  const restorable = (item) => !item.IsDeleteMarker && !item.NoncurrentSinceUtc && !isBinaryKey(objectKeyOf(item)) && !isEmptyKey(objectKeyOf(item));
  const selectedKeys = items.filter((item) => selected.has(rowId(item))).map((item) => item.Key);

  const objectLabel = (item) => formatKeyRef(objectKeyOf(item)).text;

  const download = async (item) => {
    const objectKey = objectKeyOf(item);
    const url = client.snapshotObjectUrl(container, snapshot.Id, objectKey, item.NoncurrentSinceUtc ? item.VersionId : undefined);
    try {
      await saveObject(client, url, downloadName(objectKey, { isEnvelope: isStructured(item) }), item.SizeBytes);
    } catch (caught) {
      notify(t('objects.downloadFailed', { message: snapshotErrorText(t, caught) }), 'danger');
    }
  };

  const submitDelete = async () => {
    try {
      await client.deleteSnapshot(container, snapshot.Id);
      notify(t('snapshots.deleted', { name: snapshot.Name }), 'success');
      setDeleteOpen(false);
      navigate(containerTabPath(container, 'snapshots'));
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  const breadcrumb = (
    <span>
      <Link to="/data/containers">{t('nav.containers')}</Link> / <Link to={containerTabPath(container, 'snapshots')}>{container}</Link>
    </span>
  );

  if (isSnapshotsUnavailable(error)) {
    return (
      <div className="page">
        <PageHeader breadcrumb={breadcrumb} title={t('snapshots.snapshotTitle', { name: snapshotRef })} />
        <ContainerTabs container={container} />
        <SnapshotsUnavailable error={error} />
      </div>
    );
  }

  if (error) {
    return (
      <div className="page">
        <PageHeader breadcrumb={breadcrumb} title={t('snapshots.snapshotTitle', { name: snapshotRef })} />
        <ContainerTabs container={container} />
        {error.status === 404 ? (
          <EmptyState
            title={t('snapshots.notFoundTitle')}
            message={t('snapshots.notFoundHint', { name: snapshotRef, container })}
            action={
              <Link className="button-secondary" to={containerTabPath(container, 'snapshots')}>
                {t('snapshots.backToList')}
              </Link>
            }
          />
        ) : (
          <ErrorBanner error={error} onRetry={() => void loadSnapshot()} />
        )}
      </div>
    );
  }

  if (!snapshot) {
    return (
      <div className="page">
        <PageHeader breadcrumb={breadcrumb} title={t('snapshots.snapshotTitle', { name: snapshotRef })} />
        <ContainerTabs container={container} />
        <LoadingState />
      </div>
    );
  }

  return (
    <div className="page">
      <PageHeader
        breadcrumb={breadcrumb}
        title={
          <>
            {t('snapshots.snapshotTitle', { name: snapshot.Name })}{' '}
            {noLiveKey ? <Badge tone="warning">{t(isDeleted ? 'snapshots.deletedBadge' : 'snapshots.earlierBadge')}</Badge> : null}
          </>
        }
        subtitle={snapshot.Description || t('snapshots.snapshotSubtitle', { container })}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={() => {
                setRevision((previous) => previous + 1);
                void Promise.all([loadSnapshot(), loadObjects()]);
              }}
            >
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            <button
              type="button"
              className="button-secondary"
              onClick={() => setCompareOpen(true)}
              disabled={!ready || Boolean(noLiveKey)}
              aria-describedby={noLiveKey ? 'snapshot-no-live' : undefined}
            >
              {t('snapshots.compare')}
            </button>
            <button type="button" className="button-secondary" onClick={() => setCloneOpen(true)} disabled={!ready}>
              {t('snapshots.clone')}
            </button>
            <button type="button" className="button-secondary" onClick={() => setRestore({ keys: null })} disabled={!ready}>
              {t('backups.restore')}
            </button>
            <button
              type="button"
              className="button-danger"
              onClick={() => setRollbackOpen(true)}
              disabled={!ready || Boolean(noLiveKey)}
              aria-describedby={noLiveKey ? 'snapshot-no-live' : undefined}
            >
              {t('snapshots.rollback')}
            </button>
          </>
        }
      />
      <ContainerTabs container={container} />

      {noLiveKey ? (
        <div className="banner banner-warning" role="note" id="snapshot-no-live">
          <span>{t(noLiveKey, { container })}</span>
        </div>
      ) : null}

      <Card
        title={t('snapshots.detailsTitle')}
        actions={
          <button type="button" className="button-danger" onClick={() => setDeleteOpen(true)} disabled={snapshot.State === 'Deleting'}>
            {t('common.delete')}
          </button>
        }
      >
        <dl className="detail-grid">
          <dt>{t('common.status')}</dt>
          <dd>
            <SnapshotStateBadge state={snapshot.State} />
          </dd>
          <dt>{t('snapshots.kindLabel')}</dt>
          <dd>
            <SnapshotKindLabel kind={snapshot.Kind} />
          </dd>
          <dt>ID</dt>
          <dd>
            <CopyableId value={snapshot.Id} />
          </dd>
          <dt>{t('snapshots.asOf')}</dt>
          <dd>{snapshot.AsOfUtc ? formatters.dateTime(snapshot.AsOfUtc) : MISSING_VALUE}</dd>
          <dt>{t('containers.objects')}</dt>
          <dd>{formatters.number(snapshot.ObjectCount)}</dd>
          <dt>{t('snapshots.versions')}</dt>
          <dd>{formatters.number(snapshot.VersionCount)}</dd>
          <dt>{t('containers.size')}</dt>
          <dd>{formatters.bytes(snapshot.TotalBytes)}</dd>
          <dt>{t('snapshots.exclusiveBytes')}</dt>
          <dd>
            {snapshot.ExclusiveBytes === null || snapshot.ExclusiveBytes === undefined ? t('snapshots.exclusiveBytesPending') : formatters.bytes(snapshot.ExclusiveBytes)}
            <div className="field-hint">{t('snapshots.exclusiveBytesHint')}</div>
          </dd>
          <dt>{t('snapshots.captureStall')}</dt>
          <dd>{formatters.duration(snapshot.CaptureStallMs)}</dd>
          <dt>{t('objects.created')}</dt>
          <dd>{formatters.dateTime(snapshot.CreatedUtc)}</dd>
          <dt>{t('backups.expires')}</dt>
          <dd>{snapshot.ExpiresUtc ? formatters.dateTime(snapshot.ExpiresUtc) : t('expiry.never')}</dd>
          {snapshot.ScheduleId ? (
            <>
              <dt>{t('snapshots.schedule')}</dt>
              <dd>
                <CopyableId value={snapshot.ScheduleId} />
              </dd>
            </>
          ) : null}
        </dl>
        {snapshot.Error ? <p className="field-error card-padded">{snapshot.Error}</p> : null}
      </Card>

      <Card
        title={t('snapshots.objectsTitle')}
        help={t('snapshots.objectsHelp')}
        actions={
          selectedKeys.length ? (
            <button type="button" className="button-primary" onClick={() => setRestore({ keys: selectedKeys })}>
              {t('snapshots.restoreSelected', { count: selectedKeys.length })}
            </button>
          ) : null
        }
      >
        {!ready ? (
          <EmptyState title={t('snapshots.notReadyTitle')} message={t('snapshots.notReadyHint')} />
        ) : (
          <>
            <div className="inline-filters">
              <label htmlFor="snapshot-objects-prefix">
                <span>{t('snapshots.prefix')}</span>
                <input
                  id="snapshot-objects-prefix"
                  type="text"
                  className="mono"
                  spellCheck={false}
                  value={prefixDraft}
                  onChange={(event) => setPrefixDraft(event.target.value)}
                  onKeyDown={(event) => {
                    if (event.key === 'Enter') {
                      setPrefix(prefixDraft);
                      resetPaging();
                    }
                  }}
                />
              </label>
              <label className="checkbox-row" htmlFor="snapshot-objects-versions">
                <input
                  id="snapshot-objects-versions"
                  type="checkbox"
                  checked={includeVersions}
                  onChange={(event) => {
                    setIncludeVersions(event.target.checked);
                    resetPaging();
                  }}
                />
                <span>{t('snapshots.includeVersions')}</span>
              </label>
              <label htmlFor="snapshot-objects-page-size">
                <span>{t('query.pageSize')}</span>
                <select
                  id="snapshot-objects-page-size"
                  value={pageSize}
                  onChange={(event) => {
                    setPageSize(Number(event.target.value));
                    resetPaging();
                  }}
                >
                  {[25, 50, 100, 250].map((size) => (
                    <option key={size} value={size}>
                      {size}
                    </option>
                  ))}
                </select>
              </label>
              <FilterActions
                disabled={objectsLoading}
                onApply={() => {
                  setPrefix(prefixDraft);
                  resetPaging();
                }}
                onClear={() => {
                  setPrefixDraft('');
                  setPrefix('');
                  setIncludeVersions(false);
                  resetPaging();
                }}
              />
            </div>
            <ErrorBanner error={objectsError} onRetry={() => void loadObjects()} />
            <DataTable
              columnsKey="snapshot-objects"
              columns={[
                { key: 'Key', label: t('objects.key'), required: true, render: (item) => <KeyLabel item={objectKeyOf(item)} className="mono link-text" /> },
                { key: 'ValueType', label: t('objects.valueType'), render: (item) => typeLabel(item.ValueType) },
                { key: 'SizeBytes', label: t('objects.size'), align: 'right', render: (item) => formatters.bytes(item.SizeBytes) },
                {
                  key: 'VersionId',
                  label: t('snapshots.version'),
                  defaultHidden: !includeVersions,
                  render: (item) => (
                    <>
                      <span className="mono">{item.VersionId && item.VersionId !== 'null' ? item.VersionId : MISSING_VALUE}</span>{' '}
                      {item.IsDeleteMarker ? <Badge tone="warning">{t('snapshots.deleteMarker')}</Badge> : null}
                      {!item.IsDeleteMarker && item.NoncurrentSinceUtc ? <Badge tone="neutral">{t('snapshots.noncurrent')}</Badge> : null}
                    </>
                  ),
                },
                { key: 'ContentType', label: t('objects.contentType'), defaultHidden: true, render: (item) => item.ContentType || <span className="muted">—</span> },
                {
                  key: 'CreatedUtc',
                  label: t('objects.created'),
                  render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span>,
                },
                {
                  key: 'ExpiresUtc',
                  label: t('backups.expires'),
                  render: (item) => (item.ExpiresUtc ? <span title={formatters.dateTime(item.ExpiresUtc)}>{formatters.relative(item.ExpiresUtc)}</span> : <span className="muted">{t('expiry.never')}</span>),
                },
                {
                  key: 'actions',
                  label: '',
                  style: { width: '48px' },
                  render: (item) => (
                    <ActionMenu
                      label={t('snapshots.actionsForObject', { name: objectLabel(item) })}
                      items={[
                        { key: 'view', label: t('common.view'), onClick: () => setViewing(item), disabled: item.IsDeleteMarker },
                        {
                          key: 'download',
                          label: isStructured(item) ? t('viewer.downloadEnvelope') : t('objects.downloadPayload'),
                          onClick: () => void download(item),
                          disabled: item.IsDeleteMarker,
                          ...emptyKeyGate(objectKeyOf(item), t),
                        },
                        { key: 'restore', label: t('snapshots.restoreKey'), onClick: () => setRestore({ keys: [item.Key] }), disabled: !restorable(item) },
                      ]}
                    />
                  ),
                },
              ]}
              items={items}
              loading={objectsLoading && !objects}
              emptyMessage={objectsError ? t('snapshots.objectsLoadFailed') : prefix ? t('snapshots.objectsEmptyPrefix', { prefix }) : t('snapshots.objectsEmpty')}
              rowId={rowId}
              rowLabel={objectLabel}
              onRowClick={(item) => (item.IsDeleteMarker ? null : setViewing(item))}
              selectable
              selected={selected}
              onSelectedChange={(next) => setSelected(new Set([...next].filter((id) => items.some((item) => rowId(item) === id && restorable(item)))))}
            />
            <div className="table-pagination">
              <span className="table-pagination-summary">{objects ? t('snapshots.objectsTotal', { count: objects.totalCount }) : null}</span>
              <div className="table-pagination-controls">
                <button
                  type="button"
                  className="button-secondary"
                  disabled={objectsLoading || tokens.length <= 1}
                  onClick={() => {
                    setTokens((previous) => previous.slice(0, -1));
                    setSelected(new Set());
                  }}
                >
                  {t('query.previous')}
                </button>
                <button
                  type="button"
                  className="button-secondary"
                  disabled={objectsLoading || !objects || objects.endOfResults || !objects.continuationToken}
                  onClick={() => {
                    setTokens((previous) => [...previous, objects.continuationToken]);
                    setSelected(new Set());
                  }}
                >
                  {t('query.next')}
                </button>
              </div>
            </div>
          </>
        )}
      </Card>

      <SnapshotObjectModal
        record={viewing}
        container={container}
        snapshot={snapshot}
        onClose={() => setViewing(null)}
        onRestore={restorable(viewing ?? {}) && viewing ? () => setRestore({ keys: [viewing.Key] }) : null}
      />
      <CompareSnapshotModal snapshot={compareOpen ? snapshot : null} container={container} onClose={() => setCompareOpen(false)} />
      <RollbackModal snapshot={rollbackOpen ? snapshot : null} container={container} onClose={() => setRollbackOpen(false)} />
      <RestoreSnapshotModal
        snapshot={restore ? snapshot : null}
        container={container}
        isDeleted={isDeleted}
        initialKeys={restore?.keys ?? null}
        onClose={() => setRestore(null)}
      />
      <CloneModal open={cloneOpen} container={container} snapshot={snapshot} onClose={() => setCloneOpen(false)} />
      <ConfirmModal
        open={deleteOpen}
        danger
        title={t('snapshots.deleteTitle')}
        message={askDelete(snapshot, containerState)}
        detail={describeDelete([snapshot])}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteOpen(false)}
      />
    </div>
  );
}

/** Whether an object is a hash, list, or other structured value, which is downloaded as JSON. */
function isStructured(item) {
  return Boolean(item.ValueType) && item.ValueType !== 'String';
}

const OBJECT_TABS = ['value', 'details'];

/** One object as the snapshot holds it: its value (read-only) and its record. */
function SnapshotObjectModal({ record, container, snapshot, onClose, onRestore }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const typeLabel = useValueTypeLabel();
  const [tab, setTab] = useState('value');

  const identity = record ? `${keyId(objectKeyOf(record))}|${record.VersionId ?? ''}` : '';
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const objectKey = useMemo(() => (record ? objectKeyOf(record) : null), [identity]);
  const versionId = record?.NoncurrentSinceUtc ? record.VersionId : undefined;
  const read = useCallback((options) => client.readSnapshotValue(container, snapshot.Id, objectKey, { ...options, versionId }), [client, container, snapshot, objectKey, versionId]);
  const emptyKey = objectKey !== null && isEmptyKey(objectKey);

  useEffect(() => {
    setTab(emptyKey ? 'details' : 'value');
  }, [identity, emptyKey]);

  if (!record) return null;
  const structured = isStructured(record);
  const activeTab = emptyKey ? 'details' : tab;

  return (
    <Modal
      open={Boolean(record)}
      onClose={onClose}
      title={t('snapshots.objectTitle', { name: snapshot.Name })}
      subtitle={formatKeyRef(objectKey).kind === 'text' ? <CopyableId value={record.Key} /> : <KeyLabel item={objectKey} />}
      size="full"
      footer={
        <>
          {onRestore ? (
            <button type="button" className="button-secondary" onClick={onRestore}>
              {t('snapshots.restoreKey')}
            </button>
          ) : null}
          {emptyKey ? null : (
            <DownloadLink url={client.snapshotObjectUrl(container, snapshot.Id, objectKey, versionId)} objectKey={objectKey} sizeBytes={record.SizeBytes} isEnvelope={structured} />
          )}
        </>
      }
    >
      <p className="field-hint">{t('snapshots.objectReadOnly', { asOf: snapshot.AsOfUtc ? formatters.dateTime(snapshot.AsOfUtc) : MISSING_VALUE })}</p>
      <div className="tabs is-flush" role="tablist">
        {OBJECT_TABS.map((name) => (
          <button
            key={name}
            type="button"
            role="tab"
            id={`snapshot-object-tab-${name}`}
            aria-selected={activeTab === name}
            aria-controls={`snapshot-object-panel-${name}`}
            className={`tab${activeTab === name ? ' is-active' : ''}`}
            onClick={() => setTab(name)}
            disabled={name === 'value' && emptyKey}
          >
            {t(`viewer.tab.${name}`)}
          </button>
        ))}
      </div>
      <div className="tab-panel is-flush" role="tabpanel" id={`snapshot-object-panel-${activeTab}`} aria-labelledby={`snapshot-object-tab-${activeTab}`}>
        {activeTab === 'value' ? <ValueViewer container={container} objectKey={objectKey} valueType={record.ValueType ?? null} read={read} /> : null}
        {activeTab === 'details' ? (
          <dl className="detail-grid">
            <dt>{t('objects.valueType')}</dt>
            <dd>{typeLabel(record.ValueType)}</dd>
            <dt>{t('objects.size')}</dt>
            <dd>{formatters.bytes(record.SizeBytes)}</dd>
            {structured ? (
              <>
                <dt>{t('snapshots.members')}</dt>
                <dd>{formatters.number(record.MemberCount)}</dd>
              </>
            ) : (
              <>
                <dt>{t('objects.contentType')}</dt>
                <dd>{record.ContentType || MISSING_VALUE}</dd>
              </>
            )}
            <dt>{t('snapshots.version')}</dt>
            <dd className="mono">{record.VersionId && record.VersionId !== 'null' ? record.VersionId : MISSING_VALUE}</dd>
            <dt>SHA-256</dt>
            <dd className="mono break-all">{record.Sha256 || MISSING_VALUE}</dd>
            <dt>{t('objects.created')}</dt>
            <dd>{formatters.dateTime(record.CreatedUtc)}</dd>
            <dt>{t('backups.expires')}</dt>
            <dd>{record.ExpiresUtc ? formatters.dateTime(record.ExpiresUtc) : t('expiry.never')}</dd>
            {record.NoncurrentSinceUtc ? (
              <>
                <dt>{t('snapshots.noncurrentSince')}</dt>
                <dd>{formatters.dateTime(record.NoncurrentSinceUtc)}</dd>
              </>
            ) : null}
            <dt>{t('snapshots.labels')}</dt>
            <dd>{record.Labels?.length ? record.Labels.join(', ') : MISSING_VALUE}</dd>
            <dt>{t('snapshots.tags')}</dt>
            <dd className="mono break-all">
              {record.Tags && Object.keys(record.Tags).length
                ? Object.entries(record.Tags)
                    .map(([name, value]) => `${name}=${value}`)
                    .join(', ')
                : MISSING_VALUE}
            </dd>
          </dl>
        ) : null}
      </div>
    </Modal>
  );
}
