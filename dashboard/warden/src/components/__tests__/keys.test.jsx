/**
 * v0.2.0 (M24-09) binary keys and the empty key: key display (`formatKey`, badges), base64 helpers,
 * `keyBase64` on every object call, empty-key action gating, and the command console's `KeyBase64` and
 * `"Key": ""`. Written against the M24.6 contract; every server call goes through a routed fetch mock.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import { AppProvider } from '../../context/AppContext.jsx';
import ToastHost from '../Toast.jsx';
import KeyLabel from '../KeyLabel.jsx';
import ReplyView from '../values/ReplyView.jsx';
import CommandConsole, { toCommandRequest } from '../values/CommandConsole.jsx';
import ObjectValueModal from '../values/ObjectValueModal.jsx';
import { TopKeysTable } from '../DataTypePanels.jsx';
import ObjectsView from '../../views/ObjectsView.jsx';
import ApiClient, { commandBody, commandQuery, normalizeKeyFields } from '../../utils/api.js';
import { indexPrefixes } from '../../utils/search.js';
import {
  EMPTY_KEY_MESSAGE,
  decodeBase64,
  emptyKeyGate,
  encodeArguments,
  encodeBase64,
  formatKey,
  formatKeyRef,
  isBinaryKey,
  isEmptyKey,
  keyBody,
  keyId,
  keyQuery,
  objectKeyOf,
  quoteBytes,
  resolveKey,
  tokenizeCommandBytes,
} from '../../utils/keys.js';

const ENDPOINT = 'http://node:8000';
const BYTES = Uint8Array.from([0xff, 0x00, 0x61, 0x62, 0x63]); // "\xff\x00abc"
const B64 = '/wBhYmM=';
const BINARY_ROW = { Key: null, KeyBase64: B64, ValueType: 'Hash', MemberCount: 2, SizeBytes: 10, CreatedUtc: '2026-12-01T00:00:00Z' };
const EMPTY_ROW = { Key: '', ValueType: 'String', SizeBytes: 3, CreatedUtc: '2026-12-01T00:00:00Z' };

function response({ status = 200, json, text, headers = {} }) {
  const lower = Object.fromEntries(Object.entries(headers).map(([name, value]) => [name.toLowerCase(), value]));
  const body = json !== undefined ? JSON.stringify(json) : text ?? '';
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: (name) => lower[name.toLowerCase()] ?? null },
    text: async () => body,
    arrayBuffer: async () => new TextEncoder().encode(body).buffer,
  };
}

function routedFetch(routes = []) {
  return vi.fn(async (url, init = {}) => {
    const method = init.method || 'GET';
    const path = String(url).replace(ENDPOINT, '');
    for (const [pattern, handler] of routes) {
      const [routeMethod, routePath] = pattern.split(' ');
      if (routeMethod === method && new RegExp(routePath).test(path)) {
        return handler({ path, init, body: typeof init.body === 'string' ? JSON.parse(init.body) : init.body });
      }
    }
    if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.3.0', Mode: 'Memory' } });
    if (path.startsWith('/v1.0/containers/enumerate')) return response({ json: { Objects: [{ Id: 'c1', Name: 'demo' }], TotalRecords: 1 } });
    return response({ json: {} });
  });
}

function renderWithApp(ui, { routes = [], path = '/' } = {}) {
  const fetchMock = routedFetch(routes);
  vi.stubGlobal('fetch', fetchMock);
  const utils = render(
    <MemoryRouter initialEntries={[path]}>
      <AppProvider>
        {ui}
        <ToastHost />
      </AppProvider>
    </MemoryRouter>,
  );
  return { ...utils, fetchMock };
}

const calls = (fetchMock, method, fragment) =>
  fetchMock.mock.calls.filter(([url, init = {}]) => (init.method || 'GET') === method && String(url).includes(fragment));

beforeEach(() => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('formatKey and quoteBytes', () => {
  it('shows text keys as they are, the empty key as "" and binary keys in redis-cli quoted form', () => {
    expect(formatKey('user:1')).toEqual({ text: 'user:1', kind: 'text' });
    expect(formatKey('café')).toEqual({ text: 'café', kind: 'text' });
    expect(formatKey('')).toEqual({ text: '""', kind: 'empty' });
    expect(formatKey(null, B64)).toEqual({ text: '"\\xff\\x00abc"', kind: 'binary' });
    expect(formatKey(null, '')).toEqual({ text: '""', kind: 'empty' });
  });

  it('escapes like redis-cli: quotes, backslash, named controls, and \\xNN in lowercase', () => {
    const bytes = Uint8Array.from([0x22, 0x5c, 0x0a, 0x0d, 0x09, 0x07, 0x08, 0x01, 0x7f, 0x80, 0xab, 0x20, 0x7e]);
    expect(quoteBytes(bytes)).toBe('"\\"\\\\\\n\\r\\t\\a\\b\\x01\\x7f\\x80\\xab ~"');
    // A UTF-8 character inside a binary key shows as its bytes, as redis-cli prints it.
    expect(formatKey(null, encodeBase64(Uint8Array.from([0xc3, 0xa9, 0xff]))).text).toBe('"\\xc3\\xa9\\xff"');
  });

  it('shows a KeyBase64 that happens to hold valid UTF-8 as text', () => {
    expect(formatKey(null, encodeBase64(new TextEncoder().encode('ok')))).toEqual({ text: 'ok', kind: 'text' });
  });

  it('accepts any key reference', () => {
    expect(formatKeyRef(BYTES).kind).toBe('binary');
    expect(formatKeyRef({ Key: null, KeyBase64: B64 }).kind).toBe('binary');
    expect(formatKeyRef({ Key: '' }).kind).toBe('empty');
    expect(formatKeyRef('a').kind).toBe('text');
    expect(isBinaryKey(BYTES)).toBe(true);
    expect(isBinaryKey('a')).toBe(false);
  });
});

describe('base64 helpers', () => {
  it('decodes the standard and URL-safe alphabets, with or without padding', () => {
    expect(Array.from(decodeBase64(B64))).toEqual(Array.from(BYTES));
    expect(Array.from(decodeBase64('_wBhYmM'))).toEqual(Array.from(BYTES));
    expect(Array.from(decodeBase64('/wBhYmM'))).toEqual(Array.from(BYTES));
    expect(Array.from(decodeBase64(''))).toEqual([]);
  });

  it('refuses text that is not base64', () => {
    expect(decodeBase64('not base64!')).toBeNull();
    expect(decodeBase64('A')).toBeNull();
    expect(decodeBase64(null)).toBeNull();
  });

  it('encodes standard base64 with padding and round-trips every byte', () => {
    expect(encodeBase64(BYTES)).toBe(B64);
    const all = Uint8Array.from({ length: 256 }, (_, index) => index);
    expect(Array.from(decodeBase64(encodeBase64(all)))).toEqual(Array.from(all));
  });
});

describe('key references', () => {
  it('resolves strings, bytes, and server models', () => {
    expect(resolveKey('a')).toEqual({ text: 'a' });
    expect(resolveKey('')).toEqual({ text: '' });
    expect(resolveKey(BYTES)).toEqual({ base64: B64 });
    expect(resolveKey(new TextEncoder().encode('é'))).toEqual({ text: 'é' });
    expect(resolveKey({ Key: null, KeyBase64: B64 })).toEqual({ base64: B64 });
    expect(resolveKey(null)).toBeNull();
  });

  it('takes Key when it is a string (including "") and KeyBase64 otherwise', () => {
    expect(objectKeyOf({ Key: 'a' })).toBe('a');
    expect(objectKeyOf(EMPTY_ROW)).toBe('');
    expect(objectKeyOf(BINARY_ROW)).toEqual({ Key: null, KeyBase64: B64 });
    expect(objectKeyOf({})).toBeNull();
  });

  it('builds the object-route query parameter and the command-interface fields', () => {
    expect(keyQuery('a b/c')).toBe('key=a%20b%2Fc');
    expect(keyQuery(BINARY_ROW)).toBe('keyBase64=%2FwBhYmM%3D');
    expect(keyQuery('')).toBe('key=');
    expect(keyBody('a')).toEqual({ Key: 'a' });
    expect(keyBody('')).toEqual({ Key: '' });
    expect(keyBody(BYTES)).toEqual({ KeyBase64: B64 });
    expect(keyBody(null)).toEqual({});
  });

  it('tells the empty key apart and gives stable identities', () => {
    expect(isEmptyKey('')).toBe(true);
    expect(isEmptyKey({ Key: null, KeyBase64: '' })).toBe(true);
    expect(isEmptyKey('a')).toBe(false);
    expect(isEmptyKey(null)).toBe(false);
    expect(keyId('a')).not.toBe(keyId({ KeyBase64: encodeBase64(new TextEncoder().encode('a')) }));
    expect(keyId(BYTES)).toBe(keyId(BINARY_ROW));
  });

  it('gates object-route actions only for the empty key', () => {
    const t = (name) => name;
    expect(emptyKeyGate('', t)).toEqual({ disabled: true, title: 'keys.emptyActionHint' });
    expect(emptyKeyGate(BINARY_ROW, t)).toEqual({});
    expect(emptyKeyGate('a', t)).toEqual({});
    expect(EMPTY_KEY_MESSAGE).toBe('The empty key is reachable only over RESP and the command interface.');
  });
});

describe('command line bytes', () => {
  const text = (tokens) => tokens.map((bytes) => new TextDecoder().decode(bytes));

  it('splits like redis-cli, with \\x escapes and the empty argument', () => {
    const tokens = tokenizeCommandBytes('GET "\\xff\\x00abc"');
    expect(tokens).toHaveLength(2);
    expect(Array.from(tokens[1])).toEqual(Array.from(BYTES));
    expect(text(tokenizeCommandBytes('GET ""'))).toEqual(['GET', '']);
    expect(text(tokenizeCommandBytes("SET k 'it''s' \"a\\\"b\""))).toEqual(['SET', 'k', 'its', 'a"b']);
    expect(text(tokenizeCommandBytes('SET 😀 "\\n"'))).toEqual(['SET', '😀', '\n']);
    expect(tokenizeCommandBytes('GET "open')).toBeNull();
    expect(tokenizeCommandBytes('   ')).toEqual([]);
  });

  it('sends arguments as text when they are UTF-8 and all in base64 otherwise', () => {
    expect(encodeArguments([new TextEncoder().encode('a')])).toEqual({ args: ['a'], argumentEncoding: null });
    expect(encodeArguments([new TextEncoder().encode('a'), BYTES])).toEqual({ args: ['YQ==', B64], argumentEncoding: 'Base64' });
  });

  it('turns a line into a request with a binary key, the empty key, or no key', () => {
    const binary = toCommandRequest('GET "\\xff\\x00abc"');
    expect(binary.command).toBe('GET');
    expect(Array.from(binary.key)).toEqual(Array.from(BYTES));
    expect(binary.args).toEqual([]);
    expect(toCommandRequest('GET ""')).toEqual({ command: 'GET', key: '', args: [] });
    expect(toCommandRequest('DBSIZE')).toEqual({ command: 'DBSIZE', key: null, args: [] });
    expect(toCommandRequest('SET k "\\xff"')).toEqual({ command: 'SET', key: 'k', args: [encodeBase64(Uint8Array.from([0xff]))], argumentEncoding: 'Base64' });
    expect(toCommandRequest('HGET f', BINARY_ROW)).toEqual({ command: 'HGET', key: BINARY_ROW, args: ['f'] });
  });
});

describe('ApiClient key addressing', () => {
  const okJson = (payload) => ({ ok: true, status: 200, headers: { get: () => null }, text: async () => JSON.stringify(payload) });

  it('sends keyBase64 instead of key on every object route for a binary key', async () => {
    const fetchMock = vi.fn().mockResolvedValue(okJson({}));
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient(ENDPOINT);

    await client.writeObject('c', BYTES, new Uint8Array([1]), { noOverwrite: true });
    await client.readObjectMetadata('c', BINARY_ROW);
    await client.updateObjectMetadata('c', BINARY_ROW, { Labels: [] });
    await client.updateObjectExpiry('c', BINARY_ROW, { TtlSeconds: 5 });
    await client.deleteObject('c', BINARY_ROW);
    await client.writeEnvelope('c', BINARY_ROW, { Type: 'Hash', Value: {} });

    const urls = fetchMock.mock.calls.map(([url]) => String(url));
    expect(urls).toEqual([
      `${ENDPOINT}/v1.0/containers/c/object?keyBase64=%2FwBhYmM%3D&nooverwrite=true`,
      `${ENDPOINT}/v1.0/containers/c/object/metadata?keyBase64=%2FwBhYmM%3D`,
      `${ENDPOINT}/v1.0/containers/c/object/metadata?keyBase64=%2FwBhYmM%3D`,
      `${ENDPOINT}/v1.0/containers/c/object/expiry?keyBase64=%2FwBhYmM%3D`,
      `${ENDPOINT}/v1.0/containers/c/object?keyBase64=%2FwBhYmM%3D`,
      `${ENDPOINT}/v1.0/containers/c/object?keyBase64=%2FwBhYmM%3D`,
    ]);
    expect(client.objectUrl('c', BINARY_ROW)).toBe(`${ENDPOINT}/v1.0/containers/c/object?keyBase64=%2FwBhYmM%3D`);
    expect(client.objectUrl('c', 'a')).toBe(`${ENDPOINT}/v1.0/containers/c/object?key=a`);
  });

  it('reads a value by keyBase64 with paging and keeps the empty key in the query', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      status: 200,
      headers: { get: () => null },
      arrayBuffer: async () => new ArrayBuffer(0),
    });
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient(ENDPOINT);

    await client.readValue('c', BINARY_ROW, { offset: 10, count: 5 });
    await client.readValue('c', 'k');
    expect(String(fetchMock.mock.calls[0][0])).toBe(`${ENDPOINT}/v1.0/containers/c/object?keyBase64=%2FwBhYmM%3D&offset=10&count=5`);
    expect(String(fetchMock.mock.calls[1][0])).toBe(`${ENDPOINT}/v1.0/containers/c/object?key=k`);
  });

  it('puts text keys in ?key=, and the empty key and binary keys in the command body', async () => {
    expect(commandQuery('a')).toBe('?key=a');
    expect(commandQuery('')).toBe('');
    expect(commandQuery(BYTES)).toBe('');
    expect(commandQuery(null)).toBe('');
    expect(commandBody('a', 'GET')).toEqual({ Command: 'GET', Arguments: [] });
    expect(commandBody('', 'GET')).toEqual({ Command: 'GET', Arguments: [], Key: '' });
    expect(commandBody(BINARY_ROW, 'GET')).toEqual({ Command: 'GET', Arguments: [], KeyBase64: B64 });
    expect(commandBody(null, 'DBSIZE')).toEqual({ Command: 'DBSIZE', Arguments: [] });
    expect(commandBody('k', 'SET', [B64], { argumentEncoding: 'Base64' })).toEqual({
      Command: 'SET',
      Arguments: [B64],
      ArgumentEncoding: 'Base64',
    });

    const fetchMock = vi.fn().mockResolvedValue(okJson({ Reply: null }));
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient(ENDPOINT);
    await client.command('c', '', 'GET');
    await client.command('c', BYTES, 'GET');
    expect(String(fetchMock.mock.calls[0][0])).toBe(`${ENDPOINT}/v1.0/containers/c/command`);
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ Command: 'GET', Arguments: [], Key: '' });
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ Command: 'GET', Arguments: [], KeyBase64: B64 });
  });

  it('turns transaction and watch key references into Key or KeyBase64', async () => {
    expect(normalizeKeyFields({ key: BYTES, Version: 3 })).toEqual({ KeyBase64: B64, Version: 3 });
    expect(normalizeKeyFields({ key: '', Command: 'GET' })).toEqual({ Key: '', Command: 'GET' });
    expect(normalizeKeyFields({ Key: 'a', Command: 'GET' })).toEqual({ Key: 'a', Command: 'GET' });

    const fetchMock = vi.fn().mockResolvedValue(okJson({ Executed: true, Replies: [] }));
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient(ENDPOINT);
    await client.transaction('c', [{ key: BINARY_ROW, Command: 'INCR', Arguments: [] }], [{ key: BYTES, Version: 1 }]);
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({
      Commands: [{ KeyBase64: B64, Command: 'INCR', Arguments: [] }],
      Watch: [{ KeyBase64: B64, Version: 1 }],
    });
  });
});

describe('index prefixes', () => {
  it('reads the top-level PrefixesBase64 at the positions where prefixes is null', () => {
    expect(indexPrefixes({ prefixes: ['doc:', null, ''] }, { PrefixesBase64: [null, B64, null] })).toEqual(['doc:', '"\\xff\\x00abc"', '""']);
    expect(indexPrefixes({ prefixes: ['doc:'], PrefixesBase64: [B64] })).toEqual(['doc:']);
    expect(indexPrefixes({ prefixes: ['a'] })).toEqual(['a']);
    expect(indexPrefixes({}, { PrefixesBase64: [B64] })).toEqual(['"\\xff\\x00abc"']);
  });
});

describe('KeyLabel and ReplyView', () => {
  it('badges binary keys and the empty key, and leaves text keys plain', () => {
    const { rerender } = render(<KeyLabel item={BINARY_ROW} />);
    expect(screen.getByText('"\\xff\\x00abc"')).toBeInTheDocument();
    expect(screen.getByText('binary')).toBeInTheDocument();
    rerender(<KeyLabel item={EMPTY_ROW} />);
    expect(screen.getByText('""')).toBeInTheDocument();
    expect(screen.getByText('empty key')).toBeInTheDocument();
    rerender(<KeyLabel value="user:1" />);
    expect(screen.getByText('user:1')).toBeInTheDocument();
    expect(screen.queryByText('binary')).toBeNull();
  });

  it('decodes a base64 reply, badging strings that are not UTF-8', () => {
    render(<ReplyView reply={['0', [encodeBase64(new TextEncoder().encode('k1')), B64]]} encoding="Base64" />);
    expect(screen.getByText('"k1"')).toBeInTheDocument();
    expect(screen.getByText('"\\xff\\x00abc"', { exact: false })).toBeInTheDocument();
    expect(screen.getAllByText('binary')).toHaveLength(1);
  });
});

describe('CommandConsole with binary and empty keys', () => {
  it('sends "Key": "" for GET "" and KeyBase64 for a quoted binary key', async () => {
    const { fetchMock } = renderWithApp(<CommandConsole container="demo" />, {
      routes: [['POST /v1.0/containers/demo/command', () => response({ json: { Reply: 'v' } })]],
    });
    const input = screen.getByLabelText('Command');
    fireEvent.change(input, { target: { value: 'GET ""' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(calls(fetchMock, 'POST', '/command')).toHaveLength(1));
    let [url, init] = calls(fetchMock, 'POST', '/command')[0];
    expect(String(url)).toBe(`${ENDPOINT}/v1.0/containers/demo/command`);
    expect(JSON.parse(init.body)).toEqual({ Command: 'GET', Arguments: [], Key: '' });

    await waitFor(() => expect(input).not.toBeDisabled());
    fireEvent.change(input, { target: { value: 'GET "\\xff\\x00abc"' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(calls(fetchMock, 'POST', '/command')).toHaveLength(2));
    [url, init] = calls(fetchMock, 'POST', '/command')[1];
    expect(String(url)).toBe(`${ENDPOINT}/v1.0/containers/demo/command`);
    expect(JSON.parse(init.body)).toEqual({ Command: 'GET', Arguments: [], KeyBase64: B64 });
  });

  it('binds to a binary key, showing it quoted and sending its KeyBase64', async () => {
    const { fetchMock } = renderWithApp(<CommandConsole container="demo" objectKey={{ Key: null, KeyBase64: B64 }} />, {
      routes: [['POST /v1.0/containers/demo/command', () => response({ json: { Reply: 1 } })]],
    });
    expect(screen.getByText('"\\xff\\x00abc" >')).toBeInTheDocument();
    const input = screen.getByLabelText('Command');
    fireEvent.change(input, { target: { value: 'HLEN' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(calls(fetchMock, 'POST', '/command')).toHaveLength(1));
    expect(JSON.parse(calls(fetchMock, 'POST', '/command')[0][1].body)).toEqual({ Command: 'HLEN', Arguments: [], KeyBase64: B64 });
  });
});

describe('ObjectValueModal and the empty key', () => {
  it('opens on the console, disables the value tab, download, and delete, and binds "Key": ""', async () => {
    const onDelete = vi.fn();
    const { fetchMock } = renderWithApp(<ObjectValueModal detail={EMPTY_ROW} container="demo" onClose={() => {}} onDelete={onDelete} />, {
      routes: [['POST /v1.0/containers/demo/command', () => response({ json: { Reply: 'abc' } })]],
    });
    const valueTab = await screen.findByRole('tab', { name: 'Value' });
    expect(valueTab).toBeDisabled();
    expect(valueTab).toHaveAttribute('title', expect.stringContaining('command console'));
    expect(screen.getByRole('tab', { name: 'Console' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('button', { name: 'Delete' })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Download/ })).toBeDisabled();
    expect(screen.getAllByText('empty key').length).toBeGreaterThan(0);

    const input = screen.getByLabelText('Command');
    fireEvent.change(input, { target: { value: 'GET' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(calls(fetchMock, 'POST', '/command')).toHaveLength(1));
    expect(JSON.parse(calls(fetchMock, 'POST', '/command')[0][1].body)).toEqual({ Command: 'GET', Arguments: [], Key: '' });
    // No object route was called for the empty key.
    expect(calls(fetchMock, 'GET', '/object')).toHaveLength(0);
  });

  it('reads a binary key by keyBase64', async () => {
    const { fetchMock } = renderWithApp(<ObjectValueModal detail={BINARY_ROW} container="demo" onClose={() => {}} />, {
      routes: [
        [
          'GET /v1.0/containers/demo/object\\?',
          () =>
            response({
              text: JSON.stringify({ Type: 'Hash', Encoding: 'Utf8', Value: { f: 'v' }, Count: 1 }),
              headers: { 'Content-Type': 'application/vnd.pepperx.value+json' },
            }),
        ],
      ],
    });
    await waitFor(() => expect(calls(fetchMock, 'GET', '/object?')).not.toHaveLength(0));
    expect(String(calls(fetchMock, 'GET', '/object?')[0][0])).toContain('/object?keyBase64=%2FwBhYmM%3D');
    expect(screen.getByRole('link', { name: /Download/ })).toHaveAttribute('href', `${ENDPOINT}/v1.0/containers/demo/object?keyBase64=%2FwBhYmM%3D`);
  });
});

describe('Listings with binary and empty keys', () => {
  it('links top keys by keyBase64 or key', () => {
    render(
      <MemoryRouter>
        <TopKeysTable keys={[{ Key: null, KeyBase64: B64, Container: 'demo', ValueType: 'Hash', AccountedBytes: 10 }, { Key: '', Container: 'demo', ValueType: 'String', AccountedBytes: 5 }]} />
      </MemoryRouter>,
    );
    expect(screen.getByText('binary').closest('a')).toHaveAttribute('href', '/data/objects?container=demo&keyBase64=%2FwBhYmM%3D');
    expect(screen.getByText('empty key').closest('a')).toHaveAttribute('href', '/data/objects?container=demo&key=');
  });

  it('shows badges in the Objects view, gates the empty key, and reads a binary row by keyBase64', async () => {
    const { fetchMock } = renderWithApp(<ObjectsView />, {
      path: '/objects?container=demo',
      routes: [
        ['POST /v1.0/containers/demo/objects/enumerate', () => response({ json: { Objects: [BINARY_ROW, EMPTY_ROW], TotalRecords: 2 } })],
        ['GET /v1.0/containers/demo/object/metadata', () => response({ json: BINARY_ROW })],
      ],
    });
    expect(await screen.findByText('"\\xff\\x00abc"')).toBeInTheDocument();
    expect(screen.getByText('binary')).toBeInTheDocument();
    expect(screen.getByText('empty key')).toBeInTheDocument();

    // The empty key's row menu offers the console and disables object-route actions.
    const emptyRow = screen.getByText('empty key').closest('tr');
    fireEvent.click(within(emptyRow).getByRole('button', { name: 'Actions' }));
    const items = await screen.findAllByRole('menuitem');
    const byName = Object.fromEntries(items.map((item) => [item.textContent, item]));
    expect(byName['Open in console']).not.toBeDisabled();
    expect(byName.View).toBeDisabled();
    expect(byName.Delete).toBeDisabled();
    expect(byName.View).toHaveAttribute('title', expect.stringContaining('RESP and the command interface'));
    fireEvent.keyDown(document, { key: 'Escape' });

    // Opening the binary row reads its metadata by keyBase64.
    fireEvent.click(screen.getByText('"\\xff\\x00abc"'));
    await waitFor(() => expect(calls(fetchMock, 'GET', '/object/metadata')).toHaveLength(1));
    expect(String(calls(fetchMock, 'GET', '/object/metadata')[0][0])).toContain('metadata?keyBase64=%2FwBhYmM%3D');
  });
});
