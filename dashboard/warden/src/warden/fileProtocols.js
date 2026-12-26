/**
 * NFS (FP9) and SMB (FP10) through Warden: the choices a tenant administrator makes, what the system allows, the checks the server
 * makes before saving (so the form explains them first), POSIX IDs, client certificate text, keytab files, and the
 * mount commands the Connect page shows. Pure functions; no React.
 */

import { wardenConfig } from './config.js';

/** `FileAuthModeEnum`, in the order the form offers them. */
export const NFS_MODES = ['off', 'allowed', 'required'];

/** `NfsAuthMethodEnum`: the two ways an NFS client proves who it is. AUTH_SYS alone is never accepted. */
export const NFS_METHODS = ['tls', 'kerberos'];

/** `KerberosFlavorEnum`, weakest first: authentication, plus integrity, plus privacy. */
export const KERBEROS_FLAVORS = ['krb5', 'krb5i', 'krb5p'];

/** `KerberosMappingRuleEnum`: how a principal without an explicit mapping finds its user. */
export const MAPPING_RULES = ['explicit', 'principalAsEmail', 'nameAtDomain'];

/** POSIX IDs a user or credential may hold (`UserRequest.PosixUid`): 65534 is `nobody`. */
export const POSIX_ID_MIN = 1000;
export const POSIX_ID_MAX = 2147483646;
export const POSIX_NOBODY = 65534;

/** The NFS port clients assume when a mount names none. */
export const DEFAULT_NFS_PORT = 2049;

/** The most client certificates one credential may hold (`ClientCertificateService.MaxPerCredential`). */
export const MAX_CERTIFICATES = 16;

/** The largest keytab the server takes, before base64. */
export const MAX_KEYTAB_BYTES = 1024 * 1024;

const lower = (value) => String(value ?? '').toLowerCase();

/** A wire mode (`Off`, `allowed`) as the form's value; anything unknown reads as off. */
export function normalizeMode(value) {
  const mode = lower(value);
  return NFS_MODES.includes(mode) ? mode : 'off';
}

/** A wire flavor as the form's value; anything unknown reads as the weakest. */
export function normalizeFlavor(value) {
  const flavor = lower(value);
  return KERBEROS_FLAVORS.includes(flavor) ? flavor : 'krb5';
}

/** Whether the system lets a tenant turn a method on (`files.allowedNfsMethods`). */
export function methodAllowed(system, method) {
  return (system?.allowedNfsMethods || []).some((entry) => lower(entry) === method);
}

/** The form's starting values from a `TenantFileProtocols` answer. */
export function nfsDraft(answer) {
  const nfs = answer?.nfs || {};
  return {
    enabled: Boolean(nfs.enabled),
    tls: normalizeMode(nfs.tls),
    kerberos: normalizeMode(nfs.kerberos),
    kerberosMinimumFlavor: normalizeFlavor(nfs.kerberosMinimumFlavor),
  };
}

/**
 * Why the server would refuse these settings, as an i18n key under `warden.fileProtocols.`, or null. The same rules
 * as `FileProtocolService`: enabling needs TLS or Kerberos (AUTH_SYS alone is never accepted), and a method the system
 * does not allow cannot be turned on. A method the system withdrew later can still be turned off.
 */
export function nfsProblem(draft, system) {
  if (draft.enabled && draft.tls === 'off' && draft.kerberos === 'off') return 'needsMethod';
  for (const method of NFS_METHODS) {
    if (draft[method] !== 'off' && !methodAllowed(system, method)) return method === 'tls' ? 'tlsNotAllowed' : 'kerberosNotAllowed';
  }
  return null;
}

/** The `nfs` body to send: only what changed, so fields left out keep their values. */
export function nfsChanges(original, draft) {
  const changes = {};
  for (const key of ['enabled', 'tls', 'kerberos', 'kerberosMinimumFlavor']) {
    if (draft[key] !== original[key]) changes[key] = draft[key];
  }
  return changes;
}

/** The flavors a client may use for a minimum flavor, weakest first (`NfsTenantSettings.KerberosFlavors`). */
export function flavorsFrom(minimum) {
  const index = KERBEROS_FLAVORS.indexOf(normalizeFlavor(minimum));
  return KERBEROS_FLAVORS.slice(index);
}

