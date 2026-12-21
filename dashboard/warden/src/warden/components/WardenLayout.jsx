/**
 * The authenticated shell: sidebar, topbar, and the routed page. Also keeps `document.title` in step with the
 * route and the language (DASHBOARD_STYLE_AND_USABILITY.md, Header Requirements).
 */

import React, { useEffect, useState } from 'react';
import { Navigate, Outlet, useLocation } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { LoadingState } from '@components/EmptyState.jsx';
import { useAuth } from '../auth/AuthContext.jsx';
import { itemForPath } from '../navigation.js';
import { TourProvider } from './Tour.jsx';
import WardenSidebar from './WardenSidebar.jsx';
import WardenTopbar from './WardenTopbar.jsx';

const COLLAPSE_KEY = 'warden.sidebarCollapsed';

/** Route guard (FRONTEND_ARCHITECTURE.md, Protected Route Pattern): no private content flickers during restore. */
export function ProtectedRoute({ children }) {
  const { t } = useTranslation();
  const { isAuthenticated, isRestoring } = useAuth();
  const location = useLocation();

  if (isRestoring) {
    return (
      <div className="warden-restoring" role="status">
        <LoadingState />
        <span className="visually-hidden">{t('warden.auth.restoring')}</span>
      </div>
    );
  }
  if (!isAuthenticated) return <Navigate to="/" state={{ from: location }} replace />;
  return children;
}

export default function WardenLayout() {
  const { t } = useTranslation();
  const location = useLocation();
  const [collapsed, setCollapsed] = useState(() => {
    try {
      return window.localStorage.getItem(COLLAPSE_KEY) === 'true';
    } catch {
      return false;
    }
  });

  useEffect(() => {
    try {
      window.localStorage.setItem(COLLAPSE_KEY, collapsed ? 'true' : 'false');
    } catch {
      // Layout preference only.
    }
  }, [collapsed]);

  const item = itemForPath(location.pathname);
  useEffect(() => {
    // The Snapshots page is about one container when its address names one, so the tab says which.
    const container = item?.id === 'snapshots' ? new URLSearchParams(location.search).get('container') : null;
    const name = item ? t(`warden.nav.${item.id}`) : null;
    const page = container ? t('warden.snapshots.listTitle', { container }) : name;
    document.title = page ? t('warden.app.pageTitle', { page }) : t('warden.app.title');
  }, [item, location.search, t]);

  return (
    <ProtectedRoute>
      <TourProvider>
        <div className={`app-shell${collapsed ? ' is-collapsed' : ''}`}>
          <WardenSidebar collapsed={collapsed} onToggle={() => setCollapsed((previous) => !previous)} />
          <div className="app-main">
            <WardenTopbar />
            <main className="app-content">
              <Outlet />
            </main>
          </div>
        </div>
      </TourProvider>
    </ProtectedRoute>
  );
}
