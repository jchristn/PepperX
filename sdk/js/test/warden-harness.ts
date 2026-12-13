/**
 * Test harness for the Warden suites (W18.3): starts a Memory-mode PepperX node and a PepperX.Warden in front of it,
 * on free ports on 127.0.0.1, with SQLite and temporary directories, and stops both afterwards. REST, WebSockets, and
 * S3 are enabled on both; Warden's S3 base domain is `s3.localhost`, so `http://s3.localhost:<port>` takes
 * virtual-hosted requests (`*.localhost` resolves to 127.0.0.1).
 *
 * Binaries come from `PEPPERX_NODE_DLL` and `PEPPERX_WARDEN_DLL` when set; otherwise the harness builds
 * `src/PepperX.Server` and `src/PepperX.Warden.Server` with `dotnet build -c Debug` (skipped when
 * `PEPPERX_WARDEN_SKIP_BUILD=1`) and runs the Debug outputs. The suites skip when `dotnet` is not on PATH or
 * `PEPPERX_WARDEN_TESTS=0`.
 */

import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, openSync, readFileSync, rmSync, writeFileSync, closeSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

/** Bootstrap administrator email. */
export const ADMIN_EMAIL = 'admin@warden.test';
/** Bootstrap administrator password. */
export const ADMIN_PASSWORD = 'Harness-Password-1!';

/** True when `dotnet` is on PATH. */
function dotnetAvailable(): boolean {
  try {
    return spawnSync('dotnet', ['--version'], { stdio: 'ignore' }).status === 0;
  } catch {
    return false;
  }
}

/** Why the Warden suites are skipped, or null when they run. */
export const wardenSkipReason: string | null =
  process.env.PEPPERX_WARDEN_TESTS === '0' ? 'PEPPERX_WARDEN_TESTS=0' : dotnetAvailable() ? null : 'dotnet is not on PATH';

/** A running node and Warden. */
export interface WardenStack {
  /** Management API, for example `http://127.0.0.1:51234`. */
  managementUrl: string;
  /** Warden's REST data port. */
  restUrl: string;
  /** Warden's WebSocket data port. */
  websocketUrl: string;
  /** Warden's S3 data port, for path-style requests, for example `http://127.0.0.1:51236`. */
  s3Url: string;
  /** Warden's S3 data port under its base domain, for virtual-hosted requests: `http://s3.localhost:<port>`. */
  s3VirtualUrl: string;
  /** Warden's S3 base domain (`dataPlane.s3Protocol.baseDomains`). */
  s3BaseDomain: string;
  /** The node's REST port (behind Warden). */
  nodeUrl: string;
  /** An administrator API key configured in Warden's settings. */
  apiKey: string;
  adminEmail: string;
  adminPassword: string;
  /** Stop both processes and delete the temporary directory. */
  stop(): Promise<void>;
}

function repoRoot(): string {
  let dir = dirname(fileURLToPath(import.meta.url));
  for (;;) {
    if (existsSync(join(dir, 'src', 'PepperX.Warden.Server'))) return dir;
    const parent = dirname(dir);
    if (parent === dir) throw new Error('Could not find the repository root (the directory containing src/PepperX.Warden.Server).');
    dir = parent;
  }
}

function freePort(): Promise<number> {
  return new Promise((resolve, reject) => {
    const server = createServer();
    server.unref();
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      const port = typeof address === 'object' && address ? address.port : 0;
      server.close(() => resolve(port));
    });
  });
}

async function freePorts(count: number): Promise<number[]> {
  const ports = new Set<number>();
  while (ports.size < count) ports.add(await freePort());
  return [...ports];
}

function build(root: string, project: string): void {
  const result = spawnSync('dotnet', ['build', join(root, 'src', project), '-c', 'Debug', '-v', 'q', '-nologo'], { encoding: 'utf8' });
  if (result.status !== 0) {
    throw new Error(`dotnet build ${project} failed (exit ${result.status}):\n${(result.stdout ?? '').slice(-3000)}${(result.stderr ?? '').slice(-2000)}`);
  }
}

