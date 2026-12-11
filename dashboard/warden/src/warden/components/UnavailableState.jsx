/**
 * Empty and error states shared by every Warden page.
 *
 * `UnavailableState` is the "this server does not have the route yet" state the dashboard standard asks for in
 * place of a missing page: it names the route and the plan item that adds it.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { CopyableId } from '@components/CopyButton.jsx';
import EmptyState from '@components/EmptyState.jsx';
import { AlertIcon, InfoIcon } from '@components/Icons.jsx';
import { pathFor } from '../navigation.js';

export function UnavailableState({ route = null, planItem = 'W15', pending = false }) {
  const { t } = useTranslation();
  return (
    <EmptyState
      icon={<InfoIcon size={22} />}
      title={t(pending ? 'warden.states.pendingTitle' : 'warden.states.unavailableTitle')}
      message={pending ? t('warden.states.pendingMessage', { item: planItem }) : t('warden.states.unavailableMessage', { route: route || t('warden.common.unknown'), item: planItem })}
    />
  );
}

/** A page the signed-in principal's role does not open. */
export function ForbiddenState() {
  const { t } = useTranslation();
  return <EmptyState icon={<AlertIcon size={22} />} title={t('warden.states.forbiddenTitle')} message={t('warden.states.forbidden')} />;
}

/** A failure other than a missing route: what went wrong, the request ID when there is one, and a retry. */
export function FailureState({ error, onRetry = null }) {
  const { t } = useTranslation();
  const message = error?.isNetworkError
    ? t('warden.states.unreachable')
    : error?.status === 403
      ? t('warden.states.forbidden')
      : error?.message || t('warden.states.failed');
  return (
    <div className="banner banner-danger" role="alert">
      <AlertIcon size={16} />
      <span>
        {message}
        {error?.requestId ? (
          <span className="muted">
            {' '}
            {t('warden.fields.requestId')} <CopyableId value={error.requestId} />
          </span>
        ) : null}
      </span>
      {onRetry ? (
        <button type="button" className="button-secondary button-small" onClick={onRetry}>
          {t('warden.common.retry')}
        </button>
      ) : null}
    </div>
  );
}

/** A tenant-scoped page opened by a system administrator with no tenant chosen. */
export function ChooseTenantState() {
  const { t } = useTranslation();
  return (
    <EmptyState
      icon={<InfoIcon size={22} />}
      title={t('warden.states.chooseTenantTitle')}
      message={t('warden.states.chooseTenantMessage')}
      action={
        <Link className="button-secondary" to={pathFor('tenants')}>
          {t('warden.nav.tenants')}
        </Link>
      }
    />
  );
}
