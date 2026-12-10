/**
 * Warden's routes (ROUTES.md). `/` is the login page; everything else sits under `/dashboard`, behind the session
 * guard in `WardenLayout`. Each page is gated by the role its sidebar entry needs, so a typed URL shows the
 * "not allowed" state rather than a page that would fail on every call.
 *
 * The copied PepperX routes live in `PepperXApp.jsx` and are not mounted here. The data plane pages (W16.6) render
 * the copied PepperX views through Warden's REST data plane (`warden/components/DataPlane.jsx`). Those views link
 * with PepperX's absolute paths (`/containers/x`, `/objects?...`, `/analytics/latency`), which redirect to the same
 * page under `/dashboard`.
 */

import React from 'react';
import { Navigate, Route, Routes, useLocation } from 'react-router-dom';

import { AppProvider } from '@context/AppContext.jsx';
import ToastHost from '@components/Toast.jsx';
import ContainersView from '@views/ContainersView.jsx';
import ObjectsView from '@views/ObjectsView.jsx';
import QueryView from '@views/QueryView.jsx';
import SearchView from '@views/SearchView.jsx';
import UploadsView from '@views/UploadsView.jsx';
import { AuthProvider, useAuth } from './warden/auth/AuthContext.jsx';
import { dataPlanePage } from './warden/components/DataPlane.jsx';
import WardenLayout from './warden/components/WardenLayout.jsx';
import { ForbiddenState } from './warden/components/UnavailableState.jsx';
import { DASHBOARD, NAV_ITEMS } from './warden/navigation.js';
import ApiExplorerView from './warden/views/ApiExplorerView.jsx';
import HomeView from './warden/views/HomeView.jsx';
import LoginView from './warden/views/LoginView.jsx';
import PendingView from './warden/views/PendingView.jsx';
import RequestHistoryView from './warden/views/RequestHistoryView.jsx';
import ServerInfoView from './warden/views/ServerInfoView.jsx';
import SettingsView from './warden/views/SettingsView.jsx';
import SetupView from './warden/views/SetupView.jsx';
import AnalyticsPage from './warden/views/dataPlane/AnalyticsPage.jsx';
import BackupsPage from './warden/views/dataPlane/BackupsPage.jsx';
import CapacityPage from './warden/views/dataPlane/CapacityPage.jsx';
import ClientsPage from './warden/views/dataPlane/ClientsPage.jsx';
import NodeSettingsPage from './warden/views/dataPlane/NodeSettingsPage.jsx';
import {
  AccountsView,
  AdministratorsView,
  AssignmentsView,
  AuditView,
  CredentialsView,
  EffectivePermissionsView,
  PermissionsView,
  ProxyView,
  RegistryView,
  RolePermissionsView,
  RolesView,
  SessionsView,
  TenantsView,
  UsersView,
} from './warden/views/admin/AdminViews.jsx';

const DataContainers = dataPlanePage(ContainersView);
const DataObjects = dataPlanePage(ObjectsView);

/** The page for each navigation item; items without one render `PendingView`. */
export const PAGES = {
  home: HomeView,
  setup: SetupView,
  containers: DataContainers,
  objects: DataObjects,
  uploads: dataPlanePage(UploadsView),
  search: dataPlanePage(SearchView),
  query: dataPlanePage(QueryView),
  backups: BackupsPage,
  clients: ClientsPage,
  tenants: TenantsView,
  accounts: AccountsView,
  administrators: AdministratorsView,
  users: UsersView,
  credentials: CredentialsView,
  registry: RegistryView,
  roles: RolesView,
  permissions: PermissionsView,
  rolePermissions: RolePermissionsView,
  assignments: AssignmentsView,
  effectivePermissions: EffectivePermissionsView,
  sessions: SessionsView,
  audit: AuditView,
  requests: RequestHistoryView,
  analytics: AnalyticsPage,
  capacity: CapacityPage,
  explorer: ApiExplorerView,
  proxy: ProxyView,
  settings: SettingsView,
  nodeSettings: NodeSettingsPage,
  server: ServerInfoView,
};

/** Show the page when the principal's role allows it. */
function Gate({ item, page = null }) {
  const { allows } = useAuth();
  if (!allows(item.requires)) return <ForbiddenState />;
  const Page = page || PAGES[item.id];
  return Page ? <Page /> : <PendingView item={item} />;
}

/** Old or shorthand paths keep their query string. */
function RedirectKeepingSearch({ to }) {
  const location = useLocation();
  return <Navigate to={`${to}${location.search}`} replace />;
}

/** A copied PepperX view's absolute path (`/containers/:container`, `/analytics/:tab`) lands on the same page under `/dashboard`. */
function ContainerRedirect() {
  const location = useLocation();
  return <Navigate to={`${DASHBOARD}${location.pathname}${location.search}`} replace />;
}

export default function App() {
  return (
    <AppProvider>
      <AuthProvider>
        <Routes>
          <Route path="/" element={<LoginView />} />
          <Route path="/login" element={<Navigate to="/" replace />} />
          <Route path={DASHBOARD} element={<WardenLayout />}>
            <Route index element={<Navigate to="home" replace />} />
            {NAV_ITEMS.map((item) => (
              <Route key={item.id} path={item.path} element={<Gate item={item} />} />
            ))}
            <Route path="containers/:container" element={<Gate item={NAV_ITEMS.find((item) => item.id === 'containers')} page={DataObjects} />} />
            <Route path="analytics/:tab" element={<Gate item={NAV_ITEMS.find((item) => item.id === 'analytics')} />} />
            <Route path="*" element={<Navigate to="home" replace />} />
          </Route>
          <Route path="/requests" element={<RedirectKeepingSearch to={`${DASHBOARD}/requests`} />} />
          {['containers', 'objects', 'uploads', 'search', 'query'].map((path) => (
            <Route key={path} path={`/${path}`} element={<RedirectKeepingSearch to={`${DASHBOARD}/${path}`} />} />
          ))}
          <Route path="/containers/:container" element={<ContainerRedirect />} />
          <Route path="/analytics" element={<ContainerRedirect />} />
          <Route path="/analytics/:tab" element={<ContainerRedirect />} />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
        <ToastHost />
      </AuthProvider>
    </AppProvider>
  );
}
