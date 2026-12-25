/**
 * Every job the controllers run in the background, of every kind: folder renames, deferred deletes, expiry sweeps,
 * and the data protection jobs. The summary per kind, the jobs with their filters, one job's detail (`?job=ID`) with
 * Cancel and Retry, the schedules that enqueue jobs, and the loops that drive them. The data protection jobs also have
 * the Storage jobs page, with the extents that failed; each page links to the other.
 */

import React, { useEffect, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { Field, FilterActions, FilterGrid } from '@components/FilterBar.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { Card } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import JobDetailDialog, { CancelJobConfirm } from '@components/jobs/JobDetailDialog.jsx';
import JobSchedulesCard from '@components/jobs/JobSchedulesCard.jsx';
import JobSummaryCard from '@components/jobs/JobSummaryCard.jsx';
import LivenessCard from '@components/jobs/LivenessCard.jsx';
import { StateBadge, When, WorkMeter } from '@components/storage/Meters.jsx';
import StoragePage from '@components/storage/StoragePage.jsx';
import { part } from '@components/storage/loaders.js';
import { JOB_STATES, errorText, wireText } from '@utils/storage.js';
import { jobButtons, jobPercent, kindNames, openJobCount } from '@utils/jobs.js';
import { MISSING_VALUE } from '../i18n/formatters.js';

const NO_FILTERS = { kind: '', state: '', container: '' };

/** The value of a part of the page, or null when it failed. */
const valueOf = (result) => (result && !result.error ? result.value : null);

export default function JobsView() {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [params, setParams] = useSearchParams();
  const openId = params.get('job');
  const list = useListState('jobs.list', Object.keys(NO_FILTERS));
  const [draft, setDraft] = useState(list.filters);
  const [json, setJson] = useState(null);
  const [cancelling, setCancelling] = useState(null);
  const paused = Boolean(openId || json || cancelling);

  useEffect(() => setDraft(list.filters), [list.filterKey]); // eslint-disable-line react-hooks/exhaustive-deps

  const live = useLive(
    async () => {
      const { kind, state, container } = list.filters;
      const [page, summary, kinds, schedules, liveness] = await Promise.all([
        client.jobs({ ...list.query, kind, state, container }),
        part(client.jobSummary()),
        part(client.jobKinds()),
        part(client.jobSchedules()),
        part(client.livenessLoops()),
      ]);
      return { page, summary, kinds, schedules, liveness };
    },
    [client, list.pageKey, list.filterKey],
    { paused, isBusy: (data) => openJobCount(valueOf(data.summary)) > 0 || data.page.items.some((job) => job.State === 'Queued' || job.State === 'Running') },
  );

  const data = live.data;
  const kinds = valueOf(data?.kinds) ?? [];

  const openJob = (id) =>
    setParams((previous) => {
      const next = new URLSearchParams(previous);
      if (id) next.set('job', id);
      else next.delete('job');
      return next;
    });

  const retry = async (job) => {
    try {
      await client.retryJob(job.Id);
      notify(t('jobs.detail.retried'), 'success');
    } catch (caught) {
      notify(errorText(t, caught, { conflict: t('jobs.detail.conflict') }), 'danger');
    }
    await live.reload();
  };

  const select = (name, label, options) => (
    <Field id={`all-jobs-${name}`} label={label}>
      <select id={`all-jobs-${name}`} value={draft[name]} onChange={(event) => setDraft({ ...draft, [name]: event.target.value })}>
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
    const buttons = jobButtons(job);
    return [
      { key: 'view', label: t('common.view'), onClick: () => openJob(job.Id) },
      { key: 'retry', label: t('jobs.detail.retry'), disabled: !buttons.retry, reason: buttons.retry ? undefined : t('jobs.detail.retryOff'), onClick: () => void retry(job) },
      {
        key: 'cancel',
        label: t('jobs.detail.cancel'),
        variant: 'danger',
        disabled: !buttons.cancel,
        reason: buttons.cancel ? undefined : t('jobs.detail.cancelOff'),
        onClick: () => setCancelling(job),
      },
      { key: 'json', label: t('common.viewJson'), onClick: () => setJson({ type: t('jobs.list.job'), value: job }) },
    ];
  };

  const unitText = (job) => (job.Unit ? wireText(t, 'jobs.unit', job.Unit) : t('jobs.detail.unitsDefault'));

  return (
    <StoragePage
      title={t('jobs.title')}
      subtitle={t('jobs.subtitle')}
      live={live}
      storageKey="jobs"
      paused={paused}
      memoryNote={false}
      blockedTexts={{ refused: t('jobs.refused'), unsupported: t('jobs.unsupported') }}
      actions={<Link to="/storage/jobs">{t('jobs.storageLink')}</Link>}
    >
      <JobSummaryCard
        summary={valueOf(data?.summary)}
        error={data?.summary?.error ?? null}
        onRetry={() => void live.reload()}
        onKind={(kind) => list.setFilters({ ...NO_FILTERS, kind })}
      />
      <Card title={t('jobs.list.title')}>
        <form
          className="card-padded storage-filters"
          onSubmit={(event) => {
            event.preventDefault();
            list.setFilters(draft);
          }}
        >
          <FilterGrid>
            {select('kind', t('jobs.list.kind'), kindNames(kinds).map((kind) => [kind, wireText(t, 'jobs.kind', kind)]))}
            {select('state', t('cluster.filterState'), JOB_STATES.map((state) => [state, t(`storage.jobs.state.${state}`)]))}
            <Field id="all-jobs-container" label={t('jobs.list.container')}>
              <input
                id="all-jobs-container"
                type="text"
                spellCheck={false}
                placeholder={t('jobs.list.containerPlaceholder')}
                value={draft.container}
                onChange={(event) => setDraft({ ...draft, container: event.target.value })}
              />
            </Field>
          </FilterGrid>
          <FilterActions onApply={() => list.setFilters(draft)} onClear={() => list.setFilters(NO_FILTERS)} />
        </form>
        <TableFrame
          {...list.frame}
          items={data?.page.items}
          totalRecords={data?.page.totalCount}
          rowId={(job) => job.Id}
          onRowClick={(job) => openJob(job.Id)}
          emptyMessage={list.isFiltered ? t('jobs.list.noMatch') : t('jobs.list.empty')}
          columns={[
            {
              key: 'job',
              label: t('jobs.list.job'),
              required: true,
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
                    {wireText(t, 'jobs.kind', job.Kind)}
                  </button>
                  <CopyableId value={job.Id} />
                </span>
              ),
            },
            {
              key: 'state',
              label: t('cluster.columns.state'),
              render: (job) => (
                <span className="cell-stack">
                  <span>
                    <StateBadge group="jobState" value={job.State} />
                  </span>
                  {job.State === 'Failed' && (job.Error || job.ErrorCode) ? <span className="cell-note text-danger">{job.Error ?? job.ErrorCode}</span> : null}
                  {job.CancelRequested && (job.State === 'Queued' || job.State === 'Running') ? <span className="cell-note">{t('jobs.list.cancelRequested')}</span> : null}
                </span>
              ),
            },
            {
              key: 'progress',
              label: t('jobs.list.progress'),
              render: (job) => (
                <span className="cell-stack">
                  <WorkMeter name={wireText(t, 'jobs.kind', job.Kind)} percent={jobPercent(job)} isRunning={job.State === 'Running'} />
                  <span className="cell-note">
                    {job.UnitsTotal > 0
                      ? t('jobs.detail.unitsOf', { done: formatters.number(job.UnitsDone ?? 0), total: formatters.number(job.UnitsTotal), unit: unitText(job) })
                      : t('jobs.detail.unitsSoFar', { done: formatters.number(job.UnitsDone ?? 0), unit: unitText(job) })}
                  </span>
                </span>
              ),
            },
            { key: 'container', label: t('jobs.list.container'), render: (job) => job.ContainerName || <span className="muted">{MISSING_VALUE}</span> },
            { key: 'attempts', label: t('jobs.detail.attempts'), align: 'right', render: (job) => formatters.number(job.Attempts ?? 0) },
            { key: 'created', label: t('jobs.detail.created'), render: (job) => <When value={job.CreatedUtc} /> },
            { key: 'updated', label: t('jobs.detail.lastUpdate'), defaultHidden: true, render: (job) => <When value={job.LastUpdateUtc} /> },
            {
              key: 'actions',
              label: '',
              required: true,
              style: { width: '48px' },
              render: (job) => <ActionMenu label={t('jobs.list.actionsFor', { id: job.Id })} items={menuFor(job)} />,
            },
          ]}
        />
      </Card>
      <JobSchedulesCard
        schedules={valueOf(data?.schedules)}
        error={data?.schedules?.error ?? null}
        onChanged={live.reload}
        onRetry={() => void live.reload()}
        onOpenJob={openJob}
        onJson={(schedule) => setJson({ type: t('jobs.schedules.schedule'), value: schedule })}
      />
      <LivenessCard loops={valueOf(data?.liveness)} error={data?.liveness?.error ?? null} onRetry={() => void live.reload()} />
      <JobDetailDialog
        id={openId}
        kinds={kinds}
        onClose={() => openJob(null)}
        onOpenJob={openJob}
        onJson={(job) => setJson({ type: t('jobs.list.job'), value: job })}
        onChanged={live.reload}
      />
      <CancelJobConfirm job={cancelling} onClose={() => setCancelling(null)} onDone={live.reload} />
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={json?.type} id={json?.value?.Id} value={json?.value} />
    </StoragePage>
  );
}
