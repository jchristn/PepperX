/**
 * Server (W16.5): the management server's health and readiness, the signed-in principal, and the session token's
 * details. Everything here uses routes that exist today (W1, W4).
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import Collapsible from '@components/Collapsible.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../auth/AuthContext.jsx';
import { enumLabel } from '../format.js';
import { FailureState } from '../components/UnavailableState.jsx';

export default function ServerInfoView() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { api, whoami, managementUrl, dataUrl } = useAuth();
  const [state, setState] = useState({ health: null, ready: null, token: null, error: null });

  const load = useCallback(async () => {
    const [health, ready, token] = await Promise.allSettled([api.health(), api.ready(), api.tokenDetails()]);
    setState({
      health: health.status === 'fulfilled' ? health.value : null,
      ready: ready.status === 'fulfilled' ? ready.value : null,
      token: token.status === 'fulfilled' ? token.value : null,
      error: health.status === 'rejected' ? health.reason : null,
    });
  }, [api]);

  useEffect(() => {
    void load();
  }, [load]);

  const { health, ready, token } = state;
  const none = t('warden.common.none');

  return (
    <div className="page">
      <PageHeader
        title={t('warden.nav.server')}
        subtitle={t('warden.pages.server.summary')}
        actions={
          <button type="button" className="button-icon" onClick={() => void load()} title={t('warden.common.refresh')} aria-label={t('warden.common.refresh')}>
            <RefreshIcon size={16} />
          </button>
        }
      />
      {state.error ? <FailureState error={state.error} onRetry={() => void load()} /> : null}

      <div className="split-grid">
        <Card title={t('warden.server.process')}>
          <dl className="detail-grid">
            <dt>{t('warden.server.managementUrl')}</dt>
            <dd>
              <CopyableId value={managementUrl} />
            </dd>
            <dt>{t('warden.server.dataUrl')}</dt>
            <dd>
              <CopyableId value={dataUrl} />
            </dd>
            <dt>{t('warden.fields.status')}</dt>
            <dd>{health ? <Badge tone={String(health.status).toLowerCase() === 'healthy' ? 'success' : 'danger'}>{health.status}</Badge> : none}</dd>
            <dt>{t('warden.fields.version')}</dt>
            <dd>{health ? `${health.product || ''} ${health.version || ''}`.trim() : none}</dd>
            <dt>{t('warden.server.started')}</dt>
            <dd>{health?.startTimeUtc ? formatters.dateTime(health.startTimeUtc) : none}</dd>
            <dt>{t('warden.server.uptime')}</dt>
            <dd>{health ? formatters.duration(health.uptimeMs) : none}</dd>
            <dt>{t('warden.server.ready')}</dt>
            <dd>{ready ? <Badge tone={ready.ready ? 'success' : 'warning'}>{ready.ready ? t('warden.common.yes') : t('warden.common.no')}</Badge> : none}</dd>
            <dt>{t('warden.fields.draining')}</dt>
            <dd>{ready ? (ready.draining ? t('warden.common.yes') : t('warden.common.no')) : none}</dd>
          </dl>
        </Card>

        <Card title={t('warden.server.principal')}>
          <dl className="detail-grid">
            <dt>{t('warden.fields.principalType')}</dt>
            <dd>{enumLabel(t, 'principalType', whoami?.principalType)}</dd>
            <dt>{t('warden.fields.principal')}</dt>
            <dd>
              {whoami?.email ? <span>{whoami.email} </span> : null}
              {whoami?.principalId ? <CopyableId value={whoami.principalId} /> : whoami?.email ? null : none}
            </dd>
            <dt>{t('warden.fields.tenant')}</dt>
            <dd>
              {whoami?.tenantName ? <span>{whoami.tenantName} </span> : null}
              {whoami?.tenantId ? <CopyableId value={whoami.tenantId} /> : whoami?.tenantName ? null : none}
            </dd>
            <dt>{t('warden.fields.scheme')}</dt>
            <dd>{enumLabel(t, 'authScheme', whoami?.scheme)}</dd>
            <dt>{t('warden.server.sessionId')}</dt>
            <dd>{whoami?.sessionId ? <CopyableId value={whoami.sessionId} truncate={18} /> : none}</dd>
            <dt>{t('warden.server.tokenExpires')}</dt>
            <dd>{token?.expiresUtc || whoami?.expiresUtc ? formatters.dateTime(token?.expiresUtc || whoami.expiresUtc) : none}</dd>
          </dl>
        </Card>
      </div>

      <Card>
        <Collapsible title={t('warden.common.rawJson')}>
          <JsonViewer value={{ health, ready, token, whoami }} />
        </Collapsible>
      </Card>
    </div>
  );
}
