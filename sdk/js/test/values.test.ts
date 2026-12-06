/**
 * Unit tests for value envelopes, command replies, transactions, and errors. These need no node:
 * the fixtures are JSON recorded from a live PepperX v0.2.0 node.
 */

import { describe, expect, it } from 'vitest';

import {
  BloomFilterValue,
  CommandError,
  CommandNotAllowedError,
  CommandReply,
  CountMinSketchValue,
  CuckooFilterValue,
  DataLossConfirmationRequiredError,
  HashValue,
  InsufficientStorageError,
  InvalidValueEnvelopeError,
  JsonValue,
  ListValue,
  NotSupportedInModeError,
  PepperXClient,
  PepperXError,
  SetValue,
  SortedSetValue,
  StreamEntry,
  StreamValue,
  TDigestValue,
  TimeSeriesValue,
  TopKValue,
  VectorSetValue,
  commandToWire,
  createPepperXError,
  parseJsonPath,
  parseValueEnvelope,
  transactionFromWire,
  transactionToWire,
} from '../src/index.js';
import { toBackup, toMemoryStatistics, toObjectEvent, toObjectMetadata, toStatistics, toTopKeys, toWriteResult } from '../src/mappers.js';

const fixtures = {
  hash: '{"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"},"FieldExpiresUtc":{"visits":"2026-12-06T00:00:00.000Z"}}',
  list: '{"Type":"List","Encoding":"Utf8","Count":3,"Value":["job-1","job-2","job-3"]}',
  set: '{"Type":"Set","Encoding":"Base64","Count":2,"Value":["YQ==","/w=="]}',
  sortedSet: '{"Type":"SortedSet","Encoding":"Utf8","Count":3,"Value":[{"Member":"low","Score":"-inf"},{"Member":"grace","Score":99.5},{"Member":"ada","Score":120}],"Truncated":true}',
  stream:
    '{"Type":"Stream","Encoding":"Utf8","Count":1,"LastId":"1796555750319-0","Value":[{"Id":"1796555750319-0","Fields":["job","1","job","2"]}],"Groups":[{"Name":"g","LastDeliveredId":"1796555750319-0","EntriesRead":1,"Consumers":["w1"],"Pending":1}]}',
  json: '{"Type":"Json","Value":{"n":1,"tags":["x"]}}',
  bloom:
    '{"Type":"BloomFilter","Encoding":"Base64","Count":1,"Parameters":{"Options":5,"Growth":2},"Counters":{"Size":1,"Links":[]},"Info":{"Capacity":100,"Size":240,"Number of filters":1,"Number of items inserted":1,"Expansion rate":2},"Header":"AQAA","Value":"AAAA"}',
  cuckoo:
    '{"Type":"CuckooFilter","Encoding":"Base64","Count":1,"Parameters":{"NumBuckets":512,"BucketSize":2,"MaxIterations":20,"Expansion":1},"Counters":{"NumItems":1,"NumDeletes":0,"NumFilters":1},"Info":{"Size":1080},"Header":"AQAA","Value":"AAAA"}',
  cms: '{"Type":"CountMinSketch","Encoding":"Base64","Count":0,"Parameters":{"Width":10,"Depth":3,"CellSize":4},"Counters":{"Count":0},"Info":{"width":10,"depth":3,"count":0},"Value":"AAAA"}',
  topk: '{"Type":"TopK","Encoding":"Base64","Count":0,"Parameters":{"K":3,"Width":8,"Depth":7,"Decay":0.9},"Counters":{"HeapBytes":36},"Info":{"k":3},"Value":"AAAA"}',
  tdigest: '{"Type":"TDigest","Encoding":"Base64","Count":0,"Parameters":{"Compression":100,"Capacity":610},"Counters":{"Min":1.7976931348623157E+308},"Info":{"Compression":100},"Value":"AAAA"}',
  timeSeries:
    '{"Type":"TimeSeries","Retention":60000,"ChunkSize":4096,"ChunkEncoding":"Compressed","DuplicatePolicy":null,"IgnoreMaxTimeDiff":0,"IgnoreMaxValDiff":0,"Labels":{"sensor":"t1"},"SourceKey":null,"Rules":[{"DestinationKey":"t2","Aggregation":"AVG","BucketDuration":60000,"AlignTimestamp":0,"State":"AAE="}],"Count":2,"Value":[[1733400000000,21.5],[1733400060000,21.7]]}',
  vectorSet:
    '{"Type":"VectorSet","Encoding":"Utf8","Count":2,"Dimensions":3,"Quantization":"Q8","M":16,"Value":[{"Element":"a","Vector":[1,0,0],"Attributes":{"year":1999}},{"Element":"b","Vector":[0,1,0]}]}',
};

