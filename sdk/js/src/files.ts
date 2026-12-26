/**
 * The node filesystem API (`/v1.0/containers/{container}/fs`): resolve a path, read and change an object's attributes,
 * list a folder by page, create, remove, rename, and link names, read and write bytes by range, and commit buffered
 * writes. The REST and WebSocket clients share every method; see "Node filesystem API" in design/files/DX.md.
 *
 * Object IDs are numbers; the root folder of a container is the literal `'root'`. A name or path given as a
 * `Uint8Array` travels as `NameBase64` or `PathBase64` (`?nameBase64=`, `?pathBase64=` on REST), for names that are
 * not valid UTF-8.
 */

import { base64ToBytes, bytesToBase64 } from './base64.js';
import { PepperXDataTypeClient } from './datatypes.js';
import { createPepperXError } from './errors.js';
import { assertTextKey, keyToWire, readKey } from './keys.js';
import { toFileAttributes, toPage, toWireTime } from './mappers.js';
import type { JobState } from './storage.js';
import type { ApiError, EnumerationResult, FileAttributes, FileAttributesUpdate } from './types.js';
import type { ValueType } from './values.js';

// ---------------------------------------------------------------------- types

/** What a filesystem object is. */
export type FileKind =
  | 'File'
  | 'Directory'
  | 'Symlink'
  | 'StructuredValue'
  | 'Fifo'
  | 'CharacterDevice'
  | 'BlockDevice'
  | 'Socket';

/** An object ID, or `'root'` for the root folder of the container. */
export type FileObjectId = number | 'root';

/** A name or path: text (sent as UTF-8), or exact bytes (sent as base64). */
export type FileName = string | Uint8Array;

/** An object's attributes (`GET .../fs/objects/{id}`). */
export interface FileObject {
  /** Object ID. */
  objectId: number;
  /** Container name. */
  containerName: string;
  /** Path from the container's root, without a leading '/'; one of its names for a hard-linked file, empty for the root. */
  path: string;
  /** What the object is. */
  kind: FileKind;
  /** Size in bytes; for a structured value, the length of its serialized form. */
  sizeBytes: number;
  /** Content type, or null. */
  contentType: string | null;
  /** ETag of the content, or null. */
  etag: string | null;
  /** Version ID (`"null"` in an unversioned container), or null. */
  versionId: string | null;
  /** The file attributes block, or null when the server sent none. */
  fileAttributes: FileAttributes | null;
  /** The link target of a `Symlink`, or null. */
  symlinkTarget: string | null;
  /** The value type of a `StructuredValue`, or null. */
  valueType: ValueType | null;
  /** Major number of a device, or null. */
  deviceMajor: number | null;
  /** Minor number of a device, or null. */
  deviceMinor: number | null;
  /** Number of names in a folder, or null. */
  entryCount: number | null;
}

/** An entry's attributes, present when the listing asked for `includeAttributes`. */
export interface FileEntryAttributes extends FileAttributes {
  /** Size in bytes, or null. */
  sizeBytes: number | null;
  /** The link target, or null. */
  symlinkTarget: string | null;
  /** The value type of a structured value, or null. */
  valueType: ValueType | null;
  /** Major number of a device, or null. */
  deviceMajor: number | null;
  /** Minor number of a device, or null. */
  deviceMinor: number | null;
  /** Number of names in a folder, or null. */
  entryCount: number | null;
}

/** A name in a folder. */
export interface FileEntry {
  /** The name as text, or null when it is not valid UTF-8. */
  name: string | null;
  /** The name's bytes. */
  nameBytes: Uint8Array | null;
  /** Full path of the entry from the root of the container. */
  path: string;
  /** Object ID the name points to. */
  objectId: number;
  /** What the object is. */
  kind: FileKind;
  /** Attributes, or null when not asked for. */
  attributes: FileEntryAttributes | null;
}

/** A resolved path (`GET .../fs/resolve`). */
export interface FileResolution {
  /** The path as resolved. */
  path: string;
  /** Object ID of the folder that holds the last name. */
  parentId: number;
  /** The last name of the path. */
  name: string;
  /** The object the path names. */
  object: FileObject;
}

/** Which names of a folder to list. Entries come in the byte order of their names; `continuationToken` resumes a listing. */
export interface FileEntryQuery {
  /** Names per page, 1 to 1000. */
  maxResults?: number;
  /** Token from the previous page. */
  continuationToken?: string | null;
  /** Names to skip; not stable while the folder changes. Not with `continuationToken`. */
  skip?: number;
  /** Only names that start with this. */
  prefix?: string;
  /** Add each entry's attributes. */
  includeAttributes?: boolean;
}

/** Create a file (empty), folder, link, FIFO, device, or socket. Give exactly one of `name` and `path`. */
export interface FileEntryCreateRequest {
  /** One name in the folder. */
  name?: FileName;
  /** Several parts below the folder, in place of `name`. */
  path?: FileName;
  /** Create missing folders of `path` (`mkdir -p`). */
  createParents?: boolean;
  /** What to create. Default `File`. */
  kind?: Exclude<FileKind, 'StructuredValue'>;
  /** Link target, required for `Symlink`; stored as given, not resolved, at most 4096 bytes. */
  symlinkTarget?: string;
  /** Major number of a device, 0 to 4294967295; only for a device. */
  deviceMajor?: number;
  /** Minor number of a device, 0 to 4294967295; only for a device. */
  deviceMinor?: number;
  /** Permission bits as an octal string, for example `0644`. Default from the container. */
  mode?: string;
  /** Owner. Default from the container (through Warden, always the caller's). */
  uid?: number;
  /** Group. Default from the container (through Warden, always the caller's). */
  gid?: number;
  /**
   * Default true: an existing name is `AlreadyExistsError`. False answers with the existing entry when it has the same
   * kind.
   */
  exclusive?: boolean;
}

