/**
 * Unit tests for binary keys and the empty key (M24). These need no node: they check the encoding
 * the SDK puts on the wire and how it reads `Key`/`KeyBase64` back, against the M24.6 contract.
 */

import { describe, expect, it } from 'vitest';

import {
  CommandReply,
  EMPTY_KEY_MESSAGE,
  PepperXClient,
  PepperXError,
  PepperXWebsocketClient,
  SearchIndexInfo,
  TimeSeriesValue,
  assertTextKey,
  commandToWire,
  formatKey,
  isEmptyKey,
  isTextKey,
  keyBytesToText,
  keyOf,
  keyToBytes,
  keyToQuery,
  keyToWire,
  parseValueEnvelope,
  quoteBytes,
  readKey,
  transactionToWire,
} from '../src/index.js';
import type { WebSocketLike } from '../src/index.js';
import { toExpiryResult, toObjectEvent, toObjectMetadata, toTopKeys, toWriteResult } from '../src/mappers.js';

const encoder = new TextEncoder();
const FF = new Uint8Array([0xff]);
const NASTY = new Uint8Array([0x00, 0x61, 0xff, 0x80, 0x22, 0x5c, 0x0a]);

describe('key encoding', () => {
  it('sends text in Key, bytes in KeyBase64, and the empty key as Key ""', () => {
    expect(keyToWire('user:1')).toEqual({ Key: 'user:1' });
    expect(keyToWire('')).toEqual({ Key: '' });
    expect(keyToWire(new Uint8Array())).toEqual({ Key: '' });
    expect(keyToWire(FF)).toEqual({ KeyBase64: '/w==' });
    expect(keyToWire(encoder.encode('café'))).toEqual({ KeyBase64: 'Y2Fmw6k=' });
    expect(keyToWire(null)).toEqual({});
    expect(keyToWire(undefined)).toEqual({});
    expect(keyToWire(FF, 'DestinationKey')).toEqual({ DestinationKeyBase64: '/w==' });
  });

  it('builds REST key parameters', () => {
    expect(keyToQuery('a b/c')).toBe('key=a%20b%2Fc');
    expect(keyToQuery('')).toBe('key=');
    expect(keyToQuery(new Uint8Array())).toBe('key=');
    expect(keyToQuery(new Uint8Array([0xfb, 0xff]))).toBe('keyBase64=%2B%2F8%3D');
  });

  it('refuses a text key with a lone surrogate', () => {
    expect(() => assertTextKey('ok \u{1F600}')).not.toThrow();
    expect(() => keyToWire('bad\uD800')).toThrow(TypeError);
    expect(() => keyToQuery('\uDC80x')).toThrow(TypeError);
    expect(isTextKey('bad\uDFFF')).toBe(false);
  });

  it('tells text bytes from binary bytes', () => {
    expect(isTextKey(encoder.encode('€'))).toBe(true);
    expect(isTextKey(FF)).toBe(false);
    expect(keyBytesToText(new Uint8Array([0xc0, 0x80]))).toBeNull(); // overlong
    expect(keyBytesToText(new Uint8Array([0xed, 0xa0, 0x80]))).toBeNull(); // encoded surrogate
    expect(keyBytesToText(new Uint8Array([0xe2, 0x82]))).toBeNull(); // truncated
    expect(keyBytesToText(new Uint8Array([0xef, 0xbb, 0xbf, 0x61]))).toBe('﻿a'); // BOM kept
    expect(keyToBytes('é')).toEqual(new Uint8Array([0xc3, 0xa9]));
    expect(isEmptyKey('')).toBe(true);
    expect(isEmptyKey(new Uint8Array())).toBe(true);
    expect(isEmptyKey(null)).toBe(false);
  });

  it('reads Key and KeyBase64 back, preferring KeyBase64', () => {
    expect(readKey({ Key: 'k' })).toEqual({ key: 'k', keyBytes: encoder.encode('k') });
    expect(readKey({ Key: '' })).toEqual({ key: '', keyBytes: new Uint8Array() });
    expect(readKey({ Key: 'k', KeyBase64: 'aw==' })).toEqual({ key: 'k', keyBytes: encoder.encode('k') });
    expect(readKey({ Key: null, KeyBase64: '/w==' })).toEqual({ key: null, keyBytes: FF });
    expect(readKey({ KeyBase64: '/w==', Key: 'ignored' })).toEqual({ key: null, keyBytes: FF });
    expect(readKey({})).toEqual({ key: null, keyBytes: null });
    expect(readKey({ SourceKeyBase64: 'gA==' }, 'SourceKey').keyBytes).toEqual(new Uint8Array([0x80]));
  });

  it('formats keys as redis-cli does', () => {
    expect(formatKey('plain')).toBe('plain');
    expect(formatKey('')).toBe('""');
    expect(formatKey(NASTY)).toBe('"\\x00a\\xff\\x80\\"\\\\\\n"');
    expect(formatKey({ key: null, keyBytes: new Uint8Array([0xff, 0x00, 0x61, 0x62, 0x63]) })).toBe('"\\xff\\x00abc"');
    expect(formatKey({ key: '', keyBytes: new Uint8Array() })).toBe('""');
    expect(formatKey(null)).toBe('(no key)');
    expect(quoteBytes(new Uint8Array([0x09, 0x0d, 0x07, 0x08]))).toBe('"\\t\\r\\a\\b"');
  });

  it('gives back a key to act on', () => {
    expect(keyOf({ key: 'k', keyBytes: encoder.encode('k') })).toBe('k');
    expect(keyOf({ key: '', keyBytes: new Uint8Array() })).toBe('');
    expect(keyOf({ key: null, keyBytes: FF })).toBe(FF);
    expect(() => keyOf({ key: null, keyBytes: null })).toThrow(TypeError);
  });
});

