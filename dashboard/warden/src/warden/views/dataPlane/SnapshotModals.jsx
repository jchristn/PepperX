/**
 * The dialogs of the Snapshots page (SN13): take a snapshot, a snapshot's detail with its objects, rollback, restore,
 * clone (from a snapshot or from the container now), and a snapshot schedule. Each calls the data plane client
 * (`WardenDataClient`, `api/dataPlaneClient.js`) and reports the node's or Warden's refusal in the dialog.
 *
 * A snapshot whose container the tenant has since deleted stays readable (Warden records its owner), so its detail,
 * objects, restore into another container, and clone work; rollback does not (there is no container to roll back), and
 * restore asks for a target container.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';

import { useApp } from '@context/AppContext.jsx';
import useFocusRequest from '@hooks/useFocusRequest.js';
import useFormatters from '@hooks/useFormatters.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import KeyLabel from '@components/KeyLabel.jsx';
import Modal from '@components/Modal.jsx';
import { formatKeyRef, keyId, objectKeyOf } from '@utils/keys.js';
import { MISSING_VALUE } from '../../../i18n/formatters.js';
import { pathFor } from '../../navigation.js';
import SnapshotObjectModal, { isReadable, versionOf } from './SnapshotObjectModal.jsx';
import {
  CLONE_POLL_MS,
  CloneName,
  CloneProgress,
  ContainerStateBadge,
  FormError,
  ResultHeading,
  RollbackChanges,
  WarningList,
  isNameTaken,
  isPartial,
  snapshotErrorText,
  useFormError,
  useRollbackPreview,
} from './SnapshotParts.jsx';

/** Objects per page in a snapshot's object browser. */
export const OBJECT_PAGE_SIZE = 50;

/** Keys one restore call accepts (the node's limit). */
export const RESTORE_KEY_LIMIT = 1000;

/** Snapshot names: 1 to 128 letters, digits, `.`, `_`, `-`, starting with a letter or digit (the node's rule). */
export const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/;

/** Schedule names: as snapshot names, but at most 64, because a run adds its time to the name. */
export const SCHEDULE_NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/;

/** Container names: 3 to 63 lowercase letters, digits, and hyphens, with a letter or digit at both ends. */
export const CONTAINER_NAME_PATTERN = /^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$/;

/** The largest keep rule the node accepts; the smallest is 1. */
export const KEEP_MAX = 10000;

/** How long a schedule form rests before its preview is asked for. */
export const PREVIEW_DELAY_MS = 500;

/** Badge tone for a snapshot state (`Capturing`, `Ready`, `Failed`, `Deleting`). */
export function snapshotTone(state) {
  if (state === 'Ready') return 'success';
  if (state === 'Failed') return 'danger';
  if (state === 'Deleting') return 'warning';
  return 'info';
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
  const errors = useFormError();
  const { fail, clear } = errors;

  useEffect(() => {
    if (!open) return;
    setName('');
    setDescription('');
    setExpiry('never');
    setDays('');
    setAt('');
    clear();
  }, [open, clear]);

  const submit = async (event) => {
    event.preventDefault();
    if (busy) return;
    const trimmed = name.trim();
    if (trimmed && !NAME_PATTERN.test(trimmed)) {
      fail('snapshot-name', t('warden.snapshots.nameInvalid'));
      return;
    }
    const options = { name: trimmed || undefined, description: description.trim() || undefined };
    if (expiry === 'days') {
      if (!Number.isInteger(Number(days)) || Number(days) < 1 || days === '') {
        fail('snapshot-retention', t('warden.snapshots.retentionInvalid'));
        return;
      }
      options.retentionDays = Number(days);
    } else if (expiry === 'at') {
      const iso = localToIso(at);
      if (!iso || new Date(iso).getTime() <= Date.now()) {
        fail('snapshot-expires', t('warden.snapshots.expiresInvalid'));
        return;
      }
      options.expiresUtc = iso;
    }
    setBusy(true);
    clear();
    try {
      const snapshot = await client.createSnapshot(container, options);
      notify(t('warden.snapshots.created', { name: snapshot?.Name || snapshot?.Id || '' }), 'success');
      await onCreated?.(snapshot);
      onClose();
    } catch (caught) {
      fail(trimmed && isNameTaken(caught) ? 'snapshot-name' : null, snapshotErrorText(t, caught));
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
      closable={!busy}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton type="submit" form="snapshot-form" className="button-primary" disabled={busy}>
            {busy ? t('warden.snapshots.creating') : t('warden.snapshots.create')}
          </KeepFocusButton>
        </>
      }
    >
      <form id="snapshot-form" noValidate onSubmit={(event) => void submit(event)}>
        <Field id="snapshot-name" label={t('common.name')} hint={t('warden.snapshots.nameHint')} error={errors.of('snapshot-name')}>
          <input id="snapshot-name" type="text" maxLength={128} spellCheck={false} {...errors.aria('snapshot-name')} value={name} onChange={(event) => setName(event.target.value)} />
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
          <Field id="snapshot-retention" label={t('warden.snapshots.retentionDays')} error={errors.of('snapshot-retention')}>
            <input id="snapshot-retention" type="number" {...errors.aria('snapshot-retention')} min="1" step="1" value={days} onChange={(event) => setDays(event.target.value)} />
          </Field>
        ) : null}
        {expiry === 'at' ? (
          <Field id="snapshot-expires" label={t('warden.snapshots.expiresAt')} error={errors.of('snapshot-expires')}>
            <input id="snapshot-expires" type="datetime-local" {...errors.aria('snapshot-expires')} value={at} onChange={(event) => setAt(event.target.value)} />
          </Field>
        ) : null}
        <FormError message={errors.form} />
      </form>
    </Modal>
  );
}