describe('value envelopes', () => {
  it('parses a hash with field expiry', () => {
    const value = parseValueEnvelope(fixtures.hash) as HashValue;
    expect(value).toBeInstanceOf(HashValue);
    expect(value.fields).toEqual({ name: 'Ada', visits: '42' });
    expect(value.count).toBe(2);
    expect(value.fieldExpiresUtc.visits.toISOString()).toBe('2026-12-06T00:00:00.000Z');
    expect(value.toWire()).toEqual(JSON.parse(fixtures.hash.replace(',"Count":2', '')));
  });

  it('parses a list', () => {
    const value = parseValueEnvelope(fixtures.list) as ListValue;
    expect(value).toBeInstanceOf(ListValue);
    expect(value.items).toEqual(['job-1', 'job-2', 'job-3']);
    expect(value.toWire()).toEqual({ Type: 'List', Encoding: 'Utf8', Value: ['job-1', 'job-2', 'job-3'] });
  });

  it('parses a base64 set and decodes members', () => {
    const value = parseValueEnvelope(fixtures.set) as SetValue;
    expect(value).toBeInstanceOf(SetValue);
    expect(value.encoding).toBe('Base64');
    expect(Array.from(value.decodeText(value.members[1]))).toEqual([255]);
    expect(value.toWire().Encoding).toBe('Base64');
  });

  it('parses a sorted set with infinities and truncation', () => {
    const value = parseValueEnvelope(fixtures.sortedSet) as SortedSetValue;
    expect(value.truncated).toBe(true);
    expect(value.entries[0]).toEqual({ member: 'low', score: -Infinity });
    expect(value.entries[2].score).toBe(120);
    expect((value.toWire().Value as any[])[0].Score).toBe('-inf');
  });

  it('parses a stream with groups and repeated fields', () => {
    const value = parseValueEnvelope(fixtures.stream) as StreamValue;
    expect(value.lastId).toBe('1796555750319-0');
    expect(value.entries[0]).toBeInstanceOf(StreamEntry);
    expect(value.entries[0].fields).toEqual(['job', '1', 'job', '2']);
    expect(value.entries[0].fieldMap()).toEqual({ job: '2' });
    expect(value.groups[0]).toEqual({ name: 'g', lastDeliveredId: '1796555750319-0', entriesRead: 1, consumers: ['w1'], pending: 1 });
    const wire = value.toWire() as any;
    expect(wire.Groups[0].Pending).toBeUndefined();
    expect(wire.Value[0].Id).toBe('1796555750319-0');
  });

  it('parses a JSON document', () => {
    const value = parseValueEnvelope(fixtures.json) as JsonValue;
    expect(value).toBeInstanceOf(JsonValue);
    expect(value.document).toEqual({ n: 1, tags: ['x'] });
    expect(value.toWire()).toEqual({ Type: 'Json', Value: { n: 1, tags: ['x'] } });
  });

  it('parses every sketch type and writes it back unchanged', () => {
    const bloom = parseValueEnvelope(fixtures.bloom) as BloomFilterValue;
    expect(bloom).toBeInstanceOf(BloomFilterValue);
    expect(bloom.capacity).toBe(100);
    expect(bloom.itemsInserted).toBe(1);
    expect(bloom.header).toBe('AQAA');
    expect(bloom.data).toBe('AAAA');
    expect(bloom.toWire()).toEqual(JSON.parse(fixtures.bloom));

    const cuckoo = parseValueEnvelope(fixtures.cuckoo) as CuckooFilterValue;
    expect(cuckoo.itemsInserted).toBe(1);
    expect(cuckoo.toWire()).toEqual(JSON.parse(fixtures.cuckoo));

    const cms = parseValueEnvelope(fixtures.cms) as CountMinSketchValue;
    expect([cms.width, cms.depth]).toEqual([10, 3]);

    const topk = parseValueEnvelope(fixtures.topk) as TopKValue;
    expect([topk.k, topk.width, topk.depth, topk.decay]).toEqual([3, 8, 7, 0.9]);

    const tdigest = parseValueEnvelope(fixtures.tdigest) as TDigestValue;
    expect(tdigest.compression).toBe(100);
    expect(tdigest.type).toBe('TDigest');
  });

  it('parses a time series with rules', () => {
    const value = parseValueEnvelope(fixtures.timeSeries) as TimeSeriesValue;
    expect(value.retention).toBe(60000);
    expect(value.labels).toEqual({ sensor: 't1' });
    expect(value.rules[0]).toEqual({ destinationKey: 't2', aggregation: 'AVG', bucketDuration: 60000, alignTimestamp: 0, state: 'AAE=' });
    expect(value.samples).toEqual([
      { timestamp: 1733400000000, value: 21.5 },
      { timestamp: 1733400060000, value: 21.7 },
    ]);
    const wire = value.toWire() as any;
    expect(wire.Rules[0].State).toBe('AAE=');
    expect(wire.Value[1]).toEqual([1733400060000, 21.7]);
    expect('DuplicatePolicy' in wire).toBe(false);
  });

  it('parses a vector set', () => {
    const value = parseValueEnvelope(fixtures.vectorSet) as VectorSetValue;
    expect(value.dimensions).toBe(3);
    expect(value.quantization).toBe('Q8');
    expect(value.elements[0]).toEqual({ element: 'a', vector: [1, 0, 0], attributes: { year: 1999 } });
    expect(value.elements[1].attributes).toBeNull();
    const wire = value.toWire() as any;
    expect(wire.Value[1].Attributes).toBeUndefined();
  });

  it('builds envelopes from scratch', () => {
    expect(new HashValue({ fields: { a: '1' } }).toWire()).toEqual({ Type: 'Hash', Value: { a: '1' } });
    expect(new SortedSetValue({ entries: [{ member: 'm', score: Infinity }] }).toWire()).toEqual({
      Type: 'SortedSet',
      Value: [{ Member: 'm', Score: 'inf' }],
    });
    expect(new VectorSetValue({ elements: [{ element: 'e', vector: [1, 2], attributes: null }] }).dimensions).toBe(2);
  });

  it('rejects an unknown type', () => {
    expect(() => parseValueEnvelope({ Type: 'Nope', Value: [] })).toThrow(TypeError);
  });
});

