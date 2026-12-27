/**
 * Commands for mounting an NFS export from Linux, macOS, and Windows (design/files/UX.md U4, "Node: NFS card"), built
 * from the controller's own NFS settings so the ports and versions are right. Pure, so the exact text is testable.
 *
 * A pasted block must work as it is. Steps that belong together are joined with `&&`, so a password that `sudo` asks for
 * is not answered with the next line of the paste.
 */

import { hasNfsCertificate, suggestExportName } from './nfsExports.js';
import { publicPortOf } from './objectUrls.js';

export const DEFAULT_NFS_PORT = 2049;
export const DEFAULT_MOUNT_PORT = 20048;

/** The clients the card offers, in tab order. */
export const NFS_CLIENTS = ['linux', 'macos', 'windows'];

/** NFS versions, best first: the setting that turns each on and its `vers=` value. */
const VERSIONS = [
  { setting: 'EnableV42', vers: '4.2' },
  { setting: 'EnableV41', vers: '4.1' },
  { setting: 'EnableV40', vers: '4.0' },
  { setting: 'EnableV3', vers: '3' },
];

/** The versions this controller serves, best first; all of them when the settings are not known. */
export function nfsVersions(settings) {
  const nfs = settings?.Nfs;
  return VERSIONS.filter(({ setting }) => !nfs || nfs[setting] !== false).map(({ vers }) => vers);
}

/** Where clients reach NFS: the host this browser reached when the listener takes every address. */
export function nfsListener(settings, endpoint) {
  const hostname = settings?.Nfs?.Hostname;
  const entry = (name) => settings?.Protocols?.find((protocol) => protocol.Name === name);
  const wildcard = !hostname || ['*', '+', '0.0.0.0', '::'].includes(hostname);
  let host = 'host';
  try {
    host = new URL(endpoint).hostname || host;
  } catch {
    // The placeholder stays.
  }
  return {
    host: wildcard ? host : hostname,
    port: publicPortOf(entry('NFS')) || Number(settings?.Nfs?.Port ?? DEFAULT_NFS_PORT),
    mountPort: publicPortOf(entry('MOUNT')) || Number(settings?.Nfs?.MountPort ?? DEFAULT_MOUNT_PORT),
    // Without rpcbind a client cannot find the lock service of NFSv3.
    hasRpcBind: Number(settings?.Nfs?.RpcBindPort ?? 111) === 111,
    hasTls: hasNfsCertificate(settings) === true,
    tlsRequired: Boolean(settings?.Nfs?.Tls?.Required),
  };
}

/** The name of the folder to mount on: the export's, with `/` as `-`. */
function mountFolder(name) {
  return suggestExportName(String(name).replace(/\//g, '-')).replace(/^\.+/, '') || 'pepperx';
}

/**
 * The commands for one export: `{ linux, macos, windows }`. Linux `{ mount, fstab }`; macOS `{ mount, finder }`, or null
 * when neither NFSv4.0 nor NFSv3 is on; Windows a command, or null without NFSv3. With `tls` macOS and Windows are null:
 * their clients cannot use it.
 */
export function nfsCommands({ host, port = DEFAULT_NFS_PORT, mountPort = DEFAULT_MOUNT_PORT, hasRpcBind = true, name, vers, versions = ['4.2', '4.1', '4.0', '3'], tls = false }) {
  const address = String(host).includes(':') && !String(host).startsWith('[') ? `[${host}]` : host;
  const source = `${address}:/${name}`;
  const folder = mountFolder(name);
  const optionsFor = (version) => {
    if (version === '3') return ['vers=3', 'proto=tcp', `port=${port}`, `mountport=${mountPort}`, ...(hasRpcBind ? [] : ['nolock'])];
    return [`vers=${version}`, ...(port === DEFAULT_NFS_PORT ? [] : [`port=${port}`]), ...(tls ? ['xprtsec=tls'] : [])];
  };
  const linuxOptions = optionsFor(vers).join(',');
  const linux = {
    mount: `sudo mkdir -p /mnt/${folder} &&\n  sudo mount -t nfs -o ${linuxOptions} ${source} /mnt/${folder}`,
    fstab: `${source}  /mnt/${folder}  nfs  ${linuxOptions},_netdev  0  0`,
  };

  const macVersion = versions.includes('4.0') ? '4.0' : versions.includes('3') ? '3' : null;
  const macOptions = macVersion ? optionsFor(macVersion).map((option) => (option === 'vers=4.0' ? 'vers=4' : option)).join(',') : null;
  const macos =
    macVersion && !tls
      ? {
          mount: `mkdir -p ~/${folder} &&\n  sudo mount -t nfs -o ${macOptions} ${source} ~/${folder}`,
          finder: port === DEFAULT_NFS_PORT ? `nfs://${address}/${name}` : null,
          isV3: macVersion === '3',
        }
      : null;

  const windows = versions.includes('3') && !tls && port === DEFAULT_NFS_PORT ? `mount -o anon \\\\${host}\\${String(name).replace(/\//g, '\\')} Z:` : null;
  return { linux, macos, windows };
}

/** Troubleshooting rows: what the client prints (quoted, never translated) and the keys of what it means. */
export const NFS_TROUBLESHOOTING = [
  { id: 'denied', says: 'mount.nfs: access denied by server while mounting' },
  { id: 'refused', says: 'mount.nfs: Connection refused / Connection timed out' },
  { id: 'version', says: 'mount.nfs: Protocol not supported' },
  { id: 'tls', says: 'mount.nfs: an incorrect mount option was specified (xprtsec)' },
  { id: 'permission', says: 'Permission denied' },
  { id: 'locks', says: 'flock: No locks available' },
];