/**
 * Why a POSIX ID is refused, as an i18n key, or null. Empty means "leave it to the server": it allocates one on
 * create and keeps the current one on update.
 */
export function posixIdProblem(value) {
  if (value === '' || value === null || value === undefined) return null;
  const text = String(value).trim();
  if (!/^\d+$/.test(text)) return 'warden.fileProtocols.posixInvalid';
  const number = Number(text);
  if (number < POSIX_ID_MIN || number > POSIX_ID_MAX) return 'warden.fileProtocols.posixRange';
  if (number === POSIX_NOBODY) return 'warden.fileProtocols.posixNobody';
  return null;
}

const PEM_CERTIFICATE = /-----BEGIN CERTIFICATE-----[\s\S]+?-----END CERTIFICATE-----/;
const PEM_PRIVATE_KEY = /-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----/;

/** Whether text holds a private key in PEM form (RSA, EC, PKCS #8, encrypted or not). */
export function hasPrivateKey(text) {
  return PEM_PRIVATE_KEY.test(String(text ?? ''));
}

/**
 * Why pasted certificate text cannot be sent, as an i18n key under `warden.certificates.`, or null. The server
 * checks again (expired, malformed); this catches a private key before it leaves the browser.
 */
export function certificateProblem(text) {
  const value = String(text ?? '').trim();
  if (!value) return 'pemRequired';
  if (hasPrivateKey(value)) return 'privateKey';
  if (!PEM_CERTIFICATE.test(value)) return 'notPem';
  return null;
}

/** Bytes as base64, in slices so a 1 MiB keytab does not overflow the argument list. */
export function bytesToBase64(bytes) {
  const view = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  let binary = '';
  const slice = 0x8000;
  for (let offset = 0; offset < view.length; offset += slice) binary += String.fromCharCode(...view.subarray(offset, offset + slice));
  return btoa(binary);
}

/** Read a chosen file's bytes (`File.arrayBuffer`, else `FileReader`). */
export function readFileBytes(file) {
  if (typeof file?.arrayBuffer === 'function') return file.arrayBuffer();
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = () => reject(reader.error);
    reader.readAsArrayBuffer(file);
  });
}

/** Read a chosen file's text (`File.text`, else `FileReader`). */
export function readFileText(file) {
  if (typeof file?.text === 'function') return file.text();
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result ?? ''));
    reader.onerror = () => reject(reader.error);
    reader.readAsText(file);
  });
}

/**
 * Read a keytab file into the `keytabBase64` the upload sends. Rejects with `code` `tooLarge` or `empty`, which the
 * dialog explains, before anything is sent.
 */
export async function readKeytab(file) {
  if (!file) throw Object.assign(new Error('No file.'), { code: 'empty' });
  if (file.size > MAX_KEYTAB_BYTES) throw Object.assign(new Error('Keytab too large.'), { code: 'tooLarge' });
  const bytes = new Uint8Array(await readFileBytes(file));
  if (!bytes.length) throw Object.assign(new Error('Empty keytab.'), { code: 'empty' });
  if (bytes.length > MAX_KEYTAB_BYTES) throw Object.assign(new Error('Keytab too large.'), { code: 'tooLarge' });
  return bytesToBase64(bytes);
}

/** KDCs typed one per line or separated by commas, trimmed, empty entries dropped. */
export function parseLines(text) {
  return String(text ?? '')
    .split(/[\n,]/)
    .map((line) => line.trim())
    .filter(Boolean);
}

/**
 * The host names to show in mount commands: the system's NFS host names without wildcards, else the host of the
 * management URL, so a command is never empty.
 */
export function mountHosts(system, fallbackUrl) {
  const named = (system?.nfsHostnames || []).filter((host) => host && !host.includes('*'));
  if (named.length) return named;
  try {
    return [new URL(fallbackUrl).hostname];
  } catch {
    return ['localhost'];
  }
}

/** A host as it goes before `:/export`: an IPv6 address in brackets. */
function hostForMount(host) {
  return host.includes(':') && !host.startsWith('[') ? `[${host}]` : host;
}

