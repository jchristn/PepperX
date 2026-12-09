/**
 * Pure helpers for the Query Engine view (M16-05A): building FT.SEARCH and FT.AGGREGATE arguments from
 * the form state, reading the FT.INFO fields the view shows, and splitting highlighted text.
 */

import { infoToObject, tokenizeCommandLine } from './valueTypes.js';
import { formatKey } from './keys.js';

/** Query dialects the pinned Redis supports. */
export const DIALECTS = [1, 2, 3, 4];

/** The scorers FT.SEARCH accepts. */
export const SCORERS = ['TFIDF', 'TFIDF.DOCNORM', 'BM25', 'BM25STD', 'BM25STD.NORM', 'DISMAX', 'DOCSCORE', 'HAMMING'];

/** The reducers GROUPBY accepts, with how many arguments each takes before `AS`. */
export const REDUCERS = {
  COUNT: 0,
  COUNT_DISTINCT: 1,
  COUNT_DISTINCTISH: 1,
  SUM: 1,
  MIN: 1,
  MAX: 1,
  AVG: 1,
  STDDEV: 1,
  QUANTILE: 2,
  TOLIST: 1,
  FIRST_VALUE: 1,
  RANDOM_SAMPLE: 2,
  HLL: 1,
  HLL_SUM: 1,
};

/** Split a field list typed as `a, b @c` into names, each prefixed with `@` when the caller asks. */
export function fieldList(text, { at = false } = {}) {
  return String(text || '')
    .split(/[\s,]+/)
    .map((part) => part.trim())
    .filter(Boolean)
    .map((part) => (at && !part.startsWith('@') ? `@${part}` : part));
}

/** Build FT.SEARCH's options (everything after the index and the query) from the form state. */
export function buildSearchOptions({
  dialect = 2,
  noContent = false,
  verbatim = false,
  noStopWords = false,
  withScores = false,
  inOrder = false,
  highlight = false,
  scorer = '',
  returnFields = '',
  sortBy = '',
  sortDescending = false,
  offset = 0,
  limit = 10,
  extra = [],
} = {}) {
  const options = [];
  if (noContent) options.push('NOCONTENT');
  if (verbatim) options.push('VERBATIM');
  if (noStopWords) options.push('NOSTOPWORDS');
  if (withScores) options.push('WITHSCORES');
  if (inOrder) options.push('INORDER');
  const fields = fieldList(returnFields);
  if (fields.length > 0 && !noContent) options.push('RETURN', fields.length, ...fields);
  if (highlight && !noContent) options.push('HIGHLIGHT');
  if (scorer) options.push('SCORER', scorer);
  if (sortBy) options.push('SORTBY', sortBy, sortDescending ? 'DESC' : 'ASC');
  options.push('LIMIT', Math.max(0, Number(offset) || 0), Math.max(0, Number(limit) || 0));
  options.push(...extra);
  if (dialect) options.push('DIALECT', Number(dialect));
  return options;
}

/**
 * Build FT.AGGREGATE's pipeline from the builder's steps. Each step is one of
 * `{ kind: 'LOAD', fields }`, `{ kind: 'GROUPBY', fields, reducers: [{ name, args, as }] }`,
 * `{ kind: 'APPLY', expression, as }`, `{ kind: 'FILTER', expression }`,
 * `{ kind: 'SORTBY', field, descending, max }`, or `{ kind: 'LIMIT', offset, count }`.
 */
