/**
 * Typed models mirroring the PepperX wire contracts.
 */

import type { AnalyticsSettings, AnalyticsSettingsUpdate } from './analytics.js';
import type { FilesSettings, FilesSettingsUpdate } from './files-settings.js';
import type { NfsSettings, NfsSettingsUpdate } from './nfs-settings.js';
import type { SmbSettings, SmbSettingsUpdate } from './smb-settings.js';
import type { JsonData, ValueType } from './values.js';

/** Machine-readable error classification returned by the server. */
export type ApiError =
  | 'BadRequest'
  | 'NotFound'
  | 'Conflict'
  | 'NotEmpty'
  | 'TooLarge'
  | 'Deleting'
  | 'NotImplemented'
  | 'InternalError'
  | 'InsufficientStorage'
  | 'NotSupportedInMode'
  | 'DataLossConfirmationRequired'
  | 'InvalidValueEnvelope'
  | 'CommandError'
  | 'CommandNotAllowed'
  | 'NotAuthorized'
  | 'Forbidden'
  | 'TooManyRequests'
  | 'InvalidVersioningTransition'
  | 'NoSuchVersion'
  | 'MethodNotAllowed'
  | 'PreconditionFailed'
  | 'StorageUnavailable'
  | 'PolicyUnsatisfiable'
  | 'SnapshotNotFound'
  | 'SnapshotNotReady'
  | 'SnapshotLimitReached'
  | 'SnapshotsDisabled'
  | 'CloneInProgress'
  /** A clone with `wait` ended `Failed` (409); thrown as `CloneFailedError`, whose `clone` holds the record. */
  | 'CloneFailed'
  /** Writers did not pause within `Snapshots.MaxCaptureStallMs` (503, with `Retry-After`); retry. */
  | 'CaptureTimeout'
  /** An older node in the cluster refuses the operation (409); upgrade every node first. */
  | 'ClusterUpgradeRequired'
  /** The key cannot be a file path (400); thrown as `InvalidKeyError`, whose `key`, `reason`, and `part` come from the
   * error's `Context`. */
  | 'InvalidKey'
  /** The name already exists in its folder (409); choose another name, or rename with `replace`. */
  | 'AlreadyExists'
  /** A path goes through a file as if it were a folder (409). */
  | 'NotADirectory'
  /** The path is a folder where a file was expected (409). */
  | 'IsADirectory'
  /** The path is a structured value or a link where a file was expected (409). */
  | 'NotAFile'
  /** A folder cannot move into itself or one of its descendants (409). */
  | 'RenameCycle'
  /** A case-insensitive container already holds a name that differs only in case (409). */
  | 'NameCaseConflict'
  /** A file client holds a conflicting byte-range lock (409); thrown as `LockConflictError` with `holder`. */
  | 'LockConflict'
  /** A file client holds the name open and does not allow the access (409). */
  | 'ShareModeConflict'
  /** The file already has `Files.MaxLinkCount` names (409). */
  | 'TooManyLinks'
  /** The object ID no longer names anything (404); resolve the path again. */
  | 'StaleObject'
  /** The controller's write-back buffer is full (503, with `Retry-After`); thrown as `WriteBufferFullError`. */
  | 'WriteBufferFull';

/** The node's mode: `Durable` (PostgreSQL and extent files) or `Memory` (in memory, not persisted). */
export type ServerMode = 'Durable' | 'Memory';

/** Sort ordering for an enumeration result set. */
export type EnumerationOrder =
  | 'CreatedAscending'
  | 'CreatedDescending'
  | 'KeyAscending'
  | 'KeyDescending';

/**
 * Query parameters for paginated, filtered enumeration.
 *
 * `labels` and `tags` both use AND semantics: every label listed must be present, and every tag key
 * must be present with the given value.
 */
export interface EnumerationQuery {
  /** Maximum results per page; the server clamps this to 1..1000. Default 100. */
  maxResults?: number;
  /** Records to skip. Mutually exclusive with `continuationToken`. */
  skip?: number;
  /** Continuation token from a previous page; valid only with creation ordering. */
  continuationToken?: string | null;
  /** Result ordering. Default `CreatedDescending`. */
  ordering?: EnumerationOrder;
  /** Keep only records whose key or name starts with this prefix. */
  prefix?: string;
  /** Keep only records whose key or name ends with this suffix. */
  suffix?: string;
  /** Keep only records created strictly after this time. */
  createdAfterUtc?: Date;
  /** Keep only records created strictly before this time. */
  createdBeforeUtc?: Date;
  /** Label filter (AND semantics). */
  labels?: string[];
  /** Tag filter (AND semantics). */
  tags?: Record<string, string>;
  /** Compare labels and tags case-insensitively. Default false. */
  caseInsensitive?: boolean;
  /** Restrict a cross-container search to these container names. */
  containers?: string[];
  /** Keep only keys holding these value types. */
  valueTypes?: ValueType[];
}

/** A container: the top-level scope that holds objects. */
export interface Container {
  /** Container identifier. */
  id: string;
  /** Container name. */
  name: string;
  /** Container tags. */
  tags: Record<string, string>;
  /** Number of active objects. */
  objectCount: number;
  /** Total bytes across active objects. */
  totalBytes: number;
  /** Creation time. */
  createdUtc: Date;
  /** Last update time. */
  lastUpdateUtc: Date;
  /**
   * Default time-to-live, in seconds, applied to writes that specify no expiry, or null when objects
   * in the container never expire by default.
   */
  defaultTtlSeconds: number | null;
  /** Versioning state: `Unversioned` (the default), `Enabled`, or `Suspended`. */
  versioningState: VersioningState;
  /** Retention: days after a version becomes noncurrent before it is removed, or null. */
  noncurrentVersionExpirationDays: number | null;
  /** Retention: newest noncurrent versions of each key kept regardless of age, or null. */
  newerNoncurrentVersions: number | null;
  /** Retention: remove a delete marker that is the only version left of its key. */
  expiredObjectDeleteMarkerCleanup: boolean;
  /** Noncurrent versions (not counted in `objectCount`). */
  noncurrentVersionCount: number;
  /** Bytes of noncurrent versions (not counted in `totalBytes`). */
  noncurrentBytes: number;
  /** Delete markers. */
  deleteMarkerCount: number;
  /** Protection policy of its own, or null when it follows the default policy. */
  protectionPolicyId: string | null;
  /** Whether its data may live in RAM alone, where a restart loses it. */
  volatile: boolean;
}

/**
 * A container's versioning state. Once `Enabled`, a container can be `Suspended` but never returned to
 * `Unversioned`.
 */
export type VersioningState = 'Unversioned' | 'Enabled' | 'Suspended';

/**
 * A container's version retention. A null number is not set; `expiredObjectDeleteMarkerCleanup` removes a delete
 * marker that is the only version left of its key.
 */
export interface RetentionSettings {
  /** Days after a version becomes noncurrent before it is removed (1 to 36500), or null. */
  noncurrentVersionExpirationDays: number | null;
  /** Newest noncurrent versions of each key kept regardless of age (1 to 100), or null. */
  newerNoncurrentVersions: number | null;
  /** Remove a delete marker that is the only version left of its key. */
  expiredObjectDeleteMarkerCleanup: boolean;
}

/**
 * A version listing query. Page with the previous page's `nextKeyMarker` and `nextVersionIdMarker`, or use the
 * clients' `versionPages` and `allVersions` helpers.
 */
export interface VersionListQuery {
  /** Keep only keys starting with this prefix. */
  prefix?: string;
  /** Roll keys up to the first delimiter after the prefix into `commonPrefixes`. */
  delimiter?: string;
  /** Start after this key (the previous page's `nextKeyMarker`). */
  keyMarker?: string | null;
  /** With `keyMarker`, start after this version of that key (the previous page's `nextVersionIdMarker`). */
  versionIdMarker?: string | null;
  /** Versions and common prefixes per page, 1 to 1000. The server's default is 1000. */
  maxResults?: number;
}

/** One version or delete marker of a key, from a version listing. */
export interface ObjectVersion {
  /** Object key, or null when it is not valid UTF-8 (its bytes are then in `keyBytes`). */
  key: string | null;
  /** The key's bytes. */
  keyBytes: Uint8Array | null;
  /** The version ID, or `"null"` for the null version. */
  versionId: string;
  /** Whether this is the newest version of its key (a delete marker can be the latest). */
  isLatest: boolean;
  /** Whether this is a delete marker: no content, `sizeBytes` 0. */
  isDeleteMarker: boolean;
  /** Payload size in bytes. */
  sizeBytes: number;
  /** The payload's MD5, or `hex-N` for a multipart object; null for a delete marker. */
  etag: string | null;
  /** Lowercase hex SHA-256 of the payload; null for a delete marker. */
  sha256: string | null;
  /** Content type; null for a delete marker. */
  contentType: string | null;
  /** Value type. */
  valueType: ValueType;
  /** Write sequence of the version (newer is larger). */
  versionSequence: number;
  /** When the version was written. */
  createdUtc: Date;
  /** When it stopped being current, or null. */
  noncurrentSinceUtc: Date | null;
  /** The current version's expiry, or null. */
  expiresUtc: Date | null;
}

/** One page of a version listing, in key order and newest first within a key. */
export interface ObjectVersionPage {
  /** The prefix asked for. */
  prefix: string | null;
  /** The delimiter asked for. */
  delimiter: string | null;
  /** The key marker asked for. */
  keyMarker: string | null;
  /** The version ID marker asked for. */
  versionIdMarker: string | null;
  /** The `keyMarker` of the next page, when truncated. */
  nextKeyMarker: string | null;
  /** The `versionIdMarker` of the next page, when truncated. */
  nextVersionIdMarker: string | null;
  /** The page size used. */
  maxResults: number;
  /** Whether more versions remain. */
  isTruncated: boolean;
  /** Keys rolled up by the delimiter. */
  commonPrefixes: string[];
  /** Versions and delete markers on this page. */
  versions: ObjectVersion[];
}

/**
 * The outcome of a delete. In a versioned container a delete without a version ID creates a delete marker
 * (`deleteMarkerCreated`, with `versionId` the marker's); a delete with one removes that version or marker for good
 * (`isDeleteMarker` when it was a marker). Over REST, `promotedVersionId` is always null (the route reports headers
 * only).
 */
