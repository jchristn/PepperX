/**
 * A container's Snapshots tab (`/data/containers/:container/snapshots`, archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12): how its
 * space divides between live data and snapshots, its snapshots (take, browse, roll back, restore, clone, delete), a
 * clone of the live container, and its snapshot schedules. The route inventory is in `utils/snapshots.js`.
 *
 * The snapshots of a deleted container stay. Then only what needs no live container is offered: browse, restore into a
 * container named by the operator, clone, and delete.
 *
 * A node with snapshots turned off, or without a snapshot store, answers 409; the tab then explains instead of
 * showing an error.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFocusRequest from '@hooks/useFocusRequest.js';
import useFormatters from '@hooks/useFormatters.js';
import useLiveContainers from '@hooks/useLiveContainers.js';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import ActionMenu from '@components/ActionMenu.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { Badge } from '@components/Badges.jsx';
import { PlusIcon, RefreshIcon } from '@components/Icons.jsx';
import ContainerTabs from '@components/snapshots/ContainerTabs.jsx';
import {
  CloneModal,
  CreateSnapshotModal,
  RestoreSnapshotModal,
  RollbackModal,
  ScheduleModal,
  SnapshotsUnavailable,
} from '@components/snapshots/SnapshotDialogs.jsx';
import { CompareSnapshotModal } from '@components/snapshots/SnapshotChanges.jsx';
import useDeleteDetail from '@components/snapshots/useDeleteDetail.js';
import useDeleteQuestion from '@components/snapshots/useDeleteQuestion.js';
import useSnapshotColumns from '@components/snapshots/useSnapshotColumns.jsx';
import {
  KEEP_RULES,
  SNAPSHOT_KINDS,
  containerStateOf,
  isSnapshotBusy,
  isSnapshotsUnavailable,
  noLiveReasonKey,
  snapshotErrorText,
  snapshotPath,
} from '@utils/snapshots.js';

/** How often a list holding a snapshot still being taken or deleted is re-read. */
const BUSY_POLL_MS = 2000;

/** The heading of the list, which takes the focus when the row that had it is deleted. */
const LIST_HEADING = 'snapshots-list';
const SCHEDULES_HEADING = 'snapshot-schedules-list';

