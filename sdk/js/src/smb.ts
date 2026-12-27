/**
 * File sharing: SMB shares and SMB accounts (`/v1.0/admin/smb/shares` and `/v1.0/admin/smb/accounts`). The REST and
 * WebSocket clients share every method; over WebSockets the envelope's `Key` is the share ID or the account name and
 * the body is the REST body. See "NFS exports, SMB shares, SMB accounts" in design/files/DX.md.
 *
 * Shares and accounts work whether or not `Smb.Enabled` is set; a change reaches this controller's listener at once
 * and the other controllers shortly after. Shares are addressed by ID (`shr_...`), accounts by name, ignoring case.
 */

import { toDate, toOptionalDate, toPage, toWireQuery } from './mappers.js';
import { PepperXStorageClient } from './storage.js';
import type { EnumerationQuery, EnumerationResult } from './types.js';

export { smbSettingsUpdateNames, toSmbSettings } from './smb-settings.js';
export type { SmbSettings, SmbSettingsUpdate } from './smb-settings.js';

// ---------------------------------------------------------------------- enums

/**
 * What guest sessions may do on an SMB share. Guests are accepted only while `Smb.AllowGuest` is true.
 *
 * - `None`: Guests cannot connect to the share (default).
 * - `ReadOnly`: Guests can read.
 * - `ReadWrite`: Guests can read and write.
 */
export type SmbGuestAccess = 'None' | 'ReadOnly' | 'ReadWrite';

/**
 * Encryption on an SMB share.
 *
 * - `Preferred`: Sessions are encrypted when the client can encrypt (SMB 3 with an account); SMB 2 and guest sessions
 *   are not (default).
 * - `Required`: Only encrypted sessions can connect, which refuses SMB 2 dialects and guests.
 * - `Off`: The share asks for nothing more. A session the controller encrypts for another reason stays encrypted.
 */
export type SmbEncryption = 'Preferred' | 'Required' | 'Off';

/**
 * Where an SMB account is defined.
 *
 * - `Api`: Created over the API or the dashboard.
 * - `Settings`: Defined in `Smb.Accounts`, with its password in the environment; read-only over the API.
 */
export type SmbAccountSource = 'Api' | 'Settings';

// ---------------------------------------------------------------------- types

/**
 * An SMB share: a container, or a folder in it, offered to SMB clients on given networks. The share holds the
 * folder's object ID, so it follows a rename of the folder.
 */
export interface SmbShare {
  /** Identifier, prefixed `shr_`. */
  id: string;
  /** Share name clients connect to (`\\server\name`), unique on the controller ignoring case. */
  name: string;
  /** Container name. */
  containerName: string;
  /** Container identifier. */
  containerId: string;
  /** The folder's current path relative to the container root; empty for the root. */
  path: string;
  /** Object ID of the shared folder. */
  folderObjectId: number;
  /** CIDR ranges, IPv4 or IPv6, that may connect. */
  clientNetworks: string[];
  /** Whether clients can only read. */
  readOnly: boolean;
  /** Accounts that may connect, or null for every account. */
  accounts: string[] | null;
  /** What guest sessions may do. */
  guestAccess: SmbGuestAccess;
  /** Encryption the share asks for. */
  encryption: SmbEncryption;
  /** Whether every write is made durable before it is acknowledged. */
  writeThroughAlways: boolean;
  /** Address of the last client that connected, or null. */
  lastClientAddress: string | null;
  /** When the last client connected, or null. */
  lastClientUtc: Date | null;
  /** When the share was created. */
  createdUtc: Date;
  /** When the share last changed. */
  lastUpdateUtc: Date;
  /**
   * On create and update only: why clients cannot connect yet (SMB off, guests off), or why the share is lost on
   * restart (Memory mode). Null otherwise.
   */
  warnings: string[] | null;
}

/**
 * An SMB share to create, or the whole share to replace it with. An update replaces every field: a field left out
 * takes its default.
 */
