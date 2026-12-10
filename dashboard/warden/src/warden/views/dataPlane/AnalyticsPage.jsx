/**
 * Analytics through Warden's data plane (W16.6): the copied PepperX `AnalyticsView` at `/dashboard/analytics/:tab`.
 *
 * Warden narrows the per-container views (`series`, `breakdown`, `histogram`, `slow-requests`, `top-keys`) to the
 * active tenant's containers by always sending the node a `containers` filter (P5), and answers the node-wide views
 * (`gauges`, `live`, `catalog`) and the node's request history to system administrators only. So:
 *
 * - a tenant principal sees the views built from per-container rollups (`TENANT_ANALYTICS_TABS`), with a catalog the
 *   client builds from the tenant's own containers;
 * - a system administrator sees every view: the per-container ones for the tenant chosen in the topbar, the
 *   node-wide ones for the whole node.
 *
 * The node keeps per-container rollups per protocol only, so a chart that groups by operation, status, client, or error
 * kind, or needs a size or first-byte histogram, cannot be narrowed to the tenant. The copied panels see the client's
 * `tenantScoped` and show such a chart as "not kept per container" without asking the node (which would answer 400).
 */

import React, { useMemo } from 'react';
import { Navigate, useLocation, useParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { InfoIcon } from '@components/Icons.jsx';
import AppContext, { useApp } from '@context/AppContext.jsx';
import { ANALYTICS_TABS, DEFAULT_TAB } from '@utils/analytics.js';
import AnalyticsView from '@views/AnalyticsView.jsx';
import { isGlobalAdmin } from '../../auth/access.js';
import { useAuth } from '../../auth/AuthContext.jsx';
import { dataPlanePage } from '../../components/DataPlane.jsx';
import { DASHBOARD } from '../../navigation.js';

/** The views a tenant principal may read: those built only from per-container rollups. */
export const TENANT_ANALYTICS_TABS = ['protocols', 'throughput', 'latency', 'errors', 'hotspots'];

/** The analytics views a caller may open. */
export function analyticsTabsFor(systemAdmin) {
  return systemAdmin ? ANALYTICS_TABS : TENANT_ANALYTICS_TABS;
}

export function WardenAnalyticsView() {
  const { t } = useTranslation();
  const { tab } = useParams();
  const location = useLocation();
  const app = useApp();
  const { whoami } = useAuth();
  const systemAdmin = isGlobalAdmin(whoami);
  const tabs = analyticsTabsFor(systemAdmin);
  const value = useMemo(() => ({ ...app, analyticsTabs: tabs }), [app, tabs]);

  // A view the caller may not read lands on the default one; an unknown view is the copied page's to redirect.
  if (tab && ANALYTICS_TABS.includes(tab) && !tabs.includes(tab)) {
    return <Navigate to={`${DASHBOARD}/analytics/${DEFAULT_TAB}${location.search}`} replace />;
  }

  return (
    <AppContext.Provider value={value}>
      <div className="page">
        <div className="banner banner-info warden-node-note" role="note">
          <InfoIcon size={16} />
          <span>{t(systemAdmin ? 'warden.analytics.systemNote' : 'warden.analytics.tenantNote')}</span>
        </div>
        <AnalyticsView />
      </div>
    </AppContext.Provider>
  );
}

export default dataPlanePage(WardenAnalyticsView);
