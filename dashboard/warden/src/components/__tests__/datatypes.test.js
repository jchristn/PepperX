/**
 * v0.2.0 (M16) helper tests: value types, envelopes, the command tokenizer and reply parsers, search
 * option builders, client snippets, storage settings, formatters, and the new ApiClient calls.
 */

import { afterEach, describe, expect, it, vi } from 'vitest';

import ApiClient, {
  ENVELOPE_CONTENT_TYPE,
  isIndexDbZeroError,
  isMissingRouteError,
  isUnknownCommandError,
  toEnumerationBody,
  toIndexNames,
} from '../../utils/api.js';
import {
  base64ToText,
  composeNotifyFlags,
  decodeGeohashScore,
  envelopeForWrite,
  envelopeTemplate,
  hitRate,
  infoToObject,
  isHyperLogLog,
  looksLikeGeo,
  memoryLevel,
  nodeMode,
  notifyFlagsEffective,
  parseAggregateReply,
  parseNotifyFlags,
  parseSearchReply,
  parseStreamId,
  replyKind,
  serverIssuePath,
  textToBase64,
  tokenizeCommandLine,
  utf8OrNull,
  validateEnvelope,
  VALUE_TYPES,
} from '../../utils/valueTypes.js';
import {
  buildAggregatePipeline,
  buildCreateIndexArgs,
  buildSearchOptions,
  canCreateIndexOn,
  fieldList,
  highlightParts,
  indexSummary,
} from '../../utils/search.js';
import { SNIPPET_LANGUAGES, SNIPPET_TOPICS, clientSnippets } from '../../utils/snippets.js';
import {
  appliesLive,
  modeConfirmWord,
  STORAGE_FIELDS,
  storageUpdate,
  toStorageDraft,
  validateStorageDraft,
} from '../../utils/storageSettings.js';
import { formatCount, formatScore, formatStreamId } from '../../i18n/formatters.js';
import { toCommandRequest } from '../values/CommandConsole.jsx';
import { chartGeometry } from '../values/LineChart.jsx';
import { childPath } from '../values/JsonTree.jsx';
import { tsRangeArguments } from '../values/TimeSeriesViewer.jsx';
import { vsimArguments } from '../values/VectorSetViewer.jsx';
import { makeShow } from '../values/ValueViewer.jsx';
import { backupProgress, backupTone } from '../../views/BackupsView.jsx';
import { exampleBody, toOperations } from '../../views/ApiExplorerView.jsx';

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('modes and memory', () => {
  it('reads the mode from the server info, defaulting to Durable for older builds', () => {
    expect(nodeMode({ Mode: 'Memory' })).toBe('Memory');
    expect(nodeMode({ Mode: 'Durable' })).toBe('Durable');
    expect(nodeMode({ Name: 'PepperX' })).toBe('Durable');
    expect(nodeMode(null)).toBe('Durable');
  });

  it('grades memory use at 50, 80, and 95 percent', () => {
    expect(memoryLevel(0.1)).toBe('ok');
    expect(memoryLevel(0.5)).toBe('notice');
    expect(memoryLevel(0.79)).toBe('notice');
    expect(memoryLevel(0.8)).toBe('warning');
    expect(memoryLevel(0.95)).toBe('danger');
    expect(memoryLevel(null)).toBe('ok');
  });

  it('computes the hit rate, null before any lookup', () => {
    expect(hitRate(3, 1)).toBe(0.75);
    expect(hitRate(0, 0)).toBeNull();
  });

  it('lists the fourteen value types', () => {
    expect(VALUE_TYPES).toHaveLength(14);
    expect(VALUE_TYPES).toContain('VectorSet');
  });
});

describe('keyspace notification flags', () => {
  it('expands A into every event class', () => {
    const flags = parseNotifyFlags('KA');
    expect(flags.has('K')).toBe(true);
    expect(flags.has('g')).toBe(true);
    expect(flags.has('d')).toBe(true);
    expect(flags.has('m')).toBe(false);
  });

  it('composes exactly as the server formats CONFIG GET notify-keyspace-events', () => {
    expect(composeNotifyFlags(new Set(['x', 'E', 'g']))).toBe('gxE');
    expect(composeNotifyFlags(parseNotifyFlags('KEA'))).toBe('AKE');
    expect(composeNotifyFlags(parseNotifyFlags('AKm'))).toBe('AKm');
    expect(composeNotifyFlags(parseNotifyFlags('VcnoST'))).toBe('nocST' + 'V');
    expect(composeNotifyFlags(new Set())).toBe('');
  });

  it('round-trips the server canonical strings through parse and compose', () => {
    for (const text of ['', 'xK', '$lshE', 'AKE', 'AnKEm', 'gdbaoI']) {
      expect(composeNotifyFlags(parseNotifyFlags(text))).toBe(text);
    }
  });

  it('flags a setting that would deliver nothing', () => {
    expect(notifyFlagsEffective('KEA')).toBe(true);
    expect(notifyFlagsEffective('A')).toBe(false);
    expect(notifyFlagsEffective('K')).toBe(false);
    expect(notifyFlagsEffective('Ex')).toBe(true);
  });
});

