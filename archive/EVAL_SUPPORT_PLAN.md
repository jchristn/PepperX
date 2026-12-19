# PepperX Lua Scripting and Functions Plan

Status: **Finished on `feature/v0.4.0`, 2026-12-18** (drafted 2026-12-16). Items are "Done on branch" until 0.4.0 is merged to `main`. The maintainer answered H1 to H11 on 2026-12-16; see
[Decisions](#decisions).

This plan adds `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, `SCRIPT *`, `FUNCTION *`, `FCALL`, and `FCALL_RO` to PepperX
in both modes, and through PepperX.Warden. It closes gap G-C1 in `docs/REDIS_PERFORMANCE_COMPARISON.md`, which calls
missing scripting the most frequent reason people cannot switch, and it answers `archive/WARDEN_PLAN.md` PF15.1, which the
maintainer deferred on 2026-12-09.

Governing documents: this plan; `archive/WARDEN_PLAN.md` "Conventions for every item", which apply unchanged; the product
checklist in `archive/S3_IMPROVEMENTS_PLAN.md`; and the pinned reference server, `REDIS_IMAGE` in `tests/clients.env`
(`redis:8.12.1` today), as the behavioral specification.

Code is cited by file and symbol. `src/PepperX.Core` is changing while this is written, so re-check each symbol before
relying on it.

## Contents

- [How to use this plan](#how-to-use-this-plan)
- [Status board](#status-board)
- [Current state](#current-state)
- [Why people need it](#why-people-need-it)
- [Goals and non-goals](#goals-and-non-goals)
- [Decisions](#decisions)
- [Interpreter](#interpreter)
- [Architecture](#architecture)
- [The Lua environment](#the-lua-environment)
- [Atomicity and isolation](#atomicity-and-isolation)
- [Limits, SCRIPT KILL, and busy replies](#limits-script-kill-and-busy-replies)
- [Script cache and function libraries](#script-cache-and-function-libraries)
- [Interaction with other features](#interaction-with-other-features)
- [Warden](#warden)
- [Threat model](#threat-model)
- [REST, WebSockets, and MCP](#rest-websockets-and-mcp)
- [Settings](#settings)
- [Tests](#tests)
- [Performance targets](#performance-targets)
- [Work items](#work-items)
- [Rollout](#rollout)
- [Risks](#risks)
- [Evidence and unverified claims](#evidence-and-unverified-claims)

## How to use this plan

Work happens on `feature/v0.4.0`, branched from `main`, one commit per finished item. Record progress by changing the status on the board
and in the item, ticking tasks with a name and date, and adding notes under the item's **Log**. Strike out
(`~~text~~`) planned text that proves wrong and say why. An item is **Done** only when its tasks, acceptance criteria,
tests, docs, and CHANGELOG entry are merged; until then a finished item is **Done on branch**. Run only the affected test suites, never the full suite. Sizes are
relative (S, M, L, XL) and are not time estimates.

## Status board

| ID | Item | Depends on | Size | Status |
|---|---|---|---|---|
| E0 | Decisions, interpreter gate, and parity corpus | | M | Done on branch |
| E1 | Interpreter: vendored managed Lua with the 5.1 dialect | E0 | XL | Done on branch, upstream pull request 401 open |
| E2 | Runtime libraries: cjson, cmsgpack, struct, bit | E1 | L | Done on branch |
| E3 | Script host: `redis` API, conversions, sandbox, errors | E1 | L | Done on branch |
| E4 | Memory mode isolation | E0 | L | Done on branch, 2% target not measured (E13) |
| E5 | Durable mode isolation | E0 | L | Done on branch |
| E6 | `EVAL` family and the script cache | E3, E4, E5 | L | Done on branch |
| E7 | Limits, `SCRIPT KILL`, and busy replies | E6 | M | Done on branch |
| E8 | Functions: libraries, persistence, backup | E6, E7 | L | Done on branch |
| E9 | Transactions, events, analytics, telemetry | E6 | M | Done on branch |
| E10 | Warden | E7, E8, E9 | XL | Done on branch |
| E11 | Shared path for scripts proven to use declared keys only | E6, E9 | M | Done on branch |
| E12 | Differential, client, and fuzz tests | E6 to E11 | L | Done on branch |
| E13 | Benchmarks | E11 | M | Closed: workloads done, long pass dropped |
| E14 | REST, WebSockets, MCP, SDKs, dashboards, Postman | E10 | L | Done on branch |
| E15 | Documentation and rollout | all others | M | Done on branch |

E1, E4, and E5 are independent after E0. E4 and E5 need no interpreter: their tests drive the isolation layer from C#.

**Milestones.** M1 is E0 to E7 plus E9 (a node runs scripts). M2 adds E8 (functions). M3 adds E10 (Warden). M4 is the
rest. Each can ship alone, and every one has an off switch.

## Current state

| Area | Today |
|---|---|
| RESP | The commands are not in `RespServerCommandNames` or the `DataTypeCommandParser` specs, so `RespProtocolHandler.Resolve` answers `ERR unknown command`. |
| Command interface | `DataTypeService.BuildNotAllowed` lists all eight names with "scripting is not supported.", giving `400 CommandNotAllowed` on REST, WebSockets, and MCP. |
| Metadata | `src/PepperX.Core/Resp/Metadata/command-info.resp3` and `command-docs.resp3` already hold Redis's entries for every script command. They also hold the `noscript` flag of every command, which is the list of commands a script may not call. |
| Warden | `OperationScopeMap.ClassifyResp` returns `Unmapped` for commands outside the catalog, so Warden denies them. |
| Docs that say "unsupported" | `README.md`, `DOCKERHUB_README.md`, `docs/RESP_API.md`, `docs/REST_API.md`, `docs/MCP_API.md`, `docs/WEBSOCKETS_API.md`, `docs/DATA_TYPES.md`, `docs/MEMORY_MODE.md`, `docs/REDIS_PERFORMANCE_COMPARISON.md`, and the three SDK READMEs. |

What already exists and is reused:

- **`MULTI`/`EXEC` in Memory mode.** `MemoryTransactionOperations.TransactionExecuteAsync` collects every key the batch
  names, takes container gates in container-ID order and key stripes in ascending order
  (`MemoryEngineCore.LockAcrossAsync`), then runs commands through a lock-free view
  (`MemoryDataTypeEngine.CreateTransactionView`). Nothing is rolled back.
- **`MULTI`/`EXEC` in Durable mode.** `PostgresqlDataTypeEngine.TransactionExecuteAsync` opens one `READ COMMITTED`
  transaction, takes all advisory locks in ascending order, and runs each command under a savepoint on an ambient
  `PostgresqlEngineSession`. A `CommandException` undoes one command; any other exception undoes the batch. Events and
  file cleanup run after commit (`AfterCommitAsync`). Deadlocks, serialization failures, and unique violations retry
  the batch (`ConflictRetries`, default 3).
- **Locks on demand.** `PostgresqlEngineSession.LockMoreAsync` takes locks for keys a batch did not declare. The Memory
  engine has no equivalent.

Both modes therefore assume the key set is known up front. Scripts break that assumption, and that drives the design.

## Why people need it

Sources were read on 2026-12-16 from each project's default branch. "Verified" means the script is in the source.

| Library | Use | Finding |
|---|---|---|
| redis-py `Lock` | Locks | Verified. Release, extend, and reacquire are Lua (`redis/lock.py`). |
| node-redlock | Locks | Verified. Sends `EVALSHA`; loops over `KEYS`. |
| Redisson `RedissonLock` | Locks | Verified. The Java source holds many `redis.call` scripts. |
| DistributedLock.Redis (.NET) | Locks | Verified. Extend and release are Lua. |
| BullMQ | Job queue | Verified. 64 command scripts (~~162 `.lua` files~~, which counted includes and test fixtures). Uses `cmsgpack.unpack`, `cjson`, `unpack`, streams, sorted sets, hashes. |
| asynq (Go) | Job queue | Verified. `internal/rdb/rdb.go` has 156 lines with `redis.call`. |
| Laravel queues | Job queue | Verified. `Illuminate/Queue/LuaScripts.php`. |
| Sidekiq | Job queue | Verified for the scheduled set: `SCRIPT LOAD`, then `EVALSHA` (`lib/sidekiq/scheduled.rb`). |
| kombu (Celery) | Job queue | Verified. Several scripts; some build key names from arguments. |
| rate-limiter-flexible | Rate limits | Verified. `EVAL` or a client-defined Lua command. |
| redis_rate (Go) | Rate limits | Verified. Calls `redis.replicate_commands()` and `TIME`. |
| RedisRateLimiting (.NET) | Rate limits | Verified for the token bucket. |
| StackExchange.Redis `LockRelease`, `LockExtend` | Locks | **Not dependent on Lua.** Uses `DELEX` or `SET` conditions where supported, else a transaction. |
| ASP.NET Core `RedisCache` | Cache | No script found; current source uses `HSET`. Older versions not checked. |

Three consequences:

1. **Undeclared keys are normal.** BullMQ's `prepareJobForProcessing.lua` builds `keyPrefix .. jobId` and
   `jobKey .. ':lock'` at run time. kombu's scripts check `ARGV[2] .. exchange`. A design that refuses undeclared keys
   fails the job-queue case.
2. **Old idioms matter.** `unpack` is a Lua 5.1 global that 5.2 removed. BullMQ uses it.
3. **Client retry covers `NOSCRIPT` only outside pipelines.** Redis documents that a pipelined `NOSCRIPT` cannot be
   handled, so a script loaded on one node and missing on another is an application failure.

## Goals and non-goals

**Goals**

- Scripts and functions that run on the pinned Redis run unchanged on a node, with the same replies and error text,
  except for a short documented list.
- The same script works in Memory and Durable mode, on one node or several behind a load balancer.
- A script is atomic with respect to every other command on the containers it touches, over every protocol.
- No script can crash the node, read another tenant's data, exhaust memory, or run forever.
- Warden authorizes every command a script runs.
- With scripting off, behavior is the same as today. With it on, other commands do not get measurably slower.

**Non-goals**

- The Lua debugger. `SCRIPT DEBUG` answers an error; `redis.breakpoint()` and `redis.debug()` do nothing.
- Other engines. Only `#!lua` is accepted.
- Redis Cluster rules. `no-cluster` and `allow-cross-slot-keys` are parsed and ignored.
- Replication. `redis.set_repl` and `redis.replicate_commands` validate their arguments and do nothing.
- `MODULE`, `ACL`, or any other command PepperX does not have, when called from a script.
- Byte-identical iteration order of `pairs`. See [Accepted differences](#accepted-differences).

## Decisions

Answered by the maintainer on 2026-12-16. H2, H5, and H9 differ from the draft's recommendations.

| # | Question | Decision | Affects |
|---|---|---|---|
| H1 | Build scripting, or document the gap as permanent? | Build it, including functions. | All |
| H2 | Which interpreter? | Vendor Lua-CSharp into the repository and modify it directly. Send pull requests to the original repository where a change is useful there. Add notices that the code is vendored, with links to the original. | E1 |
| H3 | Memory mode: how is a script isolated? | Hold its container exclusively. Add a shared path later only for scripts proven to use declared keys (E11). | E4 |
| H4 | Durable mode: keep the writes a failing script made before the error? | Keep them, as Redis and Memory mode do. Roll back only on kill, limit, or infrastructure failure. | E5 |
| H5 | May a script reach another database (`SELECT n`, `MOVE`, `COPY ... DB`, `FLUSHALL`)? | **Yes, from the first release.** See [Scripts that reach another database](#scripts-that-reach-another-database). | E3, E4, E5, E10 |
| H6 | Share the Durable script cache between nodes through PostgreSQL? | Yes. | E6 |
| H7 | A hard run limit, which Redis does not have? | Yes, 30 seconds by default, `0` to disable. | E7 |
| H8 | May `SCRIPT KILL` stop a Durable script that has already written? | Yes, and its writes roll back. Memory mode keeps Redis's `UNKILLABLE`. | E7 |
| H9 | Default of `Resp.Scripting.Enabled`? | **On from the first release.** Warden keeps its own switch. | E6, E15 |
| H10 | Expose scripts on REST, WebSockets, and MCP? | REST and WebSockets: later, execution only, behind a setting. MCP: a separate setting, off by default. | E14 |
| H11 | Memory mode loses function libraries on restart. Add a load directory? | Yes: a read-only directory of `.lua` libraries loaded at start. | E8 |

## Interpreter

### What is needed

Redis embeds Lua 5.1 with changes: read-only tables, an allow list of globals, and its own libraries. PepperX needs:

- Lua 5.1 syntax and library behavior as seen inside Redis's sandbox;
- byte strings, because keys and values are binary;
- `%.14g` number formatting and double-only arithmetic;
- a limit on instructions and memory that a script cannot catch with `pcall`;
- safe use in a process that holds many tenants' data;
- a way to wait for PostgreSQL inside `redis.call` without blocking a thread;
- a licence compatible with PepperX, and Linux and macOS on x64 and arm64, plus Windows, without extra build steps.

One check simplifies the choice. The pinned Redis **does not expose** `getfenv`, `setfenv`, `newproxy`, or `debug` to
scripts. Function environments are the largest difference between Lua 5.1 and 5.2, so a 5.2 core with a small
compatibility layer is enough.

### Options

Versions, dates, and licences were read from NuGet and GitHub on 2026-12-16.

| Option | Dialect | Licence | Maintenance | For | Against |
|---|---|---|---|---|---|
| **Lua-CSharp** (`LuaCSharp` 0.5.8) | 5.2 | MIT | Released 2026-10-25, pushed 2026-11-12 | Managed and memory-safe; `async` host functions; cancellation; byte-string mode; instruction-count hooks | Needs the 5.1 layer, read-only tables, a memory limit, and interruptible pattern matching; slower in tight loops |
| **PUC Lua 5.1** from Redis's `deps/lua`, own C shim | 5.1, exact | MIT | Maintained with Redis | Same VM, libraries, and error text as Redis; fastest | Memory-unsafe code in a multi-tenant process; native builds per platform; blocks a thread during PostgreSQL waits |
| **KeraLua** 1.4.11 | 5.4 | MIT | Released 2026-10-19 | Maintained native package; used by Microsoft Garnet | 5.4 has integer and float subtypes, so number behavior differs; same native risks |
| **MoonSharp** 2.0.0 | 5.2 with extensions | See repository (GitHub reports no standard licence) | Stable release is from 2016; 3.0.0-beta.1 from 2026-07-04 | Managed | No current stable release; byte-string behavior not checked |
| **NeoLua** 1.3.19 | Compiles to .NET code | Apache-2.0 | Released 2025-12-04 | Managed, fast after compiling | Compiles scripts to .NET code, so limits are harder to insert; fidelity not checked |
| **KopiLua** | 5.1 port | See repository (GitHub reports no standard licence) | Repository archived; last package 2018 | Managed | Unmaintained |
| **New VM in this repository** | 5.1 | PepperX's own | Ours | Exact control of dialect, limits, and speed | The most work and the longest time to trust |

**The native risk is real.** CVE-2025-49844 is a use-after-free in Redis's Lua garbage collector, reachable by any
authenticated user with a crafted script, that can lead to code execution. Redis's advisory scores it 9.9 and lists all
earlier versions with Lua as affected. In PepperX the same bug would expose every tenant on the node.

**Native callbacks are awkward in .NET.** PUC Lua raises errors with `longjmp`, and Microsoft states that `longjmp` over
managed frames is not supported. Every managed callback would have to return an error code to a C shim that raises it.

### Recommendation

**Vendor Lua-CSharp into `src/PepperX.Core/Scripting/Lua/` and patch it into a Lua 5.1 dialect for Redis scripts.**
Vendor it rather than reference the package, because read-only tables, memory accounting, and interruptible pattern
matching need changes inside the VM. This is decided (H2), with three duties:

- **Notices.** Keep the MIT licence and copyright notice with the code. Add a `README.md` in the vendored folder and an
  entry in the third-party notices, each saying that the code is vendored and modified, naming the upstream commit, and
  linking to <https://github.com/nuskey8/Lua-CSharp>. Mention it in the main `README.md` too.
- **Change list.** Record every local change in that folder's `README.md`, and whether it was offered upstream.
- **Pull requests.** Offer general fixes upstream, such as bugs, the cancellable pattern matcher, and limits. Keep changes
  that only suit Redis's Lua 5.1 dialect here. Do not wait for upstream to merge.

A spike on 2026-12-16 with package 0.5.8 and byte strings gave this starting point:

| Behavior | Pinned Redis | Lua-CSharp 0.5.8 | Work |
|---|---|---|---|
| `#'\255\0\128'` | 3 | 3 | None |
| `tostring(1e15)`, `tostring(1/0)` | `1e+15`, `inf` | `1000000000000000`, `Infinity` | The repository's main branch documents a C-style `NumberFormat`; 0.5.8 does not have it |
| `unpack`, `loadstring`, `gcinfo`, `table.getn`, `table.maxn`, `math.mod`, `string.gfind` | Present (`math.mod` and the rest of the library list were seen by name) | All nil | Add |
| `local goto = 1` | Valid | Syntax error | Remove the `goto` keyword |
| `'\x41'` | `x41` | `A` | Use 5.1 escapes |
| `('x'):rep(3, ',')` | `xxx` | `x,x,x` | Use the 5.1 form |
| `string.format('%d', 3.7)` | `3` | Error | Truncate |
| `string.find(s, p, '1', true)` | Works | Error | Coerce strings to numbers in library arguments |
| Error text | `attempt to index local 'x' (a nil value)` | `attempt to index a nil value (local 'x')` | Use 5.1 wording |
| `string.foo = 1` | Read-only error | Succeeds | Add read-only tables |
| Infinite loop inside `pcall` | Stopped by `SCRIPT KILL` | Stopped by cancellation in about the requested time | None |
| `string.find` with 34 `a*` terms | Not tested | **Ignored cancellation; still running after 6 seconds** | Add budget checks in the matcher |
| `string.rep('x', 2^29)` | Not tested | Allocated about 2 GB | Add memory accounting |
| Async call through `pcall` and a coroutine | Not applicable | Works | None |

Rough speed, not a controlled benchmark (Redis ran in Docker, the spike on the macOS host): a 50-million-iteration
arithmetic loop took 0.44 s in Redis and 2.1 to 3.3 s in Lua-CSharp, 5 to 8 times slower. One million calls to a trivial
host function took 30 to 45 ms once warm. A new state with its standard library took about 26 microseconds. Lock and
rate-limit scripts spend little time in the VM, so this is acceptable for them. Compute-heavy scripts will be slower.

The E0 measurements replace this table and these numbers: they use the main branch, which is much further along than
0.5.8. See [E0](#e0-decisions-interpreter-gate-and-parity-corpus).

**E0 gate.** If any of these fails, stop and take the fallback to the maintainer:

1. Every script in the parity corpus compiles, and each semantic gap has an identified patch.
2. Limits can be enforced for instructions, memory, recursion, and pattern matching, and `pcall` cannot catch them.
3. The compare-and-delete script meets the [performance targets](#performance-targets), or a profile shows how it will.

The interpreter sits behind an internal seam, `IScriptRuntime` (compile, run, abort), so the fallback does not change the
host, isolation, cache, or Warden work. With the native fallback, Durable scripts need a dedicated bounded thread pool,
and the maintainer must accept the memory-safety risk for Warden deployments, or run scripts in a separate process.

## Architecture

```
RESP / REST / WebSocket / MCP
          |
   ScriptCommand (a DataTypeCommand: EVAL, EVALSHA, FCALL, *_RO)
          |
   ScriptService          cache lookup, flags, admission, run registry
          |
   engine.ScriptExecuteAsync(context, request)
          |                              |
   Memory: container gate         Durable: one PostgreSQL transaction
          |                              |
          +---------- ScriptHost --------+    redis.call, conversions, limits
                          |
                   IScriptRuntime (Lua VM)
```

New code lives in `src/PepperX.Core/Scripting/` (`Lua/`, `Libraries/`, `Host/`, `Cache/`, `Functions/`).

- **`ScriptCommand` derives from `DataTypeCommand`.** This matters. `RespProtocolHandler.ExecAsync` runs data-type
  commands inside the engine's transaction but runs *server* commands only after it commits. A script modelled as a
  server command would not be atomic with the rest of its `MULTI`.
- **`IScriptEngine.ScriptExecuteAsync`** is added to `IDataTypeEngine`. Each engine sets up isolation and then calls the
  host with the engine view that inner commands run on.
- **`SCRIPT *` and `FUNCTION *`** are server commands in `RespServerCommandNames`, handled by a new
  `RespScriptCommands`. They do not touch keys. Like other server commands they run after the batch inside `EXEC`, with
  one exception described in [Interaction with other features](#interaction-with-other-features).
- **Parsing.** `numkeys` gives the declared keys, returned from `DataTypeRequest.GetKeys()` so `MULTI`, `WATCH`,
  `COMMAND GETKEYS`, and analytics work without special cases.

### Life of a call

1. Parse. Check `numkeys`. Errors match Redis: `ERR Number of keys can't be greater than number of args`,
   `ERR Number of keys can't be negative`, `ERR value is not an integer or out of range`.
2. Resolve the script: compiled cache, then the shared store, then `NOSCRIPT No matching script. Please use EVAL.`
3. Read shebang flags. Check `*_RO` against `no-writes`, then check memory.
4. Wait for an execution slot **before** taking any lock, so a queued script never holds one.
5. The engine isolates and starts the clock. The host runs the script.
6. Convert the result to a `CommandReply`, release isolation, and publish what was deferred.

### VM reuse

Compiled prototypes are immutable and shared. States are pooled. A script can change only its own locals and values it
creates, because globals and library tables are read-only, so a pooled state is reusable after its stack, hooks,
`KEYS`, `ARGV`, random seed, RESP version, and cjson settings are reset. A state is discarded after any limit, kill, or
internal error. cjson options are the one mutable library setting; reset them after every run and test for leaks.

## The Lua environment

### Globals

The allow list is what the pinned Redis returned from `pairs(_G)`:

`ARGV KEYS _G _VERSION assert bit cjson cmsgpack collectgarbage coroutine error gcinfo getmetatable ipairs load
loadstring math next os pairs pcall rawequal rawget rawset redis select setmetatable string struct table tonumber
tostring type unpack xpcall`

(`__redis__err__handler` is an internal name and is not exposed.) `os` holds only `clock`. `_VERSION` is `Lua 5.1`.
`load` and `loadstring` accept text only and reject bytecode. `string.dump` exists in Redis; here it raises an error.
`KEYS` and `ARGV` exist for scripts only; functions receive `keys` and `args` parameters.

Protection, with Redis's text:

- Reading an unknown global: `Script attempted to access nonexistent global variable 'x'`.
- Writing a global, a library table, or the string metatable: `Attempt to modify a readonly table`.

Implement read-only as a flag on the table object that `rawset`, `table.insert`, `table.sort`, and `setmetatable` all
respect, not as a metatable, which `rawset` would bypass.

### The `redis` object

| Member | Behavior |
|---|---|
| `call`, `pcall` | Run a command. Arguments are strings or numbers; anything else is `Lua redis lib command arguments must be strings or integers`. |
| `error_reply`, `status_reply` | Build `{err=...}` and `{ok=...}`. `error_reply('My Err')` replies `-My Err`. |
| `sha1hex` | SHA-1 in lowercase hex. |
| `log`, `LOG_*` | Write to the node log with the script's SHA. Text is length-limited and control characters are escaped. |
| `setresp` | 2 or 3, else `RESP version must be 2 or 3.` Resets to 2 for each run. |
| `set_repl`, `REPL_*`, `replicate_commands` | Validate and do nothing. `replicate_commands()` returns true. |
| `breakpoint`, `debug` | Do nothing. |
| `acl_check_cmd` | True unless a [script context](#script-context) denies the command. |
| `REDIS_VERSION`, `REDIS_VERSION_NUM` | The version `INFO` reports, as text and as `0x00MMmmPP`. |
| `register_function` | Only while `FUNCTION LOAD` runs. |

Number arguments need care. They do not use `tostring`. On the pinned Redis, `0.1+0.2` as a `SET` value stores
`0.30000000000000004`, `3` stores `3`, and `1e19` stores `1e+19`, while `tostring` uses `%.14g`.

### Conversions

Command reply to Lua:

| Reply | `setresp(2)` (default) | `setresp(3)` |
|---|---|---|
| Integer | number | number |
| Bulk string | string | string |
| Simple string | `{ok=...}` | `{ok=...}` |
| Error (`pcall`) | `{err=...}` | `{err=...}` |
| Array | table | table |
| Null | `false` | `nil` |
| Map | flat array | `{map={...}}` |
| Set | array | `{set={member=true}}` |
| Double | string | `{double=n}` |
| Boolean | 1 or 0 as integers | boolean |
| Big number | string | `{big_number=...}` |
| Verbatim string | string | `{verbatim_string={format=...,string=...}}` |

The RESP2 column must use the same downgrade rules as `RespReplyWriter`. Move those rules into a shared helper in
PepperX.Core rather than copying them. Set `DataTypeContext.ReplyProtocol` from `setresp`, because commands build
different shapes for each protocol.

Lua to reply:

Under RESP3 the script's own `redis.setresp(3)` decides how booleans are sent, not the client's protocol. The native types below
are downgraded for a RESP2 client.

| Lua | RESP2 client | RESP3 client |
|---|---|---|
| number | integer, truncated toward zero (`-3.99` gives `-3`) | same |
| string | bulk string | same |
| `true` | `1` | `1`, or true after `redis.setresp(3)` |
| `false` | null, or `0` after `redis.setresp(3)` | null, or false after `redis.setresp(3)` |
| `nil` | null | null |
| `{ok=}`, `{err=}` | status, error | same |
| `{double=}`, `{map=}`, `{set=}`, `{big_number=}`, `{verbatim_string=}` | downgraded | native type |
| other table | array up to the first `nil`; non-array fields dropped | same |

A reply nested deeper than `Limits.MaxReplyDepth` is an error, so a table that contains itself cannot produce an endless
reply. Redis also limits this, but at a depth that depends on its C stack, so the exact depth will differ. The error replaces the part that is too deep, not the whole reply.

### Libraries

- **cjson**: the names present in Redis, including `null`, `new`, sparse-array, depth, and precision options, and
  `decode_array_with_array_mt`. `/` is escaped, an empty table encodes as `{}`, numbers use 14 significant digits.
- **cmsgpack**: `pack`, `unpack`, `unpack_one`, `unpack_limit`.
- **struct**: `pack`, `unpack`, `size`, with bounds checks on sizes and counts.
- **bit**: Lua BitOp semantics, signed 32-bit results.
- **math.random**: the same sequence as Redis's own generator. Two consecutive scripts on the pinned server returned
  different values, so the seed must change for each run. Read `redis_math_random` and its seeding before implementing.

Write each library fresh in C# from its public documentation and observed behavior. Do not translate Redis source files:
their licence differs by version and file. `cjson`, `cmsgpack`, `struct`, and `bit` have separate upstream projects.

### Commands a script may run

- Refuse any command whose metadata has `noscript`, with `This Redis command is not allowed from script`. Read the flag
  from `RespCommandSpec.HasFlag("noscript")`, not a hand-written list. A command PepperX adds that Redis lacks is refused
  unless marked safe; `PEPPERX.*` commands are always refused.
- Blocking commands run without blocking (`DataTypeContext.CanBlock = false`). `BLPOP` on an empty list gives `false`.
- `PING`, `ECHO`, `TIME`, `PUBLISH`, `SPUBLISH`, `PUBSUB`, `INFO`, `COMMAND`, `DBSIZE`, `KEYS`, `SCAN`, and `FLUSHDB` are
  allowed, as in Redis.
- `SELECT`, `MOVE`, `COPY ... DB`, and `FLUSHALL` work (H5). `SELECT` changes the database for the rest of the script
  only; confirm against the pinned Redis that the caller's connection keeps its own. See
  [Scripts that reach another database](#scripts-that-reach-another-database).
- A command PepperX does not implement answers `Unknown Redis command called from script`. This includes `WAIT`, which
  Redis allows and answers with 0.

Do not call `RespProtocolHandler` from Core. Put the keyless commands above behind a small Core interface,
`IScriptServerCommands`, that the server project implements.

### Script flags and read-only scripts

`no-writes` and `allow-oom` work as in Redis. `allow-stale`, `no-cluster`, and `allow-cross-slot-keys` are accepted and
ignored. An unknown flag answers `Unexpected flag in script shebang: xx`. In a read-only script a write answers
`Write commands are not allowed from read-only scripts.` As in Redis, `PUBLISH`, `SPUBLISH`, and `PFCOUNT` count as
writes here.

### Time

The clock is fixed when the script starts, after locks are held: the host sets `DataTypeContext.NowUtc` once, as `EXEC`
does, and `TIME` returns it. The pinned Redis was observed returning the same `TIME` before and after a busy loop.
`os.clock()` still advances.

### Error text

These strings were captured from the pinned Redis and are part of the parity corpus. `<sha>` is the script's SHA-1.

| Case | Reply |
|---|---|
| Compile error | `ERR Error compiling script (new function): user_script:1: ...` |
| Raised string | `ERR user_script:1: str script: <sha>, on @user_script:1.` |
| Raised `{err='oops'}` | `oops script: <sha>, on @user_script:1.` |
| Returned `{err='oops'}` | `oops` |
| Command error through `call` | `WRONGTYPE Operation against a key holding the wrong kind of value script: <sha>, on @user_script:1.` |
| Command error through `pcall`, returned | The plain command error |
| Wrong argument count | `ERR Wrong number of args calling Redis command from script script: <sha>, on @user_script:1.` |
| Killed | `ERR Script killed by user with SCRIPT KILL... script: <sha>, on @user_script:1.` |

### Accepted differences

Document these in `docs/RESP_API.md`; add to the list only with the maintainer's agreement.

1. `pairs` order for hash-like tables, and so the key order of `cjson.encode`. Redis returned `a c b e d f` for six keys
   inserted alphabetically, which follows its hash function. PepperX uses insertion order. Lua does not define an order.
2. `string.dump` and bytecode loading are refused.
3. PepperX limits a script's memory, instructions between checks, and total time.
4. Isolation is per container, not per server; see the next section.
5. `SCRIPT DEBUG` is refused.
6. Local variables of a function library do not keep their values between calls. Each `FCALL` starts with the values that the
   library had when it was loaded. Redis keeps them in the process until a restart. (Accepted by the maintainer, 2026-12-16.)
7. The last digit of `^` can differ (about 0.2% of random powers in the Alpine image), because the C libraries round differently.
8. `#` of a table with holes can differ after the table has grown. Lua leaves the value open.
9. In Durable mode, what a script writes counts toward its memory limit until the commit: about 50 MiB of strings at the default 64 MiB.
10. What one command returns to a script counts toward the same limit: about 225,000 items of 100 bytes at the default.
11. Extreme requests are refused: more than 67,108,864 empty time-series rows per series, and random-member counts below -1,073,741,823.
12. The `FILTER` of an index may use 64 MiB plus 16 times the size of the fields it reads, for each document. A document that needs
    more is not indexed and shows as an indexing failure in `FT.INFO`. (Accepted by the maintainer, 2026-12-18.)
13. In Durable mode, `FT.CREATE`, `FT.DROPINDEX`, `FT.ALTER`, `FT.ALIASADD`, `FT.ALIASUPDATE`, `FT.ALIASDEL`, `FT.SYNUPDATE`,
    `FT.DICTADD`, `FT.DICTDEL`, and `FT.CONFIG SET` are refused in a script or `MULTI`. Redis 8.12.1 runs them. They change PostgreSQL
    in a transaction of their own, or the node's settings, so a stopped script could not undo them. (Accepted by the maintainer,
    2026-12-18.)

Numbers 7 to 11 were accepted by the maintainer on 2026-12-17.

## Atomicity and isolation

Redis runs one script at a time and blocks everything else. PepperX runs commands in parallel and, in Durable mode, on
several nodes. The rule here is: **a script is atomic with respect to every other operation on the same container, over
every protocol.** Scripts on different containers run in parallel, unless one reaches another database.

### Scripts that reach another database

H5 allows this from the first release. A script is classed when it is compiled:

- **Single-database**: every command call is direct or through one local alias, every command name is a literal, and none
  is `SELECT`, `MOVE`, `COPY` with `DB`, or `FLUSHALL`. A `COPY` whose arguments are not all visible counts as reaching.
- **Multi-database**: everything else, including scripts that build command names at run time or use `load` or
  `loadstring`. The test is conservative, so some scripts that never leave their database are in this class. Record the
  reason, so that script authors can fix it.

**Memory mode.** A script that holds one container and then waits for a second can deadlock with a script doing the
reverse, and it cannot restart after a write. So a multi-database script takes the write gates of **all** databases, in
ascending container order, before it starts. It then behaves like a Redis script and blocks every database while it runs.
Decide in E4 how a database created during the run is handled; the simplest rule is to hold off creation. If a script
classed as single-database still tries to leave its container, that is an internal error, not a wait.

**Durable mode.** Lock IDs already include the container, so locks in a second database are undeclared keys like any
others: PostgreSQL detects a deadlock and the retry takes the recorded set in order. `FLUSHALL` runs inside the
transaction. Commands without key locks keep the limits described below.

**Warden.** Database numbers must resolve through the tenant's own mapping; see [Warden](#warden).

### Memory mode

The difficulty is keys the script does not declare. Key stripes must be taken in ascending order. A script that holds
stripe 90 and then needs stripe 12 cannot wait safely, because a multi-key command may hold 12 and want 90. The stripe
table is shared by all containers, so that command may belong to another container. The script also cannot release and
restart, because Memory mode has no undo.

**Design: hold the container exclusively.** A script takes the write side of its container's `MemoryContainerGate`, waits
for running commands to finish, and then touches any key without stripes, through the existing transaction view. It takes
no second lock, so it cannot deadlock. Multi-database scripts take all the gates first, as described above.

This needs four changes, because the gate does not protect everything today:

1. **REST and S3 writes skip the gate.** `MemoryExtentMethods` takes only key stripes. A script holding the write gate
   would race with an S3 `PUT` to the same key. The same gap affects queued container-wide commands in `EXEC`. Make every
   path that takes a stripe on a container's entry take the gate's read side first: `MemoryExtentMethods`, the
   expiry and cleanup paths in `MemoryStore`, and `MemoryActiveExpiry`. The order is always gate, then stripe.
2. **The gate cannot be entered twice by one caller**, and a waiting writer holds back new readers, so a nested read
   entry would hang. Audit for engine code that calls the object path while holding the gate. Add a debug-only assertion.
3. **Eviction must respect the gate.** `MemoryEvictor.TryEvict` uses a try-lock on the stripe. Make it call
   `TryEnterRead` on the victim's container first, and skip the victim if that fails.
4. **Memory pressure.** Redis checks memory at the start and then lets a script finish once it has written. Follow that:
   evict before taking the gate; refuse the first `denyoom` write while over the limit; after the first write, let
   reservations exceed the limit. A new reservation mode on `MemoryStore.ReserveBytes` carries this. The script's own
   memory limit and time limit bound the overshoot.

The cost is that a script blocks its container while it runs. That is better than Redis, which blocks every database, but
worse than PepperX's normal parallelism. (A multi-database script does block every database.) Most deployments keep one application in one container, so E11 matters.

**Shared path (E11).** Many scripts touch only `KEYS`. For those, take the read gate plus the stripes of the declared
keys in order, exactly like `EXEC`. It is only safe if known in advance, so a conservative analysis at compile time
decides. A script qualifies when every command call is written directly as `redis.call` or `redis.pcall`, possibly through
one local alias; the command name is a literal; the command is neither container-wide nor
able to reach another database; and every key argument is `KEYS[n]`,
or a local assigned exactly once from it. Anything else is exclusive. `load`, `loadstring`, or any other use of the
`redis` table also makes it exclusive. The host still checks each key at run time and treats a miss as an internal error.
redis-py's lock scripts should qualify. node-redlock's loop over `KEYS` qualifies only if the analysis also accepts
`ipairs(KEYS)`, which is worth adding.

Rejected alternatives: taking undeclared stripes with a try-lock and failing if busy (random failures after writes);
restarting when an undeclared key appears (impossible after a write); an undo log (large, and it would copy values for
the rare failure); refusing undeclared keys (breaks BullMQ and kombu).

### Durable mode

A script is one PostgreSQL transaction, built on `TransactionExecuteLockedAsync`:

1. Open a connection and a `READ COMMITTED` transaction. Take the declared keys' advisory locks in ascending order and
   read the clock (`PostgresqlEngineSession.LockAsync`).
2. Set the ambient session and run the script. Each `redis.call` runs the command as `EXEC` does: lock any new key
   (`LockMoreAsync`), set a savepoint, run, release.
3. Flush staged string files, commit, then run the after-commit work.

**Undeclared keys and deadlocks.** Locks for undeclared keys are taken out of order, so two scripts can deadlock.
PostgreSQL detects this and cancels one with `40P01`. Nothing has been published and the transaction is rolled back, so
running the script again is safe. Plain retries can deadlock again, so:

- Each attempt records every lock ID it took. The next attempt takes that whole set first, in ascending order. Two
  scripts that use the same keys then queue instead of deadlocking.
- Every attempt but the 14th waits at most 50 ms for a lock that comes before one it holds, and then counts as a conflict. Any
  deadlock contains such a wait, so scripts do not have to wait a second until PostgreSQL finds it (E15). Waits in order have no limit
  of their own: limits of 300 and 500 ms made most scripts on a slow hot key run twice and prevented nothing more.
- From the fourth attempt on, scripts also take one script lock shared by all databases and nodes, so they run one after another. A
  `MULTI` with scripts does the same. Only the 14th attempt can still lose a deadlock.
- One deadline and one kill cover all attempts and all waits for locks. Statistics and `redis.log` show only the attempt that counts.
- Lost locks and other conflicts are counted separately: the fourth other conflict ends the script, and 14 runs are the limit for both
  together. The reply is then `ERR the script could not run because of conflicting transactions; retry`.
- Retries re-run the script from the start with a new clock and random seed. Tell script authors about this in the docs.

**What isolation this gives.** Every key command locks its key before reading and holds the lock to commit, including
reads such as `GET`, which go through `RunAsync`. Commands with key locks are therefore serializable against a script.
Commands without key locks are not: `KEYS`, `SCAN`, `DBSIZE`, `RANDOMKEY`, `FT.SEARCH`, and `FLUSHDB` see other
transactions' commits while the script runs. `MULTI` has the same limit today. Document it.

**REST and S3 writes use a different lock.** The object path locks `hashtext(container, key)`
(`PostgresqlExtentMethods`, `_LockKeySql`), while the engine locks `KeyLockOrder.LockId`. They do not exclude each other,
so a script that reads a string and then writes it can overwrite an S3 `PUT` made in between. `MULTI` appears to share
this weakness. E5 starts with a test that proves or disproves it. The fix is for the object path to take the engine's
lock as well, engine lock first, on every path. Check rolling upgrades, when old and new nodes run together.

**Errors.**

| Event | Effect on writes |
|---|---|
| A command fails | That command is undone by its savepoint. `pcall` can continue. |
| The script raises an error | Earlier writes are committed, then the error is returned (H4). The pinned Redis behaves this way. |
| Kill, time limit, memory limit, client disconnect, node shutdown | Everything is rolled back. |
| PostgreSQL or storage error | Everything is rolled back, then retried if transient. |

Infrastructure errors, kills, and limits must pass through Lua `pcall` without being caught. A PostgreSQL error leaves
the transaction unusable, so a script must never continue after one.

**Extent files.** A `SET` in a script stages a new immutable file. Failed commands and rollbacks abandon their files
through the existing `AbandonAsync`, and the janitor removes leftovers after a crash. A script that writes many strings
writes many files, so `Limits.MaxCommandsPerScript` applies.

**Other nodes' caches need no message.** The read cache checks the active extent ID in PostgreSQL on every hit
(`docs/CACHING.md`), so other nodes see a script's writes when it commits. E5 must confirm two things: that a script
reads its own uncommitted strings (`ReadStringAsync` handles staged writes), and that an uncommitted write is never
placed in the cache where a rolled-back value could be served. `FlushContainerAsync` clears the local cache before
commit, which is safe but wasteful if the script rolls back.

**Connections.** A script holds a connection for its whole run. Some steps open a second connection. Cap Durable scripts
at a quarter of `Database.MaxPoolSize`, so scripts cannot starve the pool.

**Round trips.** A script's cost is mostly round trips. In order of value: send lock, savepoint, and command in one
`NpgsqlBatch`; skip the savepoint for a command that cannot write, after checking lazy expiry, which can write during a
read. PostgreSQL slows down when one transaction has many subtransactions, so test scripts with thousands of writes.

## Limits, SCRIPT KILL, and busy replies

| Limit | Default | When exceeded |
|---|---|---|
| Run time (`MaxDurationMs`) | 30,000 | Abort |
| Lua memory for one script (`MaxMemoryBytes`) | 64 MiB | Abort |
| Lua memory for the node (`MaxTotalMemoryBytes`) | 512 MiB | New scripts wait, then get an error |
| Commands in one script (`MaxCommandsPerScript`) | 100,000 | Abort |
| Script source size (`MaxScriptBytes`) | 1 MiB | Refused |
| Call depth, reply depth | 200, 128 | Lua error (depth), error reply |
| Concurrent scripts (`MaxConcurrent`) | Processor count; also capped by the pool in Durable mode | Wait in order, then `BUSY` |
| Function load time | 500 ms, as in Redis | `FUNCTION LOAD timeout` |

How they are enforced:

- The VM checks a flag and an instruction budget at loop back-edges and calls. Long library functions (pattern matching,
  `string.rep`, `table.concat`, `table.sort`, `gsub`, cjson, cmsgpack) check the same budget inside their loops.
- Memory is counted where tables grow, strings are created, and closures are allocated, and checked **before** the
  allocation. Frees are estimated from collections, so the count is approximate but errs high.
- An abort is a separate exception type that `pcall`, `xpcall`, and coroutines rethrow.
- Scripts yield their thread periodically, so a CPU-heavy script cannot starve the thread pool that serves sockets.

**Abort after a write.** In Durable mode the transaction rolls back. In Memory mode earlier writes stay, which is the
same state a script error leaves. The time limit therefore can leave a partial result where Redis would run forever.

**`SCRIPT KILL` and `FUNCTION KILL`.** Redis has at most one running script; PepperX can have many. The command stops
every script of the caller's scope that runs in, or holds, the caller's selected container and has passed the busy threshold.

- None running: `NOTBUSY No scripts in execution right now.`
- Memory mode, already wrote: Redis's `UNKILLABLE ...` text.
- Durable mode: always killable (H8).
- `SCRIPT KILL` does not stop functions and the reverse, as in Redis.
- With several nodes the caller may be connected to the wrong one. The node broadcasts the request on a PostgreSQL
  `NOTIFY` channel (`IEventMethods`), waits briefly for acknowledgements, and answers for all nodes.

**Busy replies.** In Memory mode, a command that has waited on a container's gate longer than `BusyReplyThresholdMs`
(5,000) because of a script answers Redis's `BUSY Redis is busy running a script. ...` text; under `MULTI`, `EXEC` answers
`EXECABORT`. Other containers are unaffected unless the script is multi-database. A command that times out on the gate must leave the wait queue cleanly. In
Durable mode ~~there is no `BUSY`~~ a command that needs a locked key waits, for at most the script's time limit. In both modes a
script that finds no free slot within the same time answers `BUSY`.

`CONFIG GET` and `SET` support `busy-reply-threshold` and its alias `lua-time-limit` (`RespConfigCommands`).

## Script cache and function libraries

### Scope

A **script scope** is a name that separates sets of scripts and libraries. A plain connection uses the empty scope, which
is server-wide as in Redis. Warden sets a scope per tenant. The node does not know what a scope means, so PepperX still
knows nothing about tenants (Warden decision D14).

### Scripts

| | Memory mode | Durable mode |
|---|---|---|
| Compiled cache | In process, limited by count and bytes | Same, on each node |
| Source of truth | The process | Table `scripts (scope, sha, body, loaded, created_utc, last_used_utc)` |
| After restart | Empty, as in Redis | Still there |

- `EVAL` on a script the node has not seen inserts the row before replying, so a later `EVALSHA` works on any node.
  Afterwards the node remembers it, so repeated `EVAL` costs no write.
- `EVALSHA` looks in the compiled cache, then the table, then answers `NOSCRIPT`. Misses are not cached, so a script
  loaded a moment ago on another node is found.
- Redis keeps `SCRIPT LOAD` scripts until a flush and evicts `EVAL` scripts beyond 500, oldest first. Do the same per
  scope (`MaxCachedScripts`), with a byte limit. `loaded` marks the first kind. Cap loaded scripts too, with an error.
- `SCRIPT FLUSH` deletes the scope's rows, raises the scope's epoch, and notifies other nodes. A node that misses the
  message keeps a compiled copy until it next checks the epoch. Running it is harmless, since the SHA identifies the
  content, but `SCRIPT EXISTS` reads the table so that it is right on every node.

### Functions

Libraries are data, not cache: Redis persists them. `FCALL` after `FUNCTION LOAD REPLACE` on another node must run the
new code.

- Table `function_libraries (scope, name, engine, code, created_utc, updated_utc)`, plus function names with a uniqueness
  rule per scope. Table `script_epochs (scope, epoch)`. Both go in the next free migration in `PostgresqlMigrations`
  (10 at the time of writing).
- `FCALL` reads the scope's epoch in the same round trip as its first lock and reloads compiled libraries if it changed.
- `FUNCTION LOAD` runs the library once in a load-only environment, with a 500 ms limit, where only `register_function`,
  logging, and constants work. Validate, then write, so a failed load changes nothing.
- `FUNCTION LIST`, `DELETE`, `FLUSH`, `STATS`, and `HELP` follow Redis. `STATS` reports a running function on this node.
- `FUNCTION DUMP` and `RESTORE` use Redis's payload format (RDB function record, version, CRC-64), so libraries move both
  ways between Redis and PepperX. Reuse the RDB code in `src/PepperX.Core/DataTypes/Rdb/`.

**Surviving a metadata rebuild.** `rehydrate --mode Rebuild` rebuilds PostgreSQL from extent storage. Libraries stored
only in PostgreSQL would be lost. Write each library to the extent volume too, as container manifests are
(`IExtentStorageDriver.WriteContainerManifestAsync`), and read them back during a rebuild.

**Backups.** A backup of all containers includes every library in its metadata export; a one-container backup does not,
because libraries are not tied to a container. A full restore takes `APPEND`, `REPLACE`, `FLUSH`, or `Skip`, default
`APPEND`. Scripts are a cache and are not backed up. Older exports without the field must still restore.

**Memory mode.** Libraries are lost on restart. With H11, files in `FunctionDirectory` load at start; a bad file stops
the node from starting, with the file named.

## Interaction with other features

| Feature | Behavior |
|---|---|
| Pipelining | Replies stay in order. Nothing changes in `DrainAsync`. |
| `MULTI`/`EXEC` | A queued script is one entry of the batch, run by the transaction view. In Memory mode, a batch with an exclusive script takes the container's write gate: make "needs the container" a property of the parsed command, not only of its spec (`DataTypeTransactionRequest.GetContainerWideContainerIds`). In Durable mode the script joins the batch's session, and a script error undoes only the failing command. A limit or kill in Durable mode rolls back the whole `EXEC`. |
| `SCRIPT LOAD` then `EVALSHA` in one `MULTI` | Server commands run after the batch, so the `EVALSHA` would fail. Resolve it while building the batch: a queued `SCRIPT LOAD` makes its script visible to later entries. Apply the same rule to `FUNCTION LOAD` then `FCALL`. |
| `WATCH` | Script writes change key versions, so watches fail as they do for any write. |
| Blocking commands | A push inside a script wakes waiters only after the script ends. In Memory mode a waiter's retry waits on the gate; in Durable mode events are sent after commit. Test that a script which pushes and then pops leaves the waiter waiting. |
| Keyspace notifications | Same events as the commands run directly. Memory mode publishes during the script, Durable mode after commit, in order. |
| `PUBLISH` | In Durable mode, hold messages until commit, because a retry would send them twice. The reply needs a receiver count before sending: add a count method to `IPubSubBroker`. In a rollback nothing is sent. |
| Versioned containers | Each write creates versions as it does in `MULTI`. |
| Analytics | One record for the script with its bytes and time, and inner commands counted under their own names but marked as from a script, so request totals are not inflated. Hot-key tracking includes keys touched inside. |
| `INFO` | `commandstats` counts the script and its inner commands, as Redis does. Add `number_of_cached_scripts`, `number_of_functions`, the `used_memory_scripts*` fields, and `evicted_scripts`. |
| Telemetry | Metrics for runs by outcome, duration, inner commands, gate wait, retries, aborts by reason, cache hits, and compile time. One span per script. Never put script text, keys, or arguments in metrics or spans; use the SHA. |
| Request history | Where scripts arrive over HTTP, store the SHA and length rather than the body. |

## Warden

Warden sees `EVAL` and its arguments but not the commands the script will run, and those cannot be found by reading the
script. Running the interpreter inside Warden would break atomicity. So **the node enforces a policy that Warden
supplies**, which keeps the node unaware of tenants.

### Script context

Add one node command, `PEPPERX.SCRIPTCONTEXT <json>`, in the style of `PEPPERX.SELECT`. It sets connection state:

```json
{
  "Scope": "t:<tenantId>",
  "ChannelPrefix": "t:<tenantId>:",
  "Databases": {
    "0": { "Container": "<backend container>", "AllowedCommands": ["get", "set", "del", "publish"] },
    "1": { "Container": "<backend container>", "AllowedCommands": ["get"] }
  },
  "AllowLog": false,
  "MaxDurationMs": 5000
}
```

- `Databases` lists the only databases a script may reach, and the node resolves database numbers through it. A number
  that is absent is refused. A command that touches two databases must be allowed in both, as Warden requires for the
  same command sent directly. The gates or locks taken are those of the listed databases only, so one tenant's
  multi-database script does not block another tenant.
- The node refuses any inner command not in the current database's `AllowedCommands`. Names are `RespCommandSpec.Name` values, including
  subcommands such as `xgroup|create`. An unknown name in the list is ignored; an absent one is denied.
- It cannot raise a node limit. Without a context the connection has Redis's behavior.
- It runs immediately inside `MULTI` (`_ImmediateInMulti`), because the first script may be queued there.
- `RESET` clears it, so Warden must send it again if it ever forwards `RESET`. Replacing it affects only scripts that
  start later.
- Parsed contexts are cached by content hash, since thousands of connections may share one.

### Authorization

- Add a resource type `Script` (tenant-wide): read for `SCRIPT EXISTS`, `FUNCTION LIST`, `STATS`, and `DUMP`; create for
  `SCRIPT LOAD` and `FUNCTION LOAD`; delete for `SCRIPT FLUSH`, `FUNCTION DELETE`, and `FLUSH`; admin for the two `KILL`
  commands and `FUNCTION RESTORE`. Update the built-in roles in `docs/WARDEN.md`.
- Running a script needs read on `Script` and read on the selected container. That lets the script start. Every command
  inside it is then checked.
- **Building the list.** For each catalog command without `noscript`, Warden takes its `OperationScope` from
  `OperationScopeMap.ClassifyResp` and asks the same authorizer used for direct commands, against each database the
  principal can select. `Unmapped` and system-only commands are excluded. `SELECT`, `MOVE`, `COPY ... DB`, and `FLUSHALL`
  are allowed inside a script exactly when Warden allows them directly. `INFO`, `CONFIG`, and `PUBSUB` are never included
  for tenants.
- Send the context lazily before the first script, and again after `SELECT`, a change of principal, or a new
  authorization epoch. Use the reply queue's `Swallow` action (`RespReplyActionEnum`). If the node refuses the context,
  Warden denies the script and never forwards it without one.
- A permission revoked while a script runs applies to the next script. The script's time limit bounds the delay.

`EVAL_RO` and `no-writes` are extra checks by the node. They never replace authorization.

### Isolation

- **Keys.** An inner command runs on a container listed in the context (H5), and each of those belongs to the same tenant.
  `KEYS` and `SCAN` see the current one. Warden has no per-key grants, so undeclared keys in the container need no extra rule. If such
  grants are added, the context needs key patterns, and container-wide commands must then be refused.
- **Channels.** The node adds `ChannelPrefix` to `PUBLISH` and `SPUBLISH` names. Names starting with `__key` are refused
  before prefixing, matching `RespChannelPrefix.IsKeyspace`.
- **Scripts and functions.** The scope separates them, so two tenants can each have a library named `mylib`, one tenant's
  flush does not affect another, and `SCRIPT EXISTS` reveals nothing about other tenants.
- **Error text.** Check that errors do not contain backend container names or node details.
- **Direct use.** `PEPPERX.SCRIPTCONTEXT` from a tenant is denied, because it is not in the scope map. Add a test.

### Audit

Audit each management command, and each denied script. A script can hide a denial with `pcall`, so Warden cannot rely on
the reply. The node counts denials on the connection. After a script run with a context that excludes any command, Warden
sends a pipelined `PEPPERX.SCRIPTDENIALS` and reads up to 32 distinct command names since the last call, and the number of other refusals as `*`. Warden audits
them with the script's SHA. It skips this call for principals allowed every command, which is the common case.

Record the SHA and size of scripts, never `ARGV` values. Store the source of `FUNCTION LOAD` only if a Warden setting asks
for it.

### Fairness

One tenant's scripts must not starve others. Give Warden settings for concurrent scripts per tenant and a script time
limit, sent in the context. The node queues scripts fairly by scope rather than first come, first served.

## Threat model

Assume any authenticated tenant can send any script.

| Threat | Control |
|---|---|
| Memory corruption in the interpreter | Managed VM; no `unsafe` code in the vendored copy, checked in review; no bytecode loading |
| Escape to files, network, processes, or .NET types | Allow-listed globals; no `require`, `io`, or `debug`; only `os.clock`; no .NET objects visible to Lua |
| Endless loop, or slow library call | Budget checks in the VM and inside library loops; time limit; tests with hostile patterns |
| Memory exhaustion | Accounting before allocation; limits per script and per node; limits on source, reply, and cache size |
| Stack exhaustion, which would kill the process | Depth limits in the VM, compiler, cjson, cmsgpack, table conversion, and reply writing. .NET cannot catch a stack overflow, so test each one. |
| Hash flooding of Lua tables | Randomized string hashing |
| State leaking between scripts | Read-only globals, full reset, discard after abort, leak tests with two scopes |
| Running a command the caller may not run | Node-side allow list; denied by default |
| Reaching another tenant's data, scripts, or channels | Databases listed in the context only, scopes, channel prefix, tests with two tenants that use the same database numbers |
| A multi-database script blocking every database in Memory mode | Time limit; behind Warden, only the tenant's own databases are held |
| Holding locks to block others | Time limit, slots taken before locks, fair queue, connection cap |
| Filling the script table | Limits per scope, with eviction |
| Forged log lines | Escaping, length limit, rate limit; off for tenants by default |
| Timing attacks using `os.clock` | Accepted. Clients can measure time anyway. |

With scripting on by default (H9), everyone who can reach the port of a node without Warden can use its CPU. They can
already run `FLUSHALL`, so this is not a new trust level, but the docs must say it.

Run a security review of E1, E3, and E10 by someone who did not write them before scripting is enabled in Warden.

## REST, WebSockets, and MCP

First release: no change. `DataTypeService` keeps refusing script commands; change only the message, from "scripting is
not supported." to "scripting runs only over RESP."

Later (E14, H10):

- **REST and WebSockets**: allow `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, `FCALL`, and `FCALL_RO` on `/command` and
  `/transaction`, under `Resp.Scripting.AllowOnCommandInterface`. `SCRIPT` and `FUNCTION` stay RESP-only. `Key` in the
  request is not meaningful for a script, so `KeyIndex` must reject it; callers give `numkeys` and keys in `Arguments`.
- **MCP**: a separate setting, off by default. An AI agent writing and running code against stored data is a different
  risk from an application running a fixed script.
- **Warden over HTTP** needs the script context too. Send it in a header that Warden always removes from client requests.
  `RestPayload`, the WebSocket interceptor, and the MCP classifier must call the same policy builder. Until that exists,
  Warden keeps denying scripts on these protocols.

## Settings

New class `ScriptingSettings` at `Resp.Scripting`, with validation, clamping, and environment overrides like its peers.

| Setting | Default | Notes |
|---|---|---|
| `Enabled` | `true` (H9) | Off: script commands answer `unknown command`, exactly as today, and are absent from `COMMAND` |
| `BusyReplyThresholdMs` | 5,000 | Live through `CONFIG SET`. Also how long a script waits for a free slot, in both modes |
| `MaxDurationMs` | 30,000 | 0 means no limit |
| `MaxMemoryBytes`, `MaxTotalMemoryBytes` | 64 MiB, 512 MiB | |
| `MaxConcurrent` | 0, meaning processor count | In Durable mode at most a quarter of `Database.MaxPoolSize` |
| `MaxCommandsPerScript`, `MaxScriptBytes`, `MaxReplyDepth` | 100,000, 1 MiB, 128 | |
| `MaxCachedScripts` | 500 | Per scope; scripts from `SCRIPT LOAD` do not count |
| `MaxCacheBytes` | 64 MiB | Per scope, for scripts and again for function libraries |
| `SharedPathEnabled` | `false` | Switch for the shared path of E11, off until a clean independent review |
| `FunctionDirectory` | empty | Memory mode only (H11) |
| `AllowOnCommandInterface`, `AllowOnMcp` | `false`, `false` | E14 |

Warden: `Scripting.Enabled` (default `false`), `MaxConcurrentPerTenant` (4), `MaxDurationMs` (5,000),
`AuditFunctionSource` (`false`), and `AllowLog` (`false`).

Every node of a cluster must use the same settings. The node logs its scripting settings at start.

## Tests

New suites go in `src/Test.Shared/Suites/`, run by all three runners.

**Unit**

- `LuaConformanceSuite`: the Lua 5.1 test suite from lua.org, minus parts that need removed libraries. List each skipped
  file with its reason. Confirm its licence before copying it into the repository.
- `LuaLibrarySuite`: cjson, cmsgpack, struct, and bit, with vectors captured from Redis.
- `LuaLimitsSuite`: each limit, including abort inside `pcall`, coroutines, `table.sort` comparators, and `gsub`
  callbacks, plus hostile patterns and nesting.

**Differential, against the pinned Redis**

- `RespScriptParitySuite` and `RespFunctionParitySuite`, built on `RedisParityRunner`, under RESP2 and RESP3, in both
  modes: every conversion, error string, flag, forbidden command, and `HELP` text. Start from the captured strings above.
- A check that calls every command in the catalog from a script and directly, comparing the replies.
- `RespScriptFuzzSuite`: generate random scripts from a small grammar and compare replies and final state. Compare
  `pairs`-dependent output without order. Extend `RespFuzzGenerator`.
- Number formatting over millions of random doubles through `tostring`, `redis.call` arguments, and cjson.

**Isolation**

- Read-modify-write scripts on undeclared keys, raced against RESP commands, `MULTI`, REST `PUT`, S3 `PUT`, expiry, and
  eviction. The final counts must be exact, in both modes.
- Scripts that take keys in opposite orders, on two nodes, for a long run: no lost updates, no stuck script, and few
  errors after retries.
- Failure injection with `BeforeCommitHook`: no events, messages, or files remain, and a retry happens once.
- Kill a node during a script: nothing is committed and locks are released.
- Scripts that cross databases in opposite directions, with `MULTI`, container creation, and container deletion running at
  the same time: no hang and exact counts, in both modes.
- `MemoryContainerGate` with timeouts: no lost wakeup, no leaked hold.

**Multi-node**: load on one node and run by SHA on another; `FUNCTION LOAD REPLACE` seen by the next `FCALL` elsewhere;
flush and kill across nodes; the same with notifications blocked.

**Real clients**, pinned in `tests/clients.env`, following `tests/ioredis` and `tests/redis-py`: redis-py `Lock` and
`register_script`; ioredis `defineCommand`; BullMQ with delayed, prioritized, rate-limited, repeated, and parent jobs;
node-redlock; StackExchange.Redis `ScriptEvaluate` and `LuaScript`; DistributedLock.Redis; asynq; Sidekiq; and
Redisson. Each runs on Memory, two-node Durable, and Warden. Where a project's own tests can target a server address,
run those and record failures.

**Warden**

- For every catalog command and several roles: allowed inside a script exactly when allowed directly. This is the most
  important test in the plan. Generate it from the catalog so new commands are covered automatically.
- Two tenants with the same library, function, channel, and key names.
- Two tenants that use the same database numbers, with scripts that call `SELECT`, `MOVE`, `COPY ... DB`, and `FLUSHALL`.
- Extend `WardenBreachSuite` and `WardenCoverageSuite`. Denials hidden by `pcall` still reach the audit log.

## Performance targets

Measure with `bench/`, rebuilding images for each pass. Compare with Redis in Memory mode only. Targets marked (P) are
proposals. E0 confirmed the two that depend mostly on the interpreter; the others depend on engine commands and
were not measured (E13).

| Scenario | Target |
|---|---|
| Any existing benchmark, scripting on but unused | Within 2% of before, including S3 and REST writes in Memory mode, which gain a gate entry |
| Compare-and-delete by SHA, Memory, many keys, shared path | At least 60% of Redis's throughput (confirmed as a target in E0) |
| Same script, exclusive path | At least 25% of Redis's throughput (confirmed as a target in E0) |
| BullMQ add and process, Memory | At least 40% of Redis's jobs per second (P) |
| Script of N commands, Durable | No slower than `MULTI` with the same N commands, plus 10% (P) |
| `EVALSHA` on a cached script | No lookup in PostgreSQL |
| Unrelated containers during a long script | No measurable change |
| Through Warden, after the first script on a connection | One extra swallowed reply at most, and none for principals allowed every command |

## Work items

### E0. Decisions, interpreter gate, and parity corpus

Status: Done on branch · Depends on: none · Size: M

- [x] E0.1 **[HUMAN]** Record answers to H1 to H11. Done 2026-12-16.
- [x] E0.2 Build the parity corpus: scripts from the libraries in [Why people need it](#why-people-need-it), with source
      and licence, the captured error strings, and probes for each language feature. Where a licence does not allow
      copying, fetch at test time. Claude, 2026-12-16.
- [x] E0.3 Run the corpus on Lua-CSharp. List each difference with the patch it needs. Claude, 2026-12-16.
- [x] E0.4 Prototype read-only tables, memory accounting, an uncatchable abort, and an interruptible pattern matcher.
      Claude, 2026-12-16.
- [x] E0.5 Measure the targets that depend on the interpreter, and confirm or change the (P) values. Claude, 2026-12-16.
- [x] E0.6 ~~Read~~ Observe Redis's `math.random` seeding and number-to-argument conversion and write down the exact rules.
      Observed rather than read, because of Redis's licence. Claude, 2026-12-16.

Acceptance: the three gate conditions have written evidence. If one fails, ask the maintainer before E1 starts.

Log:

**2026-12-16, Claude. The gate passes.** All results are from Lua-CSharp's main branch at commit
`0fb05ff0457b7174baec4b546c86d900090f0f5c` (2026-11-12), not the 0.5.8 package, on .NET 10 and an Apple silicon Mac.
"Prototype" is that commit with the E0.4 changes. It is not in the repository; E1 brings it in.

*Condition 1, the corpus compiles and each gap has a patch: met.* All 656 scripts from 12 libraries compile on Redis 8.12.1
and on the prototype. 655 are in `src/Test.Shared/Fixtures/scripting/corpus/` (`SOURCES.md` there has commits, licences, and
which Lua features they use); Sidekiq's is LGPL and is fetched at test time. `probes.txt` next to it has 615 one-line
language probes, with Redis's answers captured by `tests/scripting/capture_probes.py`. The prototype, which has no 5.1
changes yet, gives the same answer for 297. The other 318 fall into these groups:

| Difference | Patch (E1.2 unless noted) |
|---|---|
| No `loadstring`, `unpack`, `gcinfo`, `table.getn`, `maxn`, `foreach`, `foreachi`, `setn`, `math.mod`, `log10`, `pow`, `string.gfind` (about half of the 318, because many probes call `loadstring` or `unpack`) | Add the functions |
| 5.2 additions: `table.pack`, `table.unpack`, `rawlen`, `bit32`, `%g` in patterns, `%a` in `format`, second argument of `math.log`, `rep` separator, extra `xpcall` arguments, `_VERSION` | Remove, or use the 5.1 form |
| `goto` is a keyword, `::label::`, `\x` and `\z` escapes, hexadecimal fractions, empty statements, the ambiguous call check, 60 upvalues, 200 nested levels | Scanner and parser |
| Implicit `arg` table in vararg functions | Compiler |
| Error text: variable names before the type, "perform arithmetic on", "concatenate", `user_script:1:` positions, compile errors | Message builder |
| `__len`, `__pairs`, `__ipairs` honored for tables; comparison metamethods called for different types | Use the 5.1 metamethod rules |
| Library arguments: `%d`, `%x`, `%u` conversions, `sub` with fractions and infinities, `tonumber` with a base, `gsub` with a negative count, `table.insert` and `remove` outside the array, `%s` with a value that is not a string | Library functions |
| A coroutine can yield through `pcall`, an iterator, or a metamethod; Redis refuses | Refuse with the 5.1 text |
| `math.random` sequence | Replace the generator, see below |
| Read-only tables, missing globals, and `-0` | Text and `_G` setup (E1.3, E3) |

*Condition 2, limits hold and cannot be caught: met.* 116 hostile scripts ran, each in its own process, with a 500 ms limit
and a 64 MiB limit. They cover loops, pattern matching, string and table growth, the parser, metamethods, coroutines, and
host calls that suspend.

| | Unmodified | Prototype |
|---|---|---|
| Still running 7.5 s after the limit | 12 | 0 |
| Process crash (stack overflow) | 7 | 0 |
| Longest run | no end | 527 ms |
| Run with a 192 MiB limit on the process heap | not run | all end, none runs out of memory |

- `pcall`, `xpcall`, `load`, and coroutines rethrow the abort, and every later check fails again.
- The memory limit counts reachable object bytes. The process can grow further with garbage that .NET has not collected:
  356 MiB in the worst case (`string.format('%q')` in a loop), but 173 MiB under the 192 MiB heap limit. So set a container
  memory limit, and treat "1.5 times" in E1 as reachable memory, not process size.
- Three problems appeared only when the test looked for them, and E1's suite must keep the cases: an error that unwinds
  through nested `pcall`s **after a host call suspends** overflows the stack and kills the process, with as few as 100 levels;
  abandoned coroutines stay reachable through the cancellation token, so a script can pass its memory limit (821 MiB
  against 64); and a script can catch an out-of-memory error. The prototype fixes all three.
- **Upstream's VM uses unchecked memory access** (`Unsafe.Add`, `Unsafe.As`, pointers), so "managed and memory-safe" in the
  [options table](#options) was not true of it. The prototype removes it and compiles with unsafe code disabled, at no
  measurable cost.
- Frozen tables hold against assignment, `rawset`, `table.insert`, `table.remove`, `setmetatable`, `__newindex`, and loaded
  code. The metatable of strings must be frozen too.
- Upstream's own tests: 1,355 of the 1,562 that still compile pass. The 207 failures test removed libraries and bytecode, the
  lower call-depth limit, or cancelling a coroutine by token, which the budget replaces. 64 test files that use removed
  types were left out, so E1 must check that they do not cover anything we keep.

*Condition 3, performance: met by a profile, not by an end-to-end benchmark, which needs E4 and E6.* Compare-and-delete
takes 250 ns in the interpreter with a stub for `redis.call`. With the Memory engine behind it, in process and without
network or the E4 gate:

| Script | Redis, pipelined, 50 connections | PepperX engine, 1 thread | PepperX engine, 4 threads |
|---|---|---|---|
| Compare-and-delete, key absent | 0.94 to 1.08 M/s | 1.3 to 2.4 M/s | 2.0 to 4.8 M/s |
| SET, then compare-and-delete that matches | 0.67 to 0.72 M/s | 0.43 M/s | 0.69 M/s |

The Redis numbers include its protocol work and the PepperX numbers do not, so this shows room rather than a result. The
second row is slower because creating and deleting a key costs about 1.9 microseconds in the engine; the same three
commands without Lua run at 0.52 M/s. If E13 misses the shared-path target, that is the place to look. Over two
noisy runs, the prototype was 35 to 50% slower than upstream in table-field access, 20 to 30% in array access, and mostly
within 15% elsewhere. E1 should improve the first two.

*`math.random`.* The generator is POSIX `lrand48`: `X = (0x5DEECE66D * X + 0xB) mod 2^48`, seeded with
`X = (seed mod 2^32) * 2^16 + 0x330E`, and each draw is `(X >> 17) / 2147483647`. Every captured value matches. The state lives across
scripts: a seed set by one script affects the next.

*Numbers as command arguments.* The shortest digits that read back to the same double, written in full up to at least
`2^64` (`2^63` gives `9223372036854776000`) and with an exponent at `1e+20`; small numbers in full down to `0.000001`, then
`1e-7`. `-0` gives `0`; infinities and NaN give `inf` and `nan`. Booleans and tables are an error. `tostring` and `..` use
`%.14g` instead.

*Processor differences.* Redis's answers for doubles that do not fit an integer, and the sign of NaN, depend on the
processor: `return 1/0` gives `-9223372036854775808` on x86-64 and `9223372036854775807` on arm64. 17 probes differ. Both are captured
(`probes.x86-64.json`, `probes.arm64.json`). PepperX gives the x86-64 answer on every processor, because most Redis servers
run there.

*Found for later items.* No script in the corpus uses metatables, so nothing needs weak tables; `__mode` would be accepted
and ignored, which is a new difference for the maintainer to accept or refuse in E1.3.

### E1. Interpreter

Status: Done on branch, upstream pull request 401 open · Depends on: E0 · Size: XL

- [x] E1.1 Vendor the source with its licence, commit, notices, links, and change list, as
      [Recommendation](#recommendation) says; remove file, module, and process support. Decide whether it follows repository code style or stays close to upstream, and record it.
- [x] E1.2 Lua 5.1 syntax, library functions, coercions, number formatting, and error text.
- [x] E1.3 Read-only tables, and weak tables if the corpus needs them.
- [x] E1.4 Budget checks, memory accounting, depth limits, and uncatchable abort, including inside library loops.
- [x] E1.5 Compiled prototypes shared across states, and a state pool with reset.
- [x] E1.6 `LuaConformanceSuite` and `LuaLimitsSuite`.
- [x] E1.7 Open pull requests upstream for the general fixes, and record their links in the change list.

Acceptance: the conformance suite passes apart from listed skips; no hostile script in the suite runs more than 250 ms
past its limit or allocates more than 1.5 times its memory limit; no input crashes the process in an extended fuzz run.

Log:

- 2026-12-16. Vendored from commit `0fb05ff0`, internal, without host access or unsafe code. It keeps upstream's code style, so that
  upstream fixes can still be compared; its `README.md` records that and lists every change.
- *Conformance.* All 655 corpus scripts compile. 968 probes (353 added in this item) were captured from Redis 8.12.1 on x86-64
  and arm64; 960 give the same answer. `LuaConformanceSuite` lists the other 8 and why: 3 use `string.dump` (accepted
  difference 2), 2 measure how deep calls can nest, 1 prints the last digit of `tan`, which depends on the platform, 1 prints a
  table address that the capture hides, and 1 lists the globals and waits for E2 and E3.
  Besides that, 24,000 random expressions and library calls gave Redis's answer, apart from table addresses.
- *Limits.* 133 hostile scripts end within 250 ms of a 300 ms limit, inside 64 MiB of reachable memory. `pcall`, `xpcall`,
  coroutines, and library callbacks cannot catch a limit. 3 million changed scripts caused no crash and no internal .NET
  error, after two bugs that this fuzzing found were fixed (`xpcall` with extra arguments; `for` with more than three
  expressions).
- *Speed* against unmodified upstream: table fields about 25% slower, everything else equal or faster. Array access is
  no longer slower.
- *For the maintainer to accept or refuse:* the length of a table with holes can differ after it has grown, because it
  depends on the size of Redis's hash part. Constructors, `unpack`, and tables that only lose elements agree. Lua calls every
  such length valid. No script in the corpus relies on it. Also `__mode` (weak tables) is accepted and ignored.
- 2026-12-16 (Claude): a 30-minute fuzz run on the Release build at `dc16b756` ran 33,531,534 changed scripts (seed 1091622047)
  without an internal error.

### E2. Runtime libraries

Status: Done on branch · Depends on: E1 · Size: L

- [x] E2.1 cjson.
- [x] E2.2 cmsgpack.
- [x] E2.3 struct.
- [x] E2.4 bit.
- [x] E2.5 `math.random`.
- [x] E2.6 Vectors captured from the pinned Redis, with a script in `tests/resp/` to recapture them.

Acceptance: all vectors match. Every library respects budget, memory, and depth limits.

Log:

- 2026-12-16 (Claude): `cjson`, `cmsgpack`, `struct`, and `bit` written from observed answers, not from Redis's source. 1,123 probes
  captured from Redis 8.12.1 on x86-64 match, with 1 skip (the length of a table with holes). 1.2 million random calls gave equal
  answers, and 56 hostile scripts stayed within the limits. cjson options are reset between scripts. The capture script is
  `tests/scripting/capture_library_vectors.py`.

### E3. Script host

Status: Done on branch · Depends on: E1 · Size: L

- [x] E3.1 `ScriptHost`, the `redis` object, and protected globals.
- [x] E3.2 Conversions both ways, sharing downgrade rules with `RespReplyWriter`. Copy buffers, since engine replies can
      alias stored bytes (`DataTypeContext.SharesBuffers`).
- [x] E3.3 Inner dispatch: arity, `noscript`, read-only, cross-database, memory, and context checks, in Redis's order.
- [x] E3.4 `IScriptServerCommands` for keyless commands.
- [x] E3.5 Error text with SHA and line.
- [x] E3.6 Classify scripts as single-database or multi-database, and run `SELECT`, `MOVE`, `COPY ... DB`, and `FLUSHALL`.

Acceptance: host tests pass on a fake engine, and every row of the conversion and error tables has a test.

Log:

- 2026-12-16 (Claude): 591 host probes captured from Redis 8.12.1 on x86-64 pass under RESP2 and RESP3, on the real engines.
  `IScriptServerCommands` is `RespScriptServer`.
- Found on the way: whether booleans are converted as RESP3 depends on `redis.setresp`, not on the client (table corrected). A
  reply nested too deep has `-ERR reached lua stack limit` at that place. `SELECT` in a script does not change the caller's database.
- 2026-12-16 (separate agent that did not write it): security review of E3, E6, E7, and E9 at `dc16b756`, against a running Release
  build. 3 high, 4 medium, and 2 low findings. No crash, no way to catch an abort, and no broken atomicity. All nine are fixed, with
  tests T-EVAL-40 to 46:
  - High: error codes made up by scripts stayed in the statistics for good, at any size, and `INFO` showed them to everyone. They now
    have a format, a length, and a number.
  - High: the cache did not count nested functions, so 64 MiB could become gigabytes. The size now covers the whole script.
  - High: in Memory mode a loop of slow commands ran far past the time limit (49 s at a limit of 2 s). The limit and kill are now
    checked before and after each command. One command still runs to its end.
  - Medium: one script could fill PostgreSQL's lock table. Scripts now have a share of it. Two or more nodes can still fill it together.
  - Medium: `redis.log` had no limit on messages. Medium: limits did not cover a whole `MULTI`. Medium: replies were counted too low,
    and not at all until they were sent.
  - Low: clients that had left kept slots while they waited for a key. Low: tiny loaded scripts had no limit by number.
- Also fixed: a kill that came as the script ended could answer `OK` although the script committed. Clean-up after a stopped script could
  run into that script's limits, which replaced the error text.
- Left for E10: the policy interface does not see the target of `COPY ... DB` and `MOVE`, nor channels. Left for E13: scripts that wait
  for a busy database keep their slots, so scripts of other databases can get `BUSY`.
- Not covered by the review: E8, messages between two live nodes, container deletion during scripts, eviction, and the interpreter line
  by line (E1 had its own review).

### E4. Memory mode isolation

Status: Done on branch, 2% target not measured (E13) · Depends on: E0 (H3) · Size: L

- [x] E4.1 Write the failing test first: a REST write racing a holder of the container write gate.
- [x] E4.2 Gate entry on every stripe-only path; audit for nested entry; add the debug assertion.
- [x] E4.3 Evictor `TryEnterRead`, and the reservation mode for scripts that have written.
- [x] E4.4 Gate waits with a timeout for `BUSY`.
- [x] E4.5 `ScriptExecuteAsync` in the Memory engine, driven by a C# delegate in tests.
- [x] E4.6 Take all database gates in order for multi-database scripts, including databases created meanwhile.
- [x] E4.7 Benchmark REST, S3, and RESP writes before and after.

Acceptance: race tests give exact results, no hang in a long mixed run, and the 2% target holds.

Log:

- 2026-12-16 (Claude, separate agent): the race is real. With the write gate held, a REST `PUT`, an S3 `PUT`, and a REST `DELETE`
  committed; 12,000 racing updates ended at 11,814 with 95 failed writes. After the fix both tests are exact. The old gate had two
  more faults, both fixed: a canceled writer could let two holders in, and writers could starve readers.
- Listings, scans, and index reads stay without the gate, so they can see a script midway.
- In-process comparison, paired medians: REST `PUT` +0.2%, S3 `PUT` +1.5%, RESP `SET` -0.7%, pipelined `SET` +5.3%. The intervals for
  REST and S3 are wider than 2%, and engine-only `SET` with 16 workers varied from -17% to +24% between launches. **The 2% target is
  not proven**; E13 repeats this over many launches, on images.

### E5. Durable mode isolation

Status: Done on branch · Depends on: E0 (H4) · Size: L

- [x] E5.1 Test whether an S3 or REST write can interleave with `MULTI` and a script. If it can, make the object path take
      the engine's lock first, and write down the rolling-upgrade behavior.
- [x] E5.2 Split `TransactionExecuteLockedAsync` so scripts and `EXEC` share the attempt loop.
- [x] E5.3 Record locks per attempt, take the recorded set first on retry, and use the final-attempt script lock.
- [x] E5.4 Commit after a script error; roll back after abort or infrastructure failure.
- [x] E5.5 Confirm that reads see staged writes and that the cache never holds rolled-back data.
- [x] E5.6 Batch lock, savepoint, and command; skip savepoints for commands that cannot write.
- [x] E5.7 Connection cap.
- [x] E5.8 Multi-database scripts, including `FLUSHALL`, and opposite-direction tests on two nodes.

Acceptance: opposite-order scripts on two nodes lose no updates; failure injection leaves no events, messages, or files;
existing `MULTI` suites still pass.

Log:

- 2026-12-16 (Claude, separate agent): the race is real for four object paths (deletes, creates without overwrite, tag and metadata
  updates, expiry sweeper); they now take the engine's lock first. It is complete only when every node is upgraded.
- A retry takes the recorded locks in order, and the last attempt takes one lock shared by all scripts. Round trips in `MULTI`: `GET`
  4 to 1, `SET` 6 to 4. Scripts use at most a quarter of the connection pool.
- Known gaps: an expiry file can stay after a failed `COMMIT`; `FT.*` changes are not undone; a `PUT` that keeps its TTL reads the old
  expiry outside the lock; `FLUSHDB` and container deletion take no key locks; a tag update on a very busy key can answer 409.

### E6. `EVAL` family and script cache

Status: Done on branch · Depends on: E3, E4, E5 · Size: L

- [x] E6.1 `ScriptCommand`, its parser, and specs for the four `EVAL` commands. Keep `COMMAND` byte-identical to Redis.
- [x] E6.2 `SCRIPT LOAD`, `EXISTS`, `FLUSH`, `HELP`, and the `DEBUG` refusal.
- [x] E6.3 Compiled cache, the `scripts` table and migration, eviction, epochs, and notifications.
- [x] E6.4 `ScriptingSettings`, including the off state that matches today.
- [x] E6.5 Analytics operation IDs for the new commands; check how IDs are assigned so stored data keeps its meaning.

Acceptance: redis-py `Lock`, node-redlock, and BullMQ's basic flow pass in both modes. `EVALSHA` works on a second node.
With the setting off, existing suites pass unchanged.

Log:

- 2026-12-16 (Claude): `RespScriptSuite` compares arguments, errors, `SCRIPT`, flags, `COMMAND`, `CONFIG`, and replies with Redis in both
  modes. redis-py `Lock`, node-redlock, and BullMQ pass in both modes (T-EXT-170, T-EXT-171; also run against Redis itself).
  `EVALSHA` works on a second node. With `Enabled` false the commands are unknown.
- Scripts need no epoch: a SHA-1 names its text, so an old copy is harmless. A node tells the store again every 5 minutes which scripts it
  uses, and so also notices a flush that it missed.
- `MaxCacheBytes` (64 MiB) is new: a limit by count alone allows 500 scripts of 1 MiB for each scope.
- E6.5: operation IDs exist only in the process and data is stored by name, so new commands change nothing that is stored.

### E7. Limits, kill, and busy replies

Status: Done on branch · Depends on: E6 · Size: M

- [x] E7.1 Run registry, admission with fair queueing by scope, and node memory limit.
- [x] E7.2 `SCRIPT KILL` on one node and across nodes.
- [x] E7.3 `BUSY` and `EXECABORT` in Memory mode; the two `CONFIG` names.
- [x] E7.4 Abort on client disconnect and on shutdown.

Acceptance: an endless script is stopped by kill and by time limit in both modes, and the node serves other containers at
normal latency meanwhile.

Log:

- 2026-12-16 (Claude): kill, busy replies, `EXECABORT`, and disconnects tested in both modes, and kill across two nodes.
- Scripts do not yield their thread. The server raises the thread pool's minimum by the number of scripts that can run at once, and the
  operating system divides the processors. Commands in another database answered at normal speed beside an endless script.
- When a client disconnects in Memory mode, a script that has written goes on, as in Redis: stopping it would leave half of its writes.
  The time limit still applies.

### E8. Functions

Status: Done on branch · Depends on: E6, E7 · Size: L

- [x] E8.1 Load environment, `register_function` in both forms, name and flag checks.
- [x] E8.2 Tables, epoch check, and reload.
- [x] E8.3 `FCALL`, `FCALL_RO`, and all `FUNCTION` subcommands.
- [x] E8.4 `DUMP` and `RESTORE`, tested in both directions with the pinned Redis.
- [x] E8.5 Manifest on the extent volume, rebuild, and backup and restore.
- [x] E8.6 `FunctionDirectory` for Memory mode.

Acceptance: a library loaded on one node runs on another at once, and survives restart, full backup and restore, and
`rehydrate --mode Rebuild`.

Log:

- 2026-12-16 (Claude): `RespFunctionSuite` compares the first line, `register_function`, the load environment, `FCALL`, every `FUNCTION`
  subcommand, and functions in `MULTI` with Redis 8.12.1, in both modes. On two nodes, each of 25 `LOAD REPLACE` was used by the next
  `FCALL` on the other node. Eight clients loading at once lose no library.
- Every `FCALL` runs the library's code again in a clean state (accepted difference 6).
- The epoch is read with a statement of its own before each `FCALL`, not together with the first lock. That is one more round trip in
  Durable mode; E13 measures it.
- A change is based on an epoch and fails if that has moved, so one check in the code covers
  duplicates on all nodes. No notification is needed.
- The `redis` table of a library that loads has only `register_function`, `log`, and constants, and a copy that the library keeps stays
  so. Functions have no `breakpoint`, `debug`, or `replicate_commands`. Both are as in Redis.
- `MaxCacheBytes` also limits the source of all libraries in a scope.
- The extent volume holds a copy for each scope in `.functions/`, written while the database holds the scope's lock. A rebuild continues
  with a higher epoch. If a commit fails after the copy was written, the copy is one change ahead until the next change.
- A full restore stores the libraries before the objects and checks all of them first. A conflict answers 409 and changes nothing.
  Libraries that are the same are no conflict. The names of functions are stored after all, so that restoring needs no Lua.
- 2026-12-16 (separate agent that did not write it): security review of E8 and of what the review of M1 had left out, at `35e0665d`.
  3 high, 5 medium, and 6 low findings, each reproduced. No crash, no way out of the load environment, no state that leaks between
  calls, and no read-only function that changed a key (397,000 calls). Forged `NOTIFY` messages, containers deleted during scripts,
  eviction, and races between two nodes gave no finding. Fixed, with tests T-FUNC-40 to 46:
  - High: descriptions and the objects of registered functions did not count, so 25 KB of libraries took 3.6 GB. They count now, and
    the size is stored with the library (migration 13).
  - High: one stored library that a node could not load made every `FUNCTION` and `FCALL` fail there, `FUNCTION FLUSH` as well. A node now
    compiles a stored library when one of its functions is called. Only that library's callers see an error.
  - High: `FUNCTION RESTORE` decompressed everything before it checked the sizes. Now it reads one library at a time, checks the length
    first, and counts the memory. A data `RESTORE` refuses an impossible compressed length as well.
  - Medium: the first `FUNCTION LOAD` after a loss of the database overwrote the last copy of the others. They are put back first.
  - Medium: `FUNCTION RESTORE` had no limit for all libraries together (now 5 s). `FUNCTION KILL` still does not stop it, as in Redis.
  - Medium: an error of `FUNCTION LOAD` after the commit replaced the replies of the whole `EXEC`. It is now in its own place. Names have
    a limit of 1,024 characters, because PostgreSQL cannot index longer ones.
  - Medium: one damaged file in `.functions/` stopped a whole metadata rebuild. It is reported now.
  - Low: restoring with `Flush` a backup without libraries deleted nothing; `redis.log` at load had no limit and ran again on each call;
    the replies of `FUNCTION LIST` and `DUMP` did not count as memory.
- Left as it is: `SELECT` in a read-only function can create the empty container, as a direct `SELECT` and `GET` do. Documented: one function
  with `SELECT` makes its whole library hold all databases in Memory mode; each `FUNCTION LOAD` rewrites the copy on the extent volume.
- The review also found that a RESP connection keeps using a container that was deleted and created again. That is older than this work and
  is fixed separately.

### E9. Transactions, events, analytics, telemetry

Status: Done on branch · Depends on: E6 · Size: M

- [x] E9.1 Scripts inside `EXEC`, including the load-then-run rule.
- [x] E9.2 Deferred `PUBLISH` with a receiver count in Durable mode.
- [x] E9.3 Blocking waiters, `WATCH`, and keyspace notifications.
- [x] E9.4 Analytics, `INFO`, metrics, spans, and a Grafana panel.

Acceptance: every row of [Interaction with other features](#interaction-with-other-features) has a test.

Log:

- 2026-12-16 (Claude): scripts in `EXEC` compile and take their slot before the locks. `SCRIPT LOAD` then `EVALSHA` works in one `MULTI`.
- Durable mode published the events of string writes after all other events of a transaction. Fixed; it affected `MULTI` as well.
- Inner commands are an analytics dimension (`groupBy=scriptCommand`), so request totals stay the same.
- Open: a test for versioned containers, and one for request history (no script arrives over HTTP before E14).

### E10. Warden

Status: Done on branch · Depends on: E7, E8, E9 · Size: XL

- [x] E10.1 Node: `PEPPERX.SCRIPTCONTEXT` and `PEPPERX.SCRIPTDENIALS`, allowed inside `MULTI`, in the extension table.
- [x] E10.2 Scope map entries, the `Script` resource type, and built-in role changes with a migration in all four
      database providers.
- [x] E10.3 Policy builder from the catalog, cached by principal, container, and epoch.
- [x] E10.4 `RespSessionHandler`: lazy context, swallowed replies, refresh, and fail closed.
- [x] E10.5 Channel prefix, scopes, error text, audit, settings, and per-tenant limits.
- [x] E10.6 Tenant deletion removes the tenant's scripts and libraries.
- [x] E10.7 A review by someone who did not write it.

Acceptance: the generated "inside equals direct" test passes for every command and role; the breach suite finds no
cross-tenant access; BullMQ runs for two tenants at once with the same queue name.

Log:
- 2026-12-16, node side (E10.1). `RespScriptContextSuite` (T-SCTX-01 to 11) in both modes. The contract is in `docs/RESP_API.md`.
  Decisions:
  - A context lists containers by name, and command names once for all containers that share them. An unknown property is an error,
    because it could be a restriction that this node does not know.
  - `MOVE`, `COPY ... DB`, `SELECT`, and `FLUSHALL` are checked in every database they touch.
  - In Memory mode a script that may reach other databases holds only those of its context, so tenants do not block each other.
    Without that, T-SCTX-09 fails with a wait of 1.2 s.
  - Different from the text above: `PUBLISH` to a name starting with `__key` gets the prefix and is not refused, as with a direct
    `PUBLISH` through Warden. With the prefix it cannot be taken for a notification.
  - Behind Warden a script can select only databases that exist already, and `FLUSHALL` in a script empties the tenant's databases only.
  - Scripts, functions, transactions, pub/sub, server commands, and the catalog: 334 passed, 0 failed, 13 skipped. T-SCTX and
    container selection: 42 passed.
- 2026-12-16, Warden side (E10.2 to E10.6). Off by default (`scripting.enabled`). Warden sends the rules of a connection before its first
  script, after a change, and before `EXEC`, and denies the script when the node does not accept them.
  - The generated test compares every catalog command, direct and in a script, for five tenant roles on two databases and for a system
    administrator. Exceptions, listed in the test: the `PUBSUB` subcommands and `INFO` are refused in scripts, because Warden writes or
    rewrites those replies itself.
  - Nobody may send `PEPPERX.SCRIPTCONTEXT` or `PEPPERX.SCRIPTDENIALS` through Warden, system administrators included.
  - BullMQ runs for two tenants with the same queue name, prefix, job IDs, and database.
  - `WardenDatabase` and `WardenScript` on SQLite, PostgreSQL, MySQL, and SQL Server: 23 of 23 on each. Warden dashboard 491 of 491.
  - Fault found on the node: a context that gave one container two database numbers was refused. It is accepted now when both entries
    allow the same commands (T-SCTX-12).
  - Not tested: clean-up of a deleted tenant on several nodes, the 503 answers when that clean-up fails, the cost in speed.
  - Older than this work: a tenant without a database 0 must send `SELECT` before its first command. ioredis and BullMQ do not.
- With scripts off by default, the affected suites gave 367 passed, 0 failed, 9 skipped (at `35e0665d`; the default was changed back).
- 2026-12-16 to 18, four independent reviews (E10.7). Every finding is fixed, each with a test that failed before, except where noted.
  The fixes of the fourth round have not been reviewed again.
  - Older than scripting, and published in 0.3.0: Warden's view of a connection follows the node's answers; JSON and inline commands that
    the node could read differently; commands behind the wait of a client that left ran in database 0 of the node; `429` from 30 requests on.
  - First review (`bc8ff405`, `5a3a0f27`): audit events in batches; script changes in a `MULTI` are recorded whatever becomes of it;
    `PEPPERX.SCRIPTDENIALS` ends with `*`; one scope leaves a slot for others; a deleted tenant is disabled first, and its scripts go last.
  - Speed (`b6b49c26`): commands behind `MULTI`, `EXEC`, and `DISCARD` do not wait. 20 transactions per write: 9,575 per second before,
    173,410 after; 181,715 before the state fix.
  - Second review (`80acea19`): audit limits are charged to the caller, never to a tenant that was only named; `EXEC` checks queued commands
    again; at most 8 scripts run ahead of a permission change; WebSocket replies with keys that differ in case; a failed delete does not
    enable a tenant again.
  - Third review (`233d9ce9`, `9d9e8f88`, `031887d1`): the audit queue is divided by tenant and then by caller (60 of 60 denials keep their
    details in another tenant's flood, 24 before), with a model test (2,000 random runs); failures name the key or user; records wait
    while the database takes no writes (0 of 5 kept before, 5 after); `401` for expired and revoked tokens; a drain answers what was read.
  - Fourth review, of `08ec3be2` (2026-12-18): fit to merge with conditions. It held: about 1,050 random pipelines, none in database 0 of
    the node, another tenant, or a refused database; no event forged into another audit share; `*` reaches the audit. Fixed:
    - A client that sent more behind a wait and then hung up was not noticed, and what it sent ran (3 of 3; 50 such clients left 50 node
      connections). Warden reads on until the answer comes (`WardenRespState.LeftAfterMore`). 0.3.0 has it.
    - After 100 different denials of a caller in 5 s, further ones were merged and kept the first one's path, so a Viewer's refused delete
      of `payroll` was nowhere. Different events are no longer merged; without room they are counted (`WardenAuditShares.Distinct`).
    - One tenant's unread downloads held all of a node's `maxParallelRequests` (another tenant's `GET` timed out after 20 s, 3 of 3). A
      tenant now holds at most half, on all nodes of a replica together (`WardenRestEndToEnd.TenantShare`). 0.3.0 has it.
    - Summaries did not count toward the audit queue's bound (7,501 units against a bound of 1,125 in `WardenAuditShares.Summaries`).
    - A command queued after its connection closed would never be drained. The listener raises both events on one loop, so no test can
      fail first; `T-BLK-13D` guards the outcome.
    - A `DBSIZE` beside a 60-script `EXEC` waits for the `EXEC`, which holds its container and ends at the shared `MaxDurationMs` (5 s
      through Warden; 25 scripts ran, 35 were stopped). Other tenants answered in 0 to 5 ms. Expected, as documented.
    - Then, by decision: one Viewer's flood of different refused targets wrote a row each (100,867 in 30 s in `WardenAuditCallers`).
      A caller with more than 100 refusals in 5 s is now throttled: `429` unevaluated, counted in one record per throttle
      (`WardenAuditShares.Throttle` and `.Throttled`, `audit.throttle*`). In the reviewer's hide scenario noise-0 to noise-100 are
      recorded one by one, and noise-101 to 109, the decoy, and `payroll` get `429` and one record that counts 11. The tenant share is a
      setting, `backend.tenantShare` (`WardenRestEndToEnd.TenantShareSetting`).
    - The review of `75abb8e0` found the share and the RESP wait at fault. Fixed: a client that leaves in a later wait of one pipeline
      (`WardenRespState.LeftInLaterWait`), a slot that stayed taken when the request ended before it was taken, slots that expired under
      running downloads, and requests refused over the share after they had changed something (`WardenTenantShares`).
    - The second review found that a `GET /` freed the slots of running requests, because Switchboard's listeners do not count it. Fixed:
      slots without a report are freed only after Switchboard dropped a report, never by or for a request that is not counted, and a
      request that had its slot is not refused later (`WardenTenantShares.RootRequests`, `ListBucketsLoop`, `ListBucketsFlood`, `Counted`).
    - A tenant that aborted uploads cut every tenant off from the node: Switchboard 7.6.1 can count an upload whose client left as a
      failure of the node, and ejects it after five in a row. Warden now turns that ejection off (`WardenTenantShares.AbortedUploads`). A
      node that passes its health check but fails its requests therefore stays in rotation. To use the ejection, Warden would need
      Switchboard to not count a failed read of the client's body, nor 5xx answers.
  - Open: an attempt over the rate limit on a key without a recent failure has no tenant in its record; a flood on one key can merge the
    attempts of another address on it; callers of a tenant with 20 or more script changes waiting wait when their tenant's share is full;
    the audit queue's bound grows by 300 units for each share that floods at once, two shares per tenant; the throttle counts on each
    replica, so a caller spread over replicas has its 100 refusals on each; a caller that keeps being refused below the threshold still
    writes up to 100 records every 5 s; a tenant's default share is half of one node's limit whatever the number of nodes, and a slot whose
    completion report Switchboard dropped comes back only when its listener serves no other request, and that of a `GET /` or `HEAD /` only
    with a restart, because Switchboard's listeners do not count those two (Switchboard has no other signal that a request without a report
    ended); `EnableAsync` of a tenant is not atomic; one early hang of `WardenRespState` is unexplained.

### E11. Shared path

Status: Done on branch · Depends on: E6, E9 · Size: M

- [x] E11.1 Compile-time analysis, with a recorded reason whenever a script is exclusive.
- [x] E11.2 Shared execution with the run-time key check and the off switch.
- [x] E11.3 Property test: no generated script that reaches an undeclared key is ever classed as shared.

Acceptance: redis-py lock scripts take the shared path; the isolation suites pass with it on and off.

Log:
- 2026-12-16. A parser accepts only constructs known to be harmless and gives every other script a reason, which is on the
  `script.execute` span. It accepts `ipairs(KEYS)` and `unpack(KEYS)`. All scripts of redis-py and node-redlock share, and 280 of the 655
  in the corpus.
- Key locks are shared by all databases, so a shared script must also be short: no `while`, `repeat`, functions, nested loops, or pattern
  matching. Functions of libraries always run alone. Each command is checked again when it runs, before it changes anything.
- 300,000 generated scripts: 34,831 reached a key that is not declared, and none of them was classed as shared. 30,795 shared ones gave
  the same result on both paths. Seven deliberate faults in the analyzer: the test finds six, and the sandbox makes the seventh harmless.
- The script, function, transaction, and isolation suites pass with sharing on and off. T-KSN-25 (eviction, no scripts) fails now and then,
  also without this change.
- Commands that wait for the key of a shared script get no `BUSY`, as with `EXEC`. Durable mode is unchanged. Throughput is open (E13).
- 2026-12-16, after the merge. T-MSI-02 once hung for 120 s. The cause was older than scripting: the clean-up of an overwritten object
  blocked a pool thread until the reads in progress ended (`LocalLockSlot`), and enough of them left no thread for those reads. A heap
  dump and the thread stacks showed it. Waiting is asynchronous now (T-LLOCK-01 to 03). Four loops in parallel hung within 7 rounds
  before, and 600 runs passed after. Object, S3, versioning, and Memory suites: 528 passed, 0 failed, 6 skipped.
- 2026-12-16, independent review of the analysis and the shared path: 4 defects, all proven, being fixed on `wt/e11-fixes`.
  1. `RENAME` of a time series rewrites linked series that the script has not declared (938 of 4,000 rounds lost a compaction rule).
  2. A shared script can hold a lock stripe for seconds, and stripes belong to all containers: a `GET` in another database waited 13.6 s.
  3. REST reads can see values from the middle of a shared script.
  4. A slow shared script never leads to `BUSY`.
  Older than E11: `FT.SEARCH` sees uncommitted values of a running script, and scripts get a false `OOM` while keys are evicted.
- 2026-12-16, review findings fixed (`wt/e11-fixes`). `RENAME`, `RENAMENX`, and `RESTORE` run alone. `MULTI` locks linked time series too;
  plain `MULTI` with `RENAME` had the same fault (a compaction rule lost in 141 of 1,500 rounds). A shared script is bounded: 64 keys, 64
  loop rounds, 512 calls, 8 commands on whole values, 2,000 members and 1 MiB, which takes about 10 ms at the limits. Reads over REST,
  listings, and `FT.*` never see a running script. `BUSY` works for shared scripts. Memory is settled once for a script or `EXEC`, as
  captured from Redis 8.12.1.
  - The reviewer's cases, before and after: half-finished REST reads 1,198 and 0; the stalled `GET` in another database 22.2 s and 0 ms;
    false `OOM` 17,138 and 0 of 32,000. T-SHARE-12 to 20.
  - 252 of the 655 collected scripts share (280 before). The lock scripts of redis-py and node-redlock still do.
  - Not tested: half-finished reads over S3, WebSockets, and MCP (the same store code), and throughput, which needs a quiet machine.
- 2026-12-16, second review. Isolation held, also over S3, WebSockets, and read leases. Not fit to be on by default: small Lua work or
  writes to an indexed hash could hold a lock for 30 s, and the memory check had become stale, also for scripts that run alone.
  - Scripts and `EXEC` now settle memory after they hold their locks. Queued scripts peak at 101% of the limit with `noeviction` and 105%
    with `allkeys-lru` (Redis 8.12.1: 102.5% and 105.8%).
  - **`Resp.Scripting.SharedPathEnabled` is off by default** until a clean independent review and a benchmark.
  - The analysis bounds operations and work on text. A shared script that passes 5 ms or 1 MiB before its first write runs again alone,
    without visible effects. Containers with a search index have lower limits. Longest hold seen: 53 ms. 215 of 655 collected scripts share.
  - Open: `GET` in another database took up to 278 ms beside 512 `HSET` on an indexed 900 KB hash, which run alone; cause unknown.

### E12. Differential, client, and fuzz tests

Status: Done on branch · Depends on: E6 to E11 · Size: L

- [x] E12.1 Finish the suites in [Tests](#tests) that no earlier item delivered.
- [x] E12.2 Client matrix on three targets: Memory, Durable, and Warden.
- [x] E12.3 An extended fuzz run with every mismatch fixed or documented.

Acceptance: the parity and client runs pass, and every known difference is in the documented list.

Log:

- 2026-12-16 (E12.1 without Warden and real clients, and E12.3; separate agent). New: `RespScriptCatalog` (every catalog command directly
  and in a script, RESP2 and RESP3), `RespScriptFuzz`, `LuaNumber`, `RespScriptRace`, and `RespScriptCluster`.
  - Extended fuzz against Redis 8.12.1: 687,280 scripts in Memory mode and 17,040 in Durable mode, with the shared path on and off, 0
    differences. 11.2 million numbers compared, 0 differences. The last Durable fix came after the long Durable run.
  - Ten faults fixed. The worst: after a generic `for`, a call ending in `...` could get too many arguments. Two were in older code:
    raw deadlock errors in Durable mode, and a lost update of a `PUT` with `If-Match` in Memory mode.
  - Afterwards: a constructor sizes its array as Lua 5.1 does (300,000 items: 0.25 s, about 12 s before), and `SORT ... ALPHA` compares up
    to a NUL as Redis does (T-SFZ-27 and 28). 411 of 411 cases in the affected suites pass against Redis on amd64.
  - The references are from amd64. Against an arm64 Redis, the NaN, `ldexp`, and geo cases fail because Redis itself answers differently.
  - **Accepted by the maintainer, 2026-12-17**: the last digit of `^` (75 of 40,000 random powers in the Alpine image,
    0.2%; the C libraries round ties differently), and `#` of a table with holes after it has grown (223 of 3,000 random cases made
    to provoke it; Lua leaves the value open).
  - Open: one early mismatch that was not reproduced (seed 5853546); a kill for another node answers `NOTBUSY` after 1 s when
    PostgreSQL notifications are blocked; opposite key orders in Durable mode give about 5 scripts/s because PostgreSQL finds a deadlock
    after 1 s.
- 2026-12-16 (E12.2, all but the Warden target). `tests/ScriptClientMatrix.sh` runs redis-py, ioredis, BullMQ, node-redlock,
  StackExchange.Redis, DistributedLock, asynq, Sidekiq, and Redisson in containers (versions in `tests/clients.env`). All checks pass on
  Redis 8.12.1, Memory mode, and two Durable nodes, with producers and consumers on different nodes.
  - Six faults fixed: `COUNT` and the size of cursors in the `SCAN` family (Memory), exact sums of `INCRBYFLOAT` and `HINCRBYFLOAT`,
    `SUNIONCARD` with `APPROX`, and `BZMOVE` onto the same key.
  - The projects' own suites also ran. Causes of the differences that remain: commands PepperX does not have (`MONITOR`, `CLIENT KILL`,
    `CLIENT PAUSE`, `CLIENT TRACKING`), hash field notifications, documented limits, and, in Durable mode, tests with tight time limits.
    The 56 failures of BullMQ's suite in Durable mode (2 on Redis, of 1,136) were not all traced one by one.
  - 2026-12-18, BullMQ 6.7.15's own suite again, at `0c86fcc4`, each failure traced: Redis 8.12.1 1,130 passed and 3 failed (flaky in the
    suite); Memory 1,133 passed, 0 failed; Durable on one node 1,081 passed, 52 failed; on two nodes behind a round-robin proxy 1,057
    passed, 76 failed. No PepperX fault was found. The Durable failures are the tests' time limits or races that its latency exposes:
    adding a job about 50 ms, removing one 49 ms, a relay publish (one script of about 25 calls) 220 ms at p50 against 1.3 ms on Redis.
    On two nodes, `CLIENT LIST` shows one node's connections, so BullMQ's worker counts differ (documented in HIGH_AVAILABILITY.md).
    Not checked: Warden as the target, BullMQ's ioredis-only suites. Seen once: a node took more than 25 s to stop on `SIGTERM`.
  - Seen once each under heavy load: a lock check of redis-py counted 73 of 80, and a BullMQ script hit 30 s. The old check ignored a
    worker that stopped with an error; one that stopped after 3 of 10 rounds gives 73. A separate stress test made 10,996 lock rounds,
    6,743 of them across two nodes, with no lost count and never two owners.
  - Through Warden, the new two-connection check showed an older fault: of several connections that selected a new database together, some got
    `NOPERM`. Fixed (`WardenResp`, "SelectTogether"). On the merge, 3,030 of 3,062 cases passed and 31 were skipped; this was the only failure.
  - Durable mode changes one contended key about 30 to 120 times per second, with scripts as with plain `INCR`.
- 2026-12-18, limits for single commands (branch `wt/command-limits`): a command that a script calls is stopped while it builds its
  result, a time series write of a script goes back when it is stopped, and a WebSocket connection has at most 32 requests in progress.
  - Added later the same day with another design: one limit for the node, see `UnreadReplies.cs` and the changelog. What stood here before:
  - Left out: limits on the replies of scripts that clients have not read yet. The design that was reviewed did not hold. The total was
    not bounded (4.1 GB against a claimed 1.7 GB), and many small scopes cut off an honest slow client. Replies behave as before: a script's
    reply counts until it is in the output buffer, or on the socket when it is one long string, and the unread part after that has no
    limit of its own.
  - ~~Not run yet, because Docker was down: Durable mode, and the comparison with Redis.~~ Run on 2026-12-18, see E15.

### E13. Benchmarks

Status: Closed · Depends on: E11 · Size: M

- [x] E13.1 Script workloads in `bench/` and `WorkloadCatalog`: compare-and-delete, token bucket, a BullMQ-like mix, and
      a compute-heavy script.
- [x] E13.2 ~~Run them, profile misses, and publish the results with the method.~~ Dropped on 2026-12-18 by the maintainer, who
      does not want long benchmarks on this project. Targeted tests and good coverage show that it works. Do not run the pass
      of `bench/scripts.sh` to close this item.

Acceptance: ~~every target is met, or the maintainer accepts the miss and the docs state the number~~ the workloads exist and run,
and the docs claim no speed that was not measured.

**Not measured**, therefore: throughput against Redis on either path, the 2% target for ordinary commands, BullMQ jobs per second,
and the cost through Warden. Counted or compared side by side, in the log: round trips, no lookup for `EVALSHA`, and Durable scripts
before and after the work on their speed.

Log:
- 2026-12-16 (E13.1). `bench/scripts.sh` runs the whole pass: it builds the images, compares in paired rounds of fresh launches, judges each
  target by its 95% interval, and removes what it made. Method: `bench/README.md`. Only smoke runs so far, on a busy machine, so no speed
  is known. Counted: `FCALL` costs one round trip more than `EVALSHA` (4 against 3 for a compare-and-delete that does not match);
  `EVALSHA` looks up no script; 5 `INCR` cost about 62 round trips as a script and as `MULTI`. E13.2 needs a quiet machine for about 4.5
  hours, at most 9.
- 2026-12-18 (`wt/durable-speed`), profile of BullMQ 6.7.15 in Durable mode on one node, before any change: an add (`addStandardJob`,
  8 `redis.call`) is one transaction of 36 round trips: `INCR` 9 (4 of them read labels, tags, user metadata, and parts of the
  counter to carry them over), `HMSET` 5, `XADD` 5 each, `LPUSH` 4, `HGET`, `HMGET`, and `ZADD` 2 each, plus lock, counters, and
  commit. Time: 75% in those round trips (about 0.5 ms each on a quiet machine, 1 to 4 ms at load 30), 15% waiting for the counter's
  file and its flush at the commit, the rest lock and commit. Admission, Lua, notifications, and the reply take under 0.2 ms; the
  `pg_notify` of events runs after the reply. A remove (`removeJob`, 19 calls, 43 round trips) waited 4.6 ms after its commit for the
  deleted hash to be destroyed. The relay publish (`relayPublish`, 26 calls, 58 round trips) waited 19 ms for the expiry records of
  four inboxes, one after another, and longer for the locks of the inbox readers. Every statement is parsed and planned each time.
  - The expiry records of a transaction are written at once (`DurableScript.E13-ExpiryRecords`).
  - The file of a string that a script writes starts at once and is flushed while the script goes on; the add no longer waits for
    its counter's file at the commit (6 to 8 ms). Replaced and undone ones are removed (`DurableScript.E13-EarlyFiles`, which fails
    without the change).
  - A transaction with scripts leaves the values that it deleted to the sweeper, which destroys them in batches after the reply (a
    remove waited 4.6 ms, two round trips on other connections). `DurableScript.E13-DeletedAfterReply` holds a lock that the
    destruction needs: the reply comes at once, and timed out before the change.
    The sweep leaves out what somebody reads. The first version left that to the janitor, which `RespScriptRace.T-SRAC-19` caught;
    the sweeper now follows each such row to its last reader, as the reply's path did.
  - A string changed in place (`INCR`, `APPEND`) reads what it carries over in one batch: 8 round trips to 5
    (`DurableScript.E13-RoundTrips`, which counts them).
  - `XADD` sends the entry and the stream's counters in one batch: 5 round trips to 4 (same test).
  - A string write's intent row (separate pool) and the retire of the key's old rows run at the same time; one round trip less to
    wait for per string write, outside versioned containers (`DurableScript.E13-IntentBesideRetire` sees them in flight together;
    never before the change). BullMQ's lock renewal writes four strings.
  - Npgsql's automatic preparation is on (`Database.MaxAutoPrepare`, default 256, statements used twice): `pg_stat_statements`
    showed parse and plan of each statement on every call, up to about 1 ms each at load. `DurableScript.E13-Prepared` checks
    `pg_prepared_statements` on a node's connection, and that 0 prepares nothing.
  - Round trips counted at PostgreSQL by the proxy, background work included, before and after: five `INCR` in one `EVALSHA` 65 to 50, a
    BullMQ add 49 to 44, a remove 60 to 55, `SET` alone and the token bucket unchanged (14 and 13).
  - Time, old (`13cbec7f`) against new build at the same moment, each with its own node and database on one PostgreSQL, sides swapped
    each round, load 47 to 132, 7 rounds, ratio with 95% interval: add 0.62 [0.54, 0.71], remove 0.71 [0.58, 0.88], 100 relay publishes
    0.75 [0.59, 0.94]. Not decided: one relay publish 0.77 [0.58, 1.01], lock renewal of four jobs 0.67 [0.36, 1.24]. Runs one after the
    other scattered too much to decide the add.
  - `kill -9` of one of two nodes while 12 clients run a script of eight writes on both, four times: every acknowledged write there
    exactly once, every other one complete or absent, every value readable on both nodes. The intents and files of the killed node's
    scripts went with the janitor.
  - BullMQ's own suite (1,136 tests), both builds at the same moment at load 35 to 130: 120 failures before, 114 after, 99 of them the
    same; most are timeouts. The count follows the load (76 on the old build at about 35, 52 in an earlier run), so only runs side by
    side compare. 41 or so come from one test, "removes 4000 jobs in time range of 4000ms": it runs out of time, and the tests after it
    time out too. The tests that had failed only on the new build were repeated on both, and failed there no more often than before.

### E14. REST, WebSockets, MCP, SDKs, dashboards, Postman

Status: Done on branch · Depends on: E10, H10 · Size: L

- [x] E14.1 `DataTypeService`, OpenAPI, and the two settings.
- [x] E14.2 Warden script context over HTTP.
- [x] E14.3 SDKs (`sdk/csharp`, `sdk/js`, `sdk/python`): `eval`, `evalsha`, and `fcall` helpers that fall back from
      `NOSCRIPT`, plus updated errors, fixtures, and tests.
- [x] E14.4 Dashboards: `CommandConsole.jsx`, `QueryView.jsx`, `ApiExplorerView.jsx`, and snippets in `dashboard/` and
      `dashboard/warden/`; a multi-line script editor; settings screens; a read-only list of libraries; all six
      languages.
- [x] E14.5 Postman requests for scripts, and the description of "Not allowed (400 CommandNotAllowed)", which says
      scripting is refused.

Acceptance: the same script gives the same result over RESP, REST, and WebSockets, and MCP refuses it by default.

Log:
- 2026-12-16, all but E14.2 and `dashboard/warden`. `EVAL`, `EVALSHA`, `FCALL`, and their `_RO` forms run on `/command`, `/transaction`,
  and the WebSocket operations under `AllowOnCommandInterface`, and on MCP under `AllowOnMcp`. Both are off by default and live.
  - `SCRIPT` and `FUNCTION` stay on RESP. A script reaches only the container of its request, and in Memory mode holds only that one.
  - Request history keeps the SHA-1 and size of a script, never its source, keys, or arguments.
  - `GET /v1.0/admin/functions` lists the libraries. Through Warden it is for system administrators only.
  - The node refuses JSON properties given twice, also in another letter case.
  - After the merge with E10 and E11: scripts, functions, transactions, and settings (no Warden suites, see below): 334 passed, 3 failed, 16 skipped.
    Two failures were a count of settings in a test. The third, T-SCTX-09, got `BUSY` because its script ran for more than 5 s on a
    loaded machine; it has a shorter loop now. All three pass.
  - The agent's runs: server suites 301 passed, 0 failed, 9 skipped; SDKs for C#, JavaScript, and Python against both modes without a
    failure; dashboard 340 of 340. The translations have not been checked by native speakers.
- 2026-12-16, E14.2 and E14.4 (Warden). Scripts run through Warden over REST and WebSockets, behind `scripting.enabled` and the node's
  `AllowOnCommandInterface`. Warden sends the rules in `ScriptContext` and marks each script command with `PEPPERX.SCRIPTCONTEXT`, so a
  node without the mechanism refuses it (checked with a node built from `eca26435`). Refused commands come back in a header or property
  that Warden audits and removes. Rules from a client get 403. MCP stays refused: its results have no separate place for that report.
  Warden data plane 104 of 104, node script and Warden settings suites 143 passed, 0 failed, 2 skipped, Warden dashboard 510 of 510.
  Not checked: a tenant's view of the dashboard in a browser. This part has had no independent security review yet.
  After the merge, every Warden suite: 317 of 320 passed. `WardenHost` expected the old schema version (test corrected). A shared-state case
  failed under load and passed in 4 repeats. "Pipelined GET and SET ... (W12.8)" in `WardenResp` failed because the failed
  `WardenHost` case left its server running in the same process; Warden itself adds about 690 bytes for each `SET`, as in 0.3.0.

### E15. Documentation and rollout

Status: Done on branch · Depends on: all others · Size: M

- [x] E15.1 `docs/SCRIPTING.md`: what works, differences, isolation by mode, limits, retries, security, and advice on
      writing scripts that use declared keys.
- [x] E15.2 Update every document in [Current state](#current-state), plus `OPERATIONS.md`, `HIGH_AVAILABILITY.md`,
      `BACKUPS.md`, `TELEMETRY.md`, `ANALYTICS.md`, `WARDEN.md`, both `DOCKERHUB_README.md` files, and the CHANGELOG.
- [x] E15.3 Close G-C1 and PF15.1.
- [x] E15.4 Simulated user test in `user-testing/`: move a BullMQ application from Redis to PepperX using only the docs.

Acceptance: a search for "scripting is not supported" and "no Lua" finds nothing stale, and the user test passes.

Log:

- 2026-12-16 (E15.1, E15.3, E15.2 without `WARDEN.md`; separate agent). `docs/SCRIPTING.md`. Settings, errors, and commands were checked
  against the code or a node. Trial: a BullMQ application on Redis 8.12.1, Memory mode, and two Durable nodes. Seven runs with one restart
  and two kills each: 4,200 jobs, none lost, none done twice. Two other runs were discarded because the trial itself disturbed them.
  - Fault found and fixed: in Durable mode, scripts that find other keys on each attempt could deadlock on all four attempts, and BullMQ jobs
    then failed for good. All attempts but the last now wait at most 50 ms for a lock out of order (E5.3-OtherKeysEachTime: 33 of 120
    scripts failed before, 0 after).
  - Independent review of that fix and of the memory check of E11, 2026-12-17: the approach holds (two nodes, 8 mixes: 70 to 187 scripts
    succeeded against 8 to 45 before), but a script that gave way escaped its time limit and `SCRIPT KILL` while it waited for locks. Being
    fixed, with the stall of other commands while a script waits for memory. The slow `GET` beside `HSET` on an indexed hash (E11) was the
    garbage collector: each `HSET` indexed the whole hash again. The shared path stays off.
  - Those findings fixed, 2026-12-17 (separate agent): one deadline and kill over all
    attempts (a 1,000 ms limit now ends the script at 1,006 to 1,016 ms); waits for memory happen outside the locks, 1 s at most
    (`GET`s in 2 s beside a long script: 194 before, about 50,000 after); serial attempts give way, 14 runs at most (two nodes, 48
    workers, keys in random order: 2, 10, 23 deadlocks before, 0, 1, 4 after, and no conflict errors); effects shown once; LFU reads
    counted once; the search index takes only what changed (512 `HSET` on a large hash: 30 s and 10.9 GB before, 55 ms and 8 MB after).
    Known limits: a `SET` that starts just below the memory limit can still wait 50 ms under its key lock and then get `OOM` (measured:
    54 ms, and a `GET` of the same key waits 44 ms); a changed text field makes all text fields be read again; JSON documents are indexed whole.
  - Review of those fixes, 2026-12-17: four findings, all fixed. Held-back statistics kept script arguments (300 `ECHO` of 1 MiB: 303 MiB
    before, 6 after); scripts that add no data waited for memory (1,020 ms before, 10 after), and a `MULTI` waited once per command
    (3,005 ms before, 1,003 after); a script could not be killed after a failed commit; lost locks used up the attempts for other conflicts.
  - What a Durable script holds until the commit (string values, messages, events, rows of deleted keys) counts toward `MaxMemoryBytes` and
    `MaxTotalMemoryBytes`, shared by all scripts of a `MULTI`. Replaced and deleted values are freed at once. 300 MiB written: peak heap
    338 to 59 MiB (300 keys, stopped) and 303 to 12 MiB (one key).
    `VADD` in scripts no longer keeps a copy of the set per call. Independent review: no data loss, leak, or wrong reply.
  - 2026-12-17: `FLUSHDB` of 1,000,000 keys replies after about 16 s in a script and in `MULTI`; files are removed in the background.
    Places and memory are free at the commit. Waiting for a place has one limit in all. Transactions keep less in memory (300 `VADD` in a
    `MULTI`: 47 s before, 1.6 s after). Independent review: 54 rounds of `kill -9` on two nodes and 300 random rounds against Redis without
    a lost write, a returning key, or an orphan; two faults and five smaller ones found, six fixed (T-SRAC-18 to 21, T-BKP-11B).
    Open: a rebuild from files alone can revive flushed keys whose files are not yet removed (documented); versioned containers flush key
    by key. Restored values survive a rebuild from files now (suite `BackupRebuild`): strings had this fault in 0.3.0.
  - 2026-12-17: T-SRAC-20 was slow at times. When the `ANALYZE` of autovacuum overlaps the commit of a large flush, PostgreSQL looks at all
    deleted rows in every `FLUSHDB` until it ends (49 ms for 400,000; 122 ms before the flush was reworked). No query avoids that; it is in
    `OPERATIONS.md`, and the test now creates both states itself. Also fixed: with old statistics the sweeper read all deleted rows for
    every page of 256 (T-SRAC-22).
  - 2026-12-17: T-FTS-E17 failed under parallel load: a Durable node synchronized its search index from the oldest open transaction of the
    whole PostgreSQL server and applied every change since then before each search, and a write that began before `FT.CREATE` and
    committed late could be missing for good (both since 0.3.0). Now the change log is written at commit (constraint triggers, migration
    14), a per-container advisory lock orders `FT.CREATE` against committing writers, a node applies only what its last snapshot did not
    see, and `max_doc_id` comes from per-key write counts, equal on all nodes. T-FTS-E25 to E29 fail on 8110a449. A first version (pg_locks
    wait) was rejected by independent review; the second was found fit (30 create-and-commit races, rolling upgrade with an old node,
    FLUSHDB races without deadlock). After the merge: Search, schema, flush and backup suites 358 of 360, 2 skipped. Follow-ups open:
    `SKIPINITIALSCAN` after `EXPIRE`, writers at `REPEATABLE READ`, `FLUSHDB` about 40% slower, `max_doc_id` above Redis for some commands,
    T-FTS-P19 under parallel load.
  - 2026-12-18: those follow-ups fixed (`af0cb4d0`, migration 15, T-FTS-E30 to E33, each failing before): change-log rows keep the
    transaction of the last indexing write, writers that are not `READ COMMITTED` always log, `FLUSHDB` of a container without an index
    queues no trigger events (100,000 hashes 1.1 to 1.3 s), `FT.CREATE` counts over its prefix ranges (1M keys: worst `HSET` wait 364 ms,
    was 1,039 ms), aliases written one at a time (P19 0 of 20 under parallel 8). After the merge 439 of 441, 2 skipped. Open: the
    `FT.CREATE` stall grows with covered documents; failed writes, renames and `HEXPIRE` of fields outside the schema still count toward
    `max_doc_id`; `hash_indexing_failures` counts documents failing now.
  - 2026-12-18: migration 15 changed in place. The snapshot file of a value has its own row in `extents` with the key of the value, and the
    trigger cleared `indexed_xid` for it, so in Durable mode a `SKIPINITIALSCAN` index lost each key a few seconds after the write. Hashes
    restored from a backup and versions made current again were missing as well. T-FTS-E30 had passed because no snapshot writer runs in the
    engine suites. Tests T-FTS-E34 to E36. No published image contains the old migration 15.
  - 2026-12-18: an independent review found more faults; fixed on `wt/search-skip` and for 0.3.0. Migration 16 replaces the transaction ids
    that marked the keys of a `SKIPINITIALSCAN` index with catalog versions, because the ids start again in another PostgreSQL cluster. It
    converts the marks of either form of migration 15 and repairs a database that ran the first form; only marks that were already lost
    need the index created again. A starting node renumbers change-log rows of another cluster. Also fixed: `FT.CREATE` after `FLUSHDB` in
    one `MULTI` or script waited for itself, `RENAME` and `MOVE` failed onto an expired key, and in Memory mode an index first created in
    `MULTI` missed later writes. Tests T-FTS-E37 to E40, T-TXN-57 to 60. Open: `FLUSHDB` beside writers can answer `40P01`.

  - 2026-12-18, finished. What was still open in this plan:
    - Search speed, skipped scans, Durable script speed, command limits, and the fifth review round of Warden are on one branch.
      Review of the last Warden fixes: anyone who knew an access key could lock its owner out by sending wrong secrets (older than
      scripting). Failures with an access key count per address now. An `email:` can still be locked out that way, because passwords can be guessed.
    - Review of the Durable speed work: live data was right. Two older faults in what a rebuild from files finds, both fixed: the last change of
      a value could miss its snapshot file for good (`DurableEngine.T-DEN-LateChange`, migration 17), and a crash of PostgreSQL in the middle of
      writes could leave files that were never committed (`T-DEN-AbandonLater`). The fixes themselves have had no independent review.
    - Client matrix through Warden (E12.2): StackExchange.Redis and Redisson each found a fault of Warden; both fixed, then all six groups
      passed, 55 of 55 checks.
    - The trial through Warden (E15.4): `user-testing/2026-12-18-scripting.md`.
    - Test runs on the merged branch: Memory mode 95 suites, 3,501 passed, 4 failed; Durable mode 80 suites, 2,534 passed, 7 failed; Warden
      all 46 suites, 393 of 397 (the 4 ran outside the repository and pass inside). Each failure was run down: the tests expected an index change in
      a Durable `MULTI`, which is refused now (T-TXN-57, 58, 60, T-SCAT-03); two runs shared one Redis (T-TXN-54); bounds that depended on
      the machine (T-CMEM-46, T-SRAC-20, a language probe for stack depth). T-SFZ-10, a fuzz case with a random seed, missed its
      minimum of scripts on the shared path once (133 of 1,240) and passed when repeated. All pass now, as do the 19 suites around the two
      recovery fixes (380 cases, 2 skipped).
    - Not done, on purpose: long benchmarks (E13.2) and limits on replies that clients have not read (E12). Known and open: Warden
      waits without limit for a node that does not answer `AUTH`; upstream pull request 401 is not merged.

## Rollout

1. **On by default from the first release (H9)**, which ships M1, and M2 if ready. There is no preview period to find
   problems, so these are conditions for that release: the client matrix passes for M1, no known atomicity or crash bug
   is open, ~~the 2% regression target holds~~ (not measured, E13.2), and the E1 and E3 reviews are done. The release notes say that scripting is
   now on and how to turn it off.
2. **Warden opt-in**, after E10 and its review. A Warden administrator enables it for the deployment.
3. **Command interface opt-in**, with E14.

**Mixed versions.** The new tables are additive, so old nodes ignore them. Because scripting is on by default, set
`Enabled` to false during a rolling upgrade, or keep clients from using scripts until every node is upgraded: an old node behind the same load balancer answers `unknown command`. The same applies to the E5.1 lock change,
whose guarantee needs every node.

**Turning it off.** Setting `Enabled` to false stops new scripts and keeps stored libraries. Downgrading is safe; the
tables stay unused.

## Risks

| Risk | Likelihood | Effect | Response |
|---|---|---|---|
| Memory-mode race between scripts and stripe-only paths | High until E4 | Lost updates | Test first, gate on every path, long race runs |
| Exclusive path too slow for busy queues in one container | Medium | Poor BullMQ results | E11, state pooling, measure early |
| Multi-database scripts deadlock, or block every database | Medium | Hangs or slow service in Memory mode | Gates in fixed order, time limit, recorded reason for the class |
| Scripting on by default exposes a new bug on every node | Medium | Outage or security problem | Release conditions in [Rollout](#rollout), off switch |
| Wrong shared-path classification | Low | Deadlock or race | Conservative rules, run-time check, off switch |
| Durable scripts slow because of round trips | High | Long lock holds | Batching, fewer savepoints, honest docs |
| Retries exhausted under contention | Medium | Client errors | Recorded lock set, final-attempt lock, a metric |
| Vendored interpreter diverges from upstream | High | We own its bugs | Small patches, conformance suite, upstream fixes |
| Subtle Lua 5.1 differences | Medium | Wrong results with no error | Differential fuzzing, corpus from real libraries |
| A limit that can be bypassed | Medium | Node outage | Checks in every library loop, hostile tests, review |
| Warden policy differs from direct authorization | Low | Security breach | One policy source, generated test, deny by default |
| Scope growth into Redis's debugger, engines, or cluster rules | Medium | Delay | The non-goals list |

## Evidence and unverified claims

**Tested directly on 2026-12-16** with the `redis:8.12.1` image: the globals and library names, error strings, `KILL` and
`BUSY` replies, conversions under RESP2, frozen `TIME`, partial writes after an error, and number formatting. The
Lua-CSharp results used package 0.5.8 on .NET 10. These were throwaway scripts; E0 makes them repeatable.

**Read from source or documentation:**

- Redis Lua API and scripting behavior: <https://redis.io/docs/latest/develop/programmability/lua-api/>,
  <https://redis.io/docs/latest/develop/programmability/eval-intro/>
- Redis source, `unstable` branch, which can differ from 8.12.1: `src/script.c`, `src/script_lua.c`, `src/eval.c`,
  `src/function_lua.c` in <https://github.com/redis/redis>
- CVE-2025-49844: <https://github.com/redis/redis/security/advisories/GHSA-4789-qfc9-5f9q>
- `longjmp` and managed frames: <https://learn.microsoft.com/en-us/dotnet/standard/native-interop/exceptions-interoperability>
- Lua-CSharp: <https://github.com/nuskey8/Lua-CSharp>; packages: <https://www.nuget.org/packages/LuaCSharp>,
  <https://www.nuget.org/packages/KeraLua>, <https://www.nuget.org/packages/MoonSharp>,
  <https://www.nuget.org/packages/NeoLua>
- Microsoft Garnet's scripting: `libs/server/Lua/` and `libs/host/defaults.conf` in
  <https://github.com/microsoft/garnet>. It uses KeraLua, is off by default, and holds key locks for a whole script only
  when `LuaTransactionMode` is set, which is also off by default.

**Not verified:**

- That missing scripting is the most frequent reason people cannot switch. `docs/REDIS_PERFORMANCE_COMPARISON.md` says so
  without data.
- Library behavior on PepperX. The table shows that the libraries contain scripts, not that nothing else blocks them.
- Which releases of the listed libraries contain the code read, since default branches were used.
- MoonSharp's, NeoLua's, and KopiLua's fidelity, byte strings, limits, and compile method; the exact licence terms of
  MoonSharp and KopiLua.
- Whether Bull and redsync depend on scripts. Both probably do; neither was confirmed.
- Other Redis Lua advisories from 2024 and 2025. Only CVE-2025-49844 was read.
- Conversions to a RESP3 client. The RESP3 columns come from Redis's documentation and source, not a capture.
- Edge cases of cjson, cmsgpack, and struct, and the exact `FUNCTION DUMP` payload.
- The cost of each inner command in Durable mode. The round-trip advice comes from reading the code.
- That the interleaving between REST or S3 writes and engine transactions in Durable mode causes a real lost update. The
  two lock keys differ in the code; no test was run (E5.1).
- The depth at which Redis stops a nested reply (E3).
- The licence of the Lua 5.1 test suite.
- Every performance target marked (P).