/**
 * The mount command for one method.
 *
 * @param {object} options
 * @param {'tls'|'kerberos'} options.method
 * @param {string} options.host
 * @param {number} [options.port]
 * @param {string} options.container The export path is the tenant's container name; empty mounts `/`, which lists
 *   the containers the caller may read.
 * @param {'4.2'|'3'} [options.version]
 * @param {string} [options.flavor] For Kerberos.
 * @param {boolean} [options.alsoTls] Kerberos inside mutual TLS (the tenant requires TLS).
 * @param {boolean} [options.alsoKerberos] Mutual TLS carrying Kerberos (the tenant requires Kerberos).
 */
export function mountCommand({ method, host, port = DEFAULT_NFS_PORT, container = '', version = '4.2', flavor = 'krb5p', alsoTls = false, alsoKerberos = false }) {
  const parts = [`vers=${version}`];
  if (method === 'tls' || alsoTls) parts.push('xprtsec=mtls');
  if (method === 'kerberos' || alsoKerberos) parts.push(`sec=${normalizeFlavor(flavor)}`);
  if (port && Number(port) !== DEFAULT_NFS_PORT) parts.push(`port=${Number(port)}`);
  const name = String(container || '').trim().replace(/^\/+/, '');
  const target = `/mnt/${name || 'pepperx'}`;
  return `sudo mkdir -p ${target} && sudo mount -t nfs -o ${parts.join(',')} ${hostForMount(host)}:/${name} ${target}`;
}

// ------------------------------------------------------------------------------------------- SMB (FP10)

/** `SmbAuthMethodEnum`: how an SMB client signs in. Guest and anonymous sessions are never accepted. */
export const SMB_METHODS = ['accessKey', 'password', 'kerberos'];

/** `SmbEncryptionEnum`, for SMB 3. SMB 2 sessions are signed and never encrypted. */
export const SMB_ENCRYPTION = ['preferred', 'required', 'off'];

/** The SMB port, the only one most Windows versions connect to. */
export const DEFAULT_SMB_PORT = 445;

/** SMB password length (`UserService.MinimumSmbPasswordLength`, `MaximumSmbPasswordLength`). */
export const SMB_PASSWORD_MIN = 12;
export const SMB_PASSWORD_MAX = 256;

/** A wire policy as the form's value; without one it is the server's default (FP29.1). */
export function normalizeEncryption(value) {
  const policy = lower(value);
  return SMB_ENCRYPTION.includes(policy) ? policy : 'preferred';
}

/** Whether a tenant may turn an SMB method on. Kerberos also needs a Warden that can accept it. */
export function smbMethodAllowed(system, method) {
  if (method === 'kerberos' && !system?.smbKerberosAvailable) return false;
  return (system?.allowedSmbMethods || []).some((entry) => lower(entry) === lower(method));
}

/** The SMB form's starting values from a `TenantFileProtocols` answer. */
export function smbDraft(answer) {
  const smb = answer?.smb || {};
  return {
    enabled: Boolean(smb.enabled),
    accessKey: Boolean(smb.accessKey),
    password: Boolean(smb.password),
    kerberos: Boolean(smb.kerberos),
    encryption: normalizeEncryption(smb.encryption),
  };
}

/**
 * Why the server would refuse these SMB settings, as an i18n key under `warden.smb.`, or null: enabling needs a sign-in
 * method, and a method the system does not allow cannot be turned on. One the system withdrew later may stay on.
 */
export function smbProblem(original, draft, system) {
  if (draft.enabled && !SMB_METHODS.some((method) => draft[method])) return 'needsMethod';
  for (const method of SMB_METHODS) {
    if (draft[method] && !original[method] && !smbMethodAllowed(system, method)) return `${method}NotAllowed`;
  }
  return null;
}

/** The `smb` body to send: only what changed. */
export function smbChanges(original, draft) {
  const changes = {};
  for (const key of ['enabled', ...SMB_METHODS, 'encryption']) {
    if (draft[key] !== original[key]) changes[key] = draft[key];
  }
  return changes;
}

/** Why a new SMB password is refused, as an i18n key under `warden.smb.`, or null. The server also refuses the login password. */
export function smbPasswordProblem(password, again) {
  const text = String(password ?? '');
  if (text.length < SMB_PASSWORD_MIN || text.length > SMB_PASSWORD_MAX) return 'passwordLength';
  return text === String(again ?? '') ? null : 'passwordMismatch';
}

