/**
 * The dialogs of the Snapshots page (SN13): take a snapshot, a snapshot's detail with its objects, rollback, restore,
 * clone (from a snapshot or from the container now), and a snapshot schedule. Each calls the data plane client
 * (`WardenDataClient`, `api/dataPlaneClient.js`) and reports the node's or Warden's refusal in the dialog.
 *
 * A snapshot whose container the tenant has since deleted stays readable (Warden records its owner), so its detail,
 * objects, restore into another container, and clone work; rollback does not (there is no container to roll back), and
 * restore asks for a target container.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { formatKeyRef, keyId, objectKeyOf } from '@utils/keys.js';
import { MISSING_VALUE } from '../../../i18n/formatters.js';
import { pathFor } from '../../navigation.js';

/** How often a clone still copying is re-read. */
export const CLONE_POLL_MS = 2000;

/** Objects per page in a snapshot's object browser. */
export const OBJECT_PAGE_SIZE = 50;

/** Keys one restore call accepts (the node's limit). */
export const RESTORE_KEY_LIMIT = 1000;

/** Snapshot and schedule names: 1 to 128 letters, digits, `.`, `_`, `-` (the node's rule). */
export const NAME_PATTERN = /^[A-Za-z0-9._-]{1,128}$/;

/** Badge tone for a snapshot state (`Capturing`, `Ready`, `Failed`, `Deleting`). */
export function snapshotTone(state) {
  if (state === 'Ready') return 'success';
  if (state === 'Failed') return 'danger';
  if (state === 'Deleting') return 'warning';
  return 'info';
}

/** Badge tone for a clone state (`Copying`, `Ready`, `Failed`). */
export function cloneTone(state) {
  if (state === 'Ready') return 'success';
  if (state === 'Failed') return 'danger';
  return 'info';
}

/**
 * Whether the snapshot's container is gone: the tenant's container list is known (`liveNames`, a Set) and does not
 * hold its name. Unknown (null) counts as present, so nothing is refused on a guess.
 */
export function containerGone(snapshot, liveNames) {
  return Boolean(snapshot && liveNames && !liveNames.has(snapshot.ContainerName));
}

/** The keys typed one per line, trimmed, blanks dropped, duplicates removed. */
export function parseKeys(text) {
  return [...new Set(String(text || '').split(/\r?\n/).map((line) => line.trim()).filter((line) => line.length > 0))];
}

/** The ISO 8601 instant of a `datetime-local` value (read as local time), or null. */
export function localToIso(value) {
  if (!value) return null;
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? null : date.toISOString();
}

export function SnapshotStateBadge({ state }) {
  const { t } = useTranslation();
  return <Badge tone={snapshotTone(state)}>{t(`warden.snapshots.state.${state}`, { defaultValue: state })}</Badge>;
}

export function KindLabel({ kind }) {
  const { t } = useTranslation();
  return <>{t(`warden.snapshots.kind.${kind}`, { defaultValue: kind })}</>;
}

