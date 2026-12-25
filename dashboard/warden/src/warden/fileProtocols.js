/**
 * NFS through Warden (FP9): the choices a tenant administrator makes, what the system allows, the checks the server
 * makes before saving (so the form explains them first), POSIX IDs, client certificate text, keytab files, and the
 * mount commands the Connect page shows. Pure functions; no React.
 */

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
  return `sudo mkdir -p ${target}\nsudo mount -t nfs -o ${parts.join(',')} ${hostForMount(host)}:/${name} ${target}`;
}
