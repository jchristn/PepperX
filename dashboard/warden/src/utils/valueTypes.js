/**
 * Value types, server modes, and the pure helpers the data-type views share.
 *
 * Everything here is free of React and the network so it can be tested directly: envelope validation
 * by JSON path, the keyspace-notification flag string, geohash decoding for geo sets, and the
 * command-line tokenizer the console uses.
 */

/** Every value type the server reports, in the order the filter and the tiles list them (D3). */
export const VALUE_TYPES = [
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

/** Types whose envelope carries members the server pages with `offset` and `count`. */
export const PAGED_TYPES = new Set(['Hash', 'List', 'Set', 'SortedSet', 'Stream', 'TimeSeries', 'VectorSet']);

/** Redis's eight eviction policies under Redis's names (D15). */
export const EVICTION_POLICIES = [
  'noeviction',
  'allkeys-lru',
  'allkeys-lfu',
  'allkeys-random',
  'volatile-lru',
  'volatile-lfu',
  'volatile-random',
  'volatile-ttl',
];

/** The two server modes (D1). A node that does not report one is an older Durable build. */
export function nodeMode(serverInfo) {
  return serverInfo?.Mode === 'Memory' ? 'Memory' : 'Durable';
}

/**
 * Memory usage severity for a used-to-limit ratio: the Home gauge turns to notice at 50%, warning at
 * 80%, and danger at 95%.
 */
export function memoryLevel(ratio) {
  if (ratio === null || ratio === undefined || !Number.isFinite(ratio)) return 'ok';
  if (ratio >= 0.95) return 'danger';
  if (ratio >= 0.8) return 'warning';
  if (ratio >= 0.5) return 'notice';
  return 'ok';
}

/** Keyspace hit rate, or null when nothing has been looked up yet. */
export function hitRate(hits, misses) {
  const total = Number(hits || 0) + Number(misses || 0);
  return total > 0 ? Number(hits || 0) / total : null;
}

// ------------------------------------------------------------ notifications

/**
 * The keyspace-notification flags (`notify-keyspace-events`) the server accepts, in the order the
 * settings form lists them: the two channels, the classes `A` stands for (`g` to `a`, Redis 8 order),
 * then the classes `A` leaves out.
 */
export const NOTIFY_FLAGS = ['K', 'E', 'g', '$', 'l', 's', 'h', 'z', 'x', 'e', 't', 'd', 'b', 'a', 'n', 'o', 'c', 'm', 'S', 'T', 'I', 'V'];

/** The classes `A` is an alias for. */
const NOTIFY_ALL = ['g', '$', 'l', 's', 'h', 'z', 'x', 'e', 't', 'd', 'b', 'a'];

/** The flags written after the classes, in the order `CONFIG GET notify-keyspace-events` writes them. */
const NOTIFY_TAIL = ['n', 'o', 'c', 'K', 'E', 'm', 'S', 'T', 'I', 'V'];

/** Every character a flag string may contain. */
export const NOTIFY_PATTERN = /^[AKEg$lshzxetdbanocmSTIV]*$/;

/** Parse a flag string into the set of single flags it enables, expanding `A`. Unknown letters are dropped. */
export function parseNotifyFlags(text) {
  const flags = new Set();
  for (const character of String(text || '')) {
    if (character === 'A') NOTIFY_ALL.forEach((flag) => flags.add(flag));
    else if (NOTIFY_FLAGS.includes(character)) flags.add(character);
  }
  return flags;
}

/**
 * Compose the canonical flag string from a set of flags, exactly as the server (and Redis) formats it:
 * the classes, written as `A` when all of them are on, then `n o c K E m S T I V`. Without `K` or `E`
 * nothing is delivered, which the caller reports rather than silently fixing.
 */
export function composeNotifyFlags(flags) {
  const set = flags instanceof Set ? flags : new Set(flags || []);
  const all = NOTIFY_ALL.every((flag) => set.has(flag));
  let text = all ? 'A' : NOTIFY_ALL.filter((flag) => set.has(flag)).join('');
  text += NOTIFY_TAIL.filter((flag) => set.has(flag)).join('');
  return text;
}

/** Whether a flag set will deliver anything: it needs K or E plus at least one event class. */
export function notifyFlagsEffective(flags) {
  const set = flags instanceof Set ? flags : parseNotifyFlags(flags);
  const channel = set.has('K') || set.has('E');
  const events = NOTIFY_FLAGS.some((flag) => flag !== 'K' && flag !== 'E' && set.has(flag));
  return channel && events;
}

// --------------------------------------------------------------------- geo

const GEO_LAT_MIN = -85.05112878;
const GEO_LAT_MAX = 85.05112878;
const GEO_LON_MIN = -180;
const GEO_LON_MAX = 180;
const GEO_STEP = 26;

/**
 * Decode a geo set member's score (a 52-bit interleaved geohash, as `GEOADD` stores it) into the
 * longitude and latitude `GEOPOS` would answer: the center of the cell. Returns null for a score that
 * cannot be a geohash.
 */
export function decodeGeohashScore(score) {
  const value = Number(score);
  if (!Number.isFinite(value) || value < 0 || value >= 2 ** 52 || !Number.isInteger(value)) return null;

  // Split the interleaved bits: even bit positions are latitude, odd ones longitude. BigInt keeps all 52
  // bits exact, which a double's bitwise operators (32-bit) would not.
  let bits = BigInt(value);
  let lat = 0n;
  let lon = 0n;
  for (let index = 0n; index < BigInt(GEO_STEP); index += 1n) {
    lat |= (bits & 1n) << index;
    bits >>= 1n;
    lon |= (bits & 1n) << index;
    bits >>= 1n;
  }

  const scale = 2 ** GEO_STEP;
  const latitudeMin = GEO_LAT_MIN + (Number(lat) / scale) * (GEO_LAT_MAX - GEO_LAT_MIN);
  const latitudeMax = GEO_LAT_MIN + ((Number(lat) + 1) / scale) * (GEO_LAT_MAX - GEO_LAT_MIN);
  const longitudeMin = GEO_LON_MIN + (Number(lon) / scale) * (GEO_LON_MAX - GEO_LON_MIN);
  const longitudeMax = GEO_LON_MIN + ((Number(lon) + 1) / scale) * (GEO_LON_MAX - GEO_LON_MIN);

  const clamp = (number, low, high) => Math.min(Math.max(number, low), high);
  return {
    longitude: clamp((longitudeMin + longitudeMax) / 2, GEO_LON_MIN, GEO_LON_MAX),
    latitude: clamp((latitudeMin + latitudeMax) / 2, GEO_LAT_MIN, GEO_LAT_MAX),
  };
}

/**
 * Whether a sorted set looks like a geo set: Redis stores geo members as sorted-set members whose scores
 * are 52-bit geohashes, so a set where every score is a large whole number below 2^52 almost certainly
 * is one. The viewer uses this only to pick the default presentation; the operator can switch.
 */
export function looksLikeGeo(members) {
  if (!Array.isArray(members) || members.length === 0) return false;
  return members.every((entry) => {
    const score = Number(entry?.Score);
    return Number.isInteger(score) && score >= 2 ** 32 && score < 2 ** 52;
  });
}

// ------------------------------------------------------------------- bytes

/** Whether a string value is a HyperLogLog (Redis stores one as a string starting with `HYLL`). */
export function isHyperLogLog(bytes) {
  return Boolean(bytes && bytes.length >= 4 && bytes[0] === 0x48 && bytes[1] === 0x59 && bytes[2] === 0x4c && bytes[3] === 0x4c);
}

/** Decode bytes as UTF-8, or null when they are not valid UTF-8 (binary data). */
export function utf8OrNull(bytes) {
  try {
    return new TextDecoder('utf-8', { fatal: true }).decode(bytes);
  } catch {
    return null;
  }
}

/** Base64 of a byte array. */
export function bytesToBase64(bytes) {
  let binary = '';
  const chunk = 0x8000;
  for (let index = 0; index < bytes.length; index += chunk) {
    binary += String.fromCharCode(...bytes.subarray(index, index + chunk));
  }
  return btoa(binary);
}

/** Base64 of a JavaScript string's UTF-8 bytes. */
export function textToBase64(text) {
  return bytesToBase64(new TextEncoder().encode(String(text)));
}

/** UTF-8 text of a base64 string, or null when it is not base64 of valid UTF-8. */
export function base64ToText(value) {
  try {
    const binary = atob(String(value));
    const bytes = Uint8Array.from(binary, (character) => character.charCodeAt(0));
    return utf8OrNull(bytes);
  } catch {
    return null;
  }
}

// ---------------------------------------------------------------- envelopes

/** Fields the server computes on read and ignores on write; dropped from a copied envelope. */
const READ_ONLY_FIELDS = ['Count', 'Truncated', 'LastId'];

/** The envelope as it can be sent back to `PUT /object`: the read-only fields removed. */
export function envelopeForWrite(envelope) {
  if (!envelope || typeof envelope !== 'object') return envelope;
  const copy = { ...envelope };
  for (const field of READ_ONLY_FIELDS) delete copy[field];
  return copy;
}

/** A starting envelope for each type the editor can create. */
export function envelopeTemplate(type) {
  switch (type) {
    case 'Hash':
      return { Type: 'Hash', Value: { field: 'value' } };
    case 'List':
      return { Type: 'List', Value: ['first', 'second'] };
    case 'Set':
      return { Type: 'Set', Value: ['member'] };
    case 'SortedSet':
      return { Type: 'SortedSet', Value: [{ Member: 'member', Score: 1 }] };
    case 'Stream':
      return { Type: 'Stream', Value: [{ Id: '1-0', Fields: ['field', 'value'] }] };
    case 'Json':
      return { Type: 'Json', Value: { name: 'value' } };
    case 'TimeSeries':
      return { Type: 'TimeSeries', Labels: {}, Value: [[Date.now(), 1]] };
    case 'VectorSet':
      return { Type: 'VectorSet', Dimensions: 3, Value: [{ Element: 'element', Vector: [0.1, 0.2, 0.3] }] };
    default:
      return { Type: type, Value: null };
  }
}

const STREAM_ID = /^\d+-\d+$/;

function isScore(value) {
  if (typeof value === 'number') return !Number.isNaN(value);
  return value === 'inf' || value === '-inf' || value === '+inf';
}

/**
 * Validate an envelope's text before sending it. Returns a list of `{ path, code, params }` problems,
 * each naming the JSON path (as the server does: `$.Value[0].Score`) and a message code the editor
 * translates under `editor.issue.*`. An empty list means the server will be asked; it still has the
 * final say (sketch payloads, for example, are checked only there).
 */
export function validateEnvelope(text) {
  let parsed;
  try {
    parsed = JSON.parse(text);
  } catch (error) {
    return [{ path: '$', code: 'invalidJson', params: { detail: error.message } }];
  }

  const issues = [];
  const add = (path, code, params = {}) => issues.push({ path, code, params });

  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
    add('$', 'notObject');
    return issues;
  }

  if (typeof parsed.Type !== 'string' || !parsed.Type) {
    add('$.Type', 'typeMissing');
    return issues;
  }
  if (!VALUE_TYPES.includes(parsed.Type) || parsed.Type === 'String') {
    add('$.Type', 'typeUnknown', { type: parsed.Type });
    return issues;
  }

  if (parsed.Encoding !== undefined && parsed.Encoding !== 'Utf8' && parsed.Encoding !== 'Base64') {
    add('$.Encoding', 'encoding');
  }

  if (!Object.prototype.hasOwnProperty.call(parsed, 'Value')) {
    add('$.Value', 'valueMissing');
    return issues;
  }

  const { Value: value } = parsed;
  switch (parsed.Type) {
    case 'Hash':
      if (!value || typeof value !== 'object' || Array.isArray(value)) add('$.Value', 'hashObject');
      else {
        for (const [field, fieldValue] of Object.entries(value)) {
          if (typeof fieldValue !== 'string') add(`$.Value.${field}`, 'string');
        }
      }
      break;
    case 'List':
    case 'Set':
      if (!Array.isArray(value)) add('$.Value', 'array');
      else value.forEach((entry, index) => typeof entry !== 'string' && add(`$.Value[${index}]`, 'string'));
      break;
    case 'SortedSet':
      if (!Array.isArray(value)) add('$.Value', 'array');
      else {
        value.forEach((entry, index) => {
          if (!entry || typeof entry !== 'object') return add(`$.Value[${index}]`, 'memberObject');
          if (typeof entry.Member !== 'string') add(`$.Value[${index}].Member`, 'string');
          if (entry.Score === undefined) add(`$.Value[${index}].Score`, 'scoreMissing');
          else if (!isScore(entry.Score)) add(`$.Value[${index}].Score`, 'score');
          return undefined;
        });
      }
      break;
    case 'Stream':
      if (!Array.isArray(value)) add('$.Value', 'array');
      else {
        value.forEach((entry, index) => {
          if (!entry || typeof entry !== 'object') return add(`$.Value[${index}]`, 'memberObject');
          if (typeof entry.Id !== 'string' || !STREAM_ID.test(entry.Id)) add(`$.Value[${index}].Id`, 'streamId');
          if (!Array.isArray(entry.Fields) || entry.Fields.length % 2 !== 0 || entry.Fields.some((part) => typeof part !== 'string')) {
            add(`$.Value[${index}].Fields`, 'streamFields');
          }
          return undefined;
        });
      }
      break;
    case 'TimeSeries':
      if (!Array.isArray(value)) add('$.Value', 'array');
      else {
        value.forEach((sample, index) => {
          if (!Array.isArray(sample) || sample.length !== 2 || !Number.isInteger(sample[0]) || sample[0] < 0 || typeof sample[1] !== 'number') {
            add(`$.Value[${index}]`, 'sample');
          }
        });
      }
      break;
    case 'VectorSet':
      if (!Array.isArray(value)) add('$.Value', 'array');
      else {
        value.forEach((entry, index) => {
          if (!entry || typeof entry !== 'object') return add(`$.Value[${index}]`, 'memberObject');
          if (typeof entry.Element !== 'string') add(`$.Value[${index}].Element`, 'string');
          if (!Array.isArray(entry.Vector) || entry.Vector.length === 0 || entry.Vector.some((part) => typeof part !== 'number')) {
            add(`$.Value[${index}].Vector`, 'vector');
          } else if (Number.isInteger(parsed.Dimensions) && entry.Vector.length !== parsed.Dimensions) {
            add(`$.Value[${index}].Vector`, 'dimensions', { expected: parsed.Dimensions, actual: entry.Vector.length });
          }
          return undefined;
        });
      }
      break;
    case 'Json':
      break;
    default:
      // Sketches carry a base64 payload; its layout is checked by the server.
      if (typeof value !== 'string') add('$.Value', 'base64');
      break;
  }

  return issues;
}