describe('geo and bytes', () => {
  it('decodes a GEOADD score to the coordinates GEOPOS answers', () => {
    // Palermo, from the Redis GEOADD documentation.
    const point = decodeGeohashScore(3479099956230698);
    expect(point.longitude).toBeCloseTo(13.361389, 5);
    expect(point.latitude).toBeCloseTo(38.115556, 5);
    const catania = decodeGeohashScore(3479447370796909);
    expect(catania.longitude).toBeCloseTo(15.087269, 5);
    expect(catania.latitude).toBeCloseTo(37.502669, 5);
  });

  it('rejects scores that cannot be geohashes', () => {
    expect(decodeGeohashScore(-1)).toBeNull();
    expect(decodeGeohashScore(1.5)).toBeNull();
  });

  it('recognizes a geo set only when every score is a 52-bit integer', () => {
    expect(looksLikeGeo([{ Member: 'Palermo', Score: 3479099956230698 }])).toBe(true);
    expect(looksLikeGeo([{ Member: 'a', Score: 1 }])).toBe(false);
    expect(looksLikeGeo([])).toBe(false);
  });

  it('detects HyperLogLog strings by their HYLL header', () => {
    expect(isHyperLogLog(new TextEncoder().encode('HYLL\u0001'))).toBe(true);
    expect(isHyperLogLog(new TextEncoder().encode('hello'))).toBe(false);
  });

  it('decodes UTF-8 and reports binary as null', () => {
    expect(utf8OrNull(new TextEncoder().encode('héllo'))).toBe('héllo');
    expect(utf8OrNull(new Uint8Array([0xff, 0xfe]))).toBeNull();
    expect(base64ToText(textToBase64('日本'))).toBe('日本');
    expect(base64ToText('//4=')).toBeNull();
  });
});

describe('envelopes', () => {
  it('drops read-only fields before writing back', () => {
    expect(envelopeForWrite({ Type: 'Stream', Count: 2, LastId: '1-1', Truncated: true, Value: [] })).toEqual({
      Type: 'Stream',
      Value: [],
    });
  });

  it('offers a valid template for every editable type', () => {
    for (const type of ['Hash', 'List', 'Set', 'SortedSet', 'Stream', 'Json', 'TimeSeries', 'VectorSet']) {
      expect(validateEnvelope(JSON.stringify(envelopeTemplate(type)))).toEqual([]);
    }
  });

  const codes = (text) => validateEnvelope(text).map((issue) => `${issue.path} ${issue.code}`);

  it('names the JSON path of each problem', () => {
    expect(codes('{')).toEqual(['$ invalidJson']);
    expect(codes('[]')).toEqual(['$ notObject']);
    expect(codes('{"Value":1}')).toEqual(['$.Type typeMissing']);
    expect(codes('{"Type":"Nope","Value":1}')).toEqual(['$.Type typeUnknown']);
    expect(codes('{"Type":"Hash"}')).toEqual(['$.Value valueMissing']);
    expect(codes('{"Type":"Hash","Value":[]}')).toEqual(['$.Value hashObject']);
    expect(codes('{"Type":"Hash","Value":{"f":1}}')).toEqual(['$.Value.f string']);
    expect(codes('{"Type":"List","Value":"x"}')).toEqual(['$.Value array']);
    expect(codes('{"Type":"Set","Value":["a",2]}')).toEqual(['$.Value[1] string']);
    expect(codes('{"Type":"SortedSet","Value":[{"Member":"a"}]}')).toEqual(['$.Value[0].Score scoreMissing']);
    expect(codes('{"Type":"SortedSet","Value":[{"Member":"a","Score":"x"}]}')).toEqual(['$.Value[0].Score score']);
    expect(codes('{"Type":"SortedSet","Value":[{"Member":"a","Score":"-inf"}]}')).toEqual([]);
    expect(codes('{"Type":"Stream","Value":[{"Id":"x","Fields":["a","b"]}]}')).toEqual(['$.Value[0].Id streamId']);
    expect(codes('{"Type":"Stream","Value":[{"Id":"1-0","Fields":["a"]}]}')).toEqual(['$.Value[0].Fields streamFields']);
    expect(codes('{"Type":"TimeSeries","Value":[[1]]}')).toEqual(['$.Value[0] sample']);
    expect(codes('{"Type":"VectorSet","Dimensions":2,"Value":[{"Element":"e","Vector":["a"]}]}')).toEqual([
      '$.Value[0].Vector vector',
    ]);
    expect(codes('{"Type":"VectorSet","Dimensions":2,"Value":[{"Element":"e","Vector":[1,2,3]}]}')).toEqual([
      '$.Value[0].Vector dimensions',
    ]);
  });

  it('reads the path out of a server InvalidValueEnvelope message', () => {
    expect(serverIssuePath('Score is not a number (at $.Value[0].Score)')).toBe('$.Value[0].Score');
    expect(serverIssuePath('no path here')).toBeNull();
  });
});