export function buildAggregatePipeline(steps = [], { dialect = 2 } = {}) {
  const pipeline = [];
  for (const step of steps) {
    switch (step.kind) {
      case 'LOAD': {
        const fields = fieldList(step.fields, { at: true });
        if (fields.length) pipeline.push('LOAD', fields.length, ...fields);
        break;
      }
      case 'GROUPBY': {
        const fields = fieldList(step.fields, { at: true });
        pipeline.push('GROUPBY', fields.length, ...fields);
        for (const reducer of step.reducers ?? []) {
          // Every reducer that takes arguments takes a property first; numbers after it stay as typed.
          const args = fieldList(reducer.args).map((arg, index) =>
            index === 0 && !arg.startsWith('@') && !/^-?\d/.test(arg) ? `@${arg}` : arg,
          );
          pipeline.push('REDUCE', reducer.name, args.length, ...args);
          if (reducer.as) pipeline.push('AS', reducer.as);
        }
        break;
      }
      case 'APPLY':
        if (step.expression) pipeline.push('APPLY', step.expression, 'AS', step.as || 'value');
        break;
      case 'FILTER':
        if (step.expression) pipeline.push('FILTER', step.expression);
        break;
      case 'SORTBY': {
        const field = step.field?.startsWith('@') ? step.field : `@${step.field}`;
        if (step.field) {
          pipeline.push('SORTBY', 2, field, step.descending ? 'DESC' : 'ASC');
          if (step.max) pipeline.push('MAX', Number(step.max));
        }
        break;
      }
      case 'LIMIT':
        pipeline.push('LIMIT', Math.max(0, Number(step.offset) || 0), Math.max(0, Number(step.count) || 10));
        break;
      default:
        break;
    }
  }
  if (dialect) pipeline.push('DIALECT', Number(dialect));
  return pipeline;
}

/**
 * FT.CREATE's arguments after the index name, from the create form: `on` (`HASH` or `JSON`), `prefixes`
 * (typed as `doc:, item:`), and `schema` (typed as `title TEXT SORTABLE price NUMERIC`, quoted the way
 * redis-cli quotes). Returns null when the schema has an unterminated quote.
 */
export function buildCreateIndexArgs({ on = 'HASH', prefixes = '', schema = '' } = {}) {
  const fields = tokenizeCommandLine(schema);
  if (fields === null) return null;
  const definition = ['ON', on === 'JSON' ? 'JSON' : 'HASH'];
  const prefixList = fieldList(prefixes);
  if (prefixList.length > 0) definition.push('PREFIX', prefixList.length, ...prefixList);
  definition.push('SCHEMA', ...fields);
  return definition;
}

/**
 * Whether FT.CREATE can work on a container: Redis refuses it outside database 0, so PepperX refuses a
 * container mapped to any other RESP database. A container with no RESP mapping is not a RESP database.
 */
export function canCreateIndexOn(container) {
  const index = container?.RespDatabaseIndex;
  return index === undefined || index === null || Number(index) === 0;
}

/**
 * FT.INFO's value-less field flags. In RESP2 (and the flat JSON form) Redis lists them inline after the
 * keyed options (`type TEXT WEIGHT 1 SORTABLE NOSTEM`); in RESP3 they sit in a `flags` array.
 */
export const FIELD_FLAGS = ['SORTABLE', 'UNF', 'NOSTEM', 'NOINDEX', 'CASESENSITIVE', 'WITHSUFFIXTRIE', 'INDEXEMPTY', 'INDEXMISSING'];

const ATTRIBUTE_NAMES = ['identifier', 'attribute', 'type', 'Identifier', 'Attribute', 'Type'];

/**
 * One FT.INFO attribute as `{ entries, flags }`: its keyed options and its value-less flags, whichever
 * shape it arrives in (a flat RESP2 array with inline flags, or an array or object with a `flags` list).
 */
export function parseIndexAttribute(attribute) {
  const entries = {};
  const flags = [];
  const addFlags = (value) => {
    for (const flag of Array.isArray(value) ? value : [value]) {
      if (flag !== null && flag !== undefined && flag !== '') flags.push(String(flag));
    }
  };
  if (Array.isArray(attribute)) {
    for (let index = 0; index < attribute.length; index += 1) {
      const name = String(attribute[index]);
      if (FIELD_FLAGS.includes(name.toUpperCase())) {
        flags.push(name);
      } else if (name === 'flags') {
        addFlags(attribute[index + 1]);
        index += 1;
      } else {
        entries[name] = attribute[index + 1];
        index += 1;
      }
    }
  } else if (attribute && typeof attribute === 'object') {
    for (const [name, value] of Object.entries(attribute)) {
      if (name === 'flags') addFlags(value);
      else if (FIELD_FLAGS.includes(name.toUpperCase()) && (value === true || value === null || value === name)) flags.push(name);
      else entries[name] = value;
    }
  }
  return { entries, flags };
}

