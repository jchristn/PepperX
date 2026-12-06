/**
 * Structured values (the JSON value envelope), command replies, and transaction results.
 *
 * A structured value reads over REST and WebSockets as a JSON envelope whose `Type` names the value
 * type. {@link parseValueEnvelope} turns one into the matching typed class; every class turns back
 * into an envelope with `toWire()`, which {@link PepperXClient.writeValue} sends with the content
 * type `application/vnd.pepperx.value+json`.
 */

/** Content type of a structured value envelope. */
export const VALUE_ENVELOPE_CONTENT_TYPE = 'application/vnd.pepperx.value+json';

/** The type of value a key holds. */
export type ValueType =
  | 'String'
  | 'Hash'
  | 'List'
  | 'Set'
  | 'SortedSet'
  | 'Stream'
  | 'Json'
  | 'BloomFilter'
  | 'CuckooFilter'
  | 'CountMinSketch'
  | 'TopK'
  | 'TDigest'
  | 'TimeSeries'
  | 'VectorSet';

/** Every value type, in server order. */
export const VALUE_TYPES: readonly ValueType[] = [
  'String',
  'Hash',
  'List',
  'Set',
  'SortedSet',
  'Stream',
  'Json',
  'BloomFilter',
  'CuckooFilter',
  'CountMinSketch',
  'TopK',
  'TDigest',
  'TimeSeries',
  'VectorSet',
];

/** How strings inside an envelope or reply are encoded: plain text, or base64 of binary bytes. */
export type ValueEncoding = 'Utf8' | 'Base64';

/** Any JSON value. */
export type JsonData = null | boolean | number | string | JsonData[] | { [key: string]: JsonData };

// ------------------------------------------------------------------------------------ base64

/** Encode bytes as base64. */
export function bytesToBase64(bytes: Uint8Array): string {
  if (typeof btoa === 'function') {
    let binary = '';
    for (const byte of bytes) binary += String.fromCharCode(byte);
    return btoa(binary);
  }
  return Buffer.from(bytes).toString('base64');
}

/** Decode base64 to bytes. */
export function base64ToBytes(value: string): Uint8Array {
  if (typeof atob === 'function') {
    const binary = atob(value);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return bytes;
  }
  return new Uint8Array(Buffer.from(value, 'base64'));
}

const utf8Decoder = new TextDecoder();
const utf8Encoder = new TextEncoder();

function asRecord(value: unknown): Record<string, any> {
  return value !== null && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, any>) : {};
}

function parseScore(value: unknown): number {
  if (typeof value === 'number') return value;
  if (value === 'inf' || value === '+inf') return Infinity;
  if (value === '-inf') return -Infinity;
  if (value === 'nan') return NaN;
  return Number(value);
}

function scoreToWire(value: number): number | string {
  if (value === Infinity) return 'inf';
  if (value === -Infinity) return '-inf';
  return value;
}

// ------------------------------------------------------------------------------- envelopes

/** Fields common to every typed value constructor. */
export interface ValueEnvelopeInit {
  /** String encoding; set `Base64` when the strings you supply are base64 of binary bytes. */
  encoding?: ValueEncoding | null;
}

/**
 * Base class of every structured value. `count` is the total member count, even when a read was
 * paged or truncated; `raw` is the envelope exactly as the server sent it (empty for a value you
 * built yourself).
 */
export abstract class ValueEnvelope {
  /** The value type. */
  abstract readonly type: ValueType;
  /** String encoding: `Base64` when any member is not valid UTF-8, so every string is base64. */
  encoding: ValueEncoding | null;
  /** Total member count, including members outside this page. */
  count: number;
  /** Whether the server truncated the value at its render limit. */
  truncated: boolean;
  /** The envelope as received. */
  raw: Record<string, unknown>;

  protected constructor(init: ValueEnvelopeInit = {}) {
    this.encoding = init.encoding ?? null;
    this.count = 0;
    this.truncated = false;
    this.raw = {};
  }

  /** Build the envelope JSON for a write. */
  abstract toWire(): Record<string, unknown>;