describe('command lines and replies', () => {
  it('tokenizes like redis-cli, with quotes and escapes', () => {
    expect(tokenizeCommandLine('HSET k f "a b"')).toEqual(['HSET', 'k', 'f', 'a b']);
    expect(tokenizeCommandLine("SET k 'it''s'")).toEqual(['SET', 'k', 'its']);
    expect(tokenizeCommandLine('SET k "line\\nbreak"')).toEqual(['SET', 'k', 'line\nbreak']);
    expect(tokenizeCommandLine('SET k ""')).toEqual(['SET', 'k', '']);
    expect(tokenizeCommandLine('SET k "open')).toBeNull();
    expect(tokenizeCommandLine('   ')).toEqual([]);
  });

  it('splits the key from the command, or uses the bound key', () => {
    expect(toCommandRequest('HGET user:1 name')).toEqual({ command: 'HGET', key: 'user:1', args: ['name'] });
    expect(toCommandRequest('HGET name', 'user:1')).toEqual({ command: 'HGET', key: 'user:1', args: ['name'] });
    expect(toCommandRequest('FT.SEARCH idx hello', 'user:1')).toEqual({
      command: 'FT.SEARCH',
      key: null,
      args: ['idx', 'hello'],
    });
    expect(toCommandRequest('dbsize')).toMatchObject({ command: 'dbsize', key: null });
  });

  it('classifies reply kinds', () => {
    expect(replyKind(null)).toBe('null');
    expect(replyKind('x')).toBe('string');
    expect(replyKind(3)).toBe('number');
    expect(replyKind(true)).toBe('boolean');
    expect(replyKind([1])).toBe('array');
    expect(replyKind({ Error: 'ERR' })).toBe('error');
    expect(replyKind({ a: 1 })).toBe('map');
  });

  it('parses FT.SEARCH replies in RESP2 and RESP3 shapes', () => {
    expect(parseSearchReply([2, 'doc:1', ['title', 'a'], 'doc:2', ['title', 'b']])).toEqual({
      total: 2,
      results: [
        { id: 'doc:1', score: null, fields: { title: 'a' } },
        { id: 'doc:2', score: null, fields: { title: 'b' } },
      ],
    });
    expect(parseSearchReply([1, 'doc:1', '0.5', ['t', 'x']], { withScores: true }).results[0].score).toBe(0.5);
    expect(parseSearchReply([1, 'doc:1'])).toEqual({ total: 1, results: [{ id: 'doc:1', score: null, fields: null }] });
    expect(
      parseSearchReply({ total_results: 1, results: [{ id: 'd', score: 1, extra_attributes: { t: 'x' } }] }),
    ).toEqual({ total: 1, results: [{ id: 'd', score: 1, fields: { t: 'x' } }] });
  });

  it('parses FT.AGGREGATE and FT.INFO replies', () => {
    expect(parseAggregateReply([1, ['city', 'Rome', 'count', '3']])).toEqual({ total: 1, rows: [{ city: 'Rome', count: '3' }] });
    expect(infoToObject(['index_name', 'idx', 'num_docs', '4'])).toEqual({ index_name: 'idx', num_docs: '4' });
  });

  it('parses stream ids and formats them with their time', () => {
    expect(parseStreamId('1700000000000-3')).toEqual({ milliseconds: 1700000000000, sequence: 3 });
    expect(parseStreamId('x')).toBeNull();
    const formatted = formatStreamId('1700000000000-3', 'en');
    expect(formatted.id).toBe('1700000000000-3');
    expect(formatted.time).toMatch(/2023/);
    expect(formatStreamId('bad', 'en')).toEqual({ id: 'bad', time: null });
  });
});

describe('formatters for data types', () => {
  it('writes small counts in full and large ones compactly', () => {
    expect(formatCount(9999, 'en')).toBe('9,999');
    expect(formatCount(12000, 'en')).toBe('12K');
    expect(formatCount(null, 'en')).toBe('\u2014');
  });

  it('keeps score precision and the Redis spellings of infinities', () => {
    expect(formatScore(3479099956230698, 'en')).toBe('3479099956230698');
    expect(formatScore(0.1, 'en')).toBe('0.1');
    expect(formatScore('inf', 'en')).toBe('inf');
    expect(formatScore('-inf', 'en')).toBe('-inf');
    expect(formatScore('nan', 'en')).toBe('nan');
    expect(formatScore(1.5, 'de')).toBe('1,5');
  });
});

