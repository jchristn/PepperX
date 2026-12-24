/**
 * Unit tests for key renames and the file-path error codes: `sdk/fixtures/files/key-renames.json` over a fake `fetch`.
 * No node is needed.
 */

import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import {
  AlreadyExistsError,
  InvalidKeyError,
  IsADirectoryError,
  NameCaseConflictError,
  NotADirectoryError,
  NotAFileError,
  PepperXClient,
  PepperXError,
  RenameCycleError,
  classifyError,
  createPepperXError,
  keyRenameQueryToString,
  keyRenameQueryToWire,
  toKeyRename,
} from '../src/index.js';
import type { KeyRename, KeyRenameQuery } from '../src/index.js';

const FIXTURE = JSON.parse(readFileSync(new URL('../../fixtures/files/key-renames.json', import.meta.url), 'utf-8')) as {
  Enumerate: { Rest: { Method: string; Path: string }; Request: Record<string, unknown> };
  Csv: { Rest: { Method: string; Path: string; Accept: string }; Body: string };
  Page: Record<string, any>;
  Errors: { Exception: string; Body: Record<string, any> }[];
};

const CSV_HEADER = 'container,old_key,old_key_base64,new_key,rule,renamed_utc';

const ERROR_TYPES: Record<string, new (...args: any[]) => PepperXError> = {
  InvalidKey: InvalidKeyError,
  AlreadyExists: AlreadyExistsError,
  NotADirectory: NotADirectoryError,
  IsADirectory: IsADirectoryError,
  NotAFile: NotAFileError,
  RenameCycle: RenameCycleError,
  NameCaseConflict: NameCaseConflictError,
};

interface Captured {
  method: string;
  path: string;
  body: any;
  accept: string | null;
}

function restClient(captured: Captured[], respond: (index: number) => Response): PepperXClient {
  const fetch = (async (input: string, init?: RequestInit) => {
    const url = new URL(input);
    const headers = (init?.headers ?? {}) as Record<string, string>;
    const body = typeof init?.body === 'string' ? JSON.parse(init.body) : null;
    captured.push({ method: init?.method ?? 'GET', path: url.pathname + url.search, body, accept: headers.Accept ?? null });
    return respond(captured.length - 1);
  }) as unknown as typeof globalThis.fetch;
  return new PepperXClient('http://test', { fetch });
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } });

const csv = (body: string) => new Response(body, { status: 200, headers: { 'content-type': 'text/csv' } });

const fixtureQuery = (): KeyRenameQuery => ({
  maxResults: 25,
  ordering: 'CreatedAscending',
  container: 'shop',
  rule: 'NulByte',
});

function checkPage(objects: KeyRename[]): void {
  const expected = FIXTURE.Page.Objects as Record<string, any>[];
  expect(objects).toHaveLength(expected.length);
  objects.forEach((actual, i) => {
    const wire = expected[i];
    expect(actual).toEqual({
      id: wire.Id,
      containerId: wire.ContainerId,
      containerName: wire.ContainerName,
      objectId: wire.ObjectId,
      oldKey: wire.OldKey,
      oldKeyBase64: wire.OldKeyBase64,
      newKey: wire.NewKey,
      rule: wire.Rule,
      renamedUtc: new Date('2026-12-21T04:00:12Z'),
    });
  });
}

