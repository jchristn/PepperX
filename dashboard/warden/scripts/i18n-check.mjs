#!/usr/bin/env node
/**
 * `npm run i18n:check`: missing keys, orphan keys, catalog drift, and catalog encoding (W16.9).
 * Exits 1 on any finding so CI fails. The same checks run in Vitest (`src/warden/__tests__/i18n.test.js`).
 */

import path from 'node:path';
import { fileURLToPath } from 'node:url';

import { runChecks } from './i18nScan.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const result = runChecks(path.resolve(here, '..', 'src'));

let failed = false;
const report = (label, items, describe) => {
  if (!items.length) return;
  failed = true;
  console.error(`${label} (${items.length}):`);
  for (const item of items) console.error(`  ${describe(item)}`);
};

report('Missing keys', result.missing, (item) => `${item.file}: ${item.key}`);
report('Orphan keys', result.orphans, (item) => item);
report('Catalog drift', result.drift, (item) => `${item.locale}: missing ${item.missing.length}, extra ${item.extra.length}`);
report('Encoding', result.encoding, (item) => item);

if (failed) process.exit(1);
console.log(`i18n check: ${result.keys} keys, no missing, orphan, drifted, or badly encoded entries.`);
