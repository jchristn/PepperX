/**
 * Data-type operations shared by the REST and WebSocket clients.
 *
 * Every wrapper here is a thin call to the command interface (`executeCommand`), so both clients
 * offer the same surface. Wrappers that address a key take the container and key first.
 */

import { subtle } from './auth.js';
import { CommandError } from './errors.js';
import { formatKey, type ObjectKey } from './keys.js';
import {
  CommandReply,
  SearchIndexInfo,
  StreamEntry,
  type AnyValueEnvelope,
  type CommandArgument,
  type CommandRequest,
  type SortedSetEntry,
  type TimeSeriesSample,
  type TransactionRequest,
  type TransactionResult,
  type ValuePaging,
  type ValueReadResult,
  type ValueType,
  type ValueTypeMap,
} from './values.js';

/** Options of {@link PepperXDataTypeClient.eval} and the other script helpers. */
export interface ScriptOptions {
  /** Use the read-only form (`EVAL_RO`, `EVALSHA_RO`, `FCALL_RO`), which refuses writes. */
  readOnly?: boolean;
}

/**
 * The name `EVALSHA` knows a script by: the SHA-1 of its UTF-8 source in lowercase hexadecimal. Rejects in a browser page
 * that is not a secure context, because the platform offers no SHA-1 there.
 */
export async function scriptSha1(script: string): Promise<string> {
  const digest = await (await subtle()).digest('SHA-1', new TextEncoder().encode(script));
  return Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, '0')).join('');
}

/** One vector-similarity match. */
export interface VectorMatch {
  /** Element name. */
  element: string;
  /** Similarity score (1 is identical). */
  score: number;
}

/** Options for {@link PepperXDataTypeClient.timeSeriesCreate}. */
export interface TimeSeriesCreateOptions {
  /** Retention in milliseconds. */
  retentionMs?: number;
  /** Labels. */
  labels?: Record<string, string>;
}

/** Options for {@link PepperXDataTypeClient.timeSeriesRange}. */
export interface TimeSeriesRangeOptions {
  /** Aggregation, for example `avg`; requires `bucketMs`. */
  aggregation?: string;
  /** Aggregation bucket duration in milliseconds. */
  bucketMs?: number;
}

function toStreamEntries(reply: CommandReply): StreamEntry[] {
  return reply.asArray().map((item) => {
    const parts = item.asArray();
    const id = parts[0]?.asString() ?? '';
    const fields = parts[1] ? parts[1].asArray().map((f) => f.asString() ?? '') : [];
    return new StreamEntry(id, fields);
  });
}

function toSortedSetEntries(reply: CommandReply): SortedSetEntry[] {
  const items = reply.asArray();
  if (items.length > 0 && Array.isArray(items[0].raw)) {
    return items.map((pair) => {
      const parts = pair.asArray();
      return { member: parts[0].asString() ?? '', score: parts[1].asDouble() ?? 0 };
    });
  }
  const entries: SortedSetEntry[] = [];
  for (let i = 0; i + 1 < items.length; i += 2) {
    entries.push({ member: items[i].asString() ?? '', score: items[i + 1].asDouble() ?? 0 });
  }
  return entries;
}

/**
 * Base of {@link PepperXClient} and {@link PepperXWebsocketClient}: typed value paging, the
 * command interface, and wrappers for the common operations of each data type.
 */
export abstract class PepperXDataTypeClient {
  /**
   * Read a key. A structured value returns its typed envelope (paged by `offset` and `count`); a
   * string returns its bytes. Resolves null when the key does not exist.
   */
  abstract readValue(container: string, key: ObjectKey, paging?: ValuePaging): Promise<ValueReadResult | null>;

  /** Run one command. */
  abstract executeCommandRequest(container: string, request: CommandRequest): Promise<CommandReply>;

  /** Run commands atomically, optionally guarded by watched versions. */
  abstract executeTransaction(container: string, request: TransactionRequest): Promise<TransactionResult>;

  /**
   * Run one command against one key (or `null` for a keyless command such as `FT.SEARCH`). The key
   * goes in `key`, never in `args`. `""` is the empty key; a `Uint8Array` key is sent as `KeyBase64`.
   * @throws {CommandError} With the Redis error text when the command fails.
   * @throws {CommandNotAllowedError} For blocking, pub/sub, connection, and server commands.
   */
  executeCommand(container: string, key: ObjectKey | null, command: string, ...args: CommandArgument[]): Promise<CommandReply> {
    return this.executeCommandRequest(container, { key, command, arguments: args });
  }