/** Attributes of a filesystem object to change (`PATCH .../fs/objects/{id}`). A field left out keeps its value. */
export interface FileObjectUpdate extends FileAttributesUpdate {
  /** Truncate or extend the file to this size; extending leaves a hole. */
  sizeBytes?: number;
  /** Set the modification time to the server's clock (NFS `SET_TO_SERVER_TIME`). */
  modifiedToServerTime?: boolean;
}

/** Rename or move a name, by folder ID and name or by path. */
export interface FileRenameRequest {
  /** Folder that holds the source name. */
  sourceParentId?: FileObjectId;
  /** Source name in `sourceParentId`. */
  sourceName?: FileName;
  /** Source path from the root, in place of `sourceParentId` and `sourceName`. */
  sourcePath?: string;
  /** Folder to move into. */
  targetParentId?: FileObjectId;
  /** Target name in `targetParentId`. */
  targetName?: FileName;
  /** Target path from the root, in place of `targetParentId` and `targetName`. */
  targetPath?: string;
  /** Replace an existing target: a file with a file, or an empty folder with a folder. Default false. */
  replace?: boolean;
}

/** Where a renamed object is now. */
export interface FileRenameResult {
  /** Object ID of the renamed object. */
  objectId: number;
  /** Folder that now holds it. */
  parentId: number;
  /** Its new name. */
  name: string;
  /** Its new path. */
  path: string;
  /** Object ID of the object the rename replaced, or null. */
  replacedObjectId: number | null;
}

/** A file, link, or folder, by path, or by folder ID and name. A plain {@link FileName} is a path. */
export interface FileEntryReference {
  /** Folder that holds `name`. Default the root. */
  parentId?: FileObjectId;
  /** Name in `parentId`. */
  name?: FileName;
  /** Path from the root, in place of `parentId` and `name`. */
  path?: FileName;
  /** Take it only if it is a file (anything but a folder) or a folder. */
  expectKind?: 'File' | 'Directory' | null;
}

/** A name that a delete left, and why. */
export interface FileDeleteFailure {
  /** Its path. */
  path: string;
  /** The path's bytes when it is not valid UTF-8, or null. */
  pathBytes: Uint8Array | null;
  /** Why: `ShareModeConflict`, `NotFound`, `StaleObject` (moved or replaced meanwhile), `NotEmpty`, and others. */
  error: ApiError;
  /** The same in words. */
  message: string;
}

/** How far a delete of files and folders is. */
export interface FileDeleteStatus {
  /** The delete's job, for `readFileDelete` and `cancelFileDelete`. */
  jobId: string;
  /** `Queued` and `Running`: it goes on by itself. `Completed`: it went through everything; see `failed`. */
  state: JobState;
  /** Whether it was asked to stop and has not yet. */
  cancelRequested: boolean;
  /** Names deleted so far: files, links, and folders. */
  deleted: number;
  /** Names that were left. */
  failed: number;
  /** The first 100 of them. */
  failures: FileDeleteFailure[];
  /** Why the last attempt of a step failed, or null. */
  error: string | null;
  /** When it was asked for. */
  createdUtc: Date;
  /** When it ended, or null. */
  completedUtc: Date | null;
}

/** Options of {@link PepperXFileClient.waitForFileDelete}. */
export interface WaitForFileDeleteOptions {
  /** How long to wait, in milliseconds. Absent: as long as it takes. */
  timeoutMs?: number;
  /** Time between two reads, in milliseconds. Default 1000. */
  pollIntervalMs?: number;
  /** Called with the status after every read. */
  onProgress?: (status: FileDeleteStatus) => void;
}

/** Give a file another name (a hard link). */
export interface FileLinkRequest {
  /** The file to link. */
  objectId: number;
  /** Folder of the new name. */
  targetParentId?: FileObjectId;
  /** The new name in `targetParentId`. */
  targetName?: FileName;
  /** The new name as a path from the root, in place of `targetParentId` and `targetName`. */
  targetPath?: string;
}

/** Bytes read from a file. */
export interface FileReadResult {
  /** The bytes; fewer than asked for at the end of the file. */
  data: Uint8Array;
  /** Whether the read reached the end of the file. */
  eof: boolean;
  /** ETag of the committed content, or null. */
  etag: string | null;
  /** Object ID. */
  objectId: number;
  /** First byte read. */
  offset: number;
  /** Change counter of the committed content, or null when not reported. */
  changeCounter: number | null;
  /** Size of the file, or null when not reported (the REST query form does not send it). */
  sizeBytes: number | null;
}

/** A write (`PUT .../fs/objects/{id}/data`). */
export interface FileWriteResult {
  /** Object ID. */
  objectId: number;
  /** First byte written. */
  offset: number;
  /** Bytes written. */
  bytesWritten: number;
  /** Size of the file after the write. */
  sizeBytes: number;
  /** Whether the write is committed (false for `stable: false` until a commit). */
  committed: boolean;
  /** The controller's write verifier; a different one at commit means buffered writes were lost. */
  writeVerifier: string;
  /** Change counter after the write. */
  changeCounter: number;
  /** Version ID (`"null"` in an unversioned container). */
  versionId: string;
}