export interface ObjectDeleteResult {
  /** Whether something was deleted. */
  deleted: boolean;
  /** The version the delete created (a marker) or removed; `"null"` in an unversioned container. */
  versionId: string | null;
  /** Whether that version is a delete marker. */
  isDeleteMarker: boolean;
  /** Whether the delete created a delete marker. */
  deleteMarkerCreated: boolean;
  /** The created delete marker's version ID, or null. */
  deleteMarkerVersionId: string | null;
  /** The version promoted to current by removing the latest version, or null. */
  promotedVersionId: string | null;
}

/** The outcome of restoring a version: version `sourceVersionId` was copied to the new current version `versionId`. */
export interface ObjectVersionRestoreResult {
  /** Object key, or null when it is not valid UTF-8. */
  key: string | null;
  /** The key's bytes. */
  keyBytes: Uint8Array | null;
  /** The version that was copied. */
  sourceVersionId: string;
  /** The new current version. */
  versionId: string;
}

/** Version selection for object reads, metadata, existence checks, and deletes. */
export interface ObjectVersionOptions {
  /**
   * A version ID from a listing or a write, or `"null"` for the null version. Omit for the current version (or, on a
   * delete, to leave a delete marker in a versioned container).
   */
  versionId?: string;
}

/**
 * Options for a REST object read: the version, and the conditional request headers the node evaluates as S3
 * `GetObject` does (`docs/REST_API.md`, Conditional reads). WebSocket reads take no conditions.
 */
export interface ObjectReadOptions extends ObjectVersionOptions {
  /** Read only when the object's ETag is one of these (comma-separated; `*` matches any object); otherwise 412. */
  ifMatch?: string;
  /** Read only when the object's ETag is none of these (`*` matches any object); otherwise `notModified`. */
  ifNoneMatch?: string;
  /** Read only when the object was written after this time (whole seconds); otherwise `notModified`. */
  ifModifiedSince?: Date | string;
  /** Read only when the object was not written after this time; otherwise 412. */
  ifUnmodifiedSince?: Date | string;
}

/**
 * The algorithm of an object's stored checksum. Any other string is accepted so a newer server never breaks parsing.
 */
export type ChecksumAlgorithm = 'Crc32' | 'Crc32c' | 'Crc64Nvme' | 'Sha1' | 'Sha256' | (string & {});

/**
 * Whether a stored checksum covers the whole object (`FullObject`) or is a checksum of part checksums (`Composite`,
 * its value ends `-N`). Any other string is accepted.
 */
export type ChecksumType = 'FullObject' | 'Composite' | (string & {});

/**
 * The per-object fields S3 calls `x-amz-meta-*` and the content headers. Strings only: a structured value refuses
 * them (`400`). Each write replaces them; every version keeps its own.
 */
export interface ObjectAttributes {
  /** User metadata, name to value (S3 `x-amz-meta-<name>`). Names are stored lowercase. */
  userMetadata?: Record<string, string>;
  /** The `Content-Disposition` returned on reads. */
  contentDisposition?: string;
  /**
   * The `Content-Encoding` returned on reads. It labels the bytes; PepperX stores them as sent and does not decode
   * them. Note that `fetch` decodes `gzip`, `deflate`, and `br` on REST reads (see the README).
   */
  contentEncoding?: string;
  /** The `Content-Language` returned on reads. */
  contentLanguage?: string;
  /** The `Cache-Control` returned on reads. */
  cacheControl?: string;
  /** The `Expires` header text returned on reads, stored verbatim. Not the object's expiry (`expiresUtc`). */
  expiresHeader?: string;
}

/** Options accepted when creating a container. */
export interface CreateContainerOptions {
  /**
   * Default time-to-live, in seconds, applied to writes that specify no expiry. The server clamps
   * this to 315360000; omit it, or pass 0, for no default.
   */
  defaultTtlSeconds?: number;
  /** Protection policy to use instead of the default one. Durable mode only. */
  protectionPolicyId?: string;
  /** Accept policies whose copies may all be in RAM, where a restart loses them. Default false. Durable mode only. */
  volatile?: boolean;
}

/**
 * Metadata for a stored object. `metadataObject` holds the freeform JSON attached to the object;
 * listings omit it for performance, so read an object's metadata directly to retrieve it.
 */
export interface ObjectMetadata {
  /** Object key, or null when it is not valid UTF-8 (its bytes are then in `keyBytes`). `""` is the empty key. */
  key: string | null;
  /** The key's bytes: from `KeyBase64` for a non-text key, otherwise the UTF-8 of `key`. */
  keyBytes: Uint8Array | null;
  /** Backing extent identifier. */
  extentId: string;
  /** Owning container identifier. */
  containerId: string;
  /** Owning container name, when resolved. */
  containerName: string | null;
  /** Payload size in bytes. */
  sizeBytes: number;
  /** Lowercase hex SHA-256 of the payload. */
  sha256: string;
  /** Content type, when set. */
  contentType: string | null;
  /** Labels attached to the object. */
  labels: string[];
  /** Tags attached to the object. */
  tags: Record<string, string>;
  /** Freeform JSON metadata, when present and requested. */
  metadataObject: unknown;
  /** Whether the object carries a metadata object. */
  hasMetadataObject: boolean;
  /** Creation time. */
  createdUtc: Date;
  /**
   * Absolute UTC expiry, or null when the object never expires. Present on metadata reads and on
   * enumeration and search results.
   */
  expiresUtc: Date | null;
  /** Value type the key holds. */
  valueType: ValueType;
  /** Value version, usable as a transaction `watch` version. */
  version: number;
  /** Member count of a structured value (0 for strings). */
  memberCount: number;
  /** Member byte total of a structured value (0 for strings). */
  memberBytes: number;
  /** Encoding hint, for example `geo` or `hyperloglog`, or null. */
  encodingHint: string | null;
  /** Lowercase hex MD5 of the payload, when computed. */
  md5: string | null;
  /** ETag, when reported. */
  etag: string | null;
  /** Version ID, or `"null"` for the null version. */
  versionId: string;
  /** Whether this is a delete marker (only when read by version ID). */
  isDeleteMarker: boolean;
  /** Whether this is the newest version of its key. */
  isLatest: boolean;
  /** Write sequence of the version (newer is larger). */
  versionSequence: number;
  /** When the version stopped being current, or null. */
  noncurrentSinceUtc: Date | null;
  /** User metadata, name (lowercase) to value; empty when none. Carried exactly, non-ASCII values too. */
  userMetadata: Record<string, string>;
  /** Stored `Content-Disposition`, or null. */
  contentDisposition: string | null;
  /** Stored `Content-Encoding`, or null. */
  contentEncoding: string | null;
  /** Stored `Content-Language`, or null. */
  contentLanguage: string | null;
  /** Stored `Cache-Control`, or null. */
  cacheControl: string | null;
  /** Stored `Expires` header text, or null. Not the object's expiry (`expiresUtc`). */
  expiresHeader: string | null;
  /** Algorithm of the stored checksum, or null when the object has none (a structured value). */
  checksumAlgorithm: ChecksumAlgorithm | null;
  /** The stored checksum, base64; a composite one ends `-N`. */
  checksumValue: string | null;
  /** Whether the checksum covers the whole object or its parts. */
  checksumType: ChecksumType | null;
  /** Number of parts of an S3 multipart object, or null for anything else. */
  partCount: number | null;
  /** The object's file attributes, or null for a structured value, a delete marker, or a server that does not report them. */
  fileAttributes: FileAttributes | null;
}

/**
 * An object's file attributes: identity, permission bits, owner, group, timestamps, change counter, and Windows
 * attributes. They belong to the object, not to one version.
 */
export interface FileAttributes {
  /** Object ID. */
  objectId: number;
  /** What the object is: `File` for every object today. */
  kind: string;
  /** Permission bits as four octal digits, for example `0644`. */
  mode: string;
  /** Owner, 0 to 4294967294. */
  uid: number;
  /** Group, 0 to 4294967294. */
  gid: number;
  /** Hard link count. */
  linkCount: number;
  /** Last access time. */
  accessedUtc: Date | null;
  /** Last content change time. */
  modifiedUtc: Date | null;
  /** Last attribute or content change time. */
  changedUtc: Date | null;
  /** Creation time of the object, kept across overwrites. */
  birthUtc: Date | null;
  /** The object's change counter, which every change raises. */
  changeCounter: number;
  /** Windows attributes by name: `ReadOnly`, `Hidden`, `System`, `Archive`, `Temporary`, `Offline`, `NotContentIndexed`. */
  dosAttributes: string[];
}

/** File attributes to change. A field left out keeps its value; the other attributes are read-only. */
export interface FileAttributesUpdate {
  /** Permission bits in octal, for example `0640`. */
  mode?: string;
  /** Owner, 0 to 4294967294. */
  uid?: number;
  /** Group, 0 to 4294967294. */
  gid?: number;
  /** Last access time (a `Date` or an ISO 8601 string). */
  accessedUtc?: Date | string;
  /** Last content change time (a `Date` or an ISO 8601 string). */
  modifiedUtc?: Date | string;
  /** Windows attributes by name; an empty array clears them. */
  dosAttributes?: string[];
}

/** The result of writing (creating or replacing) an object. */
export interface ObjectWriteResult {
  /** Identifier of the extent that now backs the key. */
  extentId: string;
  /** Object key, or null when it is not valid UTF-8 (its bytes are then in `keyBytes`). `""` is the empty key. */
  key: string | null;
  /** The key's bytes: from `KeyBase64` for a non-text key, otherwise the UTF-8 of `key`. */
  keyBytes: Uint8Array | null;
  /** Owning container identifier. */
  containerId: string;
  /** Payload size in bytes. */
  sizeBytes: number;
  /** Lowercase hex SHA-256 of the payload. */
  sha256: string;
  /** Content type, when set. */
  contentType: string | null;
  /** Whether the write replaced an existing object. */
  replaced: boolean;
  /** Absolute UTC expiry assigned to the object, or null when it never expires. */
  expiresUtc: Date | null;
  /** Value type now stored at the key. */
  valueType: ValueType;
  /** Value version after the write. */
  version: number;
  /** Member count of a structured value (0 for strings). */
  memberCount: number;
  /** True when an empty structured value deleted the key instead of storing it. */
  deleted: boolean;
  /** Lowercase hex MD5 of the payload, when computed. */
  md5: string | null;
  /** The version the write created, or `"null"` for a null version (an unversioned or suspended container). */
  versionId: string;
  /** The object's file attributes after the write, or null for a structured value or an older server. */
  fileAttributes: FileAttributes | null;
}

