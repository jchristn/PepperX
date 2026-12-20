/** One storage job: how far it is, why it waits or failed, and the extents that it could not do. */

import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useLive from '@hooks/useLive.js';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import Modal from '@components/Modal.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { errorText, isOpenJob, jobName, jobState, reasonText, timeLeft } from '@utils/storage.js';
import { JobStateBadge, When, WorkMeter } from './Meters.jsx';
import { DialogBanner } from './StorageActionDialog.jsx';
import UnreadableObjectsButton from './UnreadableObjectsDialog.jsx';

/** What a job says when there is too little left to copy from. */
const UNREADABLE_CODES = ['ExtentLost', 'SourceUnavailable'];

/** Why a job waits or failed, or null. */
export function jobReason(t, job) {
  if (!job.ErrorCode && !job.Error) return null;
  return reasonText(t, { code: job.ErrorCode, context: job.ErrorContext, message: job.Error });
}

/** Whether a job can be cancelled or tried again, with the reason when it cannot. */
export function jobActions(job) {
  const off = { Repair: 'cancelOffRepair', Drain: 'cancelOffDrain', Rebalance: 'cancelOffRebalance' }[job.Kind];
  const canRetry = job.Kind !== 'Rebalance' && (job.State === 'Failed' || (job.FailedExtents > 0 && !isOpenJob(job)));
  return {
    cancel: !isOpenJob(job) ? { off: 'storage.jobs.cancelOffDone' } : off ? { off: `storage.jobs.${off}` } : 'on',
    retry: canRetry ? 'on' : { off: 'storage.jobs.retryOff' },
  };
}

