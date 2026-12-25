/**
 * The data protection jobs (repair, drains, re-protection, rebalancing, file cleanup): what runs, what waits and why,
 * and what failed, with the extents a job could not do. Every other kind of job is on the Jobs page, which links here.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import EmptyState from '@components/EmptyState.jsx';
import { Field, FilterActions, FilterGrid } from '@components/FilterBar.jsx';
import { ActivityIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { Card } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import JobDialog, { CancelJobDialog, jobActions, jobReason } from '@components/storage/JobDialog.jsx';
import { JobStateBadge, When, WorkMeter } from '@components/storage/Meters.jsx';
import StoragePage from '@components/storage/StoragePage.jsx';
import { allControllers, allNodes, allPolicies, allVolumes, retiredNodes, byId, orElse } from '@components/storage/loaders.js';
import { JOB_KINDS, JOB_STATES, errorText, isOpenJob, jobName, jobState, nodeLabels, timeLeft } from '@utils/storage.js';

const NO_FILTERS = { kind: '', state: '', node: '' };

export default function StorageJobsView() {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [params, setParams] = useSearchParams();
  const openId = params.get('job');
  const list = useListState('storage.jobs', Object.keys(NO_FILTERS));
  const [draft, setDraft] = useState(list.filters);
  const [json, setJson] = useState(null);
  const [cancelling, setCancelling] = useState(null);
  const paused = Boolean(openId || json || cancelling);

  useEffect(() => setDraft(list.filters), [list.filterKey]); // eslint-disable-line react-hooks/exhaustive-deps

  const live = useLive(
    async () => {
      const { kind, state, node } = list.filters;
      const [page, nodes, retired, volumes, policies, controllers] = await Promise.all([
        client.storageJobs({ ...list.query, kind, state, storageNodeId: node }),
        orElse(allNodes(client), []),
        orElse(retiredNodes(client), []),
        orElse(allVolumes(client), []),
        orElse(allPolicies(client), []),
        orElse(allControllers(client), []),
      ]);
      return { page, nodes, retired, volumes, policies, controllers };
    },
    [client, list.pageKey, list.filterKey],
    { paused, isBusy: (data) => data.page.items.some(isOpenJob) },
  );

  const data = live.data;
  const names = useMemo(
    () => ({ labels: nodeLabels([...(data?.nodes ?? []), ...(data?.retired ?? [])]), volumes: byId(data?.volumes ?? []), policies: byId(data?.policies ?? []) }),
    [data],
  );
  const controllers = useMemo(() => byId(data?.controllers ?? []), [data]);

  const openJob = (id) =>
    setParams((previous) => {
      const next = new URLSearchParams(previous);
      if (id) next.set('job', id);
      else next.delete('job');
      return next;
    });

  const retry = async (job) => {
    try {
      await client.retryStorageJob(job.Id);
      notify(t('storage.jobs.retried'), 'success');
    } catch (caught) {
      notify(errorText(t, caught, { conflict: t('storage.reason.conflict') }), 'danger');
    }
    await live.reload();
  };

  const select = (name, label, options) => (
    <Field id={`jobs-${name}`} label={label}>
      <select id={`jobs-${name}`} value={draft[name]} onChange={(event) => setDraft({ ...draft, [name]: event.target.value })}>
        <option value="">{t('cluster.all')}</option>
        {options.map(([value, text]) => (
          <option key={value} value={value}>
            {text}
          </option>
        ))}
      </select>
    </Field>
  );

  const menuFor = (job) => {
    const actions = jobActions(job);
    return [
      { key: 'view', label: t('common.view'), onClick: () => openJob(job.Id) },
      { key: 'retry', label: t('storage.jobs.retry'), disabled: actions.retry !== 'on', reason: actions.retry.off ? t(actions.retry.off) : undefined, onClick: () => void retry(job) },
      {
        key: 'cancel',
        label: t('storage.jobs.cancelConfirm'),
        variant: 'danger',
        disabled: actions.cancel !== 'on',
        reason: actions.cancel.off ? t(actions.cancel.off) : undefined,
        onClick: () => setCancelling(job),
      },
      { key: 'json', label: t('common.viewJson'), onClick: () => setJson(job) },
    ];
  };

  return (
    <StoragePage
      title={t('storage.jobs.title')}
      subtitle={t('storage.jobs.subtitle')}
      live={live}
      storageKey="storage.jobs"
      paused={paused}
      actions={<Link to="/jobs">{t('storage.jobs.allJobsLink')}</Link>}
    >
      {data && data.page.totalCount === 0 && !list.isFiltered ? (
        <EmptyState icon={<ActivityIcon size={22} />} title={t('storage.jobs.emptyTitle')} message={t('storage.jobs.empty')} />
      ) : (
        <Card title={t('storage.jobs.title')}>
          <form
            className="card-padded storage-filters"
            onSubmit={(event) => {
              event.preventDefault();
              list.setFilters(draft);
            }}
          >
            <FilterGrid>
              {select('kind', t('storage.jobs.kindFilter'), JOB_KINDS.map((kind) => [kind, t(`storage.jobs.kind.${kind}`)]))}
              {select('state', t('cluster.filterState'), JOB_STATES.map((state) => [state, t(`storage.jobs.state.${state}`)]))}
              {select('node', t('cluster.columns.storageNode'), (data?.nodes ?? []).map((node) => [node.Id, names.labels.get(node.Id)]))}
            </FilterGrid>
            <FilterActions onApply={() => list.setFilters(draft)} onClear={() => list.setFilters(NO_FILTERS)} />
          </form>
          <TableFrame
            {...list.frame}
            items={data?.page.items}
            totalRecords={data?.page.totalCount}
            rowId={(job) => job.Id}
            onRowClick={(job) => openJob(job.Id)}
            emptyMessage={t('storage.jobs.noMatch')}
            columns={[
              {
                key: 'job',
                label: t('storage.jobs.job'),
                render: (job) => (
                  <span className="cell-stack">
                    <button
                      type="button"
                      className="link-button"
                      onClick={(event) => {
                        event.stopPropagation();
                        openJob(job.Id);
                      }}
                    >
                      {jobName(t, job, names)}
                    </button>
                    <CopyableId value={job.Id} />
                  </span>
                ),
              },
              {
                key: 'state',
                label: t('cluster.columns.state'),
                render: (job) => {
                  const isWaiting = jobState(job) === 'Waiting';
                  return (
                    <span className="cell-stack">
                      <span>
                        <JobStateBadge job={job} />
                      </span>
                      {isWaiting || job.State === 'Failed' ? <span className="cell-note">{jobReason(t, job)}</span> : null}
                      {isWaiting && job.NextAttemptUtc ? <span className="cell-note">{t('storage.jobs.nextAttempt', { when: formatters.relative(job.NextAttemptUtc) })}</span> : null}
                    </span>
                  );
                },
              },
              {
                key: 'progress',
                label: t('storage.jobs.progress'),
                render: (job) => {
                  const left = job.State === 'Running' ? timeLeft(job) : null;
                  return (
                    <span className="cell-stack">
                      <WorkMeter name={jobName(t, job, names)} percent={job.Progress} isRunning={jobState(job) === 'Running'} />
                      {left ? <span className="cell-note">{t('storage.timeLeft', { duration: formatters.approximate(left) })}</span> : null}
                    </span>
                  );
                },
              },
              {
                key: 'failed',
                label: t('storage.jobs.failed'),
                align: 'right',
                render: (job) => <span className={job.FailedExtents > 0 ? 'text-danger' : undefined}>{formatters.number(job.FailedExtents)}</span>,
              },
              { key: 'started', label: t('storage.jobs.started'), render: (job) => <When value={job.StartedUtc} /> },
              {
                key: 'actions',
                label: '',
                style: { width: '48px' },
                render: (job) => <ActionMenu label={t('storage.jobs.actionsFor', { job: jobName(t, job, names) })} items={menuFor(job)} />,
              },
            ]}
          />
        </Card>
      )}
      <JobDialog id={openId} names={names} controllers={controllers} onClose={() => openJob(null)} onJson={setJson} onChanged={live.reload} />
      <CancelJobDialog job={cancelling} onClose={() => setCancelling(null)} onDone={live.reload} />
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={t('storage.jobs.job')} id={json?.Id} value={json} />
    </StoragePage>
  );
}