/** One snapshot: its record, and its objects by prefix and page; an object opens in `SnapshotObjectModal`. */
export function SnapshotDetailModal({ snapshot, containerState, showContainerId = false, permissions, onClose, onCompare, onRollback, onRestore, onClone, onDelete }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { client, notify } = useApp();
  const [record, setRecord] = useState(snapshot);
  const [prefix, setPrefix] = useState('');
  const [appliedPrefix, setAppliedPrefix] = useState('');
  const [includeVersions, setIncludeVersions] = useState(false);
  const [tokens, setTokens] = useState([null]);
  const [objects, setObjects] = useState(null);
  const [objectsLoading, setObjectsLoading] = useState(false);
  const [objectsError, setObjectsError] = useState(null);
  const [selected, setSelected] = useState(null);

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
    if (!id || !permissions.browse || record?.State !== 'Ready') return undefined;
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
  }, [client, id, containerName, permissions.browse, record?.State, currentToken, appliedPrefix, includeVersions]);

  const download = async (item) => {
    try {
      await client.downloadSnapshotObject(containerName, id, objectKeyOf(item), { versionId: versionOf(item) });
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  if (!snapshot || !record) return null;
  const ready = record.State === 'Ready';
  const gone = containerState !== 'live';
  const earlier = containerState === 'earlier';
  const goneTitle = (whenDeleted) => {
    if (!gone) return undefined;
    return earlier ? t('warden.snapshots.earlierReason') : whenDeleted;
  };
  // A button, so the keyboard can open the object too.
  const keyCell = (item) =>
    isReadable(item) ? (
      <button
        type="button"
        className="link-button mono break-all"
        onClick={(event) => {
          event.stopPropagation();
          setSelected(item);
        }}
      >
        {formatKeyRef(item).text}
      </button>
    ) : (
      <KeyLabel item={objectKeyOf(item)} className="mono break-all" />
    );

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
            <button type="button" className="button-secondary" onClick={() => onCompare(record)} disabled={!ready || gone} title={goneTitle(t('warden.snapshots.goneReason'))}>
              {t('warden.snapshots.compare')}
            </button>
          ) : null}
          {permissions.admin ? (
            <button type="button" className="button-secondary" onClick={() => onRollback(record)} disabled={!ready || gone} title={goneTitle(t('warden.snapshots.rollbackGone'))}>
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
      {gone ? <p className="field-hint">{t(earlier ? 'warden.snapshots.earlierDetail' : 'warden.snapshots.goneDetail', { container: record.ContainerName })}</p> : null}
      <dl className="detail-grid">
        <dt>{t('common.status')}</dt>
        <dd>
          <SnapshotStateBadge state={record.State} />
        </dd>
        <dt>{t('search.container')}</dt>
        <dd>
          {record.ContainerName} <ContainerStateBadge state={containerState} /> {showContainerId && record.ContainerId ? <code className="muted break-all">{record.ContainerId}</code> : null}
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
      {!permissions.browse ? (
        <p className="muted">{t('warden.snapshots.objectsNotAllowed')}</p>
      ) : !ready ? (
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
              {snapshotErrorText(t, objectsError)}
            </p>
          ) : null}
          <DataTable
            columnsKey="warden-snapshot-objects"
            columns={[
              { key: 'Key', label: t('warden.snapshots.key'), required: true, render: (item) => keyCell(item) },
              { key: 'ValueType', label: t('warden.snapshots.valueType'), render: (item) => item.ValueType ?? MISSING_VALUE },
              { key: 'SizeBytes', label: t('containers.size'), align: 'right', render: (item) => formatters.bytes(item.SizeBytes) },
              {
                key: 'VersionId',
                label: t('warden.snapshots.version'),
                defaultHidden: !includeVersions,
                render: (item) =>
                  item.IsDeleteMarker ? (
                    <Badge tone="warning">{t('warden.snapshots.deleteMarker')}</Badge>
                  ) : (
                    <>
                      <span className="mono">{item.VersionId ?? MISSING_VALUE}</span>
                      {item.NoncurrentSinceUtc ? (
                        <>
                          {' '}
                          <Badge tone="neutral">{t('warden.snapshots.noncurrent')}</Badge>
                        </>
                      ) : null}
                    </>
                  ),
              },
              { key: 'CreatedUtc', label: t('objects.created'), render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span> },
              {
                key: 'actions',
                label: '',
                style: { width: '48px' },
                render: (item) => (
                  <ActionMenu
                    label={t('warden.table.actionsFor', { name: formatKeyRef(item).text })}
                    items={[
                      { key: 'view', label: t('common.view'), onClick: () => setSelected(item), disabled: !isReadable(item) },
                      {
                        key: 'download',
                        label: item.ValueType && item.ValueType !== 'String' ? t('viewer.downloadEnvelope') : t('objects.downloadPayload'),
                        onClick: () => void download(item),
                        disabled: !isReadable(item),
                      },
                    ]}
                  />
                ),
              },
            ]}
            items={objects?.items ?? []}
            loading={objectsLoading && !objects}
            emptyMessage={objectsError ? t('warden.snapshots.objectsLoadFailed') : t('warden.snapshots.objectsEmpty')}
            rowId={(item) => `${keyId(objectKeyOf(item))}|${item.VersionId ?? ''}`}
            onRowClick={(item) => (isReadable(item) ? setSelected(item) : null)}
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
        </>
      )}
      <SnapshotObjectModal item={selected} snapshot={record} onClose={() => setSelected(null)} />
    </Modal>
  );
}

