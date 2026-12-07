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
  SearchIndexInfo,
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
import {
  memoryUpdateToWire,
  settingsUpdateToWire,
  toBackup,
  toMemoryStatistics,
  toObjectEvent,
  toObjectMetadata,
  toServerSettings,
  toStatistics,
  toTopKeys,
  toWriteResult,
} from '../src/mappers.js';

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
    expect(value.rules[0]).toEqual({
      destinationKey: 't2',
      destinationKeyBytes: new TextEncoder().encode('t2'),
      aggregation: 'AVG',
      bucketDuration: 60000,
      alignTimestamp: 0,
      state: 'AAE=',
    });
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

// FT.INFO as PepperX sends it over /command and the REST index route: a map, attributes as flat
// arrays with value-less flags, doubles as text.
const ftInfoMap = {
  index_name: 'idx',
  index_options: [],
  index_definition: { key_type: 'HASH', prefixes: ['doc:', 'other:'], default_score: '1', indexes_all: 'false' },
  attributes: [
    ['identifier', 'name', 'attribute', 'name', 'type', 'TEXT', 'WEIGHT', '2', 'NOSTEM', 'SORTABLE'],
    ['identifier', 'city', 'attribute', 'city', 'type', 'TAG', 'SEPARATOR', ';', 'CASESENSITIVE'],
    ['identifier', 'n', 'attribute', 'n', 'type', 'NUMERIC', 'SORTABLE'],
    ['identifier', 'v', 'attribute', 'v', 'type', 'VECTOR', 'algorithm', 'FLAT', 'data_type', 'FLOAT32', 'dim', 2, 'distance_metric', 'COSINE'],
  ],
  num_docs: 3,
  max_doc_id: 4,
  num_terms: 7,
  num_records: 12,
  hash_indexing_failures: 1,
  total_indexing_time: '0.7619',
  indexing: 1,
  percent_indexed: '0.5',
  number_of_uses: 9,
  total_index_memory_sz_mb: '0.25',
  gc_stats: { bytes_collected: '0' },
};