  /** Decode one string from this envelope to bytes, honoring {@link encoding}. */
  decodeText(text: string): Uint8Array {
    return this.encoding === 'Base64' ? base64ToBytes(text) : utf8Encoder.encode(text);
  }

  /** The envelope header shared by every type. */
  protected wireHeader(): Record<string, unknown> {
    const wire: Record<string, unknown> = { Type: this.type };
    if (this.encoding) wire.Encoding = this.encoding;
    return wire;
  }

  /** Copy the common fields from a received envelope. */
  protected load(data: Record<string, any>): this {
    this.raw = data;
    this.encoding = (data.Encoding as ValueEncoding | undefined) ?? null;
    this.truncated = data.Truncated === true;
    return this;
  }
}

/** A hash: fields and their values, with optional per-field expiry. */
export class HashValue extends ValueEnvelope {
  readonly type = 'Hash' as const;
  /** Fields and values, in field byte order on reads. */
  fields: Record<string, string>;
  /** Per-field expiry for fields that have one. */
  fieldExpiresUtc: Record<string, Date>;

  constructor(init: ValueEnvelopeInit & { fields?: Record<string, string>; fieldExpiresUtc?: Record<string, Date> } = {}) {
    super(init);
    this.fields = init.fields ?? {};
    this.fieldExpiresUtc = init.fieldExpiresUtc ?? {};
    this.count = Object.keys(this.fields).length;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): HashValue {
    const expires: Record<string, Date> = {};
    for (const [field, when] of Object.entries(asRecord(data.FieldExpiresUtc))) expires[field] = new Date(String(when));
    const value = new HashValue({ fields: { ...asRecord(data.Value) }, fieldExpiresUtc: expires }).load(data);
    value.count = data.Count ?? Object.keys(value.fields).length;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Value = { ...this.fields };
    if (Object.keys(this.fieldExpiresUtc).length > 0) {
      const expires: Record<string, string> = {};
      for (const [field, when] of Object.entries(this.fieldExpiresUtc)) expires[field] = when.toISOString();
      wire.FieldExpiresUtc = expires;
    }
    return wire;
  }
}

/** A list: items by position. */
export class ListValue extends ValueEnvelope {
  readonly type = 'List' as const;
  /** Items, head first. */
  items: string[];

  constructor(init: ValueEnvelopeInit & { items?: string[] } = {}) {
    super(init);
    this.items = init.items ?? [];
    this.count = this.items.length;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): ListValue {
    const value = new ListValue({ items: Array.isArray(data.Value) ? data.Value.map(String) : [] }).load(data);
    value.count = data.Count ?? value.items.length;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Value = [...this.items];
    return wire;
  }
}

/** A set: unique members. */
export class SetValue extends ValueEnvelope {
  readonly type = 'Set' as const;
  /** Members, in byte order on reads. */
  members: string[];

  constructor(init: ValueEnvelopeInit & { members?: string[] } = {}) {
    super(init);
    this.members = init.members ?? [];
    this.count = this.members.length;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): SetValue {
    const value = new SetValue({ members: Array.isArray(data.Value) ? data.Value.map(String) : [] }).load(data);
    value.count = data.Count ?? value.members.length;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Value = [...this.members];
    return wire;
  }
}

/** One sorted-set member and its score. */
export interface SortedSetEntry {
  /** Member. */
  member: string;
  /** Score; `Infinity` and `-Infinity` are allowed. */
  score: number;
}

/** A sorted set: members ordered by score, then member. */
export class SortedSetValue extends ValueEnvelope {
  readonly type = 'SortedSet' as const;
  /** Entries in score order. */
  entries: SortedSetEntry[];

  constructor(init: ValueEnvelopeInit & { entries?: SortedSetEntry[] } = {}) {
    super(init);
    this.entries = init.entries ?? [];
    this.count = this.entries.length;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): SortedSetValue {
    const entries: SortedSetEntry[] = (Array.isArray(data.Value) ? data.Value : []).map((e: Record<string, any>) => ({
      member: String(e.Member ?? ''),
      score: parseScore(e.Score),
    }));
    const value = new SortedSetValue({ entries }).load(data);
    value.count = data.Count ?? entries.length;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Value = this.entries.map((e) => ({ Member: e.member, Score: scoreToWire(e.score) }));
    return wire;
  }
}