describe('search builders', () => {
  it('splits field lists and adds @ when asked', () => {
    expect(fieldList('a, b  c')).toEqual(['a', 'b', 'c']);
    expect(fieldList('a @b', { at: true })).toEqual(['@a', '@b']);
  });

  it('builds FT.SEARCH options ending with LIMIT and DIALECT', () => {
    expect(buildSearchOptions({})).toEqual(['LIMIT', 0, 10, 'DIALECT', 2]);
    expect(
      buildSearchOptions({ withScores: true, returnFields: 'title, body', sortBy: 'year', sortDescending: true, scorer: 'BM25', offset: 20, limit: 10, dialect: 3 }),
    ).toEqual(['WITHSCORES', 'RETURN', 2, 'title', 'body', 'SCORER', 'BM25', 'SORTBY', 'year', 'DESC', 'LIMIT', 20, 10, 'DIALECT', 3]);
    expect(buildSearchOptions({ noContent: true, returnFields: 'a', highlight: true })).toEqual(['NOCONTENT', 'LIMIT', 0, 10, 'DIALECT', 2]);
  });

  it('builds an FT.AGGREGATE pipeline in step order', () => {
    expect(
      buildAggregatePipeline([
        { kind: 'LOAD', fields: 'city' },
        { kind: 'GROUPBY', fields: 'city', reducers: [{ name: 'COUNT', args: '', as: 'n' }, { name: 'QUANTILE', args: 'price 0.5', as: 'median' }] },
        { kind: 'APPLY', expression: '@n * 2', as: 'double' },
        { kind: 'FILTER', expression: '@n > 1' },
        { kind: 'SORTBY', field: 'n', descending: true, max: 5 },
        { kind: 'LIMIT', offset: 0, count: 3 },
      ]),
    ).toEqual([
      'LOAD', 1, '@city',
      'GROUPBY', 1, '@city', 'REDUCE', 'COUNT', 0, 'AS', 'n', 'REDUCE', 'QUANTILE', 2, '@price', '0.5', 'AS', 'median',
      'APPLY', '@n * 2', 'AS', 'double',
      'FILTER', '@n > 1',
      'SORTBY', 2, '@n', 'DESC', 'MAX', 5,
      'LIMIT', 0, 3,
      'DIALECT', 2,
    ]);
  });

  it('summarizes FT.INFO from either source', () => {
    const summary = indexSummary([
      'index_name', 'idx',
      'index_definition', ['key_type', 'HASH', 'prefixes', ['doc:']],
      'attributes', [['identifier', 'title', 'attribute', 'title', 'type', 'TEXT', 'WEIGHT', '1', 'SORTABLE']],
      'num_docs', '3', 'num_terms', '10', 'hash_indexing_failures', '0', 'indexing', '0', 'percent_indexed', '1',
    ]);
    expect(summary).toMatchObject({ name: 'idx', keyType: 'HASH', prefixes: ['doc:'], documents: 3, terms: 10, failures: 0, indexing: false });
    expect(summary.attributes[0]).toMatchObject({ identifier: 'title', type: 'TEXT', options: ['WEIGHT=1', 'SORTABLE'], flags: ['SORTABLE'] });
  });

  // Attribute layouts captured from Redis 8.12.1 FT.INFO: RESP2 lists value-less flags inline after the
  // keyed options; RESP3 (and the REST route's JSON) carries them in a `flags` array.
  const RESP2_ATTRIBUTES = [
    ['identifier', 't', 'attribute', 't', 'type', 'TEXT', 'WEIGHT', '2', 'SORTABLE', 'NOSTEM'],
    ['identifier', 'u', 'attribute', 'u', 'type', 'TEXT', 'WEIGHT', '1', 'SORTABLE', 'UNF', 'NOINDEX'],
    ['identifier', 'g', 'attribute', 'g', 'type', 'TAG', 'SEPARATOR', ';', 'CASESENSITIVE', 'WITHSUFFIXTRIE'],
    ['identifier', 'n', 'attribute', 'n', 'type', 'NUMERIC', 'INDEXMISSING'],
    ['identifier', 'e', 'attribute', 'e', 'type', 'TEXT', 'WEIGHT', '1', 'INDEXEMPTY'],
    ['identifier', 'v', 'attribute', 'v', 'type', 'VECTOR', 'algorithm', 'FLAT', 'data_type', 'FLOAT32', 'dim', '2', 'distance_metric', 'L2'],
  ];
  const EXPECTED_ATTRIBUTES = [
    { identifier: 't', type: 'TEXT', flags: ['SORTABLE', 'NOSTEM'], options: ['WEIGHT=2', 'SORTABLE', 'NOSTEM'] },
    { identifier: 'u', type: 'TEXT', flags: ['SORTABLE', 'UNF', 'NOINDEX'], options: ['WEIGHT=1', 'SORTABLE', 'UNF', 'NOINDEX'] },
    { identifier: 'g', type: 'TAG', flags: ['CASESENSITIVE', 'WITHSUFFIXTRIE'], options: ['SEPARATOR=;', 'CASESENSITIVE', 'WITHSUFFIXTRIE'] },
    { identifier: 'n', type: 'NUMERIC', flags: ['INDEXMISSING'], options: ['INDEXMISSING'] },
    { identifier: 'e', type: 'TEXT', flags: ['INDEXEMPTY'], options: ['WEIGHT=1', 'INDEXEMPTY'] },
    { identifier: 'v', type: 'VECTOR', flags: [], options: ['algorithm=FLAT', 'data_type=FLOAT32', 'dim=2', 'distance_metric=L2'] },
  ];

  it('keeps every value-less field flag from a RESP2 FT.INFO reply', () => {
    const summary = indexSummary(['index_name', 'idx', 'attributes', RESP2_ATTRIBUTES]);
    expect(summary.attributes).toEqual(EXPECTED_ATTRIBUTES.map((entry) => ({ ...entry, attribute: entry.identifier })));
  });

  it('keeps every field flag from the RESP3 and JSON layouts with a flags list', () => {
    const objects = [
      { identifier: 't', attribute: 't', type: 'TEXT', WEIGHT: '2', flags: ['SORTABLE', 'NOSTEM'] },
      { identifier: 'u', attribute: 'u', type: 'TEXT', WEIGHT: '1', flags: ['SORTABLE', 'UNF', 'NOINDEX'] },
      { identifier: 'g', attribute: 'g', type: 'TAG', SEPARATOR: ';', flags: ['CASESENSITIVE', 'WITHSUFFIXTRIE'] },
      { identifier: 'n', attribute: 'n', type: 'NUMERIC', flags: ['INDEXMISSING'] },
      { identifier: 'e', attribute: 'e', type: 'TEXT', WEIGHT: '1', flags: ['INDEXEMPTY'] },
      { identifier: 'v', attribute: 'v', type: 'VECTOR', algorithm: 'FLAT', data_type: 'FLOAT32', dim: 2, distance_metric: 'L2', flags: [] },
    ];
    const fromJson = indexSummary({ index_name: 'idx', attributes: objects });
    expect(fromJson.attributes).toEqual(EXPECTED_ATTRIBUTES.map((entry) => ({ ...entry, attribute: entry.identifier })));

    // RESP3 maps that arrive as flat arrays still carry `flags` as a key.
    const flat = objects.map((entry) => Object.entries(entry).flat());
    const fromFlat = indexSummary({ index_name: 'idx', attributes: flat });
    expect(fromFlat.attributes.map((entry) => entry.flags)).toEqual(EXPECTED_ATTRIBUTES.map((entry) => entry.flags));
  });

  it('splits highlighted text into marked parts without HTML', () => {
    expect(highlightParts('a <b>hit</b> c')).toEqual([
      { text: 'a ', match: false },
      { text: 'hit', match: true },
      { text: ' c', match: false },
    ]);
    expect(highlightParts('<b>open')).toEqual([{ text: '<b>open', match: false }]);
  });
});

