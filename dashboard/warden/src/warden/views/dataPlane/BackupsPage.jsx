/**
 * Backups through Warden's data plane (W16.6): the copied PepperX `BackupsView`, confined to the active tenant.
 *
 * Warden narrows the backup list to the containers whose backups the caller may read, refuses another tenant's
 * container with 404, and keeps whole-node backups for system administrators without a tenant (the copied view does
 * not offer one here, PARITY.md). A Memory-mode node keeps no extents, so every backup route answers
 * `409 NotSupportedInMode`; the page asks the node and shows that answer, code and message, instead of a list that
 * could never fill.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';
import EmptyState, { LoadingState } from '@components/EmptyState.jsx';
import { CapacityIcon } from '@components/Icons.jsx';
import PageHeader from '@components/PageHeader.jsx';
import { useApp } from '@context/AppContext.jsx';
import BackupsView from '@views/BackupsView.jsx';
import { dataPlanePage } from '../../components/DataPlane.jsx';

/** The error code a Memory-mode node answers on every backup route. */
export const NOT_SUPPORTED_IN_MODE = 'NotSupportedInMode';

/**
 * Ask the node for one backup and describe the refusal: `{ supported: false, status, code, message }` for a
 * `NotSupportedInMode` answer, `{ supported: true }` when the list answers (or fails for another reason, which the
 * copied view reports itself).
 * @param {object} client
 */
export async function probeBackups(client) {
  try {
    await client.listBackups({ maxResults: 1 });
    return { supported: true };
  } catch (error) {
    if (error?.errorType === NOT_SUPPORTED_IN_MODE || (error?.status === 409 && /mode/i.test(error?.message || ''))) {
      return { supported: false, status: error.status ?? 409, code: error.errorType || NOT_SUPPORTED_IN_MODE, message: error.message || '' };
    }
    return { supported: true };
  }
}

export function NotSupportedState({ answer }) {
  const { t } = useTranslation();
  return (
    <div className="page">
      <PageHeader title={t('backups.title')} subtitle={t('backups.subtitle')} />
      <EmptyState
        icon={<CapacityIcon size={22} />}
        title={t('warden.backups.notSupportedTitle')}
        message={
          <>
            <span className="warden-node-answer">
              <Badge tone="warning">{`${answer.status} ${answer.code}`}</Badge>
              {answer.message ? <span>{answer.message}</span> : null}
            </span>
            <span className="warden-node-answer-hint">{t('warden.backups.notSupportedMessage')}</span>
          </>
        }
      />
    </div>
  );
}

export function WardenBackupsView() {
  const { client, mode } = useApp();
  const memory = mode === 'Memory';
  const [answer, setAnswer] = useState(memory ? null : { supported: true });

  useEffect(() => {
    if (!memory || !client) return undefined;
    let alive = true;
    probeBackups(client).then((result) => alive && setAnswer(result));
    return () => {
      alive = false;
    };
  }, [client, memory]);

  if (!answer) return <LoadingState />;
  if (!answer.supported) return <NotSupportedState answer={answer} />;
  return <BackupsView />;
}

export default dataPlanePage(WardenBackupsView);