/** An object's payload plus the identifying headers the server returned. */
export interface ObjectReadResult {
  /** Payload bytes. */
  data: Uint8Array;
  /** Content type reported by the server. */
  contentType: string | null;
  /** Identifier of the extent that served the read. */
  extentId: string | null;
  /** Lowercase hex SHA-256 of the payload. */
  sha256: string | null;
  /** Whether the object carries a freeform metadata object. */
  hasMetadataObject: boolean;
  /** Absolute UTC expiry, or null when the object never expires. */
  expiresUtc: Date | null;
  /** Value type, from `x-pepperx-value-type`. */
  valueType: ValueType;
  /** Value version, from `x-pepperx-version`. */
  version: number;
  /** Member count, from `x-pepperx-member-count` (0 for strings). */
  memberCount: number;
  /** Version ID of the version read, from `x-pepperx-version-id`, or null when not reported. */
  versionId: string | null;
  /**
   * The object's ETag, quoted (the value S3 reports: the content MD5 of a string written whole, the multipart ETag, the
   * change-counter tag of content written in place, or the MD5 of a structured value's rendered envelope). REST reads
   * send it as a header; WebSocket reads of a string return it in the result, and the client quotes it.
   */
  etag?: string | null;
  /**
   * The string's file attributes (object ID, mode, owner, group, link count, times, change counter), as a WebSocket read
   * returns them; null for a structured value and absent on REST reads (read them with `readObjectMetadata`).
   */
  fileAttributes?: FileAttributes | null;
  /** The time of the object's last write, from REST's `Last-Modified` (whole seconds), or null when not reported. */
  lastModifiedUtc?: Date | null;
  /**
   * True when a conditional REST read answered `304 Not Modified`: `data` is empty and only `etag`,
   * `lastModifiedUtc`, and `versionId` are filled. False for every other read.
   */
  notModified: boolean;
  /**
   * User metadata, name (lowercase) to value; empty when none. Over REST it comes from the `x-pepperx-user-*` headers,
   * where the server sends a non-ASCII value RFC 2047 encoded and the client decodes it, so it is exact.
   */
  userMetadata: Record<string, string>;
  /** Stored `Content-Disposition`, or null. */
  contentDisposition: string | null;
  /** Stored `Content-Encoding`, or null. */
  contentEncoding: string | null;
  /** Stored `Content-Language`, or null. */
  contentLanguage: string | null;
  /** Stored `Cache-Control`, or null. */
  cacheControl: string | null;
  /** Stored `Expires` header text, kept as the raw string, or null. Not the object's expiry (`expiresUtc`). */
  expiresHeader: string | null;
}

/** Metadata to attach when writing an object. */
export interface WriteObjectOptions extends ObjectAttributes {
  /** Content type of the payload. */
  contentType?: string;
  /** Labels to attach. */
  labels?: string[];
  /** Tags to attach. */
  tags?: Record<string, string>;
  /** Freeform JSON metadata to attach. */
  metadataObject?: unknown;
  /** Fail instead of overwriting when the key exists. Default false. */
  noOverwrite?: boolean;
  /**
   * Expire the object this many seconds after the write. Set at most one of `ttlSeconds`,
   * `expiresUtc`, and `noExpiry`; the server rejects more than one with a `BadRequest`.
   */
  ttlSeconds?: number;
  /** Expire the object at this absolute time, which must be in the future. */
  expiresUtc?: Date | string;
  /** Never expire the object, overriding the container's default time-to-live. */
  noExpiry?: boolean;
  /**
   * REST only. Write only when the key's current value has one of these ETags (comma-separated, quoted or not; `*`
   * matches any current value): compare and swap. A mismatch throws {@link PreconditionFailedError} (412), a key with
   * no current value a `NotFound` {@link PepperXError} (404), and a lost race {@link ConditionalWriteConflictError}
   * (409). Not with `noOverwrite`.
   */
  ifMatch?: string;
  /**
   * REST only. `*` writes only when the key has no current value (create only; otherwise
   * {@link PreconditionFailedError}). Any other value is refused locally, since the server accepts only `*`. Not with
   * `noOverwrite`.
   */
  ifNoneMatch?: string;
}

/** Metadata changes to apply to an existing object; the payload is preserved. */
export interface UpdateMetadataOptions {
  /** New label set, or omit to leave labels unchanged. */
  labels?: string[];
  /** New tag set, or omit to leave tags unchanged. */
  tags?: Record<string, string>;
  /** New metadata object, or omit to leave it unchanged. */
  metadataObject?: unknown;
  /** Remove the metadata object. Default false. */
  clearObject?: boolean;
  /** Update this version instead of the current one; a noncurrent version takes labels and tags only. */
  versionId?: string;
  /**
   * File attributes to change, in place: the ETag and version ID stay the same. Not allowed with `versionId`.
   */
  fileAttributes?: FileAttributesUpdate;
}

/** A page of enumeration results. */
export interface EnumerationResult<T> {
  /** Whether the enumeration succeeded. */
  success: boolean;
  /** Maximum records requested per page. */
  maxResults: number;
  /** Continuation token for the next page, when more remain. */
  continuationToken: string | null;
  /** Whether this page is the last. */
  endOfResults: boolean;
  /** Total records matching the query. */
  totalRecords: number;
  /** Records not yet returned. */
  recordsRemaining: number;
  /** Records in this page. */
  objects: T[];
}

/** Per-container rollup within a statistics response. */
export interface ContainerStatistics {
  /** Container identifier. */
  id: string;
  /** Container name. */
  name: string;
  /** Number of active objects. */
  objectCount: number;
  /** Total bytes across active objects. */
  totalBytes: number;
  /** Noncurrent versions. */
  noncurrentVersionCount: number;
  /** Bytes of noncurrent versions. */
  noncurrentBytes: number;
  /** Delete markers. */
  deleteMarkerCount: number;
}

/** A cluster node and its liveness. */
export interface Node {
  /** Node identifier. */
  id: string;
  /** Host name reported by the node. */
  hostname: string | null;
  /** Seconds since the node's last heartbeat. */
  heartbeatAgeSeconds: number;
  /** Whether the node is considered alive. */
  isAlive: boolean;
}

/** Aggregate statistics across containers, storage, database, and cluster nodes. */
export interface Statistics {
  /** Total containers. */
  containerCount: number;
  /** Total active objects. */
  objectCount: number;
  /** Total bytes stored. */
  totalBytes: number;
  /** Per-container rollups. */
  containers: ContainerStatistics[];
  /** Bytes that clients can store in all, after copies or parity. */
  storageTotalBytes: number;
  /** Bytes that clients can still store, after copies or parity. */
  storageFreeBytes: number;
  /** Capacity of all volumes in bytes, before copies or parity are paid for. */
  storageRawTotalBytes: number;
  /** Free bytes on all volumes, before copies or parity are paid for. */
  storageRawFreeBytes: number;
  /** Approximate metadata database size in bytes. */
  databaseSizeBytes: number;
  /** Cluster nodes. */
  nodes: Node[];
  /** Server mode. */
  mode: ServerMode;
  /** Memory section on a Memory-mode node; null in Durable mode. */
  memory: MemoryStatistics | null;
  /** Backup and extent-reference statistics. */
  backups: BackupStatistics | null;
  /** Keys by value type name across the node, for example `Hash`. */
  keysByType: Record<string, number>;
  /** Structured-value snapshot counters; `applicable` is false in Memory mode. Null before v0.2.0. */
  snapshots: SnapshotStatistics | null;
  /** Container snapshot and clone counters; `applicable` is false when snapshots are turned off. Null before v0.6.0. */
  containerSnapshots: ContainerSnapshotStatistics | null;
}

/** Container snapshot and clone counters. */
export interface ContainerSnapshotStatistics {
  /** False when snapshots are turned off (`Snapshots.Enabled` false). Snapshots work in Durable and Memory modes. */
  applicable: boolean;
  /** Snapshots on the node. */
  snapshotCount: number;
  /** Snapshots that are ready. */
  readySnapshots: number;
  /** Bytes only snapshots hold. */
  exclusiveBytes: number;
  /** Extents snapshots reference. */
  referencedExtents: number;
  /** Clones still copying. */
  clonesCopying: number;
  /** Enabled snapshot schedules. */
  enabledSchedules: number;
}

/** Structured-value snapshot counters. Durable mode only; a Memory node reports `applicable` false. */
export interface SnapshotStatistics {
  /** False in Memory mode, where no snapshots are written. */
  applicable: boolean;
  /** Seconds a changed structured value waits before its snapshot is written. */
  delaySeconds: number;
  /** Structured values changed since their last snapshot. */
  dirty: number;
  /** Age in seconds of the oldest unsnapshotted change. */
  lagSeconds: number;
  /** Largest lag observed since start, in seconds. */
  maxLagSeconds: number;
  /** Structured values whose snapshot is older than their current version. */
  stale: number;
  /** Snapshots written since start. */
  written: number;
  /** Snapshot passes skipped because nothing changed. */
  skipped: number;
  /** Snapshots abandoned because a newer version arrived while writing. */
  superseded: number;
  /** Snapshot writes that failed. */
  failed: number;
}

/** Memory used by one container on a Memory-mode node. */
export interface MemoryContainerUsage {
  /** Container name. */
  name: string;
  /** RESP database index mapped to the container, or null. */
  respDatabaseIndex: number | null;
  /** Keys in the container. */
  keys: number;
  /** Bytes the container's keys account for. */
  accountedBytes: number;
  /** Keys by value type name. */
  keysByType: Record<string, number>;
}

/** Health details. */
export interface HealthInfo {
  /** `Healthy` when the node is serving. */
  status: string;
  /** Product name. */
  product: string;
  /** Server version. */
  version: string;
  /** Server mode. */
  mode: ServerMode;
}

