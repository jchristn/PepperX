# PepperX Search (Query Engine)

PepperX 0.5.0 (alpha) includes the Redis Query Engine: the `FT.*` commands that index hashes and JSON
documents and search them by text, tag, number, location, shape, and vector. The commands, their
arguments, their errors, and their replies follow Redis 8.12.1, and the parity suites compare
PepperX's replies with a live Redis 8.12.1 in RESP2 and RESP3.

This document covers how indexes work in PepperX, in both modes, and where PepperX differs from
Redis. It does not repeat the Redis reference for every option. For the commands and their full
syntax, the Redis documentation for 8.12 applies.

Related documents: [`DATA_TYPES.md`](DATA_TYPES.md) (the hash and JSON values being indexed, and
the command interface), [`RESP_API.md`](RESP_API.md), [`REST_API.md`](REST_API.md), and
[`MEMORY_MODE.md`](MEMORY_MODE.md).

---

## Contents

- [Overview](#overview)
- [Commands](#commands)
- [Creating an index](#creating-an-index)
- [Field types](#field-types)
- [When the index is updated](#when-the-index-is-updated)
- [Querying](#querying)
- [Scoring](#scoring)
- [Aggregation and cursors](#aggregation-and-cursors)
- [Vector search](#vector-search)
- [Aliases, dictionaries, synonyms, and spell checking](#aliases-dictionaries-synonyms-and-spell-checking)
- [Configuration (`FT.CONFIG`)](#configuration-ftconfig)
- [Using search from REST, WebSockets, and MCP](#using-search-from-rest-websockets-and-mcp)
- [Consistency across Durable controllers](#consistency-across-durable-controllers)
- [Snapshots, clones, and restores](#snapshots-clones-and-restores)
- [Events and keyspace notifications](#events-and-keyspace-notifications)
- [Telemetry](#telemetry)
- [Limits](#limits)
- [Measured performance](#measured-performance)
- [Differences from Redis](#differences-from-redis)

---

## Overview

- An index belongs to one container. Over RESP, the container is the one the connection's
  database maps to (see [`RESP_API.md`](RESP_API.md)). Over REST, WebSockets, and MCP it is the
  container in the request.
- An index covers either hashes (`ON HASH`, the default) or JSON documents (`ON JSON`) whose keys
  start with one of its prefixes. Keys of other types are ignored.
- Search indexes are not keys. They have no envelope, no expiry, and do not appear in `KEYS`,
  `SCAN`, `DBSIZE`, or object listings.
- Both modes run the same query parser, scorers, and aggregation pipeline. They differ in where the
  index lives and how it is kept current; see [When the index is updated](#when-the-index-is-updated).
- Index definitions, aliases, synonyms, and dictionaries are stored in PostgreSQL in Durable mode,
  so they survive a restart and every controller sees them. In Memory mode they live in the process and
  are lost when it stops, like the data.

---

## Commands

| Command | Notes |
|---|---|
| `FT.CREATE` | `ON HASH\|JSON`, `PREFIX`, `FILTER`, `LANGUAGE`, `LANGUAGE_FIELD`, `SCORE`, `SCORE_FIELD`, `PAYLOAD_FIELD`, `MAXTEXTFIELDS`, `NOOFFSETS`, `NOHL`, `NOFIELDS`, `NOFREQS`, `STOPWORDS`, `SKIPINITIALSCAN`, `INDEXALL`, then `SCHEMA` |
| `FT.ALTER` | `FT.ALTER <index> [SKIPINITIALSCAN] SCHEMA ADD <field> <type> ...` |
| `FT.DROPINDEX` | `[DD]` also deletes the indexed documents |
| `FT.INFO`, `FT._LIST` | Index details and the container's index names |
| `FT.SEARCH`, `FT.AGGREGATE`, `FT.HYBRID` | Queries; see [Querying](#querying) and [Aggregation](#aggregation-and-cursors) |
| `FT.CURSOR READ\|DEL\|GC` | Aggregation cursors |
| `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.PROFILE` | Query plans and profiles |
| `FT.ALIASADD`, `FT.ALIASUPDATE`, `FT.ALIASDEL`, `FT.ALIASLIST` | Aliases |
| `FT.TAGVALS` | Distinct values of a tag field |
| `FT.SPELLCHECK` | With `DISTANCE`, `TERMS INCLUDE\|EXCLUDE`, `DIALECT` |
| `FT.DICTADD`, `FT.DICTDEL`, `FT.DICTDUMP` | Custom dictionaries for spell checking |
| `FT.SYNUPDATE`, `FT.SYNDUMP` | Synonym groups |
| `FT.CONFIG GET\|SET\|HELP` | Query Engine settings; see [Configuration](#configuration-ftconfig) |

Refused:

- `FT.SUGADD`, `FT.SUGGET`, `FT.SUGDEL`, `FT.SUGLEN` parse with Redis's arity and then reply
  `ERR the FT.SUG* suggestion dictionaries are not supported`.
- `FT.SYNADD` replies `No longer supported, use FT.SYNUPDATE`, as Redis does.
- In Durable mode the commands that change indexes, aliases, dictionaries, or settings (`FT.CREATE`, `FT.DROPINDEX`, `FT.ALTER`,
  `FT.ALIASADD`, `FT.ALIASUPDATE`, `FT.ALIASDEL`, `FT.SYNUPDATE`, `FT.DICTADD`, `FT.DICTDEL`, `FT.CONFIG SET`) are refused in a
  script or `MULTI`, where Redis runs them; nothing of them is done. Send them on their own. See [RESP_API.md](RESP_API.md).
- The legacy commands Redis 8.12.1 no longer ships (`FT.ADD`, `FT.DEL`, `FT.GET`, `FT.MGET`,
  `FT.DROP`) reply `ERR unknown command`.

---

## Creating an index

An index on hashes whose keys start with `user:`:

```
127.0.0.1:6379> HSET user:1 name "Ada Lovelace" city London age 36 skills "math,poetry"
(integer) 4
127.0.0.1:6379> HSET user:2 name "Grace Hopper" city Arlington age 85 skills "navy,compilers"
(integer) 4
127.0.0.1:6379> FT.CREATE users ON HASH PREFIX 1 user: SCHEMA name TEXT SORTABLE city TAG age NUMERIC SORTABLE skills TAG SEPARATOR ,
OK
127.0.0.1:6379> FT.SEARCH users "@city:{London}" RETURN 1 name
1) (integer) 1
2) "user:1"
3) 1) "name"
   2) "Ada Lovelace"
```

An index on JSON documents, with JSONPath field names and `AS` aliases:

```
127.0.0.1:6379> JSON.SET book:1 $ '{"title":"Dune","year":1965,"tags":["scifi","classic"]}'
OK
127.0.0.1:6379> FT.CREATE books ON JSON PREFIX 1 book: SCHEMA $.title AS title TEXT $.year AS year NUMERIC $.tags[*] AS tags TAG
OK
127.0.0.1:6379> FT.SEARCH books "@tags:{scifi} @year:[1960 1970]" RETURN 1 title
1) (integer) 1
2) "book:1"
3) 1) "title"
   2) "Dune"
```

Common index options:

| Option | Behavior |
|---|---|
| `PREFIX <n> <p>...` | Keys that start with any prefix are indexed. With no `PREFIX`, every hash (or JSON) key in the container is. |
| `FILTER <expression>` | An aggregation expression evaluated per document; documents for which it is false are not indexed. |
| `LANGUAGE <name>` | Stemming language for text fields; default `english`. `LANGUAGE_FIELD` names a per-document language field. |
| `SCORE <0..1>` | Default document score, used by `DOCSCORE` and the BM25 and TF-IDF scorers. `SCORE_FIELD` names a per-document score field. |
| `STOPWORDS <n> <word>...` | Replaces the default English stop-word list; `STOPWORDS 0` disables stop words. |
| `SKIPINITIALSCAN` | Do not index keys that already exist when the index is created. See [the caveat](#differences-from-redis) for Durable mode. |
| `NOOFFSETS`, `NOHL`, `NOFIELDS`, `NOFREQS` | Store less per term, as in Redis (no exact phrases, no highlighting, no per-field filtering, no frequencies). |

Errors use Redis 8.12.1's text, including its error codes, for example
`SEARCH_INDEX_EXISTS Index already exists` and `SEARCH_INDEX_NOT_FOUND Index not found: users`.

### Indexes and RESP databases

`FT.CREATE` refuses to create an index in a container mapped to a RESP database other than 0, with
Redis's error `Cannot create index on db != 0`. Over RESP, run `SELECT 0` (or stay on the default
database) before creating indexes. Over REST, WebSockets, and MCP, an index can be created in any
container that has no RESP database index or has index 0.

---

## Field types

| Type | Options | Notes |
|---|---|---|
| `TEXT` | `WEIGHT`, `NOSTEM`, `PHONETIC dm:en\|dm:fr\|dm:pt\|dm:es`, `WITHSUFFIXTRIE`, `INDEXEMPTY`, `INDEXMISSING`, `SORTABLE [UNF]`, `NOINDEX` | Tokenized, stop words removed, stemmed with the Snowball stemmer for the index language; phonetic matching uses Double Metaphone |
| `TAG` | `SEPARATOR <c>` (default `,`), `CASESENSITIVE`, `WITHSUFFIXTRIE`, `INDEXEMPTY`, `INDEXMISSING`, `SORTABLE` | Exact-match values; JSON arrays (`$.tags[*]`) give one tag per element |
| `NUMERIC` | `INDEXMISSING`, `SORTABLE`, `NOINDEX` | Ranges with `@field:[min max]`, `(` for exclusive bounds, `-inf`/`+inf` |
| `GEO` | `INDEXMISSING`, `SORTABLE` | `"longitude,latitude"` in a hash field; queried with `@field:[lon lat radius unit]` or `GEOFILTER` |
| `GEOSHAPE` | `FLAT` or `SPHERICAL`, `INDEXMISSING` | WKT `POINT` and `POLYGON`; queried with `WITHIN`, `CONTAINS`, `INTERSECTS`, `DISJOINT`. Computed on a plane; see [differences](#differences-from-redis) |
| `VECTOR` | `FLAT`, `HNSW`, or `SVS-VAMANA` with their attribute count and `TYPE`, `DIM`, `DISTANCE_METRIC` | See [Vector search](#vector-search) |

Stemming languages: Arabic, Armenian, Basque, Catalan, Danish, Dutch, English, Finnish, French,
German, Greek, Hindi, Hungarian, Indonesian, Irish, Italian, Lithuanian, Malay (with the Indonesian
stemmer), Nepali, Norwegian, Portuguese, Romanian, Russian, Serbian, Spanish, Swedish, Tagalog,
Tamil, Turkish, and Yiddish. `chinese` is accepted, but Chinese word segmentation is not ported.

---

## When the index is updated

A write that changes an indexed key updates the index in the same atomic step as the write. This
holds for every path that changes a key: RESP commands, `/command` and `/transaction`, envelope
writes over REST, S3, WebSockets, and MCP, `RESTORE`, `RENAME`, `DEL`, a type change (a hash
replaced by a string drops out of the index), key expiry, hash field expiry, and, in Memory mode,
eviction. A search issued after the write returns, on any protocol, sees it.

**Memory mode.** Each container holds its indexes in process memory. The indexer runs under the
key's lock stripe whenever an entry is committed, changed, given a new expiry, or removed. Index
bytes are charged to the memory accountant, so they count against `Storage.Memory.MaxMemoryBytes`
(see [`MEMORY_MODE.md`](MEMORY_MODE.md)).

**Durable mode.** Index definitions, aliases, synonyms, and dictionaries are rows in PostgreSQL.
The index data itself is held in memory on each controller; it is not stored in PostgreSQL tables. A
trigger on the `extents` table writes a row to a change log (`search_changes`) when the writing
transaction commits, for each hash or JSON key it changed in a container that has an index. Before
every search, a controller reads the change log rows that were not visible in its last read and applies
them to its in-memory index. So the change becomes visible with the write's commit, and a search on any controller
sees every committed write. The first use of an index on a controller, a controller whose last catch-up is
older than the change-log retention (one hour), and any catalog change (`FT.CREATE`, `FT.ALTER`,
`FT.DROPINDEX`, alias, synonym, or dictionary changes, which bump a per-container catalog version)
make the controller load the index whole from the data. A controller applies each change once, whatever other
transactions are open on the PostgreSQL server. Documents with equal scores come in the order the controller
applied them, so two controllers can order the documents of transactions that overlapped differently.

**Writes that are open while `FT.CREATE` runs.** A transaction that wrote a key before `FT.CREATE`
and commits after it is logged as any other: the trigger looks for an index when the transaction
commits. A committing writer that finds no index takes a lock that `FT.CREATE` holds until it
commits, and looks again. So `FT.CREATE` waits only for writers of its own container that are
committing at that moment, not for open transactions, and every controller finds such a write at its
next search after the commit.

**Existing keys.** `FT.CREATE` and `FT.ALTER` index the keys that already exist under the
prefixes. Up to 10,000 keys are indexed before the command returns. Above that, indexing continues
in the background and `FT.INFO` reports `indexing` as `1` and `percent_indexed` below `1` until it
finishes, as Redis does. Writes made during the scan are indexed normally.

**Flushes.** `FLUSHDB` and `FLUSHALL` drop the container's indexes and aliases along with its keys,
as Redis does. Inside `MULTI`, they are
dropped when `EXEC` commits, or at once when an `FT.*` command follows in the same `EXEC`. Like every change by an `FT.*` command, the drop
then stays, also if the `EXEC` is undone afterwards (a lost connection or an error of the server). The same goes for scripts.

---

## Querying

```
FT.SEARCH <index> <query> [NOCONTENT] [VERBATIM] [NOSTOPWORDS] [WITHSCORES] [WITHPAYLOADS]
  [WITHSORTKEYS] [FILTER ...] [GEOFILTER ...] [INKEYS ...] [INFIELDS ...] [RETURN ...]
  [SUMMARIZE ...] [HIGHLIGHT ...] [SLOP n] [INORDER] [LANGUAGE l] [EXPANDER e] [SCORER s]
  [EXPLAINSCORE] [PAYLOAD p] [SORTBY f [ASC|DESC] [WITHCOUNT]] [LIMIT offset count]
  [TIMEOUT ms] [PARAMS n name value ...] [DIALECT d]
```

The query parser is a port of RediSearch 8.12.1's grammars, and `FT.EXPLAIN` output matches Redis
byte for byte on the captured test set.

| Dialect | Behavior |
|---|---|
| 1 (default) | The original grammar. A query is cut at the first NUL byte. Parameters (`$name`) are not available. |
| 2 | The newer grammar: `PARAMS` substitution, vector query syntax, and the operator precedence Redis 2.4 introduced. |
| 3 | Dialect 2 parsing; JSON values in replies (`RETURN $.path` and the whole document as `$`) are JSON arrays of every match, not the first match. |
| 4 | Accepted, and behaves as Redis 8.12.1 does for dialect 4. |

The default dialect is `1` and is changed with `FT.CONFIG SET DEFAULT_DIALECT 2`. A query can set
its own with `DIALECT`.

Query syntax, briefly (the Redis query syntax reference has the full grammar):

| Syntax | Meaning |
|---|---|
| `hello world` | Both terms (intersection) |
| `hello \| world` | Either term |
| `-hello` | Not |
| `"hello world"` | Exact phrase |
| `hel*`, `*llo`, `*ell*` | Prefix, suffix, and infix (suffix and infix need `WITHSUFFIXTRIE` on large indexes, as in Redis) |
| `%helo%` | Fuzzy match, Levenshtein distance 1 (`%%`, `%%%` for 2 and 3) |
| `@title:dune` | Field-scoped term |
| `@city:{London \| Paris}` | Tag match |
| `@category:{cold\-chain}`, `@city:{New\ York}` | Tag match with punctuation or spaces: escape them with a backslash. Tags are split only on the field's separator, never on punctuation, so the stored tag is `cold-chain`; the backslash only tells the query parser that the hyphen belongs to the tag. Matching ignores case unless the field is `CASESENSITIVE`. `@category:{cold\-*}` and `@category:{*\-chain}` are prefix and suffix tag matches. In dialect 2, `@category:{"cold-chain"}` and `PARAMS` values need no escaping |
| `@age:[30 40]`, `@age:[(30 +inf]` | Numeric range |
| `@loc:[-0.12 51.5 10 km]` | Geo radius |
| `@shape:[WITHIN $poly]` | Geometry relation (dialect 2 and later, with `PARAMS`) |
| `ismissing(@f)`, `@f:""` | Missing and empty values, with `INDEXMISSING` and `INDEXEMPTY` |
| `~term`, `=>{$weight: 2}` | Optional terms and attributes |

`HIGHLIGHT` and `SUMMARIZE` format text fields as Redis does. `SORTBY` uses `SORTABLE` fields; `LIMIT`
defaults to `0 10`.

---

## Scoring

The default scorer is `BM25STD`, as in Redis 8. `SCORER` selects another per query, and
`FT.CONFIG SET DEFAULT_SCORER` changes the default.

Available scorers: `BM25STD`, `BM25STD.TANH`, `BM25STD.NORM`, `BM25`, `TFIDF`, `TFIDF.DOCNORM`,
`DISMAX`, `DOCSCORE`, and `HAMMING`. `EXPLAINSCORE` (with `WITHSCORES`) returns the score
explanation tree in Redis's wording.

The parity suites require result order to match Redis exactly and scores to match to six
significant digits.

---

## Aggregation and cursors

```
FT.AGGREGATE <index> <query> [VERBATIM] [LOAD n field ... | LOAD *] [TIMEOUT ms]
  [GROUPBY n @field ... REDUCE fn nargs arg ... [AS name] ...]
  [SORTBY n @field [ASC|DESC] ... [MAX m]] [APPLY expression AS name]
  [LIMIT offset count] [FILTER expression] [WITHCURSOR [COUNT c] [MAXIDLE ms]]
  [PARAMS n ...] [SCORER s] [ADDSCORES] [DIALECT d]
```

Steps run in the order given, as in Redis. An example over the `users` index above:

```
127.0.0.1:6379> FT.AGGREGATE users "*" GROUPBY 1 @city REDUCE COUNT 0 AS n REDUCE AVG 1 @age AS avg_age SORTBY 2 @n DESC
1) (integer) 2
2) 1) "city"
   2) "London"
   3) "n"
   4) "1"
   5) "avg_age"
   6) "36"
...
```

Reducers: `COUNT`, `COUNT_DISTINCT`, `COUNT_DISTINCTISH`, `SUM`, `MIN`, `MAX`, `AVG`, `STDDEV`,
`QUANTILE`, `TOLIST`, `FIRST_VALUE`, `RANDOM_SAMPLE`, `HLL`, `HLL_SUM`, and `COLLECT`.

`APPLY` and `FILTER` expressions support arithmetic, comparison, and logical operators, and the
functions `log`, `abs`, `ceil`, `floor`, `sqrt`, `exp`, `lower`, `upper`, `strlen`, `substr`,
`format`, `split`, `startswith`, `contains`, `to_number`, `to_str`, `exists`, `case`,
`matched_terms`, `geodistance`, `timefmt`, `parsetime`, `hour`, `minute`, `day`, `month`,
`monthofyear`, `year`, `dayofmonth`, `dayofweek`, and `dayofyear`.

**Cursors.** `WITHCURSOR` returns the first batch and a cursor id; `FT.CURSOR READ <index> <id>
[COUNT n]` reads the next batch and `FT.CURSOR DEL <index> <id>` releases it. A cursor idle longer
than `MAXIDLE` (default and upper bound `CURSOR_MAX_IDLE`, 300,000 ms) is discarded. At most
`INDEX_CURSOR_LIMIT` (128) cursors are open per index. Cursors are held in the memory of the controller
that opened them; in Durable mode, read a cursor on the same controller (over RESP, the same connection's
controller).

---

## Vector search

A vector field is declared with an algorithm, the number of attribute arguments that follow, and
the attributes:

```
FT.CREATE items ON HASH PREFIX 1 item: SCHEMA title TEXT embedding VECTOR HNSW 6 TYPE FLOAT32 DIM 4 DISTANCE_METRIC COSINE
```

- `TYPE`: `FLOAT32`, `FLOAT64`, `FLOAT16`, `BFLOAT16`, `INT8`, or `UINT8`.
- `DISTANCE_METRIC`: `L2`, `IP`, or `COSINE`.
- `FLAT` also takes `INITIAL_CAP` and `BLOCK_SIZE`; `HNSW` takes `M`, `EF_CONSTRUCTION`,
  `EF_RUNTIME`, and `EPSILON`; `SVS-VAMANA` takes its Redis 8.12.1 attributes. They are validated
  with Redis's errors and reported by `FT.INFO`.
- In a hash, a vector is a little-endian binary blob of `DIM` elements of `TYPE`. In a JSON
  document, it is an array of `DIM` numbers.

Queries use dialect 2 or later:

```python
import struct
import redis

r = redis.Redis(port=6379)
vec = struct.pack("<4f", 0.1, 0.2, 0.3, 0.4)
r.hset("item:1", mapping={"title": "first", "embedding": vec})

# K nearest neighbors, optionally after a filter (hybrid query)
r.execute_command("FT.SEARCH", "items", "(@title:first)=>[KNN 3 @embedding $v AS dist]",
                  "PARAMS", "2", "v", vec, "SORTBY", "dist", "DIALECT", "2")

# Every vector within a radius
r.execute_command("FT.SEARCH", "items", "@embedding:[VECTOR_RANGE 0.2 $v]=>{$YIELD_DISTANCE_AS: dist}",
                  "PARAMS", "2", "v", vec, "SORTBY", "dist", "DIALECT", "2")
```

KNN and range queries in PepperX compute exact distances over every indexed vector in the index,
whatever the declared algorithm, so results are exact and deterministic. `HNSW` and `SVS-VAMANA`
parameters are accepted for compatibility and do not change results. For approximate
nearest-neighbor search over large sets, use the vector set type (`VADD`, `VSIM`; see
[`DATA_TYPES.md`](DATA_TYPES.md)), which uses an HNSW graph.

`FT.HYBRID` (Redis 8's combined text and vector command) is parsed and runs, on a best-effort
basis; see [differences](#differences-from-redis).

---

## Aliases, dictionaries, synonyms, and spell checking

- **Aliases** (`FT.ALIASADD`, `FT.ALIASUPDATE`, `FT.ALIASDEL`, `FT.ALIASLIST`) give an index a second
  name that every command accepts. They are per container.
- **Dictionaries** (`FT.DICTADD`, `FT.DICTDEL`, `FT.DICTDUMP`) are per container and used by
  `FT.SPELLCHECK ... TERMS INCLUDE|EXCLUDE <dict>`.
- **Synonyms**: `FT.SYNUPDATE <index> <group> [SKIPINITIALSCAN] <term> ...` adds terms to a group;
  a query for any term matches the others. `FT.SYNDUMP` lists them.
- **Spell checking**: `FT.SPELLCHECK <index> <query> [DISTANCE 1..4] [TERMS ...] [DIALECT d]`
  suggests terms from the index and the included dictionaries.
- `FT.TAGVALS <index> <field>` returns the distinct values of a tag field.

---

## Configuration (`FT.CONFIG`)

`FT.CONFIG GET <pattern>`, `FT.CONFIG SET <option> <value>`, and `FT.CONFIG HELP <pattern>` work on
the option list of Redis 8.12.1. Options that change PepperX's behavior:

| Option | Default | Effect |
|---|---|---|
| `DEFAULT_DIALECT` | `1` | Dialect for queries that give none |
| `DEFAULT_SCORER` | `BM25STD` | Scorer for queries that give none |
| `MINPREFIX` | `2` | Shortest prefix allowed in `prefix*` |
| `MAXEXPANSIONS` | `200` | Most terms a prefix, suffix, or fuzzy term expands to |
| `MAXSEARCHRESULTS` | `1000000` | Largest `FT.SEARCH` `LIMIT` |
| `MAXAGGREGATERESULTS` | `unlimited` | Largest `FT.AGGREGATE` `LIMIT` |
| `CURSOR_MAX_IDLE` | `300000` | Longest cursor idle time, ms |
| `INDEX_CURSOR_LIMIT` | `128` | Open cursors per index |
| `MULTI_TEXT_SLOP` | `100` | Position gap between elements of a multi-value text field |
| `BM25STD_TANH_FACTOR` | `4` | Stretch factor for `BM25STD.TANH` |

The other options are accepted and reported with Redis's defaults so that clients and tools that
read them work; they have no effect. Options Redis marks as not modifiable at runtime reply
`Not modifiable at runtime`.

`FT.CONFIG` values are held in the process. They are not persisted, they reset on restart, and in
Durable mode each controller has its own values; set them on every controller.

---

## Using search from REST, WebSockets, and MCP

`FT.*` commands are keyless on the command interface (see
[`DATA_TYPES.md`](DATA_TYPES.md#the-command-interface)): send them without `key`, with the index
name and everything else in `Arguments`. Every key they touch is in the URL's container. Sending a
key with an `FT.*` command is a `400`.

```bash
# Create an index on hashes under user:
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/app/command' \
  -H 'Content-Type: application/json' \
  -d '{"Command":"FT.CREATE","Arguments":["users","ON","HASH","PREFIX",1,"user:","SCHEMA","name","TEXT","city","TAG","age","NUMERIC","SORTABLE"]}'
# 200 {"Reply":"OK"}

# Search
curl -X POST 'http://127.0.0.1:8000/v1.0/containers/app/command' \
  -H 'Content-Type: application/json' \
  -d '{"Command":"FT.SEARCH","Arguments":["users","@age:[30 40]","RETURN",1,"name"]}'
```

Replies use the RESP3 shapes, mapped to JSON as described in
[`DATA_TYPES.md`](DATA_TYPES.md#reply-mapping), so an `FT.SEARCH` reply is an object with
`total_results`, `results` (each with `id`, `extra_attributes`, and so on), and the other RESP3
fields. A Redis error is `400 CommandError` with the Redis text.

For binary arguments such as vector blobs, set `"ArgumentEncoding": "Base64"`; every string
argument in that request is then base64 (numbers stay numbers).

WebSockets (`Command` operation) and MCP (`pepperx_command` tool) take the same command and
arguments with no key. See [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md) and [`MCP_API.md`](MCP_API.md).

### Read-only index routes

| Route | Returns |
|---|---|
| `GET /v1.0/containers/{container}/indexes` | `{ "Indexes": [ "users", "books" ] }`, the `FT._LIST` reply |
| `GET /v1.0/containers/{container}/indexes/{name}` | The `FT.INFO` fields of an index or alias as a JSON object, with Redis's field names (`index_name`, `index_definition`, `attributes`, `num_docs`, `indexing`, `percent_indexed`, and the rest) |

Both answer `404` when the container does not exist, and the second also when the index does not.
They do not create the container. Indexes are created and changed only with `FT.*` commands.

---

## Consistency across Durable controllers

- A write's index change commits with the write, and every controller catches up from the change log
  before it searches, so a search on any controller sees every write committed before it started.
- Index definitions, aliases, dictionaries, and synonyms are shared rows; a change on one controller is
  picked up by the others at their next command on that container.
- Not shared: aggregation cursors (controller memory), `FT.CONFIG` values (per controller), and `FT.PROFILE`
  timings. Background indexing after `FT.CREATE` runs on the controller that created the index; another
  controller loads the index whole on first use.
- `FT.SYNUPDATE ... SKIPINITIALSCAN` can leave controllers with different results for existing documents,
  because a controller that loads the index whole applies the synonyms to every document. See
  [differences](#differences-from-redis).

---

## Snapshots, clones, and restores

A container snapshot ([REST API](REST_API.md#snapshots-and-clones)) keeps the container's search catalog with its
objects: each index's `FT.CREATE` arguments and every `FT.ALTER` since, the aliases, the synonym groups, and the
dictionaries. It does not keep index contents; those are rebuilt from objects.

| Operation | Search definitions afterwards |
|---|---|
| Clone of a snapshot, or of live data (an implicit snapshot) | The snapshot's definitions, recreated once the objects are copied and before the clone is `Ready`; each index is built from the clone's objects |
| Restore into a container the restore creates (`TargetContainer` that did not exist) | The snapshot's definitions, recreated after the objects are restored |
| Restore into a container that exists, including the snapshot's own | Unchanged: the container keeps its own definitions, and its indexes follow the restored objects |
| Rollback | Unchanged: the container keeps its current definitions, and its indexes follow the rolled-back objects |

So `FT.SEARCH` on a clone returns what it returned on the source at the snapshot's instant. Vector sets are objects
and are copied like any other, so `VSIM` on a clone does the same; in Durable mode the clone's graph is built from
its own rows on first use. Details:

- The catalog is read just before the objects are captured. An index created, altered, or dropped in between, or a
  dictionary or synonym change made then, may be missed; the objects themselves are captured at one instant.
- Definitions are recreated by replaying the commands, in order: `FT.CREATE`, each `FT.ALTER`, `FT.SYNUPDATE` per
  group, `FT.ALIASADD` per alias, then `FT.DICTADD`. `SKIPINITIALSCAN` is left out of `FT.CREATE` and `FT.ALTER`,
  because every object is already in the target: a clone's index covers every matching object, where the
  source's covered only those written after the index was made.
- A definition that cannot be recreated is skipped and the rest go on: the clone is still `Ready` and the node logs
  a warning; a restore lists it in `Warnings`. An index that cannot be created takes its alters, synonyms, and
  aliases with it.
- In Durable mode the catalog is also written to the snapshot's manifest, so a database rebuilt from storage keeps
  it. A snapshot taken before catalogs were kept has none, and clones of it get no indexes.

---

## Events and keyspace notifications

`FT.*` commands publish no keyspace notifications and no PepperX object events of their own, as in
Redis. `FT.DROPINDEX <index> DD` deletes each indexed document, and each deletion publishes `del`
and a `Deleted` event, as a `DEL` would. Writes to indexed keys publish their usual events.

---

## Telemetry

With telemetry on, the controller exports four Query Engine instruments, in both modes and for `FT.*`
commands on every protocol:

| Instrument | Meaning |
|---|---|
| `pepperx.search.queries` | Queries (`FT.SEARCH`, `FT.AGGREGATE`, `FT.CURSOR`, `FT.PROFILE`, `FT.HYBRID`), by command and status |
| `pepperx.search.query.duration` | Query duration in seconds, by command and status |
| `pepperx.search.indexing` | Documents added to or updated in an index, by status (`error` for a document the index refused) |
| `pepperx.search.indexes` | Index count: this controller's Memory-mode indexes, or the cluster-wide count in Durable mode |

In a Durable cluster each controller counts the indexing it did, so one write is counted on every controller that
holds the index. Labels and dashboard panels are in [`TELEMETRY.md`](TELEMETRY.md).

---

## Limits

- `FT.SEARCH` `LIMIT` up to `MAXSEARCHRESULTS` (1,000,000); `FT.AGGREGATE` `LIMIT` up to
  `MAXAGGREGATERESULTS`; at most 8 keys in an aggregate `SORTBY`.
- Dialects 1 to 4.
- 128 open cursors per index.
- In Memory mode, index memory counts against `Storage.Memory.MaxMemoryBytes`.
- In Durable mode each controller keeps every index it uses in its own process memory, sized like the
  Memory-mode index for the same documents.
- Query `TIMEOUT` and the `TIMEOUT` and `ON_TIMEOUT` options are accepted but queries are not cut
  off; a long query runs to completion.

---

## Measured performance

Measured during development, on one machine, with 1,000,000 hash documents (the
`PEPPERX_TEST_LARGE=1` cases of the search suite). These are single observations, not a benchmark.

| | Memory | Durable |
|---|---|---|
| Index build (existing keys) | 16.2 s | 17.8 s |
| p99 text query | 1.2 ms | 4.8 ms |
| p99 numeric range | 0.53 ms | 2.2 ms |
| p99 tag query | 6.0 ms | 8.6 ms |
| p99 aggregate | 3.0 ms | 26.5 ms |

The aggregate query matches 1,000 documents and groups them by a tag field that is not `SORTABLE`, so
every match is read from its document. Durable mode reads only the fields the pipeline uses
(`GROUPBY`, reducer, `LOAD`, and `SORTBY` properties), in up to 8 parallel chunks: about 4.5 ms on
average, with the slowest queries the first ones after the build, before the pages are in
PostgreSQL's shared buffers. Making a field `SORTABLE` keeps its value in the index and avoids the
read.

---

## Differences from Redis

These are the known differences in 0.5.0. Everything not listed here is intended to match Redis
8.12.1, and the parity suites check it.

- **Indexes are per container.** Redis indexes are server-wide and cover database 0. In PepperX an
  index belongs to the container it was created in. `FT.CREATE` is refused in a container mapped to
  a RESP database other than 0, as in Redis, but `FT.SEARCH` from another RESP database does not
  see database 0's indexes (Redis would find them).
- **Durable storage.** Durable mode does not keep postings in PostgreSQL. Each controller holds the index
  in memory and keeps it current from a trigger-fed change log, reloading it whole when the catalog
  version changes or the controller falls more than an hour behind. The `search_terms`, `search_numeric`,
  `search_tags`, `search_geo`, and `search_vectors` tables exist in the schema but are not used.
- **`SKIPINITIALSCAN`** in Durable mode holds the keys that a write after `FT.CREATE` indexed, as in
  Redis, on every controller and for as long as the key lives: a change of the expiry alone (`EXPIRE`,
  `PERSIST`, `HPERSIST`) does not bring in an older key. The change log keeps a row for each such key.
  Hashes that a backup restores, and versions made current again, count as written. Unlike in Redis,
  `RENAME` of an older key to a name that the index covers brings it into the index, and so do `HEXPIRE`
  and `HGETEX ... EX` of one of its fields.
  An index created by 0.3.0 images from before 2026-12-18 indexes the existing documents when a controller loads it.
- **`FT.SYNUPDATE ... SKIPINITIALSCAN`** can diverge between Durable controllers: a controller that loads the
  index whole applies the synonyms to the existing documents.
- **`FT.INFO` in Durable mode** reports the same figures on every controller for the same writes.
  `max_doc_id` is counted from the change log: the documents at `FT.CREATE`, then one for each
  command that changed a covered key (`EXPIRE`, `PERSIST`, `HPERSIST`, `DEL`, and the `HDEL` that
  deletes a hash's last field take none), as in Redis. Unlike Redis, a write whose document fails to
  index takes one too, as do a key renamed within the index's prefixes and `HEXPIRE`, `HDEL`, or
  `HGETDEL` of a field that is not in the schema, and `FT.ALTER` keeps the count. `hash_indexing_failures` is the number of
  documents that fail to index now, where Redis counts every failure so far.
- **`FILTER` has a memory limit** of 64 MiB plus 16 times the size of the fields that it reads, for each document. A document
  that needs more is not indexed and counts as an indexing failure in `FT.INFO` (new in 0.4.0).
- **Vector fields** are searched exactly; `HNSW` and `SVS-VAMANA` parameters have no effect on
  results.
- **`GEOSHAPE`** relations are computed on a plane for both `FLAT` and `SPHERICAL` fields.
- **`FT.AGGREGATE` `GROUPBY`** returns groups in first-seen order where Redis's order is
  unspecified; add `SORTBY` when order matters.
- **`FT.INFO`** memory figures are estimates, and `FT.PROFILE` timings are PepperX's own.
- **`FT.HYBRID`** is best effort; its replies are not covered by the parity suites.
- **`FT.SUG*`** commands are refused.
- **Chinese** word segmentation is not ported; `LANGUAGE chinese` is accepted.
- **`TEMPORARY`** is accepted, and the index never expires.
- **Query timeouts** are not enforced (see [Limits](#limits)).
- **`FT.CONFIG`** values are per process and are not persisted.
- **Legacy commands** (`FT.ADD`, `FT.GET`, and the others Redis 8.12.1 dropped) are unknown commands.
