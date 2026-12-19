# Simulated user testing: a job queue moves from Redis to PepperX, 2026-12-18

The user test of E15.4 in `archive/EVAL_SUPPORT_PLAN.md`. A developer moves a shop's order processing, written with
BullMQ, from Redis to PepperX, first to a node and then behind PepperX.Warden with a second tenant beside it, using the
documentation of 0.4.0: `docs/SCRIPTING.md`, `docs/WARDEN.md`, `docs/WARDEN_REST_API.md`, and `docs/RESP_API.md`.

## Summary

- **It works.** The application needed a new address, and behind Warden an access key and its secret in that address.
  Nothing in its code changed.
- **Nothing was lost or done twice** in any run that counts, including runs in which nodes or Warden were stopped.
- **Findings:** seven. Six are fixed, in code or in the documentation; one is open.

| ID | Severity | What | State |
|---|---|---|---|
| UT-01 | S2 | StackExchange.Redis could not run two scripts in one transaction through Warden | Fixed |
| UT-02 | S2 | Redisson misread the events of its map cache through Warden | Fixed |
| UT-03 | S2 | Durable mode: scripts that find other keys on each attempt could deadlock, and jobs failed for good | Fixed |
| UT-04 | S2 | The local setup of Warden in front of a node leaves `AUTH` without any answer | Documented |
| UT-05 | S3 | `AUTH` waits without limit for a node that does not answer | Open |
| UT-06 | S3 | After an outage that Warden answers with errors, `worker.close()` of BullMQ does not return | Documented |
| UT-07 | S4 | Access keys are refused without TLS, which the local setup did not say | Documented |

## Environment

- macOS (arm64), Node.js, BullMQ 6.7.15 and ioredis 5.11.1. Redis 8.12.1 in Docker as the starting point.
- `feature/v0.4.0` from source on 127.0.0.1 with ports of its own. The trial on nodes used the Docker stacks, Memory mode and
  two Durable nodes. The trial through Warden used one Memory node and SQLite.
- Short functional runs. No speed was measured.

## The application

Each order is a parent job with two children (bake, and a payment that fails twice for every fifth order), and a delayed
receipt with a rate limit of 20 per second. A repeated job sweeps the floor. Two worker processes take the jobs. Every start
and end is written to a file outside the queue, and a checker compares that file with the orders: jobs lost, jobs done
twice, payments with a wrong number of attempts, receipts sent too early, and the most receipts in one second.

## Journeys

| Journey | Result |
|---|---|
| Redis, Memory mode, and two Durable nodes; seven runs with one restart and two kills each (2026-12-16) | 4,200 jobs, none lost, none done twice. Two more runs were discarded because the trial disturbed them |
| Two tenants at once through Warden, with their own queues | 160 jobs each, none lost, none done twice, no event of the other tenant |
| Warden stopped and started in the middle of a run | 320 jobs, none lost, none done twice. The workers connected again by themselves, then did not close (UT-06) |
| A queue with 60 waiting, delayed, and prioritized jobs and a repeated job, copied from Redis through Warden with `DUMP` and `RESTORE` | All 60 done once; the repeated job went on |
| A new tenant without any container | `SET` and `queue.add` work at once; database 0 is created on first use |
| The client libraries of `tests/ScriptClientMatrix.sh` through Warden | redis-py 8 of 8, ioredis with BullMQ and node-redlock 10 of 10, StackExchange.Redis with DistributedLock 10 of 10, asynq 7 of 7, Sidekiq 6 of 6, Redisson 14 of 14, after the fixes of UT-01 and UT-02 |

## Findings

### UT-01: StackExchange.Redis could not run two scripts in one transaction

- **Severity:** S2 · **Surface:** RESP through Warden
- **Steps.** `CreateTransaction`, two `ScriptEvaluateAsync`, `ExecuteAsync`.
- **Expected.** Both results, as on Redis and on a node. **Actual.** `EXECABORT Transaction discarded because of previous errors.`
- **Cause.** A script can select another database, so the library sends `SELECT` with its own database number after each
  one. Warden refused every `SELECT` inside `MULTI`.
- **Decision.** Fixed: a `SELECT` of the current database is queued. Others are still refused. `WardenResp`, "Transactions".

### UT-02: Redisson misread the events of its map cache

- **Severity:** S2 · **Surface:** RESP through Warden, `INFO`
- **Steps.** `RMapCache.addListener` on one client, `put` on another.
- **Expected.** The event. **Actual.** None; the client logs `Unable to decode data`.
- **Cause.** Redisson reads the `os` line of `INFO` to learn how long numbers are in messages. Warden did not send one.
- **Decision.** Fixed: `os:PepperX.Warden`, which says nothing about the machine.

### UT-03: Deadlocks in Durable mode made jobs fail for good

- **Severity:** S2 · **Surface:** Scripts in Durable mode (2026-12-16)
- **Decision.** Fixed (`E5.3-OtherKeysEachTime`: 33 of 120 scripts failed before, 0 after).

### UT-04: No answer to `AUTH` in the local setup

- **Severity:** S2 · **Category:** Documentation · **Surface:** `WARDEN.md`, "Running Warden locally"
- **Steps.** Start a node from `docker/config/memory.json` and Warden in front of it, as described. Send `AUTH`.
- **Expected.** `+OK`. **Actual.** Nothing, for as long as the client waits, and nothing in either log. REST and S3 work.
- **Cause.** Warden sends a PROXY header by default, and a node does not expect one by default.
- **Decision.** Documented, with both ways out.

### UT-05: `AUTH` waits without limit for a node that does not answer

- **Severity:** S3 · **Surface:** RESP through Warden
- **What.** The reason why UT-04 is hard to find. Warden connects to the node, selects the container, and waits for the answer
  without a limit and without a log line. The client's own timeout ends it.
- **Decision.** Open. A limit there needs care, because the same wait protects the state of the connection. Older than 0.4.0.

### UT-06: `worker.close()` does not return after an outage with error answers

- **Severity:** S3 · **Surface:** BullMQ 6.7.15
- **What.** For about two seconds after its start, Warden answers `ERR no PepperX node is available; try again later`. A worker
  that connects in that time goes on working afterwards, but its `close()` waits for good. When the connection is only refused,
  `close()` returns.
- **Oracle.** Redis 8.12.1 behind a proxy that gives the same error for three seconds: the same. So it is the client's doing.
- **Decision.** Documented in `SCRIPTING.md`: end the process after a time limit.

### UT-07: Access keys without TLS

- **Severity:** S4 · **Category:** Documentation
- **What.** Warden refuses access keys without TLS by default, with a clear message. The local setup did not mention the setting.
- **Decision.** Documented.

## Not covered

- BullMQ's own test suite through Warden, Warden in front of two Durable nodes with this application, TLS, and Warden's other databases.
- Speed, on purpose.
