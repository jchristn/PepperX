/**
 * Whether stored data is safe, and what repair does about it. The verdict is always the server's `Status`; without an
 * answer it reads "cannot tell", never healthy.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { AlertIcon, CheckIcon } from '@components/Icons.jsx';
import { TONES, reasonText, repairStatus, verdictKey } from '@utils/storage.js';
import { WorkMeter } from './Meters.jsx';
import UnreadableObjectsButton from './UnreadableObjectsDialog.jsx';

/** What is lost for good, and what can be read again once its storage nodes return. */
export function UnavailableText({ extents }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const lost = extents?.Lost ?? 0;
  const waiting = (extents?.Unavailable ?? 0) - lost;
  return (
    <>
      {lost > 0 ? <p>{t('storage.verdictText.Lost', { count: lost, bytes: formatters.bytes(extents.LostBytes) })}</p> : null}
      {waiting > 0 ? <p>{t('storage.verdictText.Unavailable', { count: waiting, bytes: formatters.bytes(extents.UnavailableBytes - (extents.LostBytes ?? 0)) })}</p> : null}
      <p>
        <UnreadableObjectsButton />
      </p>
    </>
  );
}

/** The numbers behind a verdict, as a sentence. */
function VerdictText({ health, verdict }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const extents = health?.Extents;
  const numbers = {
    Degraded: [extents?.Degraded, extents?.DegradedBytes],
    AtRisk: [extents?.AtRisk, extents?.AtRiskBytes],
  }[verdict];
  if (verdict === 'Unavailable') return <UnavailableText extents={extents} />;
  return <p>{t(`storage.verdictText.${verdict}`, numbers ? { count: numbers[0], bytes: formatters.bytes(numbers[1]) } : {})}</p>;
}

/** One line about repair: why it waits, when it starts, or how far it is. */
export function RepairLine({ health, controllers, repairJob }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const status = repairStatus(health, controllers);
  if (!status) return null;
  const { Repair } = health;
  const link = repairJob ? <Link to={`/storage/jobs?job=${encodeURIComponent(repairJob.Id)}`}>{t('storage.repair.view')}</Link> : null;
  if (status.kind === 'running') {
    const leftMs = Repair.EstimatedCompletionUtc ? new Date(Repair.EstimatedCompletionUtc).getTime() - Date.now() : null;
    return (
      <div className="repair-line">
        <span>{t('storage.repair.running')}</span>
        {repairJob ? <WorkMeter name={t('storage.repair.title')} percent={repairJob.Progress} isRunning wide /> : null}
        <span>{leftMs > 0 ? t('storage.timeLeft', { duration: formatters.approximate(leftMs) }) : t('storage.timeLeftUnknown')}</span>
        {link}
      </div>
    );
  }
  return (
    <p className="repair-line">
      <span>{t(`storage.repair.${status.kind}`, status.kind === 'starts' ? { duration: formatters.approximate(status.inMs) } : {})}</span>
      {status.kind === 'blocked' ? <span>{reasonText(t, { code: Repair.BlockedReason, context: Repair.BlockedContext, message: Repair.BlockedReason })}</span> : null}
      {link}
    </p>
  );
}

/**
 * @param {object} props
 * @param {object|null} props.health From `GET /v1.0/admin/storage/health`, or null when it failed.
 * @param {object[]} props.downNodes Storage nodes that are down, with their labels.
 */
export default function Verdict({ health, controllers, downNodes = [], repairJob = null, children = null }) {
  const { t, i18n } = useTranslation();
  const key = verdictKey(health);
  // A status that this dashboard does not know must not pass for a good one.
  const isKnown = i18n.exists(`storage.verdict.${key}`);
  const verdict = isKnown ? key : 'Unknown';
  const tone = TONES.verdict[health?.Status] ?? 'warning';
  const isGood = verdict === 'Healthy';
  return (
    <section className={`banner banner-${tone} verdict`} role={tone === 'danger' ? 'alert' : 'status'} aria-atomic="false">
      {isGood ? <CheckIcon size={20} /> : <AlertIcon size={20} />}
      <div className="verdict-body">
        <h2 className="verdict-title">{t(`storage.verdict.${verdict}`)}</h2>
        {/* The counts change while repair runs; only the title and the repair state are worth saying aloud. */}
        <div aria-live="off">
          <VerdictText health={health} verdict={verdict} />
          {downNodes.map(({ id, host }) => (
            <p key={id}>
              {t('storage.node.hostDown', { host })} <Link to={`/cluster/storage-nodes/${encodeURIComponent(id)}`}>{t('storage.node.viewNode')}</Link>
            </p>
          ))}
          <RepairLine health={health} controllers={controllers} repairJob={repairJob} />
          {children}
        </div>
      </div>
    </section>
  );
}