  /**
   * Read a key as a specific value type. Resolves null when the key does not exist.
   * @throws {TypeError} When the key holds another type.
   */
  async readValueAs<T extends keyof ValueTypeMap>(
    container: string,
    key: ObjectKey,
    type: T,
    paging?: ValuePaging,
  ): Promise<ValueTypeMap[T] | null> {
    const result = await this.readValue(container, key, paging);
    if (!result) return null;
    if (result.valueType !== type || !result.value) {
      throw new TypeError(`Key ${formatKey(key)} holds a ${result.valueType}, not a ${type}.`);
    }
    return result.value as ValueTypeMap[T];
  }

  /**
   * Page through a structured value, `pageSize` members at a time, until every member has been
   * read. Yields nothing when the key does not exist; a string yields one result.
   */
  async *readValuePages(container: string, key: ObjectKey, pageSize = 1000): AsyncGenerator<ValueReadResult> {
    if (pageSize < 1) throw new RangeError('pageSize must be at least 1.');
    let offset = 0;
    for (;;) {
      const page = await this.readValue(container, key, { offset, count: pageSize });
      if (!page) return;
      yield page;
      if (!page.value) return;
      const returned = pageMembers(page.value);
      offset += pageSize;
      if (returned === 0 || offset >= page.memberCount) return;
    }
  }

  // ------------------------------------------------------------------- strings and keys

  /** `INCRBY`: add to an integer string. */
  async increment(container: string, key: ObjectKey, by = 1): Promise<number> {
    return (await this.executeCommand(container, key, 'INCRBY', by)).asInteger() ?? 0;
  }

  /** `TYPE`: the Redis type name (`string`, `hash`, `ReJSON-RL`, ... or `none`). */
  async keyType(container: string, key: ObjectKey): Promise<string> {
    return (await this.executeCommand(container, key, 'TYPE')).asString() ?? 'none';
  }

  // ------------------------------------------------------------------------------- hash

  /** `HSET`: set fields; resolves the number of new fields. */
  async hashSet(container: string, key: ObjectKey, fields: Record<string, CommandArgument>): Promise<number> {
    const args: CommandArgument[] = [];
    for (const [field, value] of Object.entries(fields)) args.push(field, value);
    return (await this.executeCommand(container, key, 'HSET', ...args)).asInteger() ?? 0;
  }

  /** `HGET`: one field, or null. */
  async hashGet(container: string, key: ObjectKey, field: string): Promise<string | null> {
    return (await this.executeCommand(container, key, 'HGET', field)).asString();
  }

  /** `HGETALL`: every field. */
  async hashGetAll(container: string, key: ObjectKey): Promise<Record<string, string>> {
    const result: Record<string, string> = {};
    for (const [field, value] of (await this.executeCommand(container, key, 'HGETALL')).asMap()) {
      result[field] = value.asString() ?? '';
    }
    return result;
  }

  /** `HDEL`: delete fields; resolves the number removed. */
  async hashDelete(container: string, key: ObjectKey, ...fields: string[]): Promise<number> {
    return (await this.executeCommand(container, key, 'HDEL', ...fields)).asInteger() ?? 0;
  }

  /** `HINCRBY`: add to an integer field. */
  async hashIncrementBy(container: string, key: ObjectKey, field: string, by = 1): Promise<number> {
    return (await this.executeCommand(container, key, 'HINCRBY', field, by)).asInteger() ?? 0;
  }

  // ------------------------------------------------------------------------------- list

  /** `RPUSH` (or `LPUSH` with `left`): resolves the new length. */
  async listPush(container: string, key: ObjectKey, values: CommandArgument[], left = false): Promise<number> {
    return (await this.executeCommand(container, key, left ? 'LPUSH' : 'RPUSH', ...values)).asInteger() ?? 0;
  }

  /** `LPOP` (or `RPOP` when `left` is false): one item, or null when empty. */
  async listPop(container: string, key: ObjectKey, left = true): Promise<string | null> {
    return (await this.executeCommand(container, key, left ? 'LPOP' : 'RPOP')).asString();
  }

  /** `LRANGE`. */
  async listRange(container: string, key: ObjectKey, start = 0, stop = -1): Promise<string[]> {
    return (await this.executeCommand(container, key, 'LRANGE', start, stop)).asArray().map((i) => i.asString() ?? '');
  }

  /** `LLEN`. */
  async listLength(container: string, key: ObjectKey): Promise<number> {
    return (await this.executeCommand(container, key, 'LLEN')).asInteger() ?? 0;
  }

  // -------------------------------------------------------------------------------- set

