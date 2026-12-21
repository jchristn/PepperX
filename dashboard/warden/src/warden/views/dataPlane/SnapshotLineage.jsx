/**
 * A container's lineage on the Snapshots page: what it was cloned from, and the clones made from it, with the progress
 * of copies still running. A clone is an independent full copy, so lineage is history: deleting the source does not
 * touch its clones. Warden leaves out other tenants' rows.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { Badge } from '@components/Badges.jsx';
import DataTable from '@components/DataTable.jsx';
import { Card } from '@components/PageHeader.jsx';
import { MISSING_VALUE } from '../../../i18n/formatters.js';
import { CLONE_POLL_MS, CloneProgress, ContainerStateBadge, SnapshotErrorBanner, cloneTone, containerStateOf, snapshotsPath } from './SnapshotParts.jsx';

/** The snapshot a clone was made from, or that it was made from the live container (its implicit snapshot is gone). */
function sourceSnapshotName(t, clone) {
  if (clone.ImplicitSnapshot && !clone.KeepSnapshot) return t('warden.snapshots.fromLive');
  return clone.SourceSnapshotName || clone.SourceSnapshotId || MISSING_VALUE;
}

export default function LineageCard({ container, refreshKey, live }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [lineage, setLineage] = useState(null);
  const [error, setError] = useState(null);

  const load = useCallback(async () => {
    try {
      setLineage(await client.readLineage(container));
      setError(null);
    } catch (caught) {
      setError(caught);
    }
  }, [client, container]);

  useEffect(() => {
    void load();
  }, [load, refreshKey]);

  const source = lineage?.ClonedFrom ?? null;
  const clones = lineage?.Clones ?? [];
  const copying = source?.State === 'Copying' || clones.some((clone) => clone.State === 'Copying');
  useEffect(() => {
    if (!copying) return undefined;
    const timer = window.setInterval(() => void load(), CLONE_POLL_MS * 2);
    return () => window.clearInterval(timer);
  }, [copying, load]);

  const state = (clone) => <Badge tone={cloneTone(clone.State)}>{t(`warden.snapshots.cloneState.${clone.State}`, { defaultValue: clone.State })}</Badge>;
  const sourceState = containerStateOf(source && { ContainerName: source.SourceContainerName, ContainerId: source.SourceContainerId }, live);

  return (
    <Card title={t('warden.snapshots.lineageTitle')} help={t('warden.snapshots.lineageHelp')}>
      <SnapshotErrorBanner error={error} onRetry={() => void load()} />
      {!lineage && !error ? <p className="muted card-padded">{t('common.loading')}</p> : null}
      {lineage ? (
        <>
          <div className="card-padded">
            <h3 className="detail-heading">{t('warden.snapshots.clonedFrom')}</h3>
            {source ? (
              <dl className="detail-grid">
                <dt>{t('search.container')}</dt>
                <dd>
                  {sourceState !== 'live' ? (
                    <>
                      {source.SourceContainerName} <ContainerStateBadge state={sourceState} />
                    </>
                  ) : (
                    <Link to={snapshotsPath(source.SourceContainerName)}>{source.SourceContainerName}</Link>
                  )}
                </dd>
                <dt>{t('warden.snapshots.sourceSnapshot')}</dt>
                <dd>{sourceSnapshotName(t, source)}</dd>
                <dt>{t('objects.created')}</dt>
                <dd>{source.CreatedUtc ? formatters.dateTime(source.CreatedUtc) : MISSING_VALUE}</dd>
                <dt>{t('common.status')}</dt>
                <dd>{state(source)}</dd>
                <dt>{t('warden.snapshots.copied')}</dt>
                <dd>
                  <CloneProgress clone={source} />
                </dd>
              </dl>
            ) : (
              <p className="muted">{t('warden.snapshots.notAClone')}</p>
            )}
            <h3 className="detail-heading">{t('warden.snapshots.clonesTitle')}</h3>
          </div>
          <DataTable
            columnsKey="warden-container-clones"
            columns={[
              { key: 'ContainerName', label: t('search.container'), required: true, render: (item) => <Link to={snapshotsPath(item.ContainerName)}>{item.ContainerName}</Link> },
              { key: 'SourceSnapshotName', label: t('warden.snapshots.sourceSnapshot'), render: (item) => sourceSnapshotName(t, item) },
              { key: 'State', label: t('common.status'), render: state },
              { key: 'CopiedObjects', label: t('warden.snapshots.copied'), render: (item) => <CloneProgress clone={item} /> },
              { key: 'CreatedUtc', label: t('objects.created'), render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span> },
            ]}
            items={clones}
            emptyMessage={t('warden.snapshots.clonesEmpty')}
            rowId={(item) => item.ContainerId || item.ContainerName}
          />
        </>
      ) : null}
    </Card>
  );
}
