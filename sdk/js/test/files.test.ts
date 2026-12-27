/**
 * Unit tests for the node filesystem API (`/v1.0/containers/{container}/fs`): `sdk/fixtures/files/filesystem.json` over a
 * fake `fetch` and a fake WebSocket. No node is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import {
  AlreadyExistsError,
  InvalidKeyError,
  IsADirectoryError,
  LockConflictError,
  NameCaseConflictError,
  NotADirectoryError,
  NotAFileError,
  PepperXClient,
  PepperXError,
  PepperXFileClient,
  PepperXWebsocketClient,
  RenameCycleError,
  ShareModeConflictError,
  StaleObjectError,
  TooManyLinksError,
  WriteBufferFullError,
  classifyError,
  createPepperXError,
  fileEntryCreateToWire,
  fileNameToQuery,
  fileObjectUpdateToWire,
  fileRenameToWire,
  toFileEntry,
  toFileObject,
} from '../src/index.js';
import type { FileEntry, FileObject, WebSocketLike } from '../src/index.js';

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/files/filesystem.json', import.meta.url), 'utf-8')) as {
  fileObject: Record<string, any>;
  fileEntryPage: Record<string, any>;
  folderSnapshots: Record<string, any>[];
  snapshotFile: Record<string, any>;
  snapshotFileList: Record<string, any>;
  fileEntryLastPage: Record<string, any>;
  resolution: Record<string, any>;
  renameResult: Record<string, any>;
  deleteStatus: Record<string, any>;
  writeResult: Record<string, any>;
  commitResponse: Record<string, any>;
  errors: Record<string, Record<string, any>>;
};

const FS = '/v1.0/containers/shop/fs';

const ERROR_TYPES: Record<string, new (...args: any[]) => PepperXError> = {
  StaleObject: StaleObjectError,
  AlreadyExists: AlreadyExistsError,
  NotADirectory: NotADirectoryError,
  IsADirectory: IsADirectoryError,
  NotAFile: NotAFileError,
  RenameCycle: RenameCycleError,
  NotEmpty: PepperXError,
  LockConflict: LockConflictError,
  InvalidKey: InvalidKeyError,
};

// ------------------------------------------------------------------ transports

interface Captured {
  method: string;
  path: string;
  headers: Record<string, string>;
  body: any;
  bytes: Uint8Array | null;
}

function restClient(captured: Captured[], respond: (request: Captured, index: number) => Response): PepperXClient {
  const fetch = (async (input: string, init?: RequestInit) => {
    const url = new URL(input);
    const headers = (init?.headers ?? {}) as Record<string, string>;
    const raw = init?.body;
    const request: Captured = {
      method: init?.method ?? 'GET',
      path: url.pathname + url.search,
      headers,
      body: typeof raw === 'string' ? JSON.parse(raw) : null,
      bytes: raw instanceof Uint8Array ? raw : null,
    };
    captured.push(request);
    return respond(request, captured.length - 1);
  }) as unknown as typeof globalThis.fetch;
  return new PepperXClient('http://test', { fetch });
}

const json = (body: unknown, status = 200, headers: Record<string, string> = {}) =>
  new Response(status === 204 ? null : JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json', ...headers },
  });

const errorResponse = (code: string, headers: Record<string, string> = {}) => json(FIXTURE.errors[code], FIXTURE.errors[code].StatusCode, headers);

const bytesResponse = (data: Uint8Array, headers: Record<string, string>) =>
  new Response(data as BodyInit, { status: 200, headers: { 'content-type': 'application/octet-stream', ...headers } });

/** A connected WebSocket client whose requests are answered in process. */
async function websocketClient(sent: any[], respond: (request: any, index: number) => Record<string, any>): Promise<PepperXWebsocketClient> {
  class FakeSocket implements WebSocketLike {
    private readonly listeners = new Map<string, (event: any) => void>();
    constructor() {
      queueMicrotask(() => this.listeners.get('open')?.({}));
    }
    addEventListener(type: string, listener: (event: any) => void): void {
      this.listeners.set(type, listener);
    }
    send(data: string): void {
      const request = JSON.parse(data);
      sent.push(request);
      const reply = { Type: 'Response', RequestId: request.RequestId, ...respond(request, sent.length - 1) };
      queueMicrotask(() => this.listeners.get('message')?.({ data: JSON.stringify(reply) }));
    }
    close(): void {
      this.listeners.get('close')?.({});
    }
  }
  const client = new PepperXWebsocketClient('ws://test/', { WebSocketImpl: FakeSocket });
  await client.connect();
  return client;
}

const ok = (result: unknown, status = 200, extra: Record<string, unknown> = {}) => ({ Success: true, StatusCode: status, Result: result, ...extra });
const failed = (error: Record<string, any>) => ({ Success: false, StatusCode: error.StatusCode, Error: error });

// ---------------------------------------------------------------------- checks

function checkFileObject(actual: FileObject, wire: Record<string, any>): void {
  expect(actual).toMatchObject({
    objectId: wire.ObjectId,
    containerName: wire.ContainerName,
    kind: wire.Kind,
    sizeBytes: wire.SizeBytes,
    contentType: wire.ContentType,
    etag: wire.ETag,
    versionId: wire.VersionId,
    symlinkTarget: null,
    valueType: null,
  });
  const attributes = wire.FileAttributes;
  expect(actual.fileAttributes).toMatchObject({
    objectId: attributes.ObjectId,
    kind: attributes.Kind,
    mode: attributes.Mode,
    uid: attributes.Uid,
    gid: attributes.Gid,
    linkCount: attributes.LinkCount,
    modifiedUtc: new Date(attributes.ModifiedUtc),
    changeCounter: attributes.ChangeCounter,
  });
}

function checkEntries(actual: FileEntry[], page: Record<string, any>): void {
  const wire = page.Objects as Record<string, any>[];
  expect(actual).toHaveLength(wire.length);
  actual.forEach((entry, i) => {
    expect(entry.name).toBe(wire[i].Name);
    expect(entry.nameBytes).toEqual(new TextEncoder().encode(wire[i].Name));
    expect(entry.path).toBe(wire[i].Path);
    expect(entry.objectId).toBe(wire[i].ObjectId);
    expect(entry.kind).toBe(wire[i].Kind);
    if (wire[i].Attributes == null) {
      expect(entry.attributes).toBeNull();
    } else {
      expect(entry.attributes).toMatchObject({
        mode: wire[i].Attributes.Mode,
        linkCount: wire[i].Attributes.LinkCount,
        sizeBytes: wire[i].Attributes.SizeBytes,
        changeCounter: wire[i].Attributes.ChangeCounter,
        symlinkTarget: null,
        valueType: null,
      });
    }
  });
}

