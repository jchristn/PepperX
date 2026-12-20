/**
 * Backups (D37, the dashboard part of M8A-09): list, create (waiting or in the background with
 * progress), detail, restore into a target container with an optional clear, and delete.
 *
 * A backup references extents; it never copies payloads, and restoring gives the restored objects new
 * references to the same extents. A Memory-mode node keeps no extents, so it has no backups (D14); the
 * view explains that instead of showing an error.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import EmptyState, { ErrorBanner } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import ActionMenu from '@components/ActionMenu.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import Modal from '@components/Modal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { Field } from '@components/FilterBar.jsx';
import { Badge } from '@components/Badges.jsx';
import { CapacityIcon, PlusIcon, RefreshIcon } from '@components/Icons.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import { MISSING_VALUE } from '../i18n/formatters.js';

/** How often a background backup's progress is re-read. */
const POLL_MS = 1000;

/** What an operator types to confirm clearing every container a node backup restores. Not translated. */
export const RESTORE_ALL_WORD = 'all';

/** Badge tone for a backup state. */
export function backupTone(state) {
  if (state === 'Completed') return 'success';
  if (state === 'Failed') return 'danger';
  return 'info';
}

/** Progress as a 0..1 ratio from the backup's Progress (0..100) or its processed and planned counts. */
export function backupProgress(backup) {
  if (!backup) return 0;
  if (backup.State === 'Completed') return 1;
  if (Number.isFinite(backup.Progress)) return Math.max(0, Math.min(1, backup.Progress / 100));
  if (backup.PlannedObjects > 0) return Math.min(1, backup.ProcessedObjects / backup.PlannedObjects);
  return 0;
}

function ProgressBar({ backup }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const ratio = backupProgress(backup);
  return (
    <div className="backup-progress">
      <div className="usage-bar" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(ratio * 100)} aria-label={t('backups.progress')}>
        <span style={{ width: `${ratio * 100}%` }} />
      </div>
      <span className="muted">
        {formatters.percent(ratio)} · {t('backups.processed', { processed: formatters.number(backup.ProcessedObjects), planned: formatters.number(backup.PlannedObjects) })}
      </span>
    </div>
  );
}

