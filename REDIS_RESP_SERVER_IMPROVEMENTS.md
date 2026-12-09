# RedisRespServer Improvements

A running log of changes RedisRespServer (`~/Code/RedisRespServer`, NuGet `RedisRespServer`) needs, found while
benchmarking PepperX against Redis on the `feature/redis-performance` branch (see
`REDIS_PERFORMANCE_COMPARISON.md`). Each item records the problem, the evidence, and how PepperX solved it in-repo,
so the fix can be moved upstream and PepperX can go back to the package.

## Status

| | |
|---|---|
| Package version in PepperX | 0.3.0 |
| Still used by PepperX | Only `RedisResp.ProxyProtocolReader.ReadAsync` (PROXY v2 header) |
| Replaced in PepperX by | `src/PepperX.Server/Api/Resp/RespRequestParser.cs`, `RespConnectionListener.cs`, `RespConnection.cs`, `RespParseStatusEnum.cs` |
| Tests to port | `src/Test.Shared/Suites/RespWireSuite.cs` (9 cases) |
| Upstream work started | No |

## Evidence

The fair S1 benchmark (4 cores each, Redis 8.12.1, both in containers on one Docker network):

| Workload | PepperX on RedisRespServer 0.3.0 | PepperX on the in-repo listener | Redis |
|---|---:|---:|---:|
| `set-large` (64 KiB SET) | 584 ops/s (0.007x) | 98.6k ops/s (1.18x) | 84k ops/s |
| `pipeline-16` | 211k ops/s (0.09x) | 1.75M ops/s (0.73x) | 2.39M ops/s |
| `get-set-small` | 145k ops/s (0.61x) | 316k ops/s (1.28x) | 247k ops/s |
| `incr-hot-key` | 191k ops/s (0.72x) | 277k ops/s (1.05x) | 265k ops/s |

A full survey on 0.3.0 also stalled loading 200-command `HSET` pipelines.

## Items

### 1. Parse bytes incrementally; do not decode the buffer to a string (critical)

- **Problem:** each received byte is copied into a `List<byte>`. After every read the whole buffer is decoded to
  Latin-1 and parsed with `Substring`. Cost grows quadratically with value size and pipeline depth.
- **Fix:** a parser over `ReadOnlySpan<byte>` that returns `Complete`, `Incomplete`, or `Error`, the bytes consumed,
  and a lower bound on the bytes still needed. With that bound, a large bulk string grows the buffer once instead of
  being re-parsed on every read. Limits: 1M arguments, 512 MiB per bulk, 64 KiB per inline line.
- **PepperX reference:** `RespRequestParser.TryParse(ReadOnlySpan<byte>, out List<byte[]> args, out int consumed, out long needed, out string? error)`.

### 2. Deliver arguments as bytes (high)

- **Problem:** arguments become strings and are re-encoded to `byte[]` by the host. That is an extra copy and
  allocation per argument, and a Latin-1 round trip for binary values.
- **Fix:** hand the host `List<byte[]>`, or `ReadOnlyMemory<byte>` slices over the pooled buffer for a zero-copy
  variant whose lifetime ends at the batch callback.

### 3. A batch-end callback (high)

- **Problem:** one callback per request means the host writes one reply per request, so pipelines pay a socket
  write per command.
- **Fix:** after the per-request callback (`Request(conn, args, size)`) has run for every complete request from one
  read, raise `RequestsParsed(conn)`. The host then runs the batch and flushes all replies in one write. PepperX runs
  the batch inline on the read loop (`RespCommandQueue`); a command that has to wait continues asynchronously.

### 4. Protocol errors handled like Redis (medium)

- **Problem:** malformed input is not answered the way Redis answers it.
- **Fix:**
  - Use Redis's wording: `Protocol error: invalid multibulk length`, `Protocol error: expected '$', got 'x'`, `Protocol error: invalid bulk length`.
  - Treat `*0` or a negative count as an empty request, not an error.
  - Send replies to the requests parsed before the error first, then the error, then close the connection.
  - Raise `ProtocolError(conn, message)` and let the host write the reply, so its order with queued replies holds.

### 5. Inline commands (medium)

- **Problem:** inline commands (`PING\r\n` typed into telnet or `nc`, used by some health checks) are not supported.
- **Fix:** parse a line that does not start with `*` using Redis's `sdssplitargs` quoting (double quotes with escapes
  including `\xHH`, single quotes, and an error for unbalanced quotes).

### 6. Buffer and socket handling (medium)

- **Fix:**
  - Rent a pooled receive buffer that grows to the parser's `needed` bound.
  - Move unconsumed bytes to the front instead of reallocating.
  - Return buffers over 64 KiB to the pool when the connection goes idle.
  - Set `TCP_NODELAY` on every accepted socket.
  - Make the listen backlog configurable (PepperX uses 512).

### 7. A write path for large replies (medium)

- **Problem:** a large reply is copied into the reply buffer before it is sent.
- **Fix:** let the host send a span directly after its buffered replies. PepperX sends bulk replies of 64 KiB and
  over straight from the stored bytes. Measured with 256 KiB values: 0.35x to 0.42x of Redis. With 1 MiB values:
  0.65x to 0.78x. At 16 KiB the extra write cost more than the copy, so the threshold is 64 KiB. If the connection
  has switched to queued output, copy the payload rather than queue a reference, because in-place writes such as
  `SETRANGE` or `APPEND` can change the stored bytes before the send.

### 8. Connection API (low)

- **Fix:** expose a connection object with:
  - `Guid`, `TcpClient`, `RemoteEndPoint`, and `LocalEndPoint` (taken from the PROXY header when present)
  - a `Closed` task
  - `Find(guid)`, plus a `Disconnect(guid)` that raises `Disconnected` exactly once

### 9. Keep (no change)

- PROXY protocol v2 support (`ProxyProtocolReader`).
- The meter and activity source, with stable names, so hosts can subscribe. PepperX now reports RESP telemetry under
  its own source.

## Log

| Date | Entry |
|---|---|
| 2026-12-08 | Fair S1 benchmark showed RedisRespServer 0.3.0 parsing as the bottleneck for large values and pipelines. PepperX replaced it with an in-repo parser and listener (items 1 to 6, 8). |
| 2026-12-08 | Replies run inline on the read loop with one flush per read (item 3). |
| 2026-12-08 | Large bulk replies are sent directly from the stored bytes from 64 KiB, after an A/B run (item 7). |