/**
 * Memory-mode accounting and counters. A Durable node answers `GET /v1.0/admin/memory` with
 * `applicable` false and zero counters: Durable mode has no memory limit.
 */
export interface MemoryStatistics {
  /** False on a Durable node, where the report does not apply. */
  applicable: boolean;
  /** The node's mode as the server reports it (`Memory` or `Durable`), or null when absent. */
  mode: string | null;
  /** Memory limit in bytes. */
  maxMemoryBytes: number;
  /** Accounted bytes in use. */
  usedBytes: number;
  /** Bytes held by entries. */
  entryBytes: number;
  /** Bytes staged by in-flight writes. */
  stagedBytes: number;
  /** Process resident set size in bytes. */
  usedMemoryRssBytes: number;
  /** Accounted bytes per value type. */
  bytesByType: Record<string, number>;
  /** Eviction policy, for example `noeviction` or `allkeys-lru`. */
  evictionPolicy: string;
  /** Keys sampled per eviction decision. */
  evictionSampleSize: number;
  /** Largest single value in bytes. */
  maxObjectBytes: number;
  /** Milliseconds between active expiry passes. */
  activeExpiryIntervalMs: number;
  /** Keys sampled per active expiry pass. */
  activeExpirySampleSize: number;
  /** Lock stripes. */
  lockStripes: number;
  /** Keys per value type. */
  keysByType: Record<string, number>;
  /** Memory used per container (on the memory route; empty inside statistics). */
  containers: MemoryContainerUsage[];
  /** Entries in the request history ring. */
  requestHistoryEntries: number;
  /** Capacity of the request history ring. */
  requestHistoryCapacity: number;
  /** Eviction passes run since start. */
  evictionPasses: number;
  /** Active expiry passes run since start. */
  activeExpiryPasses: number;
  /** Keys held. */
  keys: number;
  /** Keys with an expiry. */
  expiringKeys: number;
  /** Keys evicted. */
  evictedKeys: number;
  /** Bytes evicted. */
  evictedBytes: number;
  /** Keys expired. */
  expiredKeys: number;
  /** Hash fields expired. */
  expiredFields: number;
  /** Writes refused because memory was full. */
  oomRejections: number;
  /** Reads that found their key. */
  keyspaceHits: number;
  /** Reads that did not. */
  keyspaceMisses: number;
}

/** Backup and extent-reference statistics. */
export interface BackupStatistics {
  /** False in Memory mode, where backups are not available. */
  applicable: boolean;
  /** Backups recorded. */
  backupCount: number;
  /** Completed backups. */
  completedBackups: number;
  /** Time of the last backup, or null. */
  lastBackupUtc: Date | null;
  /** Extents referenced by backups. */
  referencedExtents: number;
  /** Extents kept only for backups. */
  retainedExtents: number;
  /** Bytes kept only for backups. */
  retainedBytes: number;
  /** Extent writes still pending. */
  pendingExtents: number;
  /** Structured-value snapshot extents. */
  snapshotExtents: number;
  /** Files with no database row (reported, never deleted). */
  unreferencedFiles: number;
  /** Bytes in unreferenced files. */
  unreferencedBytes: number;
}

/** One key in a top-keys report. */
export interface TopKeyEntry {
  /** Container name. */
  containerName: string;
  /** Object key, or null when it is not valid UTF-8 (its bytes are then in `keyBytes`). `""` is the empty key. */
  key: string | null;
  /** The key's bytes: from `KeyBase64` for a non-text key, otherwise the UTF-8 of `key`. */
  keyBytes: Uint8Array | null;
  /** Value type. */
  valueType: ValueType;
  /** Accounted bytes. */
  bytes: number;
  /** Member count. */
  memberCount: number;
  /** When the key expires, or null when it has no expiry. */
  expiresUtc: Date | null;
  /** Seconds since the key was last read or written. */
  idleSeconds: number;
}

/**
 * The largest keys on a Memory-mode node. A Durable node answers with `applicable` false and no
 * keys.
 */
export interface TopKeysResponse {
  /** False on a Durable node, where the report does not apply. */
  applicable: boolean;
  /** The node's mode as the server reports it (`Memory` or `Durable`), or null when absent. */
  mode: string | null;
  /** Keys the server scanned to build the report. */
  keysScanned: number;
  /** Keys, largest first. */
  keys: TopKeyEntry[];
}

/** Backup state. */
export type BackupState = 'Creating' | 'Completed' | 'Failed';

/** A backup: a point-in-time reference to the extents of a container or the whole node. */
export interface Backup {
  /** Backup identifier. */
  id: string;
  /** Name. */
  name: string;
  /** `Container` or `Node`. */
  scope: string;
  /** Backed-up container identifier, or null for a node backup. */
  containerId: string | null;
  /** Backed-up container name, or null for a node backup. */
  containerName: string | null;
  /** State. */
  state: BackupState;
  /** Node that took the backup. */
  nodeId: string | null;
  /** Start time. */
  createdUtc: Date;
  /** Completion time, or null. */
  completedUtc: Date | null;
  /** Retention expiry, or null. */
  expiresUtc: Date | null;
  /** Objects captured. */
  objectCount: number;
  /** Bytes captured. */
  totalBytes: number;
  /** Extents referenced. */
  extentCount: number;
  /** Objects planned. */
  plannedObjects: number;
  /** Objects processed. */
  processedObjects: number;
  /** Progress, 0 to 100. */
  progress: number;
  /** Metadata export location, or null. */
  exportLocation: string | null;
  /** Failure text, or null. */
  error: string | null;
  /** Last update time. */
  lastUpdateUtc: Date;
}

/** A backup request. Omit `container` to back up the whole node. */
export interface BackupCreateRequest {
  /** Name. */
  name?: string;
  /** Container to back up. */
  container?: string;
  /** Days to keep the backup. */
  retentionDays?: number;
  /** Include noncurrent versions and delete markers of versioned containers. Default false. */
  includeVersions?: boolean;
}

/** Options for restoring a backup. */
export interface BackupRestoreRequest {
  /** Restore into this container (created when missing) instead of the original. */
  targetContainer?: string;
  /** From a node backup, restore only this container. */
  sourceContainer?: string;
  /** Delete the target's objects first. */
  clearTarget?: boolean;
}

/** The outcome of a restore. */
export interface BackupRestoreResult {
  /** Backup identifier. */
  backupId: string;
  /** Objects restored. */
  objectsRestored: number;
  /** Structured values restored. */
  structuredRestored: number;
  /** Objects skipped because they had expired. */
  expiredSkipped: number;
  /** Objects that failed. */
  failed: number;
  /** Bytes restored. */
  bytesRestored: number;
  /** Whether the backup was registered from its export. */
  registered: boolean;
  /** Containers restored into. */
  containers: string[];
  /** Warnings. */
  warnings: string[];
  /** Duration in milliseconds. */
  durationMs: number;
}

/**
 * Condition under which an expiry update applies. An object with no expiry counts as expiring at
 * infinity, so `IfGreater` never applies to it and `IfLess` always does.
 */
export type ExpiryCondition =
  | 'Always'
  | 'IfNoExpiry'
  | 'IfHasExpiry'
  | 'IfGreater'
  | 'IfLess';

/**
 * An expiry change to apply to an existing object. Set `ttlSeconds` or `expiresUtc`, not both; set
 * neither to clear the expiry so the object never expires. A `ttlSeconds` of zero or less, or an
 * `expiresUtc` in the past, expires the object immediately.
 */
export interface UpdateExpiryOptions {
  /** Expire the object this many seconds from now. */
  ttlSeconds?: number;
  /** Expire the object at this absolute time. */
  expiresUtc?: Date | string;
  /** Condition under which the change applies. Default `Always`. */
  condition?: ExpiryCondition;
}

/** The result of an expiry update. */
export interface ObjectExpiryResult {
  /** Owning container name. */
  containerName: string;
  /** Object key, or null when it is not valid UTF-8 (its bytes are then in `keyBytes`). `""` is the empty key. */
  key: string | null;
  /** The key's bytes: from `KeyBase64` for a non-text key, otherwise the UTF-8 of `key`. */
  keyBytes: Uint8Array | null;
  /** Identifier of the extent that backs the key. */
  extentId: string;
  /** Whether the change was applied; false when the condition was not met. */
  applied: boolean;
  /** Expiry before the update, or null when the object had none. */
  previousExpiresUtc: Date | null;
  /** Expiry after the update, or null when the object now never expires. */
  expiresUtc: Date | null;
}

/**
 * Kind of change an {@link ObjectEvent} describes. The snapshot and clone events carry `snapshotId`, and `reason`
 * holds the snapshot's name; on a clone event the container fields name the clone (the new container).
 *
 * - `SnapshotCreated`: A snapshot became ready; `sizeBytes` is its total bytes.
 * - `SnapshotDeleted`: A snapshot was deleted.
 * - `SnapshotRolledBack`: The container was rolled back to a snapshot.
 * - `CloneCreated`: A clone was created and started copying.
 * - `CloneReady`: A clone finished copying; `sizeBytes` is the bytes copied.
 * - `CloneFailed`: A clone's copy failed, leaving a partial container to delete; `sizeBytes` is the bytes copied.
 * - `Renamed`: A name moved to another path in its container (a file, link, structured value, or a folder with
 *   everything under it). `key` is the new key and `previousKey` the old one; a folder's keys end in `/`. One event for
 *   a folder, not one for each name under it. A rename that replaced a target also publishes `Deleted` for the target.
 *
 * An event type this SDK does not know arrives as its string, never dropped.
 */
export type ObjectEventType =
  | 'Written'
  | 'MetadataUpdated'
  | 'Deleted'
  | 'ExpiryChanged'
  | 'Expired'
  | 'Modified'
  | 'SnapshotCreated'
  | 'SnapshotDeleted'
  | 'SnapshotRolledBack'
  | 'CloneCreated'
  | 'CloneReady'
  | 'CloneFailed'
  | 'Renamed'
  | (string & {});