export default function BackupsView() {
  const { t } = useTranslation();
  const { client, mode, notify, serverInfo, mayDelete } = useApp();
  const formatters = useFormatters();

  const [containerFilter, setContainerFilter] = useState('');
  const [pageSize, setPageSize] = useState(25);
  // Backups page by continuation token; the stack holds the token of every page visited so far.
  const [tokens, setTokens] = useState([null]);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [containers, setContainers] = useState([]);
  const [stats, setStats] = useState(null);

  const [createOpen, setCreateOpen] = useState(false);
  const [detail, setDetail] = useState(null);
  const [restoreTarget, setRestoreTarget] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);

  const memory = mode === 'Memory';
  const currentToken = tokens[tokens.length - 1];

  const load = useCallback(async () => {
    if (!client || memory || !serverInfo) return;
    setLoading(true);
    setError(null);
    try {
      setPage(await client.listBackups({ maxResults: pageSize, continuationToken: currentToken ?? undefined, container: containerFilter || undefined }));
      client.statistics().then(setStats).catch(() => setStats(null));
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [client, memory, serverInfo, pageSize, currentToken, containerFilter]);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    if (!client || memory) return;
    client
      .enumerateContainers({ pageSize: 100 })
      .then((result) => setContainers(result.items))
      .catch(() => setContainers([]));
  }, [client, memory]);

  // Keep a backup still being created fresh in the list.
  const creating = (page?.items ?? []).some((backup) => backup.State === 'Creating');
  useEffect(() => {
    if (!creating) return undefined;
    const timer = window.setInterval(() => void load(), POLL_MS * 2);
    return () => window.clearInterval(timer);
  }, [creating, load]);

  const resetPaging = () => setTokens([null]);

  const submitDelete = async () => {
    try {
      await client.deleteBackup(deleteTarget.Id);
      notify(t('backups.deleted', { name: deleteTarget.Name || deleteTarget.Id }), 'success');
      setDeleteTarget(null);
      setDetail(null);
      await load();
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  if (memory) {
    return (
      <div className="page">
        <PageHeader title={t('backups.title')} subtitle={t('backups.subtitle')} />
        <EmptyState icon={<CapacityIcon size={22} />} title={t('backups.memoryTitle')} message={t('backups.memoryHint')} />
      </div>
    );
  }

  const backupStats = stats?.Backups?.Applicable ? stats.Backups : null;

  return (
    <div className="page">
      <PageHeader
        title={t('backups.title')}
        subtitle={t('backups.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={() => void load()} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            <button type="button" className="button-primary" onClick={() => setCreateOpen(true)}>
              <PlusIcon size={16} />
              {t('backups.create')}
            </button>
          </>
        }
      />

      <p className="field-hint">{t('backups.protectionHint')}</p>

      <ErrorBanner error={error} onRetry={() => void load()} />

      {backupStats ? (
        <div className="metric-grid">
          <Metric label={t('backups.count')} value={formatters.number(backupStats.BackupCount)} note={t('backups.completedCount', { count: backupStats.CompletedBackups })} />
          <Metric label={t('backups.referencedExtents')} value={formatters.number(backupStats.ReferencedExtents)} />
          <Metric label={t('backups.retained')} value={formatters.bytes(backupStats.RetainedBytes)} note={t('backups.retainedExtents', { count: backupStats.RetainedExtents })} />
          <Metric
            label={t('backups.unreferenced')}
            value={formatters.number(backupStats.UnreferencedFiles)}
            note={formatters.bytes(backupStats.UnreferencedBytes)}
            tone={backupStats.UnreferencedFiles > 0 ? 'warning' : null}
          />
        </div>
      ) : null}

      <Card
        title={t('backups.listTitle')}
        help={t('backups.listHelp')}
        actions={
          <div className="inline-filters">
            <label htmlFor="backup-filter-container">
              <span>{t('search.container')}</span>
              <select
                id="backup-filter-container"
                value={containerFilter}
                onChange={(event) => {
                  setContainerFilter(event.target.value);
                  resetPaging();
                }}
              >
                <option value="">{t('backups.allScopes')}</option>
                {containers.map((entry) => (
                  <option key={entry.Id} value={entry.Name}>
                    {entry.Name}
                  </option>
                ))}
              </select>
            </label>
            <label htmlFor="backup-page-size">
              <span>{t('query.pageSize')}</span>
              <select
                id="backup-page-size"
                value={pageSize}
                onChange={(event) => {
                  setPageSize(Number(event.target.value));
                  resetPaging();
                }}
              >
                {[10, 25, 50, 100].map((size) => (
                  <option key={size} value={size}>
                    {size}
                  </option>
                ))}
              </select>
            </label>
          </div>
        }
      >
        <DataTable
          columns={[
            { key: 'Name', label: t('common.name'), render: (item) => <strong>{item.Name || <span className="muted">{t('backups.unnamed')}</span>}</strong> },
            {
              key: 'Scope',
              label: t('backups.scope'),
              render: (item) => (item.Scope === 'Container' ? t('backups.scopeContainer', { container: item.ContainerName }) : t('backups.scopeNode')),
            },
            {
              key: 'State',
              label: t('common.status'),
              render: (item) =>
                item.State === 'Creating' ? <ProgressBar backup={item} /> : <Badge tone={backupTone(item.State)}>{t(`backups.state.${item.State}`, { defaultValue: item.State })}</Badge>,
            },
            { key: 'ObjectCount', label: t('containers.objects'), align: 'right', render: (item) => formatters.number(item.ObjectCount) },
            { key: 'TotalBytes', label: t('containers.size'), align: 'right', render: (item) => formatters.bytes(item.TotalBytes) },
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
                  items={[
                    { key: 'view', label: t('common.view'), onClick: () => setDetail(item) },
                    { key: 'restore', label: t('backups.restore'), onClick: () => setRestoreTarget(item), disabled: item.State !== 'Completed' },
                    { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => setDeleteTarget(item) },
                  ]}
                />
              ),
            },
          ]}
          items={page?.items ?? []}
          loading={loading && !page}
          emptyMessage={t('backups.empty')}
          rowId={(item) => item.Id}
          onRowClick={(item) => setDetail(item)}
          selectionKey={`${currentToken ?? ''}|${containerFilter}|${pageSize}`}
          bulkDelete={{
            enabled: mayDelete ? mayDelete('Backup') : true,
            deleteOne: (item) => client.deleteBackup(item.Id),
            rowLabel: (item) => item.Name || item.Id,
            // The server refuses to delete a backup still being taken (409).
            disabledReason: (item) => (item.State === 'Creating' ? t('backups.bulkCreating') : null),
            confirmDetail: () => t('backups.deleteDetail'),
            onDone: () => load(),
          }}
        />
        <div className="table-pagination">
          <span className="table-pagination-summary">{t('backups.total', { count: page?.totalCount ?? 0 })}</span>
          <div className="table-pagination-controls">
            <button type="button" className="button-secondary" disabled={loading || tokens.length <= 1} onClick={() => setTokens((previous) => previous.slice(0, -1))}>
              {t('query.previous')}
            </button>
            <button
              type="button"
              className="button-secondary"
              disabled={loading || !page || page.endOfResults || !page.continuationToken}
              onClick={() => setTokens((previous) => [...previous, page.continuationToken])}
            >
              {t('query.next')}
            </button>
          </div>
        </div>
      </Card>

      <CreateBackupModal
        open={createOpen}
        containers={containers}
        onClose={() => setCreateOpen(false)}
        onCreated={async () => {
          resetPaging();
          await load();
        }}
      />

      <BackupDetailModal
        backup={detail}
        onClose={() => setDetail(null)}
        onRestore={(backup) => setRestoreTarget(backup)}
        onDelete={(backup) => setDeleteTarget(backup)}
      />

      <RestoreModal backup={restoreTarget} containers={containers} onClose={() => setRestoreTarget(null)} onRestored={() => void load()} />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('backups.deleteTitle')}
        message={deleteTarget ? t('backups.deleteConfirm', { name: deleteTarget.Name || deleteTarget.Id }) : ''}
        detail={t('backups.deleteDetail')}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />
    </div>
  );
}