/** The JSON path the server names in an InvalidValueEnvelope message (`... (at $.Value[0].Score)`). */
export function serverIssuePath(message) {
  const match = /\(at (\$[^)]*)\)\s*$/.exec(String(message || ''));
  return match ? match[1] : null;
}

// ---------------------------------------------------------------- commands

/**
 * Split a console line into words the way redis-cli does: whitespace separates, single and double
 * quotes group, and backslash escapes work inside double quotes. Returns null for an unterminated quote.
 */
export function tokenizeCommandLine(line) {
  const tokens = [];
  let current = '';
  let inToken = false;
  let quote = null;

  const text = String(line || '');
  for (let index = 0; index < text.length; index += 1) {
    const character = text[index];
    if (quote) {
      if (character === '\\' && quote === '"' && index + 1 < text.length) {
        const next = text[index + 1];
        current += next === 'n' ? '\n' : next === 't' ? '\t' : next;
        index += 1;
      } else if (character === quote) {
        quote = null;
      } else {
        current += character;
      }
    } else if (character === '"' || character === "'") {
      quote = character;
      inToken = true;
    } else if (/\s/.test(character)) {
      if (inToken) tokens.push(current);
      current = '';
      inToken = false;
    } else {
      current += character;
      inToken = true;
    }
  }
  if (quote) return null;
  if (inToken) tokens.push(current);
  return tokens;
}

