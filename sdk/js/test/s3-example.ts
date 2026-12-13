/**
 * Shared by the live tests that run the S3 example (`s3.live.test.ts` against a node, `warden.s3.live.test.ts`
 * through Warden): loading `examples/s3.mjs` and checking what it observed.
 */

import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

import { expect } from 'vitest';

/** The example module, imported by URL (it is plain JavaScript, so it has no type declarations). */
export interface S3ExampleModule {
  runS3Example(options: Record<string, unknown>): Promise<Record<string, any>>;
}

/** Import `examples/s3.mjs`. */
export async function loadS3Example(): Promise<S3ExampleModule> {
  const path = join(dirname(fileURLToPath(import.meta.url)), '..', 'examples', 's3.mjs');
  return (await import(pathToFileURL(path).href)) as S3ExampleModule;
}

/** Check the summary the example returns; `expectPepperx` when a PepperX REST client was passed for the last step. */
export function checkS3Summary(summary: Record<string, any>, expectPepperx: boolean): void {
  expect(summary.metadata).toMatchObject({ owner: 'ada', project: 's24' });
  expect(summary.contentDisposition).toBe('attachment; filename="report.txt"');
  expect(summary.cacheControl).toBe('max-age=3600');
  expect(summary.checksumSha256).toBeTruthy();
  expect(summary.body).toBe('quarterly numbers');
  expect(summary.defaultChecksumCrc32).toBeTruthy();
  expect(summary.lockRefusedStatus).toBe(412);
  expect(summary.casRefusedStatus).toBe(412);
  expect(summary.notModified).toBe(true);
  expect([summary.presignedStatus, summary.presignedBody]).toEqual([200, 'quarterly numbers']);
  if (expectPepperx) {
    expect(summary.pepperx.userMetadata).toMatchObject({ owner: 'ada', project: 's24' });
    expect(summary.pepperx.contentDisposition).toBe('attachment; filename="report.txt"');
    expect(summary.pepperx.checksumAlgorithm).toBe('Sha256');
    expect(summary.pepperx.checksumValue).toBeTruthy();
  } else {
    expect(summary.pepperx).toBeNull();
  }
}