/** One stream entry: its id and a flat list of field, value pairs (field names may repeat). */
export class StreamEntry {
  /** Entry id, `milliseconds-sequence`. */
  id: string;
  /** Flat field, value list. */
  fields: string[];

  constructor(id: string, fields: string[] = []) {
    this.id = id;
    this.fields = fields;
  }

  /** The fields as a map; a repeated field keeps its last value. */
  fieldMap(): Record<string, string> {
    const map: Record<string, string> = {};
    for (let i = 0; i + 1 < this.fields.length; i += 2) map[this.fields[i]] = this.fields[i + 1];
    return map;
  }
}

/** A stream consumer group as captured in an envelope. */
export interface StreamGroup {
  /** Group name. */
  name: string;
  /** Id of the last entry delivered to the group. */
  lastDeliveredId: string;
  /** Entries read by the group, when known. */
  entriesRead: number | null;
  /** Consumer names. */
  consumers: string[];
  /** Pending (delivered, unacknowledged) entry count; not restored on write. */
  pending: number;
}

/** A stream: entries by id, with consumer groups. */
export class StreamValue extends ValueEnvelope {
  readonly type = 'Stream' as const;
  /** Id of the last entry ever added. */
  lastId: string | null;
  /** Entries in id order. */
  entries: StreamEntry[];
  /** Consumer groups. */
  groups: StreamGroup[];

  constructor(init: ValueEnvelopeInit & { entries?: StreamEntry[]; groups?: StreamGroup[]; lastId?: string | null } = {}) {
    super(init);
    this.entries = init.entries ?? [];
    this.groups = init.groups ?? [];
    this.lastId = init.lastId ?? null;
    this.count = this.entries.length;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): StreamValue {
    const entries = (Array.isArray(data.Value) ? data.Value : []).map(
      (e: Record<string, any>) => new StreamEntry(String(e.Id ?? ''), Array.isArray(e.Fields) ? e.Fields.map(String) : []),
    );
    const groups: StreamGroup[] = (Array.isArray(data.Groups) ? data.Groups : []).map((g: Record<string, any>) => ({
      name: String(g.Name ?? ''),
      lastDeliveredId: String(g.LastDeliveredId ?? '0-0'),
      entriesRead: g.EntriesRead ?? null,
      consumers: Array.isArray(g.Consumers) ? g.Consumers.map(String) : [],
      pending: g.Pending ?? 0,
    }));
    const value = new StreamValue({ entries, groups, lastId: data.LastId ?? null }).load(data);
    value.count = data.Count ?? entries.length;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Value = this.entries.map((e) => ({ Id: e.id, Fields: [...e.fields] }));
    if (this.groups.length > 0) {
      wire.Groups = this.groups.map((g) => {
        const group: Record<string, unknown> = {
          Name: g.name,
          LastDeliveredId: g.lastDeliveredId,
          Consumers: [...g.consumers],
        };
        if (g.entriesRead != null) group.EntriesRead = g.entriesRead;
        return group;
      });
    }
    return wire;
  }
}

/** A JSON document. */
export class JsonValue extends ValueEnvelope {
  readonly type = 'Json' as const;
  /** The document. */
  document: unknown;

  constructor(init: ValueEnvelopeInit & { document?: unknown } = {}) {
    super(init);
    this.document = init.document ?? null;
    this.count = 1;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): JsonValue {
    const value = new JsonValue({ document: data.Value ?? null }).load(data);
    value.count = data.Count ?? 1;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Value = this.document;
    return wire;
  }
}

/** One time-series compaction rule. */
export interface TimeSeriesRule {
  /** Key of the destination series, which must exist when the envelope is written. */
  destinationKey: string;
  /** Aggregation, for example `AVG`. */
  aggregation: string;
  /** Bucket duration in milliseconds. */
  bucketDuration: number;
  /** Bucket alignment timestamp. */
  alignTimestamp: number;
  /** Opaque in-progress bucket state, when present. */
  state?: string | null;
}

