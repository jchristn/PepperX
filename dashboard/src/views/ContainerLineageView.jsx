/**
 * A container's Lineage tab (`/data/containers/:container/lineage`, archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12): what it was
 * cloned from, and the clones made from it. A clone is an independent full copy, so lineage is history: deleting the
 * source does not touch its clones. While this container is still being copied, its progress is re-read from
 * `GET /containers/{c}/clone`.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useLiveContainers from '@hooks/useLiveContainers.js';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import EmptyState, { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import { Badge } from '@components/Badges.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import ContainerTabs from '@components/snapshots/ContainerTabs.jsx';
import { CLONE_POLL_MS, CloneModal, CloneProgress, SnapshotsUnavailable } from '@components/snapshots/SnapshotDialogs.jsx';
import { cloneProgress, cloneTone, containerStateOf, containerTabPath, isSnapshotsUnavailable, snapshotPath } from '@utils/snapshots.js';
import { MISSING_VALUE } from '../i18n/formatters.js';

export default function ContainerLineageView() {
  const { t } = useTranslation();
  const { container } = useParams();
  const navigate = useNavigate();
  const { client } = useApp();
  const formatters = useFormatters();

  const [lineage, setLineage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [cloneOpen, setCloneOpen] = useState(false);

  const load = useCallback(async () => {
    if (!client || !container) return;
    setLoading(true);
    setError(null);
    try {
      setLineage(await client.containerLineage(container));
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [client, container]);

  useEffect(() => {
    setLineage(null);
    void load();
  }, [load]);

  // Lineage is history: the source container, or the snapshot, may be gone by now.
  const cloned = lineage?.ClonedFrom ?? null;
  const sourceName = cloned?.SourceContainerName ?? '';
  const sourceSnapshotId = cloned?.SourceSnapshotId ?? '';
  const isSourceGone = containerStateOf({ ContainerId: cloned?.SourceContainerId }, useLiveContainers([sourceName])(sourceName)) !== 'live';
  const [isSnapshotGone, setIsSnapshotGone] = useState(false);
  useEffect(() => {
    setIsSnapshotGone(false);
    if (!client || !sourceName || !sourceSnapshotId) return undefined;
    let isCurrent = true;
    client.readSnapshot(sourceName, sourceSnapshotId).catch((caught) => {
      if (isCurrent && caught.status === 404) setIsSnapshotGone(true);
    });
    return () => {
      isCurrent = false;
    };
  }, [client, sourceName, sourceSnapshotId]);

  // This container still copying: follow its own clone record. A clone of it still copying: re-read the lineage.
  const selfCopying = lineage?.ClonedFrom?.State === 'Copying';
  const childCopying = (lineage?.Clones ?? []).some((clone) => clone.State === 'Copying');
  useEffect(() => {
    if (!selfCopying && !childCopying) return undefined;
    const timer = window.setInterval(async () => {
      if (selfCopying) {
        try {
          const clone = await client.readClone(container);
          setLineage((previous) => (previous ? { ...previous, ClonedFrom: clone } : previous));
        } catch {
          // The next tick, or Refresh, tries again.
        }
      }
      if (childCopying) void load();
    }, CLONE_POLL_MS * 2);
    return () => window.clearInterval(timer);
  }, [selfCopying, childCopying, client, container, load]);

  // Lineage goes with the container. That is an answer, not a failure to try again.
  const isGone = error?.status === 404;

  const header = (
    <PageHeader
      breadcrumb={<Link to="/data/containers">{t('nav.containers')}</Link>}
      title={t('snapshots.lineageTitle', { container })}
      subtitle={t('snapshots.lineageSubtitle')}
      actions={
        isSnapshotsUnavailable(error) ? null : (
          <>
            <button type="button" className="button-secondary" onClick={() => void load()} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            {isGone ? null : (
              <button type="button" className="button-primary" onClick={() => setCloneOpen(true)}>
                {t('snapshots.cloneLive')}
              </button>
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

  const source = cloned;
  const deletedBadge = <Badge tone="neutral">{t('snapshots.deletedBadge')}</Badge>;

  return (
    <div className="page">
      {header}
      <ContainerTabs container={container} />
      {isGone ? (
        <EmptyState
          title={t('snapshots.lineageGoneTitle', { container })}
          message={t('snapshots.lineageGoneHint')}
          action={
            <Link className="button-secondary" to={containerTabPath(container, 'snapshots')}>
              {t('snapshots.lineageGoneOpen')}
            </Link>
          }
        />
      ) : (
        <ErrorBanner error={error} onRetry={() => void load()} />
      )}

      {!lineage && loading ? <LoadingState /> : null}

      {lineage && !isGone ? (
        <>
          <Card title={t('snapshots.clonedFrom')} help={t('snapshots.clonedFromHelp')}>
            {source ? (
              <>
                <dl className="detail-grid">
                  <dt>{t('snapshots.sourceContainer')}</dt>
                  <dd>
                    {isSourceGone ? (
                      <>
                        {source.SourceContainerName} {deletedBadge}
                      </>
                    ) : (
                      <Link to={containerTabPath(source.SourceContainerName)}>{source.SourceContainerName}</Link>
                    )}
                  </dd>
                  <dt>{t('snapshots.sourceSnapshot')}</dt>
                  <dd>
                    {source.ImplicitSnapshot && !source.KeepSnapshot ? (
                      <span>
                        {t('snapshots.fromLive')} <span className="muted">({source.SourceSnapshotName || source.SourceSnapshotId})</span>
                      </span>
                    ) : isSnapshotGone ? (
                      <>
                        {source.SourceSnapshotName || source.SourceSnapshotId} {deletedBadge}
                      </>
                    ) : (
                      <Link to={snapshotPath(source.SourceContainerName, source.SourceSnapshotId)}>{source.SourceSnapshotName || source.SourceSnapshotId}</Link>
                    )}
                  </dd>
                  <dt>{t('objects.created')}</dt>
                  <dd>{formatters.dateTime(source.CreatedUtc)}</dd>
                  <dt>{t('backups.completed')}</dt>
                  <dd>{source.CompletedUtc ? formatters.dateTime(source.CompletedUtc) : MISSING_VALUE}</dd>
                </dl>
                <div className="card-padded">
                  <CloneProgress clone={source} />
                </div>
              </>
            ) : (
              <EmptyState title={t('snapshots.notAClone')} message={t('snapshots.notACloneHint')} />
            )}
          </Card>

          <Card title={t('snapshots.clonesTitle')} help={t('snapshots.clonesHelp')}>
            <DataTable
              columnsKey="container-clones"
              columns={[
                {
                  key: 'ContainerName',
                  label: t('search.container'),
                  required: true,
                  render: (item) => (
                    <Link to={containerTabPath(item.ContainerName)} onClick={(event) => event.stopPropagation()}>
                      <strong>{item.ContainerName}</strong>
                    </Link>
                  ),
                },
                {
                  key: 'SourceSnapshotName',
                  label: t('snapshots.sourceSnapshot'),
                  render: (item) => (item.ImplicitSnapshot && !item.KeepSnapshot ? t('snapshots.fromLive') : item.SourceSnapshotName || item.SourceSnapshotId),
                },
                {
                  key: 'State',
                  label: t('common.status'),
                  render: (item) => (
                    <>
                      <Badge tone={cloneTone(item.State)}>{t(`snapshots.cloneState.${item.State}`, { defaultValue: item.State })}</Badge>
                      {item.State === 'Copying' ? <span className="muted"> {formatters.percent(cloneProgress(item))}</span> : null}
                    </>
                  ),
                },
                {
                  key: 'CopiedObjects',
                  label: t('snapshots.copiedColumn'),
                  align: 'right',
                  render: (item) => t('snapshots.copied', { copied: formatters.number(item.CopiedObjects), total: formatters.number(item.TotalObjects) }),
                },
                { key: 'CopiedBytes', label: t('containers.size'), align: 'right', render: (item) => formatters.bytes(item.CopiedBytes) },
                {
                  key: 'FailedObjects',
                  label: t('backups.failedObjects'),
                  align: 'right',
                  defaultHidden: true,
                  render: (item) => <span className={item.FailedObjects > 0 ? 'text-danger' : ''}>{formatters.number(item.FailedObjects)}</span>,
                },
                {
                  key: 'CreatedUtc',
                  label: t('objects.created'),
                  render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span>,
                },
              ]}
              items={lineage.Clones ?? []}
              loading={false}
              emptyMessage={t('snapshots.clonesEmpty')}
              rowId={(item) => item.ContainerId || item.ContainerName}
              onRowClick={(item) => navigate(containerTabPath(item.ContainerName, 'lineage'))}
            />
          </Card>
        </>
      ) : null}

      <CloneModal open={cloneOpen} container={container} onClose={() => setCloneOpen(false)} onDone={() => void load()} />
    </div>
  );
}