/** A commit (`POST .../fs/objects/{id}/commit`). */
export interface FileCommitResponse {
  /** Object ID. */
  objectId: number;
  /** Whether everything buffered is committed. */
  committed: boolean;
  /** The controller's write verifier. */
  writeVerifier: string;
  /** Change counter after the commit. */
  changeCounter: number;
  /** Version ID (`"null"` in an unversioned container). */
  versionId: string;
  /** Size of the file. */
  sizeBytes: number;
}

/** Options of {@link PepperXFileClient.resolvePath}. */
export interface ResolvePathOptions {
  /** Follow links in every part, the last included. Default false, as `lstat` does. */
  followSymlinks?: boolean;
}

/** Options of {@link PepperXFileClient.writeFile}. */
export interface FileWriteOptions {
  /**
   * Commit before answering (default true). False buffers the write on the controller that took it; commit with
   * {@link PepperXFileClient.commitFile} on the same controller.
   */
  stable?: boolean;
  /** Write only if the file's ETag is this one (`PreconditionFailedError` otherwise). */
  ifMatch?: string | null;
}

/** Options of {@link PepperXFileClient.writeFileByPath}. */
export interface FileWriteByPathOptions {
  /** Create missing folders of the path. Default false. */
  createParents?: boolean;
  /** Permission bits for a new file. Default from the container. */
  mode?: string;
  /** Commit before answering (default true). */
  stable?: boolean;
}

/** One filesystem request, in the form both transports send. */
export interface FileRequest {
  /** HTTP method. */
  method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';
  /** REST path, with its query. */
  path: string;
  /** WebSocket operation. */
  operation: string;
  /** Container (the WebSocket envelope's `Container`). */
  container: string;
  /** JSON body of the REST request, if any. */
  body?: Record<string, unknown>;
  /** `Body` of the WebSocket request. */
  websocketBody: Record<string, unknown>;
  /** Raw bytes: the REST request body, or the WebSocket envelope's `DataBase64`. */
  data?: Uint8Array;
  /** REST request headers (`If-Match`). */
  headers?: Record<string, string>;
  /** The REST answer is raw bytes with headers, not JSON. */
  binaryResponse?: boolean;
}

/** One filesystem answer. */
export interface FileResponse {
  /** Status code. */
  status: number;
  /** JSON result; for a byte read, the fields of a `FileDataRead`. */
  result: Record<string, any>;
  /** Bytes of a read, or null. */
  data: Uint8Array | null;
}

/** A file or folder as a snapshot holds it. */
export interface SnapshotFile {
  /** Names it in this snapshot for good, 36 hexadecimal characters; the root folder's is all zeros. */
  nodeId: string;
  /** Name within its folder; null when it is not valid UTF-8 (see `nameBytes`), empty for the root folder. */
  name: string | null;
  nameBytes: Uint8Array | null;
  /** Path as it was then, without a leading `/`. */
  path: string;
  kind: FileKind;
  /** The live object it was taken of; 0 for the root folder and a folder that existed only by the names under it. */
  objectId: number;
  /** When the object expires and leaves the snapshot. */
  expiresUtc: Date | null;
  /** Attributes as they were. A listing leaves out `symlinkTarget`. */
  attributes: FileEntryAttributes | null;
}

/** A page of a folder of a snapshot. It does not count the folder. */
export interface SnapshotFileList {
  snapshotId: string;
  /** The folder's `nodeId` and its path in the snapshot. */
  nodeId: string;
  path: string;
  maxResults: number;
  continuationToken: string | null;
  endOfResults: boolean;
  objects: SnapshotFile[];
}

/** A snapshot that holds a live folder, and the path the folder had then. */
export interface FolderSnapshot {
  snapshotId: string;
  name: string;
  asOfUtc: Date;
  expiresUtc: Date | null;
  path: string;
}

/** A file or folder of a snapshot: its path then (`''` for the root folder), or the `nodeId` of an entry. */
export type SnapshotFileRef = FileName | { nodeId: string };

// -------------------------------------------------------------------- mappers

/** Map a `FileObject`. */
export function toFileObject(data: Record<string, any>): FileObject {
  return {
    objectId: data.ObjectId ?? 0,
    containerName: data.ContainerName ?? '',
    path: data.Path ?? '',
    kind: (data.Kind ?? 'File') as FileKind,
    sizeBytes: data.SizeBytes ?? 0,
    contentType: data.ContentType ?? null,
    etag: data.ETag ?? null,
    versionId: data.VersionId ?? null,
    fileAttributes: toFileAttributes(data.FileAttributes),
    symlinkTarget: data.SymlinkTarget ?? null,
    valueType: (data.ValueType ?? null) as ValueType | null,
    deviceMajor: data.DeviceMajor ?? null,
    deviceMinor: data.DeviceMinor ?? null,
    entryCount: data.EntryCount ?? null,
  };
}

/** Map a `FileEntryAttributes` block, or null when it is absent. */
export function toFileEntryAttributes(data: Record<string, any> | null | undefined): FileEntryAttributes | null {
  const base = toFileAttributes(data);
  if (base == null) return null;
  return {
    ...base,
    sizeBytes: typeof data!.SizeBytes === 'number' ? data!.SizeBytes : null,
    symlinkTarget: data!.SymlinkTarget ?? null,
    valueType: (data!.ValueType ?? null) as ValueType | null,
    deviceMajor: data!.DeviceMajor ?? null,
    deviceMinor: data!.DeviceMinor ?? null,
    entryCount: data!.EntryCount ?? null,
  };
}