describe('CommandReply', () => {
  it('reads scalars', () => {
    expect(CommandReply.fromWire({ Reply: 43 }).asInteger()).toBe(43);
    expect(CommandReply.fromWire({ Reply: '12' }).asInteger()).toBe(12);
    expect(CommandReply.fromWire({ Reply: 'inf' }).asDouble()).toBe(Infinity);
    expect(CommandReply.fromWire({ Reply: '-inf' }).asDouble()).toBe(-Infinity);
    expect(Number.isNaN(CommandReply.fromWire({ Reply: 'nan' }).asDouble())).toBe(true);
    expect(CommandReply.fromWire({ Reply: 99.5 }).asDouble()).toBe(99.5);
    expect(CommandReply.fromWire({ Reply: true }).asBoolean()).toBe(true);
    expect(CommandReply.fromWire({ Reply: 0 }).asBoolean()).toBe(false);
    expect(CommandReply.fromWire({ Reply: 'OK' }).asString()).toBe('OK');
    expect(CommandReply.fromWire({ Reply: 7 }).asString()).toBe('7');
    const nil = CommandReply.fromWire({ Reply: null });
    expect(nil.isNull).toBe(true);
    expect(nil.asString()).toBeNull();
    expect(nil.asInteger()).toBeNull();
    expect(nil.asArray()).toEqual([]);
    expect(() => CommandReply.fromWire({ Reply: [1] }).asInteger()).toThrow(TypeError);
  });

  it('decodes base64 replies', () => {
    const reply = CommandReply.fromWire({ Reply: ['YQ==', '/w=='], ReplyEncoding: 'Base64' });
    const items = reply.asArray();
    expect(items[0].asString()).toBe('a');
    expect(Array.from(items[1].asBytes()!)).toEqual([255]);
    const map = CommandReply.fromWire({ Reply: { 'YQ==': 'Yg==' }, ReplyEncoding: 'Base64' }).asMap();
    expect(map.get('a')?.asString()).toBe('b');
  });

  it('reads maps from objects, pair arrays, and flat arrays', () => {
    expect(CommandReply.fromWire({ Reply: { name: 'Ada', visits: '42' } }).asMap().get('visits')?.asInteger()).toBe(42);
    const pairs = CommandReply.fromWire({ Reply: [['grace', 99.5], ['ada', 120]] }).asMap();
    expect([...pairs.keys()]).toEqual(['grace', 'ada']);
    expect(pairs.get('ada')?.asDouble()).toBe(120);
    const flat = CommandReply.fromWire({ Reply: ['a', 1, 'b', 2] }).asMap();
    expect(flat.get('b')?.asInteger()).toBe(2);
    expect(() => CommandReply.fromWire({ Reply: ['a', 1, 'b'] }).asMap()).toThrow(TypeError);
  });

  it('recognizes in-place errors', () => {
    const reply = new CommandReply({ Error: 'WRONGTYPE Operation against a key holding the wrong kind of value' });
    expect(reply.isError).toBe(true);
    expect(reply.errorMessage).toMatch(/^WRONGTYPE/);
    expect(new CommandReply({ Error: 'x', Other: 1 }).isError).toBe(false);
  });

  it('builds command and transaction wire forms', () => {
    expect(commandToWire({ key: 'k', command: 'HINCRBY', arguments: ['visits', 1] })).toEqual({
      Command: 'HINCRBY',
      Arguments: ['visits', 1],
      Key: 'k',
    });
    expect(commandToWire({ command: 'SET', arguments: ['/w=='], argumentEncoding: 'Base64' }).ArgumentEncoding).toBe('Base64');
    expect(
      transactionToWire({ watch: [{ key: 'stock', version: 17 }], commands: [{ key: 'stock', command: 'DECRBY', arguments: [1] }] }),
    ).toEqual({ Commands: [{ Command: 'DECRBY', Arguments: [1], Key: 'stock' }], Watch: [{ Key: 'stock', Version: 17 }] });
  });

  it('parses transaction results', () => {
    const done = transactionFromWire({ Executed: true, Replies: [5, { Error: 'WRONGTYPE x' }, '5'] });
    expect(done.executed).toBe(true);
    expect(done.replies![0].asInteger()).toBe(5);
    expect(done.replies![1].isError).toBe(true);
    expect(done.replies![2].asInteger()).toBe(5);
    const aborted = transactionFromWire({ Executed: false, Replies: null });
    expect(aborted).toEqual({ executed: false, replies: null });
    const binary = transactionFromWire({ Executed: true, Replies: ['/w=='], ReplyEncoding: 'Base64' });
    expect(Array.from(binary.replies![0].asBytes()!)).toEqual([255]);
  });
});