/** Take a snapshot of a container: name, description, and an expiry (never, after days, or at an instant). */
export function CreateSnapshotModal({ open, container, onClose, onCreated }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [expiry, setExpiry] = useState('never');
  const [days, setDays] = useState('');
  const [at, setAt] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);

  useEffect(() => {
    if (!open) return;
    setName('');
    setDescription('');
    setExpiry('never');
    setDays('');
    setAt('');
    setError(null);
  }, [open]);

  const submit = async () => {
    const trimmed = name.trim();
    if (trimmed && !NAME_PATTERN.test(trimmed)) {
      setError(t('warden.snapshots.nameInvalid'));
      return;
    }
    const options = { name: trimmed || undefined, description: description.trim() || undefined };
    if (expiry === 'days') {
      if (!Number.isInteger(Number(days)) || Number(days) < 1 || days === '') {
        setError(t('warden.snapshots.retentionInvalid'));
        return;
      }
      options.retentionDays = Number(days);
    } else if (expiry === 'at') {
      const iso = localToIso(at);
      if (!iso || new Date(iso).getTime() <= Date.now()) {
        setError(t('warden.snapshots.expiresInvalid'));
        return;
      }
      options.expiresUtc = iso;
    }
    setBusy(true);
    setError(null);
    try {
      const snapshot = await client.createSnapshot(container, options);
      notify(t('warden.snapshots.created', { name: snapshot?.Name || snapshot?.Id || '' }), 'success');
      await onCreated?.(snapshot);
      onClose();
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={t('warden.snapshots.createTitle', { container })}
      subtitle={t('warden.snapshots.createHint')}
      size="medium"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy}>
            {busy ? t('warden.snapshots.creating') : t('warden.snapshots.create')}
          </KeepFocusButton>
        </>
      }
    >
      <Field id="snapshot-name" label={t('common.name')} hint={t('warden.snapshots.nameHint')}>
        <input id="snapshot-name" type="text" value={name} onChange={(event) => setName(event.target.value)} />
      </Field>
      <Field id="snapshot-description" label={t('warden.snapshots.description')}>
        <input id="snapshot-description" type="text" value={description} onChange={(event) => setDescription(event.target.value)} />
      </Field>
      <Field id="snapshot-expiry" label={t('warden.snapshots.expiry')} hint={t('warden.snapshots.expiryHint')}>
        <select id="snapshot-expiry" value={expiry} onChange={(event) => setExpiry(event.target.value)}>
          <option value="never">{t('warden.snapshots.expiryNever')}</option>
          <option value="days">{t('warden.snapshots.expiryDays')}</option>
          <option value="at">{t('warden.snapshots.expiryAt')}</option>
        </select>
      </Field>
      {expiry === 'days' ? (
        <Field id="snapshot-retention" label={t('warden.snapshots.retentionDays')}>
          <input id="snapshot-retention" type="number" min="1" step="1" value={days} onChange={(event) => setDays(event.target.value)} />
        </Field>
      ) : null}
      {expiry === 'at' ? (
        <Field id="snapshot-expires" label={t('warden.snapshots.expiresAt')}>
          <input id="snapshot-expires" type="datetime-local" value={at} onChange={(event) => setAt(event.target.value)} />
        </Field>
      ) : null}
      {error ? (
        <p className="field-error" role="alert">
          {error}
        </p>
      ) : null}
    </Modal>
  );
}