/** Map a `FileEntry`. */
export function toFileEntry(data: Record<string, any>): FileEntry {
  const { key, keyBytes } = readKey(data, 'Name');
  return {
    name: key,
    nameBytes: keyBytes,
    path: data.Path ?? '',
    objectId: data.ObjectId ?? 0,
    kind: (data.Kind ?? 'File') as FileKind,
    attributes: toFileEntryAttributes(data.Attributes),
  };
}

/** Map a `SnapshotFile`. */
export function toSnapshotFile(data: Record<string, any>): SnapshotFile {
  const { key, keyBytes } = readKey(data, 'Name');
  return {
    nodeId: data.NodeId ?? '',
    name: key,
    nameBytes: keyBytes,
    path: data.Path ?? '',
    kind: (data.Kind ?? 'File') as FileKind,
    objectId: data.ObjectId ?? 0,
    expiresUtc: data.ExpiresUtc ? new Date(data.ExpiresUtc) : null,
    attributes: toFileEntryAttributes(data.Attributes),
  };
}

/** Map a `SnapshotFileList`. */
export function toSnapshotFileList(data: Record<string, any>): SnapshotFileList {
  return {
    snapshotId: data.SnapshotId ?? '',
    nodeId: data.NodeId ?? '',
    path: data.Path ?? '',
    maxResults: data.MaxResults ?? 0,
    continuationToken: data.ContinuationToken ?? null,
    endOfResults: data.EndOfResults ?? true,
    objects: (data.Objects ?? []).map(toSnapshotFile),
  };
}

/** Map a `FolderSnapshot`. */
export function toFolderSnapshot(data: Record<string, any>): FolderSnapshot {
  return {
    snapshotId: data.SnapshotId ?? '',
    name: data.Name ?? '',
    asOfUtc: new Date(data.AsOfUtc),
    expiresUtc: data.ExpiresUtc ? new Date(data.ExpiresUtc) : null,
    path: data.Path ?? '',
  };
}

/** The route and address of a file in a snapshot: `.../snapshots/{snapshot}/fs/{what}?path=` or `?node=`. */
export function snapshotFsPath(container: string, snapshot: string, what: string, at: SnapshotFileRef): string {
  const query = typeof at === 'object' && 'nodeId' in at ? `node=${encodeURIComponent(at.nodeId)}` : fileNameToQuery('path', at);
  return `/v1.0/containers/${encodeURIComponent(container)}/snapshots/${encodeURIComponent(snapshot)}/fs/${what}?${query}`;
}

/** Map a `FileResolution`. */
export function toFileResolution(data: Record<string, any>): FileResolution {
  return {
    path: data.Path ?? '',
    parentId: data.ParentId ?? 0,
    name: data.Name ?? '',
    object: toFileObject(data.Object ?? {}),
  };
}

/** Map a `FileRenameResult`. */
export function toFileRenameResult(data: Record<string, any>): FileRenameResult {
  return {
    objectId: data.ObjectId ?? 0,
    parentId: data.ParentId ?? 0,
    name: data.Name ?? '',
    path: data.Path ?? '',
    replacedObjectId: data.ReplacedObjectId ?? null,
  };
}

/** Map a `FileDeleteStatus`. */
export function toFileDeleteStatus(data: Record<string, any>): FileDeleteStatus {
  return {
    jobId: data.JobId ?? '',
    state: (data.State ?? 'Queued') as JobState,
    cancelRequested: data.CancelRequested ?? false,
    deleted: data.Deleted ?? 0,
    failed: data.Failed ?? 0,
    failures: (data.Failures ?? []).map((failure: Record<string, any>) => ({
      path: failure.Path ?? '',
      pathBytes: failure.PathBase64 ? base64ToBytes(failure.PathBase64) : null,
      error: failure.Error as ApiError,
      message: failure.Message ?? '',
    })),
    error: data.Error ?? null,
    createdUtc: new Date(data.CreatedUtc),
    completedUtc: data.CompletedUtc ? new Date(data.CompletedUtc) : null,
  };
}

/** Map a `FileWriteResult`. */
export function toFileWriteResult(data: Record<string, any>): FileWriteResult {
  return {
    objectId: data.ObjectId ?? 0,
    offset: data.Offset ?? 0,
    bytesWritten: data.BytesWritten ?? 0,
    sizeBytes: data.SizeBytes ?? 0,
    committed: data.Committed ?? false,
    writeVerifier: data.WriteVerifier ?? '',
    changeCounter: data.ChangeCounter ?? 0,
    versionId: data.VersionId ?? 'null',
  };
}

/** Map a `FileCommitResponse`. */
export function toFileCommitResponse(data: Record<string, any>): FileCommitResponse {
  return {
    objectId: data.ObjectId ?? 0,
    committed: data.Committed ?? true,
    writeVerifier: data.WriteVerifier ?? '',
    changeCounter: data.ChangeCounter ?? 0,
    versionId: data.VersionId ?? 'null',
    sizeBytes: data.SizeBytes ?? 0,
  };
}

/** Map a byte read: the fields of a `FileDataRead` and the bytes. */
export function toFileReadResult(result: Record<string, any>, data: Uint8Array | null, offset: number): FileReadResult {
  const bytes = data ?? new Uint8Array();
  return {
    data: bytes,
    eof: result.Eof ?? false,
    etag: result.ETag ?? null,
    objectId: result.ObjectId ?? 0,
    offset: typeof result.Offset === 'number' ? result.Offset : offset,
    changeCounter: typeof result.ChangeCounter === 'number' ? result.ChangeCounter : null,
    sizeBytes: typeof result.SizeBytes === 'number' ? result.SizeBytes : null,
  };
}

