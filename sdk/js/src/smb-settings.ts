/**
 * The `Smb` block of the settings response and the flat `Smb*` fields of a settings update. Kept apart from
 * `smb.ts` so that the settings mappers can use it without importing the clients.
 */

/** The `Smb` block of the settings response, without the account key. */
export interface SmbSettings {
  /** Whether the SMB listener runs (`Smb.Enabled`). Changes at the next start. */
  enabled: boolean;
  /** Address the listener binds (`Smb.Hostname`), `*` for every address. */
  hostname: string;
  /** TCP port (`Smb.Port`). */
  port: number;
  /** Lowest dialect accepted (`Smb.MinDialect`): 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1. */
  minDialect: string;
  /** Highest dialect offered (`Smb.MaxDialect`). */
  maxDialect: string;
  /** NetBIOS name as set (`Smb.ServerName`), or null for the host name. */
  serverName: string | null;
  /** The NetBIOS name the server uses. */
  effectiveServerName: string;
  /** Whether guest sessions are accepted (`Smb.AllowGuest`). */
  allowGuest: boolean;
  /** Whether snapshots are offered as previous versions (`Smb.PreviousVersions`). */
  previousVersions: boolean;
  /** POSIX user ID of guests (`Smb.GuestUid`). */
  guestUid: number;
  /** POSIX group ID of guests (`Smb.GuestGid`). */
  guestGid: number;
  /** Shortest password an account may have (`Smb.MinAccountPasswordLength`). */
  minAccountPasswordLength: number;
  /** Most connections at once (`Smb.MaxConnections`). */
  maxConnections: number;
  /** Most credits, and so requests waiting at once, of one connection (`Smb.MaxCredits`). */
  maxCredits: number;
  /** Whether `Smb.AccountKey` is set. The key itself is never shown. */
  accountKeySet: boolean;
  /** Names of the accounts defined in `Smb.Accounts`. */
  accounts: string[];
}

/** Map the `Smb` block of the settings response. */
export function toSmbSettings(data: Record<string, any> | null | undefined): SmbSettings {
  const d = data ?? {};
  return {
    enabled: d.Enabled ?? false,
    hostname: d.Hostname ?? '*',
    port: d.Port ?? 445,
    minDialect: d.MinDialect ?? '',
    maxDialect: d.MaxDialect ?? '',
    serverName: d.ServerName ?? null,
    effectiveServerName: d.EffectiveServerName ?? '',
    allowGuest: d.AllowGuest ?? false,
    previousVersions: d.PreviousVersions ?? true,
    guestUid: d.GuestUid ?? 65534,
    guestGid: d.GuestGid ?? 65534,
    minAccountPasswordLength: d.MinAccountPasswordLength ?? 12,
    maxConnections: d.MaxConnections ?? 1024,
    maxCredits: d.MaxCredits ?? 8192,
    accountKeySet: d.AccountKeySet ?? false,
    accounts: d.Accounts ?? [],
  };
}

/** Flat settings-update names for the Smb block, camelCase to wire. */
export const smbSettingsUpdateNames = {
  smbEnabled: 'SmbEnabled',
  smbPort: 'SmbPort',
  smbMinDialect: 'SmbMinDialect',
  smbMaxDialect: 'SmbMaxDialect',
  smbServerName: 'SmbServerName',
  smbAllowGuest: 'SmbAllowGuest',
  smbPreviousVersions: 'SmbPreviousVersions',
  smbGuestUid: 'SmbGuestUid',
  smbGuestGid: 'SmbGuestGid',
  smbMinAccountPasswordLength: 'SmbMinAccountPasswordLength',
  smbMaxConnections: 'SmbMaxConnections',
  smbMaxCredits: 'SmbMaxCredits',
} as const;

/** The flat Smb fields of a settings update; only the fields that are set are sent. */
export interface SmbSettingsUpdate {
  /** `Smb.Enabled`: run the SMB listener. At the next start. */
  smbEnabled?: boolean;
  /** `Smb.Port`, 1 to 65535. At the next start. */
  smbPort?: number;
  /** `Smb.MinDialect`: 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1, at most `Smb.MaxDialect`. At the next start. */
  smbMinDialect?: string;
  /** `Smb.MaxDialect`: 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1, at least `Smb.MinDialect`. At the next start. */
  smbMaxDialect?: string;
  /** `Smb.ServerName`: 1 to 15 letters, digits, and '-'; an empty string clears it (the host name). At the next start. */
  smbServerName?: string;
  /** `Smb.AllowGuest`: accept guest sessions. Live, for new connections. */
  smbAllowGuest?: boolean;
  /** `Smb.PreviousVersions`: offer snapshots as previous versions. Live. */
  smbPreviousVersions?: boolean;
  /** `Smb.GuestUid`, 0 to 4294967294. Live. */
  smbGuestUid?: number;
  /** `Smb.GuestGid`, 0 to 4294967294. Live. */
  smbGuestGid?: number;
  /** `Smb.MinAccountPasswordLength`, 8 to 128. Live. */
  smbMinAccountPasswordLength?: number;
  /** `Smb.MaxConnections`, 1 to 1000000. At the next start. */
  smbMaxConnections?: number;
  /** `Smb.MaxCredits`, 1 to 65535. Live, for new connections. */
  smbMaxCredits?: number;
}
