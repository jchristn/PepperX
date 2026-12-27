/** What Home says about storage: at most one banner, the Cluster card, and lines under Needs attention. */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { AlertIcon } from '@components/Icons.jsx';
import { Metric } from '@components/PageHeader.jsx';
import { FILL_WARNING, extentsMissing, nodeLabels, verdictKey } from '@utils/storage.js';
import { RepairLine, UnavailableText } from './Verdict.jsx';
import { allControllers, allNodes, allVolumes, openJobs, orElse } from './loaders.js';

const PATHS = { overview: '/storage/overview', jobs: '/storage/jobs?state=Failed', allJobs: '/jobs?state=Failed', cluster: '/cluster', full: `/storage/volumes?minFill=${FILL_WARNING}`, volumes: '/storage/volumes' };

/** The most storage nodes that the banner names; beyond that it counts them. */
const MAX_NAMED = 3;

/** Everything that Home shows about storage, or null from a controller without these routes. Each part may be missing. */
export async function loadStorageGlance(client) {
  if (!client?.storageHealth) return null;
  const [nodes, controllers, health, volumes, failed, jobs, jobSummary] = await Promise.all([
    orElse(allNodes(client)),
    orElse(allControllers(client), []),
    orElse(client.storageHealth()),
    orElse(allVolumes(client), []),
    orElse(client.storageJobs({ state: 'Failed', pageSize: 1 })),
    orElse(openJobs(client), []),
    // The summary of every kind of job; a controller older than the jobs routes has none.
    client.jobSummary ? orElse(client.jobSummary()) : null,
  ]);
  return nodes ? { nodes, controllers, health, volumes, failedJobs: failed?.totalCount ?? 0, jobSummary, jobs } : null;
}

/** The banner to show, by severity: unavailable, at risk, storage nodes down while data lacks copies, or null. */
export function homeBanner(glance) {
  const key = verdictKey(glance?.health);
  if (!glance?.health) return null;
  if (key === 'Unavailable' || key === 'AtRisk') return key;
  return extentsMissing(glance.health) > 0 && glance.nodes.some((node) => node.State === 'Down') ? 'NodesDown' : null;
}

/** Lines for Needs attention: `{ key, message, to }`, without what the banner says already. */
export function storageAttention(t, formatters, glance) {
  if (!glance) return [];
  const { nodes, volumes, health, failedJobs, jobSummary = null } = glance;
  const banner = homeBanner(glance);
  const labels = nodeLabels(nodes);
  const items = [];
  const add = (key, message, to) => items.push({ key: `storage-${key}`, message, to });
  if (!banner && extentsMissing(health) > 0) add('degraded', t('home.attentionDegraded', { count: extentsMissing(health) }), PATHS.overview);
  for (const node of nodes) {
    const host = labels.get(node.Id);
    const to = `/cluster/storage-nodes/${encodeURIComponent(node.Id)}`;
    if (node.State === 'Suspect') add(node.Id, t('home.attentionSuspect', { host }), to);
    else if (node.State === 'Down' && !banner) {
      const isRepaired = health && extentsMissing(health) === 0 && node.RepairStartedUtc;
      add(node.Id, isRepaired ? t('home.attentionStillDown', { host }) : t('storage.node.hostDown', { host }), to);
    }
  }
  if (nodes.some((node) => node.LastErrorCode === 'ProtocolMismatch' || node.LastErrorCode === 'NotAuthorized')) add('mismatch', t('home.attentionMismatch'), PATHS.cluster);
  for (const volume of volumes) {
    const names = { volume: volume.Path, host: labels.get(volume.StorageNodeId) ?? volume.StorageNodeId };
    if (volume.DrainedByErrors && volume.State !== 'Retired') add(volume.Id, t('home.attentionVolumeDrained', names), PATHS.volumes);
    else if (volume.Health === 'Failed') add(volume.Id, t('home.attentionVolumeFailed', names), PATHS.volumes);
    else if (volume.State === 'Active' && volume.FillPercent >= FILL_WARNING) {
      add(volume.Id, t('home.attentionVolumeFull', { ...names, percent: formatters.percent(volume.FillPercent / 100, 0) }), PATHS.full);
    }
  }
  // The summary of every kind of job counts the failed storage jobs too, so it replaces their own line.
  if (jobSummary) {
    if (jobSummary.Failed > 0) add('jobs', t('home.attentionFailedJobs', { count: jobSummary.Failed }), PATHS.allJobs);
  } else if (failedJobs > 0) add('jobs', t('home.attentionJobs', { count: failedJobs }), PATHS.jobs);
  return items;
}

export function StorageBanner({ glance }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const kind = homeBanner(glance);
  if (!kind) return null;
  const extents = glance.health.Extents;
  const down = glance.nodes.filter((node) => node.State === 'Down');
  const labels = nodeLabels(glance.nodes);
  const message = {
    Unavailable: () => <UnavailableText extents={extents} />,
    AtRisk: () => t('storage.verdictText.AtRisk', { count: extents.AtRisk, bytes: formatters.bytes(extents.AtRiskBytes) }),
    NodesDown: () => (down.length === 1 ? t('home.bannerNodeDown', { host: labels.get(down[0].Id) }) : t('home.bannerNodesDown', { count: down.length })),
  }[kind]();
  const repairJob = glance.jobs.filter((job) => job.Kind === 'Repair').sort((a, b) => b.TotalBytes - a.TotalBytes)[0] ?? null;
  return (
    <div className={`banner banner-${kind === 'NodesDown' ? 'warning' : 'danger'} verdict`} role={kind === 'NodesDown' ? 'status' : 'alert'}>
      <AlertIcon size={18} />
      <div className="verdict-body">
        {kind === 'NodesDown' ? null : <strong>{t(`storage.verdict.${kind}`)}</strong>}
        {kind === 'Unavailable' ? message : <p>{message}</p>}
        {kind === 'NodesDown' || down.length === 0 ? null : (
          <p>{down.length <= MAX_NAMED ? down.map((node) => t('storage.node.hostDown', { host: labels.get(node.Id) })).join(' ') : t('home.bannerNodesDown', { count: down.length })}</p>
        )}
        <RepairLine health={glance.health} controllers={glance.controllers} repairJob={repairJob} />
        <Link to={PATHS.overview}>{t('home.bannerOpen')}</Link>
      </div>
    </div>
  );
}

/** The Cluster card. Without the storage routes it still counts controllers, from the statistics. */
export function ClusterMetric({ glance, statNodes }) {
  const { t } = useTranslation();
  const controllers = glance?.controllers.length || statNodes.length;
  const alive = glance?.controllers.length ? glance.controllers.filter((member) => member.IsHealthy).length : statNodes.filter((node) => node.IsAlive).length;
  const nodes = glance?.nodes ?? [];
  const healthy = nodes.filter((node) => node.State === 'Healthy').length;
  const isInProcess = nodes.some((node) => node.IsInProcess);
  return (
    <Metric
      label={t('home.cluster')}
      value={<Link to={PATHS.cluster}>{alive < controllers ? t('cluster.controllersAlive', { alive, total: controllers }) : t('home.clusterControllers', { count: controllers })}</Link>}
      note={nodes.length === 0 ? null : isInProcess ? t('home.clusterInProcess') : t('home.clusterStorageNodes', { healthy, total: nodes.length })}
      tone={alive < controllers || nodes.some((node) => node.State === 'Down') ? 'danger' : null}
    />
  );
}
