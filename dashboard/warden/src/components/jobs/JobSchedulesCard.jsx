/**
 * The schedules that enqueue jobs by themselves: each one on or off, its timing (every so many seconds, or a cron
 * expression), what its last run did, and when it runs next. Edit changes the timing, Reset returns the schedule to its
 * defaults, and Run now enqueues its job at once.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import DataTable from '@components/DataTable.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { Card } from '@components/PageHeader.jsx';
import { CardFailed } from '@components/storage/StoragePage.jsx';
import { StateBadge, When } from '@components/storage/Meters.jsx';
import { errorText, wireText } from '@utils/storage.js';
import { INTERVAL_LIMITS, scheduleDraft, scheduleTimingRequest } from '@utils/jobs.js';
import { MISSING_VALUE } from '../../i18n/formatters.js';

/** How often a schedule runs, as text. */
export function ScheduleTiming({ schedule }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (schedule.Cron) {
    return (
      <span className="mono" dir="ltr">
        {schedule.Cron}
      </span>
    );
  }
  if (schedule.IntervalSeconds) return t('jobs.schedules.every', { duration: formatters.ttl(schedule.IntervalSeconds) });
  return <span className="muted">{MISSING_VALUE}</span>;
}

/** The timing form: every so many seconds, or a cron expression. */
export function ScheduleTimingDialog({ schedule, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [draft, setDraft] = useState(() => scheduleDraft(schedule));
  const [fieldError, setFieldError] = useState(null);
  const [formError, setFormError] = useState(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setDraft(scheduleDraft(schedule));
    setFieldError(null);
    setFormError(null);
  }, [schedule]);

  if (!schedule) return null;
  const set = (field, value) => setDraft((previous) => ({ ...previous, [field]: value }));

  const submit = async (event) => {
    event.preventDefault();
    if (busy) return;
    const request = scheduleTimingRequest(draft);
    if (request.error) {
      setFieldError(request.error);
      return;
    }
    setFieldError(null);
    setFormError(null);
    setBusy(true);
    try {
      const saved = await client.updateJobSchedule(schedule.Id ?? schedule.Name, request.body);
      notify(t('jobs.schedules.saved', { name: schedule.Name }), 'success');
      onClose();
      await onSaved(saved);
    } catch (caught) {
      setFormError(errorText(t, caught));
    } finally {
      setBusy(false);
    }
  };

  const errorFor = (field) => (fieldError?.field === field ? t(fieldError.key, { min: INTERVAL_LIMITS.min, max: INTERVAL_LIMITS.max }) : null);

  return (
    <Modal
      open
      onClose={onClose}
      title={t('jobs.schedules.editTitle', { name: schedule.Name })}
      size="medium"
      isBusy={busy}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton type="submit" form="job-schedule-form" className="button-primary" disabled={busy}>
            {t('common.save')}
          </KeepFocusButton>
        </>
      }
    >
      <form id="job-schedule-form" noValidate onSubmit={(event) => void submit(event)}>
        <fieldset className="form-field plain-fieldset">
          <legend>{t('jobs.schedules.timing')}</legend>
          <label className="checkbox-row" htmlFor="job-schedule-mode-interval">
            <input id="job-schedule-mode-interval" type="radio" name="job-schedule-mode" checked={draft.mode === 'interval'} onChange={() => set('mode', 'interval')} />
            <span>{t('jobs.schedules.byInterval')}</span>
          </label>
          <label className="checkbox-row" htmlFor="job-schedule-mode-cron">
            <input id="job-schedule-mode-cron" type="radio" name="job-schedule-mode" checked={draft.mode === 'cron'} onChange={() => set('mode', 'cron')} />
            <span>{t('jobs.schedules.byCron')}</span>
          </label>
        </fieldset>
        {draft.mode === 'interval' ? (
          <Field id="job-schedule-interval" label={t('jobs.schedules.intervalLabel')} hint={t('jobs.schedules.intervalHint', INTERVAL_LIMITS)} error={errorFor('interval')}>
            <input
              id="job-schedule-interval"
              type="number"
              min={INTERVAL_LIMITS.min}
              max={INTERVAL_LIMITS.max}
              step="1"
              value={draft.interval}
              onChange={(event) => set('interval', event.target.value)}
            />
          </Field>
        ) : (
          <Field id="job-schedule-cron" label={t('jobs.schedules.cronLabel')} hint={t('jobs.schedules.cronHint')} error={errorFor('cron')}>
            <input id="job-schedule-cron" type="text" className="mono" spellCheck={false} value={draft.cron} onChange={(event) => set('cron', event.target.value)} />
          </Field>
        )}
        {formError ? (
          <p className="text-danger" role="alert">
            {formError}
          </p>
        ) : null}
      </form>
    </Modal>
  );
}