  /** `SADD`: resolves the number added. */
  async setAdd(container: string, key: ObjectKey, members: CommandArgument[]): Promise<number> {
    return (await this.executeCommand(container, key, 'SADD', ...members)).asInteger() ?? 0;
  }

  /** `SREM`: resolves the number removed. */
  async setRemove(container: string, key: ObjectKey, members: CommandArgument[]): Promise<number> {
    return (await this.executeCommand(container, key, 'SREM', ...members)).asInteger() ?? 0;
  }

  /** `SMEMBERS`. */
  async setMembers(container: string, key: ObjectKey): Promise<string[]> {
    return (await this.executeCommand(container, key, 'SMEMBERS')).asArray().map((i) => i.asString() ?? '');
  }

  /** `SISMEMBER`. */
  async setIsMember(container: string, key: ObjectKey, member: CommandArgument): Promise<boolean> {
    return (await this.executeCommand(container, key, 'SISMEMBER', member)).asBoolean() ?? false;
  }

  // ------------------------------------------------------------------------- sorted set

  /** `ZADD` from a member-to-score map; resolves the number of new members. */
  async sortedSetAdd(container: string, key: ObjectKey, members: Record<string, number>): Promise<number> {
    const args: CommandArgument[] = [];
    for (const [member, score] of Object.entries(members)) args.push(score, member);
    return (await this.executeCommand(container, key, 'ZADD', ...args)).asInteger() ?? 0;
  }

  /** `ZINCRBY`: resolves the new score. */
  async sortedSetIncrementBy(container: string, key: ObjectKey, member: string, by: number): Promise<number> {
    return (await this.executeCommand(container, key, 'ZINCRBY', by, member)).asDouble() ?? 0;
  }

  /** `ZSCORE`: the score, or null when the member is absent. */
  async sortedSetScore(container: string, key: ObjectKey, member: string): Promise<number | null> {
    return (await this.executeCommand(container, key, 'ZSCORE', member)).asDouble();
  }

  /** `ZRANGE ... WITHSCORES` (with `REV` when `descending`). */
  async sortedSetRange(container: string, key: ObjectKey, start = 0, stop = -1, descending = false): Promise<SortedSetEntry[]> {
    const args: CommandArgument[] = [start, stop];
    if (descending) args.push('REV');
    args.push('WITHSCORES');
    return toSortedSetEntries(await this.executeCommand(container, key, 'ZRANGE', ...args));
  }

  /** `ZRANK` (or `ZREVRANK`): the rank, or null when the member is absent. */
  async sortedSetRank(container: string, key: ObjectKey, member: string, descending = false): Promise<number | null> {
    return (await this.executeCommand(container, key, descending ? 'ZREVRANK' : 'ZRANK', member)).asInteger();
  }

  // ----------------------------------------------------------------------------- stream

  /** `XADD`: resolves the new entry id. Fields are a map or a flat field, value list. */
  async streamAdd(container: string, key: ObjectKey, fields: Record<string, CommandArgument> | CommandArgument[], id = '*'): Promise<string> {
    const args: CommandArgument[] = [id];
    if (Array.isArray(fields)) args.push(...fields);
    else for (const [field, value] of Object.entries(fields)) args.push(field, value);
    return (await this.executeCommand(container, key, 'XADD', ...args)).asString() ?? '';
  }

  /** `XRANGE`. */
  async streamRange(container: string, key: ObjectKey, start = '-', end = '+', count?: number): Promise<StreamEntry[]> {
    const args: CommandArgument[] = [start, end];
    if (count != null) args.push('COUNT', count);
    return toStreamEntries(await this.executeCommand(container, key, 'XRANGE', ...args));
  }

  /** `XLEN`. */
  async streamLength(container: string, key: ObjectKey): Promise<number> {
    return (await this.executeCommand(container, key, 'XLEN')).asInteger() ?? 0;
  }

  /** `XGROUP CREATE` (with `MKSTREAM` by default). */
  async streamCreateGroup(container: string, key: ObjectKey, group: string, id = '$', mkStream = true): Promise<void> {
    const args: CommandArgument[] = ['CREATE', group, id];
    if (mkStream) args.push('MKSTREAM');
    await this.executeCommand(container, key, 'XGROUP', ...args);
  }

  /** `XREADGROUP`: entries delivered to `consumer` (new entries by default). */
  async streamReadGroup(
    container: string,
    key: ObjectKey,
    group: string,
    consumer: string,
    count = 10,
    id = '>',
  ): Promise<StreamEntry[]> {
    const reply = await this.executeCommand(container, null, 'XREADGROUP', 'GROUP', group, consumer, 'COUNT', count, 'STREAMS', key, id);
    if (reply.isNull) return [];
    const entries: StreamEntry[] = [];
    for (const [, value] of reply.asMap()) entries.push(...toStreamEntries(value));
    return entries;
  }

