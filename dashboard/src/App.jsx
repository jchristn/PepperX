/**
 * Routes.
 *
 * Everything except `/connect` sits behind `Layout`, which redirects to the connect screen when no
 * endpoint is set; there is no useful state to render without a node.
 */

import React from 'react';
import { Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { AppProvider } from '@context/AppContext.jsx';
import Layout from '@components/Layout.jsx';
import SectionTabs from '@components/SectionTabs.jsx';
import SetupWizard from '@components/SetupWizard.jsx';
import ToastHost from '@components/Toast.jsx';
import AnalyticsView from '@views/AnalyticsView.jsx';
import ApiExplorerView from '@views/ApiExplorerView.jsx';
import BackupsView from '@views/BackupsView.jsx';
import ClientsView from '@views/ClientsView.jsx';
import CapacityView from '@views/CapacityView.jsx';
import ClusterView from '@views/ClusterView.jsx';
import ConnectView from '@views/ConnectView.jsx';
import ContainerLineageView from '@views/ContainerLineageView.jsx';
import ContainerSnapshotsView from '@views/ContainerSnapshotsView.jsx';
import ContainersView from '@views/ContainersView.jsx';
import FileHoldsView from '@views/FileHoldsView.jsx';
import FilesView from '@views/FilesView.jsx';
import HomeView from '@views/HomeView.jsx';
import JobsView from '@views/JobsView.jsx';
import KeyRenamesView from '@views/KeyRenamesView.jsx';
import NfsExportsView from '@views/NfsExportsView.jsx';
import ObjectsView from '@views/ObjectsView.jsx';
import PoliciesView from '@views/PoliciesView.jsx';
import QueryView from '@views/QueryView.jsx';
import RebalancePlanView from '@views/RebalancePlanView.jsx';
import RebalanceView from '@views/RebalanceView.jsx';
import SearchView from '@views/SearchView.jsx';
import SettingsView from '@views/SettingsView.jsx';
import SmbAccountsView from '@views/SmbAccountsView.jsx';
import SmbSharesView from '@views/SmbSharesView.jsx';
import SnapshotDetailView from '@views/SnapshotDetailView.jsx';
import SnapshotsView from '@views/SnapshotsView.jsx';
import StorageJobsView from '@views/StorageJobsView.jsx';
import StorageNodeView from '@views/StorageNodeView.jsx';
import StorageOverviewView from '@views/StorageOverviewView.jsx';
import UploadsView from '@views/UploadsView.jsx';
import VolumesView from '@views/VolumesView.jsx';
import { LEGACY_PATHS, SECTIONS, tabPath } from '@utils/navigation.js';

/**
 * Redirect that keeps the query string and the hash, so an old `/requests?range=week` link, `/analytics?...`, or
 * `/settings#analytics-settings` lands on the same data (M25.10).
 */
export function RedirectKeepingSearch({ to }) {
  const location = useLocation();
  return <Navigate to={`${to}${location.search}${location.hash}`} replace />;
}

/** An old `/containers/:container` link lands on the same container under Data. */
function ContainerRedirect() {
  const location = useLocation();
  return <Navigate to={`${SECTIONS.data.path}${location.pathname}${location.search}${location.hash}`} replace />;
}

/** A section page: its tab strip above the routed tab. */
function SectionLayout({ section }) {
  const { t } = useTranslation();
  const tabs = section.tabs.map((tab) => ({ key: tab.id, to: `${section.path}/${tab.id}`, label: t(tab.labelKey) }));
  return (
    <div className="section-page" data-section={section.id}>
      <SectionTabs label={t('nav.sectionTabs', { section: t(section.labelKey) })} tabs={tabs} />
      <Outlet />
    </div>
  );
}

export default function App() {
  return (
    <AppProvider>
      <Routes>
        <Route path="/connect" element={<ConnectView />} />
        <Route element={<Layout />}>
          <Route index element={<HomeView />} />
          <Route path="data" element={<SectionLayout section={SECTIONS.data} />}>
            <Route index element={<Navigate to={tabPath('data', 'containers')} replace />} />
            <Route path="containers" element={<ContainersView />} />
            <Route path="containers/:container" element={<ObjectsView />} />
            <Route path="containers/:container/files" element={<FilesView />} />
            <Route path="containers/:container/snapshots" element={<ContainerSnapshotsView />} />
            <Route path="containers/:container/snapshots/:snapshot" element={<SnapshotDetailView />} />
            <Route path="containers/:container/lineage" element={<ContainerLineageView />} />
            <Route path="containers/:container/key-renames" element={<KeyRenamesView />} />
            <Route path="objects" element={<ObjectsView />} />
            <Route path="uploads" element={<UploadsView />} />
            <Route path="search" element={<SearchView />} />
            <Route path="query" element={<QueryView />} />
            <Route path="backups" element={<BackupsView />} />
            <Route path="snapshots" element={<SnapshotsView />} />
            <Route path="*" element={<Navigate to={tabPath('data', 'containers')} replace />} />
          </Route>
          <Route path="cluster" element={<ClusterView />} />
          <Route path="cluster/storage-nodes/:id" element={<StorageNodeView />} />
          <Route path="jobs" element={<JobsView />} />
          <Route path="storage" element={<SectionLayout section={SECTIONS.storage} />}>
            <Route index element={<Navigate to={tabPath('storage', 'overview')} replace />} />
            <Route path="overview" element={<StorageOverviewView />} />
            <Route path="volumes" element={<VolumesView />} />
            <Route path="policies" element={<PoliciesView />} />
            <Route path="jobs" element={<StorageJobsView />} />
            <Route path="rebalance" element={<RebalanceView />} />
            <Route path="rebalance/:id" element={<RebalancePlanView />} />
            <Route path="*" element={<Navigate to={tabPath('storage', 'overview')} replace />} />
          </Route>
          <Route path="files" element={<SectionLayout section={SECTIONS.files} />}>
            <Route index element={<RedirectKeepingSearch to={tabPath('files', SECTIONS.files.tabs[0].id)} />} />
            <Route path="exports" element={<NfsExportsView />} />
            <Route path="shares" element={<SmbSharesView />} />
            <Route path="accounts" element={<SmbAccountsView />} />
            <Route path="open-files" element={<FileHoldsView />} />
            <Route path="key-renames" element={<KeyRenamesView />} />
            <Route path="*" element={<Navigate to={tabPath('files', SECTIONS.files.tabs[0].id)} replace />} />
          </Route>
          <Route path="node" element={<SectionLayout section={SECTIONS.node} />}>
            <Route index element={<Navigate to={tabPath('node', 'capacity')} replace />} />
            <Route path="capacity" element={<CapacityView />} />
            <Route path="clients" element={<ClientsView />} />
            <Route path="settings" element={<SettingsView />} />
            <Route path="*" element={<Navigate to={tabPath('node', 'capacity')} replace />} />
          </Route>
          <Route path="analytics" element={<RedirectKeepingSearch to="/analytics/protocols" />} />
          <Route path="analytics/:tab" element={<AnalyticsView />} />
          <Route path="requests" element={<RedirectKeepingSearch to="/analytics/requests" />} />
          {/* Observability became the last section of the Analytics page. */}
          <Route path="observability" element={<Navigate to="/analytics/protocols#observability" replace />} />
          <Route path="explorer" element={<ApiExplorerView />} />
          {/* The pages that moved into the Data and Node sections keep their old URLs as redirects. */}
          {Object.entries(LEGACY_PATHS).map(([from, to]) => (
            <Route key={from} path={from.slice(1)} element={<RedirectKeepingSearch to={to} />} />
          ))}
          <Route path="containers/:container" element={<ContainerRedirect />} />
          <Route path="containers/:container/*" element={<ContainerRedirect />} />
        </Route>
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>

      <SetupWizard />
      <ToastHost />
    </AppProvider>
  );
}