describe('client snippets', () => {
  it('covers every language and topic with the node address filled in', () => {
    const snippets = clientSnippets({ host: 'db.local', restUrl: 'http://db.local:8000', respPort: 6390, container: 'shop' });
    for (const language of SNIPPET_LANGUAGES) {
      for (const topic of language === 'curl' ? ['command', 'transaction'] : SNIPPET_TOPICS) {
        expect(snippets[language][topic], `${language} ${topic}`).toBeTruthy();
      }
    }
    expect(snippets.redisCli.hashes).toContain('6390');
    expect(snippets.curl.command).toContain('http://db.local:8000/v1.0/containers/shop/command');
    expect(JSON.stringify(snippets)).not.toContain('\u2014');
  });
});

describe('storage settings', () => {
  const settings = {
    Mode: 'Memory',
    Memory: { MaxMemoryBytes: 1024, EvictionPolicy: 'allkeys-lru', EvictionSampleSize: 5, ActiveExpiryIntervalMs: 100, ActiveExpirySampleSize: 20, MaxObjectBytes: 512, LockStripes: 64 },
    StructuredValues: { StructuredSnapshotDelaySeconds: 1, MaxStructuredWriteBytes: 100, MaxRenderMembers: 1000, MaxJsonDocumentBytes: 100, VectorExactScanThreshold: 10 },
    RespDataTypes: { NotifyKeyspaceEvents: '', MaxTransactionCommands: 10, MaxSubscriptionsPerConnection: 10, PubSubOutputBufferBytes: 10, StreamNodeMaxEntries: 100 },
  };

  it('sends only what changed', () => {
    const draft = toStorageDraft(settings);
    expect(storageUpdate(settings, draft)).toEqual({});
    draft.MemoryMaxMemoryBytes = '2048';
    draft.RespNotifyKeyspaceEvents = 'Ex';
    draft.Mode = 'Durable';
    expect(storageUpdate(settings, draft)).toEqual({ MemoryMaxMemoryBytes: 2048, RespNotifyKeyspaceEvents: 'xE', Mode: 'Durable' });
  });

  it('validates integers, bounds, policies, and flags', () => {
    const draft = { ...toStorageDraft(settings), MemoryEvictionSampleSize: '65', MaxRenderMembers: '1.5', MemoryEvictionPolicy: 'lru', RespNotifyKeyspaceEvents: 'Q' };
    const errors = validateStorageDraft(draft);
    expect(errors.MemoryEvictionSampleSize).toEqual({ code: 'settings.storageErrors.max', params: { max: 64 } });
    expect(errors.MaxRenderMembers.code).toBe('settings.storageErrors.integer');
    expect(errors.MemoryEvictionPolicy.code).toBe('settings.storageErrors.policy');
    expect(errors.RespNotifyKeyspaceEvents.code).toBe('settings.storageErrors.flags');
    expect(validateStorageDraft(toStorageDraft(settings))).toEqual({});
  });

  it('labels live fields by mode, matching the server', () => {
    const byName = Object.fromEntries(STORAGE_FIELDS.map((field) => [field.name, field]));
    expect(appliesLive(byName.MemoryMaxMemoryBytes, 'Memory')).toBe(true);
    expect(appliesLive(byName.MemoryMaxMemoryBytes, 'Durable')).toBe(false);
    expect(appliesLive(byName.StructuredSnapshotDelaySeconds, 'Durable')).toBe(true);
    expect(appliesLive(byName.MemoryLockStripes, 'Memory')).toBe(false);
    expect(appliesLive(byName.RespNotifyKeyspaceEvents, 'Durable')).toBe(true);
    expect(modeConfirmWord('Memory')).toBe('memory');
  });
});

