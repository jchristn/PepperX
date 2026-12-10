/**
 * Grouped navigation (W16.4): Start, Data, Govern, System. Related pages sit under one entry as tabs
 * (`navigation.js`), so the list stays short. An entry the caller cannot use is hidden (a section when none of its
 * tabs is left), and a group with nothing left is dropped. An entry stays active on every tab and detail page under
 * it. The footer carries the version.
 */

import React from 'react';
import { NavLink } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { ChevronLeftIcon, ChevronRightIcon } from '@components/Icons.jsx';
import { useAuth } from '../auth/AuthContext.jsx';
import { DASHBOARD, visibleGroups } from '../navigation.js';

export default function WardenSidebar({ collapsed, onToggle }) {
  const { t } = useTranslation();
  const { allows, health } = useAuth();

  const groups = visibleGroups(allows);

  return (
    <aside className={`sidebar${collapsed ? ' is-collapsed' : ''}`}>
      <div className="sidebar-brand">
        <img className="sidebar-logo" src="/logo.png" alt="" width="26" height="26" />
        {!collapsed ? <span className="sidebar-brand-name">{t('warden.app.name')}</span> : null}
      </div>

      <nav className="sidebar-nav" aria-label={t('warden.shell.navigation')}>
        {groups.map((group) => (
          <div className="sidebar-group" key={group.id} data-tour={`group-${group.id}`}>
            {!collapsed ? <div className="sidebar-group-label">{t(`warden.nav.group.${group.id}`)}</div> : null}
            {group.entries.map(({ id, path, Icon, status, tabs }) => {
              const label = t(tabs ? `warden.nav.section.${id}` : `warden.nav.${id}`);
              return (
                <NavLink
                  key={id}
                  to={`${DASHBOARD}/${path}`}
                  className={({ isActive }) => `sidebar-link${isActive ? ' is-active' : ''}${status === 'later' ? ' is-pending' : ''}`}
                  title={collapsed ? label : status === 'later' ? t('warden.shell.pendingItem') : undefined}
                >
                  <Icon size={17} />
                  {!collapsed ? <span>{label}</span> : null}
                </NavLink>
              );
            })}
          </div>
        ))}
      </nav>

      {!collapsed ? (
        <div className="warden-sidebar-footer">
          <span>{t('warden.shell.version', { version: health.report?.version || t('warden.common.unknown') })}</span>
        </div>
      ) : null}

      <button
        type="button"
        className="sidebar-toggle"
        onClick={onToggle}
        title={collapsed ? t('warden.shell.expand') : t('warden.shell.collapse')}
        aria-label={collapsed ? t('warden.shell.expand') : t('warden.shell.collapse')}
      >
        {collapsed ? <ChevronRightIcon size={16} /> : <ChevronLeftIcon size={16} />}
      </button>
    </aside>
  );
}