export default function JobSchedulesCard({ schedules, error = null, onChanged, onRetry, onOpenJob, onJson }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [editing, setEditing] = useState(null);
  const [resetting, setResetting] = useState(null);
  const [busyId, setBusyId] = useState(null);

  const keyOf = (schedule) => schedule.Id ?? schedule.Name;

  const act = async (schedule, call, success) => {
    setBusyId(keyOf(schedule));
    try {
      const answer = await call();
      notify(success(answer), 'success');
    } catch (caught) {
      notify(errorText(t, caught), 'danger');
    } finally {
      setBusyId(null);
    }
    await onChanged();
  };

  const toggle = (schedule) =>
    act(
      schedule,
      () => client.updateJobSchedule(keyOf(schedule), { Enabled: !schedule.Enabled }),
      () => t(schedule.Enabled ? 'jobs.schedules.disabledDone' : 'jobs.schedules.enabledDone', { name: schedule.Name }),
    );

  const runNow = (schedule) =>
    act(
      schedule,
      () => client.runJobSchedule(keyOf(schedule)),
      (job) => t('jobs.schedules.ran', { name: schedule.Name, id: job?.Id ?? MISSING_VALUE }),
    );

  const menuFor = (schedule) => [
    { key: 'run', label: t('jobs.schedules.runNow'), onClick: () => void runNow(schedule) },
    { key: 'edit', label: t('jobs.schedules.edit'), onClick: () => setEditing(schedule) },
    {
      key: 'reset',
      label: t('jobs.schedules.reset'),
      disabled: !schedule.Overridden,
      reason: schedule.Overridden ? undefined : t('jobs.schedules.resetOff'),
      onClick: () => setResetting(schedule),
    },
    { key: 'lastJob', label: t('jobs.schedules.lastJob'), hidden: !schedule.LastJobId, onClick: () => onOpenJob(schedule.LastJobId) },
    { key: 'json', label: t('common.viewJson'), onClick: () => onJson(schedule) },
  ];

  return (
    <Card title={t('jobs.schedules.title')} help={t('jobs.schedules.help')}>
      {error ? <CardFailed onRetry={onRetry} /> : null}
      {schedules ? (
        <DataTable
          attached
          columnsKey="jobs.schedules"
          items={schedules}
          rowId={keyOf}
          emptyMessage={t('jobs.schedules.empty')}
          columns={[
            {
              key: 'name',
              label: t('jobs.schedules.name'),
              required: true,
              render: (schedule) => (
                <span className="cell-stack">
                  <span className="mono">{schedule.Name}</span>
                  <span className="cell-note">{wireText(t, 'jobs.kind', schedule.Kind)}</span>
                </span>
              ),
            },
            {
              key: 'enabled',
              label: t('jobs.schedules.enabled'),
              render: (schedule) => (
                <label className="checkbox-row" htmlFor={`job-schedule-enabled-${keyOf(schedule)}`}>
                  <input
                    id={`job-schedule-enabled-${keyOf(schedule)}`}
                    type="checkbox"
                    checked={Boolean(schedule.Enabled)}
                    disabled={busyId === keyOf(schedule)}
                    aria-label={t('jobs.schedules.enabledLabel', { name: schedule.Name })}
                    onChange={() => void toggle(schedule)}
                  />
                  <span>{schedule.Enabled ? t('jobs.schedules.on') : t('jobs.schedules.off')}</span>
                </label>
              ),
            },
            {
              key: 'timing',
              label: t('jobs.schedules.timing'),
              render: (schedule) => (
                <span className="cell-stack">
                  <span>
                    <ScheduleTiming schedule={schedule} />
                  </span>
                  {schedule.Overridden ? (
                    <span>
                      <Badge tone="info" title={t('jobs.schedules.changedHint')}>
                        {t('jobs.schedules.changed')}
                      </Badge>
                    </span>
                  ) : null}
                </span>
              ),
            },
            {
              key: 'lastResult',
              label: t('jobs.schedules.lastResult'),
              render: (schedule) =>
                schedule.LastResult ? (
                  <span className="cell-stack">
                    <span>
                      <StateBadge group="jobState" value={schedule.LastResult} />
                    </span>
                    {schedule.LastError ? <span className="cell-note text-danger">{schedule.LastError}</span> : null}
                  </span>
                ) : (
                  <span className="muted">{t('jobs.schedules.never')}</span>
                ),
            },
            { key: 'lastRun', label: t('jobs.schedules.lastRun'), render: (schedule) => <When value={schedule.LastRunUtc} missing={t('jobs.schedules.never')} /> },
            { key: 'nextRun', label: t('jobs.schedules.nextRun'), render: (schedule) => (schedule.Enabled ? <When value={schedule.NextRunUtc} /> : <span className="muted">{t('jobs.schedules.off')}</span>) },
            { key: 'runs', label: t('jobs.schedules.runs'), align: 'right', render: (schedule) => formatters.number(schedule.Runs ?? 0) },
            {
              key: 'failures',
              label: t('jobs.schedules.failures'),
              align: 'right',
              render: (schedule) => <span className={schedule.Failures > 0 ? 'text-danger' : undefined}>{formatters.number(schedule.Failures ?? 0)}</span>,
            },
            {
              key: 'actions',
              label: '',
              required: true,
              style: { width: '48px' },
              render: (schedule) => <ActionMenu label={t('jobs.schedules.actionsFor', { name: schedule.Name })} items={menuFor(schedule)} />,
            },
          ]}
        />
      ) : null}
      <ScheduleTimingDialog schedule={editing} onClose={() => setEditing(null)} onSaved={onChanged} />
      <ConfirmModal
        open={Boolean(resetting)}
        title={t('jobs.schedules.resetTitle', { name: resetting?.Name ?? '' })}
        message={t('jobs.schedules.resetMessage')}
        confirmLabel={t('jobs.schedules.resetConfirm')}
        cancelLabel={t('common.cancel')}
        onCancel={() => setResetting(null)}
        onConfirm={async () => {
          const schedule = resetting;
          setResetting(null);
          await act(
            schedule,
            () => client.updateJobSchedule(keyOf(schedule), { Reset: true }),
            () => t('jobs.schedules.resetDone', { name: schedule.Name }),
          );
        }}
      />
    </Card>
  );
}