/** A change to an object, delivered to WebSocket subscribers. */
export interface ObjectEvent {
  /** Event identifier. */
  eventId: string;
  /** Kind of change. */
  eventType: ObjectEventType;
  /** Owning container identifier. */
  containerId: string;
  /** Owning container name. */
  containerName: string;
  /** Object key, or null when it is not valid UTF-8 (its bytes are then in `keyBytes`). `""` is the empty key. */
  key: string | null;
  /** The key's bytes: from `KeyBase64` for a non-text key, otherwise the UTF-8 of `key`. */
  keyBytes: Uint8Array | null;
  /** Backing extent identifier, when applicable. */
  extentId: string | null;
  /** The object's ID, which the filesystem API uses and which stays the same when the object is renamed. Null when it is not known. */
  objectId: number | null;
  /** Payload size in bytes, when applicable. */
  sizeBytes: number | null;
  /** Absolute UTC expiry after the change, or null when the object never expires. */
  expiresUtc: Date | null;
  /** Identifier of the node that produced the event. */
  nodeId: string;
  /** Time the event occurred. */
  timestampUtc: Date;
  /** Value type at the key, when reported. */
  valueType: ValueType | null;
  /** Command that changed a structured value (`Modified` events), for example `hset`. */
  command: string | null;
  /** Value version after the change, when reported. */
  version: number | null;
  /** Extra detail, or null: `Evicted` for a Memory-mode eviction, `FolderKept` when a folder that existed only through its files
   * got a key of its own, or the snapshot's name on a snapshot or clone event. */
  reason: string | null;
  /**
   * The snapshot identifier (`snp_...`) on a snapshot or clone event, otherwise null. On a clone event it is the
   * snapshot copied. `key` also holds it, for older clients.
   */
  snapshotId: string | null;
  /**
   * On a `Renamed` event, the key the name had before the rename (a folder's ends in `/`), or null when it is not valid
   * UTF-8 (its bytes are then in `previousKeyBytes`). Null on every other event.
   */
  previousKey: string | null;
  /** The previous key's bytes on a `Renamed` event: from `PreviousKeyBase64` for a non-text key, otherwise the UTF-8 of `previousKey`. */
  previousKeyBytes: Uint8Array | null;
}

/** Selects which events a subscription receives. Every field is optional; omitted fields match all. */
export interface ObjectEventFilter {
  /** Keep only events in these container names. */
  containers?: string[];
  /** Keep only events whose key starts with this prefix. */
  keyPrefix?: string;
  /** Keep only these event types. */
  eventTypes?: ObjectEventType[];
  /** Keep only events for these value types (pending M14-02; older servers ignore it). */
  valueTypes?: ValueType[];
}

/** An event pushed to a subscription. */
export interface ObjectNotification {
  /** Identifier of the subscription the event matched. */
  subscriptionId: string;
  /** The event. */
  event: ObjectEvent;
}

/**
 * Pushed when a subscriber fell behind and the server dropped events for it. Delivery is
 * at-most-once with no replay, so resynchronize (for example by re-listing) after receiving one.
 */
export interface OverflowNotification {
  /** Identifier of the subscription that dropped events. */
  subscriptionId: string;
  /** Number of events dropped. */
  droppedEvents: number;
}

/**
 * A live change to a Memory-mode node's limit, eviction policy, or sampling (`PUT /v1.0/admin/memory`
 * or the WebSocket `MemoryUpdate` operation). Only the fields that are set are sent. A Durable node
 * refuses it with `NotSupportedInMode`.
 */
export interface MemoryUpdateRequest {
  /** Memory limit in bytes: 0 (75% of available memory) or 16 MiB to 1 TiB. */
  maxMemoryBytes?: number;
  /** Eviction policy, for example `allkeys-lru`. */
  evictionPolicy?: string;
  /** Keys sampled per eviction decision, 1 to 64. */
  evictionSampleSize?: number;
  /** Milliseconds between active expiry passes, 10 to 10000. */
  activeExpiryIntervalMs?: number;
  /** Keys sampled per active expiry pass, 1 to 1000. */
  activeExpirySampleSize?: number;
}

/** One protocol listener in the settings response. */
export interface ProtocolSettings {
  /** `REST`, `S3`, `RESP`, `WebSockets`, or `MCP`. */
  name: string;
  /** Whether the listener is enabled. */
  enabled: boolean;
  /** Whether the controller started with the listener; it differs from `enabled` until a restart. Absent from a server that does not report it. */
  running?: boolean;
  /** Hostname the listener binds to. */
  hostname: string;
  /** Port the listener binds to. */
  port: number;
  /** Port clients connect to, for example a container's published port. Absent from a server that does not report it. */
  publicPort?: number;
  /** URL scheme, for example `http` or `redis`. */
  scheme: string;
}

/** The `Memory` block of the settings response. */
export interface MemorySettings {
  /** Memory limit in bytes; 0 means 75% of available memory. */
  maxMemoryBytes: number;
  /** Eviction policy. */
  evictionPolicy: string;
  /** Keys sampled per eviction decision. */
  evictionSampleSize: number;
  /** Largest single value in bytes. */
  maxObjectBytes: number;
  /** Milliseconds between active expiry passes. */
  activeExpiryIntervalMs: number;
  /** Keys sampled per active expiry pass. */
  activeExpirySampleSize: number;
  /** Lock stripes (next start). */
  lockStripes: number;
}

/** The `StructuredValues` block of the settings response. */
export interface StructuredValueSettings {
  /** Seconds a changed structured value waits before its Durable snapshot is written. */
  structuredSnapshotDelaySeconds: number;
  /** Largest envelope write in bytes. */
  maxStructuredWriteBytes: number;
  /** Most members rendered in one envelope read. */
  maxRenderMembers: number;
  /** Largest JSON document in bytes. */
  maxJsonDocumentBytes: number;
  /** Vector sets at or below this size are searched exactly. */
  vectorExactScanThreshold: number;
}

/** The `RespDataTypes` block of the settings response. */
export interface RespDataTypeSettings {
  /** Keyspace notification flags, as in Redis `notify-keyspace-events`; empty means off. */
  notifyKeyspaceEvents: string;
  /** Most commands queued in one MULTI transaction. */
  maxTransactionCommands: number;
  /** Most pub/sub subscriptions per connection. */
  maxSubscriptionsPerConnection: number;
  /** Pub/sub output buffer per connection in bytes. */
  pubSubOutputBufferBytes: number;
  /** Entries per stream node; 0 means no limit. */
  streamNodeMaxEntries: number;
}

/** The `Scripting` block of the settings response: whether Lua scripts and functions run, where, and their limits. */
export interface ScriptingSettings {
  /** Whether the node runs scripts and functions at all (next start). */
  enabled: boolean;
  /** Milliseconds after which other clients get `BUSY` while a script runs, as Redis `busy-reply-threshold`; 0 never. */
  busyReplyThresholdMs: number;
  /** Longest run of one script in milliseconds; 0 means no limit. */
  maxDurationMs: number;
  /** Memory one script may use in bytes. */
  maxMemoryBytes: number;
  /** Memory all running scripts may use together in bytes (next start). */
  maxTotalMemoryBytes: number;
  /** Scripts that run at the same time; 0 means the processor count. */
  maxConcurrent: number;
  /** Commands one script may call. */
  maxCommandsPerScript: number;
  /** Largest script source in bytes. */
  maxScriptBytes: number;
  /** Deepest nesting of a script's reply. */
  maxReplyDepth: number;
  /** Scripts kept per container group for `EVALSHA`. */
  maxCachedScripts: number;
  /** Memory for compiled scripts and libraries in bytes. */
  maxCacheBytes: number;
  /** Whether scripts run over REST and WebSockets. */
  allowOnCommandInterface: boolean;
  /** Whether scripts run over MCP. */
  allowOnMcp: boolean;
  sharedPathEnabled: boolean;
  /** Directory of function libraries a Memory-mode node loads at start; empty for none. Read-only here. */
  functionDirectory: string;
}

/** The `Distributed` block of the settings: how the controller that answered stores data on storage nodes. */
export interface DistributedStorageSettings {
  /** Host names of the separate storage nodes; empty when the controller runs a storage node itself. */
  seeds: string[];
  /** Whether a cluster key is set. The key itself is not shown. */
  clusterKeySet: boolean;
  /** File with certificates trusted in addition to those of the system, or null. */
  caCertificateFile: string | null;
  /** Milliseconds that writing a shard may take without progress. */
  writeTimeoutMs: number;
  /** Milliseconds before a slow read of a shard is tried on another storage node as well; 0 for never. */
  hedgeAfterMs: number;
  /** Seconds between two checks of every storage node. */
  storageNodeHealthIntervalSeconds: number;
  /** Seconds without an answer until a storage node is Suspect. */
  storageNodeSuspectAfterSeconds: number;
  /** Seconds without an answer until a storage node is Down; more than StorageNodeSuspectAfterSeconds. */
  storageNodeDownAfterSeconds: number;
  /** Seconds a storage node must be Down before its data is rebuilt elsewhere. */
  repairDelaySeconds: number;
  /** Extents that this controller repairs or moves at once. */
  repairConcurrency: number;
  /** Bytes per second that this controller reads for repair and moves. */
  repairBytesPerSecond: number;
  /** Seconds a file without a record must be known before it is reported. */
  orphanGraceSeconds: number;
  /** Percentage points that the fill of a volume may differ from the mean after a rebalance. */
  rebalanceTolerancePercent: number;
  /** Errors of a volume in an hour before it is drained. */
  volumeErrorLimit: number;
  /** Whether this controller deletes, repairs, drains, and rebalances. */
  runBackgroundJobs: boolean;
  /** Hours between two checks of all stored bytes of the in-process storage node. */
  scrubIntervalHours: number;
  /** Bytes per second that the in-process storage node reads for that check. */
  scrubBytesPerSecond: number;
  /** Folders of the in-process storage node. */
  inProcessVolumes: string[];
}

/**
 * Node settings from `GET` and `PUT /v1.0/admin/settings`. `mode` is the mode in the settings file,
 * which applies at the next start. After an update, `appliedLive` names the settings that took effect
 * at once (by settings-file path, for example `Storage.Memory.EvictionPolicy`), `restartRequired` the
 * ones that wait for the next start, and `warnings` carries only mode-switch data-loss notices.
 */