describe('viewer helpers', () => {
  it('builds JSON paths for keys and indexes', () => {
    expect(childPath('$', 'name')).toBe('$.name');
    expect(childPath('$.a', 0)).toBe('$.a[0]');
    expect(childPath('$', 'odd key')).toBe('$["odd key"]');
  });

  it('scales a line chart into its box', () => {
    expect(chartGeometry([])).toBeNull();
    const geometry = chartGeometry([{ x: 0, y: 1 }, { x: 10, y: 3 }]);
    expect(geometry.path.startsWith('M')).toBe(true);
    expect(geometry.dots).toHaveLength(2);
  });

  it('builds TS.RANGE arguments with optional aggregation', () => {
    expect(tsRangeArguments({ from: '', to: '', aggregation: '', bucketMs: '' })).toEqual(['-', '+']);
    expect(tsRangeArguments({ from: '100', to: '200', aggregation: 'avg', bucketMs: '10' })).toEqual(['100', '200', 'AGGREGATION', 'avg', 10]);
  });

  it('builds VSIM arguments and checks vector dimensions', () => {
    expect(vsimArguments({ by: 'element', element: 'a', count: 5, dimensions: 3 })).toEqual({ args: ['ELE', 'a', 'WITHSCORES', 'COUNT', 5] });
    expect(vsimArguments({ by: 'vector', vector: '1, 2, 3', count: 5, dimensions: 3 })).toEqual({ args: ['VALUES', 3, 1, 2, 3, 'WITHSCORES', 'COUNT', 5] });
    expect(vsimArguments({ by: 'vector', vector: '1, 2', count: 5, dimensions: 3 }).error).toBe('viewer.vsimVectorDimensions');
    expect(vsimArguments({ by: 'element', element: '', count: 5, dimensions: 3 }).error).toBe('viewer.vsimElementRequired');
  });

  it('shows binary members as base64 or text', () => {
    const show = makeShow('Base64', false);
    expect(show(textToBase64('hi'))).toMatchObject({ text: 'hi', binary: false });
    expect(makeShow('Base64', true)(textToBase64('hi'))).toMatchObject({ text: textToBase64('hi') });
    expect(makeShow('Utf8', true)('hi').text).toBe(textToBase64('hi'));
  });

  it('describes backup state and progress', () => {
    expect(backupTone('Completed')).toBe('success');
    expect(backupTone('Failed')).toBe('danger');
    expect(backupProgress({ State: 'Creating', Progress: 40 })).toBeCloseTo(0.4);
    expect(backupProgress({ State: 'Completed' })).toBe(1);
  });
});

describe('API explorer', () => {
  it('flattens the spec and offers example bodies for the new routes', () => {
    const operations = toOperations({
      paths: {
        '/v1.0/containers/{container}/command': { post: { summary: 'Run a command', tags: ['Data types'] } },
        '/v1.0/backups': { get: { summary: 'List' }, post: { summary: 'Create' } },
      },
    });
    expect(operations.map((operation) => `${operation.method} ${operation.path}`)).toEqual(
      expect.arrayContaining(['POST /v1.0/containers/{container}/command', 'GET /v1.0/backups', 'POST /v1.0/backups']),
    );
    const command = operations.find((operation) => operation.path.endsWith('/command'));
    expect(JSON.parse(exampleBody(command))).toEqual({ Command: 'HSET', Arguments: ['field', 'value'] });
    expect(exampleBody(operations.find((operation) => operation.method === 'GET'))).toBe('');
  });
});

// ------------------------------------------------------------------- api

function response({ status = 200, json, text, bytes, headers = {} }) {
  const lower = Object.fromEntries(Object.entries(headers).map(([name, value]) => [name.toLowerCase(), value]));
  const body = json !== undefined ? JSON.stringify(json) : text ?? '';
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: (name) => lower[name.toLowerCase()] ?? null },
    text: async () => body,
    arrayBuffer: async () => (bytes ?? new TextEncoder().encode(body)).buffer,
  };
}