describe('key renames', () => {
  it('enumerateKeyRenames sends its query and maps every field, text and binary old keys', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json(FIXTURE.Page));
    const page = await client.enumerateKeyRenames(fixtureQuery());
    expect(`${captured[0].method} ${captured[0].path}`).toBe(`${FIXTURE.Enumerate.Rest.Method} ${FIXTURE.Enumerate.Rest.Path}`);
    expect(captured[0].body).toMatchObject(FIXTURE.Enumerate.Request);
    expect(page.totalRecords).toBe(2);
    expect(page.endOfResults).toBe(true);
    checkPage(page.objects);
  });

  it('sends the default page without filters, and maps a sparse record', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => json({ Objects: [{ Id: 'kre_x' }] }));
    const page = await client.enumerateKeyRenames();
    expect(captured[0].body.MaxResults).toBe(100);
    expect(captured[0].body).not.toHaveProperty('Container');
    expect(captured[0].body).not.toHaveProperty('Rule');
    expect(page.objects[0]).toMatchObject({ id: 'kre_x', objectId: null, oldKey: null, oldKeyBase64: null, rule: 'EmptySegment' });
    expect(toKeyRename({}).renamedUtc).toEqual(new Date(0));
    expect(keyRenameQueryToWire({ container: 'a', rule: 'TargetTaken' })).toMatchObject({ Container: 'a', Rule: 'TargetTaken' });
  });

  it('allKeyRenames follows tokens and keeps the query', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, (index) =>
      json({
        MaxResults: 1,
        EndOfResults: index === 2,
        ContinuationToken: index < 2 ? `t${index}` : null,
        Objects: [{ Id: `kre_${index}`, NewKey: `k${index}`, Rule: 'DotSegment' }],
      }),
    );
    const query: KeyRenameQuery = { maxResults: 1, container: 'shop' };
    const ids: string[] = [];
    for await (const rename of client.allKeyRenames(query)) ids.push(rename.id);
    expect(ids).toEqual(['kre_0', 'kre_1', 'kre_2']);
    expect(captured.map((request) => `${request.body.Container}:${request.body.ContinuationToken ?? ''}`)).toEqual([
      'shop:',
      'shop:t0',
      'shop:t1',
    ]);
    expect(query).toEqual({ maxResults: 1, container: 'shop' });
  });

  it('exportKeyRenamesCsv asks for text/csv with the filters and returns the body as sent', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => csv(FIXTURE.Csv.Body));
    const text = await client.exportKeyRenamesCsv(fixtureQuery());
    expect(`${captured[0].method} ${captured[0].path}`).toBe(`${FIXTURE.Csv.Rest.Method} ${FIXTURE.Csv.Rest.Path}`);
    expect(captured[0].accept).toBe(FIXTURE.Csv.Rest.Accept);
    expect(captured[0].body).toBeNull();
    expect(text).toBe(FIXTURE.Csv.Body);
    expect(text.startsWith(`${CSV_HEADER}\n`)).toBe(true);
  });

  it('exportKeyRenamesCsv without filters sends no query string; dates and names are escaped; a refusal throws', async () => {
    const captured: Captured[] = [];
    const client = restClient(captured, () => csv(`${CSV_HEADER}\n`));
    expect(await client.exportKeyRenamesCsv()).toBe(`${CSV_HEADER}\n`);
    expect(captured[0].path).toBe('/v1.0/admin/key-renames');
    expect(
      keyRenameQueryToString({
        container: 'a b',
        createdAfterUtc: new Date('2026-12-20T00:00:00Z'),
        createdBeforeUtc: new Date('2026-12-22T00:00:00Z'),
      }),
    ).toBe('?container=a%20b&createdAfterUtc=2026-12-20T00%3A00%3A00.000Z&createdBeforeUtc=2026-12-22T00%3A00%3A00.000Z');
    expect(keyRenameQueryToString({ maxResults: 5, skip: 3 })).toBe('');

    const refused = restClient([], () => json({ Error: 'BadRequest', Message: 'rule must be one of EmptySegment.', StatusCode: 400 }, 400));
    const error = await refused.exportKeyRenamesCsv({ container: 'shop' }).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(PepperXError);
    expect((error as PepperXError).errorType).toBe('BadRequest');
    expect((error as PepperXError).statusCode).toBe(400);
  });
});

describe('file-path errors', () => {
  it.each(FIXTURE.Errors.map((error) => [error.Exception, error] as const))(
    '%s is classified as itself and thrown as its own error',
    async (code, error) => {
      const status = error.Body.StatusCode as number;
      expect(classifyError(code, status)).toBe(code);
      expect(createPepperXError(code, status, 'x')).toBeInstanceOf(ERROR_TYPES[code]);
      const client = restClient([], () => json(error.Body, status));
      const thrown = await client.enumerateKeyRenames().catch((e: unknown) => e);
      expect(thrown).toBeInstanceOf(ERROR_TYPES[code]);
      expect(thrown).toBeInstanceOf(PepperXError);
      expect((thrown as PepperXError).errorType).toBe(code);
      expect((thrown as PepperXError).statusCode).toBe(status);
      expect((thrown as PepperXError).message).toBe(error.Body.Message);
      expect((thrown as PepperXError).name).toBe(`${code}Error`);
    },
  );

  it('InvalidKeyError carries key, reason, and part, and tolerates a missing Context', () => {
    const typed = createPepperXError('InvalidKey', 400, 'x', JSON.stringify(FIXTURE.Errors[0].Body)) as InvalidKeyError;
    expect([typed.key, typed.reason, typed.part]).toEqual(['logs//a.txt', 'EmptyPart', '']);
    const lower = new InvalidKeyError(400, 'x', '{"context":{"key":"a/b","reason":"LongPart","part":"b"}}');
    expect([lower.key, lower.reason, lower.part]).toEqual(['a/b', 'LongPart', 'b']);
    for (const body of ['{"Error":"InvalidKey"}', 'not json', null]) {
      const bare = new InvalidKeyError(400, 'x', body);
      expect([bare.key, bare.reason, bare.part]).toEqual([null, null, null]);
    }
  });
});
