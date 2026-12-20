/** One rebalance plan: what it would move, the effect on the volumes, and how it runs. */

import React, { useEffect, useMemo, useState } from 'react';
import { Link, useLocation, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import EmptyState from '@components/EmptyState.jsx';
import { Field } from '@components/FilterBar.jsx';
import { AlertIcon, CapacityIcon, InfoIcon } from '@components/Icons.jsx';
import { Card, Metric } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import DryRunDialog from '@components/storage/DryRunDialog.jsx';
import { FillMeter, StateBadge, WorkMeter } from '@components/storage/Meters.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import StoragePage, { PAGE_TITLE } from '@components/storage/StoragePage.jsx';
import { allNodes, allVolumes, byId, orElse } from '@components/storage/loaders.js';
import { MOVE_STATES, errorText, nodeLabels, reasonText, timeLeft } from '@utils/storage.js';
import { MISSING_VALUE } from '../i18n/formatters.js';
import { focusIfLost } from './ClusterView.jsx';

const OLD_AFTER_MS = 3600000;

/** The emptiest and the fullest volume, at one moment. */
function FillRange({ label, min, max }) {
  const { t } = useTranslation();
  return (
    <div className="stack">
      <strong>{label}</strong>
      <span className="fill-row">
        <span className="muted">{t('storage.rebalance.emptiest')}</span>
        <FillMeter name={`${label}, ${t('storage.rebalance.emptiest')}`} percent={min} wide />
      </span>
      <span className="fill-row">
        <span className="muted">{t('storage.rebalance.fullest')}</span>
        <FillMeter name={`${label}, ${t('storage.rebalance.fullest')}`} percent={max} wide />
      </span>
    </div>
  );
}

export default function RebalancePlanView() {
  const { t } = useTranslation();
  const { id } = useParams();
  const { state: arrival } = useLocation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const list = useListState('storage.moves', ['state']);
  const [confirming, setConfirming] = useState(null);
  const [creating, setCreating] = useState(false);
  const [refusal, setRefusal] = useState(null);
  const paused = Boolean(confirming) || creating;

  const live = useLive(
    async () => {
      const plan = await client.rebalancePlan(id);
      const [moves, nodes, volumes] = await Promise.all([
        client.rebalanceMoves(id, { ...list.query, state: list.filters.state }),
        orElse(allNodes(client), []),
        orElse(allVolumes(client), []),
      ]);
      return { plan, moves, nodes, volumes };
    },
    [client, id, list.pageKey, list.filterKey],
    { paused, isBusy: ({ plan }) => plan.State === 'Planning' || plan.State === 'Running' },
  );

  const data = live.data;
  const plan = data?.plan;
  const labels = useMemo(() => nodeLabels(data?.nodes), [data]);
  const volumes = useMemo(() => byId(data?.volumes ?? []), [data]);

  // The dialog that made the plan is gone, and so is the button that opened it.
  const isArriving = Boolean(arrival?.takesFocus && plan?.Id === id);
  useEffect(() => {
    if (isArriving) focusIfLost(PAGE_TITLE);
  }, [isArriving, id]);

  const volumeName = (volumeId) => {
    const volume = volumes.get(volumeId);
    return volume ? `${labels.get(volume.StorageNodeId) ?? volume.StorageNodeId} ${volume.Path}` : volumeId;
  };

  const act = async (action, message) => {
    setRefusal(null);
    try {
      await client.rebalancePlanAction(id, action);
    } catch (caught) {
      setRefusal(caught);
      if (!confirming) notify(errorText(t, caught, { conflict: t('storage.reason.conflict') }), 'danger');
      return;
    }
    setConfirming(null);
    notify(t(`storage.rebalance.${message}`), 'success');
    await live.reload();
    // The state has other buttons now.
    focusIfLost(PAGE_TITLE);
  };
  const ask = (kind) => {
    setRefusal(null);
    setConfirming(kind);
  };

  const isBalanced = plan && plan.State !== 'Planning' && plan.TotalMoves === 0;
  const isOld = plan?.State === 'Ready' && !isBalanced && Date.now() - new Date(plan.CreatedUtc).getTime() > OLD_AFTER_MS;
  const endedUtc = plan?.CompletedUtc ?? plan?.LastUpdateUtc;
  const left = plan?.State === 'Running' ? timeLeft(plan) : null;
  const button = (key, className, onClick) => (
    <button key={key} type="button" className={className} onClick={onClick}>
      {t(`storage.rebalance.${key}`)}
    </button>
  );
  const buttons = {
    Planning: [button('cancelConfirm', 'button-secondary', () => ask('cancel'))],
    Ready: [isBalanced ? null : button('execute', 'button-primary', () => ask('execute')), button('discard', 'button-secondary', () => ask('discard'))],
    Running: [button('pause', 'button-primary', () => void act('pause', 'paused')), button('cancelConfirm', 'button-secondary', () => ask('cancel'))],
    Paused: [button('resume', 'button-primary', () => void act('resume', 'resumed')), button('cancelConfirm', 'button-secondary', () => ask('cancel'))],
    Cancelled: [button('newDryRun', 'button-secondary', () => setCreating(true))],
  };
  buttons.Completed = [
    plan?.FailedMoves > 0 ? button('retryFailed', 'button-primary', () => void act('retry', 'started')) : null,
    button('newDryRun', 'button-secondary', () => setCreating(true)),
  ];
  buttons.Failed = buttons.Completed;

  const dialogs = {
    execute: {
      title: t('storage.rebalance.executeTitle', { bytes: formatters.bytes(plan?.TotalBytes) }),
      message: t('storage.rebalance.executeMessage', { count: plan?.TotalMoves ?? 0 }),
      detail: t('storage.rebalance.executeDetail'),
      confirmLabel: t('storage.rebalance.execute'),
      onConfirm: () => act('execute', 'started'),
    },
    cancel: {
      title: t('storage.rebalance.cancelTitle'),
      message: t('storage.rebalance.cancelMessage'),
      confirmLabel: t('storage.rebalance.cancelConfirm'),
      cancelLabel: t('storage.jobs.keep'),
      onConfirm: () => act('cancel', 'cancelled'),
    },
    discard: {
      title: t('storage.rebalance.discardTitle'),
      message: t('storage.rebalance.discardMessage'),
      confirmLabel: t('storage.rebalance.discard'),
      onConfirm: () => act('cancel', 'discarded'),
    },
  };

  return (
    <StoragePage
      title={
        plan ? (
          <span className="title-row">
            {t('storage.rebalance.planFrom', { when: formatters.dateTime(plan.CreatedUtc) })} <StateBadge group="planState" value={plan.State} />
          </span>
        ) : (
          t('storage.rebalance.plan')
        )
      }
      subtitle={plan ? t(`storage.rebalance.stateText.${plan.State}`, { when: formatters.relative(plan.State === 'Ready' ? plan.CreatedUtc : endedUtc), defaultValue: plan.State }) : null}
      breadcrumb={
        <>
          <Link to="/storage/rebalance">{t('storage.rebalance.title')}</Link> / <span className="break-all">{id}</span>
        </>
      }
      live={live}
      storageKey="storage.rebalance"
      paused={paused}
      actions={plan ? buttons[plan.State] : null}
      notFound={
        <EmptyState
          icon={<CapacityIcon size={22} />}
          title={t('storage.rebalance.notFoundTitle')}
          message={t('storage.rebalance.notFound', { id })}
          action={
            <Link className="button-secondary" to="/storage/rebalance">
              {t('storage.rebalance.back')}
            </Link>
          }
        />
      }
    >
      {plan ? (
        <>
          {isOld ? (
            <div className="banner banner-info" role="note">
              <InfoIcon size={16} />
              <span>{t('storage.rebalance.old', { age: formatters.approximate(Date.now() - new Date(plan.CreatedUtc).getTime()) })}</span>
            </div>
          ) : null}
          {plan.FailedMoves > 0 ? (
            <div className="banner banner-warning" role="status">
              <AlertIcon size={16} />
              <span>{t('storage.rebalance.failedBanner', { count: plan.FailedMoves })}</span>
            </div>
          ) : null}
          {plan.State === 'Failed' && plan.Error ? <p className="mono text-danger">{plan.Error}</p> : null}

          {isBalanced ? (
            <EmptyState icon={<CapacityIcon size={22} />} title={t('storage.rebalance.balancedTitle')} message={t('storage.rebalance.balanced', { percent: formatters.percent(plan.TolerancePercent / 100, 0) })} />
          ) : null}

          {isBalanced || plan.State === 'Planning' ? null : (
            <>
              <div className="metric-grid">
                <Metric
                  label={t(plan.State === 'Ready' ? 'storage.rebalance.toMove' : 'storage.rebalance.moved')}
                  value={plan.State === 'Ready' ? formatters.bytes(plan.TotalBytes) : t('storage.usedOf', { used: formatters.bytes(plan.CompletedBytes), total: formatters.bytes(plan.TotalBytes) })}
                  note={
                    plan.State === 'Ready' ? null : (
                      <>
                        <WorkMeter name={t('storage.rebalance.title')} percent={plan.Progress} isRunning={plan.State === 'Running'} wide />
                        {plan.State === 'Running' ? (left ? t('storage.timeLeft', { duration: formatters.approximate(left) }) : t('storage.timeLeftUnknown')) : null}
                      </>
                    )
                  }
                />
                <Metric
                  label={t('storage.rebalance.moves')}
                  value={plan.State === 'Ready' ? formatters.number(plan.TotalMoves) : t('storage.usedOf', { used: formatters.number(plan.CompletedMoves), total: formatters.number(plan.TotalMoves) })}
                />
                <Metric label={t('storage.rebalance.tolerance')} value={formatters.percent(plan.TolerancePercent / 100, 0)} />
              </div>
              <Card title={t('storage.rebalance.fill')} help={t('storage.rebalance.fillHelp')}>
                <div className="split-grid card-padded">
                  <FillRange label={t('storage.rebalance.before')} min={plan.FillBeforeMinPercent} max={plan.FillBeforeMaxPercent} />
                  <FillRange label={t('storage.rebalance.after')} min={plan.FillAfterMinPercent} max={plan.FillAfterMaxPercent} />
                </div>
              </Card>
              <Card title={t('storage.rebalance.moves')}>
                <div className="card-padded storage-filters">
                  <Field id="moves-state" label={t('cluster.filterState')}>
                    <select id="moves-state" value={list.filters.state} onChange={(event) => list.setFilters({ state: event.target.value })}>
                      <option value="">{t('cluster.all')}</option>
                      {MOVE_STATES.map((state) => (
                        <option key={state} value={state}>
                          {t(`storage.rebalance.moveState.${state}`)}
                        </option>
                      ))}
                    </select>
                  </Field>
                </div>
                <TableFrame
                  {...list.frame}
                  items={data.moves.items}
                  totalRecords={data.moves.totalCount}
                  rowId={(move) => move.Id}
                  emptyMessage={t('storage.rebalance.noMoves')}
                  columns={[
                    { key: 'extent', label: t('storage.jobs.extent'), render: (move) => <CopyableId value={move.ExtentId} /> },
                    {
                      key: 'state',
                      label: t('cluster.columns.state'),
                      render: (move) => (
                        <span className="cell-stack">
                          <span title={move.State === 'Skipped' ? t('storage.rebalance.skippedHint') : undefined}>
                            <StateBadge group="moveState" value={move.State} />
                          </span>
                          {move.State === 'Failed' ? <span className="cell-note">{reasonText(t, { code: move.ErrorCode, context: move.ErrorContext, message: move.Error })}</span> : null}
                        </span>
                      ),
                    },
                    { key: 'size', label: t('storage.rebalance.size'), align: 'right', render: (move) => (move.SizeBytes === undefined ? MISSING_VALUE : formatters.bytes(move.SizeBytes)) },
                    { key: 'from', label: t('storage.rebalance.from'), render: (move) => <span className="break-all">{volumeName(move.SourceVolumeId)}</span> },
                    { key: 'to', label: t('storage.rebalance.to'), render: (move) => <span className="break-all">{volumeName(move.DestinationVolumeId)}</span> },
                  ]}
                />
              </Card>
            </>
          )}
        </>
      ) : null}

      <ConfirmModal open={Boolean(confirming)} {...dialogs[confirming]} describedBy={refusal ? 'plan-refusal' : undefined} onCancel={() => setConfirming(null)}>
        {refusal && confirming ? <DialogBanner id="plan-refusal">{errorText(t, refusal, { conflict: t('storage.reason.conflict') })}</DialogBanner> : null}
      </ConfirmModal>
      <DryRunDialog open={creating} tolerance={plan?.TolerancePercent ?? null} onClose={() => setCreating(false)} />
    </StoragePage>
  );
}
