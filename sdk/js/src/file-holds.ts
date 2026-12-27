/**
 * Open files and byte-range locks of NFS and SMB clients (`/v1.0/admin/files/holds`), and their release. The REST and
 * WebSocket clients share every method; over WebSockets the envelope's body is the REST body. The list covers every
 * node, and Warden's NFS and SMB servers.
 *
 * A release is meant for a client that is known to be gone: nothing checks that it is.
 */

import { toDate, toOptionalDate, toPage, toWireQuery } from './mappers.js';
import { everyPage, PepperXSmbClient } from './smb.js';
import type { EnumerationQuery, EnumerationResult } from './types.js';

// ---------------------------------------------------------------------- enums

/** What a client holds: a file it has open, or the byte ranges one lock owner of it has locked in one file. */
export type FileHoldKind = 'Open' | 'Lock';

/** File protocol that an open file or a lock belongs to. */
export type FileStateProtocol = 'Nfs' | 'Smb';

/** What an open does with a file, or does not let others do with it. */
export type FileShareMode = 'None' | 'Read' | 'Write' | 'Both';

/**
 * What became of an open file or lock an administrator released.
 *
 * - `Released`: It is gone: another client can open the file or lock the range.
 * - `Pending`: The server that serves the client has not answered yet. The order stays, and that server does it when it
 *   can.
 * - `Failed`: It is still held; `message` says why.
 */
export type FileHoldReleaseOutcome = 'Released' | 'Pending' | 'Failed';

// ---------------------------------------------------------------------- types

/** A byte range of a lock. An offset or length above 2^53 is rounded to the nearest number JavaScript can hold. */
export interface FileStateRange {
  /** First byte. */
  offset: number;
  /** Bytes; for NFS, 0 is to the end of the file and beyond. */
  length: number;
  /** No other lock may overlap it. */
  exclusive: boolean;
}

/** An open file, or the locks of one lock owner in one file, that a client of a file protocol holds. */
export interface FileHold {
  /** Identifier, to release it with. It stays the same while the client holds the file. */
  id: string;
  kind: FileHoldKind;
  protocol: FileStateProtocol;
  /** `nfs3`, `nfs4.0`, `nfs4.1`, `smb`, or the name a client of the state routes gave. */
  clientProtocol: string;
  /**
   * The client, to release everything it holds with. SMB clients before SMB 2.1 send none and share the ID of 32
   * zeros, which cannot be released by client.
   */
  clientId: string;
  /** Host name, address, or account, as far as the server knows it. */
  clientName: string | null;
  /** Container name. */
  container: string | null;
  /** The file's object ID; null for a file in a snapshot. */
  objectId: number | null;
  /** The file's current path. */
  path: string | null;
  /** The lock owner, or the user who opened the file. */
  owner: string | null;
  /** What an open may do; `None` for a lock. */
  access: FileShareMode;
  /** What an open keeps others from doing; `None` for a lock. */
  deny: FileShareMode;
  /** The locked ranges; empty for an open. */
  ranges: FileStateRange[];
  /** The server that serves the client: a node, or a Warden. */
  instanceId: string;
  /** The node that recorded it. */
  nodeId: string;
  /** Whether that server still reports. */
  instanceLive: boolean;
  /** When the client took it. */
  sinceUtc: Date;
  /** How long ago that was, in seconds. */
  ageSeconds: number;
  /** When the client last renewed, where the protocol does that. */
  lastSeenUtc: Date | null;
  /** When it goes away unless the client renews. */
  expiresUtc: Date | null;
  /** The client lost its connection and may still come back for the file. */
  detached: boolean;
}

/**
 * Which open files and locks to list, oldest first. `containers` filters by container name; `maxResults`, `skip`, and
 * `continuationToken` page. The order cannot be changed.
 */
export interface FileHoldQuery extends EnumerationQuery {
  /** Only opens, or only locks. */
  kind?: FileHoldKind | null;
  /** Only this protocol. */
  protocol?: FileStateProtocol | null;
  /** Only what this client holds. */
  clientId?: string | null;
  /** Only what this node recorded. */
  nodeId?: string | null;
}

/**
 * Release one open file or lock (`id`), or everything a client holds (`clientId`). Exactly one of the two. Meant for a
 * client that is known to be gone: nothing checks that it is. A client that is still there loses its lock or open file
 * without being asked.
 */
export interface FileHoldReleaseRequest {
  /** The `id` of the open or lock to release. */
  id?: string;
  /** The `clientId` of the client whose opens and locks to release. The ID of 32 zeros is refused (400). */
  clientId?: string;
  /** Only in these containers; left out, in all. An empty list is sent as it is. */
  containers?: string[];
  /** Why, for the log; up to 256 characters. */
  reason?: string;
}

/** What became of one open file or lock. */
export interface FileHoldReleaseItem {
  /** The open or lock, as it was before the release. */
  hold: FileHold;
  outcome: FileHoldReleaseOutcome;
  /** Why it is pending or failed. */
  message: string | null;
}

