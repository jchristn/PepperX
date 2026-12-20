/** How evenly the volumes are filled, and the plans to even them out. Every rebalance starts as a dry run. */

import React, { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import EmptyState from '@components/EmptyState.jsx';
import { Field } from '@components/FilterBar.jsx';
import { CapacityIcon, PlusIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { DISTRIBUTED_SETTINGS_ID } from '@components/DistributedStorageSettings.jsx';
import { Card, Metric } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import DryRunDialog from '@components/storage/DryRunDialog.jsx';
import { StateBadge, When } from '@components/storage/Meters.jsx';
import StoragePage from '@components/storage/StoragePage.jsx';
import { allNodes, allVolumes, orElse } from '@components/storage/loaders.js';
import { PLAN_STATES, nodeLabels } from '@utils/storage.js';
import { MISSING_VALUE } from '../i18n/formatters.js';

const planPath = (plan) => `/storage/rebalance/${encodeURIComponent(plan.Id)}`;

export default function RebalanceView() {
  const { t } = useTranslation();
  const { client, mode } = useApp();
  const formatters = useFormatters();
  const navigate = useNavigate();
  const list = useListState('storage.rebalance', ['state']);
  const [creating, setCreating] = useState(false);
  const [json, setJson] = useState(null);
  const [tolerance, setTolerance] = useState(null);
  const readOnly = mode === 'Memory';
  const paused = creating || Boolean(json);

  useEffect(() => {
    if (readOnly) return undefined;
    let active = true;
    void orElse(client.distributedSettings()).then((settings) => {
      if (active) setTolerance(settings?.rebalanceTolerancePercent ?? null);
    });
    return () => {
      active = false;
    };
  }, [client, readOnly]);

  const live = useLive(
    async () => {
      const [page, volumes, nodes] = await Promise.all([
        client.rebalancePlans({ ...list.query, state: list.filters.state }),
        allVolumes(client, { state: 'Active' }),
        orElse(allNodes(client), []),
      ]);
      return { page, volumes, nodes };
    },
    [client, list.pageKey, list.filterKey],
    { paused, isBusy: (data) => data.page.items.some((plan) => plan.State === 'Planning' || plan.State === 'Running') },
  );

  const data = live.data;
  const labels = useMemo(() => nodeLabels(data?.nodes), [data]);
  const volumes = [...(data?.volumes ?? [])].sort((a, b) => b.FillPercent - a.FillPercent);
  const fullest = volumes[0];
  const emptiest = volumes[volumes.length - 1];
  const canBalance = volumes.length > 1 && !readOnly;
  const fill = (label, volume) => (
    <Metric
      label={label}
      value={volume ? formatters.percent(volume.FillPercent / 100, 1) : MISSING_VALUE}
      note={volume ? <span className="break-all">{`${labels.get(volume.StorageNodeId) ?? volume.StorageNodeId} ${volume.Path}`}</span> : null}
    />
  );

  return (
    <StoragePage
      title={t('storage.rebalance.title')}
      subtitle={t('storage.rebalance.subtitle')}
      live={live}
      storageKey="storage.rebalance"
      paused={paused}
      actions={
        readOnly ? null : (
          <button type="button" className="button-primary" onClick={() => setCreating(true)} disabled={!canBalance}>
            <PlusIcon size={16} />
            {t('storage.rebalance.newDryRun')}
          </button>
        )
      }
    >
      {data && volumes.length < 2 && data.page.totalCount === 0 ? (
        <EmptyState icon={<CapacityIcon size={22} />} title={t('storage.rebalance.oneVolumeTitle')} message={t('storage.rebalance.oneVolume')} />
      ) : (
        <>
          <div className="metric-grid">
            {fill(t('storage.rebalance.fullest'), fullest)}
            {fill(t('storage.rebalance.emptiest'), emptiest)}
            <Metric
              label={t('storage.rebalance.tolerance')}
              value={tolerance === null ? MISSING_VALUE : formatters.percent(tolerance / 100, 0)}
              note={readOnly ? null : <Link to={`/node/settings#${DISTRIBUTED_SETTINGS_ID}`}>{t('settings.distributedChange')}</Link>}
              title={t('storage.rebalance.toleranceHint')}
            />
          </div>
          {data?.page.totalCount === 0 && !list.isFiltered ? (
            <EmptyState icon={<CapacityIcon size={22} />} title={t('storage.rebalance.emptyTitle')} message={t('storage.rebalance.empty')} />
          ) : (
            <Card title={t('storage.rebalance.plans')}>
              <div className="card-padded storage-filters">
                <Field id="plans-state" label={t('cluster.filterState')}>
                  <select id="plans-state" value={list.filters.state} onChange={(event) => list.setFilters({ state: event.target.value })}>
                    <option value="">{t('cluster.all')}</option>
                    {PLAN_STATES.map((state) => (
                      <option key={state} value={state}>
                        {t(`storage.rebalance.state.${state}`)}
                      </option>
                    ))}
                  </select>
                </Field>
              </div>
              <TableFrame
                {...list.frame}
                items={data?.page.items}
                totalRecords={data?.page.totalCount}
                rowId={(plan) => plan.Id}
                onRowClick={(plan) => navigate(planPath(plan))}
                emptyMessage={t('storage.rebalance.noMatch')}
                columns={[
                  {
                    key: 'plan',
                    label: t('storage.rebalance.plan'),
                    render: (plan) => (
                      <span className="cell-stack">
                        <Link to={planPath(plan)} onClick={(event) => event.stopPropagation()}>
                          {t('storage.rebalance.planFrom', { when: formatters.dateTime(plan.CreatedUtc) })}
                        </Link>
                        <CopyableId value={plan.Id} />
                      </span>
                    ),
                  },
                  { key: 'state', label: t('cluster.columns.state'), render: (plan) => <StateBadge group="planState" value={plan.State} /> },
                  { key: 'toMove', label: t('storage.rebalance.toMove'), align: 'right', render: (plan) => formatters.bytes(plan.TotalBytes) },
                  { key: 'moved', label: t('storage.rebalance.moved'), align: 'right', render: (plan) => formatters.bytes(plan.CompletedBytes) },
                  {
                    key: 'failed',
                    label: t('storage.jobs.failed'),
                    align: 'right',
                    render: (plan) => <span className={plan.FailedMoves > 0 ? 'text-danger' : undefined}>{formatters.number(plan.FailedMoves)}</span>,
                  },
                  { key: 'created', label: t('storage.rebalance.created'), render: (plan) => <When value={plan.CreatedUtc} /> },
                  {
                    key: 'actions',
                    label: '',
                    style: { width: '48px' },
                    render: (plan) => (
                      <ActionMenu
                        label={t('storage.rebalance.actionsFor', { plan: plan.Id })}
                        items={[
                          { key: 'view', label: t('common.view'), onClick: () => navigate(planPath(plan)) },
                          { key: 'json', label: t('common.viewJson'), onClick: () => setJson(plan) },
                        ]}
                      />
                    ),
                  },
                ]}
              />
            </Card>
          )}
        </>
      )}
      <DryRunDialog open={creating} tolerance={tolerance} onClose={() => setCreating(false)} />
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={t('storage.rebalance.plan')} id={json?.Id} value={json} />
    </StoragePage>
  );
}
