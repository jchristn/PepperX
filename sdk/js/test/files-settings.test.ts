/** The Files settings, from the fixture that every SDK runs (`sdk/fixtures/settings/files-settings.json`). */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { settingsUpdateToWire, toServerSettings } from '../src/mappers.js';

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/settings/files-settings.json', import.meta.url), 'utf-8')) as {
  Settings: { Files: Record<string, any> };
  SettingsUpdate: Record<string, any>;
};

const camelKeys = (value: Record<string, any>) => Object.fromEntries(Object.entries(value).map(([name, member]) => [name[0].toLowerCase() + name.slice(1), member]));

describe('Files settings', () => {
  it('reads every field of the Files block', () => {
    expect(toServerSettings(FIXTURE.Settings).files).toEqual(camelKeys(FIXTURE.Settings.Files));
  });

  it('reads a server without the block as the defaults', () => {
    expect(toServerSettings({}).files).toMatchObject({ pieceBytes: 4194304, defaultFileMode: 0o644, defaultDirectoryMode: 0o755, enforceModeBits: true });
  });

  it('sends every field of an update, and only those that are set', () => {
    expect(settingsUpdateToWire(camelKeys(FIXTURE.SettingsUpdate))).toEqual(FIXTURE.SettingsUpdate);
    expect(settingsUpdateToWire({ filesInlineMaxBytes: 0 })).toEqual({ FilesInlineMaxBytes: 0 });
  });
});
