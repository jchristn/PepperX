/**
 * Runs the S3 example (`examples/s3.mjs`, the AWS SDK for JavaScript against PepperX's S3 surface) as a live test.
 *
 * - `PEPPERX_S3_URL` (default `http://127.0.0.1:8001`), `PEPPERX_S3_ACCESS_KEY` and `PEPPERX_S3_SECRET_KEY` (default
 *   `PEPPERX_ACCESS_KEY`/`PEPPERX_SECRET_KEY`, else a placeholder for an anonymous node), `PEPPERX_S3_REGION` (default
 *   `us-west-1`), and `PEPPERX_S3_ADDRESSING` (`path`, the default, or `virtual`).
 * - It skips, saying why, when the S3 endpoint does not answer. When the REST node at `PEPPERX_URL` also answers (see
 *   `live.ts`), the example's last step reads the S3-written object through the PepperX REST client.
 *
 * The Warden suite (`warden.s3.live.test.ts`) runs the same example through Warden.
 */

import { beforeAll, describe, expect, it } from 'vitest';

import type { PepperXClient } from '../src/index.js';
import { liveClient, probeLive } from './live.js';
import { checkS3Summary, loadS3Example } from './s3-example.js';

function env(name: string): string | undefined {
  const value = process.env[name];
  return value ? value : undefined;
}

const S3_URL = env('PEPPERX_S3_URL') ?? 'http://127.0.0.1:8001';
let skipReason: string | null = null;
let pepperx: PepperXClient | null = null;

beforeAll(async () => {
  try {
    const response = await fetch(S3_URL, { signal: AbortSignal.timeout(5000) });
    await response.arrayBuffer();
  } catch (err) {
    skipReason = `No S3 endpoint at ${S3_URL} (${err instanceof Error ? err.message : String(err)})`;
    console.warn(`Skipping s3.live.test.ts: ${skipReason}`);
    return;
  }
  const client = liveClient({ timeoutMs: 30000 });
  if ((await probeLive(client, 's3.live.test.ts PepperX REST step')) === null) pepperx = client;
});

describe('S3 example (AWS SDK for JavaScript)', () => {
  it('runs examples/s3.mjs against the S3 endpoint', { timeout: 60000 }, async (ctx) => {
    if (skipReason) ctx.skip();
    const { runS3Example } = await loadS3Example();
    const lines: string[] = [];
    const summary = await runS3Example({
      endpoint: S3_URL,
      accessKey: env('PEPPERX_S3_ACCESS_KEY') ?? env('PEPPERX_ACCESS_KEY') ?? 'pepperx',
      secretKey: env('PEPPERX_S3_SECRET_KEY') ?? env('PEPPERX_SECRET_KEY') ?? 'pepperx',
      region: env('PEPPERX_S3_REGION') ?? 'us-west-1',
      addressing: env('PEPPERX_S3_ADDRESSING') === 'virtual' ? 'virtual' : 'path',
      pepperx,
      log: (line: string) => lines.push(line),
    });
    checkS3Summary(summary, pepperx !== null);
    expect(lines.some((line) => line.includes('304'))).toBe(true);
  });
});
