/**
 * Release an open file or a lock, or everything one client holds: what is released, what the client notices, an optional
 * reason, and then the outcome of each. The release waits up to about 10 seconds for the server that serves the client.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { Badge } from '@components/Badges.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import { REASON_MAX, afterReleaseKey, clientLabel, fileLabel, holdDetails, protocolName } from '@utils/fileHolds.js';

/** Files named in the dialog; the rest are a count. */
const SHOWN = 50;

const OUTCOME_TONES = { Released: 'success', Pending: 'warning', Failed: 'danger' };

function HoldList({ rows, total }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return (
    <>
      <ul className="bulk-result-list is-holds">
        {rows.map(({ hold, outcome = null, message = null }) => (
          <li key={hold.Id}>
            {outcome ? <Badge tone={OUTCOME_TONES[outcome]}>{t(`fileHolds.outcome.${outcome}`)}</Badge> : null}
            <span>{t(`fileHolds.kinds.${hold.Kind}`)}</span>
            <span className="mono">{fileLabel(t, hold)}</span>
            {message ? <span className="muted">{message}</span> : null}
          </li>
        ))}
      </ul>
      {total > rows.length ? <p className="muted">{t('fileHolds.more', { total: formatters.number(total - rows.length) })}</p> : null}
    </>
  );
}

/**
 * @param {object} props
 * @param {{ hold: object, wholeClient: boolean }} props.target
 * @param {{ list: Function, release: Function }} props.source See `FileHolds`.
 * @param {() => void} props.onAttempted Something may have been released: list again.
 */
export default function ReleaseHoldsDialog({ target, source, onAttempted, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { hold, wholeClient } = target;
  const [held, setHeld] = useState(null);
  const [heldError, setHeldError] = useState(null);
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [refusal, setRefusal] = useState(null);
  const [gone, setGone] = useState(false);
  const [result, setResult] = useState(null);

  // The page may show a part of it: filters and paging.
  useEffect(() => {
    if (!wholeClient) return undefined;
    let isCurrent = true;
    source.list({ clientId: hold.ClientId, pageSize: SHOWN, skip: 0 }).then(
      (page) => {
        if (!isCurrent) return;
        setHeld(page);
        setGone(page.totalCount === 0);
      },
      (caught) => isCurrent && setHeldError(caught),
    );
    return () => {
      isCurrent = false;
    };
  }, [source, hold, wholeClient]);

  const release = async () => {
    setBusy(true);
    setRefusal(null);
    try {
      const id = wholeClient ? { ClientId: hold.ClientId } : { Id: hold.Id };
      setResult(await source.release({ ...id, ...(reason.trim() ? { Reason: reason.trim() } : {}) }));
      onAttempted();
    } catch (caught) {
      if (caught.status === 404 && !caught.isMissingRoute) {
        setGone(true);
        onAttempted();
      } else if (caught.isNetworkError || caught.status >= 502) {
        // The answer was lost, not necessarily the release.
        setRefusal(t('fileHolds.outcomeUnknown'));
        onAttempted();
      } else {
        setRefusal(caught.message || t('common.error'));
      }
    } finally {
      setBusy(false);
    }
  };

  const client = clientLabel(hold);
  const isAsking = !result && !gone;
  const after = afterReleaseKey(hold, wholeClient);
  const hasOpens = wholeClient || hold.Kind === 'Open';
  const title = wholeClient ? t('fileHolds.releaseClientTitle') : t(hold.Kind === 'Open' ? 'fileHolds.releaseOpenTitle' : 'fileHolds.releaseLockTitle');

  return (
    <Modal
      open
      onClose={onClose}
      isBusy={busy}
      title={title}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {isAsking ? t('common.cancel') : t('common.close')}
          </button>
          {isAsking ? (
            <KeepFocusButton className="button-danger" onClick={() => void release()} disabled={busy || (wholeClient && !held)} aria-describedby={refusal ? 'release-refusal' : undefined}>
              {busy ? t('fileHolds.releasing') : t('fileHolds.release')}
            </KeepFocusButton>
          ) : null}
        </>
      }
    >
      <div className="stack">
        {refusal ? <DialogBanner id="release-refusal">{refusal}</DialogBanner> : null}
        {gone ? <p role="status">{t('fileHolds.gone')}</p> : null}

        {result ? (
          <>
            <p role="status">
              {t('fileHolds.resultCounts', { released: formatters.number(result.Released), pending: formatters.number(result.Pending), failed: formatters.number(result.Failed) })}
            </p>
            {result.Pending > 0 ? <p>{t('fileHolds.pendingHint')}</p> : null}
            <HoldList rows={result.Items.slice(0, SHOWN).map((item) => ({ hold: item.Hold, outcome: item.Outcome, message: item.Message }))} total={result.Items.length} />
          </>
        ) : null}

        {isAsking ? (
          <>
            <dl className="detail-grid">
              <dt>{t('fileHolds.client')}</dt>
              <dd className="mono break-all">{client}</dd>
              <dt>{t('fileHolds.protocol')}</dt>
              <dd>{protocolName(hold)}</dd>
              {wholeClient ? null : (
                <>
                  <dt>{t('fileHolds.file')}</dt>
                  <dd className="mono break-all">{fileLabel(t, hold)}</dd>
                  <dt>{t(hold.Kind === 'Open' ? 'fileHolds.accessLabel' : 'fileHolds.rangesLabel')}</dt>
                  <dd>
                    {holdDetails(t, formatters, hold).map((line, index) => (
                      // eslint-disable-next-line react/no-array-index-key
                      <div key={index}>{line}</div>
                    ))}
                  </dd>
                </>
              )}
            </dl>
            {wholeClient ? (
              <div>
                {heldError ? <DialogBanner>{heldError.isNetworkError ? t('errors.unreachable') : heldError.message}</DialogBanner> : null}
                {!held && !heldError ? <p role="status">{t('common.loading')}</p> : null}
                {held ? (
                  <>
                    <p>{t('fileHolds.clientHolds', { total: formatters.number(held.totalCount) })}</p>
                    <HoldList rows={held.items.map((item) => ({ hold: item }))} total={held.totalCount} />
                  </>
                ) : null}
              </div>
            ) : null}
            <DialogBanner tone="warning">{t('fileHolds.warning')}</DialogBanner>
            {after ? <p>{t(after)}</p> : null}
            {hasOpens ? <p>{t('fileHolds.opensTakeLocks')}</p> : null}
            <Field id="release-reason" label={t('fileHolds.reason')} hint={t('fileHolds.reasonHint')}>
              <input id="release-reason" type="text" autoComplete="off" maxLength={REASON_MAX} value={reason} disabled={busy} onChange={(event) => setReason(event.target.value)} />
            </Field>
            {busy ? <p role="status">{t('fileHolds.wait')}</p> : null}
          </>
        ) : null}
      </div>
    </Modal>
  );
}
