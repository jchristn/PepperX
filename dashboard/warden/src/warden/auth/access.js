/**
 * What the signed-in principal may see, from `GET /v1.0/whoami` (W4, W5).
 *
 * UI gating only: the server decides every request. These helpers hide navigation and actions a principal cannot use,
 * so a viewer is not offered a Delete button that would answer 403.
 */

/**
 * The role badges the topbar shows (W16.4), highest precedence first. A principal holding several roles gets the
 * first badge in this list that any of its flags, roles, or grants earns, so the badge always names the broadest
 * authority the principal holds:
 *
 * 1. `globalAdmin`: a system administrator (`IsAdmin`, the administrator principal, or the administrator API key).
 * 2. `tenantAdmin`: `IsTenantAdmin`, the built-in `TenantAdmin` role, or a grant of every operation on every
 *    resource type at tenant scope (`fullAccess`).
 * 3. `securityAdmin`: the built-in `SecurityAdmin` role, or a grant that changes identity resources (users,
 *    credentials, sessions, roles, permissions, assignments). Ranked above the data roles because it can grant
 *    itself any of them.
 * 4. `containerAdmin`: the built-in `ContainerAdmin` role, or a grant of every operation (`All` or `Admin`) on
 *    containers.
 * 5. `operator`: the built-in `Editor` role, or a grant that writes data (containers, objects, search indexes,
 *    channels, backups, snapshots).
 * 6. `auditor`: the built-in `Auditor` role, or a grant that reads identity, audit, or request history.
 * 7. `viewer`: the built-in `Viewer` role, or a grant that reads data.
 * 8. `member`: the built-in `TenantMember` role, or nothing above (for example a custom role that only reads tenant
 *    metadata, or no role at all).
 *
 * Built-in roles are recognised by name (from `roles`, or each grant's `role`); custom roles are classified by their
 * grants on the same ladder, so a custom role is badged by what it can actually do. Deny grants never raise a badge.
 */
export const ROLE_BADGES = ['globalAdmin', 'tenantAdmin', 'securityAdmin', 'containerAdmin', 'operator', 'auditor', 'viewer', 'member'];

/** Built-in role names (`BuiltInRoles` on the server, lower-cased) and the badge each earns. `Custom` has no grants. */
const BUILT_IN_BADGES = {
  tenantadmin: 'tenantAdmin',
  securityadmin: 'securityAdmin',
  containeradmin: 'containerAdmin',
  editor: 'operator',
  auditor: 'auditor',
  viewer: 'viewer',
  tenantmember: 'member',
};

/** Identity resource types whose changes make a principal a security administrator. */
const IDENTITY_RESOURCES = ['User', 'Credential', 'Session', 'Role', 'Permission', 'Assignment'];

/** Resource types whose reads make a principal an auditor. */
const AUDIT_RESOURCES = [...IDENTITY_RESOURCES, 'Audit', 'RequestHistory'];

/** Operation names that change a resource. */
const CHANGE_OPERATIONS = ['All', 'Admin', 'Write', 'Create', 'Update', 'Delete'];

/** `OperationTypeEnum` names that a `Write` grant covers. */
const WRITE_COVERS = new Set(['Create', 'Update', 'Delete']);

/** PepperX resource types whose writes make a principal an operator. */
const DATA_RESOURCES = new Set(['Container', 'Object', 'ObjectVersion', 'SearchIndex', 'Channel', 'Script', 'Backup', 'Snapshot', 'SnapshotContent']);

/** Compare enum names whatever their case on the wire. */
const same = (a, b) => String(a || '').toLowerCase() === String(b || '').toLowerCase();

/** Whether the caller is a system administrator (an administrator, or a user with `IsAdmin`). */
export function isGlobalAdmin(whoami) {
  return Boolean(whoami?.isAdmin);
}

/** Whether the caller is a tenant administrator in their own tenant (and not a system administrator). */
export function isTenantAdmin(whoami) {
  return Boolean(whoami?.isTenantAdmin) && !isGlobalAdmin(whoami);
}