describe('command interface wire forms', () => {
  it('encodes the key of a command', () => {
    expect(commandToWire({ key: '', command: 'GET' })).toEqual({ Key: '', Command: 'GET', Arguments: [] });
    expect(commandToWire({ key: FF, command: 'GET' })).toEqual({ KeyBase64: '/w==', Command: 'GET', Arguments: [] });
    expect(commandToWire({ command: 'FT._LIST' })).toEqual({ Command: 'FT._LIST', Arguments: [] });
    expect(commandToWire({ key: null, command: 'FT._LIST' })).toEqual({ Command: 'FT._LIST', Arguments: [] });
  });

  it('switches every argument to base64 when one is bytes', () => {
    const wire = commandToWire({ key: 'src', command: 'RENAME', arguments: [FF] });
    expect(wire).toEqual({ Key: 'src', Command: 'RENAME', Arguments: ['/w=='], ArgumentEncoding: 'Base64' });
    const mixed = commandToWire({ key: 'h', command: 'HSET', arguments: ['f', 1, new Uint8Array([0])] });
    expect(mixed.Arguments).toEqual(['Zg==', 'MQ==', 'AA==']);
    const already = commandToWire({ key: 'h', command: 'SET', arguments: ['YQ==', FF], argumentEncoding: 'Base64' });
    expect(already.Arguments).toEqual(['YQ==', '/w==']);
    expect(commandToWire({ key: 'h', command: 'GET', arguments: ['x'] }).ArgumentEncoding).toBeUndefined();
  });

  it('encodes watched keys and the keys of transaction commands', () => {
    const wire = transactionToWire({
      watch: [
        { key: FF, version: 3 },
        { key: '', version: 0 },
      ],
      commands: [
        { key: FF, command: 'INCR' },
        { key: '', command: 'SET', arguments: ['v'] },
      ],
    });
    expect(wire.Watch).toEqual([
      { KeyBase64: '/w==', Version: 3 },
      { Key: '', Version: 0 },
    ]);
    expect(wire.Commands).toEqual([
      { KeyBase64: '/w==', Command: 'INCR', Arguments: [] },
      { Key: '', Command: 'SET', Arguments: ['v'] },
    ]);
  });

  it('decodes binary keys from a base64 SCAN reply', () => {
    const reply = CommandReply.fromWire({ Reply: ['MA==', ['/w==', 'YQ==', '']], ReplyEncoding: 'Base64' });
    const keys = reply.asArray()[1].asArray().map((k) => k.asBytes());
    expect(keys).toEqual([FF, encoder.encode('a'), new Uint8Array()]);
  });
});