/** One snapshot: its record, and its objects by prefix and page, with an object's record on click. */
export function SnapshotDetailModal({ snapshot, gone, permissions, onClose, onRollback, onRestore, onClone, onDelete }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { client } = useApp();
  const [record, setRecord] = useState(snapshot);
  const [prefix, setPrefix] = useState('');
  const [appliedPrefix, setAppliedPrefix] = useState('');
  const [includeVersions, setIncludeVersions] = useState(false);
  const [tokens, setTokens] = useState([null]);
  const [objects, setObjects] = useState(null);
  const [objectsLoading, setObjectsLoading] = useState(false);
  const [objectsError, setObjectsError] = useState(null);
  const [selected, setSelected] = useState(null);
  const [metadata, setMetadata] = useState(null);
  const [metadataError, setMetadataError] = useState(null);

  const id = snapshot?.Id;
  const containerName = snapshot?.ContainerName;
  const currentToken = tokens[tokens.length - 1];

  useEffect(() => {
    setRecord(snapshot);
    setPrefix('');
    setAppliedPrefix('');
    setIncludeVersions(false);
    setTokens([null]);
    setObjects(null);
    setSelected(null);
    setMetadata(null);
    if (!snapshot) return undefined;
    let alive = true;
    client
      .readSnapshotById(snapshot.Id)
      .then((fresh) => alive && fresh && setRecord(fresh))
      .catch(() => undefined);
    return () => {
      alive = false;
    };
  }, [snapshot, client]);

  useEffect(() => {
    if (!id || record?.State !== 'Ready') return undefined;
    let alive = true;
    setObjectsLoading(true);
    setObjectsError(null);
    client
      .listSnapshotObjects(containerName, id, { maxResults: OBJECT_PAGE_SIZE, continuationToken: currentToken ?? undefined, prefix: appliedPrefix || undefined, includeVersions })
      .then((page) => alive && setObjects(page))
      .catch((caught) => alive && setObjectsError(caught))
      .finally(() => alive && setObjectsLoading(false));
    return () => {
      alive = false;
    };
  }, [client, id, containerName, record?.State, currentToken, appliedPrefix, includeVersions]);

  const openObject = async (item) => {
    setSelected(item);
    setMetadata(null);
    setMetadataError(null);
    try {
      setMetadata(await client.readSnapshotObjectMetadata(containerName, id, objectKeyOf(item), { versionId: includeVersions ? item.VersionId : undefined }));
    } catch (caught) {
      setMetadataError(caught.message);
    }
  };

  if (!snapshot || !record) return null;
  const ready = record.State === 'Ready';

  return (
    <Modal
      open={Boolean(snapshot)}
      onClose={onClose}
      title={record.Name || record.Id}
      subtitle={<CopyableId value={record.Id} />}
      size="large"
      footer={
        <>
          {permissions.delete ? (
            <button type="button" className="button-danger" onClick={() => onDelete(record)}>
              {t('common.delete')}
            </button>
          ) : null}
          {permissions.admin ? (
            <button type="button" className="button-secondary" onClick={() => onRollback(record)} disabled={!ready || gone} title={gone ? t('warden.snapshots.rollbackGone') : undefined}>
              {t('warden.snapshots.rollback')}
            </button>
          ) : null}
          {permissions.admin ? (
            <button type="button" className="button-secondary" onClick={() => onRestore(record)} disabled={!ready}>
              {t('warden.snapshots.restore')}
            </button>
          ) : null}
          {permissions.clone ? (
            <button type="button" className="button-primary" onClick={() => onClone(record)} disabled={!ready}>
              {t('warden.snapshots.clone')}
            </button>
          ) : null}
        </>
      }
    >
      {gone ? <p className="field-hint">{t('warden.snapshots.goneDetail', { container: record.ContainerName })}</p> : null}
      <dl className="detail-grid">
        <dt>{t('common.status')}</dt>
        <dd>
          <SnapshotStateBadge state={record.State} />
        </dd>
        <dt>{t('search.container')}</dt>
        <dd>
          {record.ContainerName}
          {gone ? (
            <>
              {' '}
              <Badge tone="warning">{t('warden.snapshots.containerDeleted')}</Badge>
            </>
          ) : null}
        </dd>
        <dt>{t('warden.snapshots.kindLabel')}</dt>
        <dd>
          <KindLabel kind={record.Kind} />
        </dd>
        <dt>{t('warden.snapshots.description')}</dt>
        <dd>{record.Description || MISSING_VALUE}</dd>
        <dt>{t('warden.snapshots.asOf')}</dt>
        <dd>{record.AsOfUtc ? formatters.dateTime(record.AsOfUtc) : MISSING_VALUE}</dd>
        <dt>{t('containers.objects')}</dt>
        <dd>{formatters.number(record.ObjectCount)}</dd>
        <dt>{t('warden.snapshots.versions')}</dt>
        <dd>{formatters.number(record.VersionCount)}</dd>
        <dt>{t('containers.size')}</dt>
        <dd>{formatters.bytes(record.TotalBytes)}</dd>
        <dt>{t('warden.snapshots.exclusiveBytes')}</dt>
        <dd title={t('warden.snapshots.exclusiveHelp')}>
          {record.ExclusiveBytes === null || record.ExclusiveBytes === undefined ? MISSING_VALUE : formatters.bytes(record.ExclusiveBytes)}
          {record.ExclusiveBytesUtc ? <span className="muted">{` · ${formatters.relative(record.ExclusiveBytesUtc)}`}</span> : null}
        </dd>
        <dt>{t('warden.snapshots.captureStall')}</dt>
        <dd>{formatters.duration(record.CaptureStallMs)}</dd>
        <dt>{t('objects.created')}</dt>
        <dd>{formatters.dateTime(record.CreatedUtc)}</dd>
        <dt>{t('warden.snapshots.expires')}</dt>
        <dd>{record.ExpiresUtc ? formatters.dateTime(record.ExpiresUtc) : t('expiry.never')}</dd>
      </dl>
      {record.Error ? <p className="field-error">{record.Error}</p> : null}

      <h3 className="detail-heading">{t('warden.snapshots.objectsTitle')}</h3>
      {!ready ? (
        <p className="muted">{t('warden.snapshots.objectsNotReady')}</p>
      ) : (
        <>
          <div className="inline-filters">
            <label htmlFor="snapshot-objects-prefix">
              <span>{t('warden.snapshots.prefix')}</span>
              <input
                id="snapshot-objects-prefix"
                type="text"
                value={prefix}
                onChange={(event) => setPrefix(event.target.value)}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') {
                    setAppliedPrefix(prefix);
                    setTokens([null]);
                  }
                }}
              />
            </label>
            <button
              type="button"
              className="button-secondary"
              onClick={() => {
                setAppliedPrefix(prefix);
                setTokens([null]);
              }}
            >
              {t('warden.snapshots.applyPrefix')}
            </button>
            <label className="checkbox-row" htmlFor="snapshot-objects-versions">
              <input
                id="snapshot-objects-versions"
                type="checkbox"
                checked={includeVersions}
                onChange={(event) => {
                  setIncludeVersions(event.target.checked);
                  setTokens([null]);
                }}
              />
              <span>{t('warden.snapshots.includeVersions')}</span>
            </label>
          </div>
          {objectsError ? (
            <p className="field-error" role="alert">
              {objectsError.message}
            </p>
          ) : null}
          <DataTable
            columnsKey="warden-snapshot-objects"
            columns={[
              { key: 'Key', label: t('warden.snapshots.key'), render: (item) => <span className="mono break-all">{formatKeyRef(item).text}</span> },
              { key: 'ValueType', label: t('warden.snapshots.valueType'), render: (item) => item.ValueType ?? MISSING_VALUE },
              { key: 'SizeBytes', label: t('containers.size'), align: 'right', render: (item) => formatters.bytes(item.SizeBytes) },
              {
                key: 'VersionId',
                label: t('warden.snapshots.version'),
                defaultHidden: !includeVersions,
                render: (item) => (item.IsDeleteMarker ? <Badge tone="warning">{t('warden.snapshots.deleteMarker')}</Badge> : <span className="mono">{item.VersionId ?? MISSING_VALUE}</span>),
              },
              { key: 'CreatedUtc', label: t('objects.created'), render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span> },
            ]}
            items={objects?.items ?? []}
            loading={objectsLoading && !objects}
            emptyMessage={t('warden.snapshots.objectsEmpty')}
            rowId={(item) => `${keyId(objectKeyOf(item))}|${item.VersionId ?? ''}`}
            onRowClick={(item) => void openObject(item)}
          />
          <div className="table-pagination">
            <span className="table-pagination-summary">{t('warden.snapshots.objectsTotal', { count: objects?.totalCount ?? 0 })}</span>
            <div className="table-pagination-controls">
              <button type="button" className="button-secondary" disabled={objectsLoading || tokens.length <= 1} onClick={() => setTokens((previous) => previous.slice(0, -1))}>
                {t('query.previous')}
              </button>
              <button
                type="button"
                className="button-secondary"
                disabled={objectsLoading || !objects || objects.endOfResults || !objects.continuationToken}
                onClick={() => setTokens((previous) => [...previous, objects.continuationToken])}
              >
                {t('query.next')}
              </button>
            </div>
          </div>
          {selected ? (
            <div className="snapshot-object-metadata">
              <h3 className="detail-heading">{t('warden.snapshots.metadataTitle', { key: formatKeyRef(selected).text })}</h3>
              {metadataError ? <p className="field-error">{metadataError}</p> : null}
              {metadata ? (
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
              ) : metadataError ? null : (
                <p className="muted">{t('common.loading')}</p>
              )}
            </div>
          ) : null}
        </>
      )}
    </Modal>
  );
}