/** One time-series sample. */
export interface TimeSeriesSample {
  /** Timestamp in milliseconds since the Unix epoch. */
  timestamp: number;
  /** Sample value. */
  value: number;
}

/** A time series: samples in timestamp order, with labels and compaction rules. */
export class TimeSeriesValue extends ValueEnvelope {
  readonly type = 'TimeSeries' as const;
  /** Retention in milliseconds; 0 keeps every sample. */
  retention: number;
  /** Chunk size in bytes, when known. */
  chunkSize: number | null;
  /** Chunk encoding, when known. */
  chunkEncoding: string | null;
  /** Duplicate policy, or null for the server default. */
  duplicatePolicy: string | null;
  /** Labels. */
  labels: Record<string, string>;
  /** Compaction rules. */
  rules: TimeSeriesRule[];
  /** Samples. */
  samples: TimeSeriesSample[];

  constructor(
    init: ValueEnvelopeInit & {
      retention?: number;
      chunkSize?: number | null;
      duplicatePolicy?: string | null;
      labels?: Record<string, string>;
      rules?: TimeSeriesRule[];
      samples?: TimeSeriesSample[];
    } = {},
  ) {
    super(init);
    this.retention = init.retention ?? 0;
    this.chunkSize = init.chunkSize ?? null;
    this.chunkEncoding = null;
    this.duplicatePolicy = init.duplicatePolicy ?? null;
    this.labels = init.labels ?? {};
    this.rules = init.rules ?? [];
    this.samples = init.samples ?? [];
    this.count = this.samples.length;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): TimeSeriesValue {
    const value = new TimeSeriesValue({
      retention: data.Retention ?? 0,
      chunkSize: data.ChunkSize ?? null,
      duplicatePolicy: data.DuplicatePolicy ?? null,
      labels: { ...asRecord(data.Labels) },
      rules: (Array.isArray(data.Rules) ? data.Rules : []).map((r: Record<string, any>) => ({
        destinationKey: String(r.DestinationKey ?? ''),
        aggregation: String(r.Aggregation ?? ''),
        bucketDuration: r.BucketDuration ?? 0,
        alignTimestamp: r.AlignTimestamp ?? 0,
        state: r.State ?? null,
      })),
      samples: (Array.isArray(data.Value) ? data.Value : []).map((s: unknown[]) => ({
        timestamp: Number(s[0]),
        value: parseScore(s[1]),
      })),
    }).load(data);
    value.chunkEncoding = data.ChunkEncoding ?? null;
    value.count = data.Count ?? value.samples.length;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Retention = this.retention;
    if (this.chunkSize != null) wire.ChunkSize = this.chunkSize;
    if (this.chunkEncoding != null) wire.ChunkEncoding = this.chunkEncoding;
    if (this.duplicatePolicy != null) wire.DuplicatePolicy = this.duplicatePolicy;
    wire.Labels = { ...this.labels };
    wire.Rules = this.rules.map((r) => {
      const rule: Record<string, unknown> = {
        DestinationKey: r.destinationKey,
        Aggregation: r.aggregation,
        BucketDuration: r.bucketDuration,
        AlignTimestamp: r.alignTimestamp,
      };
      if (r.state) rule.State = r.state;
      return rule;
    });
    wire.Value = this.samples.map((s) => [s.timestamp, s.value]);
    return wire;
  }
}

/** One vector-set element. */
export interface VectorElement {
  /** Element name. */
  element: string;
  /** The vector, as stored (quantized values read back as floats). */
  vector: number[];
  /** JSON attributes, or null. */
  attributes: unknown;
}

/** A vector set: named vectors for similarity search. */
export class VectorSetValue extends ValueEnvelope {
  readonly type = 'VectorSet' as const;
  /** Vector dimensions. */
  dimensions: number;
  /** Quantization: `Q8`, `NOQUANT`, or `BIN`. */
  quantization: string;
  /** HNSW links per node, when known. */
  m: number | null;
  /** Elements. */
  elements: VectorElement[];