describe('models with key bytes', () => {
  it('maps object metadata for text, binary, and empty keys', () => {
    expect(toObjectMetadata({ Key: 'k' })).toMatchObject({ key: 'k', keyBytes: encoder.encode('k') });
    expect(toObjectMetadata({ Key: null, KeyBase64: '/wBh' })).toMatchObject({ key: null, keyBytes: new Uint8Array([0xff, 0, 0x61]) });
    expect(toObjectMetadata({ Key: '' })).toMatchObject({ key: '', keyBytes: new Uint8Array() });
  });

  it('maps write, expiry, event, and top-key records', () => {
    expect(toWriteResult({ Key: null, KeyBase64: '/w==' })).toMatchObject({ key: null, keyBytes: FF });
    expect(toExpiryResult({ Key: null, KeyBase64: '/w==' })).toMatchObject({ key: null, keyBytes: FF });
    expect(toObjectEvent({ EventType: 'Written', Key: null, KeyBase64: '/w==' })).toMatchObject({ key: null, keyBytes: FF });
    expect(toObjectEvent({ EventType: 'Deleted', Key: '' })).toMatchObject({ key: '', keyBytes: new Uint8Array() });
    expect(toTopKeys({ Keys: [{ Key: null, KeyBase64: '/w==' }, { Key: '' }] }).keys.map((k) => k.keyBytes)).toEqual([FF, new Uint8Array()]);
  });

  it('reads and writes binary time series rule and source keys', () => {
    const series = parseValueEnvelope({
      Type: 'TimeSeries',
      SourceKey: null,
      SourceKeyBase64: '/w==',
      Rules: [
        { DestinationKey: null, DestinationKeyBase64: 'gA==', Aggregation: 'AVG', BucketDuration: 1000, AlignTimestamp: 0 },
        { DestinationKey: '', Aggregation: 'SUM', BucketDuration: 1000, AlignTimestamp: 0 },
      ],
      Value: [],
    }) as TimeSeriesValue;
    expect([series.sourceKey, series.sourceKeyBytes]).toEqual([null, FF]);
    expect(series.rules[0].destinationKey).toBeNull();
    expect(series.rules[0].destinationKeyBytes).toEqual(new Uint8Array([0x80]));
    expect(series.rules[1].destinationKey).toBe('');
    const wire = series.toWire() as any;
    expect(wire.Rules[0]).toMatchObject({ DestinationKeyBase64: 'gA==' });
    expect('DestinationKey' in wire.Rules[0]).toBe(false);
    expect(wire.Rules[1]).toMatchObject({ DestinationKey: '' });

    const built = new TimeSeriesValue({
      rules: [{ destinationKey: null, destinationKeyBytes: FF, aggregation: 'MAX', bucketDuration: 10, alignTimestamp: 0 }],
    });
    expect((built.toWire() as any).Rules[0].DestinationKeyBase64).toBe('/w==');
  });

  it('reads PrefixesBase64 parallel to the text prefixes', () => {
    const info = SearchIndexInfo.fromReply({
      index_name: 'idx',
      index_definition: { key_type: 'HASH', prefixes: ['doc:', null, ''] },
      PrefixesBase64: [null, '/w==', null],
    });
    expect(info.prefixes).toEqual(['doc:', null, '']);
    expect(info.prefixBytes).toEqual([encoder.encode('doc:'), FF, new Uint8Array()]);

    const encoded = SearchIndexInfo.fromReply(
      new CommandReply({ [btoa('index_definition')]: { [btoa('key_type')]: btoa('HASH'), [btoa('prefixes')]: ['/w==', 'YQ=='] } }, 'Base64'),
    );
    expect(encoded.prefixes).toEqual([null, 'a']);
    expect(encoded.prefixBytes).toEqual([FF, encoder.encode('a')]);
  });
});

interface Captured {
  method: string;
  url: string;
  body: string | null;
}

function fakeFetch(captured: Captured[], respond: (url: string) => Response) {
  return (async (input: string, init?: RequestInit) => {
    captured.push({ method: init?.method ?? 'GET', url: input, body: typeof init?.body === 'string' ? init.body : null });
    return respond(input);
  }) as unknown as typeof globalThis.fetch;
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } });

