/**
 * One job of any kind: how far it is in its own unit and in bytes, its payload, which controller holds its lease and
 * until when, its attempts and error, where it came from (a schedule, a parent job), and when it changed. Cancel is
 * enabled only when the server says the job can be cancelled; Retry only when the job failed.
 */

import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useLive from '@hooks/useLive.js';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import { StateBadge, When, WorkMeter } from '@components/storage/Meters.jsx';
import { errorText, wireText } from '@utils/storage.js';
import { isStorageJob, jobButtons, jobPercent } from '@utils/jobs.js';
import { MISSING_VALUE } from '../../i18n/formatters.js';

/** States in which a job may still change, so the dialog keeps reading it. */
const OPEN_STATES = ['Queued', 'Running'];

/** A term and its value in the detail grid; nothing when the value is missing and `optional` is set. */
function Row({ label, children, optional = false, present = true }) {
  if (optional && !present) return null;
  return (
    <>
      <dt>{label}</dt>
      <dd>{present ? children : <span className="muted">{MISSING_VALUE}</span>}</dd>
    </>
  );
}

export function CancelJobConfirm({ job, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  return (
    <ConfirmModal
      open={Boolean(job)}
      danger
      title={t('jobs.detail.cancelTitle')}
      message={t('jobs.detail.cancelMessage')}
      confirmLabel={t('jobs.detail.cancel')}
      cancelLabel={t('jobs.detail.keep')}
      onCancel={onClose}
      onConfirm={async () => {
        try {
          await client.cancelJob(job.Id);
          notify(t('jobs.detail.cancelled'), 'success');
        } catch (caught) {
          notify(errorText(t, caught, { conflict: t('jobs.detail.conflict') }), 'danger');
        }
        onClose();
        await onDone();
      }}
    />
  );
}

export default function JobDetailDialog({ id, kinds = [], onClose, onOpenJob, onJson, onChanged }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [cancelling, setCancelling] = useState(null);

  const live = useLive(async () => (id ? client.job(id) : null), [client, id], {
    isBusy: (job) => OPEN_STATES.includes(job?.State),
    paused: Boolean(cancelling),
  });

  if (!id) return null;
  const job = live.data?.Id === id ? live.data : null;
  const buttons = jobButtons(job);
  const kind = job ? wireText(t, 'jobs.kind', job.Kind) : '';
  const unit = job?.Unit ? wireText(t, 'jobs.unit', job.Unit) : t('jobs.detail.unitsDefault');

  const reloadAll = () => Promise.all([live.reload(), onChanged()]);

  const retry = async () => {
    try {
      await client.retryJob(id);
      notify(t('jobs.detail.retried'), 'success');
    } catch (caught) {
      notify(errorText(t, caught, { conflict: t('jobs.detail.conflict') }), 'danger');
    }
    await reloadAll();
  };

  return (
    <>
      <Modal
        open
        onClose={onClose}
        size="large"
        title={job ? t('jobs.detail.title', { kind }) : t('jobs.list.job')}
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
            <button
              type="button"
              className="button-danger"
              disabled={!buttons.cancel}
              title={buttons.cancel ? undefined : t('jobs.detail.cancelOff')}
              onClick={() => setCancelling(job)}
            >
              {t('jobs.detail.cancel')}
            </button>
            <button type="button" className="button-primary" disabled={!buttons.retry} title={buttons.retry ? undefined : t('jobs.detail.retryOff')} onClick={() => void retry()}>
              {t('jobs.detail.retry')}
            </button>
          </>
        }
      >
        <ErrorBanner error={live.error} onRetry={() => void live.reload()} />
        {!job && !live.error ? <LoadingState /> : null}
        {job ? (
          <div className="stack">
            <p className="badge-row">
              <CopyableId value={job.Id} /> <StateBadge group="jobState" value={job.State} />
            </p>
            <WorkMeter name={kind} percent={jobPercent(job)} isRunning={job.State === 'Running'} wide />
            {job.CancelRequested && OPEN_STATES.includes(job.State) ? <p className="text-warning">{t('jobs.detail.cancelRequested')}</p> : null}
            <dl className="detail-grid">
              <Row label={t('jobs.list.kind')}>{kind}</Row>
              <Row label={t('jobs.detail.units')}>
                {job.UnitsTotal > 0
                  ? t('jobs.detail.unitsOf', { done: formatters.number(job.UnitsDone ?? 0), total: formatters.number(job.UnitsTotal), unit })
                  : t('jobs.detail.unitsSoFar', { done: formatters.number(job.UnitsDone ?? 0), unit })}
              </Row>
              <Row label={t('jobs.detail.bytes')}>
                {job.BytesTotal > 0
                  ? t('jobs.detail.bytesOf', { done: formatters.bytes(job.BytesDone ?? 0), total: formatters.bytes(job.BytesTotal) })
                  : formatters.bytes(job.BytesDone ?? 0)}
              </Row>
              <Row label={t('jobs.detail.owner')} present={Boolean(job.OwnerNodeId)}>
                <CopyableId value={job.OwnerNodeId} />
              </Row>
              <Row label={t('jobs.detail.leaseEpoch')}>{formatters.number(job.LeaseEpoch ?? 0)}</Row>
              <Row label={t('jobs.detail.leaseExpires')} present={Boolean(job.LeaseExpiresUtc)}>
                <When value={job.LeaseExpiresUtc} />
              </Row>
              <Row label={t('jobs.detail.attempts')}>{formatters.number(job.Attempts ?? 0)}</Row>
              <Row label={t('jobs.detail.nextAttempt')} optional present={Boolean(job.NextAttemptUtc) && OPEN_STATES.includes(job.State)}>
                <When value={job.NextAttemptUtc} />
              </Row>
              <Row label={t('jobs.detail.error')} present={Boolean(job.Error)}>
                <span className="text-danger">{job.Error}</span>
              </Row>
              <Row label={t('jobs.detail.errorCode')} present={Boolean(job.ErrorCode)}>
                <span className="mono">{job.ErrorCode}</span>
              </Row>
              <Row label={t('jobs.detail.schedule')} present={Boolean(job.ScheduleId)}>
                <CopyableId value={job.ScheduleId} />
              </Row>
              <Row label={t('jobs.detail.parent')} present={Boolean(job.ParentJobId)}>
                <span className="badge-row">
                  <button type="button" className="link-button" onClick={() => onOpenJob(job.ParentJobId)}>
                    {t('jobs.detail.openParent')}
                  </button>
                  <CopyableId value={job.ParentJobId} />
                </span>
              </Row>
              <Row label={t('jobs.list.container')} optional present={Boolean(job.ContainerName || job.ContainerId)}>
                {job.ContainerName || <CopyableId value={job.ContainerId} />}
              </Row>
              <Row label={t('jobs.detail.object')} optional present={job.ObjectId !== null && job.ObjectId !== undefined}>
                <span className="mono">{job.ObjectId}</span>
              </Row>
              <Row label={t('jobs.detail.node')} optional present={Boolean(job.NodeId)}>
                <CopyableId value={job.NodeId} />
              </Row>
              <Row label={t('jobs.detail.priority')}>{formatters.number(job.Priority ?? 0)}</Row>
              <Row label={t('jobs.detail.created')}>
                <When value={job.CreatedUtc} />
              </Row>
              <Row label={t('jobs.detail.started')} present={Boolean(job.StartedUtc)}>
                <When value={job.StartedUtc} />
              </Row>
              <Row label={t('jobs.detail.lastUpdate')} present={Boolean(job.LastUpdateUtc)}>
                <When value={job.LastUpdateUtc} />
              </Row>
              <Row label={t('jobs.detail.completed')} present={Boolean(job.CompletedUtc)}>
                <When value={job.CompletedUtc} />
              </Row>
            </dl>
            {isStorageJob(job, kinds) ? <Link to={`/storage/jobs?job=${encodeURIComponent(job.Id)}`}>{t('jobs.detail.storageDetails')}</Link> : null}
            <h3 className="detail-heading">{t('jobs.detail.payload')}</h3>
            {job.Payload ? <JsonViewer value={job.Payload} /> : <p className="muted">{t('jobs.detail.noPayload')}</p>}
          </div>
        ) : null}
      </Modal>
      <CancelJobConfirm job={cancelling} onClose={() => setCancelling(null)} onDone={reloadAll} />
    </>
  );
}
