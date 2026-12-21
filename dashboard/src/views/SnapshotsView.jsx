/**
 * Data > Snapshots (`/data/snapshots`, archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12): every container's snapshots, those of
 * deleted containers included, with the `ContainerSnapshots` section of `/v1.0/admin/stats` above them, as Backups
 * shows its own. A snapshot opens on its container's Snapshots tab, where it can be browsed, rolled back, restored,
 * and cloned; here it can be taken and deleted.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFocusRequest from '@hooks/useFocusRequest.js';
import useFormatters from '@hooks/useFormatters.js';
import useLiveContainers from '@hooks/useLiveContainers.js';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import ActionMenu from '@components/ActionMenu.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { PlusIcon, RefreshIcon } from '@components/Icons.jsx';
import { CreateSnapshotModal, SnapshotsUnavailable } from '@components/snapshots/SnapshotDialogs.jsx';
import useDeleteDetail from '@components/snapshots/useDeleteDetail.js';
import useDeleteQuestion from '@components/snapshots/useDeleteQuestion.js';
import useSnapshotColumns from '@components/snapshots/useSnapshotColumns.jsx';
import { SNAPSHOT_KINDS, containerStateOf, isSnapshotBusy, isSnapshotsUnavailable, snapshotErrorText, snapshotPath } from '@utils/snapshots.js';

const BUSY_POLL_MS = 2000;

/** The heading of the list, which takes the focus when the row that had it is deleted. */
const LIST_HEADING = 'snapshots-list';

