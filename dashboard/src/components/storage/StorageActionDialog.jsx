/**
 * Drain, cancel a drain, return to service, and retire: one dialog for storage nodes and volumes.
 *
 * Nothing is checked before the dialog opens. The facts come from records that the page has, and the server decides when
 * the button is pressed: a refusal appears inside, and the dialog stays open. Retiring asks twice when data would be
 * lost: the first request never carries `confirmDataLoss`, and only a second press on the form with the numbers does.
 */

import React, { useEffect, useId, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { AlertIcon } from '@components/Icons.jsx';
import { errorText, isVolumeGone } from '@utils/storage.js';

/** A message inside a dialog, announced when it appears. */
export function DialogBanner({ id, tone = 'danger', children }) {
  return (
    <div id={id} className={`banner banner-${tone} dialog-banner`} role={tone === 'danger' ? 'alert' : 'status'}>
      <AlertIcon size={16} />
      <div>{children}</div>
    </div>
  );
}

/**
 * @param {object} props
 * @param {{ action: string, kind: 'nodes'|'volumes', record: object, node?: object, freeElsewhere?: number, toRepair?: number }} props.target
 *   What to do with what. `node` is the storage node of a volume.
 * @param {(record: object) => string} props.hostOf The name of a storage node.
 */
export default function StorageActionDialog({ target, hostOf, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const refusalId = useId();
  const [refusal, setRefusal] = useState(null);
  const [loss, setLoss] = useState(null);

  useEffect(() => {
    setRefusal(null);
    setLoss(null);
  }, [target]);

  if (!target) return null;
  const { action, kind, record, node = null, freeElsewhere = null, toRepair = null } = target;
  const isVolume = kind === 'volumes';
  const actions = isVolume ? 'storage.volumeActions' : 'storage.nodeActions';
  const host = isVolume ? (node ? hostOf(node) : record.StorageNodeId) : hostOf(record);
  const names = { host, volume: record.Path };
  const isGone = isVolume ? isVolumeGone(record, node) : record.State === 'Down';
  const isLosing = loss?.LostExtents > 0;

  const run = async (request, message) => {
    setRefusal(null);
    try {
      await request();
    } catch (caught) {
      if (action === 'retire' && caught.errorType === 'DataLossConfirmationRequired') {
        setLoss(caught.context ?? {});
        return;
      }
      setRefusal(caught);
      // The state has changed under the dialog: show the page behind as it is now.
      if (caught.errorType === 'Conflict') void onDone?.({ keepOpen: true });
      return;
    }
    notify(message, 'success');
    onClose();
    await onDone?.({ action });
  };

  const refusalBanner = refusal ? (
    <DialogBanner id={refusalId}>
      {action === 'drain' && refusal.errorType === 'PolicyUnsatisfiable' ? (
        <>
          <p>{t('storage.nodeActions.drainBlocked')}</p>
          <p>{errorText(t, refusal, { form: 'drain' })}</p>
          <p>{t(`${actions}.drainUnblock`)}</p>
        </>
      ) : (
        <p>{errorText(t, refusal, { conflict: t('storage.reason.conflict') })}</p>
      )}
    </DialogBanner>
  ) : null;
  const shared = { open: true, onCancel: onClose, describedBy: refusal ? refusalId : undefined };

  if (action === 'drain') {
    return (
      <ConfirmModal
        {...shared}
        title={t(`${actions}.drainTitle`, names)}
        message={t(`${actions}.drainMessage`, names)}
        confirmLabel={t(`${actions}.drainConfirm`)}
        onConfirm={() => run(() => client.drainStorage(kind, record.Id), t(`${actions}.drainStarted`, names))}
      >
        {refusalBanner}
        <dl className="detail-grid">
          <dt>{t('storage.impact.toMove')}</dt>
          <dd>{t('storage.impact.toMoveValue', { count: record.ShardCount, bytes: formatters.bytes(record.UsedBytes) })}</dd>
          {freeElsewhere === null ? null : (
            <>
              <dt>{t('storage.impact.freeElsewhere')}</dt>
              <dd>{formatters.bytes(freeElsewhere)}</dd>
            </>
          )}
        </dl>
        {freeElsewhere !== null && freeElsewhere < record.UsedBytes ? <DialogBanner tone="warning">{t('storage.impact.noSpace')}</DialogBanner> : null}
        <p className="muted">{t('storage.nodeActions.drainDetail')}</p>
      </ConfirmModal>
    );
  }

  if (action === 'cancelDrain' || action === 'returnToService') {
    const isCancel = action === 'cancelDrain';
    return (
      <ConfirmModal
        {...shared}
        title={t(`${actions}.${isCancel ? 'cancelDrainTitle' : 'returnTitle'}`, names)}
        message={t(`${actions}.${isCancel ? 'cancelDrainMessage' : 'returnMessage'}`, names)}
        confirmLabel={t(`storage.nodeActions.${isCancel ? 'cancelDrainConfirm' : 'returnToService'}`)}
        onConfirm={() => run(() => client.undrainStorage(kind, record.Id), t(`${actions}.${isCancel ? 'drainCancelled' : 'returned'}`, names))}
      >
        {refusalBanner}
      </ConfirmModal>
    );
  }

  const needsName = isGone && (!loss || isLosing);
  const typed = isVolume ? record.Path : host;
  return (
    <ConfirmModal
      {...shared}
      danger
      title={t(`${actions}.retireTitle`, names)}
      message={t(`${actions}.${isGone ? (isVolume ? 'retireOffline' : 'retireDown') : 'retireDrained'}`, names)}
      requireText={needsName || isLosing ? typed : null}
      requireTextLabel={t('storage.nodeActions.retireType', { host: typed })}
      resetKey={loss ? 'loss' : 'ask'}
      confirmLabel={isLosing ? t('storage.nodeActions.retireLossConfirm') : t(`${actions}.retireConfirm`)}
      onConfirm={() => run(() => client.retireStorage(kind, record.Id, { confirmDataLoss: Boolean(loss) }), t(`${actions}.retired`, names))}
    >
      {refusalBanner}
      {isLosing ? (
        <DialogBanner>
          <p>{t(`${actions}.retireLoss`, { ...names, count: loss.LostExtents, bytes: formatters.bytes(loss.LostBytes) })}</p>
          <p>{t('storage.nodeActions.retireLossAfter')}</p>
        </DialogBanner>
      ) : null}
      {loss && !isLosing ? (
        <DialogBanner tone="warning">
          {t('storage.impact.stillToRepair')}: {t('storage.impact.stillToRepairShards', { count: loss.UnrebuiltShards ?? 0 })}
        </DialogBanner>
      ) : null}
      {!loss && isGone && toRepair > 0 ? (
        <dl className="detail-grid">
          <dt>{t('storage.impact.stillToRepair')}</dt>
          <dd>{t(record.RepairStartedUtc ? 'storage.impact.stillToRepairStarted' : 'storage.impact.stillToRepairValue', { count: toRepair })}</dd>
        </dl>
      ) : null}
    </ConfirmModal>
  );
}

/** Menu entries for a set of actions from `nodeActions` or `volumeActions`. */
export function actionItems(t, actions, open) {
  return ['drain', 'cancelDrain', 'returnToService', 'retire'].map((action) => {
    const state = actions[action];
    return {
      key: action,
      label: t(`storage.nodeActions.${action}`),
      hidden: state === 'hidden',
      disabled: Boolean(state.off),
      reason: state.off ? t(state.off) : undefined,
      variant: action === 'retire' ? 'danger' : undefined,
      onClick: () => open(action),
    };
  });
}

/** Free space that a drain could use: what the other storage nodes or volumes that take data have left. */
export function freeBytesElsewhere(records, id) {
  return records
    .filter((other) => other.Id !== id && (other.State === 'Healthy' || (other.State === 'Active' && other.Health === 'Healthy')))
    .reduce((sum, other) => sum + (other.FreeBytes ?? 0), 0);
}