export interface SmbShareRequest {
  /**
   * Share name, 1 to 80 characters, none of `\ / : * ? " < > |` or control characters, not ending in '.', space, or
   * '$'; unique ignoring case. Left out: the container name.
   */
  name?: string;
  /** Container name. Must exist. */
  containerName: string;
  /** A folder in the container, empty or left out for the root. A file is a {@link NotADirectoryError}. */
  path?: string;
  /** 1 to 64 CIDR ranges, IPv4 or IPv6, that may connect. */
  clientNetworks: string[];
  /** Whether clients can only read. Default false. */
  readOnly?: boolean;
  /** Accounts that may connect, each of which must exist; left out or null for every account. An empty list is refused. */
  accounts?: string[] | null;
  /** What guest sessions may do. Default `ReadWrite`; saved even when `Smb.AllowGuest` is false, with a warning. */
  guestAccess?: SmbGuestAccess;
  /** Encryption the share asks for. Default `Preferred`. */
  encryption?: SmbEncryption;
  /** Make every write durable before it is acknowledged. Default false. */
  writeThroughAlways?: boolean;
}

/** Which SMB shares to list, ordered by name ignoring case. `prefix` matches the start of the name, ignoring case. */
export interface SmbShareQuery extends EnumerationQuery {
  /** Only shares of this container (name). */
  container?: string;
}

/**
 * An SMB account on the controllers: a user name and password for SMB clients, with the POSIX IDs files are created
 * with. Neither the password nor its NT one-way function value is ever returned.
 */
export interface SmbAccount {
  /** User name, 1 to 32 of letters, digits, '.', '_', '-'; unique ignoring case. */
  name: string;
  /** POSIX user ID files are created with. */
  uid: number;
  /** POSIX group ID files are created with. */
  gid: number;
  /** Supplementary POSIX group IDs. */
  groups: number[];
  /** Whether a password is set. Without one the account cannot sign in. */
  hasPassword: boolean;
  /** When the password was last set, or null. */
  passwordSetUtc: Date | null;
  /** Where the account is defined. A `Settings` account cannot be changed or deleted over the API (409). */
  source: SmbAccountSource;
  /** When the account was created. */
  createdUtc: Date;
  /** When the account last changed. */
  lastUpdateUtc: Date;
}

/**
 * An SMB account to create, or the IDs to replace an account's with. An update replaces `uid`, `gid`, and `groups`,
 * keeps the password, and refuses `password`.
 */
export interface SmbAccountRequest {
  /** User name. Required when creating; on update it may repeat the name, and accounts cannot be renamed. */
  name?: string;
  /** POSIX user ID, 0 to 4294967294. Left out: 65534. */
  uid?: number;
  /** POSIX group ID, 0 to 4294967294. Left out: 65534. */
  gid?: number;
  /** Supplementary POSIX group IDs, at most 32. */
  groups?: number[];
  /**
   * Password, at least `Smb.MinAccountPasswordLength` characters. Only when creating; without one the account cannot
   * sign in until a password is set.
   */
  password?: string;
}

/** Which SMB accounts to list, ordered by name ignoring case. `prefix` matches the start of the name, ignoring case. */
export interface SmbAccountQuery extends EnumerationQuery {
  /** Only accounts from this source. */
  source?: SmbAccountSource;
}

/** The answer to setting or generating an SMB account's password. */
export interface SmbAccountPasswordResult {
  /** Account name. */
  name: string;
  /** The generated password, shown this once; null when the password was set rather than generated. */
  password: string | null;
  /** When the password was set. */
  passwordSetUtc: Date;
}

// -------------------------------------------------------------------- mappers