export default function SnapshotsView() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { client, notify, mayDelete } = useApp();
  const formatters = useFormatters();

  const [containerDraft, setContainerDraft] = useState('');
  const [containerFilter, setContainerFilter] = useState('');
  const [kind, setKind] = useState('');
  const [pageSize, setPageSize] = useState(25);
  const [tokens, setTokens] = useState([null]);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [revision, setRevision] = useState(0);
  const [stats, setStats] = useState(null);
  const [createOpen, setCreateOpen] = useState(false);
  const [deleteTarget, setDeleteTarget] = useState(null);

  const currentToken = tokens[tokens.length - 1];

  const load = useCallback(async () => {
    if (!client) return;
    setLoading(true);
    setError(null);
    try {
      setPage(
        await client.listAllSnapshots({
          maxResults: pageSize,
          continuationToken: currentToken ?? undefined,
          kind: kind || undefined,
          container: containerFilter || undefined,
        }),
      );
      client.statistics().then(setStats).catch(() => setStats(null));
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [client, pageSize, currentToken, kind, containerFilter]);

  useEffect(() => {
    void load();
  }, [load]);

  const busy = (page?.items ?? []).some(isSnapshotBusy);
  useEffect(() => {
    if (!busy) return undefined;
    const timer = window.setInterval(() => void load(), BUSY_POLL_MS);
    return () => window.clearInterval(timer);
  }, [busy, load]);

  const resetPaging = () => setTokens([null]);
  const open = (item) => navigate(snapshotPath(item.ContainerName, item.Id));
  const items = useMemo(() => page?.items ?? [], [page]);
  const known = useLiveContainers(items.map((item) => item.ContainerName), revision);
  const columns = useSnapshotColumns({
    linkTo: (item) => snapshotPath(item.ContainerName, item.Id),
    stateOf: (item) => containerStateOf(item, known(item.ContainerName)),
  });
  const describeDelete = useDeleteDetail();
  const askDelete = useDeleteQuestion();
  const refresh = () => {
    setRevision((previous) => previous + 1);
    void load();
  };

  const focusList = useFocusRequest(LIST_HEADING);
  const submitDelete = async () => {
    try {
      await client.deleteSnapshotById(deleteTarget.Id);
      notify(t('snapshots.deleted', { name: deleteTarget.Name }), 'success');
      setDeleteTarget(null);
      focusList();
      await load();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  if (isSnapshotsUnavailable(error)) {
    return (
      <div className="page">
        <PageHeader title={t('snapshots.title')} subtitle={t('snapshots.subtitle')} />
        <SnapshotsUnavailable error={error} />
      </div>
    );
  }

  const snapshotStats = stats?.ContainerSnapshots?.Applicable ? stats.ContainerSnapshots : null;

  return (
    <div className="page">
      <PageHeader
        title={t('snapshots.title')}
        subtitle={t('snapshots.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={refresh} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            <button type="button" className="button-primary" onClick={() => setCreateOpen(true)}>
              <PlusIcon size={16} />
              {t('snapshots.create')}
            </button>
          </>
        }
      />

      <p className="field-hint">{t('snapshots.pageHint')}</p>

      <ErrorBanner error={error} onRetry={() => void load()} />

      {snapshotStats ? (
        <div className="metric-grid">
          <Metric
            label={t('snapshots.count')}
            value={formatters.number(snapshotStats.SnapshotCount)}
            note={t('snapshots.readyCount', { count: snapshotStats.ReadySnapshots, formatted: formatters.number(snapshotStats.ReadySnapshots) })}
          />
          <Metric label={t('snapshots.exclusiveBytes')} value={formatters.bytes(snapshotStats.ExclusiveBytes)} title={t('snapshots.exclusiveBytesHint')} />
          <Metric label={t('backups.referencedExtents')} value={formatters.number(snapshotStats.ReferencedExtents)} />
          <Metric
            label={t('snapshots.clonesCopying')}
            value={formatters.number(snapshotStats.ClonesCopying)}
            note={t('snapshots.enabledSchedules', { count: snapshotStats.EnabledSchedules, formatted: formatters.number(snapshotStats.EnabledSchedules) })}
          />
        </div>
      ) : null}

      <Card
        title={t('snapshots.listTitle')}
        titleId={LIST_HEADING}
        help={t('snapshots.allListHelp')}
        actions={
          <div className="inline-filters">
            <label htmlFor="snapshots-filter-container">
              <span>{t('search.container')}</span>
              <ContainerNameInput
                id="snapshots-filter-container"
                aria-label={t('search.container')}
                placeholder={t('backups.allScopes')}
                value={containerDraft}
                onChange={setContainerDraft}
                onCommit={(name) => {
                  if (name === containerFilter) return;
                  setContainerFilter(name);
                  resetPaging();
                }}
              />
            </label>
            <label htmlFor="snapshots-filter-kind">
              <span>{t('snapshots.kindLabel')}</span>
              <select
                id="snapshots-filter-kind"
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
            <label htmlFor="snapshots-page-size">
              <span>{t('query.pageSize')}</span>
              <select
                id="snapshots-page-size"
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
          columnsKey="node-snapshots"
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
                    { key: 'view', label: t('common.view'), onClick: () => open(item) },
                    { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => setDeleteTarget(item), disabled: item.State === 'Deleting' },
                  ]}
                />
              ),
            },
          ]}
          items={items}
          loading={loading && !page}
          emptyMessage={error ? t('snapshots.loadFailed') : containerFilter || kind ? t('snapshots.emptyKind') : t('snapshots.emptyAll')}
          rowId={(item) => item.Id}
          onRowClick={open}
          selectionKey={`${currentToken ?? ''}|${containerFilter}|${kind}|${pageSize}`}
          bulkDelete={{
            enabled: mayDelete ? mayDelete('Snapshot') : true,
            deleteOne: (item) => client.deleteSnapshotById(item.Id),
            rowLabel: (item) => `${item.ContainerName}/${item.Name}`,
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

      <CreateSnapshotModal
        open={createOpen}
        onClose={() => setCreateOpen(false)}
        onCreated={async () => {
          resetPaging();
          await load();
        }}
      />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('snapshots.deleteTitle')}
        message={deleteTarget ? askDelete(deleteTarget, containerStateOf(deleteTarget, known(deleteTarget.ContainerName))) : ''}
        detail={deleteTarget ? describeDelete([deleteTarget]) : null}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />
    </div>
  );
}
