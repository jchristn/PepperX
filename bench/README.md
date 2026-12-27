# bench/

Benchmark scripts. Results, with the commit, images, and host they ran on, go to `results/`.

| Script | What it measures |
|---|---|
| `run.sh` | `docs/REDIS_PERFORMANCE_COMPARISON.md`: PepperX against Redis on the `pepperx-bench` stack (`compose.yaml`) |
| `memtier.sh` | The same comparison with `memtier_benchmark` as an independent client |
| `warden.sh` | `archive/WARDEN_PLAN.md` W19: what Warden costs, on the running Warden stack (`docker/compose.warden.yaml`) |
| `s3.sh` | `S3_IMPROVEMENTS_PLAN.md` S27: the S3 endpoint before and after the S3 plan, direct to a node and through Warden |
| `scripts.sh` | `archive/EVAL_SUPPORT_PLAN.md` E13: Lua scripts against Redis, and what scripting costs everybody else. One command for the whole pass |
| `files.sh` | `archive/FILE_PROTOCOLS_PLAN.md` FP17: NFS and SMB on a node and through Warden, against S3 and a Linux knfsd, and what they cost everybody else. One command per arm |

## Warden (W19)

`warden.sh` runs `Test.Performance --mode warden` in a container on the Warden stack's network and sends the same
workloads to four arms:

| Arm | Path | Authentication |
|---|---|---|
| `direct` | one PepperX node | none |
| `switchboard` | a vanilla Switchboard configured as `docker/compose.yaml`'s, in front of both nodes | none |
| `warden` | one Warden replica, reached without the edge (RESP with a PROXY v2 header, as the edge sends) | tenant `acme`'s seed credential |
| `edge` | the whole stack: the edge, both replicas, both nodes | the same credential |

Workloads, each closed loop with 16 workers unless noted: `rest-get-1k` and `rest-put-1k` (1 KiB objects over
1,000 keys), `s3-get-1k`, `resp-get` (100-byte values, one command per round trip), `resp-pipeline-16`,
`resp-connect-auth` (8 workers: connect, PROXY v2 or nothing, `AUTH`, `PING`, close), and `s3-large` (one
256 MiB `PutObject` and `GetObject`, twice). Each workload runs on every arm before the next starts, the arm order
rotates every run, and the median run by throughput is reported.

The Warden arms read tenant `acme`'s seed credential from `docker/warden/seed/credentials.local.json`, so seed the
stack first:

```bash
docker/factory/reset.sh --warden
bench/warden.sh                                        # 16 workers, 5 s warmup, 15 s measured, 3 runs
bench/warden.sh -- --workload resp-get,resp-pipeline-16 --runs 5
```

### Hypotheses (written before round 0)

From W19.1, with Switchboard's measured hook costs (`~/Code/Switchboard/benchmarks/RESULTS.md`, E12) as the floor:

1. REST small-object p50 through Warden is within 1 ms of the vanilla Switchboard arm.
2. S3 large-object throughput through Warden is within 10 percent of the vanilla Switchboard arm. (W19.1 says
   1 GiB; the Docker VM this runs on has 7.7 GiB, so the object is 256 MiB.)
3. RESP pipelined throughput through Warden is at least 70 percent of the vanilla Switchboard arm.
4. The authorization cache hit rate is above 99 percent at steady state (read from Warden's
   `warden_cache_events_total` after the run).

Inbound PROXY v2 alone costs about 1 percent of round-trip throughput in Switchboard's measurements, so the
`warden` arm's PROXY header is not expected to matter. The `edge` arm adds a second proxy hop and is expected to
cost about what the `switchboard` arm costs over `direct`.

### Results

