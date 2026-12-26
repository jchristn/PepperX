/**
 * Snapshots through Warden's data plane (SN13): the tenant's snapshots, clones, and snapshot schedules, laid out like
 * the Backups page.
 *
 * Choose a container to list its snapshots (paged by continuation token, filtered by kind), take one, clone the
 * container now, see how its space divides, follow its lineage, and manage its schedules; or choose "All snapshots" for
 * `GET /v1.0/snapshots`, which Warden narrows to the tenant's containers whose snapshots the caller may read, including
 * containers deleted since (Warden records which tenant owns each snapshot). A snapshot whose container is gone can
 * still be opened, browsed, restored into another container, cloned, and deleted; it cannot be rolled back. The same holds
 * when another container has the name now: the container's ID tells the two apart.
 *
 * A controller that does not support snapshots answers every snapshot route `409 NotSupportedInMode`, and the page shows
 * that answer, code and message, as the Backups page does. Actions the
 * caller's effective permissions do not allow (`Snapshot:Create`, `Delete`, `Admin`; `SnapshotContent:Read` to open one; `Container:Create` for clones)
 * are hidden; the server decides either way.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router-dom';

import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import DataTable from '@components/DataTable.jsx';
import EmptyState, { LoadingState } from '@components/EmptyState.jsx';
import { BackupIcon, PlusIcon, RefreshIcon } from '@components/Icons.jsx';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import { useApp } from '@context/AppContext.jsx';
import useFocusRequest from '@hooks/useFocusRequest.js';
import useFormatters from '@hooks/useFormatters.js';
import { MISSING_VALUE } from '../../../i18n/formatters.js';
import { dataPlanePage } from '../../components/DataPlane.jsx';
import {
  CloneModal,
  CreateSnapshotModal,
  KindLabel,
  RestoreModal,
  RollbackModal,
  ScheduleModal,
  SnapshotDetailModal,
  SnapshotStateBadge,
  keepSummary,
} from './SnapshotModals.jsx';
import LineageCard from './SnapshotLineage.jsx';
import { CompareModal, ContainerStateBadge, SnapshotErrorBanner, containerStateOf, snapshotErrorText } from './SnapshotParts.jsx';

/** The error code a node without snapshot support answers on every snapshot route. */
export const NOT_SUPPORTED_IN_MODE = 'NotSupportedInMode';

/** Snapshot kinds the list can be narrowed to (`SnapshotKindEnum`). */
export const SNAPSHOT_KINDS = ['Manual', 'Scheduled', 'Implicit', 'Safety'];

/** Containers read for the picker and to tell which snapshots belong to containers deleted since. */
const CONTAINER_LIMIT = 1000;

/** Snapshots read to find the deleted containers the picker offers. */
const DELETED_LOOKUP_LIMIT = 1000;

/** The heading of the list, which takes the focus when a row that had it is deleted. */
const LIST_HEADING = 'warden-snapshots-list';
const SCHEDULES_HEADING = 'warden-snapshot-schedules-list';

/** How often the list is re-read while a snapshot is still being captured. */
const POLL_MS = 2000;

/** Whether an error is the node's `NotSupportedInMode` refusal. */
export function isNotSupported(error) {
  return error?.errorType === NOT_SUPPORTED_IN_MODE || (error?.status === 409 && /mode/i.test(error?.message || ''));
}

/**
 * Ask the node for one snapshot and describe the refusal: `{ supported: false, status, code, message }` for a
 * `NotSupportedInMode` answer, `{ supported: true }` when the list answers or fails for another reason (the page
 * reports that itself).
 * @param {object} client
 */
export async function probeSnapshots(client) {
  try {
    await client.listAllSnapshots({ maxResults: 1 });
    return { supported: true };
  } catch (error) {
    if (isNotSupported(error)) return { supported: false, status: error.status ?? 409, code: error.errorType || NOT_SUPPORTED_IN_MODE, message: error.message || '' };
    return { supported: true };
  }
}

export function NotSupportedState({ answer }) {
  const { t } = useTranslation();
  return (
    <div className="page">
      <PageHeader title={t('warden.snapshots.title')} subtitle={t('warden.snapshots.subtitle')} />
      <EmptyState
        icon={<BackupIcon size={22} />}
        title={t('warden.snapshots.notSupportedTitle')}
        message={
          <>
            <span className="warden-node-answer">
              <Badge tone="warning">{`${answer.status} ${answer.code}`}</Badge>
              {answer.message ? <span>{answer.message}</span> : null}
            </span>
            <span className="warden-node-answer-hint">{t('warden.snapshots.notSupportedMessage')}</span>
          </>
        }
      />
    </div>
  );
}

