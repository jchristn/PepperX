/**
 * Unit tests for object versioning (V16): the routes and envelopes the clients send, how they map the version page,
 * delete results, and retention, the paging helper, and the three versioning error types. No node is needed.
 */

import { describe, expect, it } from 'vitest';

import {
  InvalidVersioningTransitionError,
  MethodNotAllowedError,
  NoSuchVersionError,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  classifyError,
  createPepperXError,
  deleteResultFromHeaders,
  errorTypeForStatus,
  pageVersions,
  retentionToWire,
  toObjectVersionPage,
  versionQueryToString,
  versionQueryToWire,
} from '../src/index.js';
import type { ObjectVersionPage, VersionListQuery, WebSocketLike, WardenAuditEventType, WardenResourceType } from '../src/index.js';
import { toContainer, toObjectMetadata, toStatistics, toWriteResult } from '../src/mappers.js';

const V1 = '0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1';
const V2 = '0mj2b6z5k1a1b2c3d4e5f6g7h8i9j0k1';
const V3 = '0mj2b6z5k2a1b2c3d4e5f6g7h8i9j0k1';

interface Captured {
  method: string;
  url: string;
  body: string | null;
}

function fakeFetch(captured: Captured[], respond: (url: string, method: string) => Response) {
  return (async (input: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    captured.push({ method, url: input, body: typeof init?.body === 'string' ? init.body : null });
    return respond(input, method);
  }) as unknown as typeof globalThis.fetch;
}