/** The answer to a release. */
export interface FileHoldReleaseResult {
  /** How many are gone. */
  released: number;
  /** How many the server that serves the client has still to release. */
  pending: number;
  /** How many are still held. */
  failed: number;
  /** Each open and lock with its outcome. */
  items: FileHoldReleaseItem[];
}

// ---------------------------------------------------------------------- mappers

/** Map an open file or lock. */
export function toFileHold(h: Record<string, any>): FileHold {
  return {
    id: h.Id ?? '',
    kind: h.Kind ?? 'Open',
    protocol: h.Protocol ?? 'Nfs',
    clientProtocol: h.ClientProtocol ?? '',
    clientId: h.ClientId ?? '',
    clientName: h.ClientName ?? null,
    container: h.Container ?? null,
    objectId: h.ObjectId ?? null,
    path: h.Path ?? null,
    owner: h.Owner ?? null,
    access: h.Access ?? 'None',
    deny: h.Deny ?? 'None',
    ranges: ((h.Ranges ?? []) as Record<string, any>[]).map((r) => ({
      offset: r.Offset ?? 0,
      length: r.Length ?? 0,
      exclusive: r.Exclusive ?? false,
    })),
    instanceId: h.InstanceId ?? '',
    nodeId: h.NodeId ?? '',
    instanceLive: h.InstanceLive ?? true,
    sinceUtc: toDate(h.SinceUtc),
    ageSeconds: h.AgeSeconds ?? 0,
    lastSeenUtc: toOptionalDate(h.LastSeenUtc),
    expiresUtc: toOptionalDate(h.ExpiresUtc),
    detached: h.Detached ?? false,
  };
}

/** Map the answer to a release. */
export function toFileHoldReleaseResult(r: Record<string, any>): FileHoldReleaseResult {
  return {
    released: r.Released ?? 0,
    pending: r.Pending ?? 0,
    failed: r.Failed ?? 0,
    items: ((r.Items ?? []) as Record<string, any>[]).map((item) => ({
      hold: toFileHold(item.Hold ?? {}),
      outcome: item.Outcome ?? 'Released',
      message: item.Message ?? null,
    })),
  };
}

/** Wire form of a {@link FileHoldQuery}. */
export function fileHoldQueryToWire(query: FileHoldQuery = {}): Record<string, unknown> {
  const body = toWireQuery(query);
  if (query.kind != null) body.Kind = query.kind;
  if (query.protocol != null) body.Protocol = query.protocol;
  if (query.clientId != null) body.ClientId = query.clientId;
  if (query.nodeId != null) body.NodeId = query.nodeId;
  return body;
}

/** Wire form of a {@link FileHoldReleaseRequest}. */
export function fileHoldReleaseRequestToWire(request: FileHoldReleaseRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (request.id != null) body.Id = request.id;
  if (request.clientId != null) body.ClientId = request.clientId;
  // An empty list goes out too: left out, it would mean every container.
  if (request.containers != null) body.Containers = request.containers;
  if (request.reason != null) body.Reason = request.reason;
  return body;
}

const HOLDS = '/v1.0/admin/files/holds';

/** Open files and locks of NFS and SMB clients, for the REST and WebSocket clients. */
export abstract class PepperXFileHoldClient extends PepperXSmbClient {
  /**
   * List the open files and byte-range locks of NFS and SMB clients, the oldest first
   * (`POST /v1.0/admin/files/holds/enumerate`).
   */
  async enumerateFileHolds(query: FileHoldQuery = {}): Promise<EnumerationResult<FileHold>> {
    return toPage((await this.sendStorage({
      method: 'POST',
      path: `${HOLDS}/enumerate`,
      operation: 'FileHoldEnumerate',
      body: fileHoldQueryToWire(query),
    }))!, toFileHold);
  }

  /** Every open file and lock that matches the query, across pages. The query is not modified. */
  allFileHolds(query: FileHoldQuery = {}): AsyncGenerator<FileHold> {
    return everyPage((page: FileHoldQuery) => this.enumerateFileHolds(page), query);
  }

  /**
   * Release one open file or lock (`id`), or everything a client holds (`clientId`)
   * (`POST /v1.0/admin/files/holds/release`).
   *
   * Meant for a client that is known to be gone: nothing checks that it is. A client that is still there loses its lock
   * or open file without being asked, and another client may change the file. An open takes its locks along. The call
   * takes up to about 10 seconds when another node or a Warden serves the client; what that server has not answered by
   * then is `Pending`, and the server does it when it can.
   * @throws {PepperXError} The request names neither or both of the two, or the client ID of 32 zeros (400); or nothing
   * matches any more (404).
   */
  async releaseFileHolds(request: FileHoldReleaseRequest): Promise<FileHoldReleaseResult> {
    return toFileHoldReleaseResult((await this.sendStorage({
      method: 'POST',
      path: `${HOLDS}/release`,
      operation: 'FileHoldRelease',
      body: fileHoldReleaseRequestToWire(request),
    }))!);
  }
}
