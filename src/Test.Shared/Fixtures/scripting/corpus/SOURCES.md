# Third-party script corpus: sources

Redis Lua scripts shipped by client libraries, for parity tests against the reference Redis 8.12.1. Every file is the
text the library sends, taken from a pinned commit. The scripts belong to their authors and keep their own licences:
each folder holds the verbatim upstream licence as `LICENSE`.

- Rebuild: `python3 tests/scripting/fetch_corpus.py [--cache DIR]`. The commits are pinned at the top of that file. A
  second run changes nothing. Do not edit the scripts by hand.
- Compile on a disposable Redis: `python3 tests/scripting/compile_corpus.py --host HOST --port PORT [--cache DIR]`.
- Last result, 2026-12-16, Redis 8.12.1: 656 of 656 compile (655 stored here, 1 in the cache directory).
- `.gitattributes` turns line-ending conversion off here, because a changed byte changes the script and its SHA1. Many
  scripts have no final line end, as in the library.

## Libraries

| Folder | Repository | Tag | Commit | Licence | Scripts |
|---|---|---|---|---|---|
| `asynq` | https://github.com/hibiken/asynq | v0.26.0 | `d704b68a426d1d3a6c707f9661d29296e1350775` | MIT | 50 |
| `bullmq` | https://github.com/taskforcesh/bullmq | v6.7.15 | `d4d536705f40f6d7da6b83e1cebd3d00c8174c6f` | MIT | 64 |
| `distributedlock` | https://github.com/madelson/DistributedLock | 2.8.4 | `7dc378abe61215487335f7204e708e93ec40ffe2` | MIT | 8 |
| `kombu` | https://github.com/celery/kombu | v5.7.0 | `703e96f22fb7a9c8da9a560b8b01f8766e654265` | BSD-3-Clause | 2 |
| `laravel` | https://github.com/laravel/framework | v13.44.0 | `9d3d8e77e2f91be5dfecdc64ede49337049e8abd` | MIT | 17 |
| `node-redlock` | https://github.com/mike-marcacci/node-redlock | v5.0.0-beta.2 | `54de94cfd7e311b8972455811436d45538fe85ed` | MIT | 3 |
| `rate-limiter-flexible` | https://github.com/animir/node-rate-limiter-flexible | v11.8.0 | `c6b1252908c30b7869a4e26b0513d6927882e3c5` | ISC | 3 |
| `redis-py` | https://github.com/redis/redis-py | v8.2.1 | `79639b6f82279cd1666bb5439f4c144631f09968` | MIT | 3 |
| `redis-rate-limiting` | https://github.com/cristipufu/aspnetcore-redis-rate-limiting | 1.2.1 | `790712da23ab537174538bfb448a593fb25cfa1b` | MIT | 6 |
| `redis_rate` | https://github.com/go-redis/redis_rate | v10.0.1 | `8eadf45ee4d9d7a53189c2a968ead40521a76322` | BSD-2-Clause, with MIT for the script origin | 2 |
| `redisson` | https://github.com/redisson/redisson | redisson-4.9.0 | `964adb32a7b6faa19c6260c79b88162fd25b9f6e` | Apache-2.0 | 497 |
| not stored: `sidekiq` | https://github.com/sidekiq/sidekiq | v8.1.8 | `1b9e2c30c168a1733c748872fce813f0c7938d6d` | LGPL-3.0 | 1, fetched at test time |

## How each was extracted

**asynq.** `internal/rdb/rdb.go`, `internal/rdb/inspect.go`, `x/rate/semaphore.go`. The raw strings given to
`redis.NewScript`, unchanged. File names are `<go file>.<variable>`.
Unusual: `table.getn` (17 scripts), `unpack`, `redis.error_reply`, `redis.status_reply`, and keys built from `ARGV`
prefixes and task identifiers.

**bullmq.** `src/commands/*.lua` with `src/commands/includes/*.lua`. Assembled by a port of BullMQ's own
`src/commands/script-loader.ts`: each `--- @include` is replaced by the included file the first time it is reached and by
nothing after that, then empty lines are removed. Comments stay, as in the library. All 64 were compared with
`dist/cjs/scripts` of the published npm package 6.7.15 and are byte-identical. Unusual: `cmsgpack.unpack` (11 scripts),
`cjson` (7), `unpack` (25), hexadecimal constants above 32 bits (`0x100000000`, 16), local functions, long comments,
`string.match` patterns, `table.sort`, `TIME` (9), and keys built from a prefix in `ARGV`. The Elixir port also has a short
inline script, which is not included.

**distributedlock.** `src/DistributedLock.Redis/Primitives/*.cs`. **Templated:** the source is a C# interpolated string. The
extraction repeats what `RedisScript<TArg>` does: each hole becomes `KEYS[n]` or `ARGV[n]`, numbered by first use, shared
fragments are inserted, and every run of white space becomes one space. Unusual: `redis.replicate_commands()` followed by
`TIME` (2 scripts).

**kombu.** `kombu/transport/redis.py`, constants `REFRESH_BINDING` and `SWEEP_BINDINGS`, unchanged. Unusual: `TIME`, and keys
built from `ARGV` and stored member names.

