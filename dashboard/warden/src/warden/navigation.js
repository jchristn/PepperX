/**
 * The Warden navigation, one table for the sidebar, the router, the tab strips, the tour, and page titles (ROUTES.md).
 *
 * The sidebar is short: related pages sit under one entry as tabs (the pattern Armada and Pneuma use). An entry is
 * either a page (`home`, `setup`, `analytics`, `explorer`) or a section with `tabs`. Each tab has its own URL,
 * `/dashboard/<section>/<tab>`, so back, forward, and bookmarks land on it; the section's URL opens the first tab
 * the caller may open.
 *
 * `requires` gates visibility (see `auth/access.js`). A section shows only the tabs the caller may open, and is left
 * out of the sidebar when none is left. `status` is `built`, `skeleton` (the backing routes are assumed; none now),
 * or `later` (the item in `planItem` delivers it; the route opens a page that says so).
 *
 * Every page used to sit directly under `/dashboard/` (`/dashboard/users`, `/dashboard/node-settings`). `legacy` keeps
 * that path, and the router redirects it to the tab, with its query string and hash.
 */

import { ActivityIcon, AnalyticsIcon, CapacityIcon, ContainerIcon, ExplorerIcon, HistoryIcon, HomeIcon, NodeIcon, PlayIcon, SettingsIcon } from '@components/Icons.jsx';
import { ClusterIcon, KeyIcon, TenantIcon } from './components/WardenIcons.jsx';

/** Base path of every authenticated route. */
export const DASHBOARD = '/dashboard';

const TENANT_ADMIN = 'tenantAdmin';
const GLOBAL_ADMIN = 'globalAdmin';

const tab = (id, path, requires, extra = {}) => ({ id, path, requires, status: 'built', legacy: path, ...extra });

export const NAV_GROUPS = [
  {
    id: 'start',
    entries: [
      { id: 'home', path: 'home', Icon: HomeIcon, requires: 'any', status: 'built' },
      { id: 'setup', path: 'setup', Icon: PlayIcon, requires: TENANT_ADMIN, status: 'built' },
    ],
  },
  {
    id: 'data',
    entries: [
      {
        id: 'data',
        path: 'data',
        Icon: ContainerIcon,
        tabs: [
          tab('containers', 'containers', { resource: 'Container', operation: 'Read' }),
          tab('objects', 'objects', { resource: 'Object', operation: 'Read' }),
          tab('uploads', 'uploads', { resource: 'Object', operation: 'Read' }),
          tab('search', 'search', { resource: 'Object', operation: 'Read' }),
          tab('query', 'query', { resource: 'SearchIndex', operation: 'Read' }),
          tab('registry', 'registry', TENANT_ADMIN, { tenantScoped: true }),
          tab('backups', 'backups', TENANT_ADMIN),
          // SN13: the tenant's snapshots, clones, and snapshot schedules. A new page, so no old URL.
          tab('snapshots', 'snapshots', { resource: 'Snapshot', operation: 'Read' }, { legacy: null }),
          // FP15.3: the tenant's containers as NFS exports and SMB shares. A new page, so no old URL.
          tab('shares', 'shares', { resource: 'Container', operation: 'Read' }, { legacy: null }),
          // S22.4: S3 endpoints and client snippets for the active tenant. A new page, so no old URL.
          tab('connect', 'connect', 'any', { legacy: null }),
        ],
      },
      { id: 'analytics', path: 'analytics', Icon: AnalyticsIcon, requires: { resource: 'Analytics', operation: 'Read' }, status: 'built' },
    ],
  },
  {
    id: 'govern',
    entries: [
      {
        id: 'tenancy',
        path: 'tenancy',
        Icon: TenantIcon,
        tabs: [tab('tenants', 'tenants', GLOBAL_ADMIN), tab('accounts', 'accounts', GLOBAL_ADMIN)],
      },
      {
        id: 'access',
        path: 'access',
        Icon: KeyIcon,
        tabs: [
          tab('users', 'users', TENANT_ADMIN, { tenantScoped: true }),
          tab('credentials', 'credentials', TENANT_ADMIN, { tenantScoped: true }),
          tab('roles', 'roles', TENANT_ADMIN, { tenantScoped: true }),
          tab('permissions', 'permissions', TENANT_ADMIN, { tenantScoped: true }),
          tab('rolePermissions', 'role-permissions', TENANT_ADMIN, { tenantScoped: true }),
          tab('assignments', 'assignments', TENANT_ADMIN, { tenantScoped: true }),
          tab('effectivePermissions', 'effective-permissions', 'any'),
          // FP9: the tenant's NFS settings and Kerberos realms. A new page, so no old URL.
          tab('fileProtocols', 'file-protocols', TENANT_ADMIN, { tenantScoped: true, legacy: null }),
        ],
      },
      {
        id: 'activity',
        path: 'activity',
        Icon: HistoryIcon,
        tabs: [
          tab('requests', 'requests', 'any'),
          tab('audit', 'audit', { resource: 'Audit', operation: 'Read' }),
          tab('sessions', 'sessions', TENANT_ADMIN, { tenantScoped: true }),
          // FP16.6: what NFS and SMB clients hold in the tenant's containers. A new page, so no old URL.
          tab('fileHolds', 'open-files', TENANT_ADMIN, { tenantScoped: true, legacy: null }),
        ],
      },
    ],
  },
  {
    id: 'system',
    entries: [
      // ST24.3 and ST18.3: the cluster behind Warden and its storage, for system administrators. New pages, so no old URL.
      { id: 'cluster', path: 'cluster', Icon: ClusterIcon, requires: GLOBAL_ADMIN, status: 'built' },
      {
        id: 'storage',
        path: 'storage',
        Icon: CapacityIcon,
        tabs: [
          tab('storageOverview', 'overview', GLOBAL_ADMIN, { legacy: null }),
          tab('storageVolumes', 'volumes', GLOBAL_ADMIN, { legacy: null }),
          tab('storagePolicies', 'policies', GLOBAL_ADMIN, { legacy: null }),
          tab('storageJobs', 'jobs', GLOBAL_ADMIN, { legacy: null }),
          tab('storageRebalance', 'rebalance', GLOBAL_ADMIN, { legacy: null }),
        ],
      },
      // FP3.10: every background job, its schedules, and the liveness loops, for system administrators. A new page, so no old URL.
      { id: 'jobs', path: 'jobs', Icon: ActivityIcon, requires: GLOBAL_ADMIN, status: 'built' },
      {
        id: 'node',
        path: 'node',
        Icon: NodeIcon,
        tabs: [
          tab('capacity', 'capacity', { resource: 'Container', operation: 'Read' }),
          tab('clients', 'clients', GLOBAL_ADMIN),
          tab('nodeSettings', 'settings', GLOBAL_ADMIN, { legacy: 'node-settings' }),
        ],
      },
      {
        id: 'system',
        path: 'system',
        Icon: SettingsIcon,
        tabs: [
          tab('settings', 'settings', GLOBAL_ADMIN),
          tab('proxy', 'proxy', GLOBAL_ADMIN),
          tab('administrators', 'administrators', GLOBAL_ADMIN),
          tab('server', 'server', 'any'),
        ],
      },
      { id: 'explorer', path: 'explorer', Icon: ExplorerIcon, requires: 'any', status: 'built' },
    ],
  },
];

