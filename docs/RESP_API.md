# PepperX RESP API

PepperX 0.7.0 (alpha) speaks the Redis Serialization Protocol, RESP2 and RESP3, so Redis clients
(`redis-cli`, StackExchange.Redis, `redis-py`, `ioredis`, `go-redis`) work against it with no
PepperX-specific code. It answers as Redis 8.12.1: `HELLO` and `INFO server` report that version,
and the command table, error texts, and reply shapes are taken from it.

Every core Redis type and every Redis 8 type is available: strings, bitmaps, HyperLogLog, hashes,
lists, sets, sorted sets, geospatial indexes, streams, JSON, Bloom and Cuckoo filters, Count-min
sketches, Top-K, t-digest, time series, and vector sets, plus the Query Engine (`FT.*`),
transactions, pub/sub, keyspace notifications, blocking commands, and Lua scripts and functions. A key written over RESP is an
ordinary PepperX object, readable and writable over REST, S3, WebSockets, and MCP.

The same commands run in both [modes](#modes), with the same replies. Where a mode changes behavior,
the family's section says so, and [Differences from Redis](#differences-from-redis) collects every
known difference in one place. [`RESP_COMPATIBILITY.md`](RESP_COMPATIBILITY.md) summarizes the support of
every Redis command family, lists every command that is not supported, and describes every `PEPPERX.*`
command beyond Redis, `PEPPERX.SNAPSHOT.SELECT` included.

Default port: 6379.

---

## Contents

- [Modes](#modes)
- [Mapping onto PepperX concepts](#mapping-onto-pepperx-concepts)
- [Connecting](#connecting)
- [Through Warden](#through-warden)
- [Keys and values](#keys-and-values)
- [Command families](#command-families)
  - [Clients that default to cluster mode](#clients-that-default-to-cluster-mode)
  - [Connection](#connection)
  - [Server](#server)
  - [Strings](#strings)
  - [Bitmaps and bitfields](#bitmaps-and-bitfields)
  - [HyperLogLog](#hyperloglog)
  - [Keys](#keys)
  - [Expiry](#expiry)
  - [Hashes](#hashes)
  - [Lists](#lists)
  - [Sets](#sets)
  - [Sorted sets](#sorted-sets)
  - [Geospatial](#geospatial)
  - [Streams](#streams)
  - [JSON](#json)
  - [Bloom and Cuckoo filters](#bloom-and-cuckoo-filters)
  - [Count-min, Top-K, and t-digest](#count-min-top-k-and-t-digest)
  - [Time series](#time-series)
  - [Vector sets](#vector-sets)
  - [Query Engine](#query-engine)
  - [DUMP and RESTORE](#dump-and-restore)
  - [Blocking commands](#blocking-commands)
  - [Transactions](#transactions)
  - [Pub/sub](#pubsub)
  - [Keyspace notifications](#keyspace-notifications)
- [Versioned containers](#versioned-containers)
- [Lua scripts](#lua-scripts)
  - [Scripts that use only their declared keys](#scripts-that-use-only-their-declared-keys)
  - [Functions](#functions)
  - [Settings and limits](#settings-and-limits)
- [Not supported](#not-supported)
- [Semantics by mode](#semantics-by-mode)
- [Differences from Redis](#differences-from-redis)
- [How parity is tested](#how-parity-is-tested)

---

## Modes

| | Memory mode | Durable mode |
|---|---|---|
| Where data lives | In the controller's memory; lost when the process stops | PostgreSQL (structured values and metadata) and storage nodes (strings) |
| Controllers | One | Any number, sharing one PostgreSQL database |
| Cost of a command | Served from memory | At least one PostgreSQL transaction |
| Memory limit and eviction | `maxmemory` and every Redis eviction policy except `lrm` | None |
| Command complexity | Redis's | A few commands cost more; see [Semantics by mode](#semantics-by-mode) |

`INFO server` reports the mode as `pepperx_mode:memory` or `pepperx_mode:durable`. Memory mode is
described in [`MEMORY_MODE.md`](MEMORY_MODE.md).

---

## Mapping onto PepperX concepts

| Redis | PepperX |
|---|---|
| Database index `n` (`SELECT n`) | Container named `resp{n}`, or the container assigned index `n` |
| Key | Object key |
| Value | A string payload, or a structured value of one of the types in [`DATA_TYPES.md`](DATA_TYPES.md) |

`SELECT 0` targets the container `resp0`, `SELECT 3` targets `resp3`, and so on up to
`Resp.DatabaseCount` (16 by default, 1 to 256), which `CONFIG GET databases` reports. The prefix is set
by `Resp.ContainerPrefix`. An index at or above `Resp.DatabaseCount` fails with
`ERR DB index is out of range`.

Containers are created on first write. A read against a database whose container does not exist
behaves as an empty database: `GET` returns nil, `DBSIZE` returns 0.

### Addressing an arbitrarily named container

Redis addresses databases by integer only, so a client such as RedisInsight can never send a
container name. By default an index resolves to `{prefix}{index}`, and `SELECT` cannot reach a
container named `foo`. A client that can send its own commands can use `PEPPERX.SELECT` instead
(next section).

To make an index reach a named container, assign the container a RESP database index. A client
that issues `SELECT n` with that index then addresses that container; every index no container has
claimed still resolves to `resp{index}`.

```bash
# Make SELECT 5 address the container "foo"
curl -X PUT http://127.0.0.1:8000/v1.0/containers/foo/resp-index \
  -H 'Content-Type: application/json' -d '{"Index":5}'

# Clear the mapping
curl -X PUT http://127.0.0.1:8000/v1.0/containers/foo/resp-index \
  -H 'Content-Type: application/json' -d '{"Index":null}'
```

The index is unique across containers: claiming an index another container holds fails with
`409 Conflict`, and a negative index with `400`. It must be below `Resp.DatabaseCount` to be
selectable. See [`REST_API.md`](REST_API.md#put-v10containerscontainerresp-index) for the endpoint.

### When a container is deleted

A connection stays usable when its container is deleted, through any protocol and on any controller. Its next
command looks the index or the name up again and runs in the container found, or created, under it.

- On the controller that ran the delete this holds as soon as the delete has answered. The other controllers hear of it
  by a PostgreSQL notification, normally within milliseconds. Until then a read on such a controller can still
  answer from the deleted container (no key), a write finds the new container by itself, and a script or a
  transaction can fail once with `was not found`. A controller that lost its notification connection looks every
  container up again at least every 2 seconds until it is connected again; it notices a connection that went
  silent within about a minute.
- `EXEC` replies with a null array when the container of a watched key was deleted after `WATCH`.
- A blocked command goes on waiting, with its timeout and its place in the order, for the same keys of the
  new container. It does not create the container.
- Giving a database index to another container, or clearing it, moves open connections in the same way.

### Selecting a container by name (`PEPPERX.SELECT`)

A client that can send its own commands can skip database indexes and select a container by name:

```
127.0.0.1:6379> PEPPERX.SELECT images
OK
127.0.0.1:6379> SET thumb:1 "..."
OK
```

`PEPPERX.SELECT <container>` works like `SELECT n`, with a name in place of the index:

- It changes the connection's container and nothing else. Every later command runs in that container
  until the next `PEPPERX.SELECT`, `SELECT`, or `RESET`. `SELECT n` returns the connection to database
  `n`, and `RESET` returns it to database 0.
- It does not look the container up. The container is created the first time a command uses it, the
  same way `resp{n}` is created after `SELECT n`.
- The name must follow the container naming rules: 3 to 63 lowercase letters, digits, or hyphens,
  starting and ending with a letter or digit. Any other name gets
  `ERR invalid container name: ...` and the selection stays as it was.
- Selecting a default container by name (`PEPPERX.SELECT resp3`) reaches the same container as
  `SELECT 3`, unless another container claims index 3.
- There is no limit on the number of containers. `Resp.DatabaseCount` applies only to `SELECT`.
- `CLIENT INFO` and `CLIENT LIST` add `container=<name>` after `db` while a name is selected. `db`
  keeps the last index `SELECT` chose. A connection that never sends `PEPPERX.SELECT` gets Redis's
  line, with no extra field.
- Inside `MULTI`, a queued `PEPPERX.SELECT` moves the commands queued after it to its container, as a
  queued `SELECT` does. `WATCH` and blocking commands act on keys in the selected
  container.
- Keyspace notifications use the container's database index. A container selected by name that
  claims an index, or a default `resp{n}` container, publishes on `__keyspace@<n>__`. A container
  with no index publishes nothing, the same as a write to it over REST.
- `COMMAND INFO`, `COMMAND DOCS`, and `COMMAND LIST` list it as `pepperx.select` (arity 2, flags
  `loading`, `stale`, `fast`, ACL categories `@fast` and `@connection`). Redis does not have this
  command.

StackExchange.Redis needs one setting. After any command it does not know, such as `PEPPERX.SELECT`
sent with `ExecuteAsync`, it sends `SELECT <db>` before the next command, and that ends the
selection. Remove `SELECT` from its command map:

```csharp
ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:6379");
options.CommandMap = CommandMap.Create(new HashSet<string> { "SELECT" }, false);
ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(options);
IDatabase db = redis.GetDatabase();

await db.ExecuteAsync("PEPPERX.SELECT", "images");
await db.StringSetAsync("thumb:1", "...");
```

### Reading a snapshot (`PEPPERX.SNAPSHOT.SELECT`)

A connection can read a [snapshot](SNAPSHOTS.md) of a container in place of its live data:

```
127.0.0.1:6379> PEPPERX.SNAPSHOT.SELECT reports before-migration
OK
127.0.0.1:6379> GET report:1
"as it was"
127.0.0.1:6379> SET report:1 "new"
(error) READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.
127.0.0.1:6379> PEPPERX.SNAPSHOT.SELECT NONE
OK
```

- `PEPPERX.SNAPSHOT.SELECT <container> <snapshot>` takes the container's name and the snapshot's name or `snp_`
  identifier. The snapshot must be `Ready`. On any failure the reply is `ERR` followed by the server's message
  (for example an unknown snapshot), and the connection keeps what it had selected.
- Every read command answers as it would on live data, from the snapshot. `SCAN`, `KEYS`, `DBSIZE`, and
  `RANDOMKEY` are answered from the snapshot's objects. Other container-wide commands answer
  `ERR <command> is not available in a snapshot session`, and commands that reach other databases are refused.
- Every write answers `READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to
  return to live data.` Scripts, `MULTI`, and `WATCH` are refused with `ERR ... is not available in a snapshot
  session`. Inside a transaction the command itself answers `ERR PEPPERX.SNAPSHOT.SELECT is not allowed in a
  transaction`.
- `PEPPERX.SNAPSHOT.SELECT NONE`, `SELECT`, `PEPPERX.SELECT`, and `RESET` return the connection to live data.
  After `NONE` it is back on the container it had selected before.
- Snapshots work in Memory and Durable mode; a Memory-mode snapshot is lost when the node restarts. Setting
  `Snapshots.Enabled` to false stops new snapshots, not reads of existing ones.
- `COMMAND INFO`, `COMMAND DOCS`, and `COMMAND LIST` list it as `pepperx.snapshot.select` (arity -2, flags
  `loading`, `stale`, `noscript`, ACL categories `@connection` and `@read`). Redis does not have this command.

### Rules for the scripts of a connection (`PEPPERX.SCRIPTCONTEXT`)

A proxy that authorizes commands, such as PepperX.Warden, sees `EVAL` but not the commands that the script calls. With
`PEPPERX.SCRIPTCONTEXT <json>` it tells the controller what the scripts and functions of a connection may do. For REST and
WebSockets, the same document goes [with each request](REST_API.md#rules-from-a-proxy-scriptcontext).

```json
{
  "Scope": "tenant-1",
  "ChannelPrefix": "tenant-1:",
  "Containers": [
    { "Name": "tenant-1-orders", "Database": 0, "Commands": 0 },
    { "Name": "tenant-1-cache", "Database": 1, "Commands": 1 }
  ],
  "CommandSets": [["get", "set", "select", "object|encoding"], ["get", "select"]],
  "AllowCrossDatabase": false,
  "AllowLog": false,
  "MaxDurationMs": 5000,
  "MaxConcurrent": 4
}
```

| Property | Meaning |
| --- | --- |
| `Scope` | Required, at most 128 characters. Scripts and function libraries with the same scope see each other, and no others. Empty for the controller's own |
| `Containers` | The only containers scripts may use. `Database` is the number that `SELECT` in a script uses; leave it out for a container without one. The connection's own container must be listed, or its scripts may run nothing |
| `CommandSets` | Lists of command names as in `COMMAND LIST`. `Commands` in a container is a position in this list. Whatever is not listed is refused |
| `AnyDatabase` | Instead of `Containers`: a position in `CommandSets` that applies to every database of PepperX |
| `AllowCrossDatabase` | Allows `MOVE` and `COPY ... DB`. The command must also be allowed in the target |
| `ChannelPrefix` | Put before the channel of `PUBLISH` and `SPUBLISH` in a script |
| `AllowLog` | Lets `redis.log` write to the controller's log |
| `MaxDurationMs`, `MaxConcurrent` | Lower the controller's limits for this scope. They cannot raise them. 0 means the controller's limit. A scope never gets the last slot of a controller that has more than one, so that another scope can run a script |

- It answers `OK`, runs at once inside `MULTI`, and replaces the context before it. `RESET` removes the context.
- A document with an error or an unknown property is refused, and the context before it stays.
- Commands sent outside scripts are not affected. The proxy has to authorize those itself.
- Scripts do not create the containers that a context names. `SELECT` of one that does not exist is an error.
- `FLUSHALL` in a script empties the containers that have a `Database`, and needs permission in each of them.

`PEPPERX.SCRIPTDENIALS` returns the commands that were refused since the last call, as
`[command, script SHA-1 or function name, count]`, at most 32 of them. If there were more, one last entry has the command `*`, an
empty name, and the number of the others. A script can hide a refusal from its caller with
`pcall`; it cannot hide it from this command. Both commands are refused inside scripts.

Keys written over RESP carry no labels, tags, or metadata object until another protocol sets them,
but they are listed in the dashboard and visible over REST and S3 with the same key.

---

## Connecting

### redis-cli

```bash
redis-cli -p 6379
```

```
127.0.0.1:6379> SET greeting "hello from RESP"
OK
127.0.0.1:6379> HSET user:42 name Ada visits 42
(integer) 2
127.0.0.1:6379> HGETALL user:42
1) "name"
2) "Ada"
3) "visits"
4) "42"
```

### redis-py

```python
import redis

client = redis.Redis(host="127.0.0.1", port=6379, db=0, decode_responses=True)
client.set("metrics:cpu", "0.42")
client.zadd("leaderboard", {"ada": 120, "grace": 99.5})
print(client.zrange("leaderboard", 0, -1, withscores=True))
```

### StackExchange.Redis

```csharp
using ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync("127.0.0.1:6379");
IDatabase db = redis.GetDatabase(0);

await db.StringSetAsync("metrics:cpu", "0.42");
await db.ListRightPushAsync("jobs", "job-1");
RedisValue next = await db.ListLeftPopAsync("jobs");
```

### Protocol notes

- **RESP2 and RESP3.** A connection starts in RESP2; `HELLO 3` switches it to RESP3. Replies use the
  RESP3 types (maps, sets, doubles, verbatim strings, push frames) exactly where Redis does.
- **Requests** are RESP arrays of bulk strings (multibulk), which is what every client library and
  `redis-cli` send, or inline commands: a plain-text line such as `PING` typed over `telnet` or
  `nc`, or `redis-benchmark`'s `PING_INLINE` test. Inline lines split on whitespace with Redis's
  quoting rules (`"a b\n"` with escapes, `'it\'s'`) and are limited to 64 KiB. A malformed request
  is answered with `-ERR Protocol error: ...` after the replies to earlier requests, and the
  connection is closed, as Redis does.
- **No authentication.** `AUTH` answers as a Redis server with no password configured: `AUTH <password>`
  fails with `ERR AUTH <password> called without any password configured for the default user...`, and
  `AUTH default <anything>` replies `OK`. Run PepperX on a trusted network, or put
  [Warden](#through-warden) in front of it.
- **No TLS.** The RESP listener speaks plain TCP and has no TLS setting, and it listens on every
  interface (`Resp.Port`, or `PEPPERX_RESP_PORT`; there is no `Hostname` setting). Terminate TLS in front
  of the controller, for example at Warden ([`WARDEN.md`](WARDEN.md#listener-tls)).
- **Handshakes.** `HELLO`, `CLIENT SETNAME`, `CLIENT SETINFO`, `COMMAND`, `COMMAND DOCS`,
  `CONFIG GET`, and `INFO` return real values, so clients that probe the server at connect time work
  unchanged.

### Behind a TCP load balancer (PROXY protocol v2)

Behind a TCP load balancer such as Switchboard or HAProxy, every connection comes from the load balancer, so
`CLIENT LIST` and analytics would show its address for every client. A load balancer that sends a PROXY
protocol v2 header can carry the client's real address instead. It is off by default:

```json
"Resp": {
  "ProxyProtocol": {
    "Enabled": true,
    "TrustedProxies": [ "172.16.0.0/12" ],
    "HeaderTimeoutMs": 5000
  }
}
```

The environment variables `PEPPERX_RESP_PROXY_PROTOCOL` (`true` or `false`) and
`PEPPERX_RESP_TRUSTED_PROXIES` (addresses or CIDR ranges, comma-separated) set `Enabled` and
`TrustedProxies`. `HeaderTimeoutMs` is 100 to 60,000 (default 5000).

- The header is honoured only from an address in `TrustedProxies` (addresses or CIDR ranges). A connection from
  anywhere else is read as plain RESP, so a client cannot claim another address. Enabling it with an empty list
  is a settings error.
- A trusted address may connect without a header, for example a health check; its own address is used.
- With a header, `CLIENT INFO` and `CLIENT LIST` show the client's address as `addr` and the address it connected
  to on the load balancer as `laddr`, and analytics records the client's address.
- A malformed header, or one that does not finish within `HeaderTimeoutMs`, closes the connection. Version 1
  (text) headers are not accepted.
- A PROXY header the controller does not honour (the feature is off, or the peer is not trusted) is read as malformed
  RESP, so the connection gets no reply and is closed.

---

## Through Warden

PepperX.Warden ([`WARDEN.md`](WARDEN.md)) is a multi-tenant proxy in front of PepperX controllers. Its RESP listener
(6379 by default) speaks the same protocol as a controller, so the clients and examples above work unchanged; Warden
authenticates each connection, authorizes each command, and maps the tenant's view onto the controller. Unlike a controller's,
Warden's RESP listener can terminate TLS ([`WARDEN.md`](WARDEN.md#listener-tls)). This section lists what differs.

### Authentication

Before `AUTH`, Warden answers only `AUTH`, `HELLO`, `PING`, `QUIT`, and `RESET`. Every other command gets
`-NOAUTH Authentication required.`, and `HELLO` without its `AUTH` option gets Redis's `-NOAUTH HELLO ...` error.

| Form | Meaning |
|------|---------|
| `AUTH <token>` | A Warden session token. |
| `AUTH default <token>` | The same, for clients that always send a user name. |
| `AUTH <access key> <secret key>` | A credential whose mode allows direct authentication (`DirectHeader` or `Hybrid`). The secret is accepted only over TLS unless `Security.AllowSecretsWithoutTls` is set (the compose stack sets it); otherwise the reply is `-ERR Passwords and secret keys are accepted only over TLS.` |
| `HELLO 3 AUTH <user> <password>` | Any of the forms above, with the protocol switch. |

Email and password are not accepted over RESP; get a token from the management API first (on a fresh install the
bootstrap administrator is `admin@pepperx` with the password `password`, and the default tenant's ID is `default`;
see [`WARDEN.md`](WARDEN.md#first-run)). A failure answers `-WRONGPASS ...` (also after too many failures from one
address or access key). Warden connects to a controller only after a
successful `AUTH`. `AUTH` again on an open connection may refresh the token but cannot change the tenant.
`RESET` closes the controller connection and returns the connection to the unauthenticated state.

```
redis-cli -h warden.example.com -p 6379
> AUTH <token>
OK
```

With StackExchange.Redis, put the token in `password` (`warden.example.com:6379,password=<token>`). Setting
`configChannel=` (empty) is recommended: the default `__Booksleeve_MasterChanged` subscription only matters for
Redis replication and needs a channel permission. `SELECT` works through Warden, so no `CommandMap` is needed.

### Databases and containers

Each tenant has `Namespace.RespDatabasesPerTenant` databases (default 16, 1 to 256). `SELECT n` selects the tenant's container for
database `n` and Warden rewrites it to `PEPPERX.SELECT <container>` on the controller; `PEPPERX.SELECT <name>` selects
one of the tenant's containers by name. Tenants never see each other's keys, and `CONFIG GET databases` reports
the tenant's count. `SELECT` outside the range answers `-ERR DB index is out of range`. A command that names
another database by number could reach another tenant's container on the controller, so it is refused for every tenant
connection: `COPY ... DB n` answers `-NOPERM COPY ... DB is not available through Warden` and `MOVE` answers
`-NOPERM MOVE is not available through Warden`. (`SWAPDB` is not a PepperX command; see
[Not supported](#not-supported).)

On a first run Warden creates the container `example`, holding the string `hello.txt`, in the tenant `default`
([`WARDEN.md`](WARDEN.md#example-data)). With a token of that tenant that may read it:

```
> PEPPERX.SELECT example
OK
> GET hello.txt
"Hello from PepperX.Warden!\n..."
```

Selecting an index or a name the tenant has no container for creates one at once, when the principal holds
`Container:Create`, the way a controller creates `resp<n>` on first use. A principal without it gets `-NOPERM` at
`SELECT` instead (`this principal cannot use database <n>`, or `this principal cannot use that container` for
`PEPPERX.SELECT`). The name always resolves inside the caller's tenant: naming another tenant's container gives you
a new, empty container of your own, never theirs.

Warden waits for the controller's answer to a command that changes the state of the connection before it looks at the next one:
`SELECT`, `PEPPERX.SELECT`, `HELLO`, and the subscribe and unsubscribe commands. You may still pipeline them; each costs one
more round trip between Warden and the controller. `MULTI`, `EXEC`, and `DISCARD` do not change the container, so the commands that
read or write keys, and the next `MULTI`, do not wait for their answers. Any other command behind them does (`PING`,
`COPY`, a script, a command that Warden refuses), as does an `EXEC` or `DISCARD` of a transaction with a script or a refused
command. At most 8 scripts of a connection are on their way to the controller at once, outside `MULTI`; the next one is checked when
one of them has answered, so that a pipeline of scripts stops soon after a permission is revoked. At `EXEC`, Warden checks
every queued command again; if one is no longer permitted, nothing runs and the answer is `-EXECABORT`.
If a controller's answer leaves the state in doubt, Warden closes the connection. While no container is selected, the controller
connection is on a name that no container has, never on a database of the controller itself, and commands that need a container answer `-NOPERM no container is selected ...`.

### Permissions

Every command needs a permission on the selected container (or on the tenant's channels for pub/sub), granted by
the principal's roles. A command the principal may not run answers `-NOPERM ...` naming the command and the
permission it needs; the denial is audited and the connection stays open. Commands Warden does not recognize,
which include every command in [Not supported](#not-supported) (`SWAPDB`, `WAIT`, `DEBUG`, `CLIENT KILL`, and
the rest), are refused for every principal (`-NOPERM '<command>' is not available through Warden`). Controller-wide
commands (`FLUSHALL`, `CONFIG SET`, `CONFIG RESETSTAT`, `CLIENT UNBLOCK`, `FT.CONFIG GET`, and `FT.CONFIG SET`)
are reserved to system administrators; `INFO`, `CONFIG GET`, and `CLIENT LIST` are too, but Warden answers them
itself for tenants ([below](#controller-wide-commands-answered-by-warden)).

Scripts and functions are refused until an administrator sets `scripting.enabled` on Warden, which also covers REST and
WebSockets. After that, a script may
run exactly the commands that its caller may send directly, with a few exceptions, and each tenant has its own scripts
and libraries. See [`WARDEN.md`](WARDEN.md#scripts-and-functions). `PEPPERX.SCRIPTCONTEXT` and `PEPPERX.SCRIPTDENIALS`
are always refused through Warden, because Warden uses them itself.

When a principal's session or credential stops being valid (deleted, deactivated, or revoked), Warden writes
`-ERR Warden closed the connection: its session or credential is no longer valid` and closes the connection.
Role changes apply to the next command.

### Controller-wide commands answered by Warden

For tenants, Warden answers these itself, so client libraries that call them at connect keep working without
seeing other tenants:

| Command | Warden's answer |
|---------|-----------------|
| `INFO [section ...]` | `server` (Redis-compatible version, `os:PepperX.Warden`, `pepperx_warden:1`), `clients` (this connection), `replication` (`role:master`), `modules`, `cluster` (`cluster_enabled:0`), and an empty `keyspace`. No memory, CPU, or statistics. |
| `CONFIG GET <pattern ...>` | `databases`, `replica-read-only`, `slave-read-only`, and `timeout`; anything else is an empty reply. |
| `CLIENT LIST` | This connection only. `CLIENT LIST ID` lists it only when its ID is named. |
| `CLIENT INFO` | This connection, with the database number rather than the controller's container name. |

System administrators get the controller's own replies.

### Pub/sub

Channel names are private to the tenant: `SUBSCRIBE news` in one tenant and `PUBLISH news` in another never
meet. On the controller, Warden prefixes every channel with `t:<tenant id>:` (so `news` in the tenant `default` is
`t:default:news`), and every pattern with the same prefix, its glob characters escaped, so a pattern matches only
the tenant's channels. Messages, confirmations, `PUBSUB CHANNELS`,
`PUBSUB SHARDCHANNELS`, `PUBSUB NUMSUB`, and `PUBSUB SHARDNUMSUB` show the names the tenant used.
`PUBSUB NUMPAT` counts every tenant's patterns and is denied to tenants. Keyspace notifications
(`__keyspace@...`, `__keyevent@...`) are not available through Warden: subscribing to them answers
`-NOPERM keyspace notifications are not available through Warden`.

### Transactions

`MULTI`, `EXEC`, `DISCARD`, and `WATCH` behave as on a controller. A command inside `MULTI` that the principal may not
run answers `-NOPERM ...` at once, and the following `EXEC` answers
`-EXECABORT Transaction discarded because of previous errors.` without running anything, as Redis does for a
command rejected while queuing. `SELECT`, `PEPPERX.SELECT`, `AUTH`, `HELLO`, the subscribe and unsubscribe
commands, `PUBSUB`, and (for tenants) the commands Warden answers itself are not allowed inside `MULTI`: each
answers `-ERR Command not allowed inside a transaction through Warden` and aborts the transaction the same way. Only a
`SELECT` of the database that the connection is on already is queued, because StackExchange.Redis sends one after each
script of a transaction.

### Blocking commands and draining

Blocking commands (`BLPOP`, `XREAD BLOCK`, and the rest) wait on the controller as usual. When a Warden replica shuts
down, it closes each RESP connection once nothing is pending, it is not inside `MULTI`, and it holds no
subscriptions; clients reconnect to another replica.

---

## Keys and values

- **Keys are byte strings that must be file paths.** A key is stored and compared exactly as the bytes the
  client sent, in both modes: `"\xff"`, `"\x80"`, and `"\xef\xbf\xbd"` are three different keys. `KEYS` and `SCAN`
  return the same bytes, `MATCH` patterns match bytes (`?` matches one byte, so `caf?` does not match `café` but
  `caf??` does), and every output ordered by key (`KEYS` in Durable mode, `TS.MRANGE`, `TS.MGET`,
  `TS.QUERYINDEX`) is in unsigned byte order. Keyspace notification channels and blocking wake-ups carry the
  exact key bytes.
- **Keys that cannot be file paths are refused** (0.7.0, F15), unlike Redis: the empty key, an empty part
  (`a//b`), a leading `/`, a `.` or `..` part, NUL, a part over 255 bytes, a key inside a key that holds a value
  (`a/b` when `a` exists), and a key that is a folder of other keys (`a` when `a/b` exists). A write or rename to
  such a key fails with `ERR invalid key '<key>': <reason>` and changes nothing; reads of such a key find nothing.
- **Key length.** Memory mode has no key limit beyond `Resp.MaxValueBytes`, as in Redis. Durable mode
  caps a key at `Storage.MaxKeyBytes` bytes (default 1024, clamped to 1..2048), counted in bytes, on
  every command that creates or renames a key (`SET`, `HSET`, `RENAME`, `COPY`, and the rest). A longer
  key fails with `ERR key exceeds Storage.MaxKeyBytes (1024 bytes) in Durable mode`, quoting the
  configured value.
- **Writes that storage cannot take.** In Durable mode a write is refused with `ERR Cannot write: policy '...' needs ...` while too few
  storage nodes are reachable, and a read with `ERR Cannot read object '...'`. Nothing was stored, and the same command can be sent
  again later. No other error begins with these words.
- **On the text protocols.** REST, WebSockets, MCP, and events carry a key that is not valid UTF-8 as
  `Key` null plus `KeyBase64`; see [`REST_API.md`](REST_API.md#binary-keys-and-the-empty-key). S3
  cannot address such keys and leaves them out of listings.
- **Keys that cannot be file paths.** From 0.7.0 a write that would create a key that cannot be a file path (PepperX `InvalidKey`;
  see [File-path errors](REST_API.md#file-path-errors)) is refused with `ERR invalid key '{key}': {reason}`, for example
  `ERR invalid key 'logs//a.txt': it has an empty part between two slashes; write 'a/b' or name the part`. A key that differs
  only in case from a name in the same folder of a case-insensitive container (`NameCaseConflict`) is refused with `ERR` and
  the message: `ERR 'docs/Readme.md' differs only in case from a name that exists in its folder. Container 'shop' treats them
  as the same name.` Nothing is written.
- **Files that are open over NFS or SMB.** A command that reads, changes, or deletes a value whose open does not share that access is
  refused with `ERR '{key}' is open by {protocol} client {client}, which does not allow {access}. Retry after it is closed.` and
  changes nothing. `EXISTS`, `TYPE`, `TTL`, and `EXPIRE` are never refused; see
  [Share modes](FILESYSTEM_API.md#reading-and-writing-bytes).
- **Values, fields, and members are binary-safe** in both modes.
- **Size.** A single string or bulk argument is capped by `Resp.MaxValueBytes` (64 MiB by default,
  `CONFIG GET proto-max-bulk-len`). A longer string fails with
  `ERR string exceeds maximum allowed size (proto-max-bulk-len)`. Use REST or S3, which stream, for
  larger objects.
- **Keys are not namespaced beyond the container.** `user:1000:profile` is just a key, visible over
  REST as an object with that literal key.
- **S3 object attributes.** A string written over S3 or REST can carry user metadata, content headers
  (`Content-Disposition`, `Content-Language`, and the rest), and a checksum. RESP has no command that
  reads or sets them. `COPY`, `RENAME`, and `MOVE` carry them to the new key with the bytes; `SET`
  writes a new string without them. Read them over S3, REST, WebSockets, or MCP.

---

## Command families

Every command in this section works in both modes unless its section says otherwise. Each family
lists the top-level commands PepperX answers; subcommands are in parentheses. `COMMAND LIST` and
`COMMAND DOCS` return the same set, with Redis 8.12.1's metadata.

### Clients that default to cluster mode

PepperX speaks the standalone protocol only: `INFO cluster` reports `cluster_enabled:0`, and `CLUSTER`
commands fail as unknown commands. A cluster client sends `CLUSTER SLOTS` or `CLUSTER SHARDS` when it
connects, so it fails before running any command. Use each library's standalone client, with a
single address (a load balancer's, for several Durable controllers):

| Library | Use | Not |
|---|---|---|
| redis-py | `redis.Redis` | `redis.cluster.RedisCluster` |
| node-redis | `createClient` | `createCluster` |
| ioredis | `new Redis(...)` | `new Redis.Cluster(...)` |
| go-redis | `redis.NewClient` | `redis.NewClusterClient`; `redis.NewUniversalClient` with more than one address |
| Jedis | `JedisPooled` or `Jedis` | `JedisCluster` |
| Lettuce | `RedisClient` | `RedisClusterClient` |
| StackExchange.Redis | `ConnectionMultiplexer` (it detects a standalone server on its own) | |

Managed services and proxies often have a "cluster mode" switch for their own endpoints; when they
front PepperX, leave it off.

### Connection

`AUTH`, `CLIENT` (`GETNAME`, `HELP`, `ID`, `INFO`, `LIST`, `NO-EVICT`, `NO-TOUCH`, `SETINFO`,
`SETNAME`, `UNBLOCK`), `ECHO`, `HELLO`, `PING`, `QUIT`, `RESET`, `SELECT`, and PepperX's own
`PEPPERX.SELECT` (see [Selecting a container by name](#selecting-a-container-by-name-pepperxselect)) and
`PEPPERX.SNAPSHOT.SELECT` (see [`RESP_COMPATIBILITY.md`](RESP_COMPATIBILITY.md#pepperxsnapshotselect))

- `HELLO` reports `server redis`, `version 8.12.1`, `mode standalone`, `role master`, and no modules.
- `CLIENT KILL`, `PAUSE`, `UNPAUSE`, `TRACKING`, and the other `CLIENT` subcommands not listed reply
  `ERR unknown subcommand`.
- `CLIENT NO-EVICT` is accepted and shown in `CLIENT LIST`, and has no other effect: PepperX never
  evicts client connections.
- `CLIENT UNBLOCK` wakes a client blocked on this controller.

### Server

`COMMAND` (`COUNT`, `DOCS`, `GETKEYS`, `GETKEYSANDFLAGS`, `HELP`, `INFO`, `LIST`), `CONFIG` (`GET`,
`HELP`, `RESETSTAT`, `SET`), `DBSIZE`, `FLUSHALL`, `FLUSHDB`, `INFO`, `LASTSAVE`, `MEMORY` (`USAGE`),
`TIME`

- **`COMMAND`** is generated from one table built from Redis 8.12.1's `COMMAND INFO` and
  `COMMAND DOCS`. The handler uses the same table for dispatch, arity errors, key extraction, and the
  `denyoom` check, so what `COMMAND` reports is what PepperX runs.
- **`INFO`** has Redis's sections and field names with real values: `server`, `clients`, `memory`,
  `persistence`, `stats`, `replication`, `cpu`, `modules`, `commandstats`, `errorstats`, `cluster`,
  and `keyspace`. PepperX adds `pepperx_version`, `pepperx_mode`, and `pepperx_node_id` to `server`;
  `pepperx_memory_keys` and `pepperx_memory_oom_rejections` to `memory` (Memory mode);
  `pepperx_persistence`, `pepperx_structured_snapshots`, and `pepperx_snapshot_delay_seconds` to
  `persistence`; and `pepperx_evicted_bytes` to `stats`. In Memory mode `used_memory` is PepperX's
  accounted total (see [`MEMORY_MODE.md`](MEMORY_MODE.md)); in Durable mode it is the process's
  managed heap. In Durable mode `INFO keyspace` reports `keys` but always `expires=0` and
  `avg_ttl=0`.
- **`CONFIG SET`** changes the running controller only. It is not written to the settings file and, in
  Durable mode, does not reach other controllers. To change a setting durably, use
  `PUT /v1.0/admin/settings` ([`REST_API.md`](REST_API.md)), with `?scope=cluster` for every controller. A parameter that is set
  for the whole cluster cannot be changed here. Parameters that change behavior:
  `notify-keyspace-events`, `busy-reply-threshold` (and its alias `lua-time-limit`), `stream-node-max-entries` (0 to 1,000,000), `stream-node-max-bytes`
  (a memory value, 0 to 9223372036854775807, as in Redis), `proto-max-bulk-len`, and in
  Memory mode `maxmemory`, `maxmemory-policy`, `maxmemory-samples`, `lfu-log-factor`, and
  `lfu-decay-time`. In Durable mode `CONFIG SET maxmemory` and `maxmemory-policy` are refused: there
  is no memory limit. `timeout`, `maxclients`, `hz`, and `save` are stored and returned by
  `CONFIG GET` but change nothing. Read-only parameters (`databases`, `port`, `appendonly`, the
  encoding thresholds, and others) reply `can't set immutable config`.
- **`MEMORY USAGE`** is the only `MEMORY` subcommand. In Memory mode it is the accounted size of the
  key; in Durable mode it is an estimate.
- **`FLUSHDB [ASYNC|SYNC]`** deletes every key in the current container. `FLUSHALL [ASYNC|SYNC]`
  deletes every key in every container that maps to a RESP database. Both drop the container's search
  indexes too, as Redis does. In Durable mode it takes time proportional to the number of keys, about 10 to 20
  seconds for a million, and up to twice that on a busy machine. When the reply comes, all keys are gone and their events are sent. Their files and rows
  are then removed in the background, about 4,000 a second, so disk space becomes free a little later. That holds with
  `ASYNC`, with `SYNC`, in scripts, and in `MULTI`. In a script the flush counts toward `MaxDurationMs`.
  A [versioned container](VERSIONING.md) is much slower, because each key gets a delete marker: about 700 to 1,000 keys a
  second. With the default `MaxDurationMs` of 30 seconds, a script can flush about 20,000 such keys; with more it is stopped and
  nothing is deleted. Send `FLUSHDB` outside of a script then.
  If PostgreSQL ends the connection while the events are sent, the controller reads the rest again for up to 30 seconds. Events are lost
  if PostgreSQL stays away longer, if the controller stops, or for keys whose rows another controller has removed by then.
- **`LASTSAVE`** returns the controller's start time. There is no `SAVE` or `BGSAVE`.

### Strings

`APPEND`, `DECR`, `DECRBY`, `DELEX`, `DIGEST`, `GET`, `GETDEL`, `GETEX`, `GETRANGE`, `GETSET`, `INCR`,
`INCRBY`, `INCRBYFLOAT`, `INCREX`, `LCS`, `MGET`, `MSET`, `MSETEX`, `MSETNX`, `PSETEX`, `SET`, `SETEX`,
`SETNX`, `SETRANGE`, `STRLEN`, `SUBSTR`

- `SET` takes every Redis 8.12.1 option: `NX`, `XX`, `GET`, the expiry options, `KEEPTTL`, and the
  compare options (`IFEQ` and related). `DELEX` and `DIGEST` use the same XXH3 digest as Redis.
- The `INCR` family is atomic in both modes, across all controllers in Durable mode. (Before 0.2.0 it was a
  compare-and-swap loop; `Resp.CasRetryCount` is no longer used.)
- `INCRBYFLOAT` adds in decimal (28 digits, 17 of them after the point) where Redis uses long double, so `0.1` plus `0.2` is
  `0.3` and 64-bit integers stay exact. Results beyond about 7.9e28 are added as 64-bit doubles and can differ in the last digits.
- **Durable mode:** a string is an immutable extent file. Every change (`APPEND`, `SETRANGE`, `INCR`,
  `SETBIT`, and the rest) writes a new file of the whole value, so repeatedly appending to a large
  string costs the full length each time. Strings are cached per container; see
  [`CACHING.md`](CACHING.md).
- **Memory mode:** a string is an immutable buffer, replaced on each change.

### Bitmaps and bitfields

`BITCOUNT`, `BITFIELD`, `BITFIELD_RO`, `BITOP`, `BITPOS`, `BITRANGEINTARRAY`, `GETBIT`, `SETBIT`

Bitmaps are strings, so the Durable string note above applies to `SETBIT` and `BITFIELD`. `BITOP`
supports every operation Redis 8.12.1 does.

### HyperLogLog

`PFADD`, `PFCOUNT`, `PFMERGE`

PepperX uses Redis's exact representation: the `HYLL` header, sparse and dense encodings,
MurmurHash64A, and the same estimator. `PFCOUNT` returns the same number Redis does for the same
inputs, and an HLL string copied between PepperX and Redis with `GET` and `SET` keeps working.
`PFDEBUG` and `PFSELFTEST` are not supported.

### Keys

`COPY`, `DEL`, `DUMP`, `EXISTS`, `EXPIRE`, `EXPIREAT`, `EXPIRETIME`, `KEYS`, `MOVE`, `OBJECT`
(`ENCODING`, `FREQ`, `HELP`, `IDLETIME`, `REFCOUNT`), `PERSIST`, `PEXPIRE`, `PEXPIREAT`,
`PEXPIRETIME`, `PTTL`, `RANDOMKEY`, `RENAME`, `RENAMENX`, `RESTORE`, `SCAN`, `SORT`, `SORT_RO`,
`TOUCH`, `TTL`, `TYPE`, `UNLINK`

- `TYPE` and `SCAN ... TYPE` use Redis's names, including `ReJSON-RL`, `MBbloom--`, `MBbloomCF`,
  `CMSk-TYPE`, `TopK-TYPE`, `TDIS-TYPE`, `TSDB-TYPE`, and `vectorset`.
- `COPY` (with `DB` and `REPLACE`) and `MOVE` work between databases. `COPY` also copies Bloom, Cuckoo,
  Count-min, Top-K, t-digest, and vector set keys, which Redis refuses with
  `ERR not supported for this module key`. The copy is independent of its source.
- `UNLINK` is the same as `DEL`.
- `OBJECT ENCODING` reports the encoding Redis would use (`listpack`, `hashtable`, `intset`,
  `skiplist`, `quicklist`, and so on), including after a value shrinks.
- `OBJECT FREQ` and `OBJECT IDLETIME`: in Memory mode they report the real LFU counter and LRU clock.
  In Durable mode there is no access clock: `OBJECT FREQ` is refused with Redis's "An LFU maxmemory
  policy is not selected" error, and `OBJECT IDLETIME` reports the time since the last change.
- `SCAN`, `HSCAN`, `SSCAN`, and `ZSCAN` follow Redis's guarantees. In Durable mode the `SCAN` cursor is
  the ID of the next name in the container's namespace, not Redis's table position, so cursor values differ
  from Redis's (and can exceed 2^32). A name keeps its ID when it is renamed, so a key that exists for the
  whole scan is returned under the name it has when the scan reaches it. A hard-linked file is returned once
  per name.
- `DUMP` and `RESTORE` are described [below](#dump-and-restore).

### Expiry

`EXPIRE`, `PEXPIRE`, `EXPIREAT`, `PEXPIREAT`, `PERSIST`, `TTL`, `PTTL`, `EXPIRETIME`, `PEXPIRETIME`
(listed under [Keys](#keys) in `COMMAND DOCS`), and the expiry options of `SET`, `GETEX`, `SETEX`,
`PSETEX`, `MSETEX`, and `INCREX`

Expiry follows Redis's rules for every type:

- `NX`, `XX`, `GT`, and `LT` behave as in Redis, including the rule that a key with no expiry counts
  as an infinite TTL. The invalid combinations fail with Redis's messages.
- A time at or before now expires the key at once and returns `1`. `SET ... EXAT` with a past time
  replies `OK` and the key is gone.
- The latest expiry is the end of the year 9999. A later one is accepted and stored as that moment, so `PTTL` shows a smaller
  number than the one given; Redis stores it as given.
- `SET` without `KEEPTTL`, `GETSET`, and `MSET` clear the TTL; `SET ... KEEPTTL` and the `INCR`
  family keep it.
- An expired key is gone at once for every command and every protocol, before it is physically
  removed.

Expiry is stored on the object, so a TTL set over RESP is visible over REST
(`x-pepperx-expires-utc`), S3 (`x-amz-meta-pepperx-expires-utc`), WebSockets, and MCP, and the
reverse. A container's default TTL (`PUT /v1.0/containers/{container}/default-ttl`) applies to a
new key written without an expiry option.

**Clocks.** In Memory mode expiry uses the controller's clock. In Durable mode an expiry is judged against
the PostgreSQL server's clock, which every controller shares; `TTL` is computed on the controller from the stored
time, so a controller with a skewed clock reports a skewed remaining time but never changes when the key
expires.

**Removal.** Memory mode removes expired keys lazily and with an active cycle, as Redis does
(`Storage.Memory.ActiveExpiryIntervalMs`). Durable mode removes them in the expiry sweeper. Hash
fields and set members with their own TTLs are removed the same way.

### Hashes

`HDEL`, `HEXISTS`, `HGET`, `HGETALL`, `HGETDEL`, `HGETEX`, `HINCRBY`, `HINCRBYFLOAT`, `HKEYS`, `HLEN`,
`HMGET`, `HMSET`, `HRANDFIELD`, `HSCAN`, `HSET`, `HSETEX`, `HSETNX`, `HSTRLEN`, `HVALS`

Hash field expiry: `HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, `HPEXPIREAT`, `HTTL`, `HPTTL`, `HEXPIRETIME`,
`HPEXPIRETIME`, `HPERSIST`

- `HINCRBYFLOAT` adds as `INCRBYFLOAT` does.
- When active expiry removes a hash's last field, PepperX publishes `hexpired` then `del`, as Redis
  does.
- Lazily expired fields notify only what Redis 8.12.1 does. A command that names an expired field
  (`HGET`, `HMGET`, `HEXISTS`, `HSTRLEN`, `HINCRBY`, `HINCRBYFLOAT`, `HSETNX`) publishes one `hexpired`,
  or `del` when the field it removes was the hash's last. `HGETDEL` and `HGETEX` publish `hexpired` once
  for the expired fields they name, then `del` when the hash is left empty; `HRANDFIELD` does the same
  for every expired field. `HDEL` counts expired fields it names and publishes `hdel`. Reads that do not
  name the field (`HGETALL`, `HKEYS`, `HVALS`, `HLEN`, `HSCAN`, `HTTL`, `EXISTS`, `TYPE`) and `HSET`
  over an expired field publish no `hexpired`.
- A field whose expiry has passed but that no command has removed yet still exists for `HSET` and the
  `HEXPIRE` family, as in Redis 8.12.1. `HSET` and `HMSET` overwrite it without counting it as new
  (`HSET` replies 0 for it) and clear its expiry. `HEXPIRE`, `HPEXPIRE`, `HEXPIREAT`, and `HPEXPIREAT`
  with a future time revive it with its old value (reply 1, `hexpire`); with a past time they delete it
  (reply 2, `hdel`); `NX` and `LT` reply 0 and `XX` and `GT` apply, because the field has an expiry in
  the past. `HPERSIST`, `HTTL`, `HPTTL`, `HEXPIRETIME`, and `HPEXPIRETIME` reply -2 for it and notify
  nothing. `HSETNX` treats it as absent.
- **Memory mode** removes a hash's expired fields as soon as any command other than the `HEXPIRE`
  family reads the hash, so they are never counted, and a field already removed by a read is not
  notified again.
- **Durable mode:** one row per field. `HLEN` and the reported member count include expired fields
  until the sweeper removes them.

### Lists

`LINDEX`, `LINSERT`, `LLEN`, `LMOVE`, `LMOVEM`, `LMPOP`, `LPOP`, `LPOS`, `LPUSH`, `LPUSHX`, `LRANGE`,
`LREM`, `LSET`, `LTRIM`, `RPOP`, `RPOPLPUSH`, `RPUSH`, `RPUSHX`; blocking forms under
[Blocking commands](#blocking-commands)

- **Durable mode:** one row per element at a sparse position. `LINDEX`, `LRANGE`, and `LSET` by index
  cost O(n) to the index, as in Redis, plus a renumbering when positions run out.
- `OBJECT ENCODING` models a list as a single quicklist node, so a list that grew past one node
  returns to `listpack` sooner after shrinking than in Redis.

### Sets

`SADD`, `SCARD`, `SDIFF`, `SDIFFCARD`, `SDIFFSTORE`, `SINTER`, `SINTERCARD`, `SINTERSTORE`,
`SISMEMBER`, `SMEMBERS`, `SMISMEMBER`, `SMOVE`, `SPOP`, `SRANDMEMBER`, `SREM`, `SSCAN`, `SUNION`,
`SUNIONCARD`, `SUNIONSTORE`

Set-member expiry (Redis 8.12): `SADDEX`, `SEXPIRE`, `SPEXPIRE`, `SEXPIREAT`, `SPEXPIREAT`, `STTL`,
`SPTTL`, `SEXPIRETIME`, `SPEXPIRETIME`, `SPERSIST`

- Expired members are removed by active expiry (publishing `sexpired`, then `del` when the set empties)
  and lazily, notifying only what Redis does: a command that names an expired member (`SISMEMBER`,
  `SMISMEMBER`, `SMOVE`) publishes `sexpired` for it, or `del` when it was the last; `SADD`, `SPOP`,
  `SRANDMEMBER`, and the sources of `SINTERSTORE`, `SUNIONSTORE`, and `SDIFFSTORE` publish `sexpired`
  once, then `del` when the set empties; `SREM` counts expired members it names and publishes `srem`; reads
  that do not name them (`SMEMBERS`, `SCARD`, `SSCAN`, `SINTER`, `EXISTS`, and others) publish nothing.
  Member TTLs travel in envelopes, snapshots, and `DUMP`.
- Redis keeps an expired member until a command removes it, so its `SCARD` still counts it, a set whose
  members have all expired still exists (`EXISTS`, `TYPE`, `RENAME`), and a later command that names the
  member notifies it then. PepperX removes expired members as soon as any command reads the set, so they are
  never counted or visible, and a member already removed by a read is not notified again.
- `SPOP` and `SRANDMEMBER` with a count take time proportional to the set's size in both modes.
- `SADD` does not use the number of arguments as a size hint, so `OBJECT ENCODING` can differ from
  Redis right after a large `SADD`.
- **Durable mode:** small sets that mix integers and strings are not returned in insertion order,
  where Redis's listpack keeps that order. Set algebra (`SINTER`, `SUNION`, `SDIFF`, and their
  `STORE` and `CARD` forms) loads the whole sets involved.

### Sorted sets

`ZADD`, `ZCARD`, `ZCOUNT`, `ZDIFF`, `ZDIFFSTORE`, `ZINCRBY`, `ZINTER`, `ZINTERCARD`, `ZINTERSTORE`,
`ZLEXCOUNT`, `ZMOVE`, `ZMOVEMEMBER`, `ZMPOP`, `ZMSCORE`, `ZPOPMAX`, `ZPOPMIN`, `ZRANDMEMBER`, `ZRANGE`,
`ZRANGEBYLEX`, `ZRANGEBYSCORE`, `ZRANGESTORE`, `ZRANK`, `ZREM`, `ZREMRANGEBYLEX`, `ZREMRANGEBYRANK`,
`ZREMRANGEBYSCORE`, `ZREVRANGE`, `ZREVRANGEBYLEX`, `ZREVRANGEBYSCORE`, `ZREVRANK`, `ZSCAN`, `ZSCORE`,
`ZUNION`, `ZUNIONSTORE`; blocking forms under [Blocking commands](#blocking-commands)

- **Durable mode:** members are rows indexed by score. `ZRANK`, `ZREVRANK`, and `ZRANGE` by rank are
  O(rank) instead of O(log n). `ZUNION`, `ZINTER`, `ZDIFF`, and their `STORE` forms load the whole
  values involved.
- `ZADD` does not use the number of arguments as a size hint, as with `SADD`.

### Geospatial

`GEOADD`, `GEODIST`, `GEOHASH`, `GEOPOS`, `GEORADIUS`, `GEORADIUS_RO`, `GEORADIUSBYMEMBER`,
`GEORADIUSBYMEMBER_RO`, `GEOSEARCH`, `GEOSEARCHSTORE`

A geo index is a sorted set, as in Redis (`TYPE` reports `zset`). PepperX uses Redis's 52-bit geohash
interleaving, WGS84 bounds, and haversine distance with the same earth radius, so `GEOPOS`,
`GEODIST`, `GEOHASH`, and result order match Redis. On platforms other than Linux the trigonometry
can differ from Redis in the last digit (about 0.13% of results in testing), and members at exactly
the same distance may come back in a different order when `COUNT` cuts the result.

### Streams

`XACK`, `XACKDEL`, `XADD`, `XAUTOCLAIM`, `XCLAIM`, `XDEL`, `XDELEX`, `XGROUP` (`CREATE`,
`CREATECONSUMER`, `DELCONSUMER`, `DESTROY`, `HELP`, `SETID`), `XINFO` (`CONSUMERS`, `GROUPS`, `HELP`,
`STREAM`), `XLEN`, `XNACK`, `XPENDING`, `XRANGE`, `XREAD`, `XREADGROUP`, `XREVRANGE`, `XSETID`,
`XTRIM`

- `XREAD` and `XREADGROUP` with `BLOCK` are [blocking commands](#blocking-commands).
- Approximate trimming (`MAXLEN ~`, `MINID ~`) removes whole nodes, laid out as Redis does: a node
  closes at `stream-node-max-entries` entries (default 100; 0 means no entry limit) or when its
  listpack would reach `stream-node-max-bytes` (default 4096; 0 means no byte limit). Both are read
  live, but changing one also re-lays existing streams for trimming, `XINFO`, and `DUMP`, where Redis
  keeps the node boundaries it already built.
- `XINFO STREAM` `radix-tree-nodes` is an estimate. In Durable mode `radix-tree-keys` is exact for
  the first `StreamInfoNodeSampleEntries` entries (10,000) and extrapolated past that.

### JSON

`JSON.ARRAPPEND`, `JSON.ARRINDEX`, `JSON.ARRINSERT`, `JSON.ARRLEN`, `JSON.ARRPOP`, `JSON.ARRTRIM`,
`JSON.CLEAR`, `JSON.DEBUG`, `JSON.DEL`, `JSON.FORGET`, `JSON.GET`, `JSON.MERGE`, `JSON.MGET`,
`JSON.MSET`, `JSON.NUMINCRBY`, `JSON.NUMMULTBY`, `JSON.NUMPOWBY`, `JSON.OBJKEYS`, `JSON.OBJLEN`,
`JSON.RESP`, `JSON.SET`, `JSON.STRAPPEND`, `JSON.STRLEN`, `JSON.TOGGLE`, `JSON.TYPE`

- JSONPath and legacy paths, and `JSON.GET`'s `INDENT`, `NEWLINE`, and `SPACE`, behave as in RedisJSON.
- A document is capped at `Storage.MaxJsonDocumentBytes` (64 MiB by default).
- A regular expression in a path has a second for each text, and a text that takes longer does not match. A pattern that tries every
  way to match, such as `^(a+)+$`, changes to an engine that does not, and then finds what Redis finds. That engine does not know
  back references and lookarounds, with which Redis finds nothing.
- **Durable mode, in a script:** JSON text counts toward `MaxMemoryBytes` with the memory that it takes once it is parsed, about
  90 bytes for a number, so one command can handle an array of about 700,000 numbers. In Memory mode parsed JSON is
  not counted: a script can send the JSON that a client can, and a stored document counts in `used_memory`, as with any client.
- **Durable mode:** a document is stored as canonical text and rewritten under the key lock on each
  change, so a write costs the document's size.
- **Memory mode:** a large write may briefly overcommit memory while the document settles to its final
  size.

### Bloom and Cuckoo filters

`BF.ADD`, `BF.CARD`, `BF.DEBUG`, `BF.EXISTS`, `BF.INFO`, `BF.INSERT`, `BF.LOADCHUNK`, `BF.MADD`,
`BF.MEXISTS`, `BF.RESERVE`, `BF.SCANDUMP`

`CF.ADD`, `CF.ADDNX`, `CF.COMPACT`, `CF.COUNT`, `CF.DEBUG`, `CF.DEL`, `CF.EXISTS`, `CF.INFO`,
`CF.INSERT`, `CF.INSERTNX`, `CF.LOADCHUNK`, `CF.MEXISTS`, `CF.RESERVE`, `CF.SCANDUMP`

- `SCANDUMP` and `LOADCHUNK` use RedisBloom's chunk format, so a filter can move between Redis and
  PepperX in either direction.
- As in Redis, these commands publish only the `new` keyspace event, when they create a key.
- `CF.COMPACT` carries Redis's read-only flag, but PepperX saves and versions the compacted filter.
- **Durable mode:** filters are stored in 1 MiB pages, and a write rewrites only the pages it changed.

### Count-min, Top-K, and t-digest

`CMS.INCRBY`, `CMS.INFO`, `CMS.INITBYDIM`, `CMS.INITBYPROB`, `CMS.MERGE`, `CMS.QUERY`

`TOPK.ADD`, `TOPK.COUNT`, `TOPK.INCRBY`, `TOPK.INFO`, `TOPK.LIST`, `TOPK.QUERY`, `TOPK.RESERVE`

`TDIGEST.ADD`, `TDIGEST.BYRANK`, `TDIGEST.BYREVRANK`, `TDIGEST.CDF`, `TDIGEST.CREATE`, `TDIGEST.INFO`,
`TDIGEST.MAX`, `TDIGEST.MERGE`, `TDIGEST.MIN`, `TDIGEST.QUANTILE`, `TDIGEST.RANK`, `TDIGEST.RESET`,
`TDIGEST.REVRANK`, `TDIGEST.TRIMMED_MEAN`

- Top-K decay is random in Redis (a new seed per command), so `TOPK` results after decay are not
  compared exactly with Redis; the algorithm is the same.
- `RESTORE` of a Top-K payload with a decay outside (0, 1] is refused.
- The Durable page note under [Bloom and Cuckoo filters](#bloom-and-cuckoo-filters) applies here too.

### Time series

`TS.ADD`, `TS.ALTER`, `TS.CREATE`, `TS.CREATERULE`, `TS.DECRBY`, `TS.DEL`, `TS.DELETERULE`, `TS.GET`,
`TS.INCRBY`, `TS.INFO`, `TS.MADD`, `TS.MGET`, `TS.MRANGE`, `TS.MREVRANGE`, `TS.NRANGE`,
`TS.NREVRANGE`, `TS.QUERYINDEX`, `TS.QUERYLABELS`, `TS.RANGE`, `TS.READ`, `TS.REVRANGE`

- The label index is per container, so `TS.MGET`, `TS.MRANGE`, and `TS.QUERYINDEX` see the series in
  the current database only. Compaction rules work in every database. (RedisTimeSeries 8.12.1
  mishandles rules outside database 0; PepperX does not.)
- A compaction runs in the same atomic step as the sample that feeds it.
- Replacing a series (`SET`, `DEL` then create, `RESTORE ... REPLACE`, `COPY ... REPLACE`, or an
  envelope write over REST) unlinks the rules that fed it and the rules it fed, as Redis does.
  `RENAME` keeps rules pointing at the new name.
- `TS.READ` with `BLOCK` is a blocking command.
- **Memory mode, in a script:** `TS.ADD`, `TS.MADD`, `TS.INCRBY`, `TS.DECRBY`, and `TS.DEL` can read and write whole chunks
  and the buckets of every rule again for each sample. The time limit and the memory limit stop them anywhere, within the work of
  about one chunk, and the command then goes back: nothing of it is written, and the script stops with the usual error
  (`ERR Script stopped: it ran longer than N ms.`). What the script wrote before stays, as for any stop in Memory mode.
  `SCRIPT KILL` stops them the same way, unless the script has written before.
- **Memory mode** keeps chunks in a dictionary keyed by timestamp, as RedisTimeSeries does, with its quirks: the first chunk
  is at key 0 until an upsert moves it; a chunk whose first samples are deleted or written moves to the key of its new first
  timestamp; and a chunk that would go to a key that is taken is lost, its samples still counted in `totalSamples`. So after
  out-of-order writes and deletes a series can lose samples where Redis loses them, and never holds a timestamp twice.
- **Durable mode:** samples are rows, not chunks, so `TS.INFO`'s chunk fields are computed, and
  retention trims once per chunk's worth of samples rather than on every insert. No sample is lost to a taken chunk key.

### Vector sets

`VADD`, `VCARD`, `VDIM`, `VEMB`, `VGETATTR`, `VINFO`, `VISMEMBER`, `VLINKS`, `VRANDMEMBER`, `VRANGE`,
`VREM`, `VSETATTR`, `VSIM`

- HNSW graphs and `Q8`, `BIN`, and `NOQUANT` quantization as in Redis. `NOQUANT` scores may differ
  from Redis by one unit in the last place, and `VSIM` results with equal scores may come back in a
  different order.
- `COPY` of a vector set copies it, where Redis answers `ERR not supported for this module key`. The copy's
  graph is built on its first `VSIM`.
- **Durable mode:** elements are rows, and each controller keeps an HNSW graph in a cache that is rebuilt
  when another controller changed the set. `VSIM` with `TRUTH`, or on a set smaller than
  `Storage.VectorExactScanThreshold` (1,000 by default), is an exact scan; ties then come back oldest
  first.

### Query Engine

`FT.AGGREGATE`, `FT.ALIASADD`, `FT.ALIASDEL`, `FT.ALIASLIST`, `FT.ALIASUPDATE`, `FT.ALTER`,
`FT.CONFIG` (`GET`, `HELP`, `SET`), `FT.CREATE`, `FT.CURSOR` (`DEL`, `GC`, `READ`), `FT.DICTADD`,
`FT.DICTDEL`, `FT.DICTDUMP`, `FT.DROPINDEX`, `FT.EXPLAIN`, `FT.EXPLAINCLI`, `FT.HYBRID`, `FT.INFO`,
`FT.PROFILE`, `FT.SEARCH`, `FT.SPELLCHECK`, `FT.SYNDUMP`, `FT.SYNUPDATE`, `FT.TAGVALS`, `FT._LIST`

- **Indexes are per container, which means per RESP database.** As in Redis, `FT.CREATE` is refused
  outside database 0 (`Cannot create index on db != 0`). Unlike Redis, `FT.SEARCH` and the other
  `FT.*` commands run from another database do not see database 0's indexes: they reply
  `Index not found`. Issue `FT.*` commands from database 0.
- An index is updated in the same atomic step as the write that changes a document, on every
  protocol, in both modes.
- `FT.SUGADD`, `FT.SUGDEL`, `FT.SUGGET`, and `FT.SUGLEN` are listed by `COMMAND` but refused with
  `ERR the FT.SUG* suggestion dictionaries are not supported`. `FT.SYNADD` replies as Redis does
  (`No longer supported, use FT.SYNUPDATE`).
- `FT.*` commands publish no keyspace events of their own. `FT.DROPINDEX ... DD` publishes `del` for
  each document it deletes.
- **Memory mode, in a script or `MULTI`:** `FT.ALTER` and `FT.SYNUPDATE` build the new index beside the old one and put it in
  place when it is complete. A script that reaches its time limit, or `SCRIPT KILL`, stops them with the index as it was. Both
  indexes must fit in `maxmemory` while the new one is built; when they do not, the command fails with
  `OOM command not allowed when used memory > 'maxmemory'.` and the index is as it was. Outside a script a large index is built
  again in the background, as before.
- **Durable mode, in a script or `MULTI`:** the `FT` commands that change indexes, aliases, dictionaries, or settings
  (`FT.CREATE`, `FT.DROPINDEX`, `FT.ALTER`, `FT.ALIASADD`, `FT.ALIASUPDATE`, `FT.ALIASDEL`, `FT.SYNUPDATE`, `FT.DICTADD`,
  `FT.DICTDEL`, `FT.CONFIG SET`) are refused with
  `ERR FT.CREATE is not allowed in a script or MULTI in Durable mode: its change cannot be undone with them. Run it on its own`
  (with the name of the command), and nothing of them is done. They change PostgreSQL in a transaction of their own, or the
  settings of the controller, so a script that stopped or ran again could not undo them. Redis runs them in a script. Send them on
  their own. In Memory mode they run in a script or `MULTI`, as in Redis, where a script is not undone either.
- The `FILTER` of an index may use, for one document, 64 MiB plus 16 times the size of the fields that it reads. A document that
  needs more is not indexed and counts as an indexing failure: `FT.INFO` shows it in `hash_indexing_failures` and
  `last indexing error`. Redis has no such limit. Only a filter that copies a field many times, such as with `format`, reaches it.

Index types, query syntax, scoring, vector search, Durable consistency, and the full list of
differences from Redis are in [`SEARCH.md`](SEARCH.md).

### DUMP and RESTORE

`DUMP key` and `RESTORE key ttl payload [REPLACE] [ABSTTL] [IDLETIME seconds] [FREQ frequency]`
(listed under [Keys](#keys))

PepperX reads and writes Redis's serialization format (with its RDB version and CRC64 footer) for
every type, including the eight Redis 8 module types. A payload dumped from Redis 8.12.1 restores into
PepperX and the reverse, byte for byte where Redis itself is deterministic. This is the way to move
data between Redis and PepperX; see [`MEMORY_MODE.md`](MEMORY_MODE.md#moving-a-workload-from-redis).

- Errors are checked in Redis's order: the TTL, then `BUSYKEY`, then the payload.
- A TTL already in the past deletes the key (with a `del` event) instead of restoring it.
- `RESTORE` publishes `new` then `restore`, `REPLACE` included.
- `IDLETIME` and `FREQ` set the LRU and LFU state in Memory mode. Durable mode accepts and ignores
  them.
- Not carried, as in Redis: a time series' compaction rules and source key. Not carried, unlike
  Redis: a stream's `XADD` idempotency (`IDMP`) state.
- Search indexes are not keys and are not dumped; run `FT.CREATE` on the target and it indexes the
  restored keys.

### Blocking commands

`BLPOP`, `BRPOP`, `BLMOVE`, `BLMOVEM`, `BRPOPLPUSH`, `BLMPOP`, `BZPOPMIN`, `BZPOPMAX`, `BZMPOP`,
`BZMOVE`, `XREAD ... BLOCK`, `XREADGROUP ... BLOCK`, `TS.READ ... BLOCK`

- A blocked client is served when a push arrives, in arrival order, with the same timeout and reply
  rules as Redis. Inside `MULTI` a blocking command runs without blocking, as in Redis.
- A woken client gets `WRONGTYPE` when Redis would send it (the key was replaced by another type).
- `CLIENT UNBLOCK` wakes a client blocked on the same controller.
- **Durable mode:** a client blocked on controller B is woken by a push on controller A: the push publishes a
  small wake-up message through PostgreSQL, and controller B retries the pop inside its own key lock.
  Fairness is per controller: clients blocked on the same controller are served in arrival order, but there
  is no global order across controllers, so a client that blocked earlier on another controller may be served
  later.
- Blocking commands are RESP only. The REST, WebSocket, and MCP command interfaces refuse them
  (`XREAD` and `XREADGROUP` without `BLOCK` are allowed there).

### Transactions

`MULTI`, `EXEC`, `DISCARD`, `WATCH`, `UNWATCH`

- `EXEC` runs the queue atomically and isolated. In Memory mode it takes the lock of every key in the
  queue (or the container's gate for a container-wide command). In Durable mode the whole queue is
  one PostgreSQL transaction holding every key's advisory lock, so it is atomic and isolated across
  controllers. The string files the queue writes are flushed to disk together, in parallel, just before the
  transaction commits (as are those of a multi-key command such as `MSET`); a 1,000-`SET` `EXEC` takes
  about 3 to 4.5 s on a laptop, most of it one PostgreSQL round trip after another. When the queue's
  strings exceed 64 MiB in memory, the oldest go to their files at once, and their files are removed
  again if the transaction fails.
- A command that fails to queue (unknown command, wrong arity) aborts the transaction with
  `EXECABORT`; a runtime error is returned in its slot and the other commands still run, as in Redis.
  `EXEC` with the wrong arity also aborts.
- `WATCH` sees changes from every protocol and controller, plus expiry and eviction: each write bumps the
  key's version, and `EXEC` compares versions inside its locks. An aborted `EXEC` returns a null array
  (RESP2 `*-1`, RESP3 `_`).
- At most `Resp.MaxTransactionCommands` commands (10,000 by default) can be queued.
- **Memory mode:** when memory is over the limit, a transaction containing a command that may grow
  memory is refused as a whole at `EXEC` (`EXECABORT ... OOM ...`). Redis refuses such a command
  when it is queued.
- The same transactions are available over REST (`POST /v1.0/containers/{c}/transaction`),
  WebSockets, and MCP, with `Watch` given as key versions; see [`DATA_TYPES.md`](DATA_TYPES.md).

### Pub/sub

`SUBSCRIBE`, `UNSUBSCRIBE`, `PSUBSCRIBE`, `PUNSUBSCRIBE`, `PUBLISH`, `SSUBSCRIBE`, `SUNSUBSCRIBE`,
`SPUBLISH`, `PUBSUB` (`CHANNELS`, `HELP`, `NUMPAT`, `NUMSUB`, `SHARDCHANNELS`, `SHARDNUMSUB`)

- RESP2 subscribers get Redis's subscribe-mode rules; RESP3 subscribers get push frames and can run
  other commands on the same connection.
- Sharded channels (`SSUBSCRIBE`, `SPUBLISH`) behave as on a standalone Redis: one shard holds every
  channel.
- A connection may hold at most `Resp.MaxSubscriptionsPerConnection` subscriptions (10,000 by
  default). A subscriber whose unsent output exceeds `Resp.PubSubOutputBufferBytes` (32 MiB) is
  disconnected, like Redis's `client-output-buffer-limit pubsub`.
- **Memory mode:** an in-process broker.
- **Durable mode:** messages fan out to every controller through PostgreSQL `LISTEN`/`NOTIFY`. PostgreSQL
  caps a notification at 8,000 bytes, so a message over 7,900 bytes is refused with
  `ERR message exceeds 7900 bytes in Durable mode`. Delivery to other controllers is best effort and at most
  once, as Redis pub/sub is; messages from one controller arrive in the order they were published.
  `PUBLISH`'s reply and the `PUBSUB` counts cover the controller that answers, not the cluster.
- Pub/sub is RESP only. For change notifications in an application, WebSockets `Subscribe` is often
  simpler; see [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md).

### Keyspace notifications

`__keyspace@<db>__:<key>` and `__keyevent@<db>__:<event>` messages with Redis's event names, turned on
by `Resp.NotifyKeyspaceEvents` (empty, which is off, by default) or at runtime by
`CONFIG SET notify-keyspace-events`. The flag string is Redis's, including `d` (module types), `n`
(new keys), and the hash-field and set-member expiry events.

- Notifications come from PepperX's object event bus, so a write over REST, S3, WebSockets, or MCP,
  an expiry, and an eviction produce the same messages as a RESP write. A whole-value write from
  another protocol (a REST or S3 `PUT`, for example) notifies `set` for a string and `restore` for a
  structured value. A command sent through the REST, WebSocket, or MCP command interface notifies as
  it would over RESP.
- Content written in place through the file data path notifies `set` for each committed change (a partial write, a
  truncation), and `new` too when it creates the key; a new hard link notifies `new` and `set` for its name, and
  removing one name of a hard-linked file `del` for that name. A file attribute change (mode, owner, times) and a
  compaction notify nothing, as a metadata change does not.
- A value written in place reads over RESP like any other: `GET`, `GETRANGE`, `STRLEN`, and the rest see the same bytes
  as S3 and REST, holes as zero bytes.
- Bloom, Cuckoo, Count-min, Top-K, t-digest, and vector set commands publish only `new`, when they
  create a key, as Redis does.
- A rename made by a file operation (the `Renamed` object event, from a namespace rename over the file
  protocols or the file API) notifies as `RENAME` does: `new` on the new key, then `rename_from` on the
  old key, then `rename_to` on the new key. A folder rename publishes once, for the folder's own keys
  (both ending in `/`), not once for each name under the folder. A rename that replaced an existing
  target also publishes `del` for the target.
- **Durable mode:** notifications are cluster-wide. `expired` events come from the expiry sweeper,
  so they are published when the sweeper removes the key, not when a read first finds it expired.
- **Memory mode:** eviction publishes `evicted`.
- The flags `o`, `c`, and `m` are accepted but produce no events.
- `<db>` is the RESP database index of the container. A container with no index (one reached only
  by `PEPPERX.SELECT`, REST, or S3) publishes no notifications.

---

## Versioned containers

A container with [object versioning](VERSIONING.md) enabled keeps the values it overwrites, changes,
and deletes, strings and structured values alike. RESP has no command that addresses a version, and
none was added, so a Redis client sees a versioned container exactly as an unversioned one:

- Reads see current objects only. `GET`, `MGET`, `EXISTS`, `TYPE`, `SCAN`, `KEYS`, `DBSIZE`, and
  `RANDOMKEY` ignore noncurrent versions, and a key whose latest version is a delete marker is
  missing (`nil`, `0`, `none`).
- Every string write keeps the value it replaced as a noncurrent version. That includes the commands
  that change a string in place (`APPEND`, `SETRANGE`, `SETBIT`, `INCR` and the rest), so a counter in
  a versioned container gains one version per increment.
- Every command that changes a structured value (`HSET`, `LPUSH`, `SADD` of a new member, `ZADD`,
  `XADD`, `JSON.SET`, `TS.ADD`, `VADD`, and the rest) keeps a copy of the whole value as it was before
  the command, one version per command; inside `MULTI`/`EXEC` each command is its own version. The rule
  is the `WATCH` counter: a command that moves it makes a version, and one that leaves it alone (`SADD`
  of an existing member, an `HDEL` of a missing field) makes none. Field and member TTL commands and
  expiry, `EXPIRE`, `PERSIST`, and the stream consumer-group commands (`XGROUP`, `XREADGROUP`, `XACK`,
  `XCLAIM`, `XAUTOCLAIM`) make no version. Details:
  [Structured values keep every version](VERSIONING.md#structured-values-keep-every-version).
- That makes every change cost a copy of the value: a large hash, a list used as a queue, a busy
  stream, or a counter gains one full copy per change, and each command takes time proportional to the
  value's size. Keep such keys in an unversioned container, or set retention. Under `noeviction` in
  Memory mode, a command can be refused with `OOM` because the copy does not fit.
- Every delete leaves a delete marker and keeps the value behind it: `DEL`, `UNLINK`, `GETDEL`, the
  source key of `RENAME`, `RENAMENX`, and `MOVE`, expiry, `FLUSHDB`, and `FLUSHALL`. A flush of a
  versioned container frees no space; the keys read as gone and their values stay recoverable. `COPY`
  and the destination of `RENAME` write a new version. Because the source is kept, `RENAME` and `MOVE`
  copy the value in a versioned container and take time proportional to its size.
- Keyspace notifications: `del` when a delete adds a marker. A permanent delete of a noncurrent version,
  made over another protocol, publishes nothing; one that promotes an older version to current
  publishes `set`.

To list, read, restore, or permanently delete versions, use S3, REST, WebSockets, MCP, or the
dashboard. See [`VERSIONING.md`](VERSIONING.md).

---

## Lua scripts

This is the reference. [SCRIPTING.md](SCRIPTING.md) is a guide for application developers, with examples, client libraries, and
what to do about each error.

`EVAL`, `EVALSHA`, `EVAL_RO`, `EVALSHA_RO`, and `SCRIPT LOAD|EXISTS|FLUSH|KILL|HELP` work as in Redis 8.12, with the same
Lua 5.1 dialect, `redis.*` functions, libraries (`cjson`, `cmsgpack`, `struct`, `bit`), replies, and error texts. `redis.call`
runs every command that PepperX has, except those that Redis also refuses in scripts. Two settings, both off by
default, let them run over other protocols too: `AllowOnCommandInterface` for [REST](REST_API.md#lua-scripts) and WebSockets, and
`AllowOnMcp` for MCP. PepperX.Warden has its own setting for RESP, REST, and WebSockets, and runs no scripts over MCP
(see [WARDEN.md](WARDEN.md#scripts-and-functions)).

A script is atomic. Nothing on any protocol sees or changes what it uses until it ends. How that works depends on the mode:

| | Memory mode | Durable mode |
|---|---|---|
| While a script runs | Its whole container waits. With `SharedPathEnabled`, only the keys in `KEYS` wait for [scripts that use no others](#scripts-that-use-only-their-declared-keys). Other containers go on, unless the script can reach other databases (`SELECT`, `MOVE`, `COPY ... DB`, `FLUSHALL`): then all of them wait. | Only the keys that it has used wait, for reads as well as writes. |
| A command that waits too long for a script | `BUSY`, after `busy-reply-threshold` (5 seconds) | It waits. The script's time limit ends the wait. |
| A script that finds no free place (`MaxConcurrent`, `MaxTotalMemoryBytes`) | `BUSY`, after the same time | Same |
| A script that raises an error | Keeps what it wrote, as in Redis | Same |
| A script that is stopped (limit, kill) | Keeps what it wrote | Everything is undone. Inside `MULTI`, so is the whole transaction, and `EXEC` answers `EXECABORT`. |
| `SCRIPT KILL` after a write | `UNKILLABLE` | Works |
| The client disconnects | The script ends if it has not written | The script ends and is undone |
| After a restart | Scripts are gone, as in Redis | `EVALSHA` still finds them, on every controller |

Things to know when you write scripts:

- In Durable mode a script can run more than once before it succeeds, when it conflicts with another one. Only the last run counts,
  but `TIME` and `math.random` give other values each time. Declaring every key in `KEYS` avoids most conflicts. From the
  fourth run on, such scripts run one after another. A script that still gets no lock after 14 runs answers
  `ERR the script could not run because of conflicting transactions; retry`, and nothing was written. So does one that meets another
  kind of conflict, such as a changed key, for the fourth time; lost locks do not count for that.
- `PUBLISH` in a script sends the message when the script's writes are final. In Durable mode a stopped script sends nothing.
- In Durable mode, what a script writes stays in memory until the commit, so it counts toward `MaxMemoryBytes` and
  `MaxTotalMemoryBytes` until then: string values, published messages, and about 500 to 3,000 bytes for each write or
  deletion. `FLUSHDB` and `FLUSHALL` need no memory for the keys that they delete, except in containers that keep versions. Elements of hashes, lists, and the other structured types go to PostgreSQL at once and do not count. Only
  what is still needed counts: a string that the script replaces or deletes again is freed, unless the container keeps versions. In
  `MULTI`, all scripts share one `MaxMemoryBytes` for this. Plain commands in the `MULTI` do not count. Over the limit, the script is
  stopped, `pcall` cannot catch that, and everything is undone. With the default of 64 MiB, a script can write about 50 MiB of strings.
  To write more, use several scripts or raise `MaxMemoryBytes`. In
  Memory mode the values are data of the database at once and count toward `maxmemory` instead.
- `SCRIPT KILL` stops the scripts that run in the selected database and have passed `busy-reply-threshold`, on every controller. In Durable
  mode it works until the commit, also while a script waits for keys or is about to run again. The same holds for `FUNCTION KILL`, and
  for scripts and functions in `MULTI`.
- In Durable mode `MaxDurationMs` is one limit for all runs of a script together, and starts before it waits for its first key. For `MULTI`
  it covers all scripts of the transaction and the waits for its locks.
- In Memory mode, memory is compared with `maxmemory` once, after the eviction that comes before a script, as in Redis. For a `MULTI`
  with scripts that happens once for the whole transaction. A script that starts below the limit may go above it. One that starts above it gets
  `OOM` at its first write, unless it has the flag `allow-oom`. With an eviction policy that finds keys to evict it does not get `OOM`.
  When all keys that could be evicted are in use, for example by a long script in another database, commands and scripts that add data wait
  for up to a second, without holding locks, and only then get `OOM`. A transaction waits for up to a second in all, from its first command
  to the end of `EXEC`. A script waits before it starts, and other scripts run meanwhile. After the wait it needs a free place again, ahead
  of scripts that came later. All its waits for a place together last `BusyReplyThresholdMs` at most. These scripts do not wait for memory: `EVAL_RO`, `EVALSHA_RO`, and `FCALL_RO`, the flags
  `no-writes` and `allow-oom`, and scripts without a `#!` line whose source names every command as a string and no command that adds
  data. Such scripts may read and delete.
- `SCRIPT DEBUG YES` and `SYNC` are refused. There is no debugger.
- Upgrade every controller before applications start to use scripts. Older controllers do not know the commands.

### Scripts that use only their declared keys

This is off by default. Set `Resp.Scripting.SharedPathEnabled` to `true` to turn it on; that works while the controller runs.

In Memory mode a script holds its whole container, because it could touch any key. With this setting PepperX reads each script when it
compiles it. If the source shows that the script touches only the keys in `KEYS` and is short, other commands and scripts on other keys run
at the same time. It is still atomic for its own keys. The lock scripts of redis-py and node-redlock are such scripts.

A script qualifies when all of this holds:

- Every command name is a string in the source, called with `redis.call` or `redis.pcall`, directly, through a local alias
  (`local call = redis.call`), or with `pcall(redis.call, ...)`.
- The commands are common ones for single keys, or with a fixed layout of keys (`MGET`, `DEL`, `MSET`, `SINTERSTORE`).
  `SORT`, `ZUNIONSTORE`, `SCAN`, `KEYS`, `RENAME`, `RESTORE`, the module commands, and commands that reach other databases do not
  qualify.
- Every key is `KEYS[n]`, a local variable that is set once from it, the loop variable of `ipairs(KEYS)`, or `unpack(KEYS)`. A key that
  the script builds (`KEYS[1] .. ':lock'`) does not qualify: pass it in `KEYS`.
- `KEYS` and `ARGV` are only read, by index or with `#`, `ipairs`, `pairs`, and `unpack`.
- The only loops are over `KEYS` or `ARGV`, or have a number up to 64 as their end. There is no loop in a loop, no `while` or `repeat`,
  no function, and no pattern matching or `string.rep`. A loop calls only commands that take the same time for any size of value, plus
  `GET` of the key that the loop is at, and does not work on texts.
- It is small: at most 512 calls of commands (a call in a loop counts 64 times), at most 8 of commands that read or write a whole
  value, such as `SMEMBERS`, and at most 32,768 words and symbols of source, which also count 64 times in a loop.
- It does little work on texts. To compare two texts, use one as an index, or pass one to a command counts 4, and to convert one to a
  number (`tonumber`, `a + 0`) counts 32; in a loop, 64 times as much. The sum is at most 2,048. Numbers and texts in the source are
  free, and so is comparing with a text in the source. Outside loops a script can join, encode, hash, or `unpack` 16 times.
- After its first write, in the order of the source, it does not use `..` or `unpack` more than 4 times, and does not use
  `table.concat`, `string.format`, `cjson`, `cmsgpack`, or `struct`.
- The call is small: at most 64 keys, 1,024 arguments (64 if the script has a loop over `ARGV`), and 64 KiB of keys and arguments.
- What its keys hold is small. If the script reads whole values or strings, at most 2,000 members and 256 KiB together. If it reads
  elements, such as with `HGET`, at most 8 MiB in each key.
- In a container with a search index, a script that writes makes at most 8 writes, does not build texts, and its arguments and what its
  keys hold are at most 4 KiB together. The index reads all text fields of a hash again when one of them changes.

A script that qualifies can still turn out to be slow. If it has run for 5 ms, or has used 1 MiB of memory, when it comes to its first
write, PepperX stops it and runs it again alone. Nobody sees the first run: its log messages, command counts, and replies are dropped. Only
the time of last use of the keys that it read can change. After the first write a script is not stopped, as in Redis. In `MULTI` a script
cannot run again, so there a script that builds texts runs alone from the start.

The limits keep such a script about as short as one ordinary command. They matter beyond the container, because containers share
their key locks.

Commands that look at the whole container wait for such a script too: `DBSIZE`, `SCAN`, `KEYS`, `FT.SEARCH` and the other commands
on indexes, and listings over REST, WebSockets, MCP, and S3. So do all reads of its keys, over every protocol. `BUSY`, `SCRIPT KILL`, and
`FUNCTION KILL` work as for any other script. A client in another database can wait for the same lock; its `BUSY` message does
not name `SCRIPT KILL`, which stops only scripts of the client's own database. Only counters are not exact while a script runs: `INFO keyspace`, the metrics, and
the container statistics.

Any other script runs alone in its container, as before, and so does every function of a library. The results are the same. In a
trace, the span `script.execute` has `pepperx.script.shared`, and `pepperx.script.exclusive_reason` when that is false.

In Durable mode the setting changes nothing: scripts lock their keys one by one.

### Functions

`FUNCTION LOAD|DELETE|LIST|STATS|DUMP|RESTORE|FLUSH|KILL|HELP`, `FCALL`, and `FCALL_RO` work as in Redis 8.12. `FUNCTION DUMP` writes
Redis's format, so libraries move between Redis and PepperX in both directions. In Durable mode a library is in PostgreSQL and
every controller uses it as soon as `FUNCTION LOAD` has answered. In Memory mode it is gone after a
restart, unless it is a `.lua` file in `Resp.Scripting.FunctionDirectory`: the controller loads those when it starts, and does not start if
one is not valid. A backup of all containers includes all libraries, and `rehydrate --mode Rebuild` puts them back.

**One difference from Redis:** the local variables of a library do not keep their values between calls. Each call starts with the
values that the library had when it was loaded. In Redis a counter in such a variable goes on until the server restarts. Keep such
values in keys.

`FUNCTION STATS` shows a function that runs on this controller. `FUNCTION KILL` reaches every controller, like `SCRIPT KILL`.

- A library may take 500 ms to load, and all libraries of one `FUNCTION RESTORE` 5 seconds together. `MaxDurationMs` can lower both.
- Names of libraries and functions may have at most 1,024 characters. Redis has no limit.
- A controller compiles a library from another controller when one of its functions is called. If that fails, only the functions of that library
  answer an error, and it can still be listed, replaced, and deleted.
- In Memory mode, if one function of a library uses `SELECT`, `MOVE`, `COPY ... DB`, or `FLUSHALL`, every function of that library holds
  all databases while it runs. Put such functions into a library of their own.
- Every `FUNCTION LOAD` in Durable mode writes the copy of all libraries to the storage nodes. With tens of megabytes of libraries that
  takes a few hundred milliseconds.
- If the database is lost and the storage nodes are not, the first change of the libraries puts the old ones back first, as
  `rehydrate` does.

### Settings and limits

The limits are in `Resp.Scripting`:

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | `false` removes the script commands |
| `MaxDurationMs` | 30000 | Run time of one script; 0 for no limit |
| `BusyReplyThresholdMs` | 5000 | See above. `CONFIG SET busy-reply-threshold` (or `lua-time-limit`) changes it until the restart |
| `MaxConcurrent` | 0 | Scripts that run at once on the controller; 0 for the number of processors. In Durable mode never more than a quarter of `Database.MaxPoolSize` |
| `MaxMemoryBytes` | 64 MiB | Memory of one script. In Durable mode with what its transaction holds until the commit |
| `MaxTotalMemoryBytes` | 512 MiB | Memory of all scripts on the controller, counted in the same way, with their replies until they begin to be sent. [Replies that clients have not read](#replies-that-clients-do-not-read) may take as much again |
| `MaxCommandsPerScript` | 100000 | `redis.call` and `redis.pcall` in one script |
| `MaxScriptBytes` | 1 MiB | Size of the source |
| `MaxReplyDepth` | 128 | Nesting of the reply |
| `MaxCachedScripts` | 500 | Scripts kept from `EVAL`. The oldest go first; those from `SCRIPT LOAD` stay until `SCRIPT FLUSH` |
| `MaxCacheBytes` | 64 MiB | Memory of all kept scripts, and separately of all function libraries, compiled. In PostgreSQL it limits the size of the sources, with 512 bytes more for each script |
| `SharedPathEnabled` | `false` | Memory mode: whether [scripts that use only their declared keys](#scripts-that-use-only-their-declared-keys) run beside other commands |
| `FunctionDirectory` | empty | Memory mode: directory with function libraries to load at the start |
| `AllowOnCommandInterface` | `false` | Whether scripts run over [REST](REST_API.md#lua-scripts) and WebSockets |
| `AllowOnMcp` | `false` | Whether scripts run over MCP |

Other limits have no setting:

- The scripts of one `MULTI` share `MaxDurationMs`. It starts with the first one. `SCRIPT KILL` also stops the ones after it.
- In Durable mode one script can lock half as many keys as PostgreSQL has room for (`max_locks_per_transaction` times the sum of
  `max_connections` and `max_prepared_transactions`), and all scripts of a controller three quarters. With PostgreSQL's defaults that is
  3,200 and 4,800 keys. A script that wants more is undone and gets an error. Raise `max_locks_per_transaction` for larger scripts.
- A command that a script calls is stopped while it builds its result, not afterwards: the memory that it needs on the way and its
  reply count toward `MaxMemoryBytes`, and its loops look at `MaxDurationMs`. A small command can ask for a lot, such as
  `SRANDMEMBER key -50000000`, `MGET` with one large key many times, or `TS.RANGE ... EMPTY`.
- A script can log 50 messages with `redis.log`, and all scripts of a controller 100 in a second. The log says how many were dropped.
- `INFO errorstats` counts the error codes that scripts make up, such as `MYERR`, up to 128 different codes. Other codes, and first
  words that are no code (32 characters at most: capital letters, digits, and `_`), are counted as `OTHER`.

#### Replies that clients do not read

Once a script's reply begins to be sent, it no longer counts as script memory, so a slow client never keeps a script from running.
All replies of 16 KiB or more that clients have not read yet, over RESP, REST, and WebSockets, may together take as much as
`MaxTotalMemoryBytes`. Under that limit nobody is closed, however slowly they read. A reply that takes them over it closes connections
until they fit, as `maxmemory-clients` does in Redis:

1. first clients that take nothing for 10 seconds, or less than 64 KiB a second on average over at least 10 seconds, the slowest first.
   Over WebSockets the controller sees only when a whole message has been taken, so there it is a client that has not taken its current message
   after 10 seconds and one more for each 256 KiB;
2. then the slowest of the tenant, or of the whole controller without PepperX.Warden, that holds the most.

The script has run by then, so a client that is closed must not assume that nothing was written. Each is logged as a warning.
`INFO memory` shows `script_unread_reply_bytes` and `script_unread_replies_closed`. Replies over MCP are not counted.

Each has an environment variable with the prefix `PEPPERX_RESP_SCRIPTING`: `_ENABLED`, `_SHARED_PATH_ENABLED`, `_MAX_DURATION_MS`,
`_BUSY_REPLY_THRESHOLD_MS`, `_MAX_CONCURRENT`, `_MAX_MEMORY_BYTES`, `_MAX_TOTAL_MEMORY_BYTES`, `_MAX_COMMANDS` (for
`MaxCommandsPerScript`), `_MAX_SCRIPT_BYTES`, `_MAX_REPLY_DEPTH`, `_MAX_CACHED_SCRIPTS`, `_MAX_CACHE_BYTES`, `_FUNCTION_DIRECTORY`,
`_ALLOW_ON_COMMAND_INTERFACE`, and `_ALLOW_ON_MCP`. The [settings API](REST_API.md#put-v10adminsettings) and the dashboard change all
but `FunctionDirectory`.

---

## Not supported

These reply exactly as Redis does to an unknown command, `ERR unknown command '<cmd>', with args
beginning with: ...`:

- **Replication and durability waits:** `WAIT`, `WAITAOF`, `REPLICAOF`, `SLAVEOF`, `FAILOVER`.
  They do not apply to PepperX's design. Durable controllers share one storage layer instead of copying
  data to replicas, and a write is durable when its reply is sent, so there is nothing to wait for
  and no replica to promote; any controller serves any key. Memory mode is a single node with no
  persistence. Code that calls `WAIT` after a write to confirm durability can drop the call against
  Durable mode.
- **Cluster:** `CLUSTER`, and the cluster redirection protocol. Durable mode scales by running more
  controllers against one database, not by sharding. See
  [Clients that default to cluster mode](#clients-that-default-to-cluster-mode).
- **Persistence commands:** `SAVE`, `BGSAVE`, `BGREWRITEAOF`. Durable mode persists every write;
  Memory mode persists nothing.
- **Administration:** `ACL`, `MODULE`, `MONITOR`, `DEBUG`, `SHUTDOWN`, `SWAPDB`, `MIGRATE`,
  `LATENCY`, `SLOWLOG`.
- **Others:** `PFDEBUG`, `PFSELFTEST`, `MEMORY` subcommands other than `USAGE` (`MEMORY STATS`,
  `MEMORY DOCTOR`, and so on reply `ERR unknown subcommand`), `CLIENT KILL`, `PAUSE`, `UNPAUSE`,
  and `TRACKING` (unknown subcommand), the legacy search commands Redis 8.12.1 no longer ships
  (`FT.ADD`, `FT.GET`, and the like), and the Redis 8.12 additions PepperX leaves out (`AR*` arrays,
  `HIMPORT`, `HOTKEYS`, `XCFGSET`, `XIDMPRECORD`).

---

## Semantics by mode

**Atomicity.** Every command is atomic in both modes. Memory mode takes the key's lock stripe
(multi-key commands take theirs in ascending order; container-wide commands such as `FLUSHDB` and
`KEYS` take the container's gate). Durable mode runs each command as one PostgreSQL transaction
holding a transaction-scoped advisory lock per key, taken in ascending order, so a command is atomic
across all controllers. A Durable command is visible to every controller as soon as it returns.

**Complexity.** Memory mode keeps Redis's complexity. Durable mode works over rows, and a few
operations cost more:

| Operation | Redis and Memory mode | Durable mode |
|---|---|---|
| `ZRANK`, `ZREVRANK`, `ZRANGE` by rank | O(log n) | O(rank) |
| `LINDEX`, `LRANGE`, `LSET` by index | O(n) to the index | O(n) to the index, plus renumbering when positions run out |
| Set algebra, `ZUNION`/`ZINTER`/`ZDIFF` and their `STORE` forms, geo searches | As Redis | Load the whole values involved |
| `SPOP`, `SRANDMEMBER` with a count | As Redis in Redis; O(set size) in Memory mode | O(set size) |
| `APPEND`, `SETRANGE`, `SETBIT`, `INCR` on a string | O(change) | Rewrites the whole string as a new extent file |
| `VSIM` below the exact-scan threshold, or with `TRUTH` | HNSW, or exact with `TRUTH` | Exact scan over rows |

**`OBJECT` and `MEMORY`.** Memory mode reports real values: the LRU clock (`OBJECT IDLETIME`), the
LFU counter (`OBJECT FREQ`, under an LFU policy), and the accounted size (`MEMORY USAGE`). Durable
mode keeps no access clock: `OBJECT FREQ` is refused, `OBJECT IDLETIME` is the time since the last
change, and `MEMORY USAGE` is an estimate. `OBJECT ENCODING` matches Redis in both modes.

**Memory limit.** Memory mode refuses a write that would exceed `maxmemory` when nothing can be
evicted, with `-OOM command not allowed when used memory > 'maxmemory'.`. Durable mode has no limit.

**Expiry.** See [Expiry](#expiry) for the clock each mode uses and how expired keys are removed.

**Blocking and pub/sub across controllers.** See [Blocking commands](#blocking-commands) (fairness is per
controller) and [Pub/sub](#pubsub) (7,900-byte cap and per-controller counts in Durable mode).

**Restart.** Memory mode starts empty. Durable mode keeps everything, including stream consumer
groups and search indexes, which each controller rebuilds in memory from PostgreSQL.

---

## Differences from Redis

Everything not listed here is intended to match Redis 8.12.1, and the parity suites check it.

Both modes:

- `INCRBYFLOAT` and `HINCRBYFLOAT` add in decimal, and as 64-bit doubles beyond about 7.9e28.
- `WAIT` and the rest of [Not supported](#not-supported).
- Scripts: a script blocks its container or its keys instead of the server, and has limits for time, memory, and commands
  ([Lua scripts](#lua-scripts)). Local variables of a function library start again with each call. `pairs` and `cjson.encode` go
  through a table in the order in which its keys were added. There is no script debugger, and bytecode (`string.dump`) is refused.
  `^` can differ in the last digit, and `#` of a table with holes can give another of the lengths that Lua allows.
- `FT.*` indexes are per container: they are created in database 0 and only visible from database 0.
  `FT.SUG*` is refused; see [`SEARCH.md`](SEARCH.md#differences-from-redis) for the rest.
- Keyspace notification flags `o`, `c`, and `m` produce no events, and neither do the flags for hash fields (`S`, `T`, `I`, and
  `V`, the `__subkey...` channels). `CONFIG SET` accepts them.
- `CONFIG SET` is not saved and, in Durable mode, applies to one controller. `stream-node-max-entries`
  accepts 0 to 1,000,000, and changing it or `stream-node-max-bytes` re-lays existing streams.
- `SADD` and `ZADD` do not use the argument count as an encoding size hint; lists are modelled as one
  quicklist node. Both only affect `OBJECT ENCODING`.
- `SPOP` and `SRANDMEMBER` with a count are O(set size).
- `SUNIONCARD ... APPROX` counts exactly; Redis estimates.
- Geo results can differ in the last digit off Linux; equal-distance ties may reorder under `COUNT`.
- `TS.RANGE`, `TS.REVRANGE`, `TS.MRANGE`, and `TS.MREVRANGE` with `EMPTY` make at most 67,108,864 rows for empty buckets of one
  series. More is refused with `OOM command not allowed when used memory > 'maxmemory'.`; Redis tries, and runs out of memory.
  `COUNT` bounds the rows.
- `SRANDMEMBER`, `HRANDFIELD`, `ZRANDMEMBER`, and `VRANDMEMBER` refuse a count below -1,073,741,823 with `ERR value is out of range`.
  Redis does that for some of these counts, and stops responding for others.
- `VSIM` ties may reorder; `NOQUANT` scores may differ by one unit in the last place.
- `CF.COMPACT` is saved and versioned although Redis flags it read-only.
- `RESTORE` drops a stream's `IDMP` state and refuses a Top-K decay outside (0, 1].
- `CLIENT NO-EVICT` has no effect.

Memory mode:

- `used_memory` is PepperX's accounting formula, not allocator bytes, so eviction starts at a
  different point than in Redis for the same data.
- The `lrm` eviction policies are not supported.
- A transaction over the memory limit is refused at `EXEC`, not when the command is queued.
- A large JSON write may briefly overcommit memory.

Durable mode:

- The complexity differences in [Semantics by mode](#semantics-by-mode).
- `OBJECT FREQ` refused, `OBJECT IDLETIME` is time since the last change, `MEMORY USAGE` estimated.
- `INFO keyspace` reports `expires=0` and `avg_ttl=0`.
- `CONFIG SET maxmemory` and `maxmemory-policy` are refused.
- A hash's member count includes expired fields until the sweeper removes them.
- Small mixed sets are not in insertion order.
- `expired` notifications come from the sweeper.
- A key is capped at `Storage.MaxKeyBytes` bytes (default 1024, at most 2048).
- Pub/sub messages are capped at 7,900 bytes, and `PUBLISH` and `PUBSUB` counts are per controller.
- Blocking fairness is per controller.
- `TS.INFO` chunk fields are computed, and retention trims once per chunk's worth of samples.
- `RESTORE` ignores `IDLETIME` and `FREQ`.
- `SCAN` cursor values differ from Redis's (the guarantees do not).
- `XINFO STREAM` node counts are estimated past the first 10,000 entries.
- `VSIM` below the exact-scan threshold is exact, with ties oldest first.

---

## How parity is tested

The claim is that a command behaves and replies as it does on Redis 8.12.1, in both modes, except for
the differences above. It is checked four ways:

- **Parity scripts.** Each command family has scripts that run the same commands against PepperX and
  a pinned Redis 8.12.1 (`docker/compose.test.yaml`, port 6391; override with `PEPPERX_TEST_REDIS`),
  under RESP2 and RESP3, and require the same reply at every step. They run against both modes. The
  multi-connection features (transactions, pub/sub, notifications, blocking) have their own scripts,
  and the Redis 8 types replay command captures taken from Redis.
- **Differential fuzzing.** `RespDifferentialFuzzSuite` sends random command sequences to PepperX and
  Redis and compares every reply (`PEPPERX_FUZZ_COMMANDS`, `PEPPERX_FUZZ_SEED`).
- **Client interop.** StackExchange.Redis drives the test suites; `tests/redis-py/interop.py` and
  `tests/ioredis/interop.mjs` exercise `redis-py` and `ioredis`.
- **Libraries that use Lua scripts.** `tests/ScriptClientMatrix.sh` (`.bat`) runs redis-py, ioredis, BullMQ, node-redlock,
  StackExchange.Redis, DistributedLock.Redis, asynq, Sidekiq, and Redisson in containers against the addresses you give it. A target with two addresses
  is two Durable controllers, with producers on one and consumers on the other. The versions are in `tests/clients.env`.

  ```
  tests/ScriptClientMatrix.sh --target memory=127.0.0.1:6381 --target durable=127.0.0.1:6379,127.0.0.1:6380
  ```
- **Payload fixtures.** `DUMP` payloads for every type are compared byte for byte with Redis's.

Without the reference Redis, the differential cases are skipped rather than failed.

---

## See also

- [`RESP_COMPATIBILITY.md`](RESP_COMPATIBILITY.md): Redis compatibility by command family, and every command beyond Redis
- [`SCRIPTING.md`](SCRIPTING.md): Lua scripts for application developers
- [`DATA_TYPES.md`](DATA_TYPES.md): every type, its JSON envelope, and the command interface
- [`SEARCH.md`](SEARCH.md): the Query Engine
- [`MEMORY_MODE.md`](MEMORY_MODE.md): Memory mode, eviction, and moving a workload from Redis
- [`REST_API.md`](REST_API.md): the REST command and transaction endpoints, settings, and RESP index
  mapping
- [`VERSIONING.md`](VERSIONING.md): object versioning, and what it means for RESP writes and deletes
- [`S3_API.md`](S3_API.md) · [`WEBSOCKETS_API.md`](WEBSOCKETS_API.md) · [`MCP_API.md`](MCP_API.md)
