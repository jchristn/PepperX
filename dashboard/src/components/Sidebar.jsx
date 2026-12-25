/**
 * Primary navigation.
 *
 * Short and grouped: related pages sit under one entry as tabs (`utils/navigation.js`), so Data holds containers,
 * objects, uploads, search, query, and backups, Storage holds the pages about how safe the data is, and Node holds
 * capacity, clients, and settings. File sharing holds the NFS exports and the keys the 0.7.0 upgrade renamed
 * (and, later, the SMB shares and SMB accounts). Cluster lists controllers and storage nodes on one page.
 * Jobs lists the background jobs of every kind, their schedules, and the loops that drive them. An entry stays active
 * on every tab and detail page under it.
 */

import React from 'react';
import { NavLink } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import {
  ActivityIcon,
  AnalyticsIcon,
  CapacityIcon,
  ChevronLeftIcon,
  ChevronRightIcon,
  ContainerIcon,
  ExplorerIcon,
  FolderIcon,
  HomeIcon,
  NodeIcon,
  SettingsIcon,
} from './Icons.jsx';

const GROUPS = [
  {
    labelKey: 'nav.groupStore',
    items: [
      { to: '/', labelKey: 'nav.home', Icon: HomeIcon, end: true },
      { to: '/data', labelKey: 'nav.data', Icon: ContainerIcon },
    ],
  },
  {
    labelKey: 'nav.groupObservability',
    items: [{ to: '/analytics', labelKey: 'nav.analytics', Icon: AnalyticsIcon }],
  },
  {
    labelKey: 'nav.groupDeveloper',
    items: [{ to: '/explorer', labelKey: 'nav.explorer', Icon: ExplorerIcon }],
  },
  {
    labelKey: 'nav.groupSystem',
    items: [
      { to: '/cluster', labelKey: 'nav.cluster', Icon: NodeIcon },
      { to: '/storage', labelKey: 'nav.storage', Icon: CapacityIcon },
      { to: '/jobs', labelKey: 'nav.jobs', Icon: ActivityIcon },
      { to: '/files', labelKey: 'nav.files', Icon: FolderIcon },
      { to: '/node', labelKey: 'nav.node', Icon: SettingsIcon },
    ],
  },
];

export default function Sidebar({ collapsed, onToggle }) {
  const { t } = useTranslation();

  return (
    <aside className={`sidebar${collapsed ? ' is-collapsed' : ''}`}>
      <div className="sidebar-brand">
        <img className="sidebar-logo" src="/logo.png" alt="" width="26" height="26" />
        {!collapsed ? <span className="sidebar-brand-name">{t('app.name')}</span> : null}
      </div>

      <nav className="sidebar-nav">
        {GROUPS.map((group) => (
          <div className="sidebar-group" key={group.labelKey}>
            {!collapsed ? <div className="sidebar-group-label">{t(group.labelKey)}</div> : null}
            {group.items.map(({ to, labelKey, Icon, end }) => (
              <NavLink
                key={to}
                to={to}
                end={end}
                className={({ isActive }) => `sidebar-link${isActive ? ' is-active' : ''}`}
                title={collapsed ? t(labelKey) : undefined}
              >
                <Icon size={17} />
                {!collapsed ? <span>{t(labelKey)}</span> : null}
              </NavLink>
            ))}
          </div>
        ))}
      </nav>

      <button
        type="button"
        className="sidebar-toggle"
        onClick={onToggle}
        title={collapsed ? t('nav.expand') : t('nav.collapse')}
        aria-label={collapsed ? t('nav.expand') : t('nav.collapse')}
      >
        {collapsed ? <ChevronRightIcon size={16} /> : <ChevronLeftIcon size={16} />}
      </button>
    </aside>
  );
}
