/**
 * Shared setup for the live tests: the node under test, optional authentication, and the probe that decides whether
 * the live tests run.
 *
 * - `PEPPERX_URL` (default `http://127.0.0.1:8000`) and `PEPPERX_WS_URL` (default `ws://127.0.0.1:8002/`) name the node.
 * - Without credentials the live tests expect a bare node, which serves the data plane unauthenticated. When the
 *   server answers 401 or 403 (PepperX.Warden, or any authenticated deployment) they skip and say why.
 * - To run them through Warden, set `PEPPERX_TOKEN` (a bearer token), or `PEPPERX_EMAIL` and `PEPPERX_PASSWORD` (a
 *   session), or `PEPPERX_ACCESS_KEY` and `PEPPERX_SECRET_KEY` (a credential), with `PEPPERX_TENANT` (the tenant
 *   GUID). Every live client built here applies them.
 */

import { PepperXClient, PepperXError, PepperXWebsocketClient } from '../src/index.js';
import type { PepperXAuthOptions } from '../src/index.js';

export const REST_URL = process.env.PEPPERX_URL ?? 'http://127.0.0.1:8000';
export const WS_URL = process.env.PEPPERX_WS_URL ?? 'ws://127.0.0.1:8002/';

function env(name: string): string | undefined {
  const value = process.env[name];
  return value ? value : undefined;
}

/** Authentication from the environment, or undefined when none is set (a bare node). */
export function liveAuth(): PepperXAuthOptions | undefined {
  const tenantId = env('PEPPERX_TENANT');
  const token = env('PEPPERX_TOKEN');
  const email = env('PEPPERX_EMAIL');
  const password = env('PEPPERX_PASSWORD');
  const accessKey = env('PEPPERX_ACCESS_KEY');
  const secretKey = env('PEPPERX_SECRET_KEY');
  let auth: PepperXAuthOptions | undefined;
  if (token) auth = { token };
  else if (email && password) auth = { email, password };
  else if (accessKey && secretKey) auth = { accessKey, secretKey };
  if (!auth) return undefined;
  // The WebSocket client issues session tokens through the REST port.
  return { ...auth, tokenBaseUrl: REST_URL, ...(tenantId ? { tenantId } : {}) };
}

function withAuth<T extends object>(options: T): T & { auth?: PepperXAuthOptions } {
  const auth = liveAuth();
  return auth ? { ...options, auth } : options;
}

/** A REST client for the node under test, with {@link liveAuth} applied. */
export function liveClient(options: ConstructorParameters<typeof PepperXClient>[1] = {}): PepperXClient {
  return new PepperXClient(REST_URL, withAuth(options ?? {}));
}

/** A WebSocket client for the node under test, with {@link liveAuth} applied. */
export function liveWs(options: ConstructorParameters<typeof PepperXWebsocketClient>[1] = {}): PepperXWebsocketClient {
  return new PepperXWebsocketClient(WS_URL, withAuth(options ?? {}));
}

/**
 * Check that the node answers and serves data-plane requests with the configured authentication (on a bare node, an
 * unauthenticated container list). Returns null when the live tests can run, otherwise why they skip; the reason is
 * also written to the console once per caller.
 */
export async function probeLive(client: PepperXClient, label = 'live tests'): Promise<string | null> {
  let reason: string | null = null;
  try {
    if (!(await client.health())) reason = `No PepperX node at ${REST_URL}`;
    else await client.enumerateContainers({ maxResults: 1 });
  } catch (err) {
    const status = err instanceof PepperXError ? err.statusCode : undefined;
    if (status === 401 || status === 403) {
      reason = liveAuth()
        ? `The server at ${REST_URL} refused the configured PEPPERX_* credentials (HTTP ${status})`
        : `The server at ${REST_URL} requires authentication (HTTP ${status}); set PEPPERX_URL to an unauthenticated node, ` +
          'or PEPPERX_TOKEN, or PEPPERX_EMAIL and PEPPERX_PASSWORD (with PEPPERX_TENANT), to run against it';
    } else {
      reason = `No PepperX node at ${REST_URL} (${err instanceof Error ? err.message : String(err)})`;
    }
  }
  if (reason) console.warn(`Skipping ${label}: ${reason}`);
  return reason;
}

/**
 * Check, from the server, that it is a bare node serving node administration to this client: health reports the
 * node's `Status` and `Mode`, and `GET /v1.0/admin/statistics` answers. PepperX.Warden answers health itself and keeps
 * statistics, nodes, memory, and settings off its data plane (404 or 403). Returns null when the node-admin tests can
 * run, otherwise why they skip; the reason is also written to the console. Call it only after {@link probeLive}
 * returned null.
 */
export async function probeNodeAdmin(client: PepperXClient, label = 'node-admin tests'): Promise<string | null> {
  let reason: string | null = null;
  try {
    const info = await client.healthInfo();
    if (info.status !== 'Healthy' || !info.mode) {
      reason = `The server at ${REST_URL} is not a bare PepperX node (its health response has no node Status and Mode; PepperX.Warden answers health itself)`;
    } else {
      await client.statistics();
    }
  } catch (err) {
    const status = err instanceof PepperXError ? `HTTP ${err.statusCode}` : err instanceof Error ? err.message : String(err);
    reason = `The server at ${REST_URL} does not serve node administration to this client (${status} on GET /v1.0/admin/statistics); PepperX.Warden keeps statistics, nodes, memory, and settings off its data plane, so run these against a bare node`;
  }
  if (reason) console.warn(`Skipping ${label}: ${reason}`);
  return reason;
}