/** The hosts, ports, and listeners in the answer of `file-protocols/connect`, in the form of the settings' `system`. */
export function connectSystem(answer) {
  if (!answer) return undefined;
  const { nfs, smb } = answer;
  return { nfsListening: nfs?.listening, nfsHostnames: nfs?.hostnames, nfsPort: nfs?.port, smbListening: smb?.listening, smbHostnames: smb?.hostnames, smbPort: smb?.port };
}

/** The host names SMB clients connect to: the system's, else the host of the management URL. */
export function smbHosts(system, fallbackUrl) {
  return mountHosts({ nfsHostnames: system?.smbHostnames }, fallbackUrl);
}

/**
 * The port clients reach Warden's NFS (`nfs`) or SMB (`smb`) on: `nfsPort` or `smbPort` in `config.json`, which everyone can
 * read and which knows the published port, else the listener's own port, else the protocol's default.
 */
export function publicPort(protocol, system, config = wardenConfig()) {
  const key = protocol === 'smb' ? 'smbPort' : 'nfsPort';
  return Number(config?.[key]) || Number(system?.[key]) || (protocol === 'smb' ? DEFAULT_SMB_PORT : DEFAULT_NFS_PORT);
}

/** The address of a container over NFS and over SMB, as people read and copy it. Another port than the default is in it. */
export function nfsAddress(host, container, port = DEFAULT_NFS_PORT) {
  if (Number(port) !== DEFAULT_NFS_PORT) return `nfs://${hostForMount(host)}:${port}/${container}`;
  return `${hostForMount(host)}:/${container}`;
}

export function smbAddress(host, container, port = DEFAULT_SMB_PORT) {
  if (Number(port) !== DEFAULT_SMB_PORT) return `smb://${hostForMount(host)}:${port}/${container}`;
  return `\\\\${host}\\${container}`;
}

/**
 * The commands that connect one share. The Linux one is a single line, because sudo's own prompt would take a line pasted
 * after it. Each asks for the password, so none is ever shown or kept in a shell history; with Kerberos the ticket the person
 * has already is used, and there is no user name.
 *
 * @param {object} options
 * @param {string} options.host
 * @param {number} [options.port]
 * @param {string} options.container The share is the tenant's container name.
 * @param {string} [options.user] The access key, or the user ID. Not with Kerberos.
 * @param {boolean} [options.kerberos]
 * @param {'off'|'preferred'|'required'} [options.encryption]
 * @returns {{windows: string, macos: string, linux: string, smbclient: string}}
 */
export function smbCommands({ host, port = DEFAULT_SMB_PORT, container, user, kerberos = false, encryption = 'preferred' }) {
  const share = String(container || '').trim().replace(/^[\\/]+/, '') || 'CONTAINER';
  const number = Number(port) || DEFAULT_SMB_PORT;
  const other = number !== DEFAULT_SMB_PORT;
  // Where encryption is preferred, Warden turns it on for a client that can, and a client that cannot still connects.
  const encrypt = normalizeEncryption(encryption) === 'required';
  const target = `/mnt/${share === 'CONTAINER' ? 'pepperx' : share}`;
  // `uid` and `gid` make the person who mounts it the owner on this client; without them only root could write.
  // iocharset: without it, a kernel whose default is Latin-1 stores the bytes of an accented name as other characters.
  const mount = [...(kerberos ? ['sec=krb5', 'cruid=$(id -u)'] : [`username=${user}`]), 'uid=$(id -u)', 'gid=$(id -g)', 'vers=3.1.1', 'iocharset=utf8', ...(encrypt ? ['seal'] : []), 'nosharesock', ...(other ? [`port=${number}`] : [])];
  return {
    windows: `net use Z: \\\\${host}\\${share}${kerberos ? '' : ` /user:${user} *`}${other ? ` /TCPPORT:${number}` : ''}`,
    macos: `open 'smb://${kerberos ? '' : `${user}@`}${hostForMount(host)}${other ? `:${number}` : ''}/${share}'`,
    linux: `sudo mkdir -p ${target} && sudo mount -t cifs -o ${mount.join(',')} //${host}/${share} ${target}`,
    smbclient: `smbclient //${host}/${share} ${kerberos ? '--use-kerberos=required' : `-U '${user}'`}${other ? ` -p ${number}` : ''}${encrypt ? ' --client-protection=encrypt' : ''}`,
  };
}