/** The kind of a typed command reply, for rendering: null, string, number, boolean, array, map, or error. */
export function replyKind(reply) {
  if (reply === null || reply === undefined) return 'null';
  if (typeof reply === 'string') return 'string';
  if (typeof reply === 'number') return 'number';
  if (typeof reply === 'boolean') return 'boolean';
  if (Array.isArray(reply)) return 'array';
  if (typeof reply === 'object' && typeof reply.Error === 'string' && Object.keys(reply).length === 1) return 'error';
  return 'map';
}

/** Turn an FT.SEARCH reply (RESP3 map or RESP2 array) into `{ total, results: [{ id, score, fields }] }`. */
export function parseSearchReply(reply, { withScores = false } = {}) {
  if (reply && !Array.isArray(reply) && typeof reply === 'object') {
    const results = (reply.results ?? []).map((entry) => ({
      id: entry.id,
      score: entry.score ?? null,
      fields: entry.extra_attributes ?? entry.values ?? null,
    }));
    return { total: Number(reply.total_results ?? results.length), results };
  }
  if (!Array.isArray(reply) || reply.length === 0) return { total: 0, results: [] };

  const total = Number(reply[0]);
  const results = [];
  let index = 1;
  while (index < reply.length) {
    const id = reply[index];
    index += 1;
    let score = null;
    if (withScores) {
      score = Number(reply[index]);
      index += 1;
    }
    let fields = null;
    if (Array.isArray(reply[index])) {
      fields = {};
      const pairs = reply[index];
      for (let pair = 0; pair + 1 < pairs.length; pair += 2) fields[pairs[pair]] = pairs[pair + 1];
      index += 1;
    }
    results.push({ id, score, fields });
  }
  return { total, results };
}