export interface ServerSettings {
  /** Protocol listeners. */
  protocols: ProtocolSettings[];
  /** Storage driver, `Disk` or `Memory`. */
  storageDriver: string;
  /** Extent directory for the disk driver, or null. */
  storageDirectory: string | null;
  /** Whether reads verify extent checksums. */
  verifyChecksumOnRead: boolean;
  /** Metadata database type, `Postgresql` or `Memory`. */
  databaseType: string;
  /** Database hostname. */
  databaseHostname: string;
  /** Database port. */
  databasePort: number;
  /** Database name. */
  databaseName: string;
  /** This node's identifier. */
  nodeId: string;
  /** `Cluster` or `Local`. */
  deleteCoordinationMode: string;
  /** Whether request history is recorded. */
  requestHistoryEnabled: boolean;
  /** Days request history is kept. */
  requestHistoryRetentionDays: number;
  /** Most request-body bytes captured per entry. */
  requestHistoryMaxRequestBodyBytes: number;
  /** Most response-body bytes captured per entry. */
  requestHistoryMaxResponseBodyBytes: number;
  /** Request history ring size in Memory mode. */
  requestHistoryMemoryMaxEntries: number;
  /** Minimum log severity. */
  logMinimumSeverity: string;
  /** Mode in the settings file (applies at the next start). */
  mode: ServerMode;
  /** Memory-mode storage settings. */
  memory: MemorySettings;
  /** Structured-value limits and timing. */
  structuredValues: StructuredValueSettings;
  /** RESP settings that concern data types. */
  respDataTypes: RespDataTypeSettings;
  /** Lua scripts and functions. */
  scripting: ScriptingSettings;
  /** How data is stored on storage nodes. */
  distributed: DistributedStorageSettings;
  /** Analytics recording, retention, bounds, and privacy (the `Analytics` block). */
  analytics: AnalyticsSettings;
  /** The SMB listener (the `Smb` block), without the account key. Its protocol entry is `SMB` with scheme `smb`. */
  smb: SmbSettings;
  /** The NFS listeners (the `Nfs` block), without the file handle secret. */
  nfs: NfsSettings;
  /** How file content, folders, and locks are kept (the `Files` block). */
  files: FilesSettings;
  /** After an update, settings that took effect at once. Empty on a read. */
  appliedLive: string[];
  /** After an update, settings that apply at the next start. Empty on a read. */
  restartRequired: string[];
  /** Mode-switch data-loss notices. */
  warnings: string[];
  /**
   * Names of the settings that have one value for the whole cluster, as the server spells them
   * (`DistributedRepairConcurrency`). This controller alone cannot change them.
   */
  setForCluster: string[];
  /** After `updateClusterSettings`, the settings of the cluster and which controllers use them. Null otherwise. */
  cluster: ClusterSettings | null;
}

/**
 * Whether a controller or a storage node uses the settings of the cluster. A state that a later server adds is
 * passed through as its string.
 *
 * - `Applied`: It uses them.
 * - `Pending`: It does not use the latest revision yet.
 * - `Failed`: It could not apply them and keeps its own values. It tries again.
 * - `Offline`: It does not answer. It gets them when it returns.
 */
export type SettingsState = 'Applied' | 'Pending' | 'Failed' | 'Offline';

/** A controller and the settings of the cluster. */
export interface ControllerSettingsState {
  /** Identifier of the controller. */
  nodeId: string;
  /** Its host name. */
  hostname: string;
  /** Whether it uses the latest revision. */
  state: SettingsState;
  /** Settings, by their path in the settings file, that it uses only after its next start. */
  restartRequired: string[];
  /** Why it could not apply them, with the state `Failed`. Null otherwise. */
  error: string | null;
}

/** A separate storage node and the settings of the cluster that concern storage nodes. */
export interface StorageNodeSettingsState {
  /** Identifier of the storage node. */
  storageNodeId: string;
  /** Its host name. */
  hostname: string;
  /** Whether it uses them. */
  state: SettingsState;
  /** Why it did not take them, with the state `Failed`. Null otherwise. */
  error: string | null;
}

/**
 * The settings that have one value for the whole cluster, and which controllers and storage nodes use them
 * (`GET /v1.0/admin/settings/cluster`).
 */
export interface ClusterSettings {
  /** Grows by one with every change. 0 when nothing was ever set for the cluster. */
  revision: number;
  /** Values by setting name, as the server spells it (`DistributedRepairConcurrency`). */
  settings: Record<string, JsonData>;
  /** When they last changed. Null when nothing was ever set. */
  updatedUtc: Date | null;
  /** Controller that took the last change. Null when nothing was ever set. */
  updatedBy: string | null;
  /** The controllers. */
  controllers: ControllerSettingsState[];
  /** The separate storage nodes, when the interval or the speed of scrubbing is set. Those are the only settings that they get. */
  storageNodes: StorageNodeSettingsState[];
}

/**
 * A partial settings update for `PUT /v1.0/admin/settings`. Only the fields that are set are sent;
 * out-of-range values are refused with 400 naming the field.
 */
export interface SettingsUpdateRequest extends AnalyticsSettingsUpdate, FilesSettingsUpdate, NfsSettingsUpdate, SmbSettingsUpdate {
  logMinimumSeverity?: string;
  verifyChecksumOnRead?: boolean;
  deleteCoordinationMode?: 'Cluster' | 'Local';
  requestHistoryEnabled?: boolean;
  requestHistoryRetentionDays?: number;
  requestHistoryMaxRequestBodyBytes?: number;
  requestHistoryMaxResponseBodyBytes?: number;
  requestHistoryMemoryMaxEntries?: number;
  /** Mode for the next start; a switch carries a data-loss warning. */
  mode?: ServerMode;
  memoryMaxMemoryBytes?: number;
  memoryEvictionPolicy?: string;
  memoryEvictionSampleSize?: number;
  memoryActiveExpiryIntervalMs?: number;
  memoryActiveExpirySampleSize?: number;
  memoryMaxObjectBytes?: number;
  memoryLockStripes?: number;
  structuredSnapshotDelaySeconds?: number;
  maxStructuredWriteBytes?: number;
  maxRenderMembers?: number;
  maxJsonDocumentBytes?: number;
  vectorExactScanThreshold?: number;
  respNotifyKeyspaceEvents?: string;
  respMaxTransactionCommands?: number;
  respMaxSubscriptionsPerConnection?: number;
  respPubSubOutputBufferBytes?: number;
  respStreamNodeMaxEntries?: number;
  scriptingEnabled?: boolean;
  scriptingBusyReplyThresholdMs?: number;
  scriptingMaxDurationMs?: number;
  scriptingMaxMemoryBytes?: number;
  scriptingMaxTotalMemoryBytes?: number;
  scriptingMaxConcurrent?: number;
  scriptingMaxCommandsPerScript?: number;
  scriptingMaxScriptBytes?: number;
  scriptingMaxReplyDepth?: number;
  scriptingMaxCachedScripts?: number;
  scriptingMaxCacheBytes?: number;
  scriptingAllowOnCommandInterface?: boolean;
  scriptingAllowOnMcp?: boolean;
  scriptingSharedPathEnabled?: boolean;
  /** Host names of the separate storage nodes. Live between two lists that are not empty. */
  distributedSeeds?: string[];
  /** Milliseconds that writing a shard may take without progress, 1000 to 600000. */
  distributedWriteTimeoutMs?: number;
  /** Milliseconds before a slow read of a shard is tried on another storage node as well; 0 for never, 0 to 10000. */
  distributedHedgeAfterMs?: number;
  /** Seconds between two checks of every storage node, 1 to 60. */
  distributedStorageNodeHealthIntervalSeconds?: number;
  /** Seconds without an answer until a storage node is Suspect, 5 to 600. */
  distributedStorageNodeSuspectAfterSeconds?: number;
  /** Seconds without an answer until a storage node is Down; more than StorageNodeSuspectAfterSeconds, 10 to 3600. */
  distributedStorageNodeDownAfterSeconds?: number;
  /** Seconds a storage node must be Down before its data is rebuilt elsewhere, 0 to 86400. */
  distributedRepairDelaySeconds?: number;
  /** Extents that this controller repairs or moves at once, 1 to 256. */
  distributedRepairConcurrency?: number;
  /** Bytes per second that this controller reads for repair and moves, 1048576 to 10737418240. */
  distributedRepairBytesPerSecond?: number;
  /** Seconds a file without a record must be known before it is reported, 3600 to 2592000. */
  distributedOrphanGraceSeconds?: number;
  /** Percentage points that the fill of a volume may differ from the mean after a rebalance, 1 to 50. */
  distributedRebalanceTolerancePercent?: number;
  /** Errors of a volume in an hour before it is drained, 1 to 10000. */
  distributedVolumeErrorLimit?: number;
  /** Whether this controller deletes, repairs, drains, and rebalances. */
  distributedRunBackgroundJobs?: boolean;
  /** Hours between two checks of all stored bytes of the in-process storage node, 1 to 8760. */
  distributedScrubIntervalHours?: number;
  /** Bytes per second that the in-process storage node reads for that check, 1048576 to 10737418240. */
  distributedScrubBytesPerSecond?: number;
}

// ---------------------------------------------------------------- snapshots

/**
 * State of a container snapshot.
 *
 * - `Capturing`: The instant is being fixed.
 * - `Ready`: It can be read, rolled back to, restored from, and cloned.
 * - `Failed`: The capture failed; `error` says why.
 * - `Deleting`: It is being deleted.
 */
export type SnapshotState = 'Capturing' | 'Ready' | 'Failed' | 'Deleting';

/**
 * Why a snapshot was taken.
 *
 * - `Manual`: A client asked for it.
 * - `Scheduled`: A snapshot schedule took it.
 * - `Implicit`: A clone from live data took it to fix the instant.
 * - `Safety`: A rollback took it first, so the rollback can be undone.
 */
export type SnapshotKind = 'Manual' | 'Scheduled' | 'Implicit' | 'Safety';

/**
 * State of a clone.
 *
 * - `Copying`: Objects are still being copied into the new container.
 * - `Ready`: The copy finished.
 * - `Failed`: The copy failed; `error` says why.
 */
export type CloneState = 'Copying' | 'Ready' | 'Failed';

