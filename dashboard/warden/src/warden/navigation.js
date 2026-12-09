/**
 * The Warden navigation, one table for the sidebar, the router, and page titles (ROUTES.md).
 *
 * `requires` gates visibility (see `auth/access.js`). `status` is `built`, `skeleton` (the backing routes are assumed: the W14 proxy routes), or
 * `later` (the item in `planItem` delivers it; the route opens a page that says so).
 */

import {
  AnalyticsIcon,
  BackupIcon,
  CapacityIcon,
  ContainerIcon,
  ExplorerIcon,
  FileIcon,
  HistoryIcon,
  HomeIcon,
  PlayIcon,
  QueryIcon,
  SearchIcon,
  SettingsIcon,
  TerminalIcon,
  UploadIcon,
} from '@components/Icons.jsx';
import {
  AccountIcon,
  AdminIcon,
  AssignmentIcon,
  AuditIcon,
  EyeIcon,
  KeyIcon,
  LinkIcon,
  PermissionIcon,
  ProxyIcon,
  RegistryIcon,
  RoleIcon,
  ServerIcon,
  SessionIcon,
  TenantIcon,
  UserIcon,
} from './components/WardenIcons.jsx';

/** Base path of every authenticated route. */
export const DASHBOARD = '/dashboard';

const TENANT_ADMIN = 'tenantAdmin';
const GLOBAL_ADMIN = 'globalAdmin';

export const NAV_GROUPS = [
  {
    id: 'start',
    items: [
      { id: 'home', path: 'home', Icon: HomeIcon, requires: 'any', status: 'built' },
      { id: 'setup', path: 'setup', Icon: PlayIcon, requires: TENANT_ADMIN, status: 'built' },
    ],
  },
  {
    id: 'data',
    items: [
      { id: 'containers', path: 'containers', Icon: ContainerIcon, requires: { resource: 'Container', operation: 'Read' }, status: 'built' },
      { id: 'objects', path: 'objects', Icon: FileIcon, requires: { resource: 'Object', operation: 'Read' }, status: 'built' },
      { id: 'uploads', path: 'uploads', Icon: UploadIcon, requires: { resource: 'Object', operation: 'Read' }, status: 'built' },
      { id: 'search', path: 'search', Icon: SearchIcon, requires: { resource: 'Object', operation: 'Read' }, status: 'built' },
      { id: 'query', path: 'query', Icon: QueryIcon, requires: { resource: 'SearchIndex', operation: 'Read' }, status: 'built' },
      { id: 'backups', path: 'backups', Icon: BackupIcon, requires: TENANT_ADMIN, status: 'later', planItem: 'W16.6' },
      { id: 'clients', path: 'clients', Icon: TerminalIcon, requires: GLOBAL_ADMIN, status: 'later', planItem: 'W16.6' },
    ],
  },
  {
    id: 'provision',
    items: [
      { id: 'tenants', path: 'tenants', Icon: TenantIcon, requires: GLOBAL_ADMIN, status: 'built' },
      { id: 'accounts', path: 'accounts', Icon: AccountIcon, requires: GLOBAL_ADMIN, status: 'built' },
      { id: 'administrators', path: 'administrators', Icon: AdminIcon, requires: GLOBAL_ADMIN, status: 'built' },
      { id: 'users', path: 'users', Icon: UserIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
      { id: 'credentials', path: 'credentials', Icon: KeyIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
      { id: 'registry', path: 'registry', Icon: RegistryIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
    ],
  },
  {
    id: 'govern',
    items: [
      { id: 'roles', path: 'roles', Icon: RoleIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
      { id: 'permissions', path: 'permissions', Icon: PermissionIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
      { id: 'rolePermissions', path: 'role-permissions', Icon: LinkIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
      { id: 'assignments', path: 'assignments', Icon: AssignmentIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
      { id: 'effectivePermissions', path: 'effective-permissions', Icon: EyeIcon, requires: 'any', status: 'built' },
      { id: 'sessions', path: 'sessions', Icon: SessionIcon, requires: TENANT_ADMIN, status: 'built', tenantScoped: true },
      { id: 'audit', path: 'audit', Icon: AuditIcon, requires: { resource: 'Audit', operation: 'Read' }, status: 'built' },
    ],
  },
  {
    id: 'observe',
    items: [
      { id: 'requests', path: 'requests', Icon: HistoryIcon, requires: 'any', status: 'built' },
      { id: 'analytics', path: 'analytics', Icon: AnalyticsIcon, requires: { resource: 'Analytics', operation: 'Read' }, status: 'later', planItem: 'W16.6' },
      { id: 'capacity', path: 'capacity', Icon: CapacityIcon, requires: GLOBAL_ADMIN, status: 'later', planItem: 'W16.6' },
      { id: 'explorer', path: 'explorer', Icon: ExplorerIcon, requires: 'any', status: 'built' },
    ],
  },
  {
    id: 'system',
    items: [
      { id: 'proxy', path: 'proxy', Icon: ProxyIcon, requires: GLOBAL_ADMIN, status: 'skeleton', planItem: 'W14' },
      { id: 'settings', path: 'settings', Icon: SettingsIcon, requires: GLOBAL_ADMIN, status: 'built' },
      { id: 'nodeSettings', path: 'node-settings', Icon: SettingsIcon, requires: GLOBAL_ADMIN, status: 'later', planItem: 'W16.6' },
      { id: 'server', path: 'server', Icon: ServerIcon, requires: 'any', status: 'built' },
    ],
  },
];

/** Every navigation item, flattened, with its group. */
export const NAV_ITEMS = NAV_GROUPS.flatMap((group) => group.items.map((item) => ({ ...item, group: group.id })));

/** The item whose path the URL is under, or null. */
export function itemForPath(pathname) {
  const rest = String(pathname || '').replace(/^\/dashboard\/?/, '');
  const head = rest.split('/')[0];
  return NAV_ITEMS.find((item) => item.path === head) ?? null;
}
