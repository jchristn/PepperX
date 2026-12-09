/**
 * Warden's routes (ROUTES.md). `/` is the login page; everything else sits under `/dashboard`, behind the session
 * guard in `WardenLayout`. Each page is gated by the role its sidebar entry needs, so a typed URL shows the
 * "not allowed" state rather than a page that would fail on every call.
 *
 * The copied PepperX routes live in `PepperXApp.jsx` and are not mounted here; the data plane pages come back in
 * W16.6, through Warden.
 */

import React from 'react';
import { Navigate, Route, Routes, useLocation } from 'react-router-dom';

import { AppProvider } from '@context/AppContext.jsx';
import ToastHost from '@components/Toast.jsx';
import { AuthProvider, useAuth } from './warden/auth/AuthContext.jsx';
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

/** The page for each navigation item; items without one render `PendingView`. */
export const PAGES = {
  home: HomeView,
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
  explorer: ApiExplorerView,
  proxy: ProxyView,
  settings: SettingsView,
  server: ServerInfoView,
};

/** Show the page when the principal's role allows it. */
function Gate({ item }) {
  const { allows } = useAuth();
  if (!allows(item.requires)) return <ForbiddenState />;
  const Page = PAGES[item.id];
  return Page ? <Page /> : <PendingView item={item} />;
}

/** Old or shorthand paths keep their query string. */
function RedirectKeepingSearch({ to }) {
  const location = useLocation();
  return <Navigate to={`${to}${location.search}`} replace />;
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
            <Route path="*" element={<Navigate to="home" replace />} />
          </Route>
          <Route path="/requests" element={<RedirectKeepingSearch to={`${DASHBOARD}/requests`} />} />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
        <ToastHost />
      </AuthProvider>
    </AppProvider>
  );
}
