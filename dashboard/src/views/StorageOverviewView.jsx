/** "Is my data safe, and when will it be?": the verdict first, then space, the map, and the background checks. */

import React, { useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useLive from '@hooks/useLive.js';
import { InfoIcon } from '@components/Icons.jsx';
import { Card, Metric } from '@components/PageHeader.jsx';
import { When, WorkMeter } from '@components/storage/Meters.jsx';
import StoragePage, { CardFailed } from '@components/storage/StoragePage.jsx';
import TopologyMap from '@components/storage/TopologyMap.jsx';
import UnknownFilesDialog from '@components/storage/UnknownFilesDialog.jsx';
import Verdict from '@components/storage/Verdict.jsx';
import { allControllers, allNodes, allVolumes, byId, openJobs, orElse, part } from '@components/storage/loaders.js';
import { availableDomains, isOpenJob, lossesSurvived, nodeLabels } from '@utils/storage.js';
import { storageShape } from '@utils/storageShape.js';
import { MISSING_VALUE } from '../i18n/formatters.js';

const DISMISSED_KEY = 'pepperx.storage.raisePolicyDismissed';

function readDismissed() {
  try {
    return window.localStorage.getItem(DISMISSED_KEY) === 'true';
  } catch {
    return false;
  }
}

export default function StorageOverviewView() {
  const { t } = useTranslation();
  const { client, mode } = useApp();
  const formatters = useFormatters();
  const navigate = useNavigate();
  const [reviewing, setReviewing] = useState(false);
  const [dismissed, setDismissed] = useState(readDismissed);
  const readOnly = mode === 'Memory';

  const live = useLive(
    async () => {
      const [health, nodes, controllers, policies, jobs, volumes] = await Promise.all([
        part(client.storageHealth()),
        part(allNodes(client)),
        orElse(allControllers(client), []),
        orElse(client.protectionPolicies({ pageSize: 1, isDefault: true })),
        orElse(openJobs(client), []),
        orElse(allVolumes(client), []),
      ]);
      // With nothing to show, the failure is the page's, not a card's.
      if (health.error && nodes.error) throw health.error;
      return { health, nodes, controllers, defaultPolicy: policies?.items[0] ?? null, jobs, volumes };
    },
    [client],
    { paused: reviewing, isBusy: (data) => data.jobs.length > 0 || data.health.value?.Repair.ActiveJobs > 0 },
  );

  const data = live.data;
  const health = data?.health.value ?? null;
  const nodes = useMemo(() => data?.nodes.value ?? [], [data]);
  const labels = useMemo(() => nodeLabels(nodes), [nodes]);
  const volumesById = useMemo(() => byId(data?.volumes ?? []), [data]);
  const shape = storageShape(mode, nodes);
  const policy = data?.defaultPolicy;
  const keepsOneCopy = Boolean(policy) && lossesSurvived(policy) === 0;
  const hosts = availableDomains(nodes, 'Host');
  const repairJob = data?.jobs.filter((job) => job.Kind === 'Repair' && isOpenJob(job)).sort((a, b) => b.TotalBytes - a.TotalBytes)[0] ?? null;
  const extents = health?.Extents;
  const scrub = health?.Scrub;

  const dismiss = () => {
    setDismissed(true);
    try {
      window.localStorage.setItem(DISMISSED_KEY, 'true');
    } catch {
      // It is shown again next time; nothing else is lost.
    }
  };
  const extentMetric = (label, count, bytes, tone) => (
    <Metric
      label={label}
      title={t('storage.overview.extentsHelp')}
      value={health ? t('cluster.extents', { count }) : MISSING_VALUE}
      note={count > 0 ? formatters.bytes(bytes) : null}
      tone={count > 0 ? tone : null}
    />
  );

  return (
    <StoragePage title={t('storage.overview.title')} subtitle={t('storage.overview.subtitle')} live={live} storageKey="storage.overview" paused={reviewing}>
      <Verdict
        health={health}
        controllers={data?.controllers}
        downNodes={nodes.filter((node) => node.State === 'Down').map((node) => ({ id: node.Id, host: labels.get(node.Id) }))}
        repairJob={repairJob}
      >
        {keepsOneCopy && shape === 'SingleNode' ? <p className="verdict-note">{t('storage.overview.oneCopy')}</p> : null}
        {!keepsOneCopy && extents?.SingleCopy > 0 ? <p className="verdict-note">{t('storage.verdictText.singleCopy', { count: extents.SingleCopy })}</p> : null}
      </Verdict>

      {shape === 'ScaleOut' && hosts >= 2 && keepsOneCopy && !dismissed ? (
        <div className="banner banner-info" role="note">
          <InfoIcon size={16} />
          <span>
            {t('storage.overview.raisePolicy', { count: nodes.length })}{' '}
            <Link to={`/storage/policies?edit=${encodeURIComponent(policy.Id)}`}>{t('storage.overview.editDefault')}</Link>
          </span>
          <button type="button" className="button-secondary" onClick={dismiss}>
            {t('storage.overview.dismiss')}
          </button>
        </div>
      ) : null}

      <div className="metric-grid">
        {extentMetric(t('storage.overview.degraded'), extents?.Degraded, extents?.DegradedBytes, 'warning')}
        {extentMetric(t('storage.overview.atRisk'), extents?.AtRisk, extents?.AtRiskBytes, 'danger')}
        {extentMetric(t('storage.overview.unavailable'), extents?.Unavailable, extents?.UnavailableBytes, 'danger')}
        <Metric
          label={t('storage.overview.spaceLeft')}
          value={health ? formatters.bytes(health.Capacity.UsableFreeBytes) : MISSING_VALUE}
          note={t('storage.overview.spaceLeftNote')}
        />
      </div>

      {data?.nodes.error || nodes.length > 1 ? (
        <Card title={t('storage.overview.topology')} help={t('storage.overview.topologyHelp')}>
          {data.nodes.error ? <CardFailed onRetry={() => void live.reload()} /> : <TopologyMap nodes={nodes} labelOf={(node) => labels.get(node.Id)} />}
        </Card>
      ) : null}

      {readOnly ? null : (
        <div className="split-grid">
          <Card title={t('storage.overview.integrity')} help={t('storage.overview.integrityHelp')}>
            {scrub ? (
              <dl className="detail-grid card-padded">
                <dt>{t('storage.overview.integrityLast')}</dt>
                <dd>
                  <When value={scrub.OldestCompletedUtc} missing={t('storage.overview.integrityNever')} />
                </dd>
                <dt>{t('storage.overview.integrityRound')}</dt>
                <dd>
                  {scrub.BytesTotal > 0 ? (
                    <>
                      <WorkMeter name={t('storage.overview.integrity')} percent={(scrub.BytesVerified / scrub.BytesTotal) * 100} />{' '}
                      {t('storage.overview.integrityProgress', {
                        percent: formatters.percent(Math.floor((scrub.BytesVerified / scrub.BytesTotal) * 100) / 100, 0),
                        total: formatters.bytes(scrub.BytesTotal),
                      })}
                    </>
                  ) : (
                    MISSING_VALUE
                  )}
                </dd>
                <dt>{t('storage.overview.integrityDamaged')}</dt>
                <dd className={extents.CorruptShards > 0 ? 'text-danger' : undefined}>{formatters.number(extents.CorruptShards)}</dd>
              </dl>
            ) : (
              <CardFailed onRetry={() => void live.reload()} />
            )}
          </Card>
          <Card title={t('storage.overview.cleanup')} help={t('storage.overview.cleanupHelp')}>
            {health ? (
              <dl className="detail-grid card-padded">
                <dt>{t('storage.overview.cleanupWaiting')}</dt>
                <dd>{formatters.number(extents.PendingShardDeletes)}</dd>
                <dt>{t('storage.overview.unknownFiles')}</dt>
                <dd>
                  {t('storage.overview.unknownFilesValue', { count: health.OrphanShards, bytes: formatters.bytes(health.OrphanBytes) })}{' '}
                  {health.OrphanShards > 0 ? (
                    <button type="button" className="link-button" onClick={() => setReviewing(true)}>
                      {t('storage.overview.review')}
                    </button>
                  ) : null}
                </dd>
              </dl>
            ) : (
              <CardFailed onRetry={() => void live.reload()} />
            )}
          </Card>
        </div>
      )}

      <UnknownFilesDialog
        open={reviewing}
        nodes={nodes}
        volumes={volumesById}
        labelOf={(id) => labels.get(id) ?? id}
        onClose={() => setReviewing(false)}
        onStarted={(job) => navigate(`/storage/jobs?job=${encodeURIComponent(job.Id)}`)}
      />
    </StoragePage>
  );
}