Round 1 (2026-12-10, commit `0b7f9c3`): `results/warden-0b7f9c3+dirty-20261210T033322Z.json`. The `+dirty` is
this script and the compose `bench` profile, not yet committed when it ran; `src/` matched the commit. The summary,
the hypotheses scored, and where the REST time goes are in
[docs/WARDEN.md](../docs/WARDEN.md#performance): RESP and large S3 objects meet their hypotheses, the
authorization cache hits more than 99.9 percent, and REST and small S3 requests miss theirs by about 12 ms of
key authentication per request.

## S3 (S27)

`s3.sh` measures what the S3 plan changed on the S3 endpoint. It builds the node and Warden twice, from the working
tree (`after`) and from a baseline commit (`before`, default `4f7d1814`, the last commit before any S3 plan item),
runs every process natively on `127.0.0.1` (nodes in Durable mode on a private PostgreSQL 17 container, Warden on
SQLite with its defaults), provisions a Warden tenant credential, runs `Test.Performance --mode s3`, and stops only the
processes it started (their PIDs are kept in a private `mktemp -d` directory; nothing is killed by name).

```bash
bench/s3.sh                                               # the round recorded below: 1 GiB, 3 runs, 1 small-object worker
bench/s3.sh --groups chunksig --large-mib 256 --runs 1    # a quick look at one group
```

Every request is a raw Signature Version 4 request (`UNSIGNED-PAYLOAD`, or a pre-signed `aws-chunked` body), and
every checksum is computed before the clock starts, so the client does the same small amount of work on every arm and
the differences are the server's. Large-object workloads time one operation per run; small-object workloads are
closed loops. Each workload runs on every arm of its group before the next starts, the arm order rotates every run,
and the median run by throughput is reported. While a large operation runs the harness samples the working set of
each watched process (the node, and Warden on the Warden arms) every 10 ms and reports the peak minus the value just
before the operation.

| Group | Arms | Workloads |
|---|---|---|
| `core` | `after-direct`, `before-direct`, `after-warden`, `before-warden` (each Warden in front of its own node) | `get-large`, `put-large` with no checksum header and with each of the five algorithms in a header, the four small-object workloads, `multipart` and `multipart-crc32` |
| `checksum` | `after-direct` and `after-nochecksum` (`S3.DefaultChecksumAlgorithm` `None`) | `put-large`, `put-small-new` |
| `chunksig` | authenticated nodes: `after-auth` (`S3.VerifyChunkSignatures` `true`), `after-auth-noverify`, `before-auth` | `put-large`, `put-large-chunksig` (64 KiB signed chunks) |

| Workload | What it does |
|---|---|
| `get-large` | `GetObject` of the whole large object, read and discarded in 1 MiB buffers |
| `put-large` | `PutObject` of the large object with no checksum header (an `after` node computes CRC64NVME, D6) |
| `put-large-<algorithm>` | The same with `x-amz-checksum-<algorithm>` set to the right value (the node verifies it instead) |
| `put-large-chunksig` | The same body as `STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, signed before the clock starts |
| `put-small-new`, `put-small-new-ifnonematch` | 1 KiB `PutObject` to a new key, without and with `If-None-Match: *` |
| `put-small-overwrite`, `put-small-overwrite-ifmatch` | 1 KiB `PutObject` over the worker's own key, without and with `If-Match` on the last ETag (a compare-and-swap loop) |
| `multipart`, `multipart-crc32` | 256 MiB in 16 MiB parts: create, upload the parts in order, complete; the second with CRC32 part checksums and a composite object checksum. `CompleteMs` is the complete call alone. |

A `before` node ignores checksum and conditional headers it does not know, so on the `before` arms those workloads
measure the same work as their plain versions.

### Hypotheses (from S27.1, fixed in the plan before any measurement)

1. `GetObject` of a 1 GiB object: the node's peak memory drops by at least 1 GiB from `before` to `after`, and
   throughput does not fall.
2. CRC64NVME by default (D6) costs under 5 percent of 1 GiB `PutObject` throughput (`after-direct` against
   `after-nochecksum`).
3. A SHA256 checksum costs under 15 percent (`put-large-sha256` on `after-direct` against `put-large` on
   `before-direct`, which computes no checksum).
4. Chunk-signature verification costs under 10 percent (`put-large-chunksig` on `after-auth` against
   `after-auth-noverify`).
5. A conditional `PutObject` adds under 1 ms p50 on small objects (`put-small-new-ifnonematch` against
   `put-small-new`, `put-small-overwrite-ifmatch` against `put-small-overwrite`).

### Results

Round 1 (2026-12-12, commit `497508e1`, baseline `4f7d1814`): `results/s3-497508e1-core-20261213T020931Z.json`,
`results/s3-497508e1-checksum-20261213T020931Z.json`, `results/s3-497508e1-chunksig-20261213T020931Z.json`.
Apple M5 Max, 18 CPUs, 128 GiB, macOS 26.6, .NET 10.0.14 (SDK 10.0.403); every process native on `127.0.0.1`;
nodes in Durable mode with Disk extents on the internal SSD and PostgreSQL 17 in Docker Desktop; 1 GiB objects,
256 MiB multipart uploads in 16 MiB parts, one small-object worker with 2 s of warmup and 8 s measured, three runs,
the median run by throughput. The whole round took 15 minutes, with no errors. Most large-object rows varied by under
10 percent between runs, with an occasional slow run (about one in ten, which the median discards), and the
small-object p50s by 1 to 3 ms, so single-digit differences on those rows are noise. Every run of each row is in
`AllRuns`.

| Hypothesis | Measured | Result |
|---|---|---|
| 1. 1 GiB `GetObject`: peak memory down by at least 1 GiB, throughput not lower | Node peak +2,043 MiB before, +3 MiB after. Direct 2,726 to 3,698 MiB/s; through Warden 2,197 to 3,479 MiB/s | Met |
| 2. Default CRC64NVME under 5 percent of 1 GiB `PutObject` | 377 MiB/s with the default against 490 MiB/s with `None`: 23 percent (no run overlaps: 358 to 380 against 478 to 491) | Missed |
| 3. SHA256 under 15 percent | 423 MiB/s against 493 MiB/s on `before`: 14 percent | Met, narrowly |
| 4. Chunk-signature verification under 10 percent | 278 MiB/s verified against 321 MiB/s unverified: 13 percent (runs 269 to 293 against 321, 324, and one slow 244) | Missed |
| 5. Conditional `PutObject` under 1 ms p50 | `If-None-Match: *` 13.5 ms against 10.2 ms (+3.3); `If-Match` 14.2 ms against 9.6 ms (+4.6) | Missed |

Where the time goes. Every `PutObject` hashes MD5 (for the ETag) and SHA-256 on the request path, which holds a
`before` node to about 490 MiB/s; PepperX.Core's MD5 runs at 829 MiB/s and SHA-256 at 3,108 MiB/s on this machine.
The default CRC64NVME is a third hash on the same thread, and PepperX.Core's CRC64NVME (slicing-by-8 tables) runs at
1,969 MiB/s against 10,780 MiB/s for CRC32C and 27,917 MiB/s for CRC32 (`ClientHashingMiBPerSecond` in the core
file). Three hashes in series predict 392 MiB/s; the node did 377. A request that sends its own CRC32 or CRC32C is
verified at full speed (481 and 451 MiB/s, against 496 and 444 on `before`), because the node then computes that
algorithm instead of the default. The same cost shows on multipart uploads with no checksum: completing 256 MiB took
668 ms against 548 ms before (the default checksum is computed at completion), while a CRC32 upload completed in
548 ms against 534 ms.

On the conditional writes, a 1 KiB Durable `PutObject` costs about 9 to 10 ms on this host, most of it the commit, and
the condition adds a read of the current row and its evaluation before the write; `If-Match` also costs more than
`If-None-Match` on every run (14.2, 15.2, and 17.3 ms against 9.6 to 13.2 ms unconditional). Through Warden the
differences were +0.5 ms for `If-None-Match` and +5.0 ms for `If-Match`.

The chunk-signature arm also shows that the `aws-chunked` decoder itself got slower: unverified, the `after` node did
321 MiB/s against 364 MiB/s for `before`, which never verified.

Through Warden, large objects cost 3 to 6 percent on both builds (`put-large` 371 against 378 MiB/s after, 485 against
492 before; `get-large` 3,479 against 3,698 after), and Warden's own working set did not grow with the object
(at most +2 MiB). Each miss has a follow-up item in `S3_IMPROVEMENTS_PLAN.md` (S31). Not measured here: Memory mode,
a Linux host, more than one node behind Warden, and concurrency on the large-object workloads.

Round 2 (2026-12-12, after S31; commit `60f90c66`, baseline `4f7d1814`, the same host, configuration, and options
as round 1): `results/s3-60f90c66-core-20261213T030406Z.json`, `results/s3-60f90c66-checksum-20261213T030406Z.json`,
`results/s3-60f90c66-chunksig-20261213T030406Z.json`. A second core round with five runs,
`results/s3-60f90c66-cond-core-20261213T031836Z.json`, was meant to rerun only the small-object workloads (the
group's own `--workload` list took precedence over the one passed after `--`), so it repeats the whole core group;
it is used here for the conditional writes. Intermediate runs after S31.2 and S31.3 are
`results/s3-1db3a4f9-s31-2-*.json` and `results/s3-b95a7384-s31-3-chunksig-*.json`. While round 2 ran, other jobs
kept the host busy (load average 12 to 14), so absolute rates moved between groups by
up to 15 percent (`put-large` on `after-direct`: 595 MiB/s in the core group, 694 in the checksum group), and
small-object p50s moved by 1 to 3 ms between runs. The hypotheses compare arms of the same group, which run
interleaved.

| Hypothesis | Round 1 (`497508e1`) | Round 2 (`60f90c66`) | Result |
|---|---|---|---|
| 1. 1 GiB `GetObject` | +2,043 to +3 MiB; 2,726 to 3,698 MiB/s | +2,043 to +3 MiB; 2,408 to 3,315 MiB/s (five-run round: 2,726 to 4,015) | Met |
| 2. Default CRC64NVME under 5 percent | 377 against 490 MiB/s: 23 percent | 694 against 683 MiB/s with `None`: no measurable cost | Met |
| 3. SHA256 under 15 percent | 423 against 493 MiB/s: 14 percent | 579 against 483 MiB/s on `before`: 20 percent faster than `before` without a checksum | Met |
| 4. Chunk-signature verification under 10 percent | 278 against 321 MiB/s: 13 percent | 694 against 700 MiB/s unverified: 1 percent | Met |
| 4a. Unverified decoding back to the `before` rate | 321 against 364 MiB/s | 700 against 419 MiB/s | Met |
| 5. Conditional `PutObject` under 1 ms p50 | `If-None-Match: *` +3.3 ms, `If-Match` +4.6 ms | Three-run round: +1.4 ms and -0.5 ms. Five-run round: -1.4 ms and +2.3 ms. All eight runs pooled: +0.2 ms and +1.0 ms | Met for `If-None-Match: *`; `If-Match` at the limit, within this round's noise |

What changed (S31, in `S3_IMPROVEMENTS_PLAN.md`):

1. **CRC64NVME and CRC32C** now use System.IO.Hashing 11's parameter sets (`Crc64ParameterSet.Nvme`,
   `Crc32ParameterSet.Crc32C`), which fold the data with PMULL on ARM64 and PCLMULQDQ on x64: 30,308 MiB/s for
   CRC64NVME (1,969 in round 1) and 31,571 MiB/s for CRC32C (10,780) in `ClientHashingMiBPerSecond`.
2. **MD5 runs beside the rest.** MD5 is the slowest step per byte (754 to 832 MiB/s here). The Disk driver's copy now
   computes it on a pool thread while the request thread computes SHA-256, writes, and reads the next buffer, so an
   upload is bound by MD5 alone instead of MD5 plus SHA-256 plus the checksum in series. That is why every `after`
   upload row rose to between 580 and 700 MiB/s, why the SHA256 header no longer costs anything measurable (SHA-256
   now overlaps MD5), and why `CompleteMultipartUpload` of 256 MiB without a checksum fell from 668 ms to 377 ms
   (524 ms on `before`).
3. **The `aws-chunked` decoder** read every chunk header and CRLF one byte per read of the request body (about 95
   reads per 64 KiB chunk). It now parses them from a 512-byte read-ahead and reads chunk data straight into the
   caller's buffer. The chunk SHA-256 that verification adds also overlaps MD5 now.
4. **Conditional writes** made up to seven more PostgreSQL round trips than an unconditional write (about 0.6 ms each
   to PostgreSQL in Docker Desktop here, measured by timing each step of the write and reading PostgreSQL's statement
   log): the container was read twice, the current row was read with its labels, tags, user metadata, and parts
   (four round trips when the key exists, which is why `If-Match` cost more), and the check under the lock was a
   round trip of its own. There was no serializable transaction or retry. A conditional write now makes one round
   trip more than an unconditional one (the current row), and every overwrite one fewer than before (the key lock,
   the check, and the versioning state go in one batch). That last round trip, about 0.6 ms, is why `If-Match` sits
   near 1 ms: reading the container and the row in one query would remove it.

The D6 default (`Crc64Nvme`) and `S3.VerifyChunkSignatures` `true` are confirmed: neither has a measurable cost now.

`s3.sh` itself changed in round 2: on macOS it now works in the physical path of its `mktemp -d` directory. From the
`/var` link to `/private/var`, the `before` build's restore dropped its project reference to PepperX.Core, and that
build failed. It did not in round 1, and the cause was not traced further.

## Scripts (E13)

> **Do not run the full pass as part of normal work.** It takes hours, needs a machine that does nothing else, and says nothing
> about whether PepperX works. The suites do that (`RespScript*`, `DurableScript`, `WardenScript`). The maintainer dropped it as a
> condition of 0.4.0, so it has never run in full, and no document states script throughput. To look at one workload, use
> `--groups` or `bench/run.sh s1 -- --workload script-bullmq`.

`scripts.sh` measures every performance target of `archive/EVAL_SUPPORT_PLAN.md` in one unattended pass and writes
`results/scripts-<commit>-<stamp>.json` (every measurement, every comparison, the targets, the machine, the commits, and the
image digests) and a Markdown summary beside it.

```bash
bench/scripts.sh --plan       # what it would do, and how long that takes
bench/scripts.sh              # the full pass: about 4.5 hours on a quiet machine, up to 9 on a noisy one
bench/scripts.sh --smoke      # 10 to 20 minutes: proves that everything works; its numbers are void
bench/scripts.sh --groups durable-roundtrips
```

It always builds its images first: the node from a baseline commit (`before`, default `6725076a`, the last commit of `main`
without scripting), the node from `HEAD` (`after`; `--candidate worktree` takes uncommitted changes), and the load generator. It
starts only containers, volumes, and a network named `ppx-e13-<run>-*`, with published ports on free ports of `127.0.0.1`, and removes
them and its images at the end, also after an error or Ctrl-C. After a failure it writes what it has as
`scripts-<commit>-partial-<stamp>`. `kill -9` leaves the containers behind; their label is `pepperx.bench.run=<run>`. The base images and
Docker's build cache stay.

It does not start while the machine is busy: a load average above 0.25 per CPU, other containers above half a CPU, other programs above
two CPUs (macOS only), or another benchmark. Before each round it checks again, waits up to 5 minutes for quiet, and otherwise counts the
round as disturbed. With `--allow-busy`, with disturbed rounds, or with failed measurements, the report says at its top that its numbers are
not valid.

### Groups and arms

All nodes have the same cores and the same memory, and one is measured at a time. The load generator has cores of its own and
reaches every server over the same Docker network. Redis is 8.12.1, native to the host, without persistence, and is compared in
Memory mode only.

| Group | Arms | Answers |
|---|---|---|
| `memory-scripts` | `shared`, `exclusive` (`Resp.Scripting.SharedPathEnabled` `true` and `false`; `false` is the default), `redis` | Scripts against Redis on both paths; `EVAL` and `FCALL` against `EVALSHA`; what other clients notice |
| `durable-scripts` | `after` on PostgreSQL 17 | A script of N commands against `MULTI`; `EVAL` and `FCALL` against `EVALSHA`; what other clients notice |
| `durable-roundtrips` | `after`, with a counting proxy before PostgreSQL | Round trips and statements per call, and whether `EVALSHA` looks anything up |
| `memory-regression`, `durable-regression` | `before`, `before-again` (the same image), `after` (scripting on, never used), `after-off` (`Resp.Scripting.Enabled` `false`) | The 2% target for ordinary commands |

### Workloads

They are in `ScriptWorkloadCatalog`, part of `WorkloadCatalog`, so `bench/run.sh s1 -- --workload script-bullmq` runs them too. The
scripts are written for this benchmark (`BenchScripts`). Every reply is checked, and a measurement with an error or a failed check is left
out and listed.

| Workload | What it does | Path in Memory mode |
|---|---|---|
| `script-cad-evalsha`, `script-cad-eval`, `script-cad-fcall` | One lock cycle: `SET PX` and the compare-and-delete that releases it, in one write, on keys of the worker | Shared; `FCALL` always exclusive |
| `script-cad-mismatch` | Compare-and-delete with another holder's token: the script call alone | Shared |
| `script-token-bucket` | `HMGET`, arithmetic, `HSET`, `PEXPIRE` for one of 100,000 clients, some hot | Shared |
| `script-bullmq` | Add, take, and finish a job with three scripts over lists, hashes, streams, a sorted set, and a lock, 8 queues. At the end every job added must be finished | Exclusive (it builds keys, as BullMQ does) |
| `script-compute` | 20,000 iterations of arithmetic and table writes, no commands | Exclusive |
| `script-cmds-5`, `-20` and `multi-cmds-5`, `-20` | `INCR` on N keys of the worker, as one script and as one `MULTI` | Shared |
| `script-neighbor-idle`, `-shared`, `-exclusive`, `-other-db` | Latency of `SET` and `GET` at a fixed rate (1,000 calls/s, in Durable mode 200) while no script runs, while short scripts run on other keys, while long scripts run in the same database, and while they run in another one | |

`rest-put-1k` and `s3-put-1k` are new too, because writes over REST and S3 gained a gate entry in Memory mode.

### How the numbers are made

- **A round is one launch.** Servers start anew for each round, every workload runs on every arm, and the sample size is the number of
  rounds, not of requests: the E4 measurements varied by 20% between launches of the same build, which no length of one run shows.
- **Arms alternate.** Within a round the arms of one workload run directly after each other. Their order, and that of the
  workloads, changes with the round.
- **Comparisons are paired.** The ratio is taken within each round. The report gives the geometric mean of these ratios and its 95% interval
  (Student's t on the logarithms).
- **A target is met or missed only when the whole interval is on one side of the limit.** Otherwise, and with fewer
  than 5 rounds, the report says `not decided`.
- **The 2% target.** `after` is compared with the mean of `before` and `before-again`. After 12 rounds, a workload whose interval is still wider
  than +-1% gets more rounds, up to 30. Only the width decides that, never the ratio, so the rule does not favor a result. The column
  "Rounds for 1%" says how many rounds the scatter seen would need. `before-again` against `before` must be 100% within its interval;
  if it is not, do not trust the others. With 14 workloads judged at 95%, one false miss or so in 20 passes is normal for each pair, so
  repeat a single narrow miss before you act on it.
- **CPU per operation** is compared as well. It scatters less than throughput.
- **"No measurable change" for neighbors** is defined as an interval that ends below 105% of the latency without scripts, for p50 and p99.
- **Round trips** are counted by `Test.Performance --mode pg-proxy`, which forwards the PostgreSQL protocol and counts each time the node
  sends something after PostgreSQL has answered. The calls run one after the other, and the traffic of the idle node is subtracted, so the
  counts hold on a busy machine too. The latencies there include the proxy.

### Limits

- The long neighbor scripts also use a core. `-other-db` against `-idle` shows that and any waiting together.
- The default ordinary workloads are nine in Memory and five in Durable mode, not all of the catalog. `--regression-workloads` takes others.
- The target for scripts through Warden is a count of replies. Warden's test suites check it, not this benchmark.
- One machine runs the servers and the load generator (see section 4.3 of `docs/REDIS_PERFORMANCE_COMPARISON.md`). The ratios are for that setup.

### Results

None yet. The pass needs a quiet machine.

## Files (FP17)

`files.sh` measures NFS and SMB. Each arm is one command and answers its own hypotheses, which are fixed in
`archive/FILE_PROTOCOLS_PLAN.md` (Performance targets).

```bash
bench/files.sh sequential            # the full measurement, on a quiet machine
bench/files.sh sequential --smoke    # minutes: proves that the arm works end to end; its numbers are void
```

It needs Docker and nothing else on the host. Every pass rebuilds its images with `docker buildx --load`, starts a compose project of
its own (`px-fp17-<run>`, no published ports), and removes both at the end, also after Ctrl-C. Nothing is pushed. Results
go to `results/files-<commit>-<arm>-<time>.json`; those of smoke runs are not kept in git.

### Arms

| Arm | What it does | Answers | Wrong if |
|---|---|---|---|
| `sequential` | Writes and reads one object of 1 GiB over S3, NFSv4.1, and encrypted SMB 3.1.1, on the node and through Warden, and on knfsd | H-F1, H-F2, H-F6 | NFS writes below 70% of S3 `PutObject`; NFS reads below 80% of `GetObject`; SMB reads below 60% of NFS |
| `random` | `fio`: 4 KiB writes at random places in a file of 256 MiB for 60 s, with an fsync after each MiB (UNSTABLE writes and one COMMIT). Then the same with every write synchronous | H-F3 | fewer than 2,000 writes a second for one client |
| `git` | `git clone` of a generated repository of 50,000 files, then a cold `git status` | H-F4 | it takes 3 times as long as on knfsd, or longer |
| `rename` | Renames a folder with 100,000 descendants, and reads files at the new name over the same path and over S3 | H-F5 | the median is 50 ms or more |
| `metadata` | getattr, open, create, setattr, lock, readdir, rename, unlink, and 4 KiB reads and writes, one at a time | H-F7 | the median of an operation through Warden is twice that of the node, or more |
| `telemetry` | The operations of `metadata` over NFS and SMB in Durable mode, on `c6105b54` (before FP14.2) and `f771c1c2` (after it) | FP14.4 | no limit was set: the report gives the ratio, next to the ratio of the old build to itself |
| `regression` | Whole objects of 1 KiB and 16 MiB over S3 and REST, 1 KiB over WebSockets and MCP, 1 KiB and 1 MiB over RESP, metadata search, and `FT.SEARCH`, on 0.6.0 and on the working tree, in Durable and Memory mode | H-F0, and search of FP1.9 | throughput below 95%, or p50 or p99 at 105% or more, of 0.6.0 |

H-F8 (latency by the depth of a key) and H-F9 (`ListObjectsV2` over a million keys) have no arm here.

The first five run on a cluster: two controllers on one PostgreSQL, three storage nodes with three copies, Warden in front of
the controller that is also measured directly, and knfsd exporting ext4 with `sync`. The last two start fresh servers for every round, each
build on a database of its own.

### How the numbers are made

- **Builds and paths alternate.** Within a round all paths or builds run one after the other, and the order changes with the round.
- **Comparisons are paired by round**: the ratio is taken within each round, and the report gives the geometric mean with its 95% interval.
  A hypothesis is met or missed only when the whole interval is on one side of the limit, after at least 3 rounds. Otherwise the report says
  `not decided`: repeat with more `--rounds`.
- **Writes of 16 MiB in Durable mode** (`durable-large`) have a stack of their own and are measured for 4 s, because they put about a gigabyte a second on the
  disk. Before every measurement of `regression` the disk is synced; otherwise the next workload would pay for those writes.
- **`before-again`** is a second copy of the old build. Its ratio to `before` shows the noise. If that is not 100% within its
  interval, do not trust the other ratios. `regression` judges dozens of figures at 95%, so repeat a single narrow miss before
  acting on it.
- **A quiet machine.** The limits are those of `scripts.sh`, and Docker must have 6 GiB of free memory (a smoke run 4), so stop other stacks first. No option
  goes past the memory check: when Docker runs out, the kernel kills processes in any container. A busy machine is refused with exit code 3. `--allow-busy` goes on, and
  the results then say that they are not valid. Before each round the script waits up to 5 minutes for quiet. The load is recorded
  before and after each round. A round that began or ended busy makes the verdicts `void`.

### What shows that the protocol was measured

- One path is mounted at a time, and the only server connected must be the one named. (The Linux client would otherwise send all NFSv4.1
  mounts of a server through one session.)
- The client is unmounted and mounted again before every timed read, so its page cache is gone. Every path reads once without a clock
  first, so the caches of the servers are equally warm: these are warm reads of the server.
- The network counters of the client's container must show at least the bytes, or the calls, that the work needs. NFS calls are also counted
  by the kernel (`/proc/self/mountstats`): a round without one COMMIT for each MiB, or with fewer `OPEN` than files opened, is refused.
- Where a server lets the client answer alone (a lock under a delegation or a lease), the operation is noted as not measured. It gets no latency.
- SMB mounts must say `vers=3.1.1` and `seal`. Every MiB read is checked for its number, clones for all their files, and every reply of
  `regression` for its content.
- `telemetry` checks at the collector that metrics and spans arrived.

### Durations

Estimates, scaled up from smoke runs on a busy machine; no full run has been made. A smoke run takes 1 to 6 minutes after the images are
built, `regression` 8 to 12.

| Arm | Rounds | Full run, about |
|---|---|---|
| `sequential` | 5 | 40 minutes |
| `random` | 5 | 70 minutes |
| `git` | 3 | 5 to 6 hours, nearly all of it on `nfs-node` |
| `rename` | 5 | 25 minutes |
| `metadata` | 5 | 1.5 to 2 hours |
| `telemetry` | 10 | 2 to 4.5 hours |
| `regression` | 8 | 4 hours |

### Limits

- **NFS over TLS goes through a relay.** The kernel of Docker Desktop has no TLS for sockets (`CONFIG_TLS`), so `xprtsec` does not work. Warden
  takes NFS clients by certificate only, so `tests/files/warden-nfs/tls_relay.py` does the TLS in the client's container. H-F7 therefore compares
  Warden with `nfs-node-tls`, the node through the same relay. The ratio is Warden's cost plus an equal part on both sides, which
  brings it closer to 1 than it would be without the relay; compare `nfs-node` with `nfs-node-tls` to see how much. Throughput of `nfs-warden` is
  limited by the relay and is not a result.
- **One machine.** Client, servers, PostgreSQL, and knfsd share one VM, its kernel, its memory, and its disk. Containers
  have CPUs of their own when Docker has 16 or more, but knfsd's threads are the kernel's and run on any. There is no real network, which
  favors the protocol with more round trips.
- **Linux clients only.** Windows and macOS clients cache and batch differently.
- **H-F7 is a ratio.** A slow node makes Warden look good, so read it with the latencies of both, and with knfsd's.
- **MCP** runs at 80 calls a second, because a node refuses more than 100. Its latency is compared, not its throughput.
- `metadata`, `rename`, and `telemetry` turn the client's attribute cache off. Real clients keep it and send fewer calls.

### Results

None yet. The passes need a quiet machine (FP17.2).