**laravel.** Every nowdoc string labelled `LUA` under `src/Illuminate/`: `Queue/LuaScripts.php` (8), `Cache/LuaScripts.php`
(3), `Cache/RedisTaggedCache.php`, `Broadcasting/Broadcasters/RedisBroadcaster.php`, and two each in
`Redis/Limiters/ConcurrencyLimiter.php` and `Redis/Limiters/DurationLimiter.php`. PHP's removal of the closing label's
indentation is applied. Unusual: `cjson` in `pop`, `unpack` (3 scripts), `unpack(KEYS)`, `table.remove(ARGV, 1)`, `next`,
and string comparison of numbers.

**node-redlock.** `src/index.ts`, three template literals, unchanged. v5.0.0-beta.2 is what npm tags `latest`; the v4.2.0
scripts differ only in white space. Unusual: loops over any number of `KEYS`, `redis.pcall`.

**rate-limiter-flexible.** `lib/RateLimiterRedis.js`, `lib/RateLimiterUpstash.js`, `lib/RateLimiterValkey.js`. The Redis
script uses JavaScript line continuations, so the library sends one line. The Valkey script calls `server.call`: it
compiles on Redis 8.12.1 but fails when it runs, because that Redis has no `server` global. The two function libraries in
`lib/RateLimiterValkeyGlide.js` are left out: they are sent with `FUNCTION LOAD`, not `EVAL`, and also need `server`.

**redis-py.** `redis/lock.py`, the three `LUA_*_SCRIPT` constants, unchanged. The asyncio lock has the same text.

**redis-rate-limiting.** `src/RedisRateLimiting/*/Redis*Manager.cs`. **Templated:** the source uses `@name` parameters of
StackExchange.Redis `LuaScript.Prepare`. The extraction repeats its `ScriptParameterMapper` (read at commit
`ec723598d7b90f44718b41ed1e8bb10d6c9dce8e`): every parameter becomes `ARGV[n]`, numbered by first use. Keys are included:
they are sent in both `KEYS` and `ARGV`, and the script text reads only `ARGV`. So all 6 scripts use keys that a static
check sees as undeclared.

**redis_rate.** `lua.go`, two raw strings, unchanged. The first is marked upstream as coming from
https://github.com/rwz/redis-gcra (MIT), whose licence is stored as `LICENSE.redis-gcra` (commit
`d6723797d3353ff0e607eb96235b3ec5b1135fd7`). Unusual: `redis.replicate_commands()`, then `TIME`, and floating-point values.

**redisson.** Every script in `*/src/main/java/`, which is the `redisson` module and the Hibernate region factories: locks,
rate limiter, semaphores, and everything else. Java string concatenations are evaluated from the source, with constants
resolved through the superclass. A script that occurs more than once is stored once, under the first place it occurs, as
`<class>.<method>`, with a number when a method has several. The extraction fails if any string that calls Redis was not
used. Redisson's default command mapper leaves the text alone; a custom one would rename commands in it.

- **Assembled at run time:** `TasksRunnerService.finish`, `ScheduledTasksService.addAsync`. An optional part is added by an
  `if` statement, so both forms are stored.
- 494 of the 497 were found as string constants in the published `redisson-4.9.0.jar`. The other three are the longer forms
  of the two methods above and the Hibernate script, which is in another artifact.
- Unusual: `struct.pack` and `struct.unpack` (118 scripts, formats such as `dLc0`, `Lc0Lc0hd`, `BBc0Lc0Lc0`, `Bc0I`),
  `unpack` (69), `table.getn` (13), command names taken from `ARGV` (`redis.call(ARGV[2], ...)`, 92 scripts with a
  non-literal command name), changes to `ARGV` or `KEYS` (20), `string.format`, and keys built or found at run time.

**sidekiq.** `lib/sidekiq/scheduled.rb`, constant `LUA_ZPOPBYSCORE`. The licence is LGPL-3.0, so the script is not stored in this
MIT repository. `fetch_corpus.py --cache DIR` writes it, with its licence, to `DIR/sidekiq/`.

## Lua features over all 656 scripts

Counts are scripts that contain the feature, from a text search with comments removed.

| Feature | Scripts | Where |
|---|---|---|
| `struct` | 118 | redisson |
| `unpack` (the Lua 5.1 global) | 105 | redisson 69, bullmq 25, asynq 8, laravel 3 |
| Non-literal command name | 92 | redisson |
| First key argument is not literally `KEYS[n]` (includes loop variables and local copies) | 112 | redisson 66, asynq 27, redis-rate-limiting 6, bullmq 4, node-redlock 3, laravel 2, redis_rate 2, kombu 1, sidekiq 1 |
| `table.getn` | 30 | asynq 17, redisson 13 |
| Changes to `KEYS` or `ARGV` | 21 | redisson 20, laravel 1 |
| `redis.error_reply` | 18 | asynq 12, redisson 5, bullmq 1 |
| `TIME` | 15 | bullmq 9, distributedlock 2, kombu 2, redis_rate 2 |
| `redis.status_reply` | 13 | asynq |
| `cmsgpack` | 11 | bullmq |
| `cjson` | 8 | bullmq 7, laravel 1 |
| `redis.pcall` | 7 | bullmq 4, redisson 2, node-redlock 1 |
| `redis.replicate_commands` | 4 | distributedlock 2, redis_rate 2 |
| `server.call` | 1 | rate-limiter-flexible (Valkey) |

The bullmq figure for key arguments is low because its scripts pass keys through local functions: 44 of its 64 scripts
build strings with `..`, mostly key names.

Not found in any script: `bit`, `goto`, `redis.setresp`, `redis.log`, `redis.sha1hex`, `math.random`, plain `pcall`,
metatables, coroutines, `load` or `loadstring`, varargs, and a `#!lua` first line.