describe('errors', () => {
  it('chooses the subclass for each new error type', () => {
    expect(createPepperXError('InsufficientStorage', 507, 'full')).toBeInstanceOf(InsufficientStorageError);
    expect(createPepperXError('NotSupportedInMode', 409, 'no')).toBeInstanceOf(NotSupportedInModeError);
    expect(createPepperXError('DataLossConfirmationRequired', 409, 'confirm')).toBeInstanceOf(DataLossConfirmationRequiredError);
    expect(createPepperXError('InvalidValueEnvelope', 400, 'bad')).toBeInstanceOf(InvalidValueEnvelopeError);
    expect(createPepperXError('CommandNotAllowed', 400, 'no')).toBeInstanceOf(CommandNotAllowedError);
    const command = createPepperXError('CommandError', 400, 'WRONGTYPE Operation against a key holding the wrong kind of value');
    expect(command).toBeInstanceOf(CommandError);
    expect(command).toBeInstanceOf(PepperXError);
    expect((command as CommandError).redisMessage).toMatch(/^WRONGTYPE/);
    expect(command.errorType).toBe('CommandError');
    expect(command.statusCode).toBe(400);
  });

  it('falls back for unknown and classic types', () => {
    const unknown = createPepperXError('SomethingNew', 418, 'teapot');
    expect(unknown.constructor).toBe(PepperXError);
    expect(unknown.errorType).toBe('InternalError');
    expect(createPepperXError('NotFound', 404, 'gone').errorType).toBe('NotFound');
  });

  it('parses the JSON path of an envelope error', () => {
    const error = createPepperXError(
      'InvalidValueEnvelope',
      400,
      'Score must be a number, or the string "inf" or "-inf". (at $.Value[0].Score)',
    ) as InvalidValueEnvelopeError;
    expect(error.jsonPath).toBe('$.Value[0].Score');
    expect(parseJsonPath("Unknown type 'Nope'. (at $.Type)")).toBe('$.Type');
    expect(parseJsonPath('no path here')).toBeNull();
  });
});