/** A read-only view of a container at one instant. */
export interface Snapshot {
  /** Snapshot identifier (`snp_...`). */
  id: string;
  /** Identifier of the container it was taken of. */
  containerId: string;
  /** Name the container had. */
  containerName: string;
  /** Name, unique within the container. */
  name: string;
  /** Description, or null. */
  description: string | null;
  /** State. */
  state: SnapshotState;
  /** Why it was taken. */
  kind: SnapshotKind;
  /** Node that took it, or null. */
  nodeId: string | null;
  /** The instant it shows, or null while capturing. */
  asOfUtc: Date | null;
  /** When the capture finished, or null. */
  completedUtc: Date | null;
  /** When it expires and is deleted, or null to keep it. */
  expiresUtc: Date | null;
  /** Current objects it holds. */
  objectCount: number;
  /** Noncurrent versions and delete markers it holds. */
  versionCount: number;
  /** Bytes it holds. */
  totalBytes: number;
  /** Bytes deleting it would free, or null before it is first computed. */
  exclusiveBytes: number | null;
  /** When `exclusiveBytes` was computed, or null. */
  exclusiveBytesUtc: Date | null;
  /** Schedule that took it, or null. */
  scheduleId: string | null;
  /** Milliseconds writers waited while the instant was fixed. */
  captureStallMs: number;
  /** Failure text, or null. */
  error: string | null;
  /** Creation time. */
  createdUtc: Date;
  /** Last update time. */
  lastUpdateUtc: Date;
}

/** The record of an object as a snapshot holds it (no payload). */
export interface SnapshotObjectRecord {
  /** Identifier of the container. */
  containerId: string;
  /** Name of the container. */
  containerName: string;
  /** Object key, or null when it is not valid UTF-8. */
  key: string | null;
  /** Extent the snapshot references. */
  extentId: string;
  /** Value type. */
  valueType: string;
  /** Size in bytes. */
  sizeBytes: number;
  /** Lowercase hex SHA-256. */
  sha256: string;
  /** Lowercase hex MD5, or null. */
  md5: string | null;
  /** ETag, or null. */
  etag: string | null;
  /** Content type, or null. */
  contentType: string | null;
  /** Labels. */
  labels: string[];
  /** Tags. */
  tags: Record<string, string>;
  /** When the object was written. */
  createdUtc: Date;
  /** Absolute expiry, or null. */
  expiresUtc: Date | null;
  /** Value version. */
  version: number;
  /** Members of a structured value. */
  memberCount: number;
  /** Version ID, or `"null"`. */
  versionId: string;
  /** `Active`, `Noncurrent`, or `DeleteMarker`. */
  state: string;
  /** Whether it is a delete marker. */
  isDeleteMarker: boolean;
  /** When it became noncurrent, or null. */
  noncurrentSinceUtc: Date | null;
}

/** A key that a rollback would change. */
export interface SnapshotRollbackChange {
  /** Object key, or null when it is not valid UTF-8. */
  key: string | null;
  /** The key's bytes in base64 when it is not valid UTF-8, or null. */
  keyBase64: string | null;
  /**
   * `Restore`: the snapshot's value is written over the live one, or a missing key comes back. `Delete`: the snapshot
   * does not hold the key.
   */
  change: 'Restore' | 'Delete';
}

/** What a schedule's next run would keep and delete. */
export interface SnapshotSchedulePreview {
  /** Snapshots of the schedule that would be left, the one the run takes included. */
  kept: number;
  /** Snapshots the keep rules would delete. */
  deleted: number;
  /** The least that deleting them frees, by the last measurement. */
  freedBytes: number;
  /** The snapshots that would be deleted, newest first. */
  snapshots: Snapshot[];
}

/** The outcome of a rollback. */
export interface SnapshotRollbackResult {
  /** Container rolled back. */
  containerName: string;
  /** Snapshot rolled back to. */
  snapshotId: string;
  /** Safety snapshot taken first, or null. */
  safetySnapshotId: string | null;
  /** Name of the safety snapshot, or null. */
  safetySnapshotName: string | null;
  /** Keys given the snapshot's value. */
  keysRestored: number;
  /** Keys deleted because the snapshot did not hold them. */
  keysDeleted: number;
  /** Keys left alone because they had not changed. */
  keysUnchanged: number;
  /** Keys skipped because their expiry had passed. */
  expiredSkipped: number;
  /** Keys that failed. */
  failed: number;
  /**
   * True when every key was handled (`failed` is 0). A 200 response does not mean every key succeeded; check
   * `succeeded` or `failed`.
   */
  succeeded: boolean;
  /** Up to 100 warnings. */
  warnings: string[];
  /** True when nothing was changed: the counts are what a rollback at that moment would have done. */
  dryRun: boolean;
  /** For a dry run, up to 1000 of the keys a rollback would change; null otherwise. */
  changes: SnapshotRollbackChange[] | null;
  /** Whether a dry run found more changes than `changes` holds. */
  changesTruncated: boolean;
  /** Duration in milliseconds. */
  durationMs: number;
}

/** The outcome of a selective restore. */
export interface SnapshotRestoreResult {
  /** Snapshot restored from. */
  snapshotId: string;
  /** Container restored into. */
  targetContainer: string;
  /** Keys restored. */
  keysRestored: number;
  /** Bytes restored. */
  bytesRestored: number;
  /** Keys named that the snapshot did not hold. */
  notFound: number;
  /** Keys skipped because they existed and `overwrite` was false. */
  skipped: number;
  /** Keys skipped because their expiry had passed. */
  expiredSkipped: number;
  /** Keys that failed. */
  failed: number;
  /**
   * True when every key was handled (`failed` is 0). A 200 response does not mean every key succeeded; check
   * `succeeded` or `failed`.
   */
  succeeded: boolean;
  /** Up to 100 warnings. */
  warnings: string[];
  /** Duration in milliseconds. */
  durationMs: number;
}

/** A container made by a clone: its source and copy progress. */
export interface CloneRecord {
  /** Identifier of the clone container. */
  containerId: string;
  /** Name of the clone container. */
  containerName: string;
  /** Identifier of the source container. */
  sourceContainerId: string;
  /** Name of the source container. */
  sourceContainerName: string;
  /** Snapshot copied from. */
  sourceSnapshotId: string;
  /** Name of the snapshot copied from. */
  sourceSnapshotName: string;
  /** Whether the snapshot was taken by the clone (a clone from live data). */
  implicitSnapshot: boolean;
  /** Whether that snapshot is kept when the copy finishes. */
  keepSnapshot: boolean;
  /** State. */
  state: CloneState;
  /** Objects to copy. */
  totalObjects: number;
  /** Objects copied. */
  copiedObjects: number;
  /** Bytes copied. */
  copiedBytes: number;
  /** Objects that failed. */
  failedObjects: number;
  /** Failure text, or null. */
  error: string | null;
  /** Node that copies, or null. */
  nodeId: string | null;
  /** Creation time. */
  createdUtc: Date;
  /** When the copy finished, or null. */
  completedUtc: Date | null;
  /** Last update time. */
  lastUpdateUtc: Date;
  /**
   * Share of the copy done, 0 to 100, as the server computes it: 100 once `Ready`, otherwise copied plus failed
   * objects over `totalObjects` (0 while the total is not known), rounded to one decimal.
   */
  percentComplete: number;
}

/** How a container's space divides between live data and its snapshots. */
export interface ContainerSnapshotSpace {
  /** Container name. */
  containerName: string;
  /** Bytes of live data. */
  liveBytes: number;
  /** Bytes only its snapshots hold; deleting every snapshot frees them. */
  snapshotExclusiveBytes: number;
  /** Bytes its snapshots share with live data. */
  sharedBytes: number;
  /** Snapshots of the container. */
  snapshotCount: number;
}

/** What a container was cloned from, and the clones made from it. */
export interface ContainerLineage {
  /** Container name. */
  containerName: string;
  /** Where it was cloned from, or null when it is not a clone. */
  clonedFrom: CloneRecord | null;
  /** Clones made from it, newest first (at most 1000). */
  clones: CloneRecord[];
}

/** A schedule that takes snapshots of a container and keeps some of them. */
export interface SnapshotSchedule {
  /** Schedule identifier (`sch_...`). */
  id: string;
  /** Identifier of the container. */
  containerId: string;
  /** Name of the container. */
  containerName: string;
  /** Name, unique within the container. */
  name: string;
  /** Five UTC cron fields, or `@hourly`, `@daily`, `@weekly`, `@monthly`. */
  cron: string;
  /** Keep the newest N, or null. */
  keepLast: number | null;
  /** Keep the newest of each of the last N hours, or null. */
  keepHourly: number | null;
  /** Keep the newest of each of the last N days, or null. */
  keepDaily: number | null;
  /** Keep the newest of each of the last N ISO weeks, or null. */
  keepWeekly: number | null;
  /** Whether it runs. */
  enabled: boolean;
  /** Next run, or null. */
  nextRunUtc: Date | null;
  /** Last run, or null. */
  lastRunUtc: Date | null;
  /** Snapshot the last run took, or null. */
  lastSnapshotId: string | null;
  /** Error of the last run, or null. */
  lastError: string | null;
  /** Creation time. */
  createdUtc: Date;
  /** Last update time. */
  lastUpdateUtc: Date;
}

/** A snapshot request. Every field is optional. */
export interface SnapshotCreateRequest {
  /** Name: 1 to 128 letters, digits, `.`, `_`, `-`. Default `snap-<time>`. */
  name?: string;
  /** Description. */
  description?: string;
  /** Days to keep it. Give this or `expiresUtc`, not both. */
  retentionDays?: number;
  /** When it expires. */
  expiresUtc?: Date | string;
}

/** Paging and filters for listing snapshots. */
export interface SnapshotListRequest {
  /** Maximum results, 1 to 1000. Default 100. */
  maxResults?: number;
  /** Records to skip. */
  skip?: number;
  /** Token from the previous page. */
  continuationToken?: string | null;
  /** Only this kind. */
  kind?: SnapshotKind;
}

/** Paging and filters for listing a snapshot's objects. */
export interface SnapshotObjectListRequest {
  /** Maximum results, 1 to 1000. Default 100. */
  maxResults?: number;
  /** Records to skip. */
  skip?: number;
  /** Token from the previous page. */
  continuationToken?: string | null;
  /** Only keys with this prefix. */
  prefix?: string;
  /** List noncurrent versions and delete markers too. */
  includeVersions?: boolean;
}