/**
 * The FT.INFO facts the view shows, from either the REST route's JSON or the command reply. Numbers
 * arrive as numbers or strings depending on the source, so they are coerced here.
 */
export function indexSummary(info) {
  const object = infoToObject(info) ?? {};
  const definition = infoToObject(object.index_definition ?? object.IndexDefinition) ?? {};
  const number = (value) => (value === undefined || value === null || value === '' ? null : Number(value));
  const attributes = (object.attributes ?? object.Attributes ?? []).map((attribute) => {
    const { entries, flags } = parseIndexAttribute(attribute);
    return {
      identifier: entries.identifier ?? entries.Identifier ?? entries.attribute ?? '',
      attribute: entries.attribute ?? entries.Attribute ?? entries.identifier ?? '',
      type: entries.type ?? entries.Type ?? '',
      options: [
        ...Object.entries(entries)
          .filter(([name]) => !ATTRIBUTE_NAMES.includes(name))
          .map(([name, value]) => `${name}=${Array.isArray(value) ? value.join(',') : value}`),
        ...flags,
      ],
      flags,
    };
  });
  return {
    name: object.index_name ?? object.IndexName ?? object.Name ?? '',
    keyType: definition.key_type ?? definition.KeyType ?? '',
    prefixes: indexPrefixes(definition, object),
    documents: number(object.num_docs ?? object.NumDocs),
    terms: number(object.num_terms ?? object.NumTerms),
    records: number(object.num_records ?? object.NumRecords),
    failures: number(object.hash_indexing_failures ?? object.HashIndexingFailures),
    indexing: Boolean(Number(object.indexing ?? object.Indexing ?? 0)),
    percentIndexed: number(object.percent_indexed ?? object.PercentIndexed),
    attributes,
  };
}

/**
 * An index's key prefixes for display. Prefixes are keys, so one that is not valid UTF-8 arrives as null
 * in the definition's prefixes with its bytes at the same position in the response's top-level
 * `PrefixesBase64` (M24.6, clarification 4); it is shown in
 * redis-cli's quoted form, and the empty prefix as `""`.
 */
export function indexPrefixes(definition = {}, object = {}) {
  const texts = definition.prefixes ?? definition.Prefixes ?? object.Prefixes ?? null;
  const base64 = object.PrefixesBase64 ?? null;
  const length = Math.max(Array.isArray(texts) ? texts.length : 0, Array.isArray(base64) ? base64.length : 0);
  const result = [];
  for (let index = 0; index < length; index += 1) {
    const text = Array.isArray(texts) ? texts[index] : undefined;
    const bytes = Array.isArray(base64) ? base64[index] : undefined;
    result.push(formatKey(typeof text === 'string' ? text : null, bytes ?? null).text);
  }
  return result;
}

/**
 * Split text the server highlighted (`HIGHLIGHT` wraps matches in `<b>` and `</b>` by default) into
 * `{ text, match }` parts, so the view renders matches as marks without ever injecting HTML.
 */
export function highlightParts(text, open = '<b>', close = '</b>') {
  const parts = [];
  let rest = String(text ?? '');
  while (rest.length > 0) {
    const start = rest.indexOf(open);
    if (start < 0) {
      parts.push({ text: rest, match: false });
      break;
    }
    if (start > 0) parts.push({ text: rest.slice(0, start), match: false });
    const end = rest.indexOf(close, start + open.length);
    if (end < 0) {
      parts.push({ text: rest.slice(start), match: false });
      break;
    }
    parts.push({ text: rest.slice(start + open.length, end), match: true });
    rest = rest.slice(end + close.length);
  }
  return parts;
}
