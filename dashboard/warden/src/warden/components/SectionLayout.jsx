/**
 * A section page (`navigation.js`): the tab strip of the tabs the caller may open, above the routed tab. The copied
 * `SectionTabs` draws the strip, so both dashboards share one look; this file only filters by role.
 */

import React from 'react';
import { Navigate, Outlet } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import SectionTabs from '@components/SectionTabs.jsx';
import { useAuth } from '../auth/AuthContext.jsx';
import { DASHBOARD, visibleTabs } from '../navigation.js';
import { ForbiddenState } from './UnavailableState.jsx';

export default function SectionLayout({ entry }) {
  const { t } = useTranslation();
  const { allows } = useAuth();
  const tabs = visibleTabs(entry, allows).map((item) => ({ key: item.id, to: `${DASHBOARD}/${entry.path}/${item.path}`, label: t(`warden.nav.${item.id}`) }));
  return (
    <div className="section-page" data-section={entry.id} data-tour={`section-${entry.id}`}>
      <SectionTabs label={t('warden.shell.sectionTabs', { section: t(`warden.nav.section.${entry.id}`) })} tabs={tabs} />
      <Outlet />
    </div>
  );
}

/** The section's own URL, or an unknown tab under it: the first tab the caller may open, or "not allowed". */
export function SectionIndex({ entry }) {
  const { allows } = useAuth();
  const [first] = visibleTabs(entry, allows);
  if (!first) return <ForbiddenState />;
  return <Navigate to={`${DASHBOARD}/${entry.path}/${first.path}`} replace />;
}
