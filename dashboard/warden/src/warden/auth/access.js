/**
 * What the signed-in principal may see, from `GET /v1.0/whoami` (W4, W5).
 *
 * UI gating only: the server decides every request. These helpers hide navigation and actions a principal cannot use,
 * so a viewer is not offered a Delete button that would answer 403.
 */

/** The four role badges the topbar shows (W16.4). */
export const ROLE_BADGES = ['globalAdmin', 'tenantAdmin', 'operator', 'viewer'];

/** `OperationTypeEnum` names that a `Write` grant covers. */
const WRITE_COVERS = new Set(['Create', 'Update', 'Delete']);

/** PepperX resource types whose writes make a principal an operator. */
const DATA_RESOURCES = new Set(['Container', 'Object', 'SearchIndex', 'Channel', 'Backup']);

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

/** The topbar badge for a caller. */
export function roleBadge(whoami) {
  if (isGlobalAdmin(whoami)) return 'globalAdmin';
  if (isTenantAdmin(whoami)) return 'tenantAdmin';
  if (whoami?.fullAccess) return 'operator';
  const writes = (whoami?.permissions || []).some(
    (grant) =>
      !same(grant.type, 'Deny') &&
      (grant.resourceTypes || []).some((type) => same(type, 'All') || [...DATA_RESOURCES].some((data) => same(type, data))) &&
      (grant.operationTypes || []).some((op) => ['All', 'Write', 'Create', 'Update', 'Delete', 'Admin'].some((w) => same(op, w))),
  );
  return writes ? 'operator' : 'viewer';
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