function tail(path: string, chars = 3000): string {
  try {
    return readFileSync(path, 'utf8').slice(-chars);
  } catch {
    return '(no output)';
  }
}

function exited(child: ChildProcess): boolean {
  return child.exitCode !== null || child.signalCode !== null;
}

function waitExit(child: ChildProcess, timeoutMs: number): Promise<boolean> {
  if (exited(child)) return Promise.resolve(true);
  return new Promise((resolve) => {
    const timer = setTimeout(() => resolve(false), timeoutMs);
    child.once('exit', () => {
      clearTimeout(timer);
      resolve(true);
    });
  });
}

async function stopProcess(child: ChildProcess, signal: NodeJS.Signals): Promise<void> {
  if (exited(child)) return;
  child.kill(signal);
  if (!(await waitExit(child, 15000))) {
    child.kill('SIGKILL');
    await waitExit(child, 5000);
  }
}

/** Start a node and Warden and wait until Warden's management API answers ready. */
export async function startWardenStack(): Promise<WardenStack> {
  const root = repoRoot();
  let nodeDll = process.env.PEPPERX_NODE_DLL;
  let wardenDll = process.env.PEPPERX_WARDEN_DLL;
  const skipBuild = process.env.PEPPERX_WARDEN_SKIP_BUILD === '1';
  if (!nodeDll) {
    if (!skipBuild) build(root, 'PepperX.Server');
    nodeDll = join(root, 'src/PepperX.Server/bin/Debug/net10.0/PepperX.Server.dll');
  }
  if (!wardenDll) {
    if (!skipBuild) build(root, 'PepperX.Warden.Server');
    wardenDll = join(root, 'src/PepperX.Warden.Server/bin/Debug/net10.0/PepperX.Warden.dll');
  }
  for (const dll of [nodeDll, wardenDll]) if (!existsSync(dll)) throw new Error(`Missing ${dll}; build it or set PEPPERX_NODE_DLL / PEPPERX_WARDEN_DLL.`);

  const work = mkdtempSync(join(tmpdir(), 'warden-js-harness-'));
  const nodeDir = join(work, 'node');
  const wardenDir = join(work, 'warden');
  mkdirSync(nodeDir);
  mkdirSync(wardenDir);
  const apiKey = 'harness-admin-key-' + randomBytes(8).toString('hex');
  const [nodeRest, nodeWs, nodeS3, mgmt, rest, ws, s3] = await freePorts(7);
  const s3BaseDomain = 's3.localhost';

  writeFileSync(
    join(nodeDir, 'pepperx.json'),
    JSON.stringify({
      Logging: { ConsoleLogging: false, FileLogging: false },
      Rest: { Enabled: true, Hostname: '127.0.0.1', Port: nodeRest },
      S3: { Enabled: true, Hostname: '127.0.0.1', Port: nodeS3 },
      Resp: { Enabled: false },
      Websocket: { Enabled: true, Hostname: '127.0.0.1', Port: nodeWs },
      Mcp: { Enabled: false },
      Telemetry: { Enabled: false },
    }),
  );
  writeFileSync(
    join(wardenDir, 'warden.json'),
    JSON.stringify({
      management: { hostname: '127.0.0.1', port: mgmt },
      dataPlane: {
        rest: { enabled: true, hostname: '127.0.0.1', port: rest },
        websockets: { enabled: true, hostname: '127.0.0.1', port: ws },
        s3: { enabled: true, hostname: '127.0.0.1', port: s3 },
        mcpHttp: { enabled: false },
        mcpTcp: { enabled: false },
        resp: { enabled: false },
        s3Protocol: { baseDomains: [s3BaseDomain] },
      },
      backend: {
        nodeHostname: '127.0.0.1',
        restPort: nodeRest,
        s3Port: nodeS3,
        websocketsPort: nodeWs,
        proxyProtocol: false,
        healthCheckIntervalMs: 1000,
      },
      database: { type: 'sqlite', filename: join(wardenDir, 'warden.db') },
      auth: {
        tokenEncryptionKey: randomBytes(32).toString('base64'),
        secretEncryptionKey: randomBytes(32).toString('base64'),
        adminApiKeys: [apiKey],
      },
      security: { allowSecretsWithoutTls: true },
      sharedState: { enabled: false },
      shutdown: { readinessGraceMs: 0 },
      logging: { consoleLogging: true, fileLogging: false },
    }),
  );

  const nodeLog = join(work, 'node.log');
  const wardenLog = join(work, 'warden.log');
  const nodeFd = openSync(nodeLog, 'w');
  const wardenFd = openSync(wardenLog, 'w');
  const node = spawn('dotnet', [nodeDll], { cwd: nodeDir, env: { ...process.env, PEPPERX_MODE: 'Memory' }, stdio: ['ignore', nodeFd, nodeFd] });
  const warden = spawn('dotnet', [wardenDll], {
    cwd: wardenDir,
    env: { ...process.env, PEPPERX_WARDEN_BOOTSTRAP_EMAIL: ADMIN_EMAIL, PEPPERX_WARDEN_BOOTSTRAP_PASSWORD: ADMIN_PASSWORD },
    stdio: ['ignore', wardenFd, wardenFd],
  });
  closeSync(nodeFd);
  closeSync(wardenFd);

  // Never leave servers behind if the test process ends abruptly.
  const killAll = (): void => {
    for (const child of [warden, node]) if (!exited(child)) child.kill('SIGKILL');
  };
  process.once('exit', killAll);

  let stopped = false;
  const stop = async (): Promise<void> => {
    if (stopped) return;
    stopped = true;
    await Promise.all([stopProcess(warden, 'SIGTERM'), stopProcess(node, 'SIGINT')]);
    process.removeListener('exit', killAll);
    rmSync(work, { recursive: true, force: true });
  };

  const managementUrl = `http://127.0.0.1:${mgmt}`;
  const deadline = Date.now() + 90000;
  let ready = false;
  while (Date.now() < deadline) {
    if (exited(warden) || exited(node)) break;
    try {
      const response = await fetch(managementUrl + '/v1.0/api/ready', { signal: AbortSignal.timeout(2000) });
      await response.arrayBuffer();
      if (response.status === 200) {
        // Warden can report ready before its data plane has marked the node healthy, so also wait for the
        // REST port to route a request to the node (any status below 500).
        const routed = await fetch(`http://127.0.0.1:${rest}/v1.0/api/health`, { signal: AbortSignal.timeout(2000) });
        await routed.arrayBuffer();
        if (routed.status < 500) {
          ready = true;
          break;
        }
      }
    } catch {
      // Not listening yet.
    }
    await new Promise((r) => setTimeout(r, 250));
  }
  if (!ready) {
    const message =
      `Warden did not become ready (warden exit ${warden.exitCode ?? warden.signalCode}, node exit ${node.exitCode ?? node.signalCode}).\n` +
      `--- warden.log ---\n${tail(wardenLog)}\n--- node.log ---\n${tail(nodeLog)}`;
    await stop();
    throw new Error(message);
  }

  return {
    managementUrl,
    restUrl: `http://127.0.0.1:${rest}`,
    websocketUrl: `ws://127.0.0.1:${ws}/`,
    s3Url: `http://127.0.0.1:${s3}`,
    s3VirtualUrl: `http://${s3BaseDomain}:${s3}`,
    s3BaseDomain,
    nodeUrl: `http://127.0.0.1:${nodeRest}`,
    apiKey,
    adminEmail: ADMIN_EMAIL,
    adminPassword: ADMIN_PASSWORD,
    stop,
  };
}
