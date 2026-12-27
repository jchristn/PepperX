/**
 * Commands for connecting to an SMB share from Windows, macOS, and Linux (design/files/UX.md U4, U5, "Node: SMB card").
 * Every command is built from the controller's own SMB listener settings, so the port is right, and none ever holds a
 * secret: Windows prompts for the password (`*`), macOS asks for it, and Linux reads it from a credentials file,
 * which a command that asks for the password writes.
 *
 * Pure so the exact text is testable; the Connect page fills in the host, port, share, and account.
 */

import { DEFAULT_SMB_PORT } from './smb.js';

/** The clients the card offers, in tab order. */
export const SMB_CLIENTS = ['windows', 'macos', 'linux'];

/** `vers=` for the Linux client for each SMB dialect. */
const CIFS_VERSIONS = { '2.0.2': '2.0', '2.1': '2.1', '3.0': '3.0', '3.0.2': '3.02', '3.1.1': '3.1.1' };

/** A name that is safe in a file path: anything else becomes `_`. */
export function safeName(name) {
  const cleaned = String(name ?? '').replace(/[^A-Za-z0-9._-]/g, '_');
  return cleaned || 'share';
}

function shellQuote(text) {
  return /^[A-Za-z0-9._\-/:=,@$()~]+$/.test(text) ? text : `'${String(text).replace(/'/g, "'\\''")}'`;
}

function windowsQuote(text) {
  return /\s/.test(text) ? `"${text}"` : text;
}

/** Whether a host is this machine only, which no other client can reach. */
export function isLoopbackHost(host) {
  const value = String(host ?? '').toLowerCase().replace(/^\[|\]$/g, '');
  return value === 'localhost' || value === '::1' || value.startsWith('127.');
}

/** `vers=` for the highest dialect this controller offers. */
export function cifsVersion(maxDialect) {
  return CIFS_VERSIONS[maxDialect] ?? '3.1.1';
}

/**
 * Every command for one share. `account` is the account name, or null for guest. `encryptionRequired` adds `seal` on
 * Linux. Returns `{ windows, macos, linux }`: Windows `{ command, explorer }` (no command for a
 * guest, no Explorer path for a port other than 445), macOS
 * `{ finder, terminal }`, Linux `{ credentials, mount }`: `credentials` asks for the password and writes the file that
 * `mount` reads, so it is run first (null for a guest). Nothing here holds the password.
 */
export function smbCommands({ host = 'localhost', port = DEFAULT_SMB_PORT, share = 'SHARE', account = null, encryptionRequired = false, maxDialect = '3.1.1' } = {}) {
  const customPort = Number(port) !== DEFAULT_SMB_PORT;
  const unc = `\\\\${host}\\${share}`;
  const file = safeName(share);
  const encodedShare = encodeURIComponent(share);
  const encodedUser = account ? encodeURIComponent(account) : 'guest';
  const hostPort = customPort ? `${host}:${port}` : host;

  const windows = {
    command: account ? `net use Z: ${windowsQuote(unc)}${customPort ? ` /TCPPORT:${port}` : ''} /user:${account} *` : null,
    // Explorer has no way to name a port.
    explorer: customPort ? null : unc,
  };

  const macMount = `~/${file}`;
  const macos = {
    finder: `smb://${encodedUser}@${hostPort}/${encodedShare}`,
    terminal: `mkdir -p ${macMount} && mount_smbfs ${account ? '' : '-N '}//${encodedUser}@${hostPort}/${encodedShare} ${macMount}`,
  };

  const credentialsPath = `/etc/pepperx-${file}.cred`;
  const options = [
    account ? `credentials=${credentialsPath}` : 'guest',
    'uid=$(id -u)',
    'gid=$(id -g)',
    `vers=${cifsVersion(maxDialect)}`,
    // Without it, a kernel whose default is Latin-1 stores the bytes of an accented name as other characters.
    'iocharset=utf8',
    ...(encryptionRequired ? ['seal'] : []),
    ...(customPort ? [`port=${port}`] : []),
  ].join(',');
  // Joined with `&&`, so a password that sudo asks for is not answered with the next line of a pasted block.
  const linux = {
    credentials: account
      ? `sudo sh -c 'umask 077; printf "Password for ${account}: "; stty -echo; IFS= read -r p; stty echo; echo; printf "username=${account}\\npassword=%s\\n" "$p" > ${credentialsPath}'`
      : null,
    mount: `sudo mkdir -p /mnt/${file} &&\n  sudo mount -t cifs ${shellQuote(`//${host}/${share}`)} /mnt/${file} -o ${options}`,
  };

  return { windows, macos, linux };
}

/** The PowerShell lines that let Windows use guest access, shown folded under a warning. */
export const WINDOWS_GUEST_POLICY = 'Set-SmbClientConfiguration -EnableInsecureGuestLogons $true -RequireSecuritySignature $false';

/** Troubleshooting rows: what the client prints (quoted as printed, never translated) and the keys of what it means. */
export const SMB_TROUBLESHOOTING = [
  { id: 'unreachable', says: 'System error 53 / System error 67' },
  { id: 'guest', says: 'System error 1272' },
  { id: 'password', says: 'System error 86 / 1326; mount error(13): Permission denied' },
  { id: 'dialect', says: 'mount error(95) / mount error(112)' },
  { id: 'refused', says: 'Connection refused / timed out' },
  { id: 'macos', says: 'There was a problem connecting to the server' },
];