/** Turn an FT.AGGREGATE reply (RESP3 or RESP2) into `{ total, rows: [ {field: value} ] }`. */
export function parseAggregateReply(reply) {
  if (reply && !Array.isArray(reply) && typeof reply === 'object') {
    const rows = (reply.results ?? []).map((entry) => entry.extra_attributes ?? entry);
    return { total: Number(reply.total_results ?? rows.length), rows };
  }
  if (!Array.isArray(reply) || reply.length === 0) return { total: 0, rows: [] };
  const rows = reply.slice(1).map((pairs) => {
    const row = {};
    if (Array.isArray(pairs)) for (let pair = 0; pair + 1 < pairs.length; pair += 2) row[pairs[pair]] = pairs[pair + 1];
    return row;
  });
  return { total: Number(reply[0]), rows };
}

/** Turn an FT.INFO reply (a map, or a flat RESP2 array of name/value pairs) into a plain object. */
export function infoToObject(info) {
  if (!info) return null;
  if (!Array.isArray(info)) return info;
  const object = {};
  for (let index = 0; index + 1 < info.length; index += 2) object[String(info[index])] = info[index + 1];
  return object;
}

/** Split a stream id into its millisecond timestamp and sequence; null when it is not an id. */
export function parseStreamId(id) {
  const match = /^(\d+)-(\d+)$/.exec(String(id || ''));
  if (!match) return null;
  return { milliseconds: Number(match[1]), sequence: Number(match[2]) };
}