  constructor(
    init: ValueEnvelopeInit & { dimensions?: number; quantization?: string; m?: number | null; elements?: VectorElement[] } = {},
  ) {
    super(init);
    this.elements = init.elements ?? [];
    this.dimensions = init.dimensions ?? (this.elements[0]?.vector.length ?? 0);
    this.quantization = init.quantization ?? 'Q8';
    this.m = init.m ?? null;
    this.count = this.elements.length;
  }

  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): VectorSetValue {
    const value = new VectorSetValue({
      dimensions: data.Dimensions ?? 0,
      quantization: data.Quantization ?? 'Q8',
      m: data.M ?? null,
      elements: (Array.isArray(data.Value) ? data.Value : []).map((e: Record<string, any>) => ({
        element: String(e.Element ?? ''),
        vector: Array.isArray(e.Vector) ? e.Vector.map(Number) : [],
        attributes: e.Attributes ?? null,
      })),
    }).load(data);
    value.count = data.Count ?? value.elements.length;
    return value;
  }

  toWire(): Record<string, unknown> {
    const wire = this.wireHeader();
    wire.Dimensions = this.dimensions;
    wire.Quantization = this.quantization;
    if (this.m != null) wire.M = this.m;
    wire.Value = this.elements.map((e) => {
      const element: Record<string, unknown> = { Element: e.element, Vector: [...e.vector] };
      if (e.attributes != null) element.Attributes = e.attributes;
      return element;
    });
    return wire;
  }
}

/**
 * Base of the probabilistic types. A sketch is opaque: `data` is base64 of its state, readable
 * only by writing the envelope back, so `toWire()` returns the envelope exactly as it was read.
 */
export abstract class SketchValue extends ValueEnvelope {
  /** Construction parameters. */
  parameters: Record<string, unknown>;
  /** Internal counters. */
  counters: unknown;
  /** Informational fields, as the module's `INFO` command reports them. */
  info: Record<string, unknown>;
  /** Base64 header, when the type has one. */
  header: string | null;
  /** Base64 of the sketch state. */
  data: string;

  protected constructor() {
    super({ encoding: 'Base64' });
    this.parameters = {};
    this.counters = null;
    this.info = {};
    this.header = null;
    this.data = '';
  }

  /** Copy the sketch fields from a received envelope. */
  protected loadSketch(data: Record<string, any>): this {
    this.load(data);
    this.parameters = { ...asRecord(data.Parameters) };
    this.counters = data.Counters ?? null;
    this.info = { ...asRecord(data.Info) };
    this.header = typeof data.Header === 'string' ? data.Header : null;
    this.data = typeof data.Value === 'string' ? data.Value : '';
    this.count = data.Count ?? 0;
    return this;
  }

  toWire(): Record<string, unknown> {
    return { ...this.raw };
  }
}

function num(value: unknown): number | null {
  return typeof value === 'number' ? value : null;
}

/** A scalable Bloom filter. */
export class BloomFilterValue extends SketchValue {
  readonly type = 'BloomFilter' as const;
  private constructor() {
    super();
  }
  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): BloomFilterValue {
    return new BloomFilterValue().loadSketch(data);
  }
  /** Capacity, from `Info`. */
  get capacity(): number | null {
    return num(this.info.Capacity);
  }
  /** Items inserted, from `Info`. */
  get itemsInserted(): number | null {
    return num(this.info['Number of items inserted']);
  }
}

/** A Cuckoo filter. */
export class CuckooFilterValue extends SketchValue {
  readonly type = 'CuckooFilter' as const;
  private constructor() {
    super();
  }
  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): CuckooFilterValue {
    return new CuckooFilterValue().loadSketch(data);
  }
  /** Items inserted, from `Counters`. */
  get itemsInserted(): number | null {
    return num(asRecord(this.counters).NumItems);
  }
}

/** A Count-min sketch. */
export class CountMinSketchValue extends SketchValue {
  readonly type = 'CountMinSketch' as const;
  private constructor() {
    super();
  }
  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): CountMinSketchValue {
    return new CountMinSketchValue().loadSketch(data);
  }
  /** Width. */
  get width(): number | null {
    return num(this.parameters.Width);
  }
  /** Depth. */
  get depth(): number | null {
    return num(this.parameters.Depth);
  }
}

