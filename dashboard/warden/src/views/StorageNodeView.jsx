/** One storage node: what it does now, what it holds, its volumes, and its recent jobs. */

import React, { useMemo, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import EmptyState from '@components/EmptyState.jsx';
import { ExternalIcon, NodeIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { Card } from '@components/PageHeader.jsx';
import { FillMeter, JobStateBadge, StateBadge, When, WorkMeter } from '@components/storage/Meters.jsx';
import StorageActionDialog, { actionItems, freeBytesElsewhere } from '@components/storage/StorageActionDialog.jsx';
import StoragePage, { CardFailed, PAGE_TITLE } from '@components/storage/StoragePage.jsx';
import VolumesTable from '@components/storage/VolumesTable.jsx';
import { allControllers, allNodes, allVolumes, byId, orElse, part } from '@components/storage/loaders.js';
import { grafanaUrl } from '@utils/observability.js';
import { extentsMissing, fillPercent, isOpenJob, jobName, nodeActions, nodeLabels, plainAddress, reasonText, timeLeft, wireText } from '@utils/storage.js';
import { MISSING_VALUE } from '../i18n/formatters.js';
import { NodeProblemBadges, focusIfLost } from './ClusterView.jsx';

const VOLUMES_HEADING = 'volumes-heading';

const jobLink = (job) => `/storage/jobs?job=${encodeURIComponent(job.Id)}`;

/** The card about a drain or a repair, in the states where there is one. */
function WorkCard({ node, host, job, health }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (node.State === 'Drained') {
    return (
      <Card title={t('storage.nodeActions.drain')}>
        <p className="card-padded">{t('storage.nodeActions.drainedCard')}</p>
      </Card>
    );
  }
  if (node.State !== 'Draining' && node.State !== 'Down') return null;
  const isDrain = node.State === 'Draining';
  const startsIn = !isDrain && node.RepairStartsUtc ? new Date(node.RepairStartsUtc).getTime() - Date.now() : 0;
  const left = job ? timeLeft(job) : null;
  const blocked = job?.ErrorCode ? reasonText(t, { code: job.ErrorCode, context: job.ErrorContext, message: job.Error }) : null;
  const isPaused = !isDrain && Boolean(health?.Repair.PausedReason);
  return (
    <Card title={isDrain ? t('storage.nodeActions.drain') : t('storage.repair.title')} actions={job ? <Link to={jobLink(job)}>{t('cluster.viewJob')}</Link> : null}>
      <div className="card-padded stack">
        {isDrain ? null : <p>{t('storage.node.hostDown', { host })}</p>}
        {isPaused ? <p>{t('storage.repair.paused')}</p> : null}
        {!isPaused && startsIn > 0 && !job ? <p>{t('storage.repair.starts', { duration: formatters.approximate(startsIn) })}</p> : null}
        {job ? (
          <>
            <WorkMeter name={jobName(t, job, { labels: new Map([[node.Id, host]]) })} percent={job.Progress} isRunning={isOpenJob(job)} wide />
            <p className="muted">
              {t('storage.nodeActions.drainProgress', {
                moved: formatters.bytes(job.CompletedBytes),
                total: formatters.bytes(job.TotalBytes),
                left: formatters.bytes(Math.max(0, job.TotalBytes - job.CompletedBytes)),
              })}{' '}
              {isOpenJob(job) && left ? t('storage.timeLeft', { duration: formatters.approximate(left) }) : null}
            </p>
          </>
        ) : null}
        {blocked ? <p className="text-warning">{blocked}</p> : null}
      </div>
    </Card>
  );
}

export default function StorageNodeView() {
  const { t } = useTranslation();
  const { id } = useParams();
  const { client, endpoint, mode, warden = false } = useApp();
  const formatters = useFormatters();
  const list = useListState('storageNode.volumes');
  const [target, setTarget] = useState(null);
  const [json, setJson] = useState(null);
  const paused = Boolean(target || json);
  const readOnly = mode === 'Memory';

  const live = useLive(
    async () => {
      const node = await client.storageNode(id);
      const [volumes, jobs, nodes, others, health, controllers] = await Promise.all([
        part(client.storageVolumes({ ...list.query, storageNodeId: id, ordering: 'KeyAscending' })),
        part(client.storageJobs({ pageSize: 10, storageNodeId: id })),
        orElse(allNodes(client), [node]),
        orElse(allVolumes(client), []),
        orElse(client.storageHealth()),
        node.IsInProcess ? orElse(allControllers(client), []) : [],
      ]);
      return { node, volumes, jobs, nodes, others, health, controllers };
    },
    [client, id, list.pageKey],
    { paused, isBusy: ({ node, jobs, others }) => node.State === 'Draining' || others.some((volume) => volume.StorageNodeId === id && volume.State === 'Draining') || Boolean(jobs.value?.items.some(isOpenJob)) },
  );

  const data = live.data;
  const node = data?.node;
  const labels = useMemo(() => nodeLabels(data ? [...data.nodes.filter((entry) => entry.Id !== data.node.Id), data.node] : []), [data]);
  const volumesById = useMemo(() => byId(data?.others ?? []), [data]);
  const host = labels.get(id) ?? id;
  const jobs = data?.jobs.value?.items ?? [];
  const workKind = node?.State === 'Draining' ? 'Drain' : 'Repair';
  const work = jobs.find((job) => job.Id === node?.DrainJobId && workKind === 'Drain') ?? jobs.find((job) => job.Kind === workKind && !job.VolumeId && isOpenJob(job)) ?? null;
  const downCount = data?.nodes.filter((entry) => entry.State === 'Down').length ?? 0;
  const domain = node?.FailureDomain;
  const reserved = data?.others.filter((volume) => volume.StorageNodeId === id).reduce((sum, volume) => sum + (volume.ReservedBytes ?? 0), 0);
  const controllerId = data?.controllers.find((member) => member.Controller?.InProcessStorageNodeId === id)?.Id;

  const open = (action) =>
    setTarget({ action, kind: 'nodes', record: node, freeElsewhere: freeBytesElsewhere(data.nodes, id), toRepair: downCount === 1 ? extentsMissing(data.health) : null });
  const items = node ? actionItems(t, nodeActions(node, { isOnly: data.nodes.length < 2, readOnly }), open) : [];
  // The action that the state asks for stands on the page; the rest are in the menu beside it.
  const usable = items.filter((item) => !item.hidden && !item.disabled);
  const main = usable.find((item) => (item.key === 'retire') === (node.State === 'Drained')) ?? usable[0];

  return (
    <StoragePage
      title={
        node ? (
          <span className="title-row">
            {host} <StateBadge group="nodeState" value={node.State} /> {node.IsInProcess ? <Badge title={t('cluster.inProcessHint')}>{t('cluster.inProcess')}</Badge> : null}
            <NodeProblemBadges node={node} />
          </span>
        ) : (
          t('cluster.columns.storageNode')
        )
      }
      subtitle={
        node ? (
          <>
            <CopyableId value={node.Id} /> {node.IsInProcess ? null : <span className="mono">{plainAddress(node.Address)}</span>}
          </>
        ) : null
      }
      breadcrumb={
        <>
          <Link to="/cluster">{t('cluster.title')}</Link> / {host}
        </>
      }
      live={live}
      storageKey="cluster"
      paused={paused}
      notFound={
        <EmptyState
          icon={<NodeIcon size={22} />}
          title={t('cluster.notFoundTitle')}
          message={t('cluster.notFound', { id })}
          action={
            <Link className="button-secondary" to="/cluster">
              {t('cluster.backToCluster')}
            </Link>
          }
        />
      }
      actions={
        node ? (
          <>
            {main ? (
              <button type="button" className={main.variant === 'danger' ? 'button-danger' : 'button-primary'} onClick={main.onClick}>
                {main.label}
              </button>
            ) : null}
            <ActionMenu
              label={t('storage.nodeActions.actionsFor', { host })}
              items={[
                ...items.filter((item) => item !== main),
                { key: 'grafana', label: t('cluster.openGrafana'), hidden: warden, onClick: () => window.open(grafanaUrl(endpoint, 'pepperx-storage-nodes', controllerId ?? id), '_blank', 'noopener') },
                { key: 'json', label: t('common.viewJson'), onClick: () => setJson({ type: t('cluster.columns.storageNode'), value: node }) },
              ]}
            />
          </>
        ) : null
      }
    >
      {node ? (
        <>
          <WorkCard node={node} host={host} job={work} health={data.health} />

          <div className="split-grid node-cards">
            <Card title={t('cluster.details')} className="node-details">
              <dl className="detail-grid card-padded">
                {domain ? (
                  <>
                    <dt>{t('cluster.domain')}</dt>
                    <dd>{[domain.Zone, domain.Rack, domain.Host].join(' / ')}</dd>
                  </>
                ) : null}
                <dt>{t('common.host')}</dt>
                <dd>{node.Hostname || MISSING_VALUE}</dd>
                <dt>{t('cluster.backend')}</dt>
                <dd>{wireText(t, 'cluster.backendName', node.Backend)}</dd>
                <dt>{t('cluster.columns.version')}</dt>
                <dd>{node.Version || MISSING_VALUE}</dd>
                <dt>{t('cluster.protocolVersion')}</dt>
                <dd>{node.ProtocolVersion || MISSING_VALUE}</dd>
                <dt>{t('cluster.columns.lastSeen')}</dt>
                <dd>
                  <When value={node.LastSeenUtc} />
                </dd>
                <dt>{t('cluster.added')}</dt>
                <dd>
                  <When value={node.CreatedUtc} />
                </dd>
                {node.LastError ? (
                  <>
                    <dt>{t('cluster.lastError')}</dt>
                    <dd className="mono">{node.LastError}</dd>
                  </>
                ) : null}
              </dl>
              {/* Warden does not know where its stack's Grafana is. */}
              {warden ? null : (
                <p className="card-padded card-link">
                  <a className="link-text" href={grafanaUrl(endpoint, 'pepperx-storage-nodes', controllerId ?? id)} target="_blank" rel="noopener noreferrer">
                    <ExternalIcon size={14} /> {t('cluster.openGrafana')}
                  </a>
                </p>
              )}
            </Card>
            <Card title={t('cluster.capacity')} className="node-capacity">
              <div className="card-padded stack">
                <FillMeter name={host} percent={fillPercent(node)} wide />
                <dl className="detail-grid">
                  <dt>{t('cluster.used')}</dt>
                  <dd>{formatters.bytes(node.UsedBytes)}</dd>
                  <dt>{t('cluster.free')}</dt>
                  <dd>{formatters.bytes(node.FreeBytes)}</dd>
                  <dt>{t('cluster.reserved')}</dt>
                  <dd>{formatters.bytes(reserved)}</dd>
                  <dt>{t('cluster.shards')}</dt>
                  <dd>{formatters.number(node.ShardCount)}</dd>
                  <dt>{t('cluster.columns.errors')}</dt>
                  <dd>{formatters.number(node.ErrorCount)}</dd>
                </dl>
              </div>
            </Card>
          </div>

          <Card title={t('storage.volumes.title')} titleId={VOLUMES_HEADING} className="node-volumes">
            {data.volumes.error ? (
              <CardFailed onRetry={() => void live.reload()} />
            ) : (
              <VolumesTable
                list={list}
                page={data.volumes.value}
                nodes={new Map([[node.Id, node]])}
                hostOf={() => host}
                volumeCount={data.others.length}
                jobs={jobs}
                showNode={false}
                readOnly={readOnly}
                onAction={(action, record) => setTarget({ action, kind: 'volumes', record, node, freeElsewhere: freeBytesElsewhere(data.others, record.Id) })}
                onJson={(value) => setJson({ type: t('storage.volumes.volume'), value })}
              />
            )}
          </Card>

          <Card title={t('cluster.recentJobs')} actions={<Link to={`/storage/jobs?node=${encodeURIComponent(id)}`}>{t('cluster.allJobs')}</Link>} className="node-jobs">
            {data.jobs.error ? (
              <CardFailed onRetry={() => void live.reload()} />
            ) : (
              <DataTable
                items={jobs}
                rowId={(job) => job.Id}
                emptyMessage={t('cluster.noJobs')}
                columns={[
                  {
                    key: 'name',
                    label: t('storage.jobs.job'),
                    render: (job) => <Link to={jobLink(job)}>{jobName(t, job, { labels, volumes: volumesById })}</Link>,
                  },
                  { key: 'state', label: t('cluster.columns.state'), render: (job) => <JobStateBadge job={job} /> },
                  { key: 'progress', label: t('storage.jobs.progress'), render: (job) => <WorkMeter name={jobName(t, job, { labels, volumes: volumesById })} percent={job.Progress} isRunning={job.State === 'Running'} /> },
                  { key: 'started', label: t('storage.jobs.started'), render: (job) => <When value={job.StartedUtc ?? job.CreatedUtc} /> },
                ]}
              />
            )}
          </Card>
        </>
      ) : null}

      <StorageActionDialog
        target={target}
        hostOf={() => host}
        onClose={() => setTarget(null)}
        onDone={async () => {
          const heading = target?.kind === 'volumes' ? VOLUMES_HEADING : PAGE_TITLE;
          await live.reload();
          focusIfLost(heading);
        }}
      />
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={json?.type} id={json?.value.Id} value={json?.value} />
    </StoragePage>
  );
}
