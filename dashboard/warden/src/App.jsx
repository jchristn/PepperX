/**
 * Warden's routes (ROUTES.md). `/` is the login page; everything else sits under `/dashboard`, behind the session
 * guard in `WardenLayout`. Each page is gated by the role its navigation item needs, so a typed URL shows the
 * "not allowed" state rather than a page that would fail on every call.
 *
 * The routes come from `navigation.js`: a page entry is one route (`/dashboard/home`), a section is a layout route
 * with its tab strip and one child route per tab (`/dashboard/access/users`); the section's own URL and an unknown
 * tab open the first tab the caller may open. Every page's old URL (`/dashboard/users`) redirects to its tab.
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
import FilesView from '@views/FilesView.jsx';
import QueryView from '@views/QueryView.jsx';
import SearchView from '@views/SearchView.jsx';
import UploadsView from '@views/UploadsView.jsx';
import { AuthProvider, useAuth } from './warden/auth/AuthContext.jsx';
import { dataPlanePage } from './warden/components/DataPlane.jsx';
import WardenLayout from './warden/components/WardenLayout.jsx';
import { ForbiddenState } from './warden/components/UnavailableState.jsx';
import SectionLayout, { SectionIndex } from './warden/components/SectionLayout.jsx';
import { DASHBOARD, LEGACY_PATHS, NAV_ENTRIES, navItem, pathFor } from './warden/navigation.js';
import ApiExplorerView from './warden/views/ApiExplorerView.jsx';
import ConnectView from './warden/views/ConnectView.jsx';
import HomeView from './warden/views/HomeView.jsx';
import LoginView from './warden/views/LoginView.jsx';
import PendingView from './warden/views/PendingView.jsx';
import RequestHistoryView from './warden/views/RequestHistoryView.jsx';
import ServerInfoView from './warden/views/ServerInfoView.jsx';
import SettingsView from './warden/views/SettingsView.jsx';
import SetupView from './warden/views/SetupView.jsx';
import AnalyticsPage from './warden/views/dataPlane/AnalyticsPage.jsx';
import BackupsPage from './warden/views/dataPlane/BackupsPage.jsx';
import SharesPage from './warden/views/dataPlane/SharesPage.jsx';
import SnapshotsPage from './warden/views/dataPlane/SnapshotsPage.jsx';
import CapacityPage from './warden/views/dataPlane/CapacityPage.jsx';
import ClientsPage from './warden/views/dataPlane/ClientsPage.jsx';
import { ClusterPage, StorageNodePage } from './warden/views/dataPlane/ClusterPages.jsx';
import JobsPage from './warden/views/dataPlane/JobsPage.jsx';
import NodeSettingsPage from './warden/views/dataPlane/NodeSettingsPage.jsx';
import {
  StorageJobsPage,
  StorageOverviewPage,
  StoragePoliciesPage,
  StorageRebalancePage,
  StorageRebalancePlanPage,
  StorageVolumesPage,
} from './warden/views/dataPlane/StoragePages.jsx';
import {
  AccountsView,
  AdministratorsView,
  AssignmentsView,
  AuditView,
  CredentialsView,
  EffectivePermissionsView,
  FileHoldsView,
  FileProtocolsView,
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
const DataFiles = dataPlanePage(FilesView);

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
  snapshots: SnapshotsPage,
  shares: SharesPage,
  connect: ConnectView,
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
  fileProtocols: FileProtocolsView,
  sessions: SessionsView,
  fileHolds: FileHoldsView,
  audit: AuditView,
  requests: RequestHistoryView,
  analytics: AnalyticsPage,
  capacity: CapacityPage,
  cluster: ClusterPage,
  storageOverview: StorageOverviewPage,
  storageVolumes: StorageVolumesPage,
  storagePolicies: StoragePoliciesPage,
  storageJobs: StorageJobsPage,
  storageRebalance: StorageRebalancePage,
  jobs: JobsPage,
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

/** Old or shorthand paths keep their query string and hash. */
function RedirectKeepingSearch({ to }) {
  const location = useLocation();
  return <Navigate to={`${to}${location.search}${location.hash}`} replace />;
}

