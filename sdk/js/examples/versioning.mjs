/**
 * An object versioning walkthrough of the PepperX JavaScript SDK against a live node: enable versioning, overwrite,
 * list versions, read an old version, delete (a delete marker), undelete, and restore.
 *
 * Build the SDK first (`npm run build`), then:
 *   node examples/versioning.mjs
 *
 * Point it at a node with PEPPERX_URL.
 */

import { MethodNotAllowedError, PepperXClient } from '../dist/index.js';

const REST_URL = process.env.PEPPERX_URL ?? 'http://127.0.0.1:8000';

const container = `jsversions${Math.random().toString(36).slice(2, 12)}`;
const key = 'report.txt';
const decoder = new TextDecoder();

const step = (message) => console.log(`> ${message}`);
const detail = (message) => console.log(`    ${message}`);

async function main() {
  const client = new PepperXClient(REST_URL);
  await client.createContainer(container);
  try {
    step('Enable versioning');
    detail(`state: ${await client.setVersioning(container, 'Enabled')}`);

    step('Write, then overwrite');
    const first = await client.writeObject(container, key, 'draft', { contentType: 'text/plain' });
    const second = await client.writeObject(container, key, 'final', { contentType: 'text/plain' });
    detail(`first version ${first.versionId}, second version ${second.versionId}`);

    step('List the versions, newest first');
    for await (const version of client.allVersions(container, { prefix: key })) {
      detail(`${version.versionId} latest=${version.isLatest} marker=${version.isDeleteMarker} ${version.sizeBytes} bytes`);
    }

    step('Read the old version');
    const old = await client.readObject(container, key, { versionId: first.versionId });
    detail(`version ${old.versionId}: ${decoder.decode(old.data)}`);

    step('Delete: a delete marker hides the key, the versions stay');
    const deleted = await client.deleteObjectResult(container, key);
    detail(`delete marker ${deleted.deleteMarkerVersionId}; read now gives ${await client.readObject(container, key)}`);
    try {
      await client.readObject(container, key, { versionId: deleted.versionId });
    } catch (error) {
      if (!(error instanceof MethodNotAllowedError)) throw error;
      detail('reading the marker by its version ID is MethodNotAllowed: it has no content');
    }

    step('Undelete: remove the delete marker by its version ID');
    await client.deleteObject(container, key, { versionId: deleted.versionId });
    detail(`current: ${decoder.decode((await client.readObject(container, key)).data)}`);

    step('Restore the first version as a new current version');
    const restored = await client.restoreVersion(container, key, first.versionId);
    detail(`copied ${restored.sourceVersionId} to ${restored.versionId}`);
    detail(`current: ${decoder.decode((await client.readObject(container, key)).data)}`);

    step('Keep 30 days of noncurrent versions, at least the newest 5');
    const retention = await client.setRetention(container, { noncurrentVersionExpirationDays: 30, newerNoncurrentVersions: 5 });
    detail(JSON.stringify(retention));
  } finally {
    await client.deleteContainer(container, true);
  }
}

main().catch((error) => {
  console.error(error);
  process.exit(1);
});