/** Paging for listing snapshot schedules. */
export interface SnapshotScheduleListRequest {
  /** Maximum results, 1 to 1000. Default 100. */
  maxResults?: number;
  /** Records to skip. */
  skip?: number;
  /** Token from the previous page. */
  continuationToken?: string | null;
}

/** Options for rolling a container back to a snapshot. */
export interface SnapshotRollbackRequest {
  /** Take a safety snapshot of the container first. Default true. */
  preserveCurrent?: boolean;
  /** Name of the safety snapshot. */
  safetySnapshotName?: string;
}

/**
 * What to restore from a snapshot: `keys` (at most 1000), `keysBase64`, or `prefix`, or `all: true` for every object.
 * The server refuses (400) a request that names none of them; to make the container match the snapshot, roll back
 * instead.
 */
export interface SnapshotRestoreRequest {
  /** Keys to restore. */
  keys?: string[];
  /** Keys to restore, as standard base64 (for keys that are not text). */
  keysBase64?: string[];
  /** Restore the keys with this prefix. */
  prefix?: string;
  /**
   * Restore every current object of the snapshot. Needed when none of `keys`, `keysBase64`, and `prefix` is set.
   * Unlike a rollback it takes no safety snapshot and deletes nothing. Default false.
   */
  all?: boolean;
  /** Restore into this container (created when missing) instead of the snapshot's. */
  targetContainer?: string;
  /** Overwrite keys that exist. Default true. */
  overwrite?: boolean;
}

/** How `PepperXClient.waitForClone` polls. */
export interface WaitForCloneOptions {
  /** Milliseconds between reads. Default 1000. */
  pollMs?: number;
  /** Milliseconds to wait before throwing `CloneWaitTimeoutError`. Default 1800000 (30 minutes); `Infinity` for no limit. */
  timeoutMs?: number;
}

/** A clone request. */
export interface CloneCreateRequest {
  /** Name of the new container. Required. */
  name: string;
  /** For a clone from live data: keep the implicit snapshot when the copy finishes. Default false. */
  keepSnapshot?: boolean;
  /** Wait until the copy finishes. Default false. */
  wait?: boolean;
}

/** A snapshot schedule. */
export interface SnapshotScheduleRequest {
  /** Five UTC cron fields, or `@hourly`, `@daily`, `@weekly`, `@monthly`. Required. */
  cron: string;
  /** Keep the newest N. */
  keepLast?: number;
  /** Keep the newest of each of the last N hours. */
  keepHourly?: number;
  /** Keep the newest of each of the last N days. */
  keepDaily?: number;
  /** Keep the newest of each of the last N ISO weeks. */
  keepWeekly?: number;
  /** Whether it runs. Default true. */
  enabled?: boolean;
  /** Refuse (409) when a schedule of this name exists, instead of replacing it. Default false. */
  createOnly?: boolean;
}

// --------------------------------------------------------------- key renames

/**
 * Why the 0.7.0 migration renamed a key. The rule reported is the first that applied.
 *
 * - `EmptySegment`: An empty part between two slashes became `_`.
 * - `LeadingSlash`: A leading `/` became `_/`.
 * - `DotSegment`: A `.` or `..` part became `%2E` or `%2E%2E`.
 * - `NulByte`: A NUL byte became `%00`.
 * - `LongComponent`: A part over 255 bytes was cut and given a hash of the whole part.
 * - `FileDirectoryClash`: A key that other keys use as a folder became `name.file`.
 * - `TargetTaken`: The renamed key already existed, so `~` and the first 8 hex digits of the old key's SHA-256 went
 *   before the extension.
 */
export type KeyRenameRule =
  | 'EmptySegment'
  | 'LeadingSlash'
  | 'DotSegment'
  | 'NulByte'
  | 'LongComponent'
  | 'FileDirectoryClash'
  | 'TargetTaken';

/**
 * Why a key cannot be a file path, as `InvalidKeyError.reason` reports it.
 *
 * - `EmptyPart`: The key is empty, or has an empty part between two slashes.
 * - `LeadingSlash`: The key starts with a slash.
 * - `DotPart`: A part is `.` or `..`.
 * - `NulByte`: The key contains a NUL byte.
 * - `LongPart`: A part is longer than 255 bytes.
 * - `ParentIsFile`: A folder of the key is a file.
 * - `IsFolder`: The key names a folder, so it cannot also be a file.
 * - `IsFile`: The key ending in `/` names a file, so it cannot also be a folder.
 * - `IsLink`: The key names a symbolic link, which object protocols do not write through.
 * - `FolderContent`: A key ending in `/` is a folder and cannot hold content.
 */
export type InvalidKeyReason =
  | 'EmptyPart'
  | 'LeadingSlash'
  | 'DotPart'
  | 'NulByte'
  | 'LongPart'
  | 'ParentIsFile'
  | 'IsFolder'
  | 'IsFile'
  | 'IsLink'
  | 'FolderContent';

/** A key the 0.7.0 migration renamed because it could not be a file path. */
export interface KeyRename {
  /** Identifier, prefixed `kre_`. */
  id: string;
  /** Container identifier. */
  containerId: string;
  /** Container name, or empty when the container is gone. */
  containerName: string;
  /** The object the key named, or null when it was not known. */
  objectId: number | null;
  /** The old key as text, or null when it is not valid UTF-8 or holds a NUL byte; see {@link oldKeyBase64}. */
  oldKey: string | null;
  /** The old key's bytes in base64, set when {@link oldKey} is null. */
  oldKeyBase64: string | null;
  /** The key the object has now. */
  newKey: string;
  /** The rule that renamed it. */
  rule: KeyRenameRule;
  /** When the migration renamed it, UTC. */
  renamedUtc: Date;
}

/**
 * Which key renames to list, ordered by container then old key. Absent filters match everything; `createdAfterUtc` and
 * `createdBeforeUtc` filter on the time of the rename.
 */
export interface KeyRenameQuery extends EnumerationQuery {
  /** Container name. */
  container?: string;
  /** Rule that renamed the key. */
  rule?: KeyRenameRule;
}

/**
 * Which client users an NFS export maps to the anonymous user (`anonymousUid`, `anonymousGid`).
 *
 * - `None`: No user is mapped: root on a client acts as root in the export. The node warns when an export is saved
 *   this way.
 * - `Root`: Root (user 0) is mapped to the anonymous user; other users keep their IDs. The default.
 * - `All`: Every user is mapped to the anonymous user.
 */
export type NfsSquash = 'None' | 'Root' | 'All';

/** An NFS export: a folder of a container that NFS clients in the given networks mount as `host:/{name}`. */
export interface NfsExport {
  /** Identifier, prefixed `nfx_`. */
  id: string;
  /** Export name, unique on the controller ignoring case. Clients mount `host:/{name}`. */
  name: string;
  /** Name of the container the export belongs to. */
  containerName: string;
  /** Identifier of the container the export belongs to. */
  containerId: string;
  /**
   * The exported folder's current path in the container, empty for the container root. Read-only: the export holds
   * {@link objectId}, so it follows a later rename of the folder.
   */
  path: string;
  /** Object ID of the exported folder, 0 for the container root. */
  objectId: number;
  /** CIDR ranges, IPv4 or IPv6, whose clients may mount the export. */
  clientNetworks: string[];
  /** When true, clients can read but not change anything. */
  readOnly: boolean;
  /** Which client users map to the anonymous user. */
  squash: NfsSquash;
  /** User ID that squashed users act as, 0 to 4294967294. */
  anonymousUid: number;
  /** Group ID that squashed users act as, 0 to 4294967294. */
  anonymousGid: number;
  /** When true, clients must mount over TLS. */
  requireTls: boolean;
  /** Address of the last client that mounted the export, or null when none has. Read-only. */
  lastClientAddress: string | null;
  /** When the last client mounted the export, or null when none has. Read-only. */
  lastClientUtc: Date | null;
  /** When the export was created. */
  createdUtc: Date;
  /** When the export last changed. */
  lastUpdateUtc: Date;
  /**
   * Warnings about the saved export, for example that NFS is off on the controller, that any address can mount it, or
   * that root is not squashed. Set only on the answers to create and update; null otherwise.
   */
  warnings: string[] | null;
}

/**
 * An NFS export to create, or the whole new state of one to replace. Update is a full replace: a field left out is
 * saved as its default, so start from {@link nfsExportToRequest} to change only some.
 */
export interface NfsExportRequest {
  /**
   * Export name. 1 to 64 of letters, digits, `.`, `_`, and `-`, with a single `/` between parts and none at either
   * end. Unique on the controller ignoring case (409 Conflict).
   */
  name: string;
  /** Name of the container to export; must exist (404 NotFound). */
  containerName: string;
  /** A folder in the container. Default `''`: the container root. Missing: 404 NotFound; a file: 409 NotADirectory. */
  path?: string;
  /**
   * 1 to 64 CIDR ranges, IPv4 or IPv6; a bare address means /32 or /128. Empty or invalid: 400 BadRequest with
   * `Context.Field`. `0.0.0.0/0` or `::/0` adds a warning.
   */
  clientNetworks: string[];
  /** Default false. */
  readOnly?: boolean;
  /** Default `Root`; `None` adds a warning. */
  squash?: NfsSquash;
  /** 0 to 4294967294, default 65534. */
  anonymousUid?: number;
  /** 0 to 4294967294, default 65534. */
  anonymousGid?: number;
  /** Default false. True while the controller has no `Nfs.Tls` certificate is 409 Conflict. */
  requireTls?: boolean;
}

/** Which NFS exports to list, ordered by name. Absent filters match everything. */
export interface NfsExportQuery {
  /** Maximum results per page, 1 to 1000. Default 100. */
  maxResults?: number;
  /** Records to skip. Mutually exclusive with `continuationToken`. */
  skip?: number;
  /** Continuation token from a previous page. */
  continuationToken?: string | null;
  /** Keep only exports of this container (by name). */
  containerName?: string;
  /** Keep only exports whose name starts with this prefix. */
  prefix?: string;
}