/**
 * The `FileDataRead` fields of a REST byte read, from its headers: `x-pepperx-eof`, `ETag`, `x-pepperx-change-counter`,
 * and `x-pepperx-object-id`.
 */
export function restDataReadResult(headers: Headers, bytesRead: number): Record<string, any> {
  const number = (name: string): number | undefined => {
    const text = headers.get(name);
    if (text == null || text === '') return undefined;
    const value = Number(text);
    return Number.isFinite(value) ? value : undefined;
  };
  return {
    ObjectId: number('x-pepperx-object-id'),
    BytesRead: bytesRead,
    Eof: (headers.get('x-pepperx-eof') ?? '').toLowerCase() === 'true',
    ETag: headers.get('ETag'),
    ChangeCounter: number('x-pepperx-change-counter'),
  };
}

/** The wire body of a {@link FileEntryQuery}, with only the fields set. */
export function fileEntryQueryToWire(query: FileEntryQuery = {}): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (query.maxResults != null) body.MaxResults = query.maxResults;
  if (query.continuationToken != null) body.ContinuationToken = query.continuationToken;
  if (query.skip != null) body.Skip = query.skip;
  if (query.prefix != null) body.Prefix = query.prefix;
  if (query.includeAttributes) body.IncludeAttributes = true;
  return body;
}

/** The wire body of a {@link FileEntryCreateRequest}. */
export function fileEntryCreateToWire(request: FileEntryCreateRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {
    ...keyToWire(request.name, 'Name'),
    ...keyToWire(request.path, 'Path'),
    Kind: request.kind ?? 'File',
  };
  if (request.createParents) body.CreateParents = true;
  if (request.symlinkTarget != null) body.SymlinkTarget = request.symlinkTarget;
  if (request.deviceMajor != null) body.DeviceMajor = request.deviceMajor;
  if (request.deviceMinor != null) body.DeviceMinor = request.deviceMinor;
  if (request.mode != null) body.Mode = request.mode;
  if (request.uid != null) body.Uid = request.uid;
  if (request.gid != null) body.Gid = request.gid;
  if (request.exclusive != null) body.Exclusive = request.exclusive;
  return body;
}

/** The wire body of a {@link FileObjectUpdate}, with only the fields set. */
export function fileObjectUpdateToWire(update: FileObjectUpdate): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (update.mode !== undefined) body.Mode = update.mode;
  if (update.uid !== undefined) body.Uid = update.uid;
  if (update.gid !== undefined) body.Gid = update.gid;
  if (update.sizeBytes !== undefined) body.SizeBytes = update.sizeBytes;
  if (update.accessedUtc !== undefined) body.AccessedUtc = toWireTime(update.accessedUtc);
  if (update.modifiedUtc !== undefined) body.ModifiedUtc = toWireTime(update.modifiedUtc);
  if (update.modifiedToServerTime) body.ModifiedToServerTime = true;
  if (update.dosAttributes !== undefined) body.DosAttributes = update.dosAttributes;
  return body;
}

/** The wire body of a {@link FileRenameRequest}. */
export function fileRenameToWire(request: FileRenameRequest): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (request.sourceParentId != null) body.SourceParentId = request.sourceParentId;
  Object.assign(body, keyToWire(request.sourceName, 'SourceName'));
  if (request.sourcePath != null) body.SourcePath = request.sourcePath;
  if (request.targetParentId != null) body.TargetParentId = request.targetParentId;
  Object.assign(body, keyToWire(request.targetName, 'TargetName'));
  if (request.targetPath != null) body.TargetPath = request.targetPath;
  body.Replace = request.replace ?? false;
  return body;
}

/** The wire body of a delete or a zip archive: `{ Entries: [...] }`. */
export function fileEntriesToWire(entries: readonly (FileName | FileEntryReference)[]): Record<string, unknown> {
  return {
    Entries: entries.map((entry) => {
      if (typeof entry === 'string' || entry instanceof Uint8Array) return keyToWire(entry, 'Path');
      const body: Record<string, unknown> = {};
      if (entry.parentId != null && entry.parentId !== 'root') body.ParentId = entry.parentId;
      Object.assign(body, keyToWire(entry.name, 'Name'), keyToWire(entry.path, 'Path'));
      if (entry.expectKind != null) body.ExpectKind = entry.expectKind;
      return body;
    }),
  };
}

/** The wire body of a {@link FileLinkRequest}. */
export function fileLinkToWire(request: FileLinkRequest): Record<string, unknown> {
  const body: Record<string, unknown> = { ObjectId: request.objectId };
  if (request.targetParentId != null) body.TargetParentId = request.targetParentId;
  Object.assign(body, keyToWire(request.targetName, 'TargetName'));
  if (request.targetPath != null) body.TargetPath = request.targetPath;
  return body;
}

/** The query parameter for a name or path: `field=<text>` or `fieldBase64=<base64>`. */
export function fileNameToQuery(field: string, value: FileName): string {
  if (value instanceof Uint8Array && value.length > 0) {
    return `${field}Base64=${encodeURIComponent(bytesToBase64(value))}`;
  }
  const text = value instanceof Uint8Array ? '' : value;
  assertTextKey(text);
  return `${field}=${encodeURIComponent(text)}`;
}