  /** `XACK`: resolves the number acknowledged. */
  async streamAck(container: string, key: ObjectKey, group: string, ...ids: string[]): Promise<number> {
    return (await this.executeCommand(container, key, 'XACK', group, ...ids)).asInteger() ?? 0;
  }

  // ------------------------------------------------------------------------------- json

  /** `JSON.SET`: store a JSON value (serialized for you) at `path`. */
  async jsonSet(container: string, key: ObjectKey, value: unknown, path = '$'): Promise<boolean> {
    return (await this.executeCommand(container, key, 'JSON.SET', path, JSON.stringify(value))).asString() === 'OK';
  }

  /**
   * `JSON.GET`: the document (no path), or the array of matches for a `$` path. Resolves null when
   * the key does not exist.
   */
  async jsonGet(container: string, key: ObjectKey, path?: string): Promise<unknown> {
    const reply = path ? await this.executeCommand(container, key, 'JSON.GET', path) : await this.executeCommand(container, key, 'JSON.GET');
    const text = reply.asString();
    return text == null ? null : JSON.parse(text);
  }

  // ------------------------------------------------------------------------------ bloom

  /** `BF.RESERVE`. */
  async bloomReserve(container: string, key: ObjectKey, errorRate: number, capacity: number): Promise<void> {
    await this.executeCommand(container, key, 'BF.RESERVE', errorRate, capacity);
  }

  /** `BF.ADD`: true when the item was new. */
  async bloomAdd(container: string, key: ObjectKey, item: CommandArgument): Promise<boolean> {
    return (await this.executeCommand(container, key, 'BF.ADD', item)).asBoolean() ?? false;
  }

  /** `BF.EXISTS`: true when the item may have been added. */
  async bloomExists(container: string, key: ObjectKey, item: CommandArgument): Promise<boolean> {
    return (await this.executeCommand(container, key, 'BF.EXISTS', item)).asBoolean() ?? false;
  }

  // ------------------------------------------------------------------------ time series

  /** `TS.CREATE`. */
  async timeSeriesCreate(container: string, key: ObjectKey, options: TimeSeriesCreateOptions = {}): Promise<void> {
    const args: CommandArgument[] = [];
    if (options.retentionMs != null) args.push('RETENTION', options.retentionMs);
    if (options.labels && Object.keys(options.labels).length > 0) {
      args.push('LABELS');
      for (const [label, value] of Object.entries(options.labels)) args.push(label, value);
    }
    await this.executeCommand(container, key, 'TS.CREATE', ...args);
  }

  /** `TS.ADD`: resolves the sample's timestamp. `timestamp` defaults to the server clock. */
  async timeSeriesAdd(container: string, key: ObjectKey, value: number, timestamp: number | '*' = '*'): Promise<number> {
    return (await this.executeCommand(container, key, 'TS.ADD', timestamp, value)).asInteger() ?? 0;
  }

  /** `TS.RANGE`, optionally aggregated. */
  async timeSeriesRange(
    container: string,
    key: ObjectKey,
    from: number | '-' = '-',
    to: number | '+' = '+',
    options: TimeSeriesRangeOptions = {},
  ): Promise<TimeSeriesSample[]> {
    const args: CommandArgument[] = [from, to];
    if (options.aggregation) args.push('AGGREGATION', options.aggregation, options.bucketMs ?? 1000);
    return (await this.executeCommand(container, key, 'TS.RANGE', ...args)).asArray().map((s) => {
      const parts = s.asArray();
      return { timestamp: parts[0].asInteger() ?? 0, value: parts[1].asDouble() ?? 0 };
    });
  }

  // ---------------------------------------------------------------------------- vectors

  /** `VADD`: add or update an element; true when it was new. */
  async vectorAdd(container: string, key: ObjectKey, element: string, vector: number[], attributes?: unknown): Promise<boolean> {
    const args: CommandArgument[] = ['VALUES', vector.length, ...vector, element];
    if (attributes !== undefined) args.push('SETATTR', JSON.stringify(attributes));
    return (await this.executeCommand(container, key, 'VADD', ...args)).asBoolean() ?? false;
  }