/** A Top-K sketch. */
export class TopKValue extends SketchValue {
  readonly type = 'TopK' as const;
  private constructor() {
    super();
  }
  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): TopKValue {
    return new TopKValue().loadSketch(data);
  }
  /** K. */
  get k(): number | null {
    return num(this.parameters.K);
  }
  /** Width. */
  get width(): number | null {
    return num(this.parameters.Width);
  }
  /** Depth. */
  get depth(): number | null {
    return num(this.parameters.Depth);
  }
  /** Decay. */
  get decay(): number | null {
    return num(this.parameters.Decay);
  }
}

/** A t-digest. */
export class TDigestValue extends SketchValue {
  readonly type = 'TDigest' as const;
  private constructor() {
    super();
  }
  /** Build from a received envelope. */
  static fromWire(data: Record<string, any>): TDigestValue {
    return new TDigestValue().loadSketch(data);
  }
  /** Compression. */
  get compression(): number | null {
    return num(this.parameters.Compression);
  }
}


/** Every typed structured value. */
export type AnyValueEnvelope =
  | HashValue
  | ListValue
  | SetValue
  | SortedSetValue
  | StreamValue
  | JsonValue
  | BloomFilterValue
  | CuckooFilterValue
  | CountMinSketchValue
  | TopKValue
  | TDigestValue
  | TimeSeriesValue
  | VectorSetValue;

/** Maps a value type to its envelope class. */
export interface ValueTypeMap {
  Hash: HashValue;
  List: ListValue;
  Set: SetValue;
  SortedSet: SortedSetValue;
  Stream: StreamValue;
  Json: JsonValue;
  BloomFilter: BloomFilterValue;
  CuckooFilter: CuckooFilterValue;
  CountMinSketch: CountMinSketchValue;
  TopK: TopKValue;
  TDigest: TDigestValue;
  TimeSeries: TimeSeriesValue;
  VectorSet: VectorSetValue;
}

/**
 * Parse an envelope (a JSON object or its text) into its typed class.
 * @throws {TypeError} When the envelope has no known `Type`.
 */
export function parseValueEnvelope(json: string | Record<string, unknown>): AnyValueEnvelope {
  const data = asRecord(typeof json === 'string' ? JSON.parse(json) : json);
  switch (data.Type) {
    case 'Hash':
      return HashValue.fromWire(data);
    case 'List':
      return ListValue.fromWire(data);
    case 'Set':
      return SetValue.fromWire(data);
    case 'SortedSet':
      return SortedSetValue.fromWire(data);
    case 'Stream':
      return StreamValue.fromWire(data);
    case 'Json':
      return JsonValue.fromWire(data);
    case 'BloomFilter':
      return BloomFilterValue.fromWire(data);
    case 'CuckooFilter':
      return CuckooFilterValue.fromWire(data);
    case 'CountMinSketch':
      return CountMinSketchValue.fromWire(data);
    case 'TopK':
      return TopKValue.fromWire(data);
    case 'TDigest':
      return TDigestValue.fromWire(data);
    case 'TimeSeries':
      return TimeSeriesValue.fromWire(data);
    case 'VectorSet':
      return VectorSetValue.fromWire(data);
    default:
      throw new TypeError(`Unknown value envelope type '${String(data.Type)}'.`);
  }
}

/**
 * One read of a key through {@link PepperXClient.readValue}. A structured value carries its typed
 * envelope in `value`; a string carries its bytes in `data` and `value` is null.
 */
export interface ValueReadResult {
  /** Object key. */
  key: string;
  /** Value type. */
  valueType: ValueType;
  /** Value version, usable as a transaction `watch` version. */
  version: number;
  /** Total member count (0 for strings). */
  memberCount: number;
  /** Whether the value was truncated at the server's render limit. */
  truncated: boolean;
  /** Absolute UTC expiry, or null when the key never expires. */
  expiresUtc: Date | null;
  /** Backing extent identifier, when reported. */
  extentId: string | null;
  /** The typed envelope; null for a string. */
  value: AnyValueEnvelope | null;
  /** The string's bytes; null for a structured value. */
  data: Uint8Array | null;
}

