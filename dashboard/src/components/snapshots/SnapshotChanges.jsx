/**
 * What rolling a container back to a snapshot would change, from a dry run of the rollback, and "Compare with live",
 * which shows the same dry run as a comparison. Writers go on meanwhile, so both call it an estimate.
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { keyId, objectKeyOf } from '@utils/keys.js';
import { snapshotErrorText } from '@utils/snapshots.js';
import DataTable from '../DataTable.jsx';
import KeyLabel from '../KeyLabel.jsx';
import Modal from '../Modal.jsx';
import { Badge } from '../Badges.jsx';

/** Clients whose controller ignored `DryRun` and rolled back. They are not asked a second time. */
const withoutDryRun = new WeakSet();

/** Ask for the dry run while there is a `snapshot`: `{ result, error, loading, reload }`; no `reload` where it is unsafe. */
export function useSnapshotChanges(container, snapshot) {
  const { t } = useTranslation();
  const { client } = useApp();
  const [state, setState] = useState({ result: null, error: null, loading: false });
  const run = useRef(0);
  const snapshotId = snapshot?.Id ?? null;

  const reload = useCallback(async () => {
    run.current += 1;
    const current = run.current;
    if (!client || !snapshotId || withoutDryRun.has(client)) {
      setState({ result: null, error: null, loading: false });
      return;
    }
    setState({ result: null, error: null, loading: true });
    let next;
    try {
      const result = await client.rollbackSnapshot(container, snapshotId, { dryRun: true });
      // A controller that ignores `DryRun` has just rolled back. Say so, rather than show it as a forecast.
      if (result?.DryRun !== true) withoutDryRun.add(client);
      next =
        result?.DryRun === true
          ? { result, error: null, loading: false }
          : { result: null, error: t('snapshots.dryRunUnknown', { container, safety: result?.SafetySnapshotName || result?.SafetySnapshotId || t('common.none') }), loading: false };
    } catch (caught) {
      next = { result: null, error: t('snapshots.changesFailed', { message: snapshotErrorText(t, caught) }), loading: false };
    }
    if (run.current === current) setState(next);
  }, [client, container, snapshotId, t]);

  useEffect(() => {
    void reload();
    return () => {
      run.current += 1;
    };
  }, [reload]);

  return { ...state, reload: client && withoutDryRun.has(client) ? null : reload };
}

/** The keys that change, deletions first: they are what cannot be seen in the snapshot. */
function ChangeList({ result, isCompare }) {
  const { t } = useTranslation();
  const changes = useMemo(() => {
    const all = result.Changes ?? [];
    return [...all.filter((change) => change.Change === 'Delete'), ...all.filter((change) => change.Change !== 'Delete')];
  }, [result]);
  if (!changes.length) return null;
  return (
    <details className="snapshot-changes-keys" open={isCompare}>
      <summary>{t('snapshots.showKeys')}</summary>
      {result.ChangesTruncated ? <p className="field-hint">{t('snapshots.changesTruncated', { count: changes.length })}</p> : null}
      <div className="snapshot-changes-list">
        <DataTable
          columnsControl={false}
          columns={[
            { key: 'Key', label: t('objects.key'), render: (item) => <KeyLabel item={objectKeyOf(item)} className="mono break-all" /> },
            {
              key: 'Change',
              label: t('snapshots.changeColumn'),
              render: (item) => (
                <Badge tone={item.Change === 'Delete' && !isCompare ? 'danger' : 'info'}>
                  {t(`snapshots.${isCompare ? 'compareChange' : 'change'}.${item.Change}`, { defaultValue: item.Change })}
                </Badge>
              ),
            },
          ]}
          items={changes}
          rowId={(item) => keyId(objectKeyOf(item))}
        />
      </div>
    </details>
  );
}

/** The counts and keys of a dry run, as what a rollback does or, with `isCompare`, as what differs. */
export function SnapshotChanges({ state, container, isCompare = false }) {
  const { t } = useTranslation();
  const { result, error, loading, reload } = state;
  const words = isCompare ? 'compare' : 'changes';
  const isSame = result && !result.KeysRestored && !result.KeysDeleted;

  return (
    <div className="snapshot-changes">
      <div role="status">
        {loading ? <p className="muted">{t('snapshots.changesLoading')}</p> : null}
        {result ? (
          <>
            {isSame ? <p>{t(`snapshots.${words}None`, { container })}</p> : null}
            {!isSame && !isCompare ? <p>{t('snapshots.changesTitle', { container })}</p> : null}
            <ul>
              {result.KeysRestored > 0 ? <li>{t(`snapshots.${words}Restore`, { count: result.KeysRestored })}</li> : null}
              {result.KeysDeleted > 0 ? <li className={isCompare ? undefined : 'text-danger'}>{t(`snapshots.${words}Delete`, { count: result.KeysDeleted })}</li> : null}
              <li>{t(`snapshots.${words}Unchanged`, { count: result.KeysUnchanged ?? 0 })}</li>
              {result.ExpiredSkipped > 0 ? <li>{t('snapshots.changesExpired', { count: result.ExpiredSkipped })}</li> : null}
            </ul>
            <p className="field-hint">{t(`snapshots.${words}Estimate`)}</p>
          </>
        ) : null}
      </div>
      {error ? (
        <div className="banner banner-warning" role="alert">
          <span>{error}</span>
          {reload ? (
            <button type="button" className="button-secondary" onClick={() => void reload()}>
              {t('common.retry')}
            </button>
          ) : null}
        </div>
      ) : null}
      {result ? <ChangeList result={result} isCompare={isCompare} /> : null}
    </div>
  );
}

/** Compare `snapshot` with its container as it is now. */
export function CompareSnapshotModal({ snapshot, container, onClose }) {
  const { t } = useTranslation();
  const state = useSnapshotChanges(container, snapshot);
  if (!snapshot) return null;
  return (
    <Modal
      open
      onClose={onClose}
      title={t('snapshots.compareTitle', { name: snapshot.Name, container })}
      subtitle={t('snapshots.compareSubtitle')}
      size="large"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={() => void state.reload?.()} disabled={state.loading || !state.reload}>
            {t('common.refresh')}
          </button>
          <button type="button" className="button-primary" onClick={onClose}>
            {t('common.close')}
          </button>
        </>
      }
    >
      <SnapshotChanges state={state} container={container} isCompare />
    </Modal>
  );
}
