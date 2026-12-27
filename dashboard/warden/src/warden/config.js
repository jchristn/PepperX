/**
 * Warden's runtime configuration, read from the `config.json` the container writes at start (W16.12).
 *
 * The file is loaded once by `utils/runtimeConfig.js` before the first render. Every field has a default, so the
 * dev server (which has only `public/config.json`) and an image started without variables both work.
 */

import { runtimeConfig } from '@utils/runtimeConfig.js';

const DEFAULTS = Object.freeze({
  managementUrl: 'http://127.0.0.1:9000',
  dataUrl: 'http://127.0.0.1:8000',
  // Warden's S3 listener as clients reach it, for the Connect page's snippets (S22.4).
  s3Url: 'http://127.0.0.1:8001',
  repositoryUrl: 'https://github.com/jchristn/PepperX',
  discordUrl: 'https://discord.gg/tRAN8HgvK5',
  // Seeded development sign-ins (W17.6) offered on the login page. Empty in production images.
  developmentCredentials: [],
  // Browser-reachable URLs of the bundled tools, for the Home page's external services card.
  externalServices: {
    grafana: 'http://127.0.0.1:3001',
    edgeUi: 'http://127.0.0.1:3002',
    prometheus: '',
    tempo: '',
  },
});

/** The effective Warden configuration. */
export function wardenConfig() {
  const loaded = runtimeConfig() || {};
  return {
    managementUrl: loaded.managementUrl || DEFAULTS.managementUrl,
    dataUrl: loaded.dataUrl || loaded.defaultServerUrl || DEFAULTS.dataUrl,
    s3Url: loaded.s3Url || DEFAULTS.s3Url,
    // The ports clients reach Warden's NFS and SMB on; null shows the listeners' own.
    nfsPort: Number(loaded.nfsPort) || null,
    smbPort: Number(loaded.smbPort) || null,
    repositoryUrl: loaded.repositoryUrl || DEFAULTS.repositoryUrl,
    discordUrl: loaded.discordUrl || DEFAULTS.discordUrl,
    developmentCredentials: Array.isArray(loaded.developmentCredentials) ? loaded.developmentCredentials : DEFAULTS.developmentCredentials,
    externalServices: { ...DEFAULTS.externalServices, ...(loaded.externalServices || {}) },
  };
}