/** Paging for a structured-value read. */
export interface ValuePaging {
  /** Members to skip. */
  offset?: number;
  /** Members to return. */
  count?: number;
}

// --------------------------------------------------------------------------- commands

/** An argument to a command: a string or a number. */
export type CommandArgument = string | number;

/** One command against one key (or no key, for keyless commands such as `FT.SEARCH`). */
export interface CommandRequest {
  /** The key the command addresses; omit for a keyless command. */
  key?: string | null;
  /** Command name, for example `HINCRBY`. */
  command: string;
  /** The command's remaining arguments. */
  arguments?: CommandArgument[];
  /** `Base64` when every string argument is base64 of binary bytes. */
  argumentEncoding?: 'Base64' | null;
}

/** Wire form of a command request. */
export function commandToWire(request: CommandRequest): Record<string, unknown> {
  const body: Record<string, unknown> = { Command: request.command, Arguments: request.arguments ?? [] };
  if (request.key != null) body.Key = request.key;
  if (request.argumentEncoding) body.ArgumentEncoding = request.argumentEncoding;
  return body;
}

/**
 * A typed command reply. Strings are base64 when `replyEncoding` is `Base64`; the helpers decode
 * them. Inside a transaction, a command's runtime error appears in place, and {@link isError} is
 * true for it.
 */
export class CommandReply {
  /** The reply JSON as received. */
  readonly raw: unknown;
  /** `Base64` when every string in the reply is base64, otherwise null. */
  readonly replyEncoding: string | null;

  constructor(raw: unknown, replyEncoding: string | null = null) {
    this.raw = raw === undefined ? null : raw;
    this.replyEncoding = replyEncoding ?? null;
  }

  /** Build from a `{ "Reply": ..., "ReplyEncoding": ... }` body. */
  static fromWire(data: Record<string, any>): CommandReply {
    return new CommandReply(data?.Reply ?? null, data?.ReplyEncoding ?? null);
  }

  private get base64(): boolean {
    return this.replyEncoding === 'Base64';
  }

  private text(value: string): string {
    return this.base64 ? utf8Decoder.decode(base64ToBytes(value)) : value;
  }

  /** Whether the reply is nil. */
  get isNull(): boolean {
    return this.raw === null;
  }

  /** Whether the reply is an in-place error (transaction replies only). */
  get isError(): boolean {
    const record = this.raw;
    return (
      record !== null &&
      typeof record === 'object' &&
      !Array.isArray(record) &&
      Object.keys(record).length === 1 &&
      typeof (record as Record<string, unknown>).Error === 'string'
    );
  }

  /** The in-place error text, or null. */
  get errorMessage(): string | null {
    return this.isError ? ((this.raw as Record<string, string>).Error ?? null) : null;
  }

  /** The reply as an integer, or null for nil. */
  asInteger(): number | null {
    const v = this.raw;
    if (v === null) return null;
    if (typeof v === 'number') return v;
    if (typeof v === 'boolean') return v ? 1 : 0;
    if (typeof v === 'string') {
      const n = Number(this.text(v));
      if (Number.isFinite(n) && this.text(v).trim() !== '') return n;
    }
    throw new TypeError(`The reply is not an integer: ${JSON.stringify(v)}`);
  }

  /** The reply as a double (`inf`, `-inf`, and `nan` included), or null for nil. */
  asDouble(): number | null {
    const v = this.raw;
    if (v === null) return null;
    if (typeof v === 'number') return v;
    if (typeof v === 'string') {
      const n = parseScore(this.text(v));
      if (!Number.isNaN(n) || this.text(v) === 'nan') return n;
    }
    throw new TypeError(`The reply is not a number: ${JSON.stringify(v)}`);
  }

  /** The reply as text (decoding base64), or null for nil. */
  asString(): string | null {
    const v = this.raw;
    if (v === null) return null;
    if (typeof v === 'string') return this.text(v);
    if (typeof v === 'number' || typeof v === 'boolean') return String(v);
    throw new TypeError(`The reply is not a string: ${JSON.stringify(v)}`);
  }