const json = (body: unknown, status = 200, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json', ...headers } });

const PAGE = {
  Prefix: 'logs/',
  Delimiter: '/',
  KeyMarker: null,
  VersionIdMarker: null,
  NextKeyMarker: 'logs/a.txt',
  NextVersionIdMarker: V1,
  MaxResults: 2,
  IsTruncated: true,
  CommonPrefixes: ['logs/2026/'],
  Versions: [
    {
      Key: 'logs/a.txt',
      VersionId: V2,
      IsLatest: true,
      IsDeleteMarker: false,
      SizeBytes: 12,
      Etag: '9e107d9d372bb6826bd81d3542a419d6',
      Sha256: 'ab',
      ContentType: 'text/plain',
      ValueType: 'String',
      VersionSequence: 41,
      CreatedUtc: '2026-12-11T18:00:00.000Z',
      NoncurrentSinceUtc: null,
    },
    {
      Key: null,
      KeyBase64: '/w==',
      VersionId: 'null',
      IsLatest: false,
      IsDeleteMarker: true,
      SizeBytes: 0,
      Etag: null,
      Sha256: null,
      ContentType: null,
      ValueType: 'String',
      VersionSequence: 7,
      CreatedUtc: '2026-12-10T18:00:00.000Z',
      NoncurrentSinceUtc: '2026-12-11T18:00:00.000Z',
      ExpiresUtc: '2027-01-01T00:00:00.000Z',
    },
  ],
};

describe('versioning mappers', () => {
  it('maps the container record fields', () => {
    const c = toContainer({
      Name: 'docs',
      VersioningState: 'Enabled',
      NoncurrentVersionExpirationDays: 30,
      NewerNoncurrentVersions: 5,
      ExpiredObjectDeleteMarkerCleanup: true,
      NoncurrentVersionCount: 3,
      NoncurrentBytes: 300,
      DeleteMarkerCount: 1,
    });
    expect(c).toMatchObject({
      versioningState: 'Enabled',
      noncurrentVersionExpirationDays: 30,
      newerNoncurrentVersions: 5,
      expiredObjectDeleteMarkerCleanup: true,
      noncurrentVersionCount: 3,
      noncurrentBytes: 300,
      deleteMarkerCount: 1,
    });
    expect(toContainer({ Name: 'old' })).toMatchObject({
      versioningState: 'Unversioned',
      noncurrentVersionExpirationDays: null,
      newerNoncurrentVersions: null,
      expiredObjectDeleteMarkerCleanup: false,
      noncurrentVersionCount: 0,
    });
  });

  it('maps object metadata, write results, and statistics', () => {
    const m = toObjectMetadata({
      Key: 'k',
      VersionId: V1,
      IsDeleteMarker: true,
      IsLatest: true,
      VersionSequence: 9,
      NoncurrentSinceUtc: '2026-12-11T18:00:00.000Z',
    });
    expect(m).toMatchObject({ versionId: V1, isDeleteMarker: true, isLatest: true, versionSequence: 9 });
    expect(m.noncurrentSinceUtc?.toISOString()).toBe('2026-12-11T18:00:00.000Z');
    expect(toObjectMetadata({ Key: 'k' })).toMatchObject({ versionId: 'null', isDeleteMarker: false, noncurrentSinceUtc: null });
    expect(toWriteResult({ Key: 'k', VersionId: V2 }).versionId).toBe(V2);
    expect(toWriteResult({ Key: 'k' }).versionId).toBe('null');
    const stats = toStatistics({ Containers: [{ Name: 'c', NoncurrentVersionCount: 2, NoncurrentBytes: 20, DeleteMarkerCount: 1 }] });
    expect(stats.containers[0]).toMatchObject({ noncurrentVersionCount: 2, noncurrentBytes: 20, deleteMarkerCount: 1 });
  });

  it('maps a version page', () => {
    const page = toObjectVersionPage(PAGE);
    expect(page).toMatchObject({
      prefix: 'logs/',
      delimiter: '/',
      nextKeyMarker: 'logs/a.txt',
      nextVersionIdMarker: V1,
      maxResults: 2,
      isTruncated: true,
      commonPrefixes: ['logs/2026/'],
    });
    expect(page.versions[0]).toMatchObject({ key: 'logs/a.txt', versionId: V2, isLatest: true, sizeBytes: 12, versionSequence: 41, expiresUtc: null });
    expect(page.versions[1]).toMatchObject({ key: null, keyBytes: new Uint8Array([0xff]), versionId: 'null', isDeleteMarker: true, etag: null });
    expect(page.versions[1].expiresUtc?.toISOString()).toBe('2027-01-01T00:00:00.000Z');
    expect(page.versions[1].noncurrentSinceUtc).toBeInstanceOf(Date);
  });

  it('builds listing queries and retention bodies', () => {
    const query: VersionListQuery = { prefix: 'a b/', delimiter: '/', keyMarker: 'a b/x', versionIdMarker: V1, maxResults: 5 };
    expect(versionQueryToString(query)).toBe(`prefix=a%20b%2F&delimiter=%2F&keyMarker=a%20b%2Fx&versionIdMarker=${V1}&maxResults=5`);
    expect(versionQueryToString({})).toBe('');
    expect(versionQueryToWire(query)).toEqual({ Prefix: 'a b/', Delimiter: '/', KeyMarker: 'a b/x', VersionIdMarker: V1, MaxResults: 5 });
    expect(versionQueryToWire({})).toEqual({});
    expect(retentionToWire({ noncurrentVersionExpirationDays: 30 })).toEqual({
      NoncurrentVersionExpirationDays: 30,
      NewerNoncurrentVersions: null,
      ExpiredObjectDeleteMarkerCleanup: false,
    });
  });

  it('reads a REST delete result from headers', () => {
    const marker = deleteResultFromHeaders(new Headers({ 'x-pepperx-version-id': V3, 'x-pepperx-delete-marker': 'true' }));
    expect(marker).toEqual({
      deleted: true,
      versionId: V3,
      isDeleteMarker: true,
      deleteMarkerCreated: true,
      deleteMarkerVersionId: V3,
      promotedVersionId: null,
    });
    const removedMarker = deleteResultFromHeaders(new Headers({ 'x-pepperx-version-id': V3, 'x-pepperx-delete-marker': 'true' }), V3);
    expect(removedMarker).toMatchObject({ isDeleteMarker: true, deleteMarkerCreated: false, deleteMarkerVersionId: null });
    const plain = deleteResultFromHeaders(new Headers({ 'x-pepperx-version-id': 'null' }));
    expect(plain).toMatchObject({ versionId: 'null', isDeleteMarker: false, deleteMarkerCreated: false });
  });
});

describe('pageVersions', () => {
  it('follows NextKeyMarker and NextVersionIdMarker until a page is not truncated', async () => {
    const asked: VersionListQuery[] = [];
    const pages: ObjectVersionPage[] = [
      toObjectVersionPage({ IsTruncated: true, NextKeyMarker: 'a', NextVersionIdMarker: V1, Versions: [{ Key: 'a', VersionId: V2 }] }),
      toObjectVersionPage({ IsTruncated: true, NextKeyMarker: 'b', NextVersionIdMarker: null, Versions: [{ Key: 'a', VersionId: V1 }] }),
      toObjectVersionPage({ IsTruncated: false, Versions: [{ Key: 'b', VersionId: 'null' }] }),
    ];
    const seen: string[] = [];
    for await (const page of pageVersions(async (q) => {
      asked.push(q);
      return pages[asked.length - 1];
    }, { prefix: 'p', maxResults: 1 })) {
      seen.push(...page.versions.map((v) => `${v.key}@${v.versionId}`));
    }
    expect(seen).toEqual([`a@${V2}`, `a@${V1}`, 'b@null']);
    expect(asked).toEqual([
      { prefix: 'p', maxResults: 1 },
      { prefix: 'p', maxResults: 1, keyMarker: 'a', versionIdMarker: V1 },
      { prefix: 'p', maxResults: 1, keyMarker: 'b', versionIdMarker: null },
    ]);
  });

  it('stops when a truncated page does not advance', async () => {
    let calls = 0;
    const stuck = toObjectVersionPage({ IsTruncated: true, NextKeyMarker: 'a', NextVersionIdMarker: V1 });
    for await (const _ of pageVersions(async () => {
      calls++;
      return stuck;
    }, { keyMarker: 'a', versionIdMarker: V1 })) {
      // drain
    }
    expect(calls).toBe(1);
  });
});

describe('REST client versioning routes', () => {
  it('sends the versioning, retention, listing, and restore routes', async () => {
    const captured: Captured[] = [];
    const client = new PepperXClient('http://node', {
      fetch: fakeFetch(captured, (url) => {
        if (url.includes('/versioning')) return json({ State: 'Enabled' });
        if (url.includes('/retention')) return json({ NoncurrentVersionExpirationDays: 30, NewerNoncurrentVersions: null, ExpiredObjectDeleteMarkerCleanup: true });
        if (url.includes('/versions')) return json(PAGE);
        return json({ Key: 'a/b', SourceVersionId: V1, VersionId: V3 });
      }),
    });
    expect(await client.getVersioning('docs')).toBe('Enabled');
    expect(await client.setVersioning('docs', 'Enabled')).toBe('Enabled');
    expect(await client.getRetention('docs')).toEqual({
      noncurrentVersionExpirationDays: 30,
      newerNoncurrentVersions: null,
      expiredObjectDeleteMarkerCleanup: true,
    });
    await client.setRetention('docs', { noncurrentVersionExpirationDays: 30, expiredObjectDeleteMarkerCleanup: true });
    const page = await client.listVersions('docs', { prefix: 'logs/', delimiter: '/', maxResults: 2 });
    expect(page.versions).toHaveLength(2);
    await client.listVersions('docs');
    await client.enumerateVersions('docs', { keyMarker: 'k', versionIdMarker: V1 });
    const restored = await client.restoreVersion('docs', 'a/b', V1);
    expect(restored).toMatchObject({ key: 'a/b', sourceVersionId: V1, versionId: V3 });

    expect(captured.map((c) => `${c.method} ${c.url}`)).toEqual([
      'GET http://node/v1.0/containers/docs/versioning',
      'PUT http://node/v1.0/containers/docs/versioning',
      'GET http://node/v1.0/containers/docs/retention',
      'PUT http://node/v1.0/containers/docs/retention',
      'GET http://node/v1.0/containers/docs/versions?prefix=logs%2F&delimiter=%2F&maxResults=2',
      'GET http://node/v1.0/containers/docs/versions',
      'POST http://node/v1.0/containers/docs/versions/enumerate',
      `POST http://node/v1.0/containers/docs/object/restore?key=a%2Fb&versionId=${V1}`,
    ]);
    expect(JSON.parse(captured[1].body!)).toEqual({ State: 'Enabled' });
    expect(JSON.parse(captured[3].body!)).toEqual({
      NoncurrentVersionExpirationDays: 30,
      NewerNoncurrentVersions: null,
      ExpiredObjectDeleteMarkerCleanup: true,
    });
    expect(JSON.parse(captured[6].body!)).toEqual({ KeyMarker: 'k', VersionIdMarker: V1 });
  });

  it('puts versionId on object reads, metadata, HEAD, deletes, and metadata updates', async () => {
    const captured: Captured[] = [];
    const client = new PepperXClient('http://node', {
      fetch: fakeFetch(captured, (url, method) => {
        if (method === 'DELETE') return new Response(null, { status: 204, headers: { 'x-pepperx-version-id': V1 } });
        if (method === 'HEAD') return new Response(null, { status: 200 });
        if (url.includes('/metadata')) return json({ Key: 'k', VersionId: V1, IsLatest: false });
        return new Response(new Uint8Array([1, 2]), { headers: { 'x-pepperx-version-id': V1 } });
      }),
    });
    const read = await client.readObject('c', 'k', { versionId: V1 });
    expect(read?.versionId).toBe(V1);
    await client.openObject('c', 'k', { versionId: 'null' });
    const meta = await client.readObjectMetadata('c', 'k', { versionId: V1 });
    expect(meta?.versionId).toBe(V1);
    expect(await client.objectExists('c', 'k', { versionId: V1 })).toBe(true);
    await client.updateObjectMetadata('c', 'k', { labels: ['x'], versionId: V1 });
    const deleted = await client.deleteObjectResult('c', 'k', { versionId: V1 });
    expect(deleted).toMatchObject({ deleted: true, versionId: V1, isDeleteMarker: false, deleteMarkerCreated: false });
    expect(await client.deleteObject('c', 'k')).toBe(true);

    expect(captured.map((c) => `${c.method} ${c.url}`)).toEqual([
      `GET http://node/v1.0/containers/c/object?key=k&versionId=${V1}`,
      'GET http://node/v1.0/containers/c/object?key=k&versionId=null',
      `GET http://node/v1.0/containers/c/object/metadata?key=k&versionId=${V1}`,
      `HEAD http://node/v1.0/containers/c/object?key=k&versionId=${V1}`,
      `PUT http://node/v1.0/containers/c/object/metadata?key=k&versionId=${V1}`,
      `DELETE http://node/v1.0/containers/c/object?key=k&versionId=${V1}`,
      'DELETE http://node/v1.0/containers/c/object?key=k',
    ]);
  });

  it('sends IncludeVersions on a backup', async () => {
    const captured: Captured[] = [];
    const client = new PepperXClient('http://node', { fetch: fakeFetch(captured, () => json({ Id: 'b' })) });
    await client.createBackup({ container: 'c', includeVersions: true });
    await client.createBackup({ container: 'c' });
    expect(JSON.parse(captured[0].body!)).toEqual({ Container: 'c', IncludeVersions: true });
    expect(JSON.parse(captured[1].body!)).toEqual({ Container: 'c' });
  });

  it('pages with allVersions over the enumerate route', async () => {
    const captured: Captured[] = [];
    let n = 0;
    const client = new PepperXClient('http://node', {
      fetch: fakeFetch(captured, () => {
        n++;
        return n === 1
          ? json({ IsTruncated: true, NextKeyMarker: 'a', NextVersionIdMarker: V1, Versions: [{ Key: 'a', VersionId: V2 }] })
          : json({ IsTruncated: false, Versions: [{ Key: 'a', VersionId: V1 }] });
      }),
    });
    const ids: string[] = [];
    for await (const v of client.allVersions('c', { maxResults: 1 })) ids.push(v.versionId);
    expect(ids).toEqual([V2, V1]);
    expect(captured.map((c) => JSON.parse(c.body!))).toEqual([
      { MaxResults: 1 },
      { MaxResults: 1, KeyMarker: 'a', VersionIdMarker: V1 },
    ]);
  });

  it('tells a missing object (null) from a missing version (NoSuchVersionError)', async () => {
    const client = new PepperXClient('http://node', {
      fetch: fakeFetch([], (url) =>
        url.includes('versionId=')
          ? json({ Error: 'NoSuchVersion', Message: 'no such version' }, 404)
          : json({ Error: 'NotFound', Message: 'not found' }, 404),
      ),
    });
    expect(await client.readObject('c', 'k')).toBeNull();
    expect(await client.readObjectMetadata('c', 'k')).toBeNull();
    await expect(client.readObject('c', 'k', { versionId: V1 })).rejects.toBeInstanceOf(NoSuchVersionError);
    await expect(client.readObjectMetadata('c', 'k', { versionId: V1 })).rejects.toBeInstanceOf(NoSuchVersionError);
    expect(await client.deleteObject('c', 'k', { versionId: V1 })).toBe(false);
    expect(await client.deleteObjectResult('c', 'k', { versionId: V1 })).toBeNull();
  });

  it('raises the versioning errors', async () => {
    const marker = new PepperXClient('http://node', {
      fetch: fakeFetch([], (_url, method) =>
        method === 'HEAD'
          ? new Response(null, { status: 405, headers: { 'x-pepperx-delete-marker': 'true' } })
          : json({ Error: 'MethodNotAllowed', Message: 'delete marker' }, 405, { 'x-pepperx-delete-marker': 'true' }),
      ),
    });
    await expect(marker.readObject('c', 'k', { versionId: V1 })).rejects.toBeInstanceOf(MethodNotAllowedError);
    await expect(marker.restoreVersion('c', 'k', V1)).rejects.toBeInstanceOf(MethodNotAllowedError);
    expect(await marker.objectExists('c', 'k', { versionId: V1 })).toBe(false);

    const transition = new PepperXClient('http://node', {
      fetch: fakeFetch([], () => json({ Error: 'InvalidVersioningTransition', Message: 'cannot' }, 400)),
    });
    const error = await transition.setVersioning('c', 'Unversioned').catch((e) => e);
    expect(error).toBeInstanceOf(InvalidVersioningTransitionError);
    expect(error).toBeInstanceOf(PepperXError);
    expect(error.errorType).toBe('InvalidVersioningTransition');
    expect(error.statusCode).toBe(400);
  });
});

describe('versioning error classification', () => {
  it('knows the three codes and 405', () => {
    expect(classifyError('InvalidVersioningTransition', 400)).toBe('InvalidVersioningTransition');
    expect(classifyError('NoSuchVersion', 404)).toBe('NoSuchVersion');
    expect(classifyError('MethodNotAllowed', 405)).toBe('MethodNotAllowed');
    expect(classifyError(null, 405)).toBe('MethodNotAllowed');
    expect(errorTypeForStatus(405)).toBe('MethodNotAllowed');
    expect(createPepperXError('NoSuchVersion', 404, 'x')).toBeInstanceOf(NoSuchVersionError);
    expect(createPepperXError('MethodNotAllowed', 405, 'x').name).toBe('MethodNotAllowedError');
    expect(createPepperXError('InvalidVersioningTransition', 400, 'x').name).toBe('InvalidVersioningTransitionError');
  });

  it('names the Warden resource type and audit event', () => {
    const resource: WardenResourceType = 'objectVersion';
    const event: WardenAuditEventType = 'objectVersionDeleted';
    const snapshots: WardenResourceType[] = ['snapshot', 'snapshotContent'];
    expect([resource, event, ...snapshots]).toEqual(['objectVersion', 'objectVersionDeleted', 'snapshot', 'snapshotContent']);
  });
});

/** A socket that answers each operation from a table and records what was sent. */
class FakeSocket implements WebSocketLike {
  static last: FakeSocket | null = null;
  static replies: Record<string, (envelope: Record<string, any>) => Record<string, any>> = {};
  sent: Record<string, any>[] = [];
  private listeners = new Map<string, ((event: any) => void)[]>();

  constructor() {
    FakeSocket.last = this;
    setTimeout(() => this.emit('open', {}), 0);
  }

  send(data: string): void {
    const envelope = JSON.parse(data);
    this.sent.push(envelope);
    const make = FakeSocket.replies[envelope.Operation];
    const reply = { RequestId: envelope.RequestId, Success: true, StatusCode: 200, ...(make ? make(envelope) : { Result: {} }) };
    setTimeout(() => this.emit('message', { data: JSON.stringify(reply) }), 0);
  }

  close(): void {}

  addEventListener(type: string, listener: (event: any) => void): void {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  private emit(type: string, event: unknown): void {
    for (const listener of this.listeners.get(type) ?? []) listener(event);
  }
}

describe('WebSocket client versioning operations', () => {
  it('sends the six operations and VersionId on reads and deletes', async () => {
    FakeSocket.replies = {
      ContainerVersioningRead: () => ({ Result: { State: 'Suspended' } }),
      ContainerVersioningUpdate: (e) => ({ Result: { State: e.Body.State } }),
      ContainerRetentionRead: () => ({ Result: { NoncurrentVersionExpirationDays: 7 } }),
      ContainerRetentionUpdate: (e) => ({ Result: e.Body }),
      ObjectVersionList: () => ({ Result: { ...PAGE, IsTruncated: false } }),
      ObjectVersionRestore: (e) => ({ Result: { Key: e.Key, SourceVersionId: e.VersionId, VersionId: V3 } }),
      ObjectRead: () => ({ Result: { VersionId: V1, ValueType: 'String' }, DataBase64: 'AQI=' }),
      ObjectReadMetadata: () => ({ Result: { Key: 'k', VersionId: V1, IsDeleteMarker: true } }),
      ObjectDelete: () => ({
        StatusCode: 204,
        Result: { Deleted: true, VersionId: V3, IsDeleteMarker: true, DeleteMarkerCreated: true, DeleteMarkerVersionId: V3, PromotedVersionId: null },
      }),
    };
    const client = new PepperXWebsocketClient('ws://node/', { WebSocketImpl: FakeSocket });
    await client.connect();
    expect(await client.getVersioning('docs')).toBe('Suspended');
    expect(await client.setVersioning('docs', 'Enabled')).toBe('Enabled');
    expect((await client.getRetention('docs')).noncurrentVersionExpirationDays).toBe(7);
    expect(await client.setRetention('docs', { newerNoncurrentVersions: 5 })).toEqual({
      noncurrentVersionExpirationDays: null,
      newerNoncurrentVersions: 5,
      expiredObjectDeleteMarkerCleanup: false,
    });
    const page = await client.listVersions('docs', { maxResults: 2 }, 'logs/a.txt');
    expect(page.versions).toHaveLength(2);
    await client.listVersions('docs');
    expect(await client.restoreVersion('docs', 'k', V1)).toMatchObject({ key: 'k', sourceVersionId: V1, versionId: V3 });
    expect(await client.readObject('docs', 'k', { versionId: V1 })).toEqual(new Uint8Array([1, 2]));
    expect((await client.readObjectResult('docs', 'k', { versionId: V1 }))?.versionId).toBe(V1);
    expect((await client.readObjectMetadata('docs', 'k', { versionId: V1 }))?.isDeleteMarker).toBe(true);
    expect(await client.deleteObjectResult('docs', 'k')).toEqual({
      deleted: true,
      versionId: V3,
      isDeleteMarker: true,
      deleteMarkerCreated: true,
      deleteMarkerVersionId: V3,
      promotedVersionId: null,
    });
    expect(await client.deleteObject('docs', 'k', { versionId: V3 })).toBe(true);
    await client.createBackup({ container: 'docs', includeVersions: true });

    const sent = FakeSocket.last!.sent;
    expect(sent.map((e) => e.Operation)).toEqual([
      'ContainerVersioningRead',
      'ContainerVersioningUpdate',
      'ContainerRetentionRead',
      'ContainerRetentionUpdate',
      'ObjectVersionList',
      'ObjectVersionList',
      'ObjectVersionRestore',
      'ObjectRead',
      'ObjectRead',
      'ObjectReadMetadata',
      'ObjectDelete',
      'ObjectDelete',
      'BackupCreate',
    ]);
    expect(sent[0]).toMatchObject({ Container: 'docs' });
    expect(sent[1].Body).toEqual({ State: 'Enabled' });
    expect(sent[3].Body).toEqual({ NoncurrentVersionExpirationDays: null, NewerNoncurrentVersions: 5, ExpiredObjectDeleteMarkerCleanup: false });
    expect(sent[4]).toMatchObject({ Container: 'docs', Key: 'logs/a.txt', Body: { MaxResults: 2 } });
    expect('Key' in sent[5]).toBe(false);
    expect(sent[6]).toMatchObject({ Key: 'k', VersionId: V1 });
    expect(sent[7]).toMatchObject({ Key: 'k', VersionId: V1 });
    expect(sent[9]).toMatchObject({ Key: 'k', VersionId: V1 });
    expect('VersionId' in sent[10]).toBe(false);
    expect(sent[11]).toMatchObject({ VersionId: V3 });
    expect(sent[12].Body).toEqual({ Container: 'docs', IncludeVersions: true });
    await client.close();
  });

  it('raises NoSuchVersion and MethodNotAllowed, and resolves null for a missing object', async () => {
    FakeSocket.replies = {
      ObjectRead: (e) =>
        e.VersionId === V1
          ? { Success: false, StatusCode: 404, Error: { Error: 'NoSuchVersion', Message: 'none' } }
          : e.VersionId === V2
            ? { Success: false, StatusCode: 405, Error: { Error: 'MethodNotAllowed', Message: 'marker' } }
            : { Success: false, StatusCode: 404, Error: { Error: 'NotFound', Message: 'none' } },
    };
    const client = new PepperXWebsocketClient('ws://node/', { WebSocketImpl: FakeSocket });
    await client.connect();
    expect(await client.readObject('c', 'k')).toBeNull();
    await expect(client.readObject('c', 'k', { versionId: V1 })).rejects.toBeInstanceOf(NoSuchVersionError);
    await expect(client.readObject('c', 'k', { versionId: V2 })).rejects.toBeInstanceOf(MethodNotAllowedError);
    await client.close();
  });
});
