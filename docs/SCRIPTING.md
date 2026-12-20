# PepperX Lua scripting guide

For application developers who run Lua scripts, or use a library that does (job queues, locks, rate limiters). PepperX
0.4.0 and later run the scripts and functions of Redis 8.12 in both modes. Earlier versions answer `ERR unknown command`.

The reference is [Lua scripts in RESP_API.md](RESP_API.md#lua-scripts): every setting, the shared path, and functions in
detail. Operators find limits, metrics, and upgrades in [OPERATIONS.md](OPERATIONS.md#lua-scripts).

## Contents

- [What works](#what-works)
- [Quick start](#quick-start)
- [Client libraries](#client-libraries)
- [Atomicity](#atomicity)
- [Memory mode and Durable mode](#memory-mode-and-durable-mode)
- [Job queues on PepperX](#job-queues-on-pepperx)
- [Limits and settings](#limits-and-settings)
- [Errors and what to do](#errors-and-what-to-do)
- [Security](#security)
- [Differences from Redis](#differences-from-redis)
- [Writing scripts that run well](#writing-scripts-that-run-well)

---

## What works

- `EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, and `SCRIPT LOAD`, `EXISTS`, `FLUSH`, `KILL`, and `HELP`.
- `FUNCTION LOAD`, `LIST`, `DELETE`, `FLUSH`, `DUMP`, `RESTORE`, `STATS`, `KILL`, and `HELP`, with `FCALL` and `FCALL_RO`.
- The Lua 5.1 dialect of Redis, `redis.call`, `redis.pcall`, and the rest of the `redis` table, and the libraries `cjson`,
  `cmsgpack`, `struct`, and `bit`.
- Keys that the script builds itself and does not declare in `KEYS`.
- Scripts inside `MULTI`.

This is on by default over RESP. Over REST and WebSockets, and over MCP, it is off until an administrator turns it on.
Through PepperX.Warden it also needs Warden's own setting ([WARDEN.md](WARDEN.md#scripts-and-functions)).

## Quick start

The examples use port 6379. The [Docker stacks](../docker/README.md) publish RESP on 6379 (two Durable controllers) and 6381
(Memory mode).

### redis-cli

```bash
redis-cli -p 6379 EVAL "return redis.call('INCRBY', KEYS[1], ARGV[1])" 1 visits 5
# (integer) 5

redis-cli -p 6379 SCRIPT LOAD "return redis.call('GET', KEYS[1])"
# "d3c21d0c2b9ca22f82737626a27bcaf5d288f99f"
redis-cli -p 6379 EVALSHA d3c21d0c2b9ca22f82737626a27bcaf5d288f99f 1 visits
# "5"
```

A function is stored on the server under a name:

```bash
cat > counters.lua <<'LUA'
#!lua name=counters
redis.register_function('bump', function(keys, args)
  return redis.call('INCRBY', keys[1], args[1])
end)
LUA
redis-cli -p 6379 -x FUNCTION LOAD REPLACE < counters.lua
# "counters"
redis-cli -p 6379 FCALL bump 1 visits 2
# (integer) 7
```

### redis-py

```python
import redis

r = redis.Redis(host="127.0.0.1", port=6379, decode_responses=True)
take = r.register_script("""
local left = tonumber(redis.call('GET', KEYS[1]) or ARGV[1])
if left < 1 then return 0 end
redis.call('SET', KEYS[1], left - 1, 'EX', ARGV[2])
return 1
""")
print(take(keys=["tickets:ada"], args=[10, 60]))   # 1
```

`register_script` sends `EVALSHA` and loads the script when the server does not know it. `r.lock("name", timeout=10)` uses
scripts too and needs no change.

### ioredis

```js
import Redis from 'ioredis';

const redis = new Redis(6379, '127.0.0.1');
redis.defineCommand('releaseLock', {
  numberOfKeys: 1,
  lua: "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0",
});
await redis.set('lock:report', 'token-1', 'PX', 10000, 'NX');
console.log(await redis.releaseLock('lock:report', 'token-1'));   // 1
await redis.quit();
```

### REST

Scripts over REST and WebSockets are off by default. Turn them on with `Resp.Scripting.AllowOnCommandInterface` in the
settings file, or on a running controller:

```bash
curl -X PUT http://127.0.0.1:8000/v1.0/admin/settings \
  -H 'Content-Type: application/json' -d '{"ScriptingAllowOnCommandInterface":true}'
```

The change applies at once on the controller that received it. With several controllers, restart the others so that they read the file
again ([OPERATIONS.md](OPERATIONS.md#the-settings-file)). Everyone who can reach the port can then run scripts.

```bash
curl -X POST http://127.0.0.1:8000/v1.0/containers/resp0/command \
  -H 'Content-Type: application/json' \
  -d '{"Command":"EVAL","Arguments":["return redis.call(\"INCRBY\", KEYS[1], ARGV[1])",1,"visits",5]}'
# {"Reply":12}
```

`resp0` is the container of RESP database 0. `SCRIPT` and `FUNCTION` run only over RESP. See
[REST_API.md](REST_API.md#lua-scripts). The C#, JavaScript, and Python SDKs have `eval`, `evalsha`, and `fcall` helpers.

## Client libraries

These libraries send Lua scripts and are tested against PepperX in Memory mode and against two Durable controllers, with
producers on one controller and consumers on the other:

| Library | Tested version | What it uses scripts for |
|---|---|---|
| redis-py | 8.2.0 | `Lock`, `register_script` |
| ioredis | 5.11.1 | `defineCommand`, also in pipelines |
| BullMQ | 6.7.15 | Every job operation |
| node-redlock | 5.0.0-beta.2 | Locks |
| StackExchange.Redis | 3.5.0 | `ScriptEvaluate`, `LuaScript` |
| DistributedLock.Redis | 1.1.1 | Locks, semaphores |
| asynq | v0.26.0 | Every task operation |
| Sidekiq | 8.1.8 | Scheduled and retried jobs |
| Redisson | 4.9.0 | Locks and collections |

Run the same checks against your own controllers with `tests/ScriptClientMatrix.sh`. Docker and Python 3.10 or later are enough:

```bash
tests/ScriptClientMatrix.sh --target memory=127.0.0.1:6381 --target durable=127.0.0.1:6379
```

They also pass through PepperX.Warden.

Other libraries should work when they use only commands that PepperX has. Their own test suites can fail on commands it does
not have, such as `MONITOR`, `CLIENT KILL`, and `WAIT` ([Not supported](RESP_API.md#not-supported)).

## Atomicity

No other client, on any protocol or controller, sees a script half done or changes a key that the script has used. A script is not
always all or nothing, though, and in Durable mode it does not hold the whole database:

- A script that raises an error keeps what it wrote before the error, as in Redis. So does a script that calls a failing
  command with `redis.call`. Check your conditions before the first write.
- In Memory mode, a script that is stopped by a limit keeps what it wrote.
- In Durable mode, `KEYS`, `SCAN`, `DBSIZE`, `RANDOMKEY`, `FT.SEARCH`, and `FLUSHDB` lock no keys. In a script they can see
  what others commit while it runs.

## Memory mode and Durable mode

Replies are the same in both modes. What happens around a script differs:

| | Memory mode | Durable mode |
|---|---|---|
| Who waits while a script runs | Everyone who uses the same container (RESP database) | Everyone who uses a key that the script has used |
| A long script | Others get `BUSY` after 5 seconds | Others wait until it ends, at most 30 seconds by default. Its own waits for keys, and runs that are repeated, count as part of that time |
| Stopped by a limit or `SCRIPT KILL` | Writes stay. After a write, `SCRIPT KILL` answers `UNKILLABLE`. A time series write in progress goes back | Nothing stays |
| The controller stops | All data, scripts, and libraries are gone | Running scripts are undone, and the client gets a connection error |
| Scripts and libraries after a restart | Gone. Libraries can be loaded from `FunctionDirectory` | Kept, and known on every controller |
| Strings that a script writes | Are part of the database at once and count toward `maxmemory` | Stay in memory until the commit and count toward the script's `MaxMemoryBytes` |
| Cost of one `redis.call` | About that of a command in memory | At least one round trip to PostgreSQL |

Durable mode runs a script again from the start when it conflicts with another one. Only the last run counts, and nothing of
the others is visible, but `TIME` and `math.random` give new values in each run. Messages of `redis.log` and the counts in
`INFO commandstats` therefore appear when the script has ended, not while it runs.

In Durable mode a script that writes more than about 50 MiB of strings stops with a memory error and leaves nothing behind. Each write
and each deletion also takes about 500 to 3,000 bytes until the commit. Values that it replaces or deletes again do not count.
Split such work over several scripts, or raise `MaxMemoryBytes` (and `MaxTotalMemoryBytes` with it). All scripts of one `MULTI`
share the limit, so splitting helps only over several transactions. `FLUSHDB` needs no memory for each key, but time: about 10 to
20 seconds for a million keys, and up to twice that on a busy machine. That counts toward `MaxDurationMs`. In a container that keeps versions it needs both, and manages
only about 700 to 1,000 keys a second: with more than about 20,000 keys, send it outside of a script.

If one key is changed all the time, for example one counter for all users, Durable mode changes it one script after
another, each with its own commit. Spread such keys, or use Memory mode.

What a script costs in Durable mode is mostly round trips to PostgreSQL, each about 0.5 ms on a quiet machine and more on a
busy one. A read takes one or two. A write takes four to six, and the script one each for its locks, its counters, and its
commit. Counted at PostgreSQL, with the work after the reply, `INCR` on five keys in one script takes about 50 round trips, a
BullMQ add about 45, and a remove about 55. The files of the strings that a script writes are flushed to disk while it goes
on, and values that it deletes are destroyed after the reply, so neither adds much to the time a caller waits.

## Job queues on PepperX

BullMQ, asynq, Sidekiq, and Redisson need only a new address. Some things to know, with BullMQ as the example:

- Choose the mode. Durable mode keeps jobs when controllers restart, and workers can connect to any controller. Memory mode loses the
  queue when the controller stops. It is much faster, because a job costs several scripts and in Durable mode each `redis.call` in
  them goes to PostgreSQL.
- Keep `noeviction` in Memory mode (the default). An eviction policy can remove parts of a queue.
- Set `maxRetriesPerRequest: null` on the connections of workers, as BullMQ asks, so that they survive a failover.
- Retry adds, and give jobs an ID. When a controller stops, a call in progress fails with an error such as
  `Command aborted due to connection close`. It may or may not have been done. With a `jobId` of your own, sending it
  again is harmless:

  ```js
  async function again(fn) {
    for (let i = 0; ; i++) {
      try { return await fn(); }
      catch (e) { if (i === 10) throw e; await new Promise((r) => setTimeout(r, 200 * (i + 1))); }
    }
  }
  await again(() => queue.add('receipt', { order: 17 }, { jobId: 'receipt-17' }));
  ```

- Give the shutdown of a worker a time limit. When the server answered a reconnect with an error, which Redis does while it loads
  and Warden while no controller is available, `worker.close()` of BullMQ 6.7.15 may never return. The jobs are not affected.

  ```js
  process.on('SIGTERM', async () => {
    await Promise.race([worker.close(), new Promise((r) => setTimeout(r, 30000))]);
    process.exit(0);
  });
  ```

- Make job handlers safe to run twice. This is BullMQ's own rule. A worker that cannot renew its lock loses the job to
  another worker once the lock has expired (30 seconds by default).
- Expect a pause for some jobs after a failover. A job that was being handed to a worker when the controller stopped waits until its
  lock expires, and BullMQ starts it again within about a minute. A repeated job pauses for that long.
- `Missing lock for job ...` in a worker's log after a failover usually means that the client sent a finished call a
  second time. The job has been dealt with.

Through PepperX.Warden, put an access key and its secret in the address, `redis://<access key>:<secret key>@host:6379`. An administrator
turns scripts on with `scripting.enabled`. Tenants can use the same queue names.

To move a queue that has jobs in it, stop the producers, let the workers empty it, and then change the address. Copying the
keys with `DUMP` and `RESTORE` also works while nobody uses the queue
([MEMORY_MODE.md](MEMORY_MODE.md#moving-a-workload-from-redis)).

## Limits and settings

Redis has no limit for the time and memory of a script; PepperX does. The settings are in `Resp.Scripting`. These are the
ones that applications meet; [RESP_API.md](RESP_API.md#settings-and-limits) has them all, with their environment variables.

| Setting | Default | What it limits |
|---|---|---|
| `Enabled` | `true` | `false` removes the script commands |
| `MaxDurationMs` | 30000 | Run time of one script |
| `BusyReplyThresholdMs` | 5000 | Memory mode: how long others wait before `BUSY`. Both modes: how long a script waits for a free place, all its waits together |
| `MaxCommandsPerScript` | 100000 | Commands that one script calls |
| `MaxMemoryBytes` | 64 MiB | Memory of one script. In Durable mode with the strings that it writes |
| `MaxTotalMemoryBytes` | 512 MiB | Memory of all scripts on a controller, and separately of their replies that clients have not read yet. Over the second limit the controller closes the connections of the slowest clients, so read long replies without pauses |
| `MaxConcurrent` | 0: the number of processors | Scripts that run at once on a controller. In Durable mode at most a quarter of `Database.MaxPoolSize` |
| `MaxScriptBytes` | 1 MiB | Size of the source |
| `MaxCachedScripts` | 500 | Scripts kept from `EVAL`. Those from `SCRIPT LOAD` stay until `SCRIPT FLUSH` |
| `AllowOnCommandInterface` | `false` | Whether scripts run over REST and WebSockets |
| `AllowOnMcp` | `false` | Whether scripts run over MCP |

`MaxMemoryBytes` includes what each command makes while it runs, such as the rows that it reads, and its reply. Nothing is built in
full before it is checked. What counts is the memory in the process: an item of a reply takes about 130 bytes and its text, or about
three times that while the reply becomes a Lua table. With the default of 64 MiB a script can read a list of about 200,000 short
strings at once. Read a larger key in pages, with `LRANGE`, `HSCAN`, or `XRANGE ... COUNT`. When the script drops a reply, the memory
can be used again. In Durable mode a command that loads a whole value, such as `GET`, `BITOP`, or a command on a sketch, counts that
value too, and JSON with the memory that it takes once it is parsed: about 90 bytes for a number, so one command can handle an
array of about 700,000 numbers. In Memory mode parsed JSON is not counted: a script can send the JSON that a client can,
and a stored document counts in the memory of the store.

## Errors and what to do

| Reply | Meaning | What to do |
|---|---|---|
| `ERR unknown command 'EVAL'` | The controller is older than 0.4.0, or `Enabled` is `false` | Upgrade every controller, or turn scripting on |
| `NOSCRIPT No matching script. Please use EVAL.` | The server does not have this SHA-1: it was flushed, dropped from the cache, or lost with a Memory controller | Send `EVAL`. Most clients do this themselves, except in pipelines and `MULTI`; run `SCRIPT LOAD` before those |
| `BUSY Redis is busy running a script. ...` | Memory mode: a script has held the database for more than 5 seconds. Both modes: no place to run became free in that time | Try again later. `SCRIPT KILL` ends a long script that has not written. If it happens often, shorten the scripts |
| `BUSY Redis is busy running a script in another database. ...` | Memory mode: the script that you wait for belongs to another database | Try again later |
| `OOM command not allowed when used memory > 'maxmemory'.` | Memory mode: memory was over the limit when the script started, and the script adds data | Free memory or raise the limit. A script that only deletes still runs, unless its first line is `#!lua` without the flag `allow-oom` |
| `ERR Script stopped: it ran longer than 30000 ms.` | `MaxDurationMs`. In Durable mode the time includes waits for keys that others hold, and all runs if the script had to run again | Do less in one script, and look for others that hold its keys for long. In Memory mode, check what it has written |
| `ERR Script stopped: it called more than 100000 commands.` | `MaxCommandsPerScript` | Work in batches |
| `ERR Script stopped: it used more than 67108864 bytes of memory.` | `MaxMemoryBytes` | Read less at once, such as a page of a large key. In Durable mode also write less in one script or one `MULTI` |
| `ERR Script killed by user with SCRIPT KILL...` | Somebody stopped it | |
| `NOTBUSY No scripts in execution right now.` | Nothing in this database has run for longer than `BusyReplyThresholdMs` | |
| `UNKILLABLE Sorry the script already executed write commands ...` | Memory mode: the script has written | Wait. The time limit ends it |
| `ERR the script could not run because of conflicting transactions; retry` | Durable mode: every attempt met a conflict. Nothing was written | Send it again. Declare all keys in `KEYS` |
| `ERR the script locked more keys than PostgreSQL has room for; ...` | Durable mode: too many different keys in one script. Nothing was written | Use smaller batches, or raise `max_locks_per_transaction` |
| `ERR Write commands are not allowed from read-only scripts.` | A write in `EVAL_RO`, `EVALSHA_RO`, `FCALL_RO`, or a script with the flag `no-writes` | Use the command without `_RO` |
| `ERR Unknown Redis command called from script` | The command does not exist in PepperX, such as `WAIT` | Remove the call |
| `400 CommandNotAllowed` over REST | `AllowOnCommandInterface` is off | Turn it on, or use RESP |

Errors raised in a script end with `script: <sha>, on @user_script:<line>.`, as in Redis.

A lost connection does not say whether the script ran. Write scripts so that they can be sent twice, for example with a
request ID that the script records.

## Security

PepperX has no authentication of its own. Whoever can reach the RESP port can run scripts, as they can run any other command. A
script cannot reach files, the network, or the process, and the limits above end one that runs too long. If nobody needs
scripts, set `Resp.Scripting.Enabled` to `false`. Behind PepperX.Warden a script may run only the commands that its caller may send
([WARDEN.md](WARDEN.md#scripts-and-functions)).

## Differences from Redis

- A script blocks its database (Memory mode) or its keys (Durable mode), where Redis blocks the whole server. If a script
  can use `SELECT`, `MOVE`, `COPY ... DB`, or `FLUSHALL`, all databases wait in Memory mode. That includes scripts that build
  the name of a command while they run.
- There are limits for time, memory, and commands.
- The local variables of a function library start again with each call. Redis keeps them until it restarts. Store such
  values in keys.
- `pairs` goes through a table in the order in which its keys were added, and so does `cjson.encode`. Redis follows its hash
  function. Lua promises no order.
- `x ^ y` can differ in the last of about 17 digits, and `#` of a table with holes can differ after the table has grown. Lua leaves the
  second one open.
- There is no script debugger, and Lua bytecode cannot be loaded.
- In Durable mode, a script can run more than once before it succeeds, `SCRIPT KILL` works after a write, and scripts are
  still there after a restart.

## Writing scripts that run well

1. Declare every key in `KEYS`. Keys built in the script work. In Durable mode, though, PepperX can only lock the
   declared ones in a safe order before the script starts, and scripts that meet on other keys have to run again.
2. Keep scripts short. In Memory mode the database waits for them. In Durable mode each command costs a round trip.
3. Use commands with many values: one `HMGET` or `MGET`, one `HSET` with all fields, `RPUSH` with many elements. In Durable
   mode this makes the largest difference.
4. Check first, write last. An error after a write leaves the write in place.
5. Pass values in `ARGV`. A script with values in its source is a new script each time, which has to be compiled and
   pushes others out of the cache.
6. Use `EVALSHA` and fall back to `EVAL` on `NOSCRIPT`, or let the client library do it.
7. Write command names as plain strings, as in `redis.call('GET', KEYS[1])`. If the name is computed, PepperX has to assume
   that the script can reach every database.
8. Delete in batches. Let the script handle a few hundred keys per call, return whether there is more, and loop in the
   application.

## See also

- [RESP_API.md](RESP_API.md#lua-scripts): the reference for scripts, functions, and settings
- [REST_API.md](REST_API.md#lua-scripts) and [WEBSOCKETS_API.md](WEBSOCKETS_API.md): scripts over HTTP
- [OPERATIONS.md](OPERATIONS.md#lua-scripts): limits, metrics, stopping scripts, upgrades
- [WARDEN.md](WARDEN.md#scripts-and-functions): scripts in a deployment with tenants