/**
 * What deleting these snapshots frees, in a sentence, and what is not freed. The bytes only one snapshot holds are
 * measured from time to time, so the figure has an age; for several snapshots it is the least they free, because what
 * they share with each other alone is freed too.
 */
export function deletionDetail(t, formatters, snapshots) {
  const measured = snapshots.filter((snapshot) => Number.isFinite(snapshot.ExclusiveBytes));
  const bytes = formatters.bytes(measured.reduce((sum, snapshot) => sum + snapshot.ExclusiveBytes, 0));
  let frees;
  if (!measured.length) frees = t('warden.snapshots.deleteFreesUnknown');
  else if (snapshots.length > 1) frees = t('warden.snapshots.deleteFreesMany', { bytes });
  else if (measured[0].ExclusiveBytesUtc) frees = t('warden.snapshots.deleteFreesAged', { bytes, age: formatters.relative(measured[0].ExclusiveBytesUtc) });
  else frees = t('warden.snapshots.deleteFrees', { bytes });
  return `${frees} ${t('warden.snapshots.deleteDetail')}`;
}

/** What the caller may do, from the data plane's `mayDo` (everything when the context has none). */
function useSnapshotPermissions() {
  const { mayDo } = useApp();
  const allowed = (resource, operation) => (typeof mayDo === 'function' ? mayDo(resource, operation) : true);
  return {
    create: allowed('Snapshot', 'Create'),
    delete: allowed('Snapshot', 'Delete'),
    admin: allowed('Snapshot', 'Admin'),
    browse: allowed('SnapshotContent', 'Read'),
    clone: allowed('SnapshotContent', 'Read') && allowed('Container', 'Create'),
    lineage: allowed('Container', 'Read'),
    deleteContainer: allowed('Container', 'Delete'),
    cloneLive: allowed('Snapshot', 'Create') && allowed('Container', 'Create'),
  };
}

/** The container's space: live bytes, bytes only its snapshots hold, bytes they share with live data. */
function SpaceCard({ container, refreshKey }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [space, setSpace] = useState(null);
  const [error, setError] = useState(null);

  useEffect(() => {
    let alive = true;
    setError(null);
    client
      .readSnapshotSpace(container)
      .then((result) => alive && setSpace(result))
      .catch((caught) => {
        if (!alive) return;
        setSpace(null);
        setError(caught);
      });
    return () => {
      alive = false;
    };
  }, [client, container, refreshKey]);

  if (error) return <SnapshotErrorBanner error={error} />;
  if (!space) return null;
  return (
    <div className="metric-grid">
      <Metric label={t('warden.snapshots.spaceCount')} value={formatters.number(space.SnapshotCount)} />
      <Metric label={t('warden.snapshots.spaceLive')} value={formatters.bytes(space.LiveBytes)} />
      <Metric label={t('warden.snapshots.spaceExclusive')} value={formatters.bytes(space.SnapshotExclusiveBytes)} note={t('warden.snapshots.spaceExclusiveNote')} />
      <Metric label={t('warden.snapshots.spaceShared')} value={formatters.bytes(space.SharedBytes)} note={t('warden.snapshots.spaceSharedNote')} />
    </div>
  );
}