describe('wire models', () => {
  it('maps metadata, write results, and events with value fields', () => {
    const meta = toObjectMetadata(
      JSON.parse(
        '{"Key":"h","ExtentId":"ext_1","ContainerId":"ctr_1","ContainerName":"probe","SizeBytes":15,"Sha256":"","Labels":[],"Tags":{},"HasMetadataObject":false,"ValueType":"Hash","Version":2,"MemberCount":2,"MemberBytes":15,"EncodingHint":"geo","CreatedUtc":"2026-12-06T11:11:53.789890Z"}',
      ),
    );
    expect([meta.valueType, meta.version, meta.memberCount, meta.memberBytes, meta.encodingHint]).toEqual(['Hash', 2, 2, 15, 'geo']);
    const write = toWriteResult({ Key: 'h2', ValueType: 'Set', Version: 0, MemberCount: 0, Deleted: true, Replaced: true });
    expect(write.deleted).toBe(true);
    expect(write.valueType).toBe('Set');
    const event = toObjectEvent({ EventType: 'Modified', Key: 'h', ValueType: 'Hash', Command: 'hset', Version: 2, TimestampUtc: '2026-12-06T11:12:43.259038Z' });
    expect([event.eventType, event.valueType, event.command, event.version]).toEqual(['Modified', 'Hash', 'hset', 2]);
  });

  it('maps statistics with mode, memory, and backups', () => {
    const stats = toStatistics({
      Mode: 'Memory',
      Memory: { MaxMemoryBytes: 1000, UsedBytes: 445, BytesByType: { String: 250 }, EvictionPolicy: 'noeviction', Keys: 3 },
      Backups: { Applicable: false, BackupCount: 0 },
      ContainerCount: 1,
    });
    expect(stats.mode).toBe('Memory');
    expect(stats.memory?.usedBytes).toBe(445);
    expect(stats.memory?.bytesByType.String).toBe(250);
    expect(stats.backups?.applicable).toBe(false);
    expect(toStatistics({ Mode: 'Durable' }).memory).toBeNull();
  });

  it('maps backups', () => {
    const backup = toBackup(
      JSON.parse(
        '{"Id":"bkp_1","Name":"b1","Scope":"Container","ContainerId":"ctr_1","ContainerName":"probe2","State":"Completed","NodeId":"nod_1","CreatedUtc":"2026-12-06T11:12:13.376097Z","CompletedUtc":"2026-12-06T11:12:13.405271Z","ObjectCount":3,"TotalBytes":11,"ExtentCount":3,"PlannedObjects":3,"ProcessedObjects":3,"Progress":100,"ExportLocation":".backups/bkp_1.json","LastUpdateUtc":"2026-12-06T11:12:13.405271Z"}',
      ),
    );
    expect([backup.id, backup.state, backup.scope, backup.objectCount, backup.progress]).toEqual(['bkp_1', 'Completed', 'Container', 3, 100]);
    expect(backup.completedUtc).toBeInstanceOf(Date);
    expect(backup.expiresUtc).toBeNull();
  });

  it('maps top keys leniently', () => {
    expect(toTopKeys({ Keys: [{ ContainerName: 'c', Key: 'k', ValueType: 'Hash', Bytes: 10, MemberCount: 2 }] }).keys[0]).toEqual({
      containerName: 'c',
      key: 'k',
      valueType: 'Hash',
      bytes: 10,
      memberCount: 2,
      expiresUtc: null,
      idleSeconds: 0,
    });
    expect(toTopKeys([{ Container: 'c', Key: 'k', SizeBytes: 5 }]).keys[0].bytes).toBe(5);
    expect(toTopKeys({ Objects: [{ Key: 'k', MemoryBytes: 7 }] }).keys[0].bytes).toBe(7);
  });

  it('maps Applicable on the memory reports (false on a Durable node)', () => {
    const durable = toMemoryStatistics({ Applicable: false, Mode: 'Durable', MaxMemoryBytes: 0 });
    expect([durable.applicable, durable.mode, durable.maxMemoryBytes]).toEqual([false, 'Durable', 0]);
    const memory = toMemoryStatistics({ Applicable: true, Mode: 'Memory', MaxMemoryBytes: 1048576, UsedBytes: 4200 });
    expect([memory.applicable, memory.maxMemoryBytes, memory.usedBytes]).toEqual([true, 1048576, 4200]);
    expect(toMemoryStatistics({ UsedBytes: 1 }).applicable).toBe(true);

    const none = toTopKeys({ Applicable: false, Mode: 'Durable', KeysScanned: 0, Keys: [] });
    expect([none.applicable, none.mode, none.keys.length]).toEqual([false, 'Durable', 0]);
    const top = toTopKeys({
      Applicable: true,
      Mode: 'Memory',
      KeysScanned: 7,
      Keys: [{ Container: 'c', Key: 'big', ValueType: 'Hash', AccountedBytes: 4300, MemberCount: 1, ExpiresUtc: '2026-12-06T10:00:00Z', IdleSeconds: 3 }],
    });
    expect([top.applicable, top.keysScanned, top.keys[0].bytes, top.keys[0].idleSeconds]).toEqual([true, 7, 4300, 3]);
    expect(top.keys[0].expiresUtc?.toISOString()).toBe('2026-12-06T10:00:00.000Z');
    expect(toTopKeys([]).applicable).toBe(true);
  });

  it('reads Applicable false from a Durable node without throwing', async () => {
    const durableFetch = (async (input: string | URL | Request) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      const body = url.includes('/top-keys')
        ? { Applicable: false, Mode: 'Durable', KeysScanned: 0, Keys: [] }
        : { Applicable: false, Mode: 'Durable', MaxMemoryBytes: 0 };
      return new Response(JSON.stringify(body), { status: 200, headers: { 'content-type': 'application/json' } });
    }) as typeof fetch;
    const client = new PepperXClient('http://test', { fetch: durableFetch });
    expect((await client.memoryStatistics()).applicable).toBe(false);
    const top = await client.topKeys(10);
    expect([top.applicable, top.keys.length]).toEqual([false, 0]);
  });
});