/**
 * Roll a container back to a snapshot. The dialog first shows what that would change now (a dry run). A safety snapshot
 * of the container is taken first (on by default) so the rollback can itself be undone; without one the rollback is
 * final, so the container's name must be typed. The result stays in the dialog, with the failed keys and a way back.
 * Key it by the snapshot, so that each opening starts afresh; "Roll back again" starts the same one over.
 */
export function RollbackModal({ snapshot, onClose, onDone, onOpenSnapshot, onUndo }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [preserve, setPreserve] = useState(true);
  const [safetyName, setSafetyName] = useState('');
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState(null);
  const preview = useRollbackPreview(result ? null : snapshot);
  const errors = useFormError();
  const { fail, clear } = errors;
  const focusFirstField = useFocusRequest('rollback-preserve-input');

  if (!snapshot) return null;
  const container = snapshot.ContainerName;
  const name = snapshot.Name || snapshot.Id;

  const submit = async () => {
    const trimmed = safetyName.trim();
    if (preserve && trimmed && !NAME_PATTERN.test(trimmed)) {
      fail('rollback-safety-name', t('warden.snapshots.nameInvalid'));
      return;
    }
    setBusy(true);
    clear();
    try {
      const outcome = await client.rollbackSnapshot(container, snapshot.Id, { preserveCurrent: preserve, safetySnapshotName: preserve ? trimmed || undefined : undefined });
      const partial = isPartial(outcome);
      const counts = {
        container,
        restored: outcome?.KeysRestored ?? 0,
        deleted: outcome?.KeysDeleted ?? 0,
        unchanged: outcome?.KeysUnchanged ?? 0,
        failed: outcome?.Failed ?? 0,
      };
      notify(partial ? t('warden.snapshots.rolledBackFailed', counts) : t('warden.snapshots.rolledBack', counts), partial ? 'warning' : 'success');
      setResult(outcome ?? {});
      onDone?.(outcome);
    } catch (caught) {
      fail(preserve && trimmed && isNameTaken(caught) ? 'rollback-safety-name' : null, snapshotErrorText(t, caught));
    } finally {
      setBusy(false);
    }
  };

  const startOver = () => {
    setPreserve(true);
    setSafetyName('');
    setTyped('');
    clear();
    setResult(null);
    focusFirstField();
  };

  const partial = isPartial(result);
  const safety = result?.SafetySnapshotName || result?.SafetySnapshotId;

  return (
    <Modal
      open
      onClose={onClose}
      title={t('warden.snapshots.rollbackTitle', { name })}
      size="medium"
      closable={!busy}
      footer={
        result ? (
          <>
            {partial ? (
              <button type="button" className="button-secondary" onClick={startOver}>
                {t('warden.snapshots.rollbackAgain')}
              </button>
            ) : null}
            {result.SafetySnapshotId ? (
              <button type="button" className="button-secondary" onClick={() => onUndo?.({ Id: result.SafetySnapshotId, Name: result.SafetySnapshotName, ContainerName: container })}>
                {t('warden.snapshots.undo')}
              </button>
            ) : null}
            <button type="button" className="button-primary" onClick={onClose}>
              {t('common.close')}
            </button>
          </>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-danger" onClick={() => void submit()} disabled={busy || (!preserve && typed !== container)}>
              {busy ? t('warden.snapshots.rollingBack') : t('warden.snapshots.rollback')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {result ? (
        <>
          <ResultHeading>{partial ? t('warden.snapshots.rollbackResultPart') : t('warden.snapshots.rollbackResult')}</ResultHeading>
          {partial ? (
            <div className="banner banner-warning" role="alert">
              <span>
                {safety
                  ? t('warden.snapshots.rolledBackPart', { container, count: result.Failed ?? 0, safety })
                  : t('warden.snapshots.rolledBackPartNoSafety', { container, count: result.Failed ?? 0 })}
              </span>
            </div>
          ) : null}
          <dl className="detail-grid">
            <dt>{t('warden.snapshots.keysRestored')}</dt>
            <dd>{formatters.number(result.KeysRestored ?? 0)}</dd>
            <dt>{t('warden.snapshots.keysDeleted')}</dt>
            <dd>{formatters.number(result.KeysDeleted ?? 0)}</dd>
            <dt>{t('warden.snapshots.keysUnchanged')}</dt>
            <dd>{formatters.number(result.KeysUnchanged ?? 0)}</dd>
            <dt>{t('warden.snapshots.expiredSkipped')}</dt>
            <dd>{formatters.number(result.ExpiredSkipped ?? 0)}</dd>
            <dt>{t('warden.snapshots.failedKeys')}</dt>
            <dd className={result.Failed > 0 ? 'text-danger' : ''}>{formatters.number(result.Failed ?? 0)}</dd>
            <dt>{t('warden.snapshots.preserve')}</dt>
            <dd>
              {result.SafetySnapshotId ? (
                <button type="button" className="link-button break-all" onClick={() => onOpenSnapshot?.(result.SafetySnapshotId)}>
                  {safety}
                </button>
              ) : (
                safety || t('warden.snapshots.noSafetySnapshot')
              )}
            </dd>
            <dt>{t('requests.duration')}</dt>
            <dd>{formatters.duration(result.DurationMs)}</dd>
          </dl>
          {safety ? <p className="field-hint">{t('warden.snapshots.undoHint')}</p> : null}
          <WarningList warnings={result.Warnings} />
        </>
      ) : (
        <>
          <p>
            {snapshot.AsOfUtc
              ? t('warden.snapshots.rollbackConfirmAt', { container, name, asOf: formatters.dateTime(snapshot.AsOfUtc) })
              : t('warden.snapshots.rollbackConfirm', { container, name })}
          </p>
          <p className="field-hint">{t('warden.snapshots.rollbackDetail')}</p>
          <h3 className="detail-heading">{t('warden.snapshots.changesTitle')}</h3>
          <RollbackChanges preview={preview} />
          <Field id="rollback-preserve-input" label={t('warden.snapshots.preserve')} hint={preserve ? t('warden.snapshots.preserveHint') : null}>
            <label className="checkbox-row" htmlFor="rollback-preserve-input">
              <input id="rollback-preserve-input" type="checkbox" checked={preserve} disabled={busy} onChange={(event) => setPreserve(event.target.checked)} />
              <span>{t('warden.snapshots.preserveLabel')}</span>
            </label>
          </Field>
          {preserve ? (
            <Field id="rollback-safety-name" label={t('warden.snapshots.safetyName')} hint={t('warden.snapshots.safetyNameHint')} error={errors.of('rollback-safety-name')}>
              <input
                id="rollback-safety-name"
                type="text"
                maxLength={128}
                spellCheck={false}
                {...errors.aria('rollback-safety-name')}
                value={safetyName}
                onChange={(event) => setSafetyName(event.target.value)}
              />
            </Field>
          ) : (
            <>
              <div className="banner banner-warning" role="alert">
                <span>{t('warden.snapshots.safetyOffWarning')}</span>
              </div>
              <div className="form-field">
                <label htmlFor="rollback-confirm" className="as-typed">
                  {t('warden.snapshots.rollbackType', { container })}
                </label>
                <input id="rollback-confirm" type="text" autoComplete="off" spellCheck={false} value={typed} onChange={(event) => setTyped(event.target.value)} />
              </div>
            </>
          )}
          <FormError message={errors.form} />
        </>
      )}
    </Modal>
  );
}

/**
 * Restore some or all of a snapshot's objects: everything, listed keys, or a prefix; into the container itself or a
 * target container (created in the tenant when missing; required when the source container is gone); overwriting
 * keys that exist or not, with a warning when that replaces what a container holds now.
 */
export function RestoreModal({ snapshot, containerState, containers, onClose, onRestored }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [scope, setScope] = useState('all');
  const [keysText, setKeysText] = useState('');
  const [prefix, setPrefix] = useState('');
  const [target, setTarget] = useState('');
  const [overwrite, setOverwrite] = useState(true);
  const [busy, setBusy] = useState(false);
  const errors = useFormError();
  const { fail, clear } = errors;
  const [result, setResult] = useState(null);

  useEffect(() => {
    setScope('all');
    setKeysText('');
    setPrefix('');
    setTarget('');
    setOverwrite(true);
    clear();
    setResult(null);
  }, [snapshot, clear]);

  if (!snapshot) return null;

  const keys = parseKeys(keysText);
  const targetName = target.trim();
  const gone = containerState !== 'live';
  const into = targetName || (gone ? '' : snapshot.ContainerName);
  const replaces = overwrite && Boolean(into) && ((!gone && into === snapshot.ContainerName) || containers.some((entry) => entry.Name === into));
  const blocked = (gone && !targetName) || (scope === 'keys' && keys.length === 0) || (scope === 'prefix' && !prefix);

  const submit = async () => {
    if (scope === 'keys' && keys.length > RESTORE_KEY_LIMIT) {
      fail('restore-keys', t('warden.snapshots.tooManyKeys', { limit: RESTORE_KEY_LIMIT }));
      return;
    }
    setBusy(true);
    clear();
    try {
      const summary = await client.restoreSnapshot(snapshot.ContainerName, snapshot.Id, {
        keys: scope === 'keys' ? keys : undefined,
        prefix: scope === 'prefix' ? prefix : undefined,
        // Everything must be asked for outright: the node refuses a restore that names nothing.
        all: scope === 'all',
        targetContainer: targetName || undefined,
        overwrite,
      });
      setResult(summary);
      const container = summary?.TargetContainer || into;
      notify(
        isPartial(summary) ? t('warden.snapshots.restoredPart', { count: summary.Failed ?? 0, container }) : t('warden.snapshots.restored', { count: summary?.KeysRestored ?? 0, container }),
        isPartial(summary) ? 'warning' : 'success',
      );
      onRestored?.(summary);
    } catch (caught) {
      fail(null, snapshotErrorText(t, caught));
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
      closable={!busy}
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
            <KeepFocusButton className={replaces ? 'button-danger' : 'button-primary'} onClick={() => void submit()} disabled={busy || blocked}>
              {busy ? t('warden.snapshots.restoring') : t('warden.snapshots.restore')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {result ? (
        <>
          <ResultHeading>{isPartial(result) ? t('warden.snapshots.resultTitlePart') : t('warden.snapshots.resultTitle')}</ResultHeading>
          {isPartial(result) ? (
            <div className="banner banner-warning" role="alert">
              <span>{t('warden.snapshots.restoredPart', { count: result.Failed ?? 0, container: result.TargetContainer || into })}</span>
            </div>
          ) : null}
          <dl className="detail-grid">
            <dt>{t('warden.snapshots.target')}</dt>
            <dd>{result.TargetContainer || MISSING_VALUE}</dd>
            <dt>{t('warden.snapshots.keysRestored')}</dt>
            <dd>{formatters.number(result.KeysRestored)}</dd>
            <dt>{t('warden.snapshots.bytesRestored')}</dt>
            <dd>{formatters.bytes(result.BytesRestored)}</dd>
            <dt>{t('warden.snapshots.notFound')}</dt>
            <dd>{formatters.number(result.NotFound)}</dd>
            {/* With overwrite on, a key is left alone only because it already has the snapshot's value. */}
            <dt>{overwrite ? t('warden.snapshots.keysUnchanged') : t('warden.snapshots.skipped')}</dt>
            <dd>{formatters.number(result.Skipped)}</dd>
            <dt>{t('warden.snapshots.expiredSkipped')}</dt>
            <dd>{formatters.number(result.ExpiredSkipped)}</dd>
            <dt>{t('warden.snapshots.failedKeys')}</dt>
            <dd className={result.Failed > 0 ? 'text-danger' : ''}>{formatters.number(result.Failed)}</dd>
            <dt>{t('requests.duration')}</dt>
            <dd>{formatters.duration(result.DurationMs)}</dd>
          </dl>
          <WarningList warnings={result.Warnings} />
        </>
      ) : (
        <>
          {gone ? <p className="field-hint">{t(containerState === 'earlier' ? 'warden.snapshots.restoreEarlier' : 'warden.snapshots.restoreGone', { container: snapshot.ContainerName })}</p> : null}
          <Field id="restore-scope" label={t('warden.snapshots.restoreScope')}>
            <select id="restore-scope" value={scope} onChange={(event) => setScope(event.target.value)}>
              <option value="all">{t('warden.snapshots.restoreAll')}</option>
              <option value="keys">{t('warden.snapshots.restoreKeys')}</option>
              <option value="prefix">{t('warden.snapshots.restorePrefix')}</option>
            </select>
          </Field>
          {scope === 'keys' ? (
            <Field id="restore-keys" label={t('warden.snapshots.keys')} hint={t('warden.snapshots.keysHint', { limit: RESTORE_KEY_LIMIT })} error={errors.of('restore-keys')}>
              <textarea id="restore-keys" {...errors.aria('restore-keys')} rows={5} value={keysText} onChange={(event) => setKeysText(event.target.value)} />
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
                <option key={entry.Name} value={entry.Name} />
              ))}
            </datalist>
          </Field>
          <Field id="restore-overwrite" label={t('warden.snapshots.overwrite')} hint={t('warden.snapshots.overwriteHint')}>
            <label className="checkbox-row" htmlFor="restore-overwrite-input">
              <input id="restore-overwrite-input" type="checkbox" checked={overwrite} onChange={(event) => setOverwrite(event.target.checked)} />
              <span>{t('warden.snapshots.overwriteLabel')}</span>
            </label>
          </Field>
          {replaces ? (
            <div className="banner banner-warning" role="note">
              <span>{t('warden.snapshots.restoreOverwrites', { container: into })}</span>
            </div>
          ) : null}
          <FormError message={errors.form} />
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
export function CloneModal({ source, mayDelete = false, onClose, onCloned }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [name, setName] = useState('');
  const [keepSnapshot, setKeepSnapshot] = useState(false);
  const [wait, setWait] = useState(false);
  const [busy, setBusy] = useState(false);
  const [record, setRecord] = useState(null);
  const [cost, setCost] = useState(null);
  const [deleteOpen, setDeleteOpen] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const timer = useRef(null);
  const errors = useFormError();
  const { fail, clear } = errors;

  useEffect(() => {
    setName('');
    setKeepSnapshot(false);
    setWait(false);
    clear();
    setRecord(null);
    setDeleteOpen(false);
    window.clearInterval(timer.current);
  }, [source, clear]);

  // What the copy will take: the snapshot's size, or the container's live bytes.
  useEffect(() => {
    setCost(source?.snapshot ? source.snapshot.TotalBytes ?? null : null);
    if (!source?.container) return undefined;
    let alive = true;
    client
      .readSnapshotSpace(source.container)
      .then((space) => alive && setCost(space?.LiveBytes ?? null))
      .catch(() => undefined);
    return () => {
      alive = false;
    };
  }, [source, client]);

  // Back on the form after a partial copy was deleted: the button that did it is gone.
  useEffect(() => {
    if (attempt > 0) document.getElementById('clone-name')?.focus();
  }, [attempt]);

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
        fail(null, snapshotErrorText(t, caught));
      }
    }, CLONE_POLL_MS);
  };

  const submit = async (event) => {
    event.preventDefault();
    if (busy) return;
    const trimmed = name.trim();
    if (!CONTAINER_NAME_PATTERN.test(trimmed)) {
      fail('clone-name', t('warden.snapshots.cloneNameInvalid'));
      return;
    }
    setBusy(true);
    clear();
    try {
      const clone = fromSnapshot
        ? await client.cloneSnapshot(sourceContainer, source.snapshot.Id, { name: trimmed, wait })
        : await client.cloneContainer(sourceContainer, { name: trimmed, keepSnapshot, wait });
      setRecord(clone);
      if (clone?.State === 'Copying') {
        notify(t('warden.snapshots.cloneStarted', { name: clone.ContainerName || trimmed }), 'info');
        follow(clone);
        // The new container exists now, and the lineage shows its progress.
        onCloned?.(clone);
      } else {
        notify(clone?.State === 'Failed' ? t('warden.snapshots.cloneFailed', { error: clone.Error ?? '' }) : t('warden.snapshots.cloneReady', { name: clone?.ContainerName || trimmed }), clone?.State === 'Failed' ? 'danger' : 'success');
        onCloned?.(clone);
      }
    } catch (caught) {
      const partial = caught.errorType === 'CloneFailed' ? await failedClone(trimmed, caught) : null;
      if (partial) {
        setRecord(partial);
        notify(t('warden.snapshots.cloneFailed', { error: partial.Error ?? '' }), 'danger');
        onCloned?.(partial);
      } else {
        fail(isNameTaken(caught) ? 'clone-name' : null, snapshotErrorText(t, caught));
      }
    } finally {
      setBusy(false);
    }
  };

  // A copy that was waited for and failed answers 409 CloneFailed, but the container is there with what was copied.
  // Its record is read by the tenant's name for it; the error's own copy of the record is the fallback.
  const failedClone = async (cloneName, refusal) => {
    try {
      return await client.readClone(cloneName);
    } catch {
      return { ...(refusal.context?.Clone ?? {}), ContainerName: cloneName, State: 'Failed', Error: refusal.context?.Clone?.Error || refusal.message };
    }
  };

  const deletePartial = async () => {
    try {
      await client.deleteContainer(record.ContainerName, true);
      notify(t('warden.snapshots.partialDeleted', { name: record.ContainerName }), 'success');
      setDeleteOpen(false);
      setRecord(null);
      setAttempt((value) => value + 1);
      onCloned?.(null);
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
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
      subtitle={fromSnapshot ? t('warden.snapshots.cloneSnapshotHint') : t('warden.snapshots.cloneContainerHint', { container: sourceContainer })}
      size="medium"
      closable={!busy}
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
            <KeepFocusButton type="submit" form="clone-form" className="button-primary" disabled={busy || !name.trim()}>
              {busy ? t('warden.snapshots.cloning') : t('warden.snapshots.clone')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {record ? (
        <>
          <ResultHeading>
            <CloneName clone={record} />
          </ResultHeading>
          <dl className="detail-grid">
            <dt>{t('warden.snapshots.cloneSource')}</dt>
            <dd>{t('warden.snapshots.cloneSourceValue', { container: record.SourceContainerName || sourceContainer, snapshot: record.SourceSnapshotName || record.SourceSnapshotId || MISSING_VALUE })}</dd>
            <dt>{t('warden.snapshots.copied')}</dt>
            <dd>
              <CloneProgress clone={record} />
            </dd>
          </dl>
          {record.State === 'Copying' ? <p className="field-hint">{t('warden.snapshots.copyingHint', { container: sourceContainer })}</p> : null}
          {record.State === 'Failed' ? (
            <>
              <p>{t('warden.snapshots.clonePartial')}</p>
              <div className="row">
                <Link className="button-secondary" to={`${pathFor('containers')}/${encodeURIComponent(record.ContainerName)}`}>
                  {t('warden.snapshots.openContainer')}
                </Link>
                {mayDelete ? (
                  <button type="button" className="button-danger" onClick={() => setDeleteOpen(true)}>
                    {t('warden.snapshots.deletePartial')}
                  </button>
                ) : null}
              </div>
              <ConfirmModal
                open={deleteOpen}
                danger
                title={t('warden.snapshots.deletePartial')}
                message={t('warden.snapshots.deletePartialConfirm', { name: record.ContainerName })}
                confirmLabel={t('common.delete')}
                onConfirm={deletePartial}
                onCancel={() => setDeleteOpen(false)}
              />
            </>
          ) : null}
        </>
      ) : (
        <form id="clone-form" noValidate onSubmit={(event) => void submit(event)}>
          <Field id="clone-name" label={t('warden.snapshots.cloneName')} hint={t('warden.snapshots.cloneNameHint')} error={errors.of('clone-name')}>
            <input id="clone-name" type="text" maxLength={63} spellCheck={false} {...errors.aria('clone-name')} value={name} onChange={(event) => setName(event.target.value)} />
          </Field>
          {cost !== null ? <p className="field-hint">{t('warden.snapshots.cloneCost', { size: formatters.bytes(cost) })}</p> : null}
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
        </form>
      )}
      <FormError message={errors.form} />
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

const KEEP_FIELDS = ['keepLast', 'keepHourly', 'keepDaily', 'keepWeekly'];

/** The form of a schedule, or of a new one. */
function formOf(schedule) {
  return {
    name: schedule?.Name ?? '',
    cron: schedule?.Cron ?? '@daily',
    keepLast: schedule?.KeepLast ?? '',
    keepHourly: schedule?.KeepHourly ?? '',
    keepDaily: schedule?.KeepDaily ?? '',
    keepWeekly: schedule?.KeepWeekly ?? '',
    enabled: schedule?.Enabled ?? true,
  };
}

/** Whether a keep rule is empty (not set) or one the node accepts. */
export function validKeep(value) {
  if (value === '' || value === null || value === undefined) return true;
  const number = Number(value);
  return Number.isInteger(number) && number >= 1 && number <= KEEP_MAX;
}

/** What is wrong with a schedule's form, as `{ field, key }` (the input's ID and a translation key), or null. */
export function scheduleProblem(form) {
  if (!SCHEDULE_NAME_PATTERN.test(String(form.name ?? '').trim())) return { field: 'schedule-name', key: 'warden.snapshots.scheduleNameInvalid' };
  if (!String(form.cron ?? '').trim()) return { field: 'schedule-cron', key: 'warden.snapshots.cronRequired' };
  const keep = KEEP_FIELDS.find((field) => !validKeep(form[field]));
  return keep ? { field: `schedule-${keep}`, key: 'warden.snapshots.keepInvalid' } : null;
}

/** The schedule as the node takes it, from the form. */
function scheduleOf(form) {
  const { name: _name, ...schedule } = form;
  return { ...schedule, cron: form.cron.trim() };
}

/** What the next run of the schedule in the form would keep and delete, asked for when the form rests. */
function SchedulePreview({ container, form }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [state, setState] = useState(null);
  const request = scheduleProblem(form) ? null : JSON.stringify({ name: form.name.trim(), schedule: scheduleOf(form) });

  useEffect(() => {
    setState(request ? { loading: true } : null);
    if (!request) return undefined;
    const { name, schedule } = JSON.parse(request);
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      client
        .previewSnapshotSchedule(container, name, schedule, { signal: controller.signal })
        .then((result) => !controller.signal.aborted && setState({ result }))
        .catch((error) => !controller.signal.aborted && setState({ error }));
    }, PREVIEW_DELAY_MS);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [client, container, request]);

  const result = state?.result;
  let text = '';
  if (state?.loading) text = t('warden.snapshots.schedulePreviewLoading');
  else if (state?.error) text = t('warden.snapshots.schedulePreviewFailed', { error: snapshotErrorText(t, state.error) });
  else if (result?.Deleted > 0) text = t('warden.snapshots.schedulePreviewResult', { kept: result.Kept ?? 0, deleted: result.Deleted, bytes: formatters.bytes(result.FreedBytes ?? 0) });
  else if (result) text = t('warden.snapshots.schedulePreviewNone', { kept: result.Kept ?? 0 });

  return (
    <section className="snapshot-schedule-preview" aria-label={t('warden.snapshots.schedulePreviewTitle')}>
      {/* Always in the page, so a screen reader hears each change of its text. */}
      <p className={state?.error ? 'field-error' : 'field-hint'} role="status">
        {text}
      </p>
      {result?.Snapshots?.length ? (
        <ul className="issue-list">
          {result.Snapshots.map((snapshot) => (
            <li key={snapshot.Id}>
              {snapshot.Name || snapshot.Id} <span className="muted">{formatters.dateTime(snapshot.AsOfUtc ?? snapshot.CreatedUtc)}</span>
            </li>
          ))}
        </ul>
      ) : null}
    </section>
  );
}

/**
 * Add a schedule, or edit `schedule` (its name is fixed): cron, keep rules, enabled, and what the next run would
 * delete. Adding never replaces: a name among `takenNames`, or one the node says is taken, is refused with an offer to
 * edit that schedule (`onEditExisting(name)`). Key it by the schedule, so that each opening starts afresh.
 */
export function ScheduleModal({ open, container, schedule, takenNames = [], onClose, onSaved, onEditExisting }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const editing = Boolean(schedule);
  const [form, setForm] = useState(() => formOf(schedule));
  const [busy, setBusy] = useState(false);
  const errors = useFormError();
  const { fail, clear } = errors;

  const set = (field) => (event) => {
    const value = event.target.type === 'checkbox' ? event.target.checked : event.target.value;
    setForm((previous) => ({ ...previous, [field]: value }));
  };

  const refuseTaken = useCallback(
    (name) =>
      fail(
        'schedule-name',
        <>
          {t('warden.snapshots.scheduleTaken', { name })}{' '}
          <button type="button" className="link-button" onClick={() => onEditExisting?.(name)}>
            {t('warden.snapshots.scheduleEditExisting', { name })}
          </button>
        </>,
      ),
    [fail, onEditExisting, t],
  );

  const submit = async (event) => {
    event.preventDefault();
    if (busy) return;
    const problem = scheduleProblem(form);
    if (problem) {
      fail(problem.field, t(problem.key));
      return;
    }
    const name = form.name.trim();
    if (!editing && takenNames.includes(name)) {
      refuseTaken(name);
      return;
    }
    setBusy(true);
    clear();
    try {
      const saved = await client.putSnapshotSchedule(container, name, { ...scheduleOf(form), createOnly: !editing });
      notify(t('warden.snapshots.scheduleSaved', { name }), 'success');
      await onSaved?.(saved);
      onClose();
    } catch (caught) {
      if (!editing && isNameTaken(caught)) refuseTaken(name);
      // The form has checked the rest, so what the node finds wrong is the cron expression.
      else fail(caught.status === 400 ? 'schedule-cron' : null, snapshotErrorText(t, caught));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={editing ? t('warden.snapshots.scheduleEditTitle', { name: schedule.Name }) : t('warden.snapshots.scheduleAddTitle', { container })}
      subtitle={t('warden.snapshots.scheduleHint', { container })}
      size="medium"
      closable={!busy}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton type="submit" form="schedule-form" className="button-primary" disabled={busy}>
            {busy ? t('warden.snapshots.saving') : t('warden.snapshots.scheduleSave')}
          </KeepFocusButton>
        </>
      }
    >
      <form id="schedule-form" noValidate onSubmit={(event) => void submit(event)}>
        <Field id="schedule-name" label={t('common.name')} hint={editing ? null : t('warden.snapshots.scheduleNameHint')} error={errors.of('schedule-name')}>
          <input id="schedule-name" type="text" maxLength={64} spellCheck={false} {...errors.aria('schedule-name')} value={form.name} onChange={set('name')} disabled={editing} />
        </Field>
        <Field id="schedule-cron" label={t('warden.snapshots.cron')} hint={t('warden.snapshots.cronHint')} error={errors.of('schedule-cron')}>
          <input id="schedule-cron" type="text" className="mono" spellCheck={false} {...errors.aria('schedule-cron')} value={form.cron} onChange={set('cron')} />
        </Field>
        <fieldset className="form-field plain-fieldset">
          <legend>{t('warden.snapshots.keep')}</legend>
          <p className="field-hint">{t('warden.snapshots.keepHint')}</p>
          <div className="form-columns">
            {KEEP_FIELDS.map((field) => (
              <Field key={field} id={`schedule-${field}`} label={t(`warden.snapshots.${field}`)} error={errors.of(`schedule-${field}`)}>
                <input id={`schedule-${field}`} type="number" min="1" max={KEEP_MAX} step="1" {...errors.aria(`schedule-${field}`)} value={form[field]} onChange={set(field)} />
              </Field>
            ))}
          </div>
        </fieldset>
        {open ? <SchedulePreview container={container} form={form} /> : null}
        <Field id="schedule-enabled-input" label={t('warden.snapshots.enabled')}>
          <label className="checkbox-row" htmlFor="schedule-enabled-input">
            <input id="schedule-enabled-input" type="checkbox" checked={Boolean(form.enabled)} onChange={set('enabled')} />
            <span>{t('warden.snapshots.enabledLabel')}</span>
          </label>
        </Field>
        <FormError message={errors.form} />
      </form>
    </Modal>
  );
}