/** The container's schedules: list, add or replace, enable, delete with confirmation. */
function SchedulesCard({ container, permissions }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [tokens, setTokens] = useState([null]);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [editing, setEditing] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const focusSchedules = useFocusRequest(SCHEDULES_HEADING);
  const currentToken = tokens[tokens.length - 1];

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setPage(await client.listSnapshotSchedules(container, { maxResults: 25, continuationToken: currentToken ?? undefined }));
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [client, container, currentToken]);

  useEffect(() => {
    void load();
  }, [load]);

  // Read again first: the list may be older than someone else's change, and a PUT replaces the whole schedule.
  const toggle = async (schedule) => {
    try {
      const current = await client.readSnapshotSchedule(container, schedule.Name);
      await client.putSnapshotSchedule(container, schedule.Name, {
        cron: current.Cron,
        keepLast: current.KeepLast,
        keepHourly: current.KeepHourly,
        keepDaily: current.KeepDaily,
        keepWeekly: current.KeepWeekly,
        enabled: !schedule.Enabled,
      });
      notify(t(schedule.Enabled ? 'warden.snapshots.scheduleDisabled' : 'warden.snapshots.scheduleEnabled', { name: schedule.Name }), 'success');
      await load();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  // From Add, when the name is taken: the schedule may be on another page of the list, so read it.
  const editExisting = async (name) => {
    try {
      const known = page?.items.find((item) => item.Name === name);
      setEditing({ schedule: known ?? (await client.readSnapshotSchedule(container, name)) });
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  const submitDelete = async () => {
    try {
      await client.deleteSnapshotSchedule(container, deleteTarget.Name);
      notify(t('warden.snapshots.scheduleDeleted', { name: deleteTarget.Name }), 'success');
      setDeleteTarget(null);
      focusSchedules();
      await load();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  return (
    <Card
      title={t('warden.snapshots.schedulesTitle')}
      titleId={SCHEDULES_HEADING}
      help={t('warden.snapshots.schedulesHelp')}
      actions={
        permissions.admin ? (
          <button type="button" className="button-secondary" onClick={() => setEditing({ schedule: null })}>
            <PlusIcon size={16} />
            {t('warden.snapshots.scheduleAdd')}
          </button>
        ) : null
      }
    >
      <SnapshotErrorBanner error={error} onRetry={() => void load()} />
      <DataTable
        columnsKey="warden-snapshot-schedules"
        columns={[
          { key: 'Name', label: t('common.name'), render: (item) => <strong>{item.Name}</strong> },
          { key: 'Cron', label: t('warden.snapshots.cron'), render: (item) => <span className="mono">{item.Cron}</span> },
          { key: 'Keep', label: t('warden.snapshots.keep'), render: (item) => keepSummary(t, item) },
          {
            key: 'Enabled',
            label: t('common.status'),
            render: (item) => <Badge tone={item.Enabled ? 'success' : 'neutral'}>{item.Enabled ? t('warden.snapshots.scheduleOn') : t('warden.snapshots.scheduleOff')}</Badge>,
          },
          { key: 'NextRunUtc', label: t('warden.snapshots.nextRun'), render: (item) => (item.NextRunUtc ? <span title={formatters.dateTime(item.NextRunUtc)}>{formatters.relative(item.NextRunUtc)}</span> : MISSING_VALUE) },
          {
            key: 'LastRunUtc',
            label: t('warden.snapshots.lastRun'),
            render: (item) => (
              <>
                {item.LastRunUtc ? <span title={formatters.dateTime(item.LastRunUtc)}>{formatters.relative(item.LastRunUtc)}</span> : MISSING_VALUE}
                {item.LastError ? (
                  <div className="field-error">
                    <strong>{t('warden.snapshots.lastRunFailed')}</strong>
                    <div>{item.LastError}</div>
                  </div>
                ) : null}
              </>
            ),
          },
          { key: 'LastError', label: t('warden.snapshots.lastError'), defaultHidden: true, render: (item) => (item.LastError ? <span className="text-danger">{item.LastError}</span> : MISSING_VALUE) },
          {
            key: 'actions',
            label: '',
            style: { width: '48px' },
            render: (item) =>
              permissions.admin ? (
                <ActionMenu
                  label={t('warden.table.actionsFor', { name: item.Name })}
                  items={[
                    { key: 'edit', label: t('common.edit'), onClick: () => setEditing({ schedule: item }) },
                    { key: 'toggle', label: item.Enabled ? t('warden.snapshots.scheduleDisable') : t('warden.snapshots.scheduleEnable'), onClick: () => void toggle(item) },
                    { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => setDeleteTarget(item) },
                  ]}
                />
              ) : null,
          },
        ]}
        items={page?.items ?? []}
        loading={loading && !page}
        emptyMessage={error ? t('warden.snapshots.schedulesLoadFailed') : t('warden.snapshots.schedulesEmpty')}
        rowId={(item) => item.Id ?? item.Name}
      />
      {page && (tokens.length > 1 || !page.endOfResults) ? (
        <div className="table-pagination">
          <span className="table-pagination-summary">{t('warden.snapshots.schedulesTotal', { count: page.totalCount ?? 0 })}</span>
          <div className="table-pagination-controls">
            <button type="button" className="button-secondary" disabled={loading || tokens.length <= 1} onClick={() => setTokens((previous) => previous.slice(0, -1))}>
              {t('query.previous')}
            </button>
            <button type="button" className="button-secondary" disabled={loading || page.endOfResults || !page.continuationToken} onClick={() => setTokens((previous) => [...previous, page.continuationToken])}>
              {t('query.next')}
            </button>
          </div>
        </div>
      ) : null}

      {/* Keyed, so that going from Add to Edit opens the dialog again and puts the focus in it. */}
      <ScheduleModal
        key={editing ? `edit:${editing.schedule?.Name ?? ''}` : 'closed'}
        open={Boolean(editing)}
        container={container}
        schedule={editing?.schedule ?? null}
        takenNames={(page?.items ?? []).map((item) => item.Name)}
        onClose={() => setEditing(null)}
        onSaved={() => load()}
        onEditExisting={(name) => void editExisting(name)}
      />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('warden.snapshots.scheduleDeleteTitle')}
        message={deleteTarget ? t('warden.snapshots.scheduleDeleteConfirm', { name: deleteTarget.Name }) : ''}
        detail={t('warden.snapshots.scheduleDeleteDetail')}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />
    </Card>
  );
}

export function SnapshotsView() {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const permissions = useSnapshotPermissions();
  const [searchParams, setSearchParams] = useSearchParams();
  const container = searchParams.get('container') || '';

  const [kind, setKind] = useState('');
  const [pageSize, setPageSize] = useState(25);
  const [tokens, setTokens] = useState([null]);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [refused, setRefused] = useState(null);
  const [containers, setContainers] = useState([]);
  // The tenant's containers as name to ID, or null when the list is unknown or not complete.
  const [live, setLive] = useState(null);
  const [deletedNames, setDeletedNames] = useState([]);
  const [refreshKey, setRefreshKey] = useState(0);

  const [createOpen, setCreateOpen] = useState(false);
  const [detail, setDetail] = useState(null);
  const [compareTarget, setCompareTarget] = useState(null);
  const [rollbackTarget, setRollbackTarget] = useState(null);
  const [restoreTarget, setRestoreTarget] = useState(null);
  const [cloneSource, setCloneSource] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);

  const currentToken = tokens[tokens.length - 1];
  const resetPaging = () => setTokens([null]);

  const load = useCallback(async () => {
    if (!client) return;
    setLoading(true);
    setError(null);
    try {
      const options = { maxResults: pageSize, continuationToken: currentToken ?? undefined, kind: kind || undefined };
      setPage(container ? await client.listSnapshots(container, options) : await client.listAllSnapshots(options));
      setRefreshKey((value) => value + 1);
    } catch (caught) {
      if (isNotSupported(caught)) setRefused({ status: caught.status ?? 409, code: caught.errorType || NOT_SUPPORTED_IN_MODE, message: caught.message || '' });
      else setError(caught);
    } finally {
      setLoading(false);
    }
  }, [client, container, pageSize, currentToken, kind]);

  useEffect(() => {
    void load();
  }, [load]);

  // The picker: the tenant's containers, and the deleted ones that still have snapshots. Whoever may read snapshots but
  // not list containers picks among the containers of the snapshots, and nothing is said to be deleted.
  const loadContainers = useCallback(async () => {
    if (!client) return;
    let items = null;
    let known = null;
    try {
      const result = await client.enumerateContainers({ pageSize: CONTAINER_LIMIT });
      items = result.items ?? [];
      // Only a complete list can say a container is gone.
      const complete = result.endOfResults !== false && (result.totalCount === undefined || items.length >= result.totalCount);
      known = complete ? new Map(items.map((entry) => [entry.Name, entry.Id])) : null;
    } catch {
      // The names come from the snapshots below.
    }
    if (items) setContainers(items);
    setLive(known);
    if (items && !known) {
      setDeletedNames([]);
      return;
    }
    let names = [];
    try {
      const result = await client.listAllSnapshots({ maxResults: DELETED_LOOKUP_LIMIT });
      names = [...new Set((result.items ?? []).map((snapshot) => snapshot.ContainerName).filter(Boolean))].sort();
    } catch {
      // The list itself reports the refusal.
    }
    if (!items) setContainers(names.map((name) => ({ Name: name })));
    setDeletedNames(known ? names.filter((name) => !known.has(name)) : []);
  }, [client]);

  useEffect(() => {
    void loadContainers();
  }, [loadContainers]);

  const refreshAll = async () => {
    // The containers first, so a new one is not shown as deleted.
    await loadContainers();
    await load();
  };

  // Keep a snapshot still being captured fresh in the list.
  const capturing = (page?.items ?? []).some((snapshot) => snapshot.State === 'Capturing' || snapshot.State === 'Deleting');
  useEffect(() => {
    if (!capturing) return undefined;
    const timer = window.setInterval(() => void load(), POLL_MS);
    return () => window.clearInterval(timer);
  }, [capturing, load]);

  const chooseContainer = (value) => {
    const next = new URLSearchParams(searchParams);
    if (value) next.set('container', value);
    else next.delete('container');
    setSearchParams(next, { replace: true });
    resetPaging();
  };

  // A container chosen by URL that the tenant no longer has: its snapshots stay listed by the old name.
  const chosenGone = Boolean(container && live && !live.has(container));
  const deletedOptions = chosenGone && !deletedNames.includes(container) ? [...deletedNames, container] : deletedNames;

  // With an unknown list the container of the URL may be missing from the picker.
  const isListed = !container || chosenGone || containers.some((entry) => entry.Name === container);
  const pickable = isListed ? containers : [...containers, { Name: container }];
  const focusList = useFocusRequest(LIST_HEADING);

  const openSnapshot = async (id) => {
    try {
      const snapshot = await client.readSnapshotById(id);
      setRollbackTarget(null);
      setDetail(snapshot);
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  // The rollback's answer has only the safety snapshot's name; its record adds the time to the question.
  const undoRollback = async (safety) => {
    try {
      setRollbackTarget({ ...safety, ...(await client.readSnapshotById(safety.Id)) });
    } catch {
      setRollbackTarget(safety);
    }
  };

  const submitDelete = async () => {
    try {
      await client.deleteSnapshotById(deleteTarget.Id);
      notify(t('warden.snapshots.deleted', { name: deleteTarget.Name || deleteTarget.Id }), 'success');
      setDeleteTarget(null);
      setDetail(null);
      focusList();
      await load();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  if (refused) return <NotSupportedState answer={refused} />;

  // Without a complete list of containers nobody can say which of two containers of one name is live, so their IDs tell
  // their snapshots apart.
  const mixedId = (item) =>
    !live && page?.items.some((other) => other.ContainerName === item.ContainerName && other.ContainerId !== item.ContainerId) ? <code className="muted break-all">{item.ContainerId}</code> : null;

  const rowActions = (item) => {
    const state = containerStateOf(item, live);
    const ready = item.State === 'Ready';
    const notReady = ready ? undefined : t('warden.snapshots.notReady');
    const goneReason = state === 'earlier' ? t('warden.snapshots.earlierReason') : t('warden.snapshots.goneReason');
    const needsLive = state === 'live' ? notReady : goneReason;
    return [
      { key: 'view', label: t('common.view'), onClick: () => setDetail(item) },
      { key: 'compare', label: t('warden.snapshots.compare'), onClick: () => setCompareTarget(item), disabled: Boolean(needsLive), reason: needsLive, hidden: !permissions.admin },
      { key: 'rollback', label: t('warden.snapshots.rollback'), onClick: () => setRollbackTarget(item), disabled: Boolean(needsLive), reason: needsLive, hidden: !permissions.admin },
      { key: 'restore', label: t('warden.snapshots.restore'), onClick: () => setRestoreTarget(item), disabled: !ready, reason: notReady, hidden: !permissions.admin },
      { key: 'clone', label: t('warden.snapshots.clone'), onClick: () => setCloneSource({ snapshot: item }), disabled: !ready, reason: notReady, hidden: !permissions.clone },
      { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => setDeleteTarget(item), hidden: !permissions.delete },
    ];
  };

  // A button, so the keyboard can open the snapshot too. On a container's page the container column is hidden, so a
  // snapshot of an earlier container of that name says so here.
  const nameCell = (item) => (
    <>
      <button
        type="button"
        className="link-button break-all"
        onClick={(event) => {
          event.stopPropagation();
          setDetail(item);
        }}
      >
        <strong>{item.Name || item.Id}</strong>
      </button>
      {container && containerStateOf(item, live) === 'earlier' ? (
        <>
          {' '}
          <ContainerStateBadge state="earlier" />
        </>
      ) : null}
      {container ? <> {mixedId(item)}</> : null}
    </>
  );

  let emptyMessage = container ? t('warden.snapshots.empty') : t('warden.snapshots.allEmpty');
  if (error) emptyMessage = t('warden.snapshots.loadFailed');

  return (
    <div className="page">
      <PageHeader
        title={t('warden.snapshots.title')}
        subtitle={t('warden.snapshots.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={() => void refreshAll()} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            {container && !chosenGone && permissions.cloneLive ? (
              <button type="button" className="button-secondary" onClick={() => setCloneSource({ container })}>
                {t('warden.snapshots.cloneContainer')}
              </button>
            ) : null}
            {container && !chosenGone && permissions.create ? (
              <button type="button" className="button-primary" onClick={() => setCreateOpen(true)}>
                <PlusIcon size={16} />
                {t('warden.snapshots.create')}
              </button>
            ) : null}
          </>
        }
      />

      <p className="field-hint">{container ? t('warden.snapshots.containerHint') : t('warden.snapshots.allHint')}</p>
      {chosenGone ? <p className="field-hint">{t('warden.snapshots.goneDetail', { container })}</p> : null}

      <SnapshotErrorBanner error={error} onRetry={() => void load()} />

      {container && !chosenGone ? <SpaceCard container={container} refreshKey={refreshKey} /> : null}

      <Card
        title={container ? t('warden.snapshots.listTitle', { container }) : t('warden.snapshots.allTitle')}
        titleId={LIST_HEADING}
        help={t('warden.snapshots.listHelp')}
        actions={
          <div className="inline-filters">
            <label htmlFor="snapshot-container">
              <span>{t('search.container')}</span>
              <select id="snapshot-container" value={container} onChange={(event) => chooseContainer(event.target.value)}>
                <option value="">{t('warden.snapshots.allSnapshots')}</option>
                {pickable.map((entry) => (
                  <option key={entry.Name} value={entry.Name}>
                    {entry.Name}
                  </option>
                ))}
                {deletedOptions.map((name) => (
                  <option key={name} value={name}>
                    {t('warden.snapshots.deletedOption', { container: name })}
                  </option>
                ))}
              </select>
            </label>
            <label htmlFor="snapshot-kind">
              <span>{t('warden.snapshots.kindLabel')}</span>
              <select
                id="snapshot-kind"
                value={kind}
                onChange={(event) => {
                  setKind(event.target.value);
                  resetPaging();
                }}
              >
                <option value="">{t('warden.snapshots.anyKind')}</option>
                {SNAPSHOT_KINDS.map((value) => (
                  <option key={value} value={value}>
                    {t(`warden.snapshots.kind.${value}`)}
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
          columnsKey="warden-snapshots"
          columns={[
            { key: 'Name', label: t('common.name'), render: nameCell },
            {
              key: 'ContainerName',
              label: t('search.container'),
              defaultHidden: Boolean(container),
              render: (item) => (
                <span>
                  {item.ContainerName} <ContainerStateBadge state={containerStateOf(item, live)} /> {mixedId(item)}
                </span>
              ),
            },
            { key: 'Kind', label: t('warden.snapshots.kindLabel'), render: (item) => <KindLabel kind={item.Kind} /> },
            { key: 'State', label: t('common.status'), render: (item) => <SnapshotStateBadge state={item.State} /> },
            {
              key: 'AsOfUtc',
              label: t('warden.snapshots.asOf'),
              render: (item) => (item.AsOfUtc ? <span title={formatters.dateTime(item.AsOfUtc)}>{formatters.relative(item.AsOfUtc)}</span> : MISSING_VALUE),
            },
            { key: 'ObjectCount', label: t('containers.objects'), align: 'right', render: (item) => formatters.number(item.ObjectCount) },
            { key: 'TotalBytes', label: t('containers.size'), align: 'right', render: (item) => formatters.bytes(item.TotalBytes) },
            {
              key: 'ExclusiveBytes',
              label: t('warden.snapshots.exclusiveBytes'),
              tooltip: t('warden.snapshots.exclusiveHelp'),
              align: 'right',
              render: (item) => (item.ExclusiveBytes === null || item.ExclusiveBytes === undefined ? MISSING_VALUE : formatters.bytes(item.ExclusiveBytes)),
            },
            {
              key: 'ExpiresUtc',
              label: t('warden.snapshots.expires'),
              render: (item) => (item.ExpiresUtc ? <span title={formatters.dateTime(item.ExpiresUtc)}>{formatters.relative(item.ExpiresUtc)}</span> : <span className="muted">{t('expiry.never')}</span>),
            },
            {
              key: 'actions',
              label: '',
              style: { width: '48px' },
              render: (item) => <ActionMenu items={rowActions(item)} label={t('warden.table.actionsFor', { name: item.Name || item.Id })} />,
            },
          ]}
          items={page?.items ?? []}
          loading={loading && !page}
          emptyMessage={emptyMessage}
          rowId={(item) => item.Id}
          onRowClick={(item) => setDetail(item)}
          selectionKey={`${currentToken ?? ''}|${container}|${kind}|${pageSize}`}
          bulkDelete={{
            enabled: permissions.delete,
            deleteOne: (item) => client.deleteSnapshotById(item.Id),
            rowLabel: (item) => item.Name || item.Id,
            disabledReason: (item) => (item.State === 'Capturing' || item.State === 'Deleting' ? t('warden.snapshots.bulkBusy') : null),
            confirmDetail: (items) => deletionDetail(t, formatters, items),
            onDone: () => load(),
          }}
        />
        <div className="table-pagination">
          <span className="table-pagination-summary">{page ? t('warden.snapshots.total', { count: page.totalCount ?? 0 }) : null}</span>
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

      {container && !chosenGone && permissions.lineage ? <LineageCard key={`lineage:${container}`} container={container} refreshKey={refreshKey} live={live} /> : null}

      {container && !chosenGone ? <SchedulesCard key={container} container={container} permissions={permissions} /> : null}

      <CreateSnapshotModal
        open={createOpen}
        container={container}
        onClose={() => setCreateOpen(false)}
        onCreated={async () => {
          resetPaging();
          await refreshAll();
        }}
      />

      <SnapshotDetailModal
        snapshot={detail}
        containerState={containerStateOf(detail, live)}
        showContainerId={!live}
        permissions={permissions}
        onClose={() => setDetail(null)}
        onCompare={(snapshot) => setCompareTarget(snapshot)}
        onRollback={(snapshot) => setRollbackTarget(snapshot)}
        onRestore={(snapshot) => setRestoreTarget(snapshot)}
        onClone={(snapshot) => setCloneSource({ snapshot })}
        onDelete={(snapshot) => setDeleteTarget(snapshot)}
      />

      <CompareModal snapshot={compareTarget} onClose={() => setCompareTarget(null)} />

      {/* Keyed, so that Undo opens the dialog again for the safety snapshot and puts the focus in it. */}
      <RollbackModal
        key={`rollback:${rollbackTarget?.Id ?? ''}`}
        snapshot={rollbackTarget}
        onClose={() => setRollbackTarget(null)}
        onDone={() => void load()}
        onOpenSnapshot={(id) => void openSnapshot(id)}
        onUndo={(safety) => void undoRollback(safety)}
      />

      <RestoreModal snapshot={restoreTarget} containerState={containerStateOf(restoreTarget, live)} containers={containers} onClose={() => setRestoreTarget(null)} onRestored={() => void refreshAll()} />

      <CloneModal source={cloneSource} mayDelete={permissions.deleteContainer} onClose={() => setCloneSource(null)} onCloned={() => void refreshAll()} />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('warden.snapshots.deleteTitle')}
        message={
          deleteTarget
            ? t(containerStateOf(deleteTarget, live) === 'earlier' ? 'warden.snapshots.deleteConfirmEarlier' : 'warden.snapshots.deleteConfirm', {
                name: deleteTarget.Name || deleteTarget.Id,
                container: deleteTarget.ContainerName,
                time: formatters.dateTime(deleteTarget.AsOfUtc || deleteTarget.CreatedUtc),
              })
            : ''
        }
        detail={deleteTarget ? deletionDetail(t, formatters, [deleteTarget]) : ''}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />
    </div>
  );
}

/** The page: on a Memory-mode node, ask the node first and show its answer; otherwise the view. */
export function WardenSnapshotsView() {
  const { client, mode } = useApp();
  const memory = mode === 'Memory';
  const [answer, setAnswer] = useState(memory ? null : { supported: true });

  useEffect(() => {
    if (!memory || !client) return undefined;
    let alive = true;
    probeSnapshots(client).then((result) => alive && setAnswer(result));
    return () => {
      alive = false;
    };
  }, [client, memory]);

  if (!answer) return <LoadingState />;
  if (!answer.supported) return <NotSupportedState answer={answer} />;
  return <SnapshotsView />;
}

export default dataPlanePage(WardenSnapshotsView);