/**
 * Roll a container back to a snapshot: typed confirmation (the container's name), and a safety snapshot of the
 * container first (on by default) so the rollback can itself be undone.
 */
export function RollbackModal({ snapshot, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [preserve, setPreserve] = useState(true);
  const [safetyName, setSafetyName] = useState('');
  const [error, setError] = useState(null);

  useEffect(() => {
    setPreserve(true);
    setSafetyName('');
    setError(null);
  }, [snapshot]);

  if (!snapshot) return null;

  const confirm = async () => {
    const trimmed = safetyName.trim();
    if (preserve && trimmed && !NAME_PATTERN.test(trimmed)) {
      setError(t('warden.snapshots.nameInvalid'));
      return;
    }
    setError(null);
    try {
      const result = await client.rollbackSnapshot(snapshot.ContainerName, snapshot.Id, { preserveCurrent: preserve, safetySnapshotName: preserve ? trimmed || undefined : undefined });
      notify(
        t('warden.snapshots.rolledBack', {
          container: snapshot.ContainerName,
          restored: result?.KeysRestored ?? 0,
          deleted: result?.KeysDeleted ?? 0,
          unchanged: result?.KeysUnchanged ?? 0,
        }) + (result?.SafetySnapshotName ? ` ${t('warden.snapshots.safetyTaken', { name: result.SafetySnapshotName })}` : ''),
        result?.Failed > 0 ? 'warning' : 'success',
      );
      onDone?.(result);
      onClose();
    } catch (caught) {
      setError(caught.message);
    }
  };

  return (
    <ConfirmModal
      open={Boolean(snapshot)}
      danger
      title={t('warden.snapshots.rollbackTitle', { name: snapshot.Name || snapshot.Id })}
      message={t('warden.snapshots.rollbackConfirm', { container: snapshot.ContainerName, name: snapshot.Name || snapshot.Id })}
      detail={t('warden.snapshots.rollbackDetail')}
      confirmLabel={t('warden.snapshots.rollback')}
      requireText={snapshot.ContainerName}
      requireTextLabel={t('warden.snapshots.rollbackType', { container: snapshot.ContainerName })}
      onConfirm={confirm}
      onCancel={onClose}
    >
      <Field id="rollback-preserve" label={t('warden.snapshots.preserve')} hint={t('warden.snapshots.preserveHint')}>
        <label className="checkbox-row" htmlFor="rollback-preserve-input">
          <input id="rollback-preserve-input" type="checkbox" checked={preserve} onChange={(event) => setPreserve(event.target.checked)} />
          <span>{t('warden.snapshots.preserveLabel')}</span>
        </label>
      </Field>
      {preserve ? (
        <Field id="rollback-safety-name" label={t('warden.snapshots.safetyName')} hint={t('warden.snapshots.safetyNameHint')}>
          <input id="rollback-safety-name" type="text" value={safetyName} onChange={(event) => setSafetyName(event.target.value)} />
        </Field>
      ) : null}
      {error ? (
        <p className="field-error" role="alert">
          {error}
        </p>
      ) : null}
    </ConfirmModal>
  );
}

/**
 * Restore some or all of a snapshot's objects: everything, listed keys, or a prefix; into the container itself or a
 * target container (created in the tenant when missing; required when the source container is gone); overwriting
 * keys that exist or not.
 */
export function RestoreModal({ snapshot, gone, containers, onClose, onRestored }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [scope, setScope] = useState('all');
  const [keysText, setKeysText] = useState('');
  const [prefix, setPrefix] = useState('');
  const [target, setTarget] = useState('');
  const [overwrite, setOverwrite] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [result, setResult] = useState(null);

  useEffect(() => {
    setScope('all');
    setKeysText('');
    setPrefix('');
    setTarget('');
    setOverwrite(true);
    setError(null);
    setResult(null);
  }, [snapshot]);

  if (!snapshot) return null;

  const keys = parseKeys(keysText);
  const targetName = target.trim();
  const blocked = (gone && !targetName) || (scope === 'keys' && keys.length === 0) || (scope === 'prefix' && !prefix);

  const submit = async () => {
    if (scope === 'keys' && keys.length > RESTORE_KEY_LIMIT) {
      setError(t('warden.snapshots.tooManyKeys', { limit: RESTORE_KEY_LIMIT }));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const summary = await client.restoreSnapshot(snapshot.ContainerName, snapshot.Id, {
        keys: scope === 'keys' ? keys : undefined,
        prefix: scope === 'prefix' ? prefix : undefined,
        targetContainer: targetName || undefined,
        overwrite,
      });
      setResult(summary);
      notify(t('warden.snapshots.restored', { count: summary?.KeysRestored ?? 0, container: summary?.TargetContainer || targetName || snapshot.ContainerName }), summary?.Failed > 0 ? 'warning' : 'success');
      onRestored?.(summary);
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={Boolean(snapshot)}
      onClose={onClose}
      title={t('warden.snapshots.restoreTitle', { name: snapshot.Name || snapshot.Id })}
      subtitle={t('warden.snapshots.restoreHint')}
      size="medium"
      footer={
        result ? (
          <button type="button" className="button-primary" onClick={onClose}>
            {t('common.close')}
          </button>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy || blocked}>
              {busy ? t('warden.snapshots.restoring') : t('warden.snapshots.restore')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {result ? (
        <>
          <h3 className="detail-heading">{t('warden.snapshots.resultTitle')}</h3>
          <dl className="detail-grid">
            <dt>{t('warden.snapshots.target')}</dt>
            <dd>{result.TargetContainer || MISSING_VALUE}</dd>
            <dt>{t('warden.snapshots.keysRestored')}</dt>
            <dd>{formatters.number(result.KeysRestored)}</dd>
            <dt>{t('warden.snapshots.bytesRestored')}</dt>
            <dd>{formatters.bytes(result.BytesRestored)}</dd>
            <dt>{t('warden.snapshots.notFound')}</dt>
            <dd>{formatters.number(result.NotFound)}</dd>
            <dt>{t('warden.snapshots.skipped')}</dt>
            <dd>{formatters.number(result.Skipped)}</dd>
            <dt>{t('warden.snapshots.expiredSkipped')}</dt>
            <dd>{formatters.number(result.ExpiredSkipped)}</dd>
            <dt>{t('warden.snapshots.failedKeys')}</dt>
            <dd className={result.Failed > 0 ? 'text-danger' : ''}>{formatters.number(result.Failed)}</dd>
            <dt>{t('requests.duration')}</dt>
            <dd>{formatters.duration(result.DurationMs)}</dd>
          </dl>
          {result.Warnings?.length ? (
            <ul className="issue-list">
              {result.Warnings.map((warning) => (
                <li key={warning}>{warning}</li>
              ))}
            </ul>
          ) : null}
        </>
      ) : (
        <>
          {gone ? <p className="field-hint">{t('warden.snapshots.restoreGone', { container: snapshot.ContainerName })}</p> : null}
          <Field id="restore-scope" label={t('warden.snapshots.restoreScope')}>
            <select id="restore-scope" value={scope} onChange={(event) => setScope(event.target.value)}>
              <option value="all">{t('warden.snapshots.restoreAll')}</option>
              <option value="keys">{t('warden.snapshots.restoreKeys')}</option>
              <option value="prefix">{t('warden.snapshots.restorePrefix')}</option>
            </select>
          </Field>
          {scope === 'keys' ? (
            <Field id="restore-keys" label={t('warden.snapshots.keys')} hint={t('warden.snapshots.keysHint', { limit: RESTORE_KEY_LIMIT })}>
              <textarea id="restore-keys" rows={5} value={keysText} onChange={(event) => setKeysText(event.target.value)} />
            </Field>
          ) : null}
          {scope === 'prefix' ? (
            <Field id="restore-prefix" label={t('warden.snapshots.prefix')}>
              <input id="restore-prefix" type="text" value={prefix} onChange={(event) => setPrefix(event.target.value)} />
            </Field>
          ) : null}
          <Field id="restore-target" label={t('warden.snapshots.target')} hint={gone ? t('warden.snapshots.targetRequiredHint') : t('warden.snapshots.targetHint')}>
            <input id="restore-target" type="text" list="snapshot-restore-targets" value={target} onChange={(event) => setTarget(event.target.value)} />
            <datalist id="snapshot-restore-targets">
              {containers.map((entry) => (
                <option key={entry.Id} value={entry.Name} />
              ))}
            </datalist>
          </Field>
          <Field id="restore-overwrite" label={t('warden.snapshots.overwrite')} hint={t('warden.snapshots.overwriteHint')}>
            <label className="checkbox-row" htmlFor="restore-overwrite-input">
              <input id="restore-overwrite-input" type="checkbox" checked={overwrite} onChange={(event) => setOverwrite(event.target.checked)} />
              <span>{t('warden.snapshots.overwriteLabel')}</span>
            </label>
          </Field>
          {error ? (
            <p className="field-error" role="alert">
              {error}
            </p>
          ) : null}
        </>
      )}
    </Modal>
  );
}

/**
 * Clone into a new container of the tenant: from a snapshot (`snapshot`), or from the container now (`container`, an
 * implicit snapshot fixes the instant). The answer is the clone record; while it is copying the dialog follows it,
 * and it links to the new container.
 */
export function CloneModal({ source, onClose, onCloned }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [name, setName] = useState('');
  const [keepSnapshot, setKeepSnapshot] = useState(false);
  const [wait, setWait] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [record, setRecord] = useState(null);
  const timer = useRef(null);

  useEffect(() => {
    setName('');
    setKeepSnapshot(false);
    setWait(false);
    setError(null);
    setRecord(null);
    window.clearInterval(timer.current);
  }, [source]);

  useEffect(() => () => window.clearInterval(timer.current), []);

  if (!source) return null;
  const fromSnapshot = Boolean(source.snapshot);
  const sourceContainer = fromSnapshot ? source.snapshot.ContainerName : source.container;

  const follow = (clone) => {
    window.clearInterval(timer.current);
    timer.current = window.setInterval(async () => {
      try {
        const current = await client.readClone(clone.ContainerName);
        setRecord(current);
        if (current.State !== 'Copying') {
          window.clearInterval(timer.current);
          notify(current.State === 'Ready' ? t('warden.snapshots.cloneReady', { name: current.ContainerName }) : t('warden.snapshots.cloneFailed', { error: current.Error ?? '' }), current.State === 'Ready' ? 'success' : 'danger');
          onCloned?.(current);
        }
      } catch (caught) {
        window.clearInterval(timer.current);
        setError(caught.message);
      }
    }, CLONE_POLL_MS);
  };

  const submit = async () => {
    const trimmed = name.trim();
    if (!trimmed) return;
    setBusy(true);
    setError(null);
    try {
      const clone = fromSnapshot
        ? await client.cloneSnapshot(sourceContainer, source.snapshot.Id, { name: trimmed, wait })
        : await client.cloneContainer(sourceContainer, { name: trimmed, keepSnapshot, wait });
      setRecord(clone);
      if (clone?.State === 'Copying') {
        notify(t('warden.snapshots.cloneStarted', { name: clone.ContainerName || trimmed }), 'info');
        follow(clone);
      } else {
        notify(clone?.State === 'Failed' ? t('warden.snapshots.cloneFailed', { error: clone.Error ?? '' }) : t('warden.snapshots.cloneReady', { name: clone?.ContainerName || trimmed }), clone?.State === 'Failed' ? 'danger' : 'success');
        onCloned?.(clone);
      }
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  const title = fromSnapshot
    ? t('warden.snapshots.cloneSnapshotTitle', { name: source.snapshot.Name || source.snapshot.Id })
    : t('warden.snapshots.cloneContainerTitle', { container: sourceContainer });

  return (
    <Modal
      open={Boolean(source)}
      onClose={onClose}
      title={title}
      subtitle={fromSnapshot ? t('warden.snapshots.cloneSnapshotHint') : t('warden.snapshots.cloneContainerHint')}
      size="medium"
      footer={
        record ? (
          <button type="button" className="button-primary" onClick={onClose}>
            {record.State === 'Copying' ? t('warden.snapshots.runInBackground') : t('common.close')}
          </button>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy || !name.trim()}>
              {busy ? t('warden.snapshots.cloning') : t('warden.snapshots.clone')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {record ? (
        <>
          <p>
            <Link to={`${pathFor('containers')}/${encodeURIComponent(record.ContainerName)}`}>{record.ContainerName}</Link>{' '}
            <Badge tone={cloneTone(record.State)}>{t(`warden.snapshots.cloneState.${record.State}`, { defaultValue: record.State })}</Badge>
          </p>
          <dl className="detail-grid">
            <dt>{t('warden.snapshots.cloneSource')}</dt>
            <dd>{t('warden.snapshots.cloneSourceValue', { container: record.SourceContainerName || sourceContainer, snapshot: record.SourceSnapshotName || record.SourceSnapshotId || MISSING_VALUE })}</dd>
            <dt>{t('warden.snapshots.copied')}</dt>
            <dd>{t('warden.snapshots.copiedValue', { copied: formatters.number(record.CopiedObjects), total: formatters.number(record.TotalObjects) })}</dd>
            <dt>{t('warden.snapshots.copiedBytes')}</dt>
            <dd>{formatters.bytes(record.CopiedBytes)}</dd>
            <dt>{t('warden.snapshots.failedKeys')}</dt>
            <dd className={record.FailedObjects > 0 ? 'text-danger' : ''}>{formatters.number(record.FailedObjects)}</dd>
          </dl>
          {record.Error ? <p className="field-error">{record.Error}</p> : null}
        </>
      ) : (
        <>
          <Field id="clone-name" label={t('warden.snapshots.cloneName')} hint={t('warden.snapshots.cloneNameHint')}>
            <input id="clone-name" type="text" value={name} onChange={(event) => setName(event.target.value)} />
          </Field>
          {!fromSnapshot ? (
            <Field id="clone-keep" label={t('warden.snapshots.keepSnapshot')} hint={t('warden.snapshots.keepSnapshotHint')}>
              <label className="checkbox-row" htmlFor="clone-keep-input">
                <input id="clone-keep-input" type="checkbox" checked={keepSnapshot} onChange={(event) => setKeepSnapshot(event.target.checked)} />
                <span>{t('warden.snapshots.keepSnapshotLabel')}</span>
              </label>
            </Field>
          ) : null}
          <Field id="clone-wait" label={t('warden.snapshots.wait')} hint={t('warden.snapshots.waitHint')}>
            <label className="checkbox-row" htmlFor="clone-wait-input">
              <input id="clone-wait-input" type="checkbox" checked={wait} onChange={(event) => setWait(event.target.checked)} />
              <span>{t('warden.snapshots.waitLabel')}</span>
            </label>
          </Field>
        </>
      )}
      {error ? (
        <p className="field-error" role="alert">
          {error}
        </p>
      ) : null}
    </Modal>
  );
}

/** The keep rules of a schedule as one line (`last 7 · daily 30`), or "keep all". */
export function keepSummary(t, schedule) {
  const parts = [];
  if (schedule?.KeepLast) parts.push(t('warden.snapshots.keepLastShort', { count: schedule.KeepLast }));
  if (schedule?.KeepHourly) parts.push(t('warden.snapshots.keepHourlyShort', { count: schedule.KeepHourly }));
  if (schedule?.KeepDaily) parts.push(t('warden.snapshots.keepDailyShort', { count: schedule.KeepDaily }));
  if (schedule?.KeepWeekly) parts.push(t('warden.snapshots.keepWeeklyShort', { count: schedule.KeepWeekly }));
  return parts.length ? parts.join(' · ') : t('warden.snapshots.keepAll');
}

/** Create or replace a schedule: name (fixed when editing), cron, keep rules, enabled. */
export function ScheduleModal({ open, container, schedule, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const editing = Boolean(schedule);
  const [form, setForm] = useState({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);

  useEffect(() => {
    if (!open) return;
    setForm({
      name: schedule?.Name ?? '',
      cron: schedule?.Cron ?? '@daily',
      keepLast: schedule?.KeepLast ?? '',
      keepHourly: schedule?.KeepHourly ?? '',
      keepDaily: schedule?.KeepDaily ?? '',
      keepWeekly: schedule?.KeepWeekly ?? '',
      enabled: schedule?.Enabled ?? true,
    });
    setError(null);
  }, [open, schedule]);

  const set = (field) => (event) => setForm((previous) => ({ ...previous, [field]: event.target.type === 'checkbox' ? event.target.checked : event.target.value }));

  const submit = async () => {
    const name = String(form.name || '').trim();
    if (!NAME_PATTERN.test(name)) {
      setError(t('warden.snapshots.nameInvalid'));
      return;
    }
    if (!String(form.cron || '').trim()) {
      setError(t('warden.snapshots.cronRequired'));
      return;
    }
    const counts = ['keepLast', 'keepHourly', 'keepDaily', 'keepWeekly'];
    if (counts.some((field) => form[field] !== '' && (!Number.isInteger(Number(form[field])) || Number(form[field]) < 1))) {
      setError(t('warden.snapshots.keepInvalid'));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const saved = await client.putSnapshotSchedule(container, name, { ...form, cron: form.cron.trim() });
      notify(t('warden.snapshots.scheduleSaved', { name }), 'success');
      await onSaved?.(saved);
      onClose();
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={editing ? t('warden.snapshots.scheduleEditTitle', { name: schedule.Name }) : t('warden.snapshots.scheduleAddTitle', { container })}
      subtitle={t('warden.snapshots.scheduleHint')}
      size="medium"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy}>
            {busy ? t('warden.snapshots.saving') : t('warden.snapshots.scheduleSave')}
          </KeepFocusButton>
        </>
      }
    >
      <Field id="schedule-name" label={t('common.name')}>
        <input id="schedule-name" type="text" value={form.name ?? ''} onChange={set('name')} disabled={editing} />
      </Field>
      <Field id="schedule-cron" label={t('warden.snapshots.cron')} hint={t('warden.snapshots.cronHint')}>
        <input id="schedule-cron" type="text" className="mono" value={form.cron ?? ''} onChange={set('cron')} />
      </Field>
      <Field id="schedule-keep-last" label={t('warden.snapshots.keepLast')} hint={t('warden.snapshots.keepHint')}>
        <input id="schedule-keep-last" type="number" min="1" step="1" value={form.keepLast ?? ''} onChange={set('keepLast')} />
      </Field>
      <Field id="schedule-keep-hourly" label={t('warden.snapshots.keepHourly')}>
        <input id="schedule-keep-hourly" type="number" min="1" step="1" value={form.keepHourly ?? ''} onChange={set('keepHourly')} />
      </Field>
      <Field id="schedule-keep-daily" label={t('warden.snapshots.keepDaily')}>
        <input id="schedule-keep-daily" type="number" min="1" step="1" value={form.keepDaily ?? ''} onChange={set('keepDaily')} />
      </Field>
      <Field id="schedule-keep-weekly" label={t('warden.snapshots.keepWeekly')}>
        <input id="schedule-keep-weekly" type="number" min="1" step="1" value={form.keepWeekly ?? ''} onChange={set('keepWeekly')} />
      </Field>
      <Field id="schedule-enabled" label={t('warden.snapshots.enabled')}>
        <label className="checkbox-row" htmlFor="schedule-enabled-input">
          <input id="schedule-enabled-input" type="checkbox" checked={Boolean(form.enabled)} onChange={set('enabled')} />
          <span>{t('warden.snapshots.enabledLabel')}</span>
        </label>
      </Field>
      {error ? (
        <p className="field-error" role="alert">
          {error}
        </p>
      ) : null}
    </Modal>
  );
}