/** The base path of a container's filesystem routes. */
export function fsPath(container: string): string {
  return `/v1.0/containers/${encodeURIComponent(container)}/fs`;
}

/** The route of an object: `.../fs/objects/{id}`. */
export function fsObjectPath(container: string, objectId: FileObjectId): string {
  return `${fsPath(container)}/objects/${objectRef(objectId)}`;
}

function objectRef(objectId: FileObjectId): string {
  if (objectId === 'root') return 'root';
  if (!Number.isSafeInteger(objectId) || objectId <= 0) {
    throw new TypeError(`An object ID is a positive whole number or 'root'; got ${String(objectId)}.`);
  }
  return String(objectId);
}

const utf8 = new TextEncoder();

function toBytes(data: Uint8Array | string): Uint8Array {
  return typeof data === 'string' ? utf8.encode(data) : data;
}

// --------------------------------------------------------------------- client

/**
 * The node filesystem methods shared by {@link PepperXClient} and {@link PepperXWebsocketClient}. `Read*` and
 * `Resolve*` resolve null for a 404, `removeEntry` resolves false; every other failure throws a typed error.
 */
export abstract class PepperXFileClient extends PepperXDataTypeClient {
  /** Send one filesystem request. With `nullWhenMissing`, a 404 resolves null; other failures throw. */
  protected abstract sendFile(request: FileRequest, nullWhenMissing?: boolean): Promise<FileResponse | null>;

  /**
   * Resolve a path to its entry and object (`GET .../fs/resolve`, the `FileResolve` operation), or null when a part of
   * the path does not exist. The empty path is the root.
   * @throws {NotADirectoryError} When a part in the middle is a file.
   */
  async resolvePath(container: string, path: FileName, options: ResolvePathOptions = {}): Promise<FileResolution | null> {
    const follow = options.followSymlinks ?? false;
    const response = await this.sendFile({
      method: 'GET',
      path: `${fsPath(container)}/resolve?${fileNameToQuery('path', path)}` + (follow ? '&followSymlinks=true' : ''),
      operation: 'FileResolve',
      container,
      websocketBody: { ...keyToWire(path, 'Path'), FollowSymlinks: follow },
    }, true);
    return response ? toFileResolution(response.result) : null;
  }

  /** Read an object's attributes (`GET .../fs/objects/{id}`), or null when the ID names nothing. */
  async readFileObject(container: string, objectId: FileObjectId): Promise<FileObject | null> {
    const response = await this.sendFile({
      method: 'GET',
      path: fsObjectPath(container, objectId),
      operation: 'FileObjectRead',
      container,
      websocketBody: { ObjectId: objectId },
    }, true);
    return response ? toFileObject(response.result) : null;
  }

  /**
   * Change an object's attributes, truncate, or extend it (`PATCH .../fs/objects/{id}`).
   * @param ifMatch Change only if the object's ETag is this one.
   * @throws {StaleObjectError} When the ID names nothing.
   * @throws {PreconditionFailedError} When `ifMatch` does not match.
   */
  async updateFileAttributes(
    container: string,
    objectId: FileObjectId,
    update: FileObjectUpdate,
    ifMatch?: string | null,
  ): Promise<FileObject> {
    const body = fileObjectUpdateToWire(update);
    const websocketBody: Record<string, unknown> = { ObjectId: objectId, ...body };
    if (ifMatch != null) websocketBody.IfMatch = ifMatch;
    const response = await this.sendFile({
      method: 'PATCH',
      path: fsObjectPath(container, objectId),
      operation: 'FileAttributesUpdate',
      container,
      body,
      websocketBody,
      headers: ifMatch != null ? { 'If-Match': ifMatch } : undefined,
    });
    return toFileObject(response!.result);
  }

  /**
   * List one page of a folder (`POST .../fs/objects/{id}/entries/enumerate`, the `FileEntryList` operation).
   * @throws {NotADirectoryError} When the ID names a file.
   */
  async enumerateEntries(
    container: string,
    folderId: FileObjectId,
    query: FileEntryQuery = {},
  ): Promise<EnumerationResult<FileEntry>> {
    const body = fileEntryQueryToWire(query);
    const response = await this.sendFile({
      method: 'POST',
      path: `${fsObjectPath(container, folderId)}/entries/enumerate`,
      operation: 'FileEntryList',
      container,
      body,
      websocketBody: { ObjectId: folderId, ...body },
    });
    return toPage(response!.result, toFileEntry);
  }

  /** Every entry of a folder that matches the query, across pages, following `continuationToken`. */
  async *allEntries(
    container: string,
    folderId: FileObjectId,
    query: FileEntryQuery = {},
  ): AsyncGenerator<FileEntry, void, undefined> {
    let page: FileEntryQuery = { ...query };
    for (;;) {
      const result = await this.enumerateEntries(container, folderId, page);
      yield* result.objects;
      if (result.endOfResults || result.objects.length === 0) return;
      page = result.continuationToken
        ? { ...page, skip: undefined, continuationToken: result.continuationToken }
        : { ...page, skip: (page.skip ?? 0) + result.objects.length, continuationToken: null };
    }
  }

