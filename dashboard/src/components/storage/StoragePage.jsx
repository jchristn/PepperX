/**
 * The frame of every Cluster and Storage page: the header with its refresh controls, and the states that all of them
 * share. A refusal or a controller without the routes replaces the page; a load that fails later leaves the last good
 * data on screen and says how old it is.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { BUSY_POLL_SECONDS } from '@hooks/useLive.js';
import { isMissingRouteError } from '@utils/api.js';
import AutoRefresh from '@components/AutoRefresh.jsx';
import EmptyState, { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import { AlertIcon, CapacityIcon, InfoIcon, RefreshIcon } from '@components/Icons.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import PageHeader from '@components/PageHeader.jsx';

/** ID of the page title, which takes the focus when the button that had it is gone. */
export const PAGE_TITLE = 'storage-page-title';

/** Why a page cannot show anything, as an empty state, or null. `texts` replaces the two messages about storage. */
function Blocked({ error, texts }) {
  const { t } = useTranslation();
  if (error?.status === 403) return <EmptyState icon={<CapacityIcon size={22} />} title={t('storage.refusedTitle')} message={texts?.refused ?? t('storage.refused')} />;
  if (isMissingRouteError(error)) return <EmptyState icon={<CapacityIcon size={22} />} title={t('storage.unsupportedTitle')} message={texts?.unsupported ?? t('storage.unsupported')} />;
  return null;
}

export default function StoragePage({
  title,
  subtitle = null,
  breadcrumb = null,
  actions = null,
  live,
  storageKey,
  paused = false,
  notFound = null,
  memoryNote = true,
  blockedTexts = null,
  children,
}) {
  const { t } = useTranslation();
  const { mode } = useApp();
  const formatters = useFormatters();
  const { data, error, loading, loadedUtc, busy, reload } = live;
  const isBlocked = error?.status === 403 || isMissingRouteError(error);
  const isNotFound = Boolean(notFound) && error?.status === 404 && !isBlocked;

  return (
    <div className="page storage-page">
      <PageHeader
        title={title}
        titleId={PAGE_TITLE}
        subtitle={subtitle}
        breadcrumb={breadcrumb}
        actions={
          isBlocked || isNotFound ? null : (
            <>
              {actions}
              <AutoRefresh onRefresh={() => (paused || busy ? undefined : reload())} storageKey={storageKey} defaultSeconds={15} busy={loading} />
              <KeepFocusButton className="button-secondary" onClick={() => void reload()} disabled={loading}>
                <RefreshIcon size={16} />
                {t('common.refresh')}
              </KeepFocusButton>
            </>
          )
        }
      />
      {isBlocked ? <Blocked error={error} texts={blockedTexts} /> : null}
      {isNotFound ? notFound : null}
      {isBlocked || isNotFound ? null : (
        <>
          {mode === 'Memory' && memoryNote ? (
            <div className="banner banner-info" role="note">
              <InfoIcon size={16} />
              <span>
                {t('storage.memoryHint')} <Link to="/cluster">{t('cluster.backToCluster')}</Link>
              </span>
            </div>
          ) : null}
          {error && !data ? <ErrorBanner error={error} onRetry={() => void reload()} /> : null}
          {error && data ? (
            <div className="banner banner-danger" role="alert">
              <AlertIcon size={16} />
              <span>{t('storage.stale', { when: formatters.relative(loadedUtc) })}</span>
              <button type="button" className="button-secondary" onClick={() => void reload()}>
                {t('common.retry')}
              </button>
            </div>
          ) : null}
          {busy ? <p className="muted storage-polling">{t('storage.polling', { seconds: formatters.number(BUSY_POLL_SECONDS) })}</p> : null}
          {data ? children : null}
          {!data && !error ? <LoadingState /> : null}
        </>
      )}
    </div>
  );
}

/** In place of one card whose own request failed, while the rest of the page is fine. */
export function CardFailed({ onRetry }) {
  const { t } = useTranslation();
  return (
    <p className="muted card-padded">
      {t('storage.cardFailed')}{' '}
      <button type="button" className="link-button" onClick={onRetry}>
        {t('common.retry')}
      </button>
    </p>
  );
}