/** Create a backup of the node or one container, waiting for it or following its progress. */
function CreateBackupModal({ open, containers, onClose, onCreated }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [name, setName] = useState('');
  const [container, setContainer] = useState('');
  const [retentionDays, setRetentionDays] = useState('');
  const [runAsync, setRunAsync] = useState(true);
  const [includeVersions, setIncludeVersions] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [tracking, setTracking] = useState(null);
  const timer = useRef(null);
  // Warden (PARITY.md): a tenant-scoped client backs up one of the tenant's containers, never the whole node.
  const nodeBackups = !client?.tenantScoped;
  const chosen = container || (nodeBackups ? '' : containers[0]?.Name ?? '');

  useEffect(() => {
    if (!open) return;
    setName('');
    setContainer('');
    setRetentionDays('');
    setRunAsync(true);
    setIncludeVersions(false);
    setError(null);
    setTracking(null);
  }, [open]);

  useEffect(() => () => window.clearInterval(timer.current), []);

  const follow = (backup) => {
    setTracking(backup);
    window.clearInterval(timer.current);
    timer.current = window.setInterval(async () => {
      try {
        const current = await client.readBackup(backup.Id);
        setTracking(current);
        if (current.State !== 'Creating') {
          window.clearInterval(timer.current);
          notify(current.State === 'Completed' ? t('backups.created', { name: current.Name || current.Id }) : t('backups.failed', { error: current.Error ?? '' }), current.State === 'Completed' ? 'success' : 'danger');
          await onCreated();
        }
      } catch (caught) {
        window.clearInterval(timer.current);
        setError(caught.message);
      }
    }, POLL_MS);
  };

  const submit = async () => {
    if (retentionDays !== '' && (!Number.isInteger(Number(retentionDays)) || Number(retentionDays) < 0)) {
      setError(t('backups.retentionInvalid'));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const backup = await client.createBackup({ name: name.trim(), container: chosen, retentionDays, includeVersions }, { async: runAsync });
      if (backup.State === 'Creating') {
        follow(backup);
        await onCreated();
      } else {
        notify(backup.State === 'Completed' ? t('backups.created', { name: backup.Name || backup.Id }) : t('backups.failed', { error: backup.Error ?? '' }), backup.State === 'Completed' ? 'success' : 'danger');
        await onCreated();
        onClose();
      }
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
      title={t('backups.createTitle')}
      subtitle={t('backups.createHint')}
      size="medium"
      footer={
        tracking ? (
          <button type="button" className="button-primary" onClick={onClose}>
            {tracking.State === 'Creating' ? t('backups.runInBackground') : t('common.close')}
          </button>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy || (!nodeBackups && !chosen)}>
              {busy ? t('backups.creating') : t('backups.create')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {tracking ? (
        <div>
          <p>
            <strong>{tracking.Name || tracking.Id}</strong> <Badge tone={backupTone(tracking.State)}>{t(`backups.state.${tracking.State}`, { defaultValue: tracking.State })}</Badge>
          </p>
          <ProgressBar backup={tracking} />
          {tracking.Error ? <p className="field-error">{tracking.Error}</p> : null}
        </div>
      ) : (
        <>
          <Field id="backup-name" label={t('common.name')} hint={t('backups.nameHint')}>
            <input id="backup-name" type="text" value={name} onChange={(event) => setName(event.target.value)} />
          </Field>
          <Field id="backup-scope" label={t('backups.scope')}>
            <select id="backup-scope" value={chosen} onChange={(event) => setContainer(event.target.value)}>
              {nodeBackups ? <option value="">{t('backups.scopeNode')}</option> : null}
              {containers.map((entry) => (
                <option key={entry.Id} value={entry.Name}>
                  {t('backups.scopeContainer', { container: entry.Name })}
                </option>
              ))}
            </select>
          </Field>
          <Field id="backup-retention" label={t('backups.retentionDays')} hint={t('backups.retentionHint')}>
            <input id="backup-retention" type="number" min="0" step="1" value={retentionDays} onChange={(event) => setRetentionDays(event.target.value)} />
          </Field>
          <Field id="backup-versions" label={t('versioning.backupLabel')} hint={t('versioning.backupHint')}>
            <label className="checkbox-row" htmlFor="backup-versions-input">
              <input
                id="backup-versions-input"
                type="checkbox"
                checked={includeVersions}
                onChange={(event) => setIncludeVersions(event.target.checked)}
              />
              <span>{t('versioning.backupIncludeVersions')}</span>
            </label>
          </Field>
          <Field id="backup-async" label={t('backups.mode')}>
            <label className="checkbox-row" htmlFor="backup-async-input">
              <input id="backup-async-input" type="checkbox" checked={runAsync} onChange={(event) => setRunAsync(event.target.checked)} />
              <span>{t('backups.async')}</span>
            </label>
          </Field>
        </>
      )}
      {error ? <p className="field-error" role="alert">{error}</p> : null}
    </Modal>
  );
}

function BackupDetailModal({ backup, onClose, onRestore, onDelete }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!backup) return null;

  return (
    <Modal
      open={Boolean(backup)}
      onClose={onClose}
      title={backup.Name || t('backups.unnamed')}
      subtitle={<CopyableId value={backup.Id} />}
      size="medium"
      footer={
        <>
          <button type="button" className="button-danger" onClick={() => onDelete(backup)}>
            {t('common.delete')}
          </button>
          <button type="button" className="button-primary" onClick={() => onRestore(backup)} disabled={backup.State !== 'Completed'}>
            {t('backups.restore')}
          </button>
        </>
      }
    >
      <dl className="detail-grid">
        <dt>{t('common.status')}</dt>
        <dd>
          <Badge tone={backupTone(backup.State)}>{t(`backups.state.${backup.State}`, { defaultValue: backup.State })}</Badge>
        </dd>
        <dt>{t('backups.scope')}</dt>
        <dd>{backup.Scope === 'Container' ? t('backups.scopeContainer', { container: backup.ContainerName }) : t('backups.scopeNode')}</dd>
        <dt>{t('containers.objects')}</dt>
        <dd>{formatters.number(backup.ObjectCount)}</dd>
        <dt>{t('containers.size')}</dt>
        <dd>{formatters.bytes(backup.TotalBytes)}</dd>
        <dt>{t('backups.extents')}</dt>
        <dd>{formatters.number(backup.ExtentCount)}</dd>
        <dt>{t('objects.created')}</dt>
        <dd>{formatters.dateTime(backup.CreatedUtc)}</dd>
        <dt>{t('backups.completed')}</dt>
        <dd>{backup.CompletedUtc ? formatters.dateTime(backup.CompletedUtc) : MISSING_VALUE}</dd>
        <dt>{t('backups.expires')}</dt>
        <dd>{backup.ExpiresUtc ? formatters.dateTime(backup.ExpiresUtc) : t('expiry.never')}</dd>
        <dt>{t('settings.nodeId')}</dt>
        <dd>
          <CopyableId value={backup.NodeId} />
        </dd>
        <dt>{t('backups.export')}</dt>
        <dd className="mono break-all">{backup.ExportLocation ?? MISSING_VALUE}</dd>
      </dl>
      {backup.State === 'Creating' ? <ProgressBar backup={backup} /> : null}
      {backup.Error ? <p className="field-error">{backup.Error}</p> : null}
    </Modal>
  );
}

/**
 * Restore a backup into its own containers or a target container, optionally clearing the target
 * first. Clearing deletes every object in the target, so it needs the target's name typed.
 */
function RestoreModal({ backup, containers, onClose, onRestored }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();

  const [target, setTarget] = useState('');
  const [source, setSource] = useState('');
  const [clearTarget, setClearTarget] = useState(false);
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [result, setResult] = useState(null);

  useEffect(() => {
    if (!backup) return;
    setTarget('');
    setSource('');
    setClearTarget(false);
    setTyped('');
    setError(null);
    setResult(null);
  }, [backup]);

  if (!backup) return null;

  const effectiveTarget = target.trim() || (backup.Scope === 'Container' ? backup.ContainerName : '');
  const confirmWord = effectiveTarget || RESTORE_ALL_WORD;
  const confirmed = !clearTarget || typed === confirmWord;

  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      const summary = await client.restoreBackup(backup.Id, {
        targetContainer: target.trim() || undefined,
        sourceContainer: source.trim() || undefined,
        clearTarget,
      });
      setResult(summary);
      notify(t('backups.restored', { count: summary?.ObjectsRestored ?? 0 }), summary?.Failed > 0 ? 'warning' : 'success');
      onRestored?.();
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={Boolean(backup)}
      onClose={onClose}
      title={t('backups.restoreTitle', { name: backup.Name || backup.Id })}
      subtitle={t('backups.restoreHint')}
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
            <KeepFocusButton className={clearTarget ? 'button-danger' : 'button-primary'} onClick={() => void submit()} disabled={busy || !confirmed}>
              {busy ? t('backups.restoring') : t('backups.restore')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {result ? (
        <>
          <h3 className="detail-heading">{t('backups.resultTitle')}</h3>
          <dl className="detail-grid">
            <dt>{t('backups.objectsRestored')}</dt>
            <dd>{formatters.number(result.ObjectsRestored)}</dd>
            <dt>{t('backups.structuredRestored')}</dt>
            <dd>{formatters.number(result.StructuredRestored)}</dd>
            <dt>{t('backups.bytesRestored')}</dt>
            <dd>{formatters.bytes(result.BytesRestored)}</dd>
            <dt>{t('backups.expiredSkipped')}</dt>
            <dd>{formatters.number(result.ExpiredSkipped)}</dd>
            <dt>{t('backups.failedObjects')}</dt>
            <dd className={result.Failed > 0 ? 'text-danger' : ''}>{formatters.number(result.Failed)}</dd>
            <dt>{t('backups.containers')}</dt>
            <dd>{(result.Containers ?? []).join(', ') || MISSING_VALUE}</dd>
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
          <Field id="restore-target" label={t('backups.target')} hint={t('backups.targetHint')}>
            <input id="restore-target" type="text" list="restore-target-options" value={target} onChange={(event) => setTarget(event.target.value)} />
            <datalist id="restore-target-options">
              {containers.map((entry) => (
                <option key={entry.Id} value={entry.Name} />
              ))}
            </datalist>
          </Field>
          {backup.Scope === 'Node' ? (
            <Field id="restore-source" label={t('backups.source')} hint={t('backups.sourceHint')}>
              <input id="restore-source" type="text" value={source} onChange={(event) => setSource(event.target.value)} />
            </Field>
          ) : null}
          <Field id="restore-clear" label={t('backups.clearTarget')} hint={t('backups.clearTargetHint')}>
            <label className="checkbox-row" htmlFor="restore-clear-input">
              <input id="restore-clear-input" type="checkbox" checked={clearTarget} onChange={(event) => setClearTarget(event.target.checked)} />
              <span>{t('backups.clearTargetLabel')}</span>
            </label>
          </Field>
          {clearTarget ? (
            <Field id="restore-confirm" label={t('backups.clearConfirm', { word: confirmWord })}>
              <input id="restore-confirm" type="text" autoComplete="off" spellCheck={false} value={typed} onChange={(event) => setTyped(event.target.value)} />
            </Field>
          ) : null}
          {error ? <p className="field-error" role="alert">{error}</p> : null}
        </>
      )}
    </Modal>
  );
}