/** Every sidebar entry, flattened, with its group. */
export const NAV_ENTRIES = NAV_GROUPS.flatMap((group) => group.entries.map((entry) => ({ ...entry, group: group.id })));

/**
 * Every page, flattened: the page entries, and each tab of each section. `path` is the full path under
 * `/dashboard/` (`access/users`); `entry` is the sidebar entry the page belongs to.
 */
export const NAV_ITEMS = NAV_ENTRIES.flatMap((entry) =>
  entry.tabs
    ? entry.tabs.map((item) => ({ ...item, path: `${entry.path}/${item.path}`, tabPath: item.path, entry: entry.id, group: entry.group }))
    : [{ ...entry, entry: entry.id }],
);

/** The page with this ID (`users`, `nodeSettings`). */
export function navItem(id) {
  return NAV_ITEMS.find((item) => item.id === id) ?? null;
}

/** The absolute URL of a page: `pathFor('users')` is `/dashboard/access/users`. */
export function pathFor(id) {
  const item = navItem(id);
  return item ? `${DASHBOARD}/${item.path}` : `${DASHBOARD}/home`;
}

/** The tabs of a section the caller may open (`allows` from `useAuth`). */
export function visibleTabs(entry, allows) {
  return (entry.tabs || []).filter((item) => allows(item.requires));
}

/** Whether a sidebar entry is shown: a page the caller may open, or a section with a tab left. */
export function entryVisible(entry, allows) {
  return entry.tabs ? visibleTabs(entry, allows).length > 0 : allows(entry.requires);
}

/** The sidebar groups with only the entries the caller can use; a group with nothing left is dropped. */
export function visibleGroups(allows) {
  return NAV_GROUPS.map((group) => ({ ...group, entries: group.entries.filter((entry) => entryVisible(entry, allows)) })).filter(
    (group) => group.entries.length > 0,
  );
}

/** Old page paths under `/dashboard/` and the tab each one moved to (`users` to `access/users`). */
export const LEGACY_PATHS = Object.fromEntries(NAV_ITEMS.filter((item) => item.legacy).map((item) => [item.legacy, item.path]));

/** The page whose path the URL is under, or null: the section and tab first, then a page entry. */
export function itemForPath(pathname) {
  const rest = String(pathname || '').replace(/^\/dashboard\/?/, '');
  const [head, next] = rest.split('/');
  return NAV_ITEMS.find((item) => item.path === `${head}/${next}`) ?? NAV_ITEMS.find((item) => item.path === head) ?? null;
}
