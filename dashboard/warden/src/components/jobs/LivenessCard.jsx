/**
 * The loops a controller runs all the time (heartbeat, lease renewal, job scheduler, event delivery): whether each one
 * still ticks, when it last did, and what failed. A loop with no period waits for events.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { Badge } from '@components/Badges.jsx';
import DataTable from '@components/DataTable.jsx';
import { Card } from '@components/PageHeader.jsx';
import { CardFailed } from '@components/storage/StoragePage.jsx';
import { When } from '@components/storage/Meters.jsx';
import { LIVENESS_TONES, MS_PER_SECOND } from '@utils/jobs.js';
import { wireText } from '@utils/storage.js';
import { MISSING_VALUE } from '../../i18n/formatters.js';

export function LivenessBadge({ state }) {
  const { t } = useTranslation();
  return <Badge tone={LIVENESS_TONES[state] ?? 'neutral'}>{wireText(t, 'jobs.liveness.states', state)}</Badge>;
}

export default function LivenessCard({ loops, error = null, onRetry }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return (
    <Card title={t('jobs.liveness.title')} help={t('jobs.liveness.help')}>
      {error ? <CardFailed onRetry={onRetry} /> : null}
      {loops ? (
        <DataTable
          attached
          columnsKey="jobs.liveness"
          items={loops}
          rowId={(loop) => loop.Name}
          emptyMessage={t('jobs.liveness.empty')}
          columns={[
            {
              key: 'name',
              label: t('jobs.liveness.name'),
              required: true,
              render: (loop) => (
                <span className="cell-stack">
                  <span className="mono">{loop.Name}</span>
                  <span className="cell-note">
                    {loop.ExpectedIntervalMs > 0 ? t('jobs.liveness.expected', { duration: formatters.approximate(loop.ExpectedIntervalMs) }) : t('jobs.liveness.waits')}
                  </span>
                </span>
              ),
            },
            { key: 'state', label: t('jobs.liveness.state'), render: (loop) => <LivenessBadge state={loop.State} /> },
            { key: 'lastTick', label: t('jobs.liveness.lastTick'), render: (loop) => <When value={loop.LastTickUtc} missing={t('jobs.liveness.noTick')} /> },
            {
              key: 'sinceTick',
              label: t('jobs.liveness.sinceTick'),
              align: 'right',
              render: (loop) => (loop.LastTickUtc ? formatters.approximate((loop.SecondsSinceTick ?? 0) * MS_PER_SECOND) : <span className="muted">{MISSING_VALUE}</span>),
            },
            { key: 'ticks', label: t('jobs.liveness.ticks'), align: 'right', render: (loop) => formatters.number(loop.Ticks ?? 0) },
            {
              key: 'failures',
              label: t('jobs.liveness.failures'),
              align: 'right',
              render: (loop) => <span className={loop.Failures > 0 ? 'text-danger' : undefined}>{formatters.number(loop.Failures ?? 0)}</span>,
            },
            {
              key: 'lastError',
              label: t('jobs.liveness.lastError'),
              render: (loop) => (loop.LastError ? <span className="cell-note text-danger">{loop.LastError}</span> : <span className="muted">{MISSING_VALUE}</span>),
            },
          ]}
        />
      ) : null}
    </Card>
  );
}
