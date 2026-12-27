/**
 * The data plane pages (W16.6): the copied PepperX views, rendered unchanged inside Warden's shell, with the PepperX
 * client swapped for one that reaches PepperX through Warden's REST data plane with the session token and the active
 * tenant. The views read `client`, `notify`, and `mode` from `AppContext`; this provider overrides `client` and `mode`
 * (from the node's identity, `GET /` through Warden) and keeps everything else from the app.
 *
 * Before the view renders, the page checks that the data plane answers. A system administrator with no tenant chosen
 * is asked to choose one (PepperX containers belong to a tenant in Warden); an unreachable data plane says where it
 * looked instead of letting every view fail on its own.
 *
 * Node pages (`nodePage`: Capacity for system administrators, Clients, Node settings) call the node-wide admin routes
 * Warden forwards to system administrators unchanged, so they need no tenant; the client reads the node's own
 * statistics there. The context also carries `warden: true`, which the copied views read to leave out what the
 * Warden shell already has (PARITY.md). `mayDelete(resourceType)` tells the copied views' multi-delete whether the
 * caller's effective permissions allow `Delete` on that resource type, so a viewer gets no checkboxes.
 * `mayDo(resourceType, operation)` answers the same for any operation: the versioning controls in the copied views
 * (`src/components/Versioning.jsx`) ask it for `Object:Read`, `Object:Update`, `ObjectVersion:Delete`, and
 * `Container:Update` (S3_VERSIONING_PLAN.md D3). `offeredPolicies()` is what the container form lets the active tenant
 * choose from (ST18.2); it is null for a system administrator, who chooses among every policy of the cluster.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import EmptyState, { LoadingState } from '@components/EmptyState.jsx';
import { AlertIcon } from '@components/Icons.jsx';
import AppContext, { useApp } from '@context/AppContext.jsx';
import { nodeMode } from '@utils/valueTypes.js';
import { can, isGlobalAdmin } from '../auth/access.js';
import { useAuth } from '../auth/AuthContext.jsx';
import WardenDataClient from '../api/dataPlaneClient.js';
import { offeredPolicies as loadOfferedPolicies } from '../protection.js';
import { ChooseTenantState } from './UnavailableState.jsx';
import { wardenConfig } from '../config.js';

/**
 * For a page that shows more than the data plane (Connect): the app's context with a client for the active tenant's
 * containers, or null without a tenant. Nothing is checked first, so the page still renders when the data plane is down.
 */
export function useTenantClientContext() {
  const app = useApp();
  const { dataUrl, getToken, tenantId } = useAuth();
  const client = useMemo(() => (dataUrl && tenantId ? new WardenDataClient(dataUrl, { getToken, getTenantId: () => tenantId }) : null), [dataUrl, getToken, tenantId]);
  return useMemo(() => ({ ...app, client }), [app, client]);
}

export function DataPlaneProvider({ children, nodeScope = false, extra = null }) {
  const app = useApp();
  const { api, dataUrl, getToken, tenantId, whoami } = useAuth();
  const systemAdmin = isGlobalAdmin(whoami);
  const client = useMemo(
    () => new WardenDataClient(dataUrl, { getToken, getTenantId: () => tenantId, nodeScope, systemAdmin }),
    [dataUrl, getToken, tenantId, nodeScope, systemAdmin],
  );
  const [state, setState] = useState({ status: 'checking', serverInfo: null, error: null });

  useEffect(() => {
    let alive = true;
    setState({ status: 'checking', serverInfo: null, error: null });
    client
      .serverInfo()
      .then((serverInfo) => alive && setState({ status: 'ready', serverInfo, error: null }))
      .catch((error) => alive && setState({ status: 'failed', serverInfo: null, error }));
    return () => {
      alive = false;
    };
  }, [client]);

  const offeredPolicies = useMemo(() => (systemAdmin || !tenantId ? null : () => loadOfferedPolicies(api, tenantId)), [api, systemAdmin, tenantId]);

  const value = useMemo(
    () => ({
      ...app,
      ...(extra || {}),
      client,
      endpoint: dataUrl,
      serverInfo: state.serverInfo,
      mode: nodeMode(state.serverInfo),
      health: state.status === 'ready' ? 'healthy' : 'checking',
      warden: true,
      // Warden's S3 listener, for the S3 URLs of containers and objects (`components/ObjectUrls.jsx`).
      s3Url: wardenConfig().s3Url,
      mayDelete: (resourceType) => can(whoami, resourceType, 'Delete'),
      mayDo: (resourceType, operation) => can(whoami, resourceType, operation),
      offeredPolicies,
    }),
    [app, extra, client, dataUrl, state.serverInfo, state.status, whoami, offeredPolicies],
  );

  if (state.status === 'checking') return <LoadingState />;
  if (state.status === 'failed') return <DataPlaneUnavailable url={dataUrl} error={state.error} />;
  return <AppContext.Provider value={value}>{children}</AppContext.Provider>;
}

function DataPlaneUnavailable({ url, error }) {
  const { t } = useTranslation();
  const message = error?.isNetworkError
    ? t('warden.dataPlane.unreachable', { url })
    : t('warden.dataPlane.failed', { url, status: error?.status ?? 0, message: error?.message || '' });
  return (
    <div className="page">
      <EmptyState icon={<AlertIcon size={22} />} title={t('warden.dataPlane.unavailableTitle')} message={message} />
    </div>
  );
}

/** Wrap a copied PepperX view: a tenant is required, then the data plane provider. */
export function dataPlanePage(View) {
  function DataPlanePage() {
    const { tenantId } = useAuth();
    if (!tenantId) {
      return (
        <div className="page">
          <ChooseTenantState />
        </div>
      );
    }
    return (
      <DataPlaneProvider key={tenantId}>
        <View />
      </DataPlaneProvider>
    );
  }
  DataPlanePage.displayName = `DataPlane(${View.displayName || View.name || 'View'})`;
  return DataPlanePage;
}

/**
 * Wrap a view that reads node-wide admin routes (system administrators only): no tenant is required, and the
 * client's `statistics()` is the node's `/v1.0/admin/stats`. The active tenant, when one is chosen, is still sent,
 * so container pickers list that tenant's containers.
 */
export function nodePage(View) {
  function NodePage() {
    const { tenantId } = useAuth();
    return (
      <DataPlaneProvider key={tenantId || 'node'} nodeScope>
        <View />
      </DataPlaneProvider>
    );
  }
  NodePage.displayName = `NodePage(${View.displayName || View.name || 'View'})`;
  return NodePage;
}
