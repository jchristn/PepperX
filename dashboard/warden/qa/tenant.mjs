/**
 * Helpers for the browser checks of the Files and Shares pages: a tenant of their own with a tenant administrator and a
 * user per role, made over the management API by a system administrator, and a Playwright storage state that is signed in
 * as one of them. Nothing here prints a password or a token.
 *
 * Run by itself, it makes the tenant and writes a storage state for `dashboard/qa/files.mjs`:
 *
 *   WARDEN_EMAIL=admin@example.com WARDEN_PASSWORD=... node qa/tenant.mjs /tmp/session.json
 *
 * `WARDEN_APP`, `WARDEN_MANAGEMENT`, and `WARDEN_DATA` are the ones of `warden-live.mjs`.
 */

import { randomBytes } from 'node:crypto';
import fs from 'node:fs';
import { pathToFileURL } from 'node:url';

export const APP = process.env.WARDEN_APP || 'http://127.0.0.1:3010';
export const MANAGEMENT = process.env.WARDEN_MANAGEMENT || 'http://127.0.0.1:9000';
export const DATA = process.env.WARDEN_DATA || 'http://127.0.0.1:8000';

export async function call(token, method, route, body, { base = MANAGEMENT, tenant = null } = {}) {
  const response = await fetch(`${base}/v1.0/${route}`, {
    method,
    headers: { ...(token ? { Authorization: `Bearer ${token}` } : {}), ...(tenant ? { 'x-tenant-guid': tenant } : {}), ...(body ? { 'Content-Type': 'application/json' } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await response.text();
  if (!response.ok) throw new Error(`${method} ${route}: ${response.status} ${text}`);
  return text ? JSON.parse(text) : null;
}

export async function signIn(email, password, tenant = null) {
  const response = await fetch(`${MANAGEMENT}/v1.0/token`, { method: 'POST', headers: { 'x-email': email, 'x-password': password, ...(tenant ? { 'x-tenant-guid': tenant } : {}) } });
  if (!response.ok) throw new Error(`Signing in answered ${response.status}.`);
  return (await response.json()).token;
}

export const newPassword = () => randomBytes(15).toString('base64url');

/** A new tenant and its administrator: `{ admin, tenant, email, password, userId, token }`. */
export async function makeTenant(name) {
  const admin = await signIn(process.env.WARDEN_EMAIL, process.env.WARDEN_PASSWORD);
  const tenant = (await call(admin, 'PUT', 'tenants', { name })).id;
  const user = await makeUser(admin, tenant, `admin@${name}.test`, { isTenantAdmin: true });
  return { admin, tenant, ...user };
}

/** A user of the tenant, with one built-in role when `role` is given. */
export async function makeUser(admin, tenant, email, { role = null, isTenantAdmin = false } = {}) {
  const password = newPassword();
  const user = await call(admin, 'PUT', `tenants/${tenant}/users`, { email, password, firstName: 'QA', lastName: role ?? 'Admin', isTenantAdmin });
  if (role) {
    const roles = await call(admin, 'GET', `tenants/${tenant}/roles/builtin`);
    const found = roles.find((entry) => entry.name === role);
    if (!found) throw new Error(`No role ${role}.`);
    await call(admin, 'PUT', `tenants/${tenant}/userroleassignments`, { userId: user.id, roleId: found.id });
  }
  return { email, password, userId: user.id, token: await signIn(email, password, tenant) };
}

/** A Playwright storage state signed in with `token`. */
export function storageState(token) {
  const session = { token, managementUrl: MANAGEMENT, dataUrl: DATA, principalType: 'User' };
  const localStorage = Object.entries({ 'warden.session': JSON.stringify(session), 'warden.servers': JSON.stringify({ managementUrl: MANAGEMENT, dataUrl: DATA }), 'warden.tour': '"done"' }).map(([name, value]) => ({ name, value }));
  return { cookies: [], origins: [{ origin: new URL(APP).origin, localStorage }] };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const out = process.argv[2];
  if (!out) throw new Error('Name the file to write.');
  const made = await makeTenant(`qa-files-${Date.now().toString(36)}`);
  fs.writeFileSync(out, JSON.stringify(storageState(made.token)), { mode: 0o600 });
  console.log(`Tenant ${made.tenant}; the session is in ${out}.`);
}
