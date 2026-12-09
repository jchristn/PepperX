/**
 * End-to-end tests for the Warden management client and Warden data-plane authentication (W18.3).
 *
 * `beforeAll` starts a Memory-mode PepperX node and a PepperX.Warden in front of it (see `warden-harness.ts`) on free
 * ports, once for the file. The suite skips when `dotnet` is not on PATH or `PEPPERX_WARDEN_TESTS=0`.
 */

import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import {
  PepperXClient,
  PepperXError,
  WardenError,
  WardenManagementClient,
  type PepperXAuthOptions,
  type WardenCredentialSecret,
  type WardenTenant,
  type WardenUser,
} from '../src/index.js';
import { startWardenStack, wardenSkipReason, type WardenStack } from './warden-harness.js';

const PASSWORD = 'Tenant-Password-1!';
let stack: WardenStack;
let admin: WardenManagementClient;
let counter = 0;

/** A unique lowercase name. */
function unique(prefix: string): string {
  counter += 1;
  return `${prefix}-${Date.now().toString(36)}-${counter}`;
}

async function expectWardenError(promise: Promise<unknown>, statusCode: number, code?: string): Promise<WardenError> {
  const error = await promise.then(
    () => null,
    (e: unknown) => e,
  );
  expect(error, `expected a ${statusCode} error`).toBeInstanceOf(WardenError);
  const warden = error as WardenError;
  expect(warden.statusCode, `${warden.code}: ${warden.message}`).toBe(statusCode);
  if (code) expect(warden.code).toBe(code);
  return warden;
}

async function newTenant(): Promise<WardenTenant> {
  return admin.tenants.create({ name: unique('tenant') });
}

async function newUser(tenantId: string, extra: { isAdmin?: boolean; isTenantAdmin?: boolean } = {}): Promise<WardenUser> {
  return admin.tenant(tenantId).users.create({ email: `${unique('user')}@warden.test`, password: PASSWORD, firstName: 'Test', lastName: 'User', ...extra });
}

/** A management client signed in as a tenant user. */
function userClient(tenantId: string, email: string): WardenManagementClient {
  return new WardenManagementClient(stack.managementUrl, { auth: { email, password: PASSWORD, tenantId } });
}

