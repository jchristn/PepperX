/** The NFS settings, from the fixture that every SDK runs (`sdk/fixtures/settings/nfs-settings.json`). */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { settingsUpdateToWire, toServerSettings } from '../src/mappers.js';

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/settings/nfs-settings.json', import.meta.url), 'utf-8')) as {
  Settings: { Nfs: Record<string, any> };
  SettingsUpdate: Record<string, any>;
};

const camel = (name: string) => name[0].toLowerCase() + name.slice(1);

/** The wire object with camelCase names, at every level. */
function camelKeys(value: any): any {
  if (Array.isArray(value) || value === null || typeof value !== 'object') return value;
  return Object.fromEntries(Object.entries(value).map(([name, member]) => [camel(name), camelKeys(member)]));
}

describe('NFS settings', () => {
  it('reads every field of the Nfs block, and the NFS protocol', () => {
    const settings = toServerSettings(FIXTURE.Settings);
    expect(settings.protocols.find((p) => p.name === 'NFS')).toMatchObject({ scheme: 'nfs', port: 12049, enabled: true });
    expect(settings.nfs).toEqual(camelKeys(FIXTURE.Settings.Nfs));
  });

  it('reads a server without the block as the defaults', () => {
    expect(toServerSettings({}).nfs).toMatchObject({
      enabled: false,
      port: 2049,
      rpcBindPort: 111,
      enableV3: true,
      tls: { pemCertificateFile: null, required: false },
      proxyProtocol: { enabled: false, trustedProxies: [], headerTimeoutMs: 5000 },
    });
  });

  it('sends only the fields of an update that are set', () => {
    expect(settingsUpdateToWire(camelKeys(FIXTURE.SettingsUpdate))).toEqual(FIXTURE.SettingsUpdate);
    expect(settingsUpdateToWire({ nfsRpcBindPort: 0 })).toEqual({ NfsRpcBindPort: 0 });
    expect(settingsUpdateToWire({ filesEnforceModeBits: false })).toEqual({ FilesEnforceModeBits: false });
    expect(settingsUpdateToWire({ filesMaxLinkCount: 1000, filesMaxSymlinkDepth: 8 })).toEqual({ FilesMaxLinkCount: 1000, FilesMaxSymlinkDepth: 8 });
  });
});