/** Map an {@link SmbShare}. */
export function toSmbShare(d: Record<string, any>): SmbShare {
  return {
    id: d.Id ?? '',
    name: d.Name ?? '',
    containerName: d.ContainerName ?? '',
    containerId: d.ContainerId ?? '',
    path: d.Path ?? '',
    folderObjectId: d.FolderObjectId ?? 0,
    clientNetworks: d.ClientNetworks ?? [],
    readOnly: d.ReadOnly ?? false,
    accounts: d.Accounts ?? null,
    guestAccess: d.GuestAccess ?? 'None',
    encryption: d.Encryption ?? 'Preferred',
    writeThroughAlways: d.WriteThroughAlways ?? false,
    lastClientAddress: d.LastClientAddress ?? null,
    lastClientUtc: toOptionalDate(d.LastClientUtc),
    createdUtc: toDate(d.CreatedUtc),
    lastUpdateUtc: toDate(d.LastUpdateUtc),
    warnings: d.Warnings ?? null,
  };
}

/** Map an {@link SmbAccount}. */
export function toSmbAccount(d: Record<string, any>): SmbAccount {
  return {
    name: d.Name ?? '',
    uid: d.Uid ?? 0,
    gid: d.Gid ?? 0,
    groups: d.Groups ?? [],
    hasPassword: d.HasPassword ?? false,
    passwordSetUtc: toOptionalDate(d.PasswordSetUtc),
    source: d.Source ?? 'Api',
    createdUtc: toDate(d.CreatedUtc),
    lastUpdateUtc: toDate(d.LastUpdateUtc),
  };
}

/** Map an {@link SmbAccountPasswordResult}. */
export function toSmbAccountPasswordResult(d: Record<string, any>): SmbAccountPasswordResult {
  return {
    name: d.Name ?? '',
    password: d.Password ?? null,
    passwordSetUtc: toDate(d.PasswordSetUtc),
  };
}

/** Wire form of an {@link SmbShareRequest}: every field, with the defaults the server would take. */
export function smbShareRequestToWire(request: SmbShareRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {
    ContainerName: request.containerName,
    ClientNetworks: request.clientNetworks,
    ReadOnly: request.readOnly ?? false,
    GuestAccess: request.guestAccess ?? 'ReadWrite',
    Encryption: request.encryption ?? 'Preferred',
    WriteThroughAlways: request.writeThroughAlways ?? false,
  };
  if (request.name != null) body.Name = request.name;
  if (request.path != null) body.Path = request.path;
  if (request.accounts != null) body.Accounts = request.accounts;
  return body;
}

/** Wire form of an {@link SmbAccountRequest}: only the fields that are set. */
export function smbAccountRequestToWire(request: SmbAccountRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (request.name != null) body.Name = request.name;
  if (request.uid != null) body.Uid = request.uid;
  if (request.gid != null) body.Gid = request.gid;
  if (request.groups != null) body.Groups = request.groups;
  if (request.password != null) body.Password = request.password;
  return body;
}

/** Wire form of an {@link SmbShareQuery}. */
export function smbShareQueryToWire(query: SmbShareQuery = {}): Record<string, unknown> {
  const body = toWireQuery(query);
  if (query.container != null) body.Container = query.container;
  return body;
}

/** Wire form of an {@link SmbAccountQuery}. */
export function smbAccountQueryToWire(query: SmbAccountQuery = {}): Record<string, unknown> {
  const body = toWireQuery(query);
  if (query.source != null) body.Source = query.source;
  return body;
}

const SHARES = '/v1.0/admin/smb/shares';
const ACCOUNTS = '/v1.0/admin/smb/accounts';

function segment(id: string): string {
  if (!id) throw new TypeError('An identifier is required.');
  return encodeURIComponent(id);
}

/** Read every page of a listing. The query is not modified. */
export async function* everyPage<Q extends EnumerationQuery, T>(
  enumerate: (query: Q) => Promise<EnumerationResult<T>>,
  query: Q,
): AsyncGenerator<T> {
  let page: Q = { ...query };
  for (;;) {
    const result = await enumerate(page);
    yield* result.objects;
    if (result.endOfResults || result.objects.length === 0) return;
    page = result.continuationToken
      ? { ...page, skip: 0, continuationToken: result.continuationToken }
      : { ...page, skip: (page.skip ?? 0) + result.objects.length, continuationToken: null };
  }
}