/** A user with the TenantAdmin role and a credential scoped to TenantAdmin: enough for data-plane use. */
async function dataPlaneCredential(tenantId: string, authMode = 'hybrid'): Promise<{ user: WardenUser; secret: WardenCredentialSecret }> {
  const scope = admin.tenant(tenantId);
  const user = await newUser(tenantId);
  await scope.userRoleAssignments.create({ userId: user.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
  const secret = await scope.credentials.create({ userId: user.id, name: 'data-plane', authMode });
  await scope.credentialScopeAssignments.create({ credentialId: secret.credential.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
  return { user, secret };
}

function restClient(auth: PepperXAuthOptions): PepperXClient {
  return new PepperXClient(stack.restUrl, { auth });
}

describe.skipIf(wardenSkipReason !== null)('Warden management (live, self-started Warden)', { timeout: 60000 }, () => {
  beforeAll(async () => {
    stack = await startWardenStack();
    admin = new WardenManagementClient(stack.managementUrl, { apiKey: stack.apiKey });
  }, 600000);

  afterAll(async () => {
    await stack?.stop();
  }, 60000);

  // ----------------------------------------------------------------- health and sign-in

  it('reads health, readiness, and the OpenAPI document without credentials', async () => {
    const anonymous = new WardenManagementClient(stack.managementUrl);
    const health = await anonymous.health();
    expect(health.product).toBe('PepperX.Warden');
    expect(health.startTimeUtc).toBeInstanceOf(Date);
    const ready = await anonymous.ready();
    expect(ready.ready).toBe(true);
    expect(ready.checks.length).toBeGreaterThan(0);
    const doc = await anonymous.openApi();
    expect(Object.keys(doc.paths as object)).toContain('/v1.0/tenants/{tenantGuid}/nuke');
    await expectWardenError(anonymous.tenants.list(), 401);
  });

  it('signs an administrator in through the auth options and refreshes the session', async () => {
    const client = new WardenManagementClient(stack.managementUrl, { auth: { email: stack.adminEmail, password: stack.adminPassword } });
    const me = await client.whoAmI();
    expect(me.principalType?.toLowerCase()).toBe('administrator');
    expect(me.isAdmin).toBe(true);
    expect(me.tenantId).toBeNull();
    expect((await client.tenants.list()).totalRecords).toBeGreaterThanOrEqual(1);

    const first = client.authenticator!.token!;
    const refreshed = await client.authenticator!.refresh();
    expect(refreshed.token).not.toBe(first);
    expect(await client.validateToken(refreshed.token)).toBe(true);
    expect(await client.validateToken(first)).toBe(false);
    expect((await client.whoAmI()).isAdmin).toBe(true);

    await client.logout();
    expect(await client.validateToken(refreshed.token)).toBe(false);
    const stale = new WardenManagementClient(stack.managementUrl, { auth: { token: refreshed.token } });
    await expectWardenError(stale.whoAmI(), 401);
  });

  it('issues, refreshes, describes, and revokes tokens explicitly', async () => {
    const issued = await admin.issueToken(stack.adminEmail, stack.adminPassword);
    expect(issued.token).toBeTruthy();
    expect(await admin.validateToken(issued.token)).toBe(true);
    const details = await admin.tokenDetails(issued.token);
    expect(details.sessionId).toBe(issued.sessionId);
    expect(details.isAdmin).toBe(true);

    const refreshed = await admin.refreshToken(issued.token);
    expect(await admin.validateToken(issued.token)).toBe(false);
    expect(await admin.validateToken(refreshed.token)).toBe(true);
    await admin.revokeToken(refreshed.token);
    expect(await admin.validateToken(refreshed.token)).toBe(false);
    await expectWardenError(new WardenManagementClient(stack.managementUrl, { auth: { token: refreshed.token } }).tenants.list(), 401);
    const wrong = await admin.issueToken(stack.adminEmail, 'not-the-password').catch((e) => e);
    expect(wrong).toBeInstanceOf(PepperXError);
    expect(wrong.statusCode).toBe(401);
  });

  it('signs a tenant user in, and accepts the admin API key only when it matches', async () => {
    const tenant = await newTenant();
    const user = await newUser(tenant.id);
    const client = userClient(tenant.id, user.email);
    const me = await client.whoAmI();
    expect(me.principalType?.toLowerCase()).toBe('user');
    expect(me.userId).toBe(user.id);
    expect(me.tenantId).toBe(tenant.id);
    expect(me.isAdmin).toBe(false);
    expect(me.isTenantAdmin).toBe(false);

    const apiKeyMe = await admin.whoAmI();
    expect(apiKeyMe.isAdmin).toBe(true);
    await expectWardenError(new WardenManagementClient(stack.managementUrl, { apiKey: 'wrong-key' }).tenants.list(), 401);
  });

  // ----------------------------------------------------------------- CRUD

  it('creates, reads, updates, lists, and deletes tenants', async () => {
    const name = unique('crud');
    const tenant = await admin.tenants.create({ name, region: 'us-west' });
    expect(tenant.id).toMatch(/^ten_/);
    expect(tenant.name).toBe(name);
    expect(tenant.createdUtc).toBeInstanceOf(Date);
    const read = await admin.tenants.read(tenant.id);
    expect(read?.region).toBe('us-west');
    const updated = await admin.tenants.update(tenant.id, { name: name + '-renamed' });
    expect(updated.name).toBe(name + '-renamed');
    expect(updated.region).toBe('us-west');
    const found = await admin.tenants.list({ search: name, maxResults: 10 });
    expect(found.objects.map((t) => t.id)).toContain(tenant.id);
    const enumerated = await admin.tenants.enumerate({ search: name });
    expect(enumerated.objects.map((t) => t.id)).toContain(tenant.id);
    await admin.tenants.delete(tenant.id);
    expect(await admin.tenants.read(tenant.id)).toBeNull();
    await expectWardenError(admin.tenants.delete(tenant.id), 404, 'NotFound');
  });

  it('manages accounts and administrators', async () => {
    const accounts = await admin.accounts.list();
    expect(accounts.objects.length).toBeGreaterThanOrEqual(1);
    const account = await admin.accounts.create({ name: unique('account') });
    expect((await admin.accounts.update(account.id, { name: account.name + '-renamed' })).name).toBe(account.name + '-renamed');

    const email = `${unique('admin')}@warden.test`;
    const created = await admin.administrators.create({ accountId: account.id, email, password: PASSWORD, firstName: 'Second' });
    expect(created.email).toBe(email);
    const signedIn = new WardenManagementClient(stack.managementUrl, { auth: { email, password: PASSWORD } });
    expect((await signedIn.whoAmI()).isAdmin).toBe(true);
    expect((await admin.administrators.update(created.id, { lastName: 'Admin' })).lastName).toBe('Admin');
    await admin.administrators.delete(created.id);
    expect(await admin.administrators.read(created.id)).toBeNull();
    await admin.accounts.delete(account.id);
  });

  it('manages users', async () => {
    const tenant = await newTenant();
    const users = admin.tenant(tenant.id).users;
    const user = await newUser(tenant.id);
    expect(user.tenantId).toBe(tenant.id);
    expect(user.isAdmin).toBe(false);
    expect((user as unknown as Record<string, unknown>).password).toBeUndefined();
    const updated = await users.update(user.id, { firstName: 'Ada' });
    expect(updated.firstName).toBe('Ada');
    expect(updated.lastName).toBe('User');
    expect((await users.read(user.id))?.firstName).toBe('Ada');
    await users.delete(user.id);
    expect(await users.read(user.id)).toBeNull();
    // Another tenant's user reads as missing.
    const other = await newTenant();
    const stranger = await newUser(other.id);
    expect(await users.read(stranger.id)).toBeNull();
  });

  it('manages credentials: the secret is shown once, rotate replaces it', async () => {
    const tenant = await newTenant();
    const scope = admin.tenant(tenant.id);
    const user = await newUser(tenant.id);
    const secret = await scope.credentials.create({ userId: user.id, name: 'ci', authMode: 'directHeader' });
    expect(secret.secretKey).toBeTruthy();
    expect(secret.credential.accessKey).toBeTruthy();
    expect(secret.credential.authMode).toBe('directHeader');
    expect(secret.credential.secretKeyLast4).toBe(secret.secretKey.slice(-4));

    const read = await scope.credentials.read(secret.credential.id);
    expect(read?.accessKey).toBe(secret.credential.accessKey);
    expect(JSON.stringify(read)).not.toContain(secret.secretKey);

    const rotated = await scope.credentials.rotate(secret.credential.id);
    expect(rotated.secretKey).not.toBe(secret.secretKey);
    expect(rotated.credential.accessKey).toBe(secret.credential.accessKey);
    expect(rotated.credential.secretKeyLast4).toBe(rotated.secretKey.slice(-4));

    const renamed = await scope.credentials.update(secret.credential.id, { name: 'renamed', authMode: 'hybrid' });
    expect(renamed.name).toBe('renamed');
    expect(renamed.authMode).toBe('hybrid');
    expect((await scope.credentials.list()).objects.map((c) => c.id)).toContain(secret.credential.id);
    await scope.credentials.delete(secret.credential.id);
    expect(await scope.credentials.read(secret.credential.id)).toBeNull();
  });

  it('manages roles: create, update, clone, built-in roles, delete', async () => {
    const tenant = await newTenant();
    const roles = admin.tenant(tenant.id).roles;
    const builtIn = await roles.builtIn();
    const names = builtIn.map((r) => r.name);
    for (const name of ['TenantAdmin', 'ContainerAdmin', 'Editor', 'Viewer', 'Auditor', 'TenantMember', 'Custom']) expect(names).toContain(name);
    expect(builtIn.every((r) => r.isBuiltIn)).toBe(true);

    const role = await roles.create({ name: 'readers', description: 'Read things' });
    expect(role.isBuiltIn).toBe(false);
    const updated = await roles.update(role.id, { description: 'Reads things' });
    expect(updated.description).toBe('Reads things');
    expect(updated.name).toBe('readers');
    const clone = await roles.clone(role.id, { name: 'readers-copy' });
    expect(clone.id).not.toBe(role.id);
    expect(clone.name).toBe('readers-copy');
    const viewerClone = await roles.clone(builtIn.find((r) => r.name === 'Viewer')!.id, { name: 'viewer-copy' });
    expect(viewerClone.isBuiltIn).toBe(false);

    const error = await expectWardenError(roles.delete(builtIn.find((r) => r.name === 'Viewer')!.id), 409);
    expect(error.errorType).toBe('Conflict');
    await roles.delete(clone.id);
    expect(await roles.read(clone.id)).toBeNull();
  });

  it('manages permissions, role-permission maps, assignments, user role maps, and credential scopes', async () => {
    const tenant = await newTenant();
    const scope = admin.tenant(tenant.id);
    const user = await newUser(tenant.id);
    const role = await scope.roles.create({ name: 'object-readers' });

    const permission = await scope.permissions.create({ name: 'read-objects', permissionType: 'permit', resourceTypes: ['object', 'container'], operationTypes: ['read'] });
    expect(permission.permissionType).toBe('permit');
    expect(permission.resourceTypes).toEqual(['object', 'container']);
    const permissionUpdated = await scope.permissions.update(permission.id, { operationTypes: ['read', 'write'] });
    expect(permissionUpdated.operationTypes).toEqual(['read', 'write']);
    expect(permissionUpdated.name).toBe('read-objects');

    const map = await scope.rolePermissionMaps.create({ roleId: role.id, permissionId: permission.id });
    expect(map.roleId).toBe(role.id);
    expect((await scope.rolePermissionMaps.read(map.id))?.permissionId).toBe(permission.id);
    expect((await scope.rolePermissionMaps.list()).objects.map((m) => m.id)).toContain(map.id);

    const assignment = await scope.userRoleAssignments.create({ userId: user.id, roleId: role.id, resourceScope: 'tenant' });
    expect(assignment.resourceScope).toBe('tenant');
    const byName = await scope.userRoleAssignments.create({ userId: user.id, roleName: 'Viewer', resourceScope: 'resource', resourceId: 'photos' });
    expect(byName.resourceId).toBe('photos');
    expect((await scope.userRoleAssignments.update(byName.id, { inheritsToChildren: true })).inheritsToChildren).toBe(true);

    const userRoleMap = await scope.userRoleMaps.create({ userId: user.id, roleId: role.id });
    expect(userRoleMap.userId).toBe(user.id);
    expect((await scope.userRoleMaps.read(userRoleMap.id))?.roleId).toBe(role.id);

    const secret = await scope.credentials.create({ userId: user.id, name: 'scoped' });
    const credentialScope = await scope.credentialScopeAssignments.create({ credentialId: secret.credential.id, roleId: role.id, resourceScope: 'tenant' });
    expect(credentialScope.credentialId).toBe(secret.credential.id);
    expect((await scope.credentialScopeAssignments.list()).objects.map((c) => c.id)).toContain(credentialScope.id);

    const userPermissions = await scope.users.permissions(user.id);
    expect(userPermissions.principalId).toBe(user.id);
    expect(userPermissions.roles).toContain('object-readers');
    expect(userPermissions.permissions.some((p) => p.name === 'read-objects')).toBe(true);
    const credentialPermissions = await scope.credentials.permissions(secret.credential.id);
    expect(credentialPermissions.principalId).toBe(secret.credential.id);
    expect(credentialPermissions.fullAccess).toBe(false);

    for (const [collection, id] of [
      [scope.credentialScopeAssignments, credentialScope.id],
      [scope.userRoleMaps, userRoleMap.id],
      [scope.userRoleAssignments, assignment.id],
      [scope.rolePermissionMaps, map.id],
      [scope.permissions, permission.id],
    ] as const) {
      await collection.delete(id);
      expect(await collection.read(id)).toBeNull();
    }
  });

  it('lists and revokes sessions', async () => {
    const tenant = await newTenant();
    const scope = admin.tenant(tenant.id);
    const user = await newUser(tenant.id);
    const one = await admin.issueToken(user.email, PASSWORD, tenant.id);
    const two = await admin.issueToken(user.email, PASSWORD, tenant.id);
    const sessions = await scope.sessions.list();
    const ids = sessions.objects.map((s) => s.id);
    expect(ids).toContain(one.sessionId);
    expect(ids).toContain(two.sessionId);
    expect(sessions.objects.find((s) => s.id === one.sessionId)?.userId).toBe(user.id);
    const enumerated: string[] = [];
    for await (const session of scope.sessions.all({ maxResults: 1 })) enumerated.push(session.id);
    expect(enumerated).toEqual(expect.arrayContaining([one.sessionId, two.sessionId]));

    await scope.sessions.revoke(one.sessionId);
    expect(await admin.validateToken(one.token)).toBe(false);
    expect(await admin.validateToken(two.token)).toBe(true);
    await scope.users.revokeSessions(user.id);
    expect(await admin.validateToken(two.token)).toBe(false);
  });

  // ----------------------------------------------------------------- paging

  it('pages by continuation token through GET list, POST enumerate, and all()', async () => {
    const tenant = await newTenant();
    const users = admin.tenant(tenant.id).users;
    const created: string[] = [];
    for (let i = 0; i < 7; i++) created.push((await newUser(tenant.id)).id);

    const viaList: string[] = [];
    let token: string | undefined;
    for (let guard = 0; guard < 20; guard++) {
      const page = await users.list({ maxResults: 2, continuationToken: token });
      expect(page.objects.length).toBeLessThanOrEqual(2);
      expect(page.totalRecords).toBe(7);
      viaList.push(...page.objects.map((u) => u.id));
      if (page.endOfResults || !page.continuationToken) break;
      token = page.continuationToken;
    }

    const viaEnumerate: string[] = [];
    token = undefined;
    for (let guard = 0; guard < 20; guard++) {
      const page = await users.enumerate({ maxResults: 2, continuationToken: token });
      viaEnumerate.push(...page.objects.map((u) => u.id));
      if (page.endOfResults || !page.continuationToken) break;
      token = page.continuationToken;
    }

    const viaAll: string[] = [];
    for await (const user of users.all({ maxResults: 2 })) viaAll.push(user.id);

    expect([...viaList].sort()).toEqual([...created].sort());
    expect(viaEnumerate).toEqual(viaList);
    expect(viaAll).toEqual(viaList);
    expect(new Set(viaAll).size).toBe(7);

    const ascending = await users.enumerate({ ordering: 'createdAscending', maxResults: 1000 });
    expect(ascending.objects.map((u) => u.id)).toEqual(created);
    expect(ascending.endOfResults).toBe(true);
  });

  // ----------------------------------------------------------------- audit, history, findings, settings

  it('reads audit records and request history', async () => {
    const tenant = await newTenant();
    await newUser(tenant.id);
    const started = new Date(Date.now() - 60000);

    const audit = await admin.audit.list({ maxResults: 5 });
    expect(audit.objects.length).toBeGreaterThan(0);
    const record = audit.objects[0];
    expect(record.createdUtc).toBeInstanceOf(Date);
    expect((await admin.audit.read(record.id))?.id).toBe(record.id);
    const created = await admin.audit.enumerate({ eventTypes: ['tenantCreated'], maxResults: 100 });
    expect(created.objects.some((r) => r.eventType === 'tenantCreated')).toBe(true);
    const tenantAudit = await admin.tenant(tenant.id).audit.list({ eventType: 'userCreated' });
    expect(tenantAudit.objects.length).toBeGreaterThan(0);
    expect(tenantAudit.objects.every((r) => r.tenantId === tenant.id)).toBe(true);

    // Request history is written asynchronously; wait for it.
    let history = await admin.requestHistory.list({ maxResults: 5 });
    for (let i = 0; i < 40 && history.objects.length === 0; i++) {
      await new Promise((r) => setTimeout(r, 100));
      history = await admin.requestHistory.list({ maxResults: 5 });
    }
    expect(history.objects.length).toBeGreaterThan(0);
    const entry = history.objects[0];
    expect(entry.method).toBeTruthy();
    expect(entry.createdUtc).toBeInstanceOf(Date);
    expect((await admin.requestHistory.read(entry.id))?.id).toBe(entry.id);
    const enumerated = await admin.requestHistory.enumerate({ method: 'PUT', maxResults: 100 });
    expect(enumerated.objects.every((e) => e.method === 'PUT')).toBe(true);
    const summary = await admin.requestHistory.summary(1, started, new Date(Date.now() + 60000));
    expect(summary.totalCount).toBeGreaterThan(0);
    expect(summary.totalCount).toBe(summary.totalSuccess + summary.totalFailure);
    expect(summary.buckets.length).toBeGreaterThan(0);
    expect(summary.buckets[0].bucketStartUtc).toBeInstanceOf(Date);
  });

  it('reads container findings and settings', async () => {
    const findings = await admin.containerFindings({ maxResults: 10 }, true);
    expect(findings.success).toBe(true);
    expect(Array.isArray(findings.objects)).toBe(true);
    const all: unknown[] = [];
    for await (const finding of admin.allContainerFindings()) all.push(finding);
    expect(all.length).toBe(findings.totalRecords);

    const settings = await admin.getSettings();
    expect(settings).toHaveProperty('management');
    expect(JSON.stringify(settings)).not.toContain(stack.apiKey);
  });

  // ----------------------------------------------------------------- data plane

  it('uses a credential for signed data-plane requests through the REST port', async () => {
    const tenant = await newTenant();
    const { secret } = await dataPlaneCredential(tenant.id);
    const signed = restClient({ accessKey: secret.credential.accessKey, secretKey: secret.secretKey, tenantId: tenant.id, sign: true });
    expect(signed.authenticator?.mode).toBe('signedRequest');

    const container = unique('photos');
    await signed.createContainer(container);
    await signed.writeObject(container, 'cats/1.txt', 'meow', { contentType: 'text/plain' });
    const read = await signed.readObject(container, 'cats/1.txt');
    expect(new TextDecoder().decode(read!.data)).toBe('meow');

    const registry = await admin.tenant(tenant.id).containers.list();
    const entry = registry.objects.find((c) => c.name === container);
    expect(entry).toBeDefined();
    expect(entry!.state).toBe('active');
    expect(entry!.tenantId).toBe(tenant.id);
    expect((await admin.tenant(tenant.id).containers.read(entry!.id))?.name).toBe(container);

    // Direct access-key mode with the same credential.
    const direct = restClient({ accessKey: secret.credential.accessKey, secretKey: secret.secretKey, tenantId: tenant.id });
    expect(direct.authenticator?.mode).toBe('accessKey');
    expect(new TextDecoder().decode((await direct.readObject(container, 'cats/1.txt'))!.data)).toBe('meow');

    // A wrong secret fails with the SDK's error type.
    for (const auth of [
      { accessKey: secret.credential.accessKey, secretKey: 'wrong-secret-key', tenantId: tenant.id, sign: true },
      { accessKey: secret.credential.accessKey, secretKey: 'wrong-secret-key', tenantId: tenant.id },
    ]) {
      const error = await restClient(auth).readObject(container, 'cats/1.txt').catch((e) => e);
      expect(error).toBeInstanceOf(PepperXError);
      expect(error.statusCode).toBe(401);
      expect(error.errorType).toBe('NotAuthorized');
    }

    // After rotation the old secret stops working.
    const rotated = await admin.tenant(tenant.id).credentials.rotate(secret.credential.id);
    const stale = await signed.readObject(container, 'cats/1.txt').catch((e) => e);
    expect(stale).toBeInstanceOf(PepperXError);
    expect(stale.statusCode).toBe(401);
    const fresh = restClient({ accessKey: secret.credential.accessKey, secretKey: rotated.secretKey, tenantId: tenant.id, sign: true });
    expect((await fresh.readObject(container, 'cats/1.txt'))?.data.length).toBe(4);
  });

  it('caps a credential by its scope assignment', async () => {
    const tenant = await newTenant();
    const scope = admin.tenant(tenant.id);
    const user = await newUser(tenant.id);
    await scope.userRoleAssignments.create({ userId: user.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
    const secret = await scope.credentials.create({ userId: user.id, name: 'unscoped', authMode: 'signedRequest' });
    const client = restClient({ accessKey: secret.credential.accessKey, secretKey: secret.secretKey, tenantId: tenant.id, sign: true });
    const error = await client.createContainer(unique('denied')).catch((e) => e);
    expect(error).toBeInstanceOf(PepperXError);
    expect(error.statusCode).toBe(403);
  });

  // ----------------------------------------------------------------- nukes

  it('enforces the tenant nuke rules', async () => {
    const target = await newTenant();
    const other = await newTenant();
    const targetAdmin = await newUser(target.id, { isTenantAdmin: true });
    const otherAdmin = await newUser(other.id, { isTenantAdmin: true });
    const member = await newUser(target.id);
    const { secret } = await dataPlaneCredential(target.id);
    const container = unique('nuked');
    await restClient({ accessKey: secret.credential.accessKey, secretKey: secret.secretKey, tenantId: target.id, sign: true }).createContainer(container);
    const memberToken = await admin.issueToken(member.email, PASSWORD, target.id);

    await expectWardenError(userClient(target.id, targetAdmin.email).tenants.nuke(target.id, target.id), 403);
    await expectWardenError(userClient(other.id, otherAdmin.email).tenants.nuke(target.id, target.id), 404);
    await expectWardenError(admin.tenants.nuke(target.id, ''), 400, 'ConfirmationRequired');
    await expectWardenError(admin.tenants.nuke(target.id, other.id), 400, 'ConfirmationRequired');
    expect(await admin.tenants.read(target.id)).not.toBeNull();
    await expectWardenError(admin.tenants.nuke('ten_default', 'ten_default'), 409, 'Protected');
    await expectWardenError(admin.tenants.delete(target.id), 409, 'TenantHasContainers');

    const result = await admin.tenants.nuke(target.id, target.id);
    expect(result.tenantId).toBe(target.id);
    expect(result.completed).toBe(true);
    expect(result.containersDeleted).toBe(1);
    expect(result.remainingContainers).toEqual([]);
    expect(result.usersDeleted).toBe(3);
    expect(result.credentialsDeleted).toBe(1);
    expect(result.auditRecordId).toBeTruthy();

    expect(await admin.tenants.read(target.id)).toBeNull();
    expect(await admin.validateToken(memberToken.token)).toBe(false);
    await expectWardenError(admin.tenants.nuke(target.id, target.id), 404);
    const nukedAudit = await admin.audit.enumerate({ eventTypes: ['tenantNuked'], maxResults: 100 });
    expect(nukedAudit.objects.some((r) => r.id === result.auditRecordId)).toBe(true);
    expect(await admin.tenants.read(other.id)).not.toBeNull();
  });

  it('enforces the user nuke rules', async () => {
    const tenant = await newTenant();
    const other = await newTenant();
    const scope = admin.tenant(tenant.id);
    const tenantAdmin = await newUser(tenant.id, { isTenantAdmin: true });
    const target = await newUser(tenant.id);
    const rbacAdmin = await newUser(tenant.id);
    await scope.userRoleAssignments.create({ userId: rbacAdmin.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
    const systemUser = await newUser(tenant.id, { isAdmin: true });
    const stranger = await newUser(other.id);

    const secret = await scope.credentials.create({ userId: target.id, name: 'ci' });
    await scope.credentialScopeAssignments.create({ credentialId: secret.credential.id, roleName: 'Viewer', resourceScope: 'tenant' });
    const targetToken = await admin.issueToken(target.email, PASSWORD, tenant.id);

    const asTenantAdmin = userClient(tenant.id, tenantAdmin.email);
    const asRbac = userClient(tenant.id, rbacAdmin.email);
    await expectWardenError(asRbac.tenant(tenant.id).users.nuke(target.id), 403);
    await expectWardenError(asTenantAdmin.tenant(other.id).users.nuke(stranger.id), 404);
    await expectWardenError(asTenantAdmin.tenant(tenant.id).users.nuke(tenantAdmin.id), 403);
    await expectWardenError(asTenantAdmin.tenant(tenant.id).users.nuke(systemUser.id), 403);
    await expectWardenError(asTenantAdmin.tenant(tenant.id).users.nuke('usr_missing'), 404);

    const result = await asTenantAdmin.tenant(tenant.id).users.nuke(target.id);
    expect(result.userId).toBe(target.id);
    expect(result.tenantId).toBe(tenant.id);
    expect(result.email).toBe(target.email);
    expect(result.credentialsDeleted).toBe(1);
    expect(result.credentialScopeAssignmentsDeleted).toBe(1);
    expect(result.sessionsDeleted).toBeGreaterThanOrEqual(1);
    expect(await admin.validateToken(targetToken.token)).toBe(false);
    expect(await scope.users.read(target.id)).toBeNull();
    expect(await scope.credentials.read(secret.credential.id)).toBeNull();

    const systemResult = await admin.tenant(tenant.id).users.nuke(systemUser.id);
    expect(systemResult.userId).toBe(systemUser.id);
    expect(await scope.users.read(stranger.id)).toBeNull();
    expect(await admin.tenant(other.id).users.read(stranger.id)).not.toBeNull();
  });

  it('enforces the IsAdmin and IsTenantAdmin rules', async () => {
    const tenant = await newTenant();
    const scope = admin.tenant(tenant.id);
    const tenantAdmin = await newUser(tenant.id, { isTenantAdmin: true });
    const rbacAdmin = await newUser(tenant.id);
    await scope.userRoleAssignments.create({ userId: rbacAdmin.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
    const plain = await newUser(tenant.id);
    const promoted = await newUser(tenant.id);

    const asTenantAdmin = userClient(tenant.id, tenantAdmin.email);
    const me = await asTenantAdmin.whoAmI();
    expect(me.isTenantAdmin).toBe(true);
    expect(me.isAdmin).toBe(false);

    const users = asTenantAdmin.tenant(tenant.id).users;
    await expectWardenError(users.create({ email: `${unique('sys')}@warden.test`, password: PASSWORD, isAdmin: true }), 403);
    await expectWardenError(users.update(plain.id, { isAdmin: true }), 403);
    expect((await users.update(promoted.id, { isTenantAdmin: true })).isTenantAdmin).toBe(true);
    expect((await users.update(promoted.id, { isTenantAdmin: false })).isTenantAdmin).toBe(false);

    await expectWardenError(userClient(tenant.id, rbacAdmin.email).tenant(tenant.id).users.update(plain.id, { isTenantAdmin: true }), 403);
    await expectWardenError(userClient(tenant.id, plain.email).tenant(tenant.id).users.update(plain.id, { isTenantAdmin: true }), 403);
    expect((await scope.users.read(plain.id))?.isTenantAdmin).toBe(false);

    // A system administrator may grant both.
    const granted = await scope.users.update(plain.id, { isAdmin: true, isTenantAdmin: true });
    expect(granted.isAdmin).toBe(true);
    expect(granted.isTenantAdmin).toBe(true);

    // A tenant administrator's credential is not a tenant administrator.
    const secret = await scope.credentials.create({ userId: tenantAdmin.id, name: 'admin-key', authMode: 'directHeader' });
    await scope.credentialScopeAssignments.create({ credentialId: secret.credential.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
    const asCredential = new WardenManagementClient(stack.managementUrl, {
      auth: { accessKey: secret.credential.accessKey, secretKey: secret.secretKey, tenantId: tenant.id },
    });
    expect((await asCredential.whoAmI()).isTenantAdmin).toBe(false);
    await expectWardenError(asCredential.tenant(tenant.id).users.update(promoted.id, { isTenantAdmin: true }), 403);
  });

  // ----------------------------------------------------------------- errors

  it('maps errors to WardenError with code, status, type, and request ID', async () => {
    const tenant = await newTenant();
    const user = await newUser(tenant.id);
    const asUser = userClient(tenant.id, user.email);

    const forbidden = await expectWardenError(asUser.tenants.list(), 403);
    expect(forbidden.errorType).toBe('Forbidden');
    expect(forbidden.requestId).toBeTruthy();
    expect(['Forbidden', 'AuthorizationDenied']).toContain(forbidden.code);
    expect(forbidden).toBeInstanceOf(PepperXError);

    const notFound = await expectWardenError(admin.tenants.update('ten_missing', { name: 'x' }), 404, 'NotFound');
    expect(notFound.errorType).toBe('NotFound');
    expect(notFound.requestId).toBeTruthy();

    const conflict = await expectWardenError(admin.tenants.delete('ten_default'), 409);
    expect(conflict.errorType).toBe('Conflict');
    expect(conflict.requestId).toBeTruthy();

    const badRequest = await expectWardenError(admin.requestHistory.summary(5, '', ''), 400);
    expect(badRequest.errorType).toBe('BadRequest');
  });
});