function covers(list, wanted) {
  return (list || []).some((entry) => same(entry, 'All') || same(entry, wanted));
}

function operationCovered(operations, wanted) {
  if (covers(operations, wanted)) return true;
  return WRITE_COVERS.has(wanted) && (operations || []).some((entry) => same(entry, 'Write'));
}

/**
 * Whether the caller's effective permissions allow an operation on a resource type anywhere in the tenant (any
 * scope). A matching deny at tenant scope wins over every permit, as on the server.
 *
 * @param {object|null} whoami
 * @param {string} resourceType `ResourceTypeEnum` name.
 * @param {string} operation `OperationTypeEnum` name (`Read`, `Create`, `Update`, `Delete`, `Admin`, ...).
 */
export function can(whoami, resourceType, operation) {
  if (!whoami) return false;
  if (whoami.fullAccess || isGlobalAdmin(whoami) || whoami.isTenantAdmin) return true;
  const grants = whoami.permissions || [];
  const matches = (grant) => covers(grant.resourceTypes, resourceType) && operationCovered(grant.operationTypes, operation);
  const denied = grants.some((grant) => same(grant.type, 'Deny') && same(grant.scope, 'Tenant') && matches(grant));
  if (denied) return false;
  return grants.some((grant) => !same(grant.type, 'Deny') && matches(grant));
}

function anyOf(list, names) {
  return (list || []).some((entry) => names.some((name) => same(entry, name)));
}

/** The badge one permit grant earns on its own, from its resource types, operations, and scope (see `ROLE_BADGES`). */
function grantBadge(grant) {
  const resources = grant.resourceTypes || [];
  const operations = grant.operationTypes || [];
  const allResources = anyOf(resources, ['All']);
  const changes = anyOf(operations, CHANGE_OPERATIONS);
  if (allResources && anyOf(operations, ['All']) && same(grant.scope, 'Tenant')) return 'tenantAdmin';
  if (changes && (allResources || anyOf(resources, IDENTITY_RESOURCES))) return 'securityAdmin';
  if (anyOf(operations, ['All', 'Admin']) && anyOf(resources, ['Container'])) return 'containerAdmin';
  if (changes && anyOf(resources, [...DATA_RESOURCES])) return 'operator';
  if (allResources || anyOf(resources, AUDIT_RESOURCES)) return 'auditor';
  if (anyOf(resources, [...DATA_RESOURCES])) return 'viewer';
  return 'member';
}

/**
 * The topbar badge for a caller: the highest-precedence badge in `ROLE_BADGES` that its flags, built-in role names,
 * or permit grants earn.
 */
export function roleBadge(whoami) {
  if (isGlobalAdmin(whoami)) return 'globalAdmin';
  if (whoami?.isTenantAdmin || whoami?.fullAccess) return 'tenantAdmin';
  let best = 'member';
  const consider = (badge) => {
    if (badge && ROLE_BADGES.indexOf(badge) < ROLE_BADGES.indexOf(best)) best = badge;
  };
  for (const name of whoami?.roles || []) consider(BUILT_IN_BADGES[String(name || '').toLowerCase()]);
  for (const grant of whoami?.permissions || []) {
    if (same(grant.type, 'Deny')) continue;
    const builtIn = grant.role ? BUILT_IN_BADGES[String(grant.role).toLowerCase()] : undefined;
    consider(builtIn || grantBadge(grant));
  }
  return best;
}

/**
 * Whether a navigation item is visible. `requires` is one of:
 * - `'any'`: every signed-in principal;
 * - `'globalAdmin'`: system administrators only;
 * - `'tenantAdmin'`: tenant or system administrators;
 * - `{ resource, operation }`: an effective permission.
 */
export function allows(whoami, requires = 'any') {
  if (!whoami) return false;
  if (requires === 'any') return true;
  if (requires === 'globalAdmin') return isGlobalAdmin(whoami);
  if (requires === 'tenantAdmin') return isGlobalAdmin(whoami) || Boolean(whoami.isTenantAdmin);
  if (typeof requires === 'object') return can(whoami, requires.resource, requires.operation || 'Read');
  return false;
}