// --------------------------------------------------------------------- client

/** SMB shares and accounts for {@link PepperXClient} and {@link PepperXWebsocketClient}. */
export abstract class PepperXSmbClient extends PepperXStorageClient {
  /**
   * Create an SMB share (`POST /v1.0/admin/smb/shares`). `warnings` says when clients cannot connect yet (SMB off,
   * guests off) or when the share is lost on restart (Memory mode).
   * @throws {NotADirectoryError} `path` is a file.
   * @throws {PepperXError} A field is not valid (400); the container, the folder, or a listed account does not exist
   * (404); or another share has the name, ignoring case (409).
   */
  async createSmbShare(request: SmbShareRequest): Promise<SmbShare> {
    return toSmbShare((await this.sendStorage({
      method: 'POST',
      path: SHARES,
      operation: 'SmbShareCreate',
      body: smbShareRequestToWire(request),
    }))!);
  }

  /** List SMB shares ordered by name, ignoring case (`POST /v1.0/admin/smb/shares/enumerate`). */
  async enumerateSmbShares(query: SmbShareQuery = {}): Promise<EnumerationResult<SmbShare>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: `${SHARES}/enumerate`,
      operation: 'SmbShareList',
      body: smbShareQueryToWire(query),
    }))!, toSmbShare);
  }

  /** Every SMB share that matches the query, across pages. The query is not modified. */
  allSmbShares(query: SmbShareQuery = {}): AsyncGenerator<SmbShare> {
    return everyPage((page: SmbShareQuery) => this.enumerateSmbShares(page), query);
  }

  /**
   * Read an SMB share, with the folder's current path and the last client that connected, or null when it does not
   * exist (`GET /v1.0/admin/smb/shares/{id}`).
   */
  async readSmbShare(id: string): Promise<SmbShare | null> {
    const result = await this.sendStorage(
      { method: 'GET', path: `${SHARES}/${segment(id)}`, operation: 'SmbShareRead', key: id },
      true,
    );
    return result && toSmbShare(result);
  }

  /**
   * Replace an SMB share (`PUT /v1.0/admin/smb/shares/{id}`). Every field is replaced; one left out takes its default.
   * Connected clients see a changed `readOnly`, `writeThroughAlways`, or folder at their next request; a new name or
   * access rule applies to the next connection.
   * @throws {NotADirectoryError} `path` is a file.
   */
  async updateSmbShare(id: string, request: SmbShareRequest): Promise<SmbShare> {
    return toSmbShare((await this.sendStorage({
      method: 'PUT',
      path: `${SHARES}/${segment(id)}`,
      operation: 'SmbShareUpdate',
      key: id,
      body: smbShareRequestToWire(request),
    }))!);
  }

  /**
   * Delete an SMB share (`DELETE /v1.0/admin/smb/shares/{id}`). The files stay. Resolves false when it did not exist.
   */
  async deleteSmbShare(id: string): Promise<boolean> {
    return (await this.sendStorage(
      { method: 'DELETE', path: `${SHARES}/${segment(id)}`, operation: 'SmbShareDelete', key: id },
      true,
    )) !== null;
  }

  /**
   * Create an SMB account (`POST /v1.0/admin/smb/accounts`). Without `password` the account cannot sign in until one
   * is set.
   * @throws {PepperXError} A field is not valid or the password is too short (400), or the name is taken, ignoring
   * case, or defined in `Smb.Accounts` (409).
   */
  async createSmbAccount(request: SmbAccountRequest): Promise<SmbAccount> {
    return toSmbAccount((await this.sendStorage({
      method: 'POST',
      path: ACCOUNTS,
      operation: 'SmbAccountCreate',
      body: smbAccountRequestToWire(request),
    }))!);
  }

  /**
   * List SMB accounts ordered by name, ignoring case (`POST /v1.0/admin/smb/accounts/enumerate`): accounts from
   * `Smb.Accounts` (source `Settings`) and accounts made over the API (source `Api`).
   */
  async enumerateSmbAccounts(query: SmbAccountQuery = {}): Promise<EnumerationResult<SmbAccount>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: `${ACCOUNTS}/enumerate`,
      operation: 'SmbAccountList',
      body: smbAccountQueryToWire(query),
    }))!, toSmbAccount);
  }

  /** Every SMB account that matches the query, across pages. The query is not modified. */
  allSmbAccounts(query: SmbAccountQuery = {}): AsyncGenerator<SmbAccount> {
    return everyPage((page: SmbAccountQuery) => this.enumerateSmbAccounts(page), query);
  }

  /** Read an SMB account by name, ignoring case, or null when it does not exist (`GET /v1.0/admin/smb/accounts/{name}`). */
  async readSmbAccount(name: string): Promise<SmbAccount | null> {
    const result = await this.sendStorage(
      { method: 'GET', path: `${ACCOUNTS}/${segment(name)}`, operation: 'SmbAccountRead', key: name },
      true,
    );
    return result && toSmbAccount(result);
  }

  /**
   * Replace an SMB account's `uid`, `gid`, and `groups` (`PUT /v1.0/admin/smb/accounts/{name}`). The password is kept;
   * change it with {@link setSmbAccountPassword}.
   * @throws {PepperXError} A field is not valid or `password` is given (400), there is no such account (404), or the
   * account is defined in `Smb.Accounts` (409).
   */
  async updateSmbAccount(name: string, request: SmbAccountRequest): Promise<SmbAccount> {
    return toSmbAccount((await this.sendStorage({
      method: 'PUT',
      path: `${ACCOUNTS}/${segment(name)}`,
      operation: 'SmbAccountUpdate',
      key: name,
      body: smbAccountRequestToWire(request),
    }))!);
  }

  /**
   * Delete an SMB account (`DELETE /v1.0/admin/smb/accounts/{name}`). Sessions already signed in keep working until
   * they end. Resolves false when it did not exist.
   * @throws {PepperXError} The account is defined in `Smb.Accounts` (409).
   */
  async deleteSmbAccount(name: string): Promise<boolean> {
    return (await this.sendStorage(
      { method: 'DELETE', path: `${ACCOUNTS}/${segment(name)}`, operation: 'SmbAccountDelete', key: name },
      true,
    )) !== null;
  }

  /**
   * Set an SMB account's password (`PUT /v1.0/admin/smb/accounts/{name}/password` with `{ Password }`). The answer's
   * `password` is null.
   * @throws {PepperXError} The password is too short (400), there is no such account (404), or the account is defined
   * in `Smb.Accounts` (409).
   */
  async setSmbAccountPassword(name: string, password: string): Promise<SmbAccountPasswordResult> {
    return this.sendSmbPassword(name, { Password: password });
  }

  /**
   * Generate a password for an SMB account (`PUT /v1.0/admin/smb/accounts/{name}/password` with `{ Generate: true }`).
   * The password is in the answer this once and never again.
   * @throws {PepperXError} There is no such account (404), or the account is defined in `Smb.Accounts` (409).
   */
  async generateSmbAccountPassword(name: string): Promise<SmbAccountPasswordResult> {
    return this.sendSmbPassword(name, { Generate: true });
  }

  private async sendSmbPassword(name: string, body: Record<string, unknown>): Promise<SmbAccountPasswordResult> {
    return toSmbAccountPasswordResult((await this.sendStorage({
      method: 'PUT',
      path: `${ACCOUNTS}/${segment(name)}/password`,
      operation: 'SmbAccountSetPassword',
      key: name,
      body,
    }))!);
  }
}