  /**
   * Create a file (empty), folder, or link in a folder (`POST .../fs/objects/{id}/entries`). With `exclusive: false`
   * an existing entry of the same kind is returned.
   * @throws {AlreadyExistsError} When the name exists (and `exclusive` is not false).
   * @throws {NameCaseConflictError} When a case-insensitive container holds the name in another case.
   */
  async createEntry(container: string, parentId: FileObjectId, request: FileEntryCreateRequest): Promise<FileEntry> {
    const body = fileEntryCreateToWire(request);
    const response = await this.sendFile({
      method: 'POST',
      path: `${fsObjectPath(container, parentId)}/entries`,
      operation: 'FileEntryCreate',
      container,
      body,
      websocketBody: { ObjectId: parentId, ...body },
    });
    return toFileEntry(response!.result);
  }

  /** Create a folder and every missing folder above it (`mkdir -p`); an existing folder is returned as it is. */
  createDirectories(container: string, path: FileName, options: { mode?: string } = {}): Promise<FileEntry> {
    return this.createEntry(container, 'root', {
      path,
      kind: 'Directory',
      createParents: true,
      exclusive: false,
      mode: options.mode,
    });
  }

  /**
   * Remove a name from a folder (`DELETE .../fs/objects/{id}/entries?name=`). Resolves false when the name did not
   * exist.
   * @param expectKind Refuse the other kind (`IsADirectoryError` or `NotADirectoryError`).
   * @throws {PepperXError} `NotEmpty` for a folder that is not empty.
   */
  async removeEntry(
    container: string,
    parentId: FileObjectId,
    name: FileName,
    expectKind?: 'File' | 'Directory' | null,
  ): Promise<boolean> {
    const websocketBody: Record<string, unknown> = { ObjectId: parentId, ...keyToWire(name, 'Name') };
    if (expectKind != null) websocketBody.ExpectKind = expectKind;
    const response = await this.sendFile({
      method: 'DELETE',
      path: `${fsObjectPath(container, parentId)}/entries?${fileNameToQuery('name', name)}` +
        (expectKind != null ? `&expectKind=${expectKind}` : ''),
      operation: 'FileEntryDelete',
      container,
      websocketBody,
    }, true);
    return response !== null;
  }

  /**
   * Rename or move a name (`POST .../fs/rename`).
   * @throws {AlreadyExistsError} When the target exists and `replace` is not set.
   * @throws {RenameCycleError} When a folder would move below itself.
   */
  async rename(container: string, request: FileRenameRequest): Promise<FileRenameResult> {
    const body = fileRenameToWire(request);
    const response = await this.sendFile({
      method: 'POST',
      path: `${fsPath(container)}/rename`,
      operation: 'FileRename',
      container,
      body,
      websocketBody: body,
    });
    return toFileRenameResult(response!.result);
  }

  /** Rename or move by path: `rename` with `sourcePath` and `targetPath`. */
  renamePath(container: string, sourcePath: string, targetPath: string, replace = false): Promise<FileRenameResult> {
    return this.rename(container, { sourcePath, targetPath, replace });
  }

  /**
   * Delete files, links, and folders with everything in them (`POST .../fs/delete`). The delete goes on in the server by
   * itself; the answer comes when it has ended, or after 2 seconds with `state` `Queued` or `Running`: then use
   * {@link waitForFileDelete}. A name that cannot be deleted is left and listed in `failures`, and everything else goes.
   * @param entries 1 to 1000 paths, or references by folder and name.
   * @throws {PepperXError} When an entry is malformed or is the root folder. Nothing is deleted.
   */
  async deleteFiles(container: string, entries: readonly (FileName | FileEntryReference)[]): Promise<FileDeleteStatus> {
    const body = fileEntriesToWire(entries);
    const response = await this.sendFile({
      method: 'POST',
      path: `${fsPath(container)}/delete`,
      operation: 'FileDelete',
      container,
      body,
      websocketBody: body,
    });
    return toFileDeleteStatus(response!.result);
  }

  /** How far a delete is (`GET .../fs/delete/{jobId}`), or null when the container has no such delete. */
  async readFileDelete(container: string, jobId: string): Promise<FileDeleteStatus | null> {
    const response = await this.sendFile({
      method: 'GET',
      path: `${fsPath(container)}/delete/${encodeURIComponent(jobId)}`,
      operation: 'FileDeleteRead',
      container,
      websocketBody: { JobId: jobId },
    }, true);
    return response ? toFileDeleteStatus(response.result) : null;
  }

  /**
   * Stop a delete (`DELETE .../fs/delete/{jobId}`), within about a second. What is deleted stays deleted, and the rest
   * stays. One that has ended is returned as it is.
   */
  async cancelFileDelete(container: string, jobId: string): Promise<FileDeleteStatus> {
    const response = await this.sendFile({
      method: 'DELETE',
      path: `${fsPath(container)}/delete/${encodeURIComponent(jobId)}`,
      operation: 'FileDeleteCancel',
      container,
      websocketBody: { JobId: jobId },
    });
    return toFileDeleteStatus(response!.result);
  }

