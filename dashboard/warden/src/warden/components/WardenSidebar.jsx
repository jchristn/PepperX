/**
 * Grouped navigation (W16.4): Start, Data, Provision, Govern, Observe, System. Items the caller cannot use are
 * hidden, and a group with nothing left is dropped. The footer carries the version and the server's status.
 */

import React from 'react';
import { NavLink } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { ChevronLeftIcon, ChevronRightIcon } from '@components/Icons.jsx';
import { useAuth } from '../auth/AuthContext.jsx';
import { DASHBOARD, NAV_GROUPS } from '../navigation.js';

export default function WardenSidebar({ collapsed, onToggle }) {
  const { t } = useTranslation();
  const { allows, health } = useAuth();

  const groups = NAV_GROUPS.map((group) => ({ ...group, items: group.items.filter((item) => allows(item.requires)) })).filter(
    (group) => group.items.length > 0,
  );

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
            {group.items.map(({ id, path, Icon, status }) => (
              <NavLink
                key={id}
                to={`${DASHBOARD}/${path}`}
                className={({ isActive }) => `sidebar-link${isActive ? ' is-active' : ''}${status === 'later' ? ' is-pending' : ''}`}
                title={collapsed ? t(`warden.nav.${id}`) : status === 'later' ? t('warden.shell.pendingItem') : undefined}
              >
                <Icon size={17} />
                {!collapsed ? <span>{t(`warden.nav.${id}`)}</span> : null}
              </NavLink>
            ))}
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