describe('api helpers for data types', () => {
  it('adds value types to the enumeration body', () => {
    expect(toEnumerationBody({ valueTypes: ['Hash'] }).ValueTypes).toEqual(['Hash']);
  });

  it('recognizes unknown commands and missing routes', () => {
    expect(isUnknownCommandError({ errorType: 'CommandError', message: "ERR unknown command 'FT.SEARCH'" })).toBe(true);
    expect(isUnknownCommandError({ errorType: 'CommandError', message: 'WRONGTYPE' })).toBe(false);
    expect(isMissingRouteError({ status: 404, message: 'No matching route.' })).toBe(true);
    expect(isMissingRouteError({ status: 404, message: 'Container not found.' })).toBe(false);
    expect(isMissingRouteError({ status: 405 })).toBe(true);
  });

  it('normalizes index name lists', () => {
    expect(toIndexNames(['b', 'a'])).toEqual(['a', 'b']);
    expect(toIndexNames({ Indexes: [{ Name: 'x' }] })).toEqual(['x']);
  });

  it('recognizes the database 0 refusal of FT.CREATE', () => {
    expect(isIndexDbZeroError({ errorType: 'CommandError', message: 'Cannot create index on db != 0' })).toBe(true);
    expect(isIndexDbZeroError({ errorType: 'CommandError', message: 'SEARCH_INDEX_EXISTS Index already exists' })).toBe(false);
  });

  it('builds FT.CREATE arguments and knows which containers can hold indexes', () => {
    expect(buildCreateIndexArgs({ on: 'JSON', prefixes: 'a:, b:', schema: '$.t AS t TAG SEPARATOR ";"' })).toEqual([
      'ON', 'JSON', 'PREFIX', 2, 'a:', 'b:', 'SCHEMA', '$.t', 'AS', 't', 'TAG', 'SEPARATOR', ';',
    ]);
    expect(buildCreateIndexArgs({ schema: 't TEXT' })).toEqual(['ON', 'HASH', 'SCHEMA', 't', 'TEXT']);
    expect(buildCreateIndexArgs({ schema: 't "TEXT' })).toBeNull();
    expect(canCreateIndexOn({ RespDatabaseIndex: 0 })).toBe(true);
    expect(canCreateIndexOn({ Name: 'unmapped' })).toBe(true);
    expect(canCreateIndexOn({ RespDatabaseIndex: 2 })).toBe(false);
  });
});