describe('SearchIndexInfo', () => {
  it('parses the map PepperX sends, with flat attributes and text numbers', () => {
    const info = SearchIndexInfo.fromReply(CommandReply.fromWire({ Reply: ftInfoMap }));
    expect([info.indexName, info.keyType, info.prefixes, info.defaultScore]).toEqual(['idx', 'HASH', ['doc:', 'other:'], 1]);
    expect(info.attributes).toHaveLength(4);
    const name = info.attributes[0];
    expect([name.identifier, name.attribute, name.type, name.option('weight'), name.flags]).toEqual(['name', 'name', 'TEXT', '2', ['NOSTEM', 'SORTABLE']]);
    expect(name.sortable).toBe(true);
    expect(info.attribute('city')!.hasFlag('casesensitive')).toBe(true);
    expect(info.attribute('city')!.option('SEPARATOR')).toBe(';');
    expect([info.attribute('n')!.sortable, info.attribute('n')!.options]).toEqual([true, {}]);
    expect([info.attribute('v')!.option('dim'), info.attribute('v')!.option('distance_metric'), info.attribute('v')!.flags]).toEqual(['2', 'COSINE', []]);
    expect([info.numDocs, info.maxDocId, info.numTerms, info.numRecords]).toEqual([3, 4, 7, 12]);
    expect([info.indexing, info.percentIndexed, info.hashIndexingFailures, info.numberOfUses]).toEqual([true, 0.5, 1, 9]);
    expect([info.totalIndexingTimeMs, info.totalIndexMemoryMb]).toEqual([0.7619, 0.25]);
    expect(info.fields.has('gc_stats')).toBe(true);
    expect(SearchIndexInfo.fromReply(ftInfoMap).indexName).toBe('idx'); // the REST route's body
  });

  it("parses Redis's RESP2 flat array and RESP3 attribute maps", () => {
    const flat = SearchIndexInfo.fromReply(
      new CommandReply([
        'index_name', 'idx', 'index_options', ['NOOFFSETS'],
        'index_definition', ['key_type', 'JSON', 'prefixes', [''], 'filter', '@n>1', 'default_language', 'german', 'default_score', '0.5'],
        'attributes', [
          ['identifier', '$.title', 'attribute', 'title', 'type', 'TEXT', 'WEIGHT', '1', 'SORTABLE', 'NOSTEM'],
          ['identifier', '$.n', 'attribute', 'n', 'type', 'NUMERIC', 'SORTABLE', 'UNF'],
        ],
        'num_docs', '5', 'indexing', '0', 'percent_indexed', '1',
      ]),
    );
    expect([flat.indexName, flat.keyType, flat.indexOptions, flat.prefixes]).toEqual(['idx', 'JSON', ['NOOFFSETS'], ['']]);
    expect([flat.filter, flat.defaultLanguage, flat.defaultScore]).toEqual(['@n>1', 'german', 0.5]);
    expect(flat.attribute('$.title')!.attribute).toBe('title');
    expect(flat.attribute('title')!.hasFlag('SORTABLE') && flat.attribute('title')!.hasFlag('NOSTEM')).toBe(true);
    expect(flat.attribute('n')!.flags).toEqual(['SORTABLE', 'UNF']);
    expect([flat.numDocs, flat.indexing, flat.percentIndexed]).toEqual([5, false, 1]);

    const resp3 = SearchIndexInfo.fromReply({
      index_name: 'idx',
      index_definition: { key_type: 'HASH', prefixes: ['doc:'], default_score: 1 },
      attributes: [
        { identifier: 'name', attribute: 'name', type: 'TEXT', WEIGHT: 2, flags: ['SORTABLE', 'NOSTEM'] },
        { identifier: 'v', attribute: 'v', type: 'VECTOR', dim: 2, flags: [] },
      ],
      num_docs: 1,
      indexing: 0,
      percent_indexed: 1.0,
    });
    expect([resp3.attributes[0].sortable, resp3.attributes[0].hasFlag('NOSTEM'), resp3.attributes[0].option('WEIGHT')]).toEqual([true, true, '2']);
    expect([resp3.attributes[1].option('dim'), resp3.attributes[1].flags]).toEqual(['2', []]);
    expect([resp3.numDocs, resp3.percentIndexed]).toEqual([1, 1]);
  });

  it('reads the REST index route; 404 is null', async () => {
    const fakeFetch = (async (input: string | URL | Request) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.endsWith('/v1.0/containers/c/indexes/idx')) {
        return new Response(JSON.stringify(ftInfoMap), { status: 200, headers: { 'content-type': 'application/json' } });
      }
      return new Response(JSON.stringify({ Error: 'NotFound', Message: 'no index', StatusCode: 404 }), { status: 404 });
    }) as typeof fetch;
    const client = new PepperXClient('http://test', { fetch: fakeFetch });
    const info = await client.readIndexInfo('c', 'idx');
    expect([info!.indexName, info!.attributes.length]).toEqual(['idx', 4]);
    expect(await client.readIndexInfo('c', 'missing')).toBeNull();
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
      keyBytes: new TextEncoder().encode('k'),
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

describe('settings and memory update models', () => {
  it('maps the settings blocks and serializes only the fields that are set', () => {
    const settings = toServerSettings({
      Protocols: [{ Name: 'REST', Enabled: true, Hostname: '*', Port: 8000, Scheme: 'http' }],
      Mode: 'Memory',
      Memory: { EvictionPolicy: 'allkeys-lru', LockStripes: 1024 },
      StructuredValues: { MaxRenderMembers: 500 },
      RespDataTypes: { NotifyKeyspaceEvents: 'KEA', StreamNodeMaxEntries: 0 },
      AppliedLive: ['Storage.Memory.EvictionPolicy'],
      RestartRequired: ['Storage.Memory.LockStripes'],
      Warnings: [],
    });
    expect([settings.mode, settings.protocols[0].port]).toEqual(['Memory', 8000]);
    expect([settings.memory.evictionPolicy, settings.memory.lockStripes]).toEqual(['allkeys-lru', 1024]);
    expect(settings.structuredValues.maxRenderMembers).toBe(500);
    expect(settings.respDataTypes.notifyKeyspaceEvents).toBe('KEA');
    expect([settings.appliedLive, settings.restartRequired]).toEqual([['Storage.Memory.EvictionPolicy'], ['Storage.Memory.LockStripes']]);
    expect(toServerSettings({}).memory.evictionPolicy).toBe('noeviction');

    expect(settingsUpdateToWire({ mode: 'Durable', memoryEvictionPolicy: 'allkeys-lfu', respStreamNodeMaxEntries: 0 })).toEqual({
      Mode: 'Durable',
      MemoryEvictionPolicy: 'allkeys-lfu',
      RespStreamNodeMaxEntries: 0,
    });
    expect(settingsUpdateToWire({})).toEqual({});
    expect(memoryUpdateToWire({ maxMemoryBytes: 0 })).toEqual({ MaxMemoryBytes: 0 });

    const stats = toStatistics({ KeysByType: { Hash: 2 }, Snapshots: { Applicable: false, LagSeconds: 0.5 } });
    expect([stats.keysByType, stats.snapshots?.applicable, stats.snapshots?.lagSeconds]).toEqual([{ Hash: 2 }, false, 0.5]);
    const memory = toMemoryStatistics({ Containers: [{ Name: 'c', Keys: 3, AccountedBytes: 9 }], LockStripes: 64 });
    expect([memory.containers[0].name, memory.containers[0].accountedBytes, memory.lockStripes]).toEqual(['c', 9, 64]);
  });
});