export default function ContainerSnapshotsView() {
  const { t } = useTranslation();
  const { container } = useParams();
  const navigate = useNavigate();
  const { client, notify, mayDelete } = useApp();
  const formatters = useFormatters();

  const [kind, setKind] = useState('');
  const [pageSize, setPageSize] = useState(25);
  const [tokens, setTokens] = useState([null]);
  const [page, setPage] = useState(null);
  const [hasSnapshots, setHasSnapshots] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [space, setSpace] = useState(null);
  const [revision, setRevision] = useState(0);

  const [schedules, setSchedules] = useState(null);
  const [schedulesError, setSchedulesError] = useState(null);

  const [createOpen, setCreateOpen] = useState(false);
  const [cloneLiveOpen, setCloneLiveOpen] = useState(false);
  const [cloneTarget, setCloneTarget] = useState(null);
  const [compareTarget, setCompareTarget] = useState(null);
  const [rollbackTarget, setRollbackTarget] = useState(null);
  const [restoreTarget, setRestoreTarget] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [scheduleEdit, setScheduleEdit] = useState(null);
  const [scheduleDelete, setScheduleDelete] = useState(null);

  const currentToken = tokens[tokens.length - 1];

  const load = useCallback(async () => {
    if (!client || !container) return;
    setLoading(true);
    setError(null);
    try {
      const next = await client.listSnapshots(container, { maxResults: pageSize, continuationToken: currentToken ?? undefined, kind: kind || undefined });
      setPage(next);
      // Only a list of every kind says whether there are any.
      if (!kind) setHasSnapshots(next.totalCount > 0);
      client.snapshotSpace(container).then(setSpace).catch(() => setSpace(null));
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [client, container, pageSize, currentToken, kind]);

  const loadSchedules = useCallback(async () => {
    if (!client || !container) return;
    setSchedulesError(null);
    try {
      setSchedules(await client.listSnapshotSchedules(container, { maxResults: 1000 }));
    } catch (caught) {
      setSchedulesError(caught);
      setSchedules(null);
    }
  }, [client, container]);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    void loadSchedules();
  }, [loadSchedules]);

  useEffect(() => {
    setTokens([null]);
  }, [container]);

  const busy = (page?.items ?? []).some(isSnapshotBusy);
  useEffect(() => {
    if (!busy) return undefined;
    const timer = window.setInterval(() => void load(), BUSY_POLL_MS);
    return () => window.clearInterval(timer);
  }, [busy, load]);

  const resetPaging = () => setTokens([null]);
  const reloadAll = async () => {
    setRevision((previous) => previous + 1);
    await Promise.all([load(), loadSchedules()]);
  };

  const known = useLiveContainers([container], revision)(container);
  // Without the container only its snapshots say that there was one: a name nobody used is not "deleted".
  const isMissing = known?.exists === false;
  const isDeleted = isMissing && hasSnapshots;
  const stateOf = (item) => containerStateOf(item, known);
  const columns = useSnapshotColumns({ linkTo: (item) => snapshotPath(container, item.Id), container, stateOf });
  const describeDelete = useDeleteDetail();
  const askDelete = useDeleteQuestion();
  const ready = (item) => item.State === 'Ready';
  /** For the actions that need the container the snapshot was taken of. */
  const liveOnly = (item) => {
    const reasonKey = noLiveReasonKey(stateOf(item));
    if (!ready(item)) return { disabled: true };
    return reasonKey ? { disabled: true, reason: t(reasonKey, { container }) } : {};
  };

  const focusList = useFocusRequest(LIST_HEADING);
  const focusSchedules = useFocusRequest(SCHEDULES_HEADING);
  const submitDelete = async () => {
    try {
      await client.deleteSnapshot(container, deleteTarget.Id);
      notify(t('snapshots.deleted', { name: deleteTarget.Name }), 'success');
      setDeleteTarget(null);
      focusList();
      await load();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  const submitScheduleDelete = async () => {
    try {
      await client.deleteSnapshotSchedule(container, scheduleDelete.Name);
      notify(t('snapshots.scheduleDeleted', { name: scheduleDelete.Name }), 'success');
      setScheduleDelete(null);
      focusSchedules();
      await loadSchedules();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  // Read again first: the list may be older than another operator's change, and a PUT replaces the whole schedule.
  const toggleSchedule = async (item) => {
    try {
      const current = await client.readSnapshotSchedule(container, item.Name);
      await client.putSnapshotSchedule(container, item.Name, {
        cron: current.Cron,
        keepLast: current.KeepLast,
        keepHourly: current.KeepHourly,
        keepDaily: current.KeepDaily,
        keepWeekly: current.KeepWeekly,
        enabled: !item.Enabled,
      });
      notify(t(item.Enabled ? 'snapshots.scheduleTurnedOff' : 'snapshots.scheduleTurnedOn', { name: item.Name }), 'success');
      await loadSchedules();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  const editExistingSchedule = async (name) => {
    try {
      setScheduleEdit({ schedule: schedules?.items.find((entry) => entry.Name === name) ?? (await client.readSnapshotSchedule(container, name)) });
      void loadSchedules();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  const header = (
    <PageHeader
      breadcrumb={<Link to="/data/containers">{t('nav.containers')}</Link>}
      title={
        <>
          {t('snapshots.containerTitle', { container })} {isDeleted ? <Badge tone="warning">{t('snapshots.deletedBadge')}</Badge> : null}
        </>
      }
      subtitle={t('snapshots.containerSubtitle')}
      actions={
        isSnapshotsUnavailable(error) ? null : (
          <>
            <button type="button" className="button-secondary" onClick={() => void reloadAll()} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            {isMissing ? null : (
              <>
                <button type="button" className="button-secondary" onClick={() => setCloneLiveOpen(true)}>
                  {t('snapshots.cloneLive')}
                </button>
                <button type="button" className="button-primary" onClick={() => setCreateOpen(true)}>
                  <PlusIcon size={16} />
                  {t('snapshots.create')}
                </button>
              </>
            )}
          </>
        )
      }
    />
  );

  if (isSnapshotsUnavailable(error)) {
    return (
      <div className="page">
        {header}
        <ContainerTabs container={container} />
        <SnapshotsUnavailable error={error} />
      </div>
    );
  }

  let emptyMessage = kind ? t('snapshots.emptyKind') : t('snapshots.empty');
  if (isMissing && !isDeleted) emptyMessage = t('snapshots.emptyDeleted', { container });
  if (error) emptyMessage = t('snapshots.loadFailed');

  return (
    <div className="page">
      {header}
      <ContainerTabs container={container} />

      <ErrorBanner error={error} onRetry={() => void load()} />

      {isDeleted ? (
        <div className="banner banner-warning" role="note">
          <span>{t('snapshots.containerDeleted', { container })}</span>
        </div>
      ) : null}

      {space ? (
        <div className="metric-grid">
          <Metric label={t('snapshots.liveBytes')} value={formatters.bytes(space.LiveBytes)} title={t('snapshots.liveBytesHint')} />
          <Metric label={t('snapshots.snapshotOnlyBytes')} value={formatters.bytes(space.SnapshotExclusiveBytes)} title={t('snapshots.snapshotOnlyBytesHint')} />
          <Metric label={t('snapshots.sharedBytes')} value={formatters.bytes(space.SharedBytes)} title={t('snapshots.sharedBytesHint')} />
          <Metric label={t('snapshots.countLimited')} value={formatters.number(space.SnapshotCount)} />
        </div>
      ) : null}

      <Card
        title={t('snapshots.listTitle')}
        titleId={LIST_HEADING}
        help={t('snapshots.listHelp')}
        actions={
          <div className="inline-filters">
            <label htmlFor="snapshot-filter-kind">
              <span>{t('snapshots.kindLabel')}</span>
              <select
                id="snapshot-filter-kind"
                value={kind}
                onChange={(event) => {
                  setKind(event.target.value);
                  resetPaging();
                }}
              >
                <option value="">{t('snapshots.allKinds')}</option>
                {SNAPSHOT_KINDS.map((value) => (
                  <option key={value} value={value}>
                    {t(`snapshots.kind.${value}`)}
                  </option>
                ))}
              </select>
            </label>
            <label htmlFor="snapshot-page-size">
              <span>{t('query.pageSize')}</span>
              <select
                id="snapshot-page-size"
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
          columnsKey="container-snapshots"
          columns={[
            ...columns,
            {
              key: 'actions',
              label: '',
              style: { width: '48px' },
              render: (item) => (
                <ActionMenu
                  label={t('snapshots.actionsFor', { name: item.Name || item.Id })}
                  items={[
                    { key: 'browse', label: t('snapshots.browse'), onClick: () => navigate(snapshotPath(container, item.Id)), disabled: !ready(item) },
                    { key: 'compare', label: t('snapshots.compare'), onClick: () => setCompareTarget(item), ...liveOnly(item) },
                    { key: 'rollback', label: t('snapshots.rollback'), onClick: () => setRollbackTarget(item), ...liveOnly(item) },
                    { key: 'restore', label: t('backups.restore'), onClick: () => setRestoreTarget(item), disabled: !ready(item) },
                    { key: 'clone', label: t('snapshots.clone'), onClick: () => setCloneTarget(item), disabled: !ready(item) },
                    { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => setDeleteTarget(item), disabled: item.State === 'Deleting' },
                  ]}
                />
              ),
            },
          ]}
          items={page?.items ?? []}
          loading={loading && !page}
          emptyMessage={emptyMessage}
          rowId={(item) => item.Id}
          onRowClick={(item) => navigate(snapshotPath(container, item.Id))}
          selectionKey={`${currentToken ?? ''}|${kind}|${pageSize}`}
          bulkDelete={{
            enabled: mayDelete ? mayDelete('Snapshot') : true,
            deleteOne: (item) => client.deleteSnapshot(container, item.Id),
            rowLabel: (item) => item.Name || item.Id,
            disabledReason: (item) => (item.State === 'Deleting' ? t('snapshots.bulkDeleting') : null),
            confirmDetail: describeDelete,
            onDone: () => load(),
          }}
        />
        <div className="table-pagination">
          <span className="table-pagination-summary">{page ? t('snapshots.total', { count: page.totalCount }) : null}</span>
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

      {isMissing ? null : (
        <SchedulesCard
          schedules={schedules}
          error={schedulesError}
          onRetry={() => void loadSchedules()}
          onAdd={() => setScheduleEdit({})}
          onEdit={(schedule) => setScheduleEdit({ schedule })}
          onToggle={(schedule) => void toggleSchedule(schedule)}
          onDelete={(schedule) => setScheduleDelete(schedule)}
        />
      )}

      <CreateSnapshotModal
        open={createOpen}
        container={container}
        onClose={() => setCreateOpen(false)}
        onCreated={async () => {
          resetPaging();
          await load();
        }}
      />
      <CloneModal open={cloneLiveOpen} container={container} onClose={() => setCloneLiveOpen(false)} onDone={() => void load()} />
      <CloneModal open={Boolean(cloneTarget)} container={container} snapshot={cloneTarget} onClose={() => setCloneTarget(null)} onDone={() => void load()} />
      <CompareSnapshotModal snapshot={compareTarget} container={container} onClose={() => setCompareTarget(null)} />
      <RollbackModal snapshot={rollbackTarget} container={container} onClose={() => setRollbackTarget(null)} onDone={() => void load()} />
      <RestoreSnapshotModal snapshot={restoreTarget} container={container} isDeleted={isMissing} onClose={() => setRestoreTarget(null)} onDone={() => void reloadAll()} />
      <ScheduleModal
        open={Boolean(scheduleEdit)}
        container={container}
        schedule={scheduleEdit?.schedule ?? null}
        schedules={schedules?.items ?? []}
        onEditExisting={editExistingSchedule}
        onClose={() => setScheduleEdit(null)}
        onSaved={() => loadSchedules()}
      />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('snapshots.deleteTitle')}
        message={deleteTarget ? askDelete(deleteTarget, stateOf(deleteTarget)) : ''}
        detail={deleteTarget ? describeDelete([deleteTarget]) : null}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />
      <ConfirmModal
        open={Boolean(scheduleDelete)}
        danger
        title={t('snapshots.deleteScheduleTitle')}
        message={scheduleDelete ? t('snapshots.deleteScheduleConfirm', { name: scheduleDelete.Name }) : ''}
        detail={t('snapshots.deleteScheduleDetail')}
        confirmLabel={t('common.delete')}
        onConfirm={submitScheduleDelete}
        onCancel={() => setScheduleDelete(null)}
      />
    </div>
  );
}

/** The container's schedules: cron, keep rules, enabled, next and last run. */
function SchedulesCard({ schedules, error, onRetry, onAdd, onEdit, onToggle, onDelete }) {
  const { t } = useTranslation();
  const formatters = useFormatters();

  const keepText = (item) => {
    const rules = KEEP_RULES.filter(([field]) => item[field] !== null && item[field] !== undefined).map(([field, labelKey]) => `${t(labelKey)} ${formatters.number(item[field])}`);
    return rules.length ? formatters.list(rules) : t('snapshots.keepAll');
  };

  return (
    <Card
      title={t('snapshots.schedulesTitle')}
      titleId={SCHEDULES_HEADING}
      help={t('snapshots.schedulesHelp')}
      actions={
        <button type="button" className="button-secondary" onClick={onAdd}>
          <PlusIcon size={16} />
          {t('snapshots.addSchedule')}
        </button>
      }
    >
      <ErrorBanner error={error} onRetry={onRetry} />
      <DataTable
        columnsKey="snapshot-schedules"
        columns={[
          { key: 'Name', label: t('common.name'), required: true, render: (item) => <strong>{item.Name}</strong> },
          { key: 'Cron', label: t('snapshots.cron'), tooltip: t('snapshots.cronHint'), render: (item) => <code>{item.Cron}</code> },
          { key: 'Keep', label: t('snapshots.keepRules'), render: keepText },
          {
            key: 'Enabled',
            label: t('snapshots.enabled'),
            render: (item) => (item.Enabled ? <Badge tone="success">{t('snapshots.on')}</Badge> : <Badge tone="neutral">{t('snapshots.off')}</Badge>),
          },
          {
            key: 'NextRunUtc',
            label: t('snapshots.nextRun'),
            render: (item) => (item.Enabled && item.NextRunUtc ? <span title={formatters.dateTime(item.NextRunUtc)}>{formatters.relative(item.NextRunUtc)}</span> : <span className="muted">—</span>),
          },
          {
            key: 'LastRunUtc',
            label: t('snapshots.lastRun'),
            render: (item) => (
              <>
                {item.LastRunUtc ? <span title={formatters.dateTime(item.LastRunUtc)}>{formatters.relative(item.LastRunUtc)}</span> : <span className="muted">{t('snapshots.neverRun')}</span>}
                {item.LastError ? (
                  <div className="field-error">
                    {t('snapshots.lastRunFailed')}: {item.LastError}
                  </div>
                ) : null}
              </>
            ),
          },
          {
            key: 'actions',
            label: '',
            style: { width: '48px' },
            render: (item) => (
              <ActionMenu
                label={t('snapshots.actionsForSchedule', { name: item.Name })}
                items={[
                  { key: 'edit', label: t('common.edit'), onClick: () => onEdit(item) },
                  { key: 'toggle', label: item.Enabled ? t('snapshots.turnOff') : t('snapshots.turnOn'), onClick: () => onToggle(item) },
                  { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => onDelete(item) },
                ]}
              />
            ),
          },
        ]}
        items={schedules?.items ?? []}
        loading={!schedules && !error}
        emptyMessage={error ? t('snapshots.schedulesLoadFailed') : t('snapshots.schedulesEmpty')}
        rowId={(item) => item.Id ?? item.Name}
        onRowClick={(item) => onEdit(item)}
      />
    </Card>
  );
}
