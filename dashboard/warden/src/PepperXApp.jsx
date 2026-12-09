/**
 * The PepperX dashboard's routes, kept as copied (W16.1) so its tests run unchanged; Warden's app is App.jsx.
 *
 * Everything except `/connect` sits behind `Layout`, which redirects to the connect screen when no
 * endpoint is set; there is no useful state to render without a node.
 */

import React from 'react';
import { Navigate, Route, Routes, useLocation } from 'react-router-dom';

import { AppProvider } from '@context/AppContext.jsx';
import Layout from '@components/Layout.jsx';
import SetupWizard from '@components/SetupWizard.jsx';
import ToastHost from '@components/Toast.jsx';
import AnalyticsView from '@views/AnalyticsView.jsx';
import ApiExplorerView from '@views/ApiExplorerView.jsx';
import BackupsView from '@views/BackupsView.jsx';
import ClientsView from '@views/ClientsView.jsx';
import CapacityView from '@views/CapacityView.jsx';
import ConnectView from '@views/ConnectView.jsx';
import ContainersView from '@views/ContainersView.jsx';
import HomeView from '@views/HomeView.jsx';
import ObjectsView from '@views/ObjectsView.jsx';
import QueryView from '@views/QueryView.jsx';
import SearchView from '@views/SearchView.jsx';
import SettingsView from '@views/SettingsView.jsx';
import UploadsView from '@views/UploadsView.jsx';

/**
 * Redirect that keeps the query string, so an old `/requests?range=week` link, or `/analytics?...`,
 * lands on the same data (M25.10).
 */
export function RedirectKeepingSearch({ to }) {
  const location = useLocation();
  return <Navigate to={`${to}${location.search}`} replace />;
}

export default function App() {
  return (
    <AppProvider>
      <Routes>
        <Route path="/connect" element={<ConnectView />} />
        <Route element={<Layout />}>
          <Route index element={<HomeView />} />
          <Route path="containers" element={<ContainersView />} />
          <Route path="containers/:container" element={<ObjectsView />} />
          <Route path="objects" element={<ObjectsView />} />
          <Route path="uploads" element={<UploadsView />} />
          <Route path="search" element={<SearchView />} />
          <Route path="query" element={<QueryView />} />
          <Route path="capacity" element={<CapacityView />} />
          <Route path="analytics" element={<RedirectKeepingSearch to="/analytics/protocols" />} />
          <Route path="analytics/:tab" element={<AnalyticsView />} />
          <Route path="requests" element={<RedirectKeepingSearch to="/analytics/requests" />} />
          {/* Observability became the last section of the Analytics page. */}
          <Route path="observability" element={<Navigate to="/analytics/protocols#observability" replace />} />
          <Route path="explorer" element={<ApiExplorerView />} />
          <Route path="clients" element={<ClientsView />} />
          <Route path="backups" element={<BackupsView />} />
          <Route path="settings" element={<SettingsView />} />
        </Route>
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>

      <SetupWizard />
      <ToastHost />
    </AppProvider>
  );
}