/**
 * A copied PepperX view's absolute path (`/data/containers/:container`, `/node/settings#analytics-settings`,
 * `/analytics/:tab`) lands on the same page under `/dashboard`.
 */
function ContainerRedirect() {
  const location = useLocation();
  return <Navigate to={`${DASHBOARD}${location.pathname}${location.search}${location.hash}`} replace />;
}

/** The old `/dashboard/containers/:container` (and PepperX's `/containers/:container`) is the container's page under Data. */
function LegacyContainerRedirect() {
  const location = useLocation();
  const name = location.pathname.split('/').pop();
  return <Navigate to={`${pathFor('containers')}/${name}${location.search}${location.hash}`} replace />;
}

/** One route per sidebar entry: a page, or a section with its tabs. */
function entryRoute(entry) {
  if (!entry.tabs) return <Route key={entry.id} path={entry.path} element={<Gate item={navItem(entry.id)} />} />;
  return (
    <Route key={entry.id} path={entry.path} element={<SectionLayout entry={entry} />}>
      <Route index element={<SectionIndex entry={entry} />} />
      {entry.tabs.map((item) => (
        <Route key={item.id} path={item.path} element={<Gate item={navItem(item.id)} />} />
      ))}
      {entry.id === 'data' ? <Route path="containers/:container" element={<Gate item={navItem('containers')} page={DataObjects} />} /> : null}
      {entry.id === 'data' ? <Route path="containers/:container/files" element={<Gate item={navItem('objects')} page={DataFiles} />} /> : null}
      {entry.id === 'storage' ? <Route path="rebalance/:id" element={<Gate item={navItem('storageRebalance')} page={StorageRebalancePlanPage} />} /> : null}
      <Route path="*" element={<SectionIndex entry={entry} />} />
    </Route>
  );
}

/** PepperX's old top-level page paths, as the copied views and old bookmarks use them. */
const PEPPERX_PATHS = ['containers', 'objects', 'uploads', 'search', 'query', 'backups', 'capacity', 'clients'];

export default function App() {
  return (
    <AppProvider>
      <AuthProvider>
        <Routes>
          <Route path="/" element={<LoginView />} />
          <Route path="/login" element={<Navigate to="/" replace />} />
          <Route path={DASHBOARD} element={<WardenLayout />}>
            <Route index element={<Navigate to="home" replace />} />
            {NAV_ENTRIES.map(entryRoute)}
            <Route path="analytics/:tab" element={<Gate item={navItem('analytics')} />} />
            <Route path="cluster/storage-nodes/:id" element={<Gate item={navItem('cluster')} page={StorageNodePage} />} />
            <Route path="cluster/*" element={<Navigate to={pathFor('cluster')} replace />} />
            {Object.entries(LEGACY_PATHS).map(([from, to]) => (
              <Route key={from} path={from} element={<RedirectKeepingSearch to={`${DASHBOARD}/${to}`} />} />
            ))}
            <Route path="containers/:container" element={<LegacyContainerRedirect />} />
            <Route path="*" element={<Navigate to="home" replace />} />
          </Route>
          <Route path="/requests" element={<RedirectKeepingSearch to={pathFor('requests')} />} />
          <Route path="/settings" element={<RedirectKeepingSearch to={pathFor('nodeSettings')} />} />
          {PEPPERX_PATHS.map((path) => (
            <Route key={path} path={`/${path}`} element={<RedirectKeepingSearch to={pathFor(path)} />} />
          ))}
          <Route path="/containers/:container" element={<LegacyContainerRedirect />} />
          <Route path="/data/*" element={<ContainerRedirect />} />
          <Route path="/node/*" element={<ContainerRedirect />} />
          <Route path="/cluster/*" element={<ContainerRedirect />} />
          <Route path="/storage/*" element={<ContainerRedirect />} />
          <Route path="/jobs" element={<ContainerRedirect />} />
          <Route path="/analytics" element={<ContainerRedirect />} />
          <Route path="/analytics/:tab" element={<ContainerRedirect />} />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
        <ToastHost />
      </AuthProvider>
    </AppProvider>
  );
}