// ------------------------------------------------------------------------ REST

describe('filesystem over REST', () => {
  it('is a PepperXFileClient', () => {
    expect(new PepperXClient('http://test', { fetch: (async () => json({})) as any })).toBeInstanceOf(PepperXFileClient);
  });

  it('resolvePath sends the path and maps the resolution', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.resolution));
    const resolved = await client.resolvePath('shop', 'reports/2026/q1.csv');
    expect(captured[0]).toMatchObject({ method: 'GET', path: `${FS}/resolve?path=reports%2F2026%2Fq1.csv`, body: null });
    expect(resolved).not.toBeNull();
    expect(resolved!.path).toBe('reports/2026/q1.csv');
    expect(resolved!.parentId).toBe(77);
    expect(resolved!.name).toBe('q1.csv');
    checkFileObject(resolved!.object, FIXTURE.resolution.Object);
  });

  it('resolvePath follows links when asked, sends bytes as pathBase64, and resolves null on 404', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (_r, i) =>
      i < 2 ? json(FIXTURE.resolution) : json({ Error: 'NotFound', Message: 'missing', StatusCode: 404, Context: { ResolvedPath: 'reports', MissingName: '2026' } }, 404),
    );
    await client.resolvePath('shop', 'a b', { followSymlinks: true });
    await client.resolvePath('shop', new Uint8Array([0xff, 0x61]));
    expect(await client.resolvePath('shop', 'reports/2026')).toBeNull();
    expect(captured[0].path).toBe(`${FS}/resolve?path=a%20b&followSymlinks=true`);
    expect(captured[1].path).toBe(`${FS}/resolve?pathBase64=%2F2E%3D`);
  });

  it('resolvePath throws NotADirectoryError for a file in the middle', async () => {
    const client = restClient([], () => errorResponse('NotADirectory'));
    await expect(client.resolvePath('shop', 'reports/2026/q1.csv/x')).rejects.toBeInstanceOf(NotADirectoryError);
  });

  it('readFileObject maps the object, accepts root, and resolves null for a stale ID', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (_r, i) => (i === 0 ? json(FIXTURE.fileObject) : i === 1 ? json(FIXTURE.fileObject) : errorResponse('StaleObject')));
    checkFileObject((await client.readFileObject('shop', 4182))!, FIXTURE.fileObject);
    expect((await client.readFileObject('shop', 4182))!.fileAttributes!.dosAttributes).toEqual(['Archive']);
    expect(await client.readFileObject('shop', 'root')).toBeNull();
    expect(captured.map((c) => `${c.method} ${c.path}`)).toEqual([
      `GET ${FS}/objects/4182`,
      `GET ${FS}/objects/4182`,
      `GET ${FS}/objects/root`,
    ]);
  });

  it('refuses an object ID that is not a positive whole number', async () => {
    const client = restClient([], () => json(FIXTURE.fileObject));
    await expect(client.readFileObject('shop', 0)).rejects.toBeInstanceOf(TypeError);
    await expect(client.readFileObject('shop', 1.5)).rejects.toBeInstanceOf(TypeError);
  });

  it('updateFileAttributes patches with If-Match and only the fields set', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.fileObject));
    const updated = await client.updateFileAttributes(
      'shop',
      4182,
      { sizeBytes: 0, mode: '0600', modifiedUtc: new Date('2026-12-23T10:00:00Z'), modifiedToServerTime: true, dosAttributes: [] },
      '"c-43"',
    );
    expect(captured[0]).toMatchObject({ method: 'PATCH', path: `${FS}/objects/4182` });
    expect(captured[0].headers['If-Match']).toBe('"c-43"');
    expect(captured[0].body).toEqual({
      Mode: '0600',
      SizeBytes: 0,
      ModifiedUtc: '2026-12-23T10:00:00.000Z',
      ModifiedToServerTime: true,
      DosAttributes: [],
    });
    checkFileObject(updated, FIXTURE.fileObject);

    await client.updateFileAttributes('shop', 4182, { uid: 1001 });
    expect(captured[1].headers['If-Match']).toBeUndefined();
    expect(captured[1].body).toEqual({ Uid: 1001 });
  });

  it('updateFileAttributes throws StaleObjectError and PreconditionFailed', async () => {
    const client = restClient([], (_r, i) =>
      i === 0 ? errorResponse('StaleObject') : json({ Error: 'PreconditionFailed', Message: 'no', StatusCode: 412 }, 412),
    );
    const stale = await client.updateFileAttributes('shop', 4182, { mode: '0600' }).catch((e) => e);
    expect(stale).toBeInstanceOf(StaleObjectError);
    expect(stale.objectId).toBe(4182);
    expect(stale.statusCode).toBe(404);
    const precondition = await client.updateFileAttributes('shop', 4182, { mode: '0600' }, '"c-1"').catch((e) => e);
    expect(precondition.errorType).toBe('PreconditionFailed');
  });

  it('enumerateEntries posts the query and maps the page', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.fileEntryPage));
    const page = await client.enumerateEntries('shop', 77, { maxResults: 2, prefix: 'q', includeAttributes: true });
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/objects/77/entries/enumerate` });
    expect(captured[0].body).toEqual({ MaxResults: 2, Prefix: 'q', IncludeAttributes: true });
    expect(page.continuationToken).toBe(FIXTURE.fileEntryPage.ContinuationToken);
    expect(page.endOfResults).toBe(false);
    expect(page.totalRecords).toBe(FIXTURE.fileEntryPage.TotalRecords);
    checkEntries(page.objects, FIXTURE.fileEntryPage);

    await client.enumerateEntries('shop', 'root');
    expect(captured[1].path).toBe(`${FS}/objects/root/entries/enumerate`);
    expect(captured[1].body).toEqual({});
  });

  it('allEntries follows the continuation token and keeps the query', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (_r, i) => json(i === 0 ? FIXTURE.fileEntryPage : FIXTURE.fileEntryLastPage));
    const query = { maxResults: 2, includeAttributes: true };
    const all: FileEntry[] = [];
    for await (const entry of client.allEntries('shop', 77, query)) all.push(entry);
    expect(all.map((e) => e.name)).toEqual(['drafts', 'q1-summary.pdf', 'q1.csv']);
    expect(captured).toHaveLength(2);
    expect(captured[0].body).toEqual({ MaxResults: 2, IncludeAttributes: true });
    expect(captured[1].body).toEqual({ MaxResults: 2, IncludeAttributes: true, ContinuationToken: FIXTURE.fileEntryPage.ContinuationToken });
    expect(query).toEqual({ maxResults: 2, includeAttributes: true });
  });

  it('allEntries falls back to skip when a page has no token, and stops on an empty page', async () => {
    const captured: Captured[] = [];
    const first = { ...FIXTURE.fileEntryPage, ContinuationToken: null };
    const client = restClient(captured, (_r, i) => json(i === 0 ? first : { ...FIXTURE.fileEntryLastPage, Objects: [], EndOfResults: false }));
    const names: (string | null)[] = [];
    for await (const entry of client.allEntries('shop', 77)) names.push(entry.name);
    expect(names).toEqual(['drafts', 'q1-summary.pdf']);
    expect(captured[1].body).toEqual({ Skip: 2 });
  });

  it('enumerateEntries throws NotADirectoryError for a file', async () => {
    const client = restClient([], () => errorResponse('NotADirectory'));
    await expect(client.enumerateEntries('shop', 4182)).rejects.toBeInstanceOf(NotADirectoryError);
  });

  it('createEntry posts the request and maps the entry', async () => {
    const captured: Captured[] = [];
    const entry = FIXTURE.fileEntryPage.Objects[0];
    const client = restClient(captured, () => json(entry, 201));
    const created = await client.createEntry('shop', 77, { name: 'drafts', kind: 'Directory', mode: '0750', uid: 1000, gid: 1000 });
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/objects/77/entries` });
    expect(captured[0].body).toEqual({ Name: 'drafts', Kind: 'Directory', Mode: '0750', Uid: 1000, Gid: 1000 });
    checkEntries([created], { Objects: [entry] });

    await client.createEntry('shop', 'root', { path: 'reports/2026/latest', kind: 'Symlink', symlinkTarget: 'q1.csv', createParents: true, exclusive: false });
    expect(captured[1].path).toBe(`${FS}/objects/root/entries`);
    expect(captured[1].body).toEqual({ Path: 'reports/2026/latest', Kind: 'Symlink', SymlinkTarget: 'q1.csv', CreateParents: true, Exclusive: false });

    await client.createEntry('shop', 77, { name: new Uint8Array([0xff]) });
    expect(captured[2].body).toEqual({ NameBase64: '/w==', Kind: 'File' });

    await client.createEntry('shop', 77, { name: 'null', kind: 'CharacterDevice', deviceMajor: 1, deviceMinor: 3 });
    expect(captured[3].body).toEqual({ Name: 'null', Kind: 'CharacterDevice', DeviceMajor: 1, DeviceMinor: 3 });
  });

  it('createEntry throws AlreadyExistsError with the existing object ID, and NameCaseConflictError', async () => {
    const client = restClient([], (_r, i) =>
      i === 0 ? errorResponse('AlreadyExists') : json({ Error: 'NameCaseConflict', Message: 'case', StatusCode: 409 }, 409),
    );
    const exists = await client.createEntry('shop', 77, { name: 'q1.csv' }).catch((e) => e);
    expect(exists).toBeInstanceOf(AlreadyExistsError);
    expect(exists.objectId).toBe(4182);
    await expect(client.createEntry('shop', 77, { name: 'Q1.csv' })).rejects.toBeInstanceOf(NameCaseConflictError);
  });

  it('createDirectories creates the path and its parents, keeping an existing folder', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.fileEntryPage.Objects[0], 200));
    const entry = await client.createDirectories('shop', 'reports/2026/drafts', { mode: '0750' });
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/objects/root/entries` });
    expect(captured[0].body).toEqual({ Path: 'reports/2026/drafts', Kind: 'Directory', CreateParents: true, Exclusive: false, Mode: '0750' });
    expect(entry.kind).toBe('Directory');
  });

  it('removeEntry deletes by name, sends expectKind and nameBase64, and resolves false on 404', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (_r, i) => (i < 2 ? json(null, 204) : json({ Error: 'NotFound', Message: 'gone', StatusCode: 404 }, 404)));
    expect(await client.removeEntry('shop', 77, 'q1 final.csv', 'File')).toBe(true);
    expect(await client.removeEntry('shop', 'root', new Uint8Array([0xfe, 0x00]))).toBe(true);
    expect(await client.removeEntry('shop', 77, 'q1.csv')).toBe(false);
    expect(captured.map((c) => `${c.method} ${c.path}`)).toEqual([
      `DELETE ${FS}/objects/77/entries?name=q1%20final.csv&expectKind=File`,
      `DELETE ${FS}/objects/root/entries?nameBase64=%2FgA%3D`,
      `DELETE ${FS}/objects/77/entries?name=q1.csv`,
    ]);
    expect(captured[0].body).toBeNull();
  });

  it('removeEntry throws NotEmpty and IsADirectoryError', async () => {
    const client = restClient([], (_r, i) => (i === 0 ? errorResponse('NotEmpty') : errorResponse('IsADirectory')));
    const notEmpty = await client.removeEntry('shop', 1, 'reports').catch((e) => e);
    expect(notEmpty).toBeInstanceOf(PepperXError);
    expect(notEmpty.errorType).toBe('NotEmpty');
    await expect(client.removeEntry('shop', 1, 'reports', 'File')).rejects.toBeInstanceOf(IsADirectoryError);
  });

  it('rename posts the request and maps the result', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.renameResult));
    const result = await client.rename('shop', { sourceParentId: 1, sourceName: 'reports', targetParentId: 1, targetName: 'archive' });
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/rename` });
    expect(captured[0].body).toEqual({ SourceParentId: 1, SourceName: 'reports', TargetParentId: 1, TargetName: 'archive', Replace: false });
    expect(result).toEqual({ objectId: 77, parentId: 1, name: 'archive', path: 'archive', replacedObjectId: null });
  });

  it('renamePath sends the path form with replace', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json({ ...FIXTURE.renameResult, ReplacedObjectId: 12 }));
    const result = await client.renamePath('shop', 'reports', 'archive/2026-reports', true);
    expect(captured[0].body).toEqual({ SourcePath: 'reports', TargetPath: 'archive/2026-reports', Replace: true });
    expect(result.replacedObjectId).toBe(12);
  });

  it('rename throws RenameCycleError and AlreadyExistsError', async () => {
    const client = restClient([], (_r, i) => (i === 0 ? errorResponse('RenameCycle') : errorResponse('AlreadyExists')));
    await expect(client.renamePath('shop', 'reports', 'reports/2026/old')).rejects.toBeInstanceOf(RenameCycleError);
    await expect(client.renamePath('shop', 'a', 'b')).rejects.toBeInstanceOf(AlreadyExistsError);
  });

  it('link posts the request and maps the new entry; TooManyLinksError past the limit', async () => {
    const captured: Captured[] = [];
    const entry = FIXTURE.fileEntryLastPage.Objects[0];
    const client = restClient(captured, (_r, i) =>
      i === 0 ? json(entry, 201) : json({ Error: 'TooManyLinks', Message: 'max', StatusCode: 409 }, 409),
    );
    const linked = await client.link('shop', { objectId: 4182, targetParentId: 9, targetName: 'q1-copy.csv' });
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/link` });
    expect(captured[0].body).toEqual({ ObjectId: 4182, TargetParentId: 9, TargetName: 'q1-copy.csv' });
    expect(linked.objectId).toBe(4182);
    await expect(client.link('shop', { objectId: 4182, targetPath: 'latest.csv' })).rejects.toBeInstanceOf(TooManyLinksError);
    expect(captured[1].body).toEqual({ ObjectId: 4182, TargetPath: 'latest.csv' });
  });

  it('readFile reads raw bytes with offset and count and parses the eof header', async () => {
    const captured: Captured[] = [];
    const data = new Uint8Array([1, 2, 3, 4]);
    const client = restClient(captured, (_r, i) =>
      bytesResponse(i === 0 ? data : new Uint8Array(), {
        'x-pepperx-eof': i === 0 ? 'false' : 'true',
        ETag: '"c-43"',
        'x-pepperx-change-counter': '43',
        'x-pepperx-object-id': '4182',
      }),
    );
    const read = await client.readFile('shop', 4182, 16384, 4);
    expect(captured[0]).toMatchObject({ method: 'GET', path: `${FS}/objects/4182/data?offset=16384&count=4`, body: null });
    expect(read).toEqual({ data, eof: false, etag: '"c-43"', objectId: 4182, offset: 16384, changeCounter: 43, sizeBytes: null });

    const end = await client.readFile('shop', 4182, 999999);
    expect(captured[1].path).toBe(`${FS}/objects/4182/data?offset=999999`);
    expect(end!.data).toHaveLength(0);
    expect(end!.eof).toBe(true);
  });

  it('readFile resolves null for a stale ID and throws IsADirectoryError for a folder', async () => {
    const client = restClient([], (_r, i) => (i === 0 ? errorResponse('StaleObject') : errorResponse('IsADirectory')));
    expect(await client.readFile('shop', 4182, 0, 10)).toBeNull();
    await expect(client.readFile('shop', 77)).rejects.toBeInstanceOf(IsADirectoryError);
  });

  it('writeFile puts raw bytes at an offset, stable by default, with If-Match', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.writeResult));
    const data = new Uint8Array(4096).fill(7);
    const result = await client.writeFile('shop', 4182, 8192, data, { ifMatch: '"c-43"' });
    expect(captured[0]).toMatchObject({ method: 'PUT', path: `${FS}/objects/4182/data?offset=8192&stable=true`, body: null });
    expect(captured[0].bytes).toEqual(data);
    expect(captured[0].headers['Content-Type']).toBe('application/octet-stream');
    expect(captured[0].headers['If-Match']).toBe('"c-43"');
    expect(result).toEqual({
      objectId: 4182,
      offset: 8192,
      bytesWritten: 4096,
      sizeBytes: 12288,
      committed: true,
      writeVerifier: '6f1c0a9e5b2d4c37',
      changeCounter: 44,
      versionId: 'null',
    });

    await client.writeFile('shop', 4182, 0, 'héllo', { stable: false });
    expect(captured[1].path).toBe(`${FS}/objects/4182/data?offset=0&stable=false`);
    expect(captured[1].bytes).toEqual(new TextEncoder().encode('héllo'));
    expect(captured[1].headers['If-Match']).toBeUndefined();
  });

  it('writeFile throws WriteBufferFullError with retryAfter from the header, else 1', async () => {
    const body = { Error: 'WriteBufferFull', Message: 'full', StatusCode: 503 };
    const client = restClient([], (_r, i) => (i === 0 ? json(body, 503, { 'Retry-After': '2' }) : json(body, 503)));
    const withHeader = await client.writeFile('shop', 4182, 0, new Uint8Array([1])).catch((e) => e);
    expect(withHeader).toBeInstanceOf(WriteBufferFullError);
    expect(withHeader.retryAfter).toBe(2);
    expect(withHeader.statusCode).toBe(503);
    const without = await client.writeFile('shop', 4182, 0, new Uint8Array([1])).catch((e) => e);
    expect(without.retryAfter).toBe(1);
  });

  it('writeFile throws LockConflictError with the holder', async () => {
    const client = restClient([], () => errorResponse('LockConflict'));
    const error = await client.writeFile('shop', 4182, 0, new Uint8Array([1])).catch((e) => e);
    expect(error).toBeInstanceOf(LockConflictError);
    expect(error.holder).toEqual(FIXTURE.errors.LockConflict.Context.Holder);
  });

  it('commitFile posts without a body and maps the response', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.commitResponse));
    const result = await client.commitFile('shop', 4182);
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/objects/4182/commit`, body: null, bytes: null });
    expect(result).toEqual({
      objectId: 4182,
      committed: true,
      writeVerifier: '6f1c0a9e5b2d4c37',
      changeCounter: 45,
      versionId: '3HL4kqtJlcpXroDTDmJ+rmSpXd3dIbrHY',
      sizeBytes: 12288,
    });
  });

  it('writeFileByPath creates the file, cuts a longer one, then writes from offset 0', async () => {
    const captured: Captured[] = [];
    const existing = { Name: 'q1.csv', Path: 'reports/q1.csv', ObjectId: 4182, Kind: 'File', Attributes: { SizeBytes: 100 } };
    const client = restClient(captured, (_r, i) => (i === 0 ? json(existing, 200) : i === 1 ? json(FIXTURE.fileObject) : json(FIXTURE.writeResult)));
    await client.writeFileByPath('shop', 'reports/q1.csv', 'id,qty\n', { createParents: true });
    expect(captured.map((c) => `${c.method} ${c.path}`)).toEqual([
      `POST ${FS}/objects/root/entries`,
      `PATCH ${FS}/objects/4182`,
      `PUT ${FS}/objects/4182/data?offset=0&stable=true`,
    ]);
    expect(captured[0].body).toEqual({ Path: 'reports/q1.csv', Kind: 'File', CreateParents: true, Exclusive: false });
    expect(captured[1].body).toEqual({ SizeBytes: 7 });
    expect(captured[2].bytes).toEqual(new TextEncoder().encode('id,qty\n'));
  });

  it('writeFileByPath does not cut a new file, and reads the size when the entry has no attributes', async () => {
    const captured: Captured[] = [];
    const created = { Name: 'n.bin', Path: 'n.bin', ObjectId: 5000, Kind: 'File', Attributes: null };
    const client = restClient(captured, (_r, i) =>
      i === 0 ? json(created, 201) : i === 1 ? json({ ...FIXTURE.fileObject, ObjectId: 5000, SizeBytes: 0 }) : json(FIXTURE.writeResult),
    );
    await client.writeFileByPath('shop', 'n.bin', new Uint8Array([9, 9]), { stable: false, mode: '0600' });
    expect(captured.map((c) => `${c.method} ${c.path}`)).toEqual([
      `POST ${FS}/objects/root/entries`,
      `GET ${FS}/objects/5000`,
      `PUT ${FS}/objects/5000/data?offset=0&stable=false`,
    ]);
    expect(captured[0].body).toEqual({ Path: 'n.bin', Kind: 'File', Exclusive: false, Mode: '0600' });
  });

  it('readFileByPath resolves following links, then reads; null when the path is missing', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (_r, i) =>
      i === 0
        ? json(FIXTURE.resolution)
        : i === 1
          ? bytesResponse(new Uint8Array([65]), { 'x-pepperx-eof': 'true' })
          : json({ Error: 'NotFound', Message: 'missing', StatusCode: 404 }, 404),
    );
    const read = await client.readFileByPath('shop', 'reports/2026/q1.csv', 0, 1);
    expect(captured[0].path).toBe(`${FS}/resolve?path=reports%2F2026%2Fq1.csv&followSymlinks=true`);
    expect(captured[1].path).toBe(`${FS}/objects/4182/data?offset=0&count=1`);
    expect(read!.data).toEqual(new Uint8Array([65]));
    expect(read!.eof).toBe(true);
    expect(read!.etag).toBeNull();
    expect(await client.readFileByPath('shop', 'missing.csv')).toBeNull();
    expect(captured).toHaveLength(3);
  });

  it('encodes the container name', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.commitResponse));
    await client.commitFile('my shop', 1);
    expect(captured[0].path).toBe('/v1.0/containers/my%20shop/fs/objects/1/commit');
  });
});