  /**
   * Read a delete until it has ended: `Completed`, `Cancelled`, or `Failed`. Check `state` and `failed`.
   * @throws {Error} With `name` `TimeoutError` when the delete has not ended in time. It goes on.
   * @throws {PepperXError} With status 404 when the container has no such delete.
   */
  async waitForFileDelete(container: string, jobId: string, options: WaitForFileDeleteOptions = {}): Promise<FileDeleteStatus> {
    const interval = options.pollIntervalMs ?? 1000;
    if (!(interval > 0)) throw new RangeError('pollIntervalMs must be positive.');
    if (options.timeoutMs != null && !(options.timeoutMs >= 0)) throw new RangeError('timeoutMs must not be negative.');
    const deadline = options.timeoutMs == null ? Infinity : Date.now() + options.timeoutMs;
    for (;;) {
      const status = await this.readFileDelete(container, jobId);
      if (!status) throw createPepperXError('NotFound', 404, `The container has no delete '${jobId}'.`);
      options.onProgress?.(status);
      if (status.state !== 'Queued' && status.state !== 'Running') return status;
      const left = deadline - Date.now();
      if (left <= 0) {
        const error = new Error(`Delete '${jobId}' is still ${status.state} after ${options.timeoutMs} ms.`);
        error.name = 'TimeoutError';
        throw error;
      }
      await new Promise((resolve) => setTimeout(resolve, Math.min(interval, left)));
    }
  }

  /**
   * Give a file another name (`POST .../fs/link`). Durable mode only.
   * @throws {IsADirectoryError} For a folder.
   * @throws {TooManyLinksError} Past `Files.MaxLinkCount`.
   */
  async link(container: string, request: FileLinkRequest): Promise<FileEntry> {
    const body = fileLinkToWire(request);
    const response = await this.sendFile({
      method: 'POST',
      path: `${fsPath(container)}/link`,
      operation: 'FileLink',
      container,
      body,
      websocketBody: body,
    });
    return toFileEntry(response!.result);
  }

  /**
   * Read up to `count` bytes of a file from `offset` (`GET .../fs/objects/{id}/data?offset=&count=`, the `FileDataRead`
   * operation). A read past the end resolves zero bytes with `eof` true. Resolves null when the ID names nothing.
   * @param count Most bytes; omit for the server's limit.
   * @throws {IsADirectoryError} For a folder.
   */
  async readFile(container: string, objectId: FileObjectId, offset = 0, count?: number): Promise<FileReadResult | null> {
    const websocketBody: Record<string, unknown> = { ObjectId: objectId, Offset: offset };
    if (count != null) websocketBody.Count = count;
    const response = await this.sendFile({
      method: 'GET',
      path: `${fsObjectPath(container, objectId)}/data?offset=${offset}` + (count != null ? `&count=${count}` : ''),
      operation: 'FileDataRead',
      container,
      websocketBody,
      binaryResponse: true,
    }, true);
    return response ? toFileReadResult(response.result, response.data, offset) : null;
  }

  /**
   * Write bytes at an offset of a file (`PUT .../fs/objects/{id}/data?offset=&stable=`); past the end leaves a hole.
   * Text is written as UTF-8.
   * @throws {WriteBufferFullError} When the controller's write-back buffer is full; retry after `retryAfter` seconds.
   * @throws {LockConflictError} When a file client holds a conflicting byte-range lock.
   */
  async writeFile(
    container: string,
    objectId: FileObjectId,
    offset: number,
    data: Uint8Array | string,
    options: FileWriteOptions = {},
  ): Promise<FileWriteResult> {
    const stable = options.stable ?? true;
    const websocketBody: Record<string, unknown> = { ObjectId: objectId, Offset: offset, Stable: stable };
    if (options.ifMatch != null) websocketBody.IfMatch = options.ifMatch;
    const response = await this.sendFile({
      method: 'PUT',
      path: `${fsObjectPath(container, objectId)}/data?offset=${offset}&stable=${stable}`,
      operation: 'FileDataWrite',
      container,
      websocketBody,
      data: toBytes(data),
      headers: options.ifMatch != null ? { 'If-Match': options.ifMatch } : undefined,
    });
    return toFileWriteResult(response!.result);
  }

  /** Commit this controller's buffered writes of a file (`POST .../fs/objects/{id}/commit`). */
  async commitFile(container: string, objectId: FileObjectId): Promise<FileCommitResponse> {
    const response = await this.sendFile({
      method: 'POST',
      path: `${fsObjectPath(container, objectId)}/commit`,
      operation: 'FileCommit',
      container,
      websocketBody: { ObjectId: objectId },
    });
    return toFileCommitResponse(response!.result);
  }

  /**
   * Make the file at a path hold exactly `data`: create it when missing (and its folders with `createParents`), cut an
   * existing longer file to the new length, then write from offset 0.
   * @throws {NotADirectoryError} When a part of the path is a file.
   * @throws {AlreadyExistsError} When the path names a folder or a link.
   */
  async writeFileByPath(
    container: string,
    path: FileName,
    data: Uint8Array | string,
    options: FileWriteByPathOptions = {},
  ): Promise<FileWriteResult> {
    const bytes = toBytes(data);
    const entry = await this.createEntry(container, 'root', {
      path,
      kind: 'File',
      createParents: options.createParents ?? false,
      exclusive: false,
      mode: options.mode,
    });
    let size = entry.attributes?.sizeBytes ?? null;
    if (size == null) size = (await this.readFileObject(container, entry.objectId))?.sizeBytes ?? 0;
    if (size > bytes.length) await this.updateFileAttributes(container, entry.objectId, { sizeBytes: bytes.length });
    return this.writeFile(container, entry.objectId, 0, bytes, { stable: options.stable ?? true });
  }

  /**
   * Read bytes of the file at a path, following links: `resolvePath` then `readFile`. Resolves null when the path does
   * not exist.
   */
  async readFileByPath(container: string, path: FileName, offset = 0, count?: number): Promise<FileReadResult | null> {
    const resolved = await this.resolvePath(container, path, { followSymlinks: true });
    if (resolved == null) return null;
    return this.readFile(container, resolved.object.objectId, offset, count);
  }
}
