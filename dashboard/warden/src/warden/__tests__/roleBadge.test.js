/**
 * Topbar role badges (W16.4): every built-in role (`BuiltInRoles` on the server), custom roles classified by their
 * grants, and the precedence for principals holding several roles. Whoami bodies are shaped as Warden returns them:
 * camelCase enum names and each grant tagged with the role it came from.
 */

import { describe, expect, it } from 'vitest';

import { ROLE_BADGES, roleBadge } from '../auth/access.js';

const IDENTITY = ['user', 'credential', 'session', 'role', 'permission', 'assignment', 'audit', 'tenant'];
const grant = (role, resourceTypes, operationTypes, scope = 'tenant') => ({ name: `${role} grant`, type: 'permit', resourceTypes, operationTypes, scope, role });

/** The grants each built-in role carries, mirroring `BuiltInRoles.Build`. */
const BUILT_IN = {
  TenantAdmin: [grant('TenantAdmin', ['all'], ['all'])],
  SecurityAdmin: [grant('SecurityAdmin', IDENTITY, ['admin']), grant('SecurityAdmin', [...IDENTITY, 'requestHistory'], ['read'])],
  Auditor: [grant('Auditor', [...IDENTITY, 'requestHistory'], ['read'])],
  ContainerAdmin: [grant('ContainerAdmin', ['container', 'object', 'searchIndex', 'backup', 'analytics'], ['all'], 'resource')],
  Editor: [grant('Editor', ['object', 'searchIndex', 'channel'], ['read', 'write', 'delete'], 'resource'), grant('Editor', ['container'], ['read'], 'resource')],
  Viewer: [grant('Viewer', ['container', 'object', 'searchIndex', 'channel'], ['read'], 'resource')],
  TenantMember: [grant('TenantMember', ['tenant'], ['read'])],
  Custom: [],
};

const user = (roles, extra = {}) => ({
  principalType: 'user',
  isAdmin: false,
  isTenantAdmin: false,
  fullAccess: false,
  roles,
  permissions: roles.flatMap((name) => BUILT_IN[name] || []),
  ...extra,
});

describe('role badges', () => {
  it('badges every built-in role', () => {
    // TenantAdmin holds every operation on every resource, so Warden reports fullAccess for it.
    expect(roleBadge(user(['TenantAdmin'], { fullAccess: true }))).toBe('tenantAdmin');
    expect(roleBadge(user(['TenantAdmin']))).toBe('tenantAdmin');
    expect(roleBadge(user(['SecurityAdmin']))).toBe('securityAdmin');
    expect(roleBadge(user(['Auditor']))).toBe('auditor');
    expect(roleBadge(user(['ContainerAdmin']))).toBe('containerAdmin');
    expect(roleBadge(user(['Editor']))).toBe('operator');
    expect(roleBadge(user(['Viewer']))).toBe('viewer');
    expect(roleBadge(user(['TenantMember']))).toBe('member');
    expect(roleBadge(user(['Custom']))).toBe('member');
    expect(roleBadge(user([]))).toBe('member');
  });

  it('badges the flags above any role', () => {
    expect(roleBadge(user(['Viewer'], { isAdmin: true }))).toBe('globalAdmin');
    expect(roleBadge({ principalType: 'administrator', isAdmin: true, fullAccess: true, roles: [], permissions: [] })).toBe('globalAdmin');
    expect(roleBadge(user(['Viewer'], { isTenantAdmin: true, fullAccess: true }))).toBe('tenantAdmin');
  });

  it('badges a SecurityAdmin known only from its role name or only from its grants', () => {
    expect(roleBadge({ roles: ['SecurityAdmin'], permissions: [] })).toBe('securityAdmin');
    expect(roleBadge({ roles: [], permissions: BUILT_IN.SecurityAdmin })).toBe('securityAdmin');
    expect(roleBadge({ roles: ['securityadmin'], permissions: [] })).toBe('securityAdmin');
  });

  it('gives a principal with several roles the highest badge, whatever the order', () => {
    const cases = [
      [['Viewer', 'SecurityAdmin'], 'securityAdmin'],
      [['Auditor', 'Editor'], 'operator'],
      [['Editor', 'ContainerAdmin'], 'containerAdmin'],
      [['ContainerAdmin', 'SecurityAdmin'], 'securityAdmin'],
      [['Viewer', 'Auditor'], 'auditor'],
      [['TenantMember', 'Viewer'], 'viewer'],
      [['SecurityAdmin', 'TenantAdmin'], 'tenantAdmin'],
    ];
    for (const [roles, expected] of cases) {
      expect(roleBadge(user(roles)), roles.join('+')).toBe(expected);
      expect(roleBadge(user([...roles].reverse())), [...roles].reverse().join('+')).toBe(expected);
    }
  });

  it('classifies custom roles by their grants', () => {
    const custom = (resourceTypes, operationTypes, scope = 'tenant') => ({ roles: ['Custom role'], permissions: [grant('Custom role', resourceTypes, operationTypes, scope)] });
    expect(roleBadge(custom(['all'], ['all']))).toBe('tenantAdmin');
    expect(roleBadge(custom(['user', 'credential'], ['create', 'update']))).toBe('securityAdmin');
    expect(roleBadge(custom(['container'], ['admin'], 'resource'))).toBe('containerAdmin');
    expect(roleBadge(custom(['object'], ['write'], 'resource'))).toBe('operator');
    expect(roleBadge(custom(['audit', 'requestHistory'], ['read']))).toBe('auditor');
    expect(roleBadge(custom(['object'], ['read'], 'resource'))).toBe('viewer');
    expect(roleBadge(custom(['tenant'], ['read']))).toBe('member');
  });

  it('never raises a badge for a deny grant', () => {
    const denied = { roles: ['Custom role'], permissions: [{ type: 'deny', resourceTypes: ['all'], operationTypes: ['all'], scope: 'tenant', role: 'Custom role' }] };
    expect(roleBadge(denied)).toBe('member');
  });

  it('returns only known badges', () => {
    for (const roles of Object.keys(BUILT_IN)) expect(ROLE_BADGES).toContain(roleBadge(user([roles])));
  });
});