// ------------------------------------------------------------------- WebSocket

describe('delete and zip', () => {
  const JOB = 'job_mz1m2b3c_Hq7Wn4KxR2d';
  const entries = ['reports/2025', new Uint8Array([0x63, 0x61, 0x66, 0xe9]), { parentId: 9, name: 'q1.csv', expectKind: 'File' as const }, { parentId: 'root' as const, name: 'a' }];
  const wire = { Entries: [{ Path: 'reports/2025' }, { PathBase64: 'Y2Fm6Q==' }, { ParentId: 9, Name: 'q1.csv', ExpectKind: 'File' }, { Name: 'a' }] };
  const running = (deleted: number) => ({ ...FIXTURE.deleteStatus, State: 'Running', Deleted: deleted, CompletedUtc: null });

  it('deleteFiles, readFileDelete, and cancelFileDelete send their requests and map the status', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (_r, i) => (i === 0 ? json(running(500), 202) : json(FIXTURE.deleteStatus)));
    const started = await client.deleteFiles('shop', entries);
    const ended = await client.readFileDelete('shop', JOB);
    await client.cancelFileDelete('shop', JOB);
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/delete` });
    expect(captured[0].body).toEqual(wire);
    expect(captured[1]).toMatchObject({ method: 'GET', path: `${FS}/delete/${JOB}` });
    expect(captured[2]).toMatchObject({ method: 'DELETE', path: `${FS}/delete/${JOB}` });
    expect(started).toMatchObject({ jobId: JOB, state: 'Running', deleted: 500, completedUtc: null });
    expect(ended).toMatchObject({ state: 'Completed', failed: 2, cancelRequested: false, error: null, completedUtc: new Date('2026-12-26T10:00:41.250Z') });
    expect(ended!.failures[0]).toMatchObject({ path: 'reports/2025/open.xlsx', pathBytes: null, error: 'ShareModeConflict' });
    expect(ended!.failures[1].pathBytes).toEqual(new Uint8Array([...new TextEncoder().encode('reports/caf'), 0xe9]));
  });

  it('waitForFileDelete reads until the delete has ended, or the time is up', async () => {
    const seen: number[] = [];
    const client = restClient([], (_r, i) => json(i < 2 ? running(i) : FIXTURE.deleteStatus));
    const ended = await client.waitForFileDelete('shop', JOB, { pollIntervalMs: 1, onProgress: (status) => seen.push(status.deleted) });
    expect(ended.state).toBe('Completed');
    expect(seen).toEqual([0, 1, 18500]);
    await expect(restClient([], () => json(running(1))).waitForFileDelete('shop', JOB, { pollIntervalMs: 1, timeoutMs: 5 })).rejects.toMatchObject({ name: 'TimeoutError' });
    const missing = restClient([], () => errorResponse('StaleObject'));
    expect(await missing.readFileDelete('shop', JOB)).toBeNull();
    await expect(missing.waitForFileDelete('shop', JOB)).rejects.toMatchObject({ statusCode: 404 });
  });

  it('sends the WebSocket operations', async () => {
    const sent: any[] = [];
    const client = await websocketClient(sent, () => ok(FIXTURE.deleteStatus));
    await client.deleteFiles('shop', entries);
    await client.readFileDelete('shop', JOB);
    await client.cancelFileDelete('shop', JOB);
    expect(sent.map((request) => request.Operation)).toEqual(['FileDelete', 'FileDeleteRead', 'FileDeleteCancel']);
    expect(sent[0]).toMatchObject({ Container: 'shop', Body: wire });
    expect(sent[1].Body).toEqual({ JobId: JOB });
    expect(sent[2].Body).toEqual({ JobId: JOB });
    client.close();
  });

  it('openZip posts the entries and answers with the stream', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (_r, i) => (i === 0 ? bytesResponse(new Uint8Array([0x50, 0x4b]), { 'content-type': 'application/zip' }) : errorResponse('StaleObject')));
    const stream = await client.openZip('shop', ['']);
    expect(new Uint8Array(await new Response(stream).arrayBuffer())).toEqual(new Uint8Array([0x50, 0x4b]));
    expect(captured[0]).toMatchObject({ method: 'POST', path: `${FS}/zip`, body: { Entries: [{ Path: '' }] } });
    await expect(client.openZip('shop', ['gone'])).rejects.toBeInstanceOf(StaleObjectError);
  });
});

describe('filesystem over WebSockets', () => {
  it('sends the 11 operations with their bodies and maps the results', async () => {
    const sent: any[] = [];
    const data = new Uint8Array([104, 105]);
    const answers: Record<string, Record<string, any>> = {
      FileResolve: ok(FIXTURE.resolution),
      FileObjectRead: ok(FIXTURE.fileObject),
      FileAttributesUpdate: ok(FIXTURE.fileObject),
      FileEntryList: ok(FIXTURE.fileEntryPage),
      FileEntryCreate: ok(FIXTURE.fileEntryPage.Objects[0], 201),
      FileEntryDelete: ok({ Deleted: true }, 204),
      FileRename: ok(FIXTURE.renameResult),
      FileLink: ok(FIXTURE.fileEntryLastPage.Objects[0], 201),
      FileDataRead: ok(
        { ObjectId: 4182, Offset: 10, BytesRead: 2, Eof: true, SizeBytes: 12, ETag: '"c-43"', ChangeCounter: 43 },
        200,
        { DataBase64: 'aGk=' },
      ),
      FileDataWrite: ok(FIXTURE.writeResult),
      FileCommit: ok(FIXTURE.commitResponse),
    };
    const client = await websocketClient(sent, (request) => answers[request.Operation]);

    const resolved = await client.resolvePath('shop', 'reports/2026/q1.csv', { followSymlinks: true });
    checkFileObject(resolved!.object, FIXTURE.resolution.Object);
    checkFileObject((await client.readFileObject('shop', 4182))!, FIXTURE.fileObject);
    await client.updateFileAttributes('shop', 4182, { mode: '0600', sizeBytes: 0 }, '"c-43"');
    const page = await client.enumerateEntries('shop', 'root', { maxResults: 2, includeAttributes: true, continuationToken: 'abc' });
    checkEntries(page.objects, FIXTURE.fileEntryPage);
    expect((await client.createEntry('shop', 77, { name: 'drafts', kind: 'Directory' })).objectId).toBe(90);
    expect(await client.removeEntry('shop', 77, new Uint8Array([0xff]), 'Directory')).toBe(true);
    expect((await client.renamePath('shop', 'reports', 'archive')).name).toBe('archive');
    expect((await client.link('shop', { objectId: 4182, targetPath: 'latest.csv' })).objectId).toBe(4182);
    const read = await client.readFile('shop', 4182, 10, 2);
    expect(read).toEqual({ data, eof: true, etag: '"c-43"', objectId: 4182, offset: 10, changeCounter: 43, sizeBytes: 12 });
    expect((await client.writeFile('shop', 4182, 8192, data, { stable: false, ifMatch: '"c-43"' })).bytesWritten).toBe(4096);
    expect((await client.commitFile('shop', 4182)).changeCounter).toBe(45);

    expect(sent.map((s) => s.Operation)).toEqual(Object.keys(answers));
    expect(sent.every((s) => s.Container === 'shop')).toBe(true);
    expect(sent.map((s) => s.Body)).toEqual([
      { Path: 'reports/2026/q1.csv', FollowSymlinks: true },
      { ObjectId: 4182 },
      { ObjectId: 4182, Mode: '0600', SizeBytes: 0, IfMatch: '"c-43"' },
      { ObjectId: 'root', MaxResults: 2, ContinuationToken: 'abc', IncludeAttributes: true },
      { ObjectId: 77, Name: 'drafts', Kind: 'Directory' },
      { ObjectId: 77, NameBase64: '/w==', ExpectKind: 'Directory' },
      { SourcePath: 'reports', TargetPath: 'archive', Replace: false },
      { ObjectId: 4182, TargetPath: 'latest.csv' },
      { ObjectId: 4182, Offset: 10, Count: 2 },
      { ObjectId: 4182, Offset: 8192, Stable: false, IfMatch: '"c-43"' },
      { ObjectId: 4182 },
    ]);
    expect(sent[9].DataBase64).toBe('aGk=');
    expect(sent.filter((s) => s.DataBase64 !== undefined)).toHaveLength(1);
    expect(sent.every((s) => s.Key === undefined && s.KeyBase64 === undefined)).toBe(true);
  });

  it('allEntries follows the continuation token', async () => {
    const sent: any[] = [];
    const client = await websocketClient(sent, (_r, i) => ok(i === 0 ? FIXTURE.fileEntryPage : FIXTURE.fileEntryLastPage));
    const names: (string | null)[] = [];
    for await (const entry of client.allEntries('shop', 77, { maxResults: 2 })) names.push(entry.name);
    expect(names).toEqual(['drafts', 'q1-summary.pdf', 'q1.csv']);
    expect(sent[1].Body).toEqual({ ObjectId: 77, MaxResults: 2, ContinuationToken: FIXTURE.fileEntryPage.ContinuationToken });
  });

  it('resolves null and false on 404, and throws typed errors otherwise', async () => {
    const notFound = { Error: 'NotFound', Message: 'missing', StatusCode: 404 };
    const sent: any[] = [];
    const client = await websocketClient(sent, (request) => {
      switch (request.Operation) {
        case 'FileResolve':
        case 'FileEntryDelete':
          return failed(notFound);
        case 'FileObjectRead':
        case 'FileDataRead':
          return failed(FIXTURE.errors.StaleObject);
        case 'FileDataWrite':
          return failed({ Error: 'WriteBufferFull', Message: 'full', StatusCode: 503 });
        case 'FileRename':
          return failed(FIXTURE.errors.RenameCycle);
        case 'FileEntryCreate':
          return failed(FIXTURE.errors.AlreadyExists);
        case 'FileAttributesUpdate':
          return failed(FIXTURE.errors.StaleObject);
        case 'FileLink':
          return failed({ Error: 'ShareModeConflict', Message: 'open', StatusCode: 409 });
        default:
          return failed(FIXTURE.errors.LockConflict);
      }
    });
    expect(await client.resolvePath('shop', 'missing')).toBeNull();
    expect(await client.removeEntry('shop', 77, 'missing')).toBe(false);
    expect(await client.readFileObject('shop', 4182)).toBeNull();
    expect(await client.readFile('shop', 4182)).toBeNull();
    const full = await client.writeFile('shop', 4182, 0, new Uint8Array([1])).catch((e) => e);
    expect(full).toBeInstanceOf(WriteBufferFullError);
    expect(full.retryAfter).toBe(1);
    await expect(client.renamePath('shop', 'a', 'a/b')).rejects.toBeInstanceOf(RenameCycleError);
    const exists = await client.createEntry('shop', 77, { name: 'q1.csv' }).catch((e) => e);
    expect(exists).toBeInstanceOf(AlreadyExistsError);
    expect(exists.objectId).toBe(4182);
    const stale = await client.updateFileAttributes('shop', 4182, { mode: '0600' }).catch((e) => e);
    expect(stale).toBeInstanceOf(StaleObjectError);
    expect(stale.objectId).toBe(4182);
    await expect(client.link('shop', { objectId: 1, targetPath: 'x' })).rejects.toBeInstanceOf(ShareModeConflictError);
    const locked = await client.commitFile('shop', 4182).catch((e) => e);
    expect(locked).toBeInstanceOf(LockConflictError);
    expect(locked.holder).toMatchObject({ ClientId: 'nfs-7f3a', Length: 4096 });
  });
});

// ---------------------------------------------------------------------- errors

describe('filesystem errors', () => {
  it.each(Object.keys(FIXTURE.errors))('maps %s from the fixture', (code) => {
    const wire = FIXTURE.errors[code];
    const error = createPepperXError(wire.Error, wire.StatusCode, wire.Message, JSON.stringify(wire));
    expect(error).toBeInstanceOf(ERROR_TYPES[code]);
    expect(error).toBeInstanceOf(PepperXError);
    expect(error.errorType).toBe(code);
    expect(error.statusCode).toBe(wire.StatusCode);
    expect(error.message).toBe(wire.Message);
    expect(classifyError(code, wire.StatusCode)).toBe(code);
  });

  it('maps the new codes without a body, with their classes and names', () => {
    const cases: [string, number, new (...args: any[]) => PepperXError, string][] = [
      ['StaleObject', 404, StaleObjectError, 'StaleObjectError'],
      ['LockConflict', 409, LockConflictError, 'LockConflictError'],
      ['ShareModeConflict', 409, ShareModeConflictError, 'ShareModeConflictError'],
      ['TooManyLinks', 409, TooManyLinksError, 'TooManyLinksError'],
      ['WriteBufferFull', 503, WriteBufferFullError, 'WriteBufferFullError'],
    ];
    for (const [code, status, type, name] of cases) {
      const error = createPepperXError(code, status, 'message');
      expect(error).toBeInstanceOf(type);
      expect(error.name).toBe(name);
    }
    expect((createPepperXError('StaleObject', 404, 'm') as StaleObjectError).objectId).toBeNull();
    expect((createPepperXError('LockConflict', 409, 'm') as LockConflictError).holder).toBeNull();
    expect((createPepperXError('WriteBufferFull', 503, 'm', null, 5) as WriteBufferFullError).retryAfter).toBe(5);
    expect((createPepperXError('WriteBufferFull', 503, 'm', JSON.stringify({ Context: { RetryAfter: 3 } })) as WriteBufferFullError).retryAfter).toBe(3);
  });

  it('keeps InvalidKey context', () => {
    const wire = FIXTURE.errors.InvalidKey;
    const error = createPepperXError(wire.Error, wire.StatusCode, wire.Message, JSON.stringify(wire)) as InvalidKeyError;
    expect([error.key, error.reason, error.part]).toEqual(['reports//q1.csv', 'EmptyPart', '']);
  });
});

// --------------------------------------------------------------------- mappers

describe('filesystem mappers', () => {
  it('maps sparse objects and entries with defaults', () => {
    expect(toFileObject({})).toEqual({
      objectId: 0,
      containerName: '',
      path: '',
      kind: 'File',
      sizeBytes: 0,
      contentType: null,
      etag: null,
      versionId: null,
      fileAttributes: null,
      symlinkTarget: null,
      valueType: null,
      deviceMajor: null,
      deviceMinor: null,
      entryCount: null,
    });
    const link = toFileObject({ ObjectId: 5, Kind: 'Symlink', SymlinkTarget: '../q1.csv' });
    expect([link.kind, link.symlinkTarget]).toEqual(['Symlink', '../q1.csv']);
    const value = toFileObject({ ObjectId: 6, Kind: 'StructuredValue', ValueType: 'Hash' });
    expect(value.valueType).toBe('Hash');
    const device = toFileObject({ ObjectId: 7, Kind: 'CharacterDevice', DeviceMajor: 1, DeviceMinor: 3 });
    expect([device.kind, device.deviceMajor, device.deviceMinor]).toEqual(['CharacterDevice', 1, 3]);
    expect(toFileObject({ ObjectId: 8, Kind: 'Directory', EntryCount: 12 }).entryCount).toBe(12);
    const listed = toFileEntry({ Name: 'sda', Path: 'sda', ObjectId: 9, Kind: 'BlockDevice', Attributes: { Mode: '0660', DeviceMajor: 8, DeviceMinor: 0 } });
    expect([listed.attributes?.deviceMajor, listed.attributes?.deviceMinor, listed.attributes?.entryCount]).toEqual([8, 0, null]);
    const binary = toFileEntry({ NameBase64: '/w==', Path: 'x', ObjectId: 3, Kind: 'File' });
    expect(binary.name).toBeNull();
    expect(binary.nameBytes).toEqual(new Uint8Array([0xff]));
  });

  it('builds wire bodies with only the fields set', () => {
    expect(fileEntryCreateToWire({ name: 'a' })).toEqual({ Name: 'a', Kind: 'File' });
    expect(fileObjectUpdateToWire({})).toEqual({});
    expect(fileObjectUpdateToWire({ accessedUtc: '2026-12-23T10:00:00Z', gid: 5 })).toEqual({ Gid: 5, AccessedUtc: '2026-12-23T10:00:00Z' });
    expect(fileRenameToWire({ sourceParentId: 'root', sourceName: new Uint8Array([0xff]), targetPath: 'x' })).toEqual({
      SourceParentId: 'root',
      SourceNameBase64: '/w==',
      TargetPath: 'x',
      Replace: false,
    });
    expect(fileNameToQuery('name', 'a&b')).toBe('name=a%26b');
    expect(fileNameToQuery('path', new Uint8Array())).toBe('path=');
    expect(() => fileNameToQuery('name', '\uD800')).toThrow(TypeError);
  });
});

describe('snapshots as folders and files', () => {
  const SNAP = '/v1.0/containers/shop/snapshots/nightly-2026-12-23/fs';

  it('lists the snapshots that hold a folder', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.folderSnapshots));
    const found = await client.listFolderSnapshots('shop', 77);
    expect(captured[0]).toMatchObject({ method: 'GET', path: '/v1.0/containers/shop/fs/objects/77/snapshots' });
    expect(found.map((s) => [s.snapshotId, s.name, s.path])).toEqual([
      ['snp_01kd8t3v5n9q', 'nightly-2026-12-23', 'reports/2026'],
      ['snp_01kd5m7c2r4w', 'before-rename', 'reports/old'],
    ]);
    expect(found[0].asOfUtc.toISOString()).toBe('2026-12-23T01:00:00.421Z');
    expect(found[0].expiresUtc?.toISOString()).toBe('2026-12-30T01:00:00.000Z');
    expect(found[1].expiresUtc).toBeNull();
    const stale = restClient([], () => errorResponse('StaleObject'));
    await expect(stale.listFolderSnapshots('shop', 77)).rejects.toBeInstanceOf(StaleObjectError);
  });

  it('reads an entry by path, by bytes, and by nodeId', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.snapshotFile));
    const file = await client.readSnapshotFile('shop', 'nightly-2026-12-23', 'reports/2026/latest');
    expect(file).toMatchObject({ nodeId: FIXTURE.snapshotFile.NodeId, name: 'latest', path: 'reports/2026/latest', kind: 'Symlink', objectId: 4190, expiresUtc: null });
    expect(file!.attributes).toMatchObject({ symlinkTarget: 'q1.csv', mode: '0777' });
    await client.readSnapshotFile('shop', 'nightly-2026-12-23');
    await client.readSnapshotFile('shop', 'nightly-2026-12-23', { nodeId: file!.nodeId });
    await client.readSnapshotFile('shop', 'nightly-2026-12-23', new Uint8Array([0x61, 0xff]));
    expect(captured.map((c) => c.path)).toEqual([
      `${SNAP}/entry?path=reports%2F2026%2Flatest`,
      `${SNAP}/entry?path=`,
      `${SNAP}/entry?node=${file!.nodeId}`,
      `${SNAP}/entry?pathBase64=Yf8%3D`,
    ]);
    const missing = restClient([], () => errorResponse('StaleObject'));
    expect(await missing.readSnapshotFile('shop', 'nightly-2026-12-23', 'gone')).toBeNull();
  });

  it('lists a folder by page', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.snapshotFileList));
    const page = await client.listSnapshotFiles('shop', 'nightly-2026-12-23', 'reports/2026', { maxResults: 1, continuationToken: 'a b' });
    expect(captured[0].path).toBe(`${SNAP}/entries?path=reports%2F2026&maxResults=1&continuationToken=a%20b`);
    expect(page).toMatchObject({ snapshotId: 'snp_01kd8t3v5n9q', path: 'reports/2026', maxResults: 1, continuationToken: 'czpxMS5jc3Y', endOfResults: false });
    expect(page.objects[0]).toMatchObject({ name: 'q1.csv', objectId: 4182, attributes: { mode: '0640', sizeBytes: 18 } });
    expect(page.objects[0].expiresUtc?.toISOString()).toBe('2027-01-01T00:00:00.000Z');
    const file = restClient([], () => errorResponse('NotADirectory'));
    await expect(file.listSnapshotFiles('shop', 'nightly-2026-12-23', 'a')).rejects.toBeInstanceOf(NotADirectoryError);
  });

  it('reads bytes by offset', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => bytesResponse(new Uint8Array([1, 2, 3]), { 'x-pepperx-eof': 'true' }));
    const read = await client.readSnapshotFileData('shop', 'nightly-2026-12-23', 'reports/2026/q1.csv', 15, 100);
    expect(captured[0].path).toBe(`${SNAP}/data?path=reports%2F2026%2Fq1.csv&offset=15&count=100`);
    expect(read).toMatchObject({ eof: true, offset: 15, etag: null, objectId: 0, changeCounter: null });
    expect(Array.from(read!.data)).toEqual([1, 2, 3]);
    const folder = restClient([], () => errorResponse('IsADirectory'));
    await expect(folder.readSnapshotFileData('shop', 'nightly-2026-12-23', '')).rejects.toBeInstanceOf(IsADirectoryError);
    const missing = restClient([], () => errorResponse('StaleObject'));
    expect(await missing.readSnapshotFileData('shop', 'nightly-2026-12-23', 'gone')).toBeNull();
  });
});