describe('api data-type requests', () => {
  const client = () => new ApiClient('http://node:8000');

  it('reads an envelope with its version and member count', async () => {
    const fetchMock = vi.fn().mockResolvedValue(
      response({
        json: { Type: 'Hash', Count: 2, Value: { a: '1' } },
        headers: { 'Content-Type': ENVELOPE_CONTENT_TYPE, 'x-pepperx-version': '7', 'x-pepperx-member-count': '2' },
      }),
    );
    vi.stubGlobal('fetch', fetchMock);
    const result = await client().readValue('c', 'k', { offset: 0, count: 1 });
    expect(fetchMock.mock.calls[0][0]).toBe('http://node:8000/v1.0/containers/c/object?key=k&offset=0&count=1');
    expect(result).toMatchObject({ kind: 'envelope', valueType: 'Hash', version: 7, memberCount: 2 });
  });

  it('reads a string preview with a range and reports truncation', async () => {
    const fetchMock = vi.fn().mockResolvedValue(
      response({ status: 206, text: 'abcd', headers: { 'Content-Type': 'text/plain', 'Content-Range': 'bytes 0-3/10', 'x-pepperx-value-type': 'String' } }),
    );
    vi.stubGlobal('fetch', fetchMock);
    const result = await client().readValue('c', 'k', { valueType: 'String', previewBytes: 4 });
    expect(fetchMock.mock.calls[0][1].headers.Range).toBe('bytes=0-3');
    expect(result).toMatchObject({ kind: 'string', totalBytes: 10, truncated: true });
  });

  it('retries an empty string without the range after a 416', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(response({ status: 416, json: { Error: 'RangeNotSatisfiable', Message: 'x' } }))
      .mockResolvedValueOnce(response({ text: '', headers: { 'Content-Type': 'text/plain' } }));
    vi.stubGlobal('fetch', fetchMock);
    const result = await client().readValue('c', 'k', { valueType: 'String' });
    expect(fetchMock.mock.calls[1][1].headers.Range).toBeUndefined();
    expect(result).toMatchObject({ kind: 'string', totalBytes: 0, truncated: false });
  });

  it('writes an envelope with the envelope content type', async () => {
    const fetchMock = vi.fn().mockResolvedValue(response({ json: { Key: 'k' } }));
    vi.stubGlobal('fetch', fetchMock);
    await client().writeEnvelope('c', 'k', { Type: 'Set', Value: ['a'] }, { ttlSeconds: 60 });
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe('http://node:8000/v1.0/containers/c/object?key=k');
    expect(init.method).toBe('PUT');
    expect(init.headers['Content-Type']).toBe(ENVELOPE_CONTENT_TYPE);
    expect(JSON.parse(new TextDecoder().decode(init.body))).toEqual({ Type: 'Set', Value: ['a'] });
  });

  it('runs commands with and without a key, and transactions', async () => {
    const fetchMock = vi.fn().mockResolvedValue(response({ json: { Reply: 'OK' } }));
    vi.stubGlobal('fetch', fetchMock);
    await client().command('c', 'k', 'SET', ['v']);
    await client().command('c', null, 'DBSIZE');
    await client().command('c', 'k', 'SET', ['AAE='], { argumentEncoding: 'Base64' });
    await client().transaction('c', [{ Key: 'k', Command: 'INCR', Arguments: [] }], [{ Key: 'k', Version: 3 }]);
    expect(fetchMock.mock.calls[0][0]).toBe('http://node:8000/v1.0/containers/c/command?key=k');
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ Command: 'SET', Arguments: ['v'] });
    expect(fetchMock.mock.calls[1][0]).toBe('http://node:8000/v1.0/containers/c/command');
    expect(JSON.parse(fetchMock.mock.calls[2][1].body).ArgumentEncoding).toBe('Base64');
    expect(fetchMock.mock.calls[3][0]).toBe('http://node:8000/v1.0/containers/c/transaction');
    expect(JSON.parse(fetchMock.mock.calls[3][1].body)).toEqual({
      Commands: [{ Key: 'k', Command: 'INCR', Arguments: [] }],
      Watch: [{ Key: 'k', Version: 3 }],
    });
  });

  it('falls back to FT._LIST and FT.INFO when the index routes are missing', async () => {
    const fetchMock = vi.fn().mockImplementation(async (url, init) => {
      if (String(url).includes('/indexes')) return response({ status: 404, json: { Error: 'NotFound', Message: 'No matching route.' } });
      const body = JSON.parse(init.body);
      if (body.Command === 'FT._LIST') return response({ json: { Reply: ['idx2', 'idx1'] } });
      return response({ json: { Reply: ['index_name', body.Arguments[0]] } });
    });
    vi.stubGlobal('fetch', fetchMock);
    expect(await client().listIndexes('c')).toEqual(['idx1', 'idx2']);
    expect(await client().indexInfo('c', 'idx1')).toEqual(['index_name', 'idx1']);
  });

  it('surfaces an unknown search command as a typed error', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(response({ status: 400, json: { Error: 'CommandError', Message: "ERR unknown command 'FT.SEARCH'" } })),
    );
    await expect(client().searchIndex('c', 'idx', '*')).rejects.toSatisfy(isUnknownCommandError);
  });

  it('lists, creates, reads, restores, and deletes backups', async () => {
    const fetchMock = vi.fn().mockImplementation(async (url) =>
      String(url).includes('/v1.0/backups?')
        ? response({ json: { Objects: [{ Id: 'b1' }], TotalRecords: 1, NextContinuationToken: 'n', EndOfResults: false } })
        : response({ json: { Id: 'b1' } }),
    );
    vi.stubGlobal('fetch', fetchMock);
    const page = await client().listBackups({ maxResults: 5, container: 'c' });
    expect(page.items).toEqual([{ Id: 'b1' }]);
    expect(fetchMock.mock.calls[0][0]).toBe('http://node:8000/v1.0/backups?maxResults=5&container=c');
    await client().createBackup({ name: 'n', container: 'c', retentionDays: '7' }, { async: true });
    expect(fetchMock.mock.calls[1][0]).toBe('http://node:8000/v1.0/backups?async=true');
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ Name: 'n', Container: 'c', RetentionDays: 7 });
    await client().readBackup('b1');
    await client().restoreBackup('b1', { targetContainer: 't', clearTarget: true });
    expect(JSON.parse(fetchMock.mock.calls[3][1].body)).toEqual({ ClearTarget: true, TargetContainer: 't' });
    await client().deleteBackup('b1');
    expect(fetchMock.mock.calls[4][1].method).toBe('DELETE');
  });

  it('confirms data loss only when asked, and reads memory reports', async () => {
    const fetchMock = vi.fn().mockResolvedValue(response({ json: {} }));
    vi.stubGlobal('fetch', fetchMock);
    await client().restartServer();
    await client().restartServer({ confirmDataLoss: true });
    await client().memoryStats();
    await client().updateMemory({ EvictionPolicy: 'allkeys-lfu' });
    await client().memoryTopKeys({ count: 5, valueType: 'Hash' });
    const urls = fetchMock.mock.calls.map(([url]) => url);
    expect(urls).toEqual([
      'http://node:8000/v1.0/admin/restart',
      'http://node:8000/v1.0/admin/restart?confirmDataLoss=true',
      'http://node:8000/v1.0/admin/memory',
      'http://node:8000/v1.0/admin/memory',
      'http://node:8000/v1.0/admin/memory/top-keys?count=5&valueType=Hash',
    ]);
    expect(fetchMock.mock.calls[3][1].method).toBe('PUT');
  });
});