describe('REST client key addressing', () => {
  it('sends keyBase64 on object routes for byte keys and key= for text', async () => {
    const captured: Captured[] = [];
    const client = new PepperXClient('http://node', {
      fetch: fakeFetch(captured, () => json({ Key: null, KeyBase64: '/w==', ExtentId: 'e' })),
    });
    const written = await client.writeObject('c', FF, 'v');
    await client.readObjectMetadata('c', FF);
    await client.updateExpiry('c', FF, { ttlSeconds: 5 });
    await client.deleteObject('c', 'a/b');
    expect(captured.map((c) => `${c.method} ${c.url}`)).toEqual([
      'PUT http://node/v1.0/containers/c/object?keyBase64=%2Fw%3D%3D',
      'GET http://node/v1.0/containers/c/object/metadata?keyBase64=%2Fw%3D%3D',
      'PUT http://node/v1.0/containers/c/object/expiry?keyBase64=%2Fw%3D%3D',
      'DELETE http://node/v1.0/containers/c/object?key=a%2Fb',
    ]);
    expect(written.key).toBeNull();
    expect(written.keyBytes).toEqual(FF);
  });

  it('surfaces the server refusal of the empty key on an object route', async () => {
    const captured: Captured[] = [];
    const client = new PepperXClient('http://node', {
      fetch: fakeFetch(captured, () => json({ Error: 'BadRequest', Message: EMPTY_KEY_MESSAGE }, 400)),
    });
    const error = await client.readObject('c', '').catch((e) => e);
    expect(captured[0].url).toBe('http://node/v1.0/containers/c/object?key=');
    expect(error).toBeInstanceOf(PepperXError);
    expect(error.message).toBe(EMPTY_KEY_MESSAGE);
  });

  it('reports the key of a value read in both forms', async () => {
    const client = new PepperXClient('http://node', {
      fetch: fakeFetch([], () => new Response(new Uint8Array([1]), { headers: { 'x-pepperx-value-type': 'String' } })),
    });
    const read = await client.readValue('c', FF);
    expect([read?.key, read?.keyBytes]).toEqual([null, FF]);
  });

  it('puts command keys in the query, and the empty key in the body', async () => {
    const captured: Captured[] = [];
    const client = new PepperXClient('http://node', { fetch: fakeFetch(captured, () => json({ Reply: 'OK' })) });
    await client.executeCommand('c', FF, 'SET', 'v');
    await client.executeCommand('c', 'k', 'GET');
    await client.executeCommand('c', '', 'SET', 'v');
    await client.executeCommand('c', null, 'FT._LIST');
    expect(captured.map((c) => c.url)).toEqual([
      'http://node/v1.0/containers/c/command?keyBase64=%2Fw%3D%3D',
      'http://node/v1.0/containers/c/command?key=k',
      'http://node/v1.0/containers/c/command',
      'http://node/v1.0/containers/c/command',
    ]);
    expect(JSON.parse(captured[0].body!)).toEqual({ Command: 'SET', Arguments: ['v'] });
    expect(JSON.parse(captured[2].body!)).toEqual({ Key: '', Command: 'SET', Arguments: ['v'] });
    expect(JSON.parse(captured[3].body!)).toEqual({ Command: 'FT._LIST', Arguments: [] });
  });

  it('sends watched byte keys in a transaction body', async () => {
    const captured: Captured[] = [];
    const client = new PepperXClient('http://node', { fetch: fakeFetch(captured, () => json({ Executed: true, Replies: [] })) });
    await client.executeTransaction('c', { watch: [{ key: FF, version: 1 }], commands: [{ key: '', command: 'DEL' }] });
    expect(JSON.parse(captured[0].body!)).toEqual({
      Commands: [{ Key: '', Command: 'DEL', Arguments: [] }],
      Watch: [{ KeyBase64: '/w==', Version: 1 }],
    });
  });
});

class FakeSocket implements WebSocketLike {
  static last: FakeSocket | null = null;
  sent: Record<string, any>[] = [];
  private listeners = new Map<string, ((event: any) => void)[]>();

  constructor() {
    FakeSocket.last = this;
    setTimeout(() => this.emit('open', {}), 0);
  }

  send(data: string): void {
    const envelope = JSON.parse(data);
    this.sent.push(envelope);
    const reply = { RequestId: envelope.RequestId, Success: true, StatusCode: 200, Result: { Reply: 'OK' } };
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

describe('WebSocket client key addressing', () => {
  it('puts KeyBase64 or Key "" on the envelope, and nothing for a keyless command', async () => {
    const client = new PepperXWebsocketClient('ws://node/', { WebSocketImpl: FakeSocket });
    await client.connect();
    await client.executeCommand('c', FF, 'GET');
    await client.executeCommand('c', '', 'GET');
    await client.executeCommand('c', null, 'FT._LIST');
    await client.deleteObject('c', FF).catch(() => undefined);
    const sent = FakeSocket.last!.sent;
    expect(sent[0]).toMatchObject({ Operation: 'Command', KeyBase64: '/w==', Body: { KeyBase64: '/w==' } });
    expect('Key' in sent[0]).toBe(false);
    expect(sent[1]).toMatchObject({ Operation: 'Command', Key: '', Body: { Key: '' } });
    expect('Key' in sent[2] || 'KeyBase64' in sent[2]).toBe(false);
    expect(sent[3]).toMatchObject({ Operation: 'ObjectDelete', KeyBase64: '/w==' });
    await client.close();
  });
});