  /** `VSIM`: the most similar elements to a vector or to another element, best first. */
  async vectorSimilar(container: string, key: ObjectKey, query: number[] | string, count = 10): Promise<VectorMatch[]> {
    const args: CommandArgument[] = typeof query === 'string' ? ['ELE', query] : ['VALUES', query.length, ...query];
    args.push('WITHSCORES', 'COUNT', count);
    const reply = await this.executeCommand(container, key, 'VSIM', ...args);
    const matches: VectorMatch[] = [];
    for (const [element, score] of reply.asMap()) matches.push({ element, score: score.asDouble() ?? 0 });
    return matches;
  }

  // ---------------------------------------------------------------------------- scripts

  /**
   * Run a Lua script. The client sends the SHA-1 of the source (`EVALSHA`) and sends the source itself (`EVAL`) only when the
   * node answers `NOSCRIPT`, so a script that runs often is sent once per node. A script reaches only this container.
   * @throws {CommandError} When the script fails or exceeds a limit.
   * @throws {CommandNotAllowedError} Unless the node's setting `Resp.Scripting.AllowOnCommandInterface` is on.
   */
  async eval(container: string, script: string, keys: ObjectKey[] = [], args: CommandArgument[] = [], options: ScriptOptions = {}): Promise<CommandReply> {
    const suffix = options.readOnly ? '_RO' : '';
    const sha1 = await scriptSha1(script).catch(() => null);
    // A browser page on plain HTTP has no SHA-1, so the source is sent every time.
    if (sha1 !== null) {
      try {
        return await this.executeCommand(container, null, `EVALSHA${suffix}`, sha1, keys.length, ...keys, ...args);
      } catch (error) {
        if (!(error instanceof CommandError && error.isNoScript)) throw error;
      }
    }
    return this.executeCommand(container, null, `EVAL${suffix}`, script, keys.length, ...keys, ...args);
  }

  /**
   * `EVALSHA`: run a script that the node already knows; see {@link scriptSha1}.
   * @throws {CommandError} With `isNoScript` when the node does not know it.
   */
  evalSha(container: string, sha1: string, keys: ObjectKey[] = [], args: CommandArgument[] = [], options: ScriptOptions = {}): Promise<CommandReply> {
    return this.executeCommand(container, null, options.readOnly ? 'EVALSHA_RO' : 'EVALSHA', sha1, keys.length, ...keys, ...args);
  }

  /** `FCALL`: call a function of a library, which is loaded over RESP with `FUNCTION LOAD`. */
  fcall(container: string, name: string, keys: ObjectKey[] = [], args: CommandArgument[] = [], options: ScriptOptions = {}): Promise<CommandReply> {
    return this.executeCommand(container, null, options.readOnly ? 'FCALL_RO' : 'FCALL', name, keys.length, ...keys, ...args);
  }

  // ----------------------------------------------------------------------------- search

  /** `FT.SEARCH` (keyless). Returns the raw reply. */
  searchIndex(container: string, index: string, query: string, ...extraArgs: CommandArgument[]): Promise<CommandReply> {
    return this.executeCommand(container, null, 'FT.SEARCH', index, query, ...extraArgs);
  }

  /** `FT.AGGREGATE` (keyless). Returns the raw reply. */
  aggregateIndex(container: string, index: string, query: string, ...extraArgs: CommandArgument[]): Promise<CommandReply> {
    return this.executeCommand(container, null, 'FT.AGGREGATE', index, query, ...extraArgs);
  }

  /** `FT._LIST`: index names. */
  async listIndexes(container: string): Promise<string[]> {
    return (await this.executeCommand(container, null, 'FT._LIST')).asArray().map((i) => i.asString() ?? '');
  }

  /** `FT.INFO`: index details as the raw reply; see {@link searchIndexInfo} for a typed report. */
  indexInfo(container: string, index: string): Promise<CommandReply> {
    return this.executeCommand(container, null, 'FT.INFO', index);
  }

  /**
   * `FT.INFO`: index definition and statistics, typed.
   * @throws {CommandError} When the index does not exist (`SEARCH_INDEX_NOT_FOUND`).
   */
  async searchIndexInfo(container: string, index: string): Promise<SearchIndexInfo> {
    return SearchIndexInfo.fromReply(await this.executeCommand(container, null, 'FT.INFO', index));
  }
}

function pageMembers(value: AnyValueEnvelope): number {
  switch (value.type) {
    case 'Hash':
      return Object.keys(value.fields).length;
    case 'List':
      return value.items.length;
    case 'Set':
      return value.members.length;
    case 'SortedSet':
      return value.entries.length;
    case 'Stream':
      return value.entries.length;
    case 'TimeSeries':
      return value.samples.length;
    case 'VectorSet':
      return value.elements.length;
    default:
      return 0;
  }
}