export function CancelJobDialog({ job, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [refusal, setRefusal] = useState(null);
  useEffect(() => setRefusal(null), [job]);
  return (
    <ConfirmModal
      open={Boolean(job)}
      danger
      title={t('storage.jobs.cancelTitle')}
      message={t('storage.jobs.cancelMessage')}
      confirmLabel={t('storage.jobs.cancelConfirm')}
      cancelLabel={t('storage.jobs.keep')}
      describedBy={refusal ? 'cancel-job-refusal' : undefined}
      onCancel={onClose}
      onConfirm={async () => {
        try {
          await client.cancelStorageJob(job.Id);
        } catch (caught) {
          setRefusal(caught);
          return;
        }
        notify(t('storage.jobs.cancelled'), 'success');
        onClose();
        await onDone();
      }}
    >
      {refusal ? <DialogBanner id="cancel-job-refusal">{errorText(t, refusal, { conflict: t('storage.reason.conflict') })}</DialogBanner> : null}
    </ConfirmModal>
  );
}

export default function JobDialog({ id, names, controllers, onClose, onJson, onChanged }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [cancelling, setCancelling] = useState(null);

  useEffect(() => setPageNumber(1), [id]);

  const live = useLive(
    async () => {
      if (!id) return null;
      const job = await client.storageJob(id);
      const failures = job.FailedExtents > 0 ? await client.storageJobs({ parentJobId: id, state: 'Failed', pageSize, skip: (pageNumber - 1) * pageSize }) : null;
      return { job, failures };
    },
    [client, id, pageNumber, pageSize],
    { isBusy: (data) => isOpenJob(data.job), paused: Boolean(cancelling) },
  );

  if (!id) return null;
  const job = live.data?.job.Id === id ? live.data.job : null;
  const failures = live.data?.failures;
  const name = job ? jobName(t, job, names) : t('storage.jobs.job');
  const actions = job ? jobActions(job) : null;
  const left = job && isOpenJob(job) ? timeLeft(job) : null;
  const runByHost = controllers.get(job?.NodeId)?.Hostname;
  const reason = job ? jobReason(t, job) : null;

  const retry = async () => {
    try {
      await client.retryStorageJob(id);
      notify(t('storage.jobs.retried'), 'success');
      await Promise.all([live.reload(), onChanged()]);
    } catch (caught) {
      notify(errorText(t, caught, { conflict: t('storage.reason.conflict') }), 'danger');
    }
  };

  return (
    <>
      <Modal
        open
        onClose={onClose}
        size="large"
        title={name}
        footer={
          <>
            {job ? (
              <button type="button" className="button-secondary" onClick={() => onJson(job)}>
                {t('common.viewJson')}
              </button>
            ) : null}
            <button type="button" className="button-secondary" onClick={onClose}>
              {t('common.close')}
            </button>
            {actions?.cancel === 'on' ? (
              <button type="button" className="button-danger" onClick={() => setCancelling(job)}>
                {t('storage.jobs.cancelConfirm')}
              </button>
            ) : null}
            {actions?.retry === 'on' ? (
              <button type="button" className="button-primary" onClick={() => void retry()}>
                {t('storage.jobs.retry')}
              </button>
            ) : null}
          </>
        }
      >
        <ErrorBanner error={live.error} onRetry={() => void live.reload()} />
        {!job && !live.error ? <LoadingState /> : null}
        {job ? (
          <div className="stack">
            <p className="badge-row">
              <CopyableId value={job.Id} /> <JobStateBadge job={job} />
            </p>
            <WorkMeter name={name} percent={job.Progress} isRunning={jobState(job) === 'Running'} wide />
            {/* A job starts by counting; until it has, there is nothing to be a part of. */}
            {job.TotalExtents > 0 ? (
              <p>
                {t('storage.jobs.items', {
                  done: job.CompletedExtents,
                  count: job.TotalExtents,
                  doneBytes: formatters.bytes(job.CompletedBytes),
                  totalBytes: formatters.bytes(job.TotalBytes),
                })}{' '}
                {left ? t('storage.timeLeft', { duration: formatters.approximate(left) }) : null}
              </p>
            ) : null}
            {reason ? (
              <p className={job.State === 'Failed' ? 'text-danger' : 'text-warning'}>
                {reason} {UNREADABLE_CODES.includes(job.ErrorCode) ? <UnreadableObjectsButton /> : null}
              </p>
            ) : null}
            <dl className="detail-grid">
              <dt>{t('storage.jobs.started')}</dt>
              <dd>
                <When value={job.StartedUtc} />
              </dd>
              {job.CompletedUtc ? (
                <>
                  <dt>{t('storage.jobs.finished')}</dt>
                  <dd>
                    <When value={job.CompletedUtc} />
                  </dd>
                </>
              ) : null}
              {jobState(job) === 'Waiting' && job.NextAttemptUtc ? (
                <>
                  <dt>{t('storage.jobs.waiting')}</dt>
                  <dd>{t('storage.jobs.nextAttempt', { when: formatters.relative(job.NextAttemptUtc) })}</dd>
                </>
              ) : null}
              {job.NodeId ? (
                <>
                  <dt>{t('storage.jobs.runBy')}</dt>
                  <dd className="badge-row">
                    {runByHost ? <span>{runByHost}</span> : null}
                    {/* Two controllers on one machine have the same host name. */}
                    <CopyableId value={job.NodeId} />
                  </dd>
                </>
              ) : null}
              <dt>{t('storage.jobs.attempts')}</dt>
              <dd>{formatters.number(job.Attempts)}</dd>
            </dl>
            {job.Kind === 'Rebalance' && job.RebalancePlanId ? (
              <Link to={`/storage/rebalance/${encodeURIComponent(job.RebalancePlanId)}`}>{t('storage.rebalance.viewPlan')}</Link>
            ) : null}
            {failures ? (
              <>
                <h3 className="detail-heading">{t('storage.jobs.failures', { count: job.FailedExtents })}</h3>
                <TableFrame
                  items={failures.items}
                  totalRecords={failures.totalCount}
                  pageNumber={pageNumber}
                  pageSize={pageSize}
                  onPageChange={setPageNumber}
                  onPageSizeChange={(size) => {
                    setPageSize(size);
                    setPageNumber(1);
                  }}
                  autoRefresh={false}
                  rowId={(item) => item.Id}
                  emptyMessage={t('common.none')}
                  columns={[
                    { key: 'extent', label: t('storage.jobs.extent'), render: (item) => <CopyableId value={item.ExtentId} /> },
                    { key: 'reason', label: t('storage.jobs.reason'), render: (item) => jobReason(t, item) },
                    { key: 'last', label: t('storage.jobs.lastAttempt'), render: (item) => <When value={item.LastUpdateUtc} /> },
                  ]}
                />
              </>
            ) : null}
          </div>
        ) : null}
      </Modal>
      <CancelJobDialog job={cancelling} onClose={() => setCancelling(null)} onDone={() => Promise.all([live.reload(), onChanged()])} />
    </>
  );
}