  /** The reply as bytes, or null for nil. */
  asBytes(): Uint8Array | null {
    const v = this.raw;
    if (v === null) return null;
    if (typeof v === 'string') return this.base64 ? base64ToBytes(v) : utf8Encoder.encode(v);
    if (typeof v === 'number' || typeof v === 'boolean') return utf8Encoder.encode(String(v));
    throw new TypeError(`The reply is not a string: ${JSON.stringify(v)}`);
  }

  /** The reply as a boolean (integers 0 and 1 included), or null for nil. */
  asBoolean(): boolean | null {
    const v = this.raw;
    if (v === null) return null;
    if (typeof v === 'boolean') return v;
    if (typeof v === 'number') return v !== 0;
    throw new TypeError(`The reply is not a boolean: ${JSON.stringify(v)}`);
  }

  /** The reply as an array; nil is an empty array. */
  asArray(): CommandReply[] {
    const v = this.raw;
    if (v === null) return [];
    if (Array.isArray(v)) return v.map((item) => new CommandReply(item, this.replyEncoding));
    throw new TypeError(`The reply is not an array: ${JSON.stringify(v)}`);
  }

  /**
   * The reply as a map: a JSON object, an array of `[key, value]` pairs, or a flat array of
   * alternating keys and values. Nil is an empty map.
   */
  asMap(): Map<string, CommandReply> {
    const v = this.raw;
    const map = new Map<string, CommandReply>();
    if (v === null) return map;
    if (Array.isArray(v)) {
      const pairs = v.length > 0 && v.every((item) => Array.isArray(item) && item.length === 2);
      if (pairs) {
        for (const pair of v as unknown[][]) {
          map.set(new CommandReply(pair[0], this.replyEncoding).asString() ?? '', new CommandReply(pair[1], this.replyEncoding));
        }
        return map;
      }
      if (v.length % 2 !== 0) throw new TypeError('The reply is an odd-length array, not a map.');
      for (let i = 0; i < v.length; i += 2) {
        map.set(new CommandReply(v[i], this.replyEncoding).asString() ?? '', new CommandReply(v[i + 1], this.replyEncoding));
      }
      return map;
    }
    if (typeof v === 'object') {
      for (const [key, value] of Object.entries(v as Record<string, unknown>)) {
        map.set(this.text(key), new CommandReply(value, this.replyEncoding));
      }
      return map;
    }
    throw new TypeError(`The reply is not a map: ${JSON.stringify(v)}`);
  }
}

/** A watched key: the transaction runs only if the key still has this version (0: did not exist). */
export interface TransactionWatch {
  /** Key. */
  key: string;
  /** Version, from `version` on a read, metadata, or a write result. */
  version: number;
}

/** Commands to run atomically, as `MULTI`/`EXEC`, optionally guarded by watched versions. */
export interface TransactionRequest {
  /** Keys whose versions must not have changed. */
  watch?: TransactionWatch[];
  /** Commands, each naming its key. */
  commands: CommandRequest[];
}

/** Wire form of a transaction request. */
export function transactionToWire(request: TransactionRequest): Record<string, unknown> {
  const body: Record<string, unknown> = { Commands: request.commands.map(commandToWire) };
  if (request.watch?.length) body.Watch = request.watch.map((w) => ({ Key: w.key, Version: w.version }));
  return body;
}

/** The outcome of a transaction. */
export interface TransactionResult {
  /** False when a watched key changed and nothing ran. */
  executed: boolean;
  /** One reply per command (runtime errors in place), or null when not executed. */
  replies: CommandReply[] | null;
}

/** Build a transaction result from its wire form. */
export function transactionFromWire(data: Record<string, any>): TransactionResult {
  const encoding = data?.ReplyEncoding ?? null;
  const replies = Array.isArray(data?.Replies) ? data.Replies.map((r: unknown) => new CommandReply(r, encoding)) : null;
  return { executed: data?.Executed === true, replies };
}
