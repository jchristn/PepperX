# STATE: snapshots and clones (v0.6.0), paused 2026-12-20

Work implementing `SNAPSHOTS_AND_CLONES_PLAN.md` on branch `feature/v0.6.0` (off `main`). Paused on request. All
background agents are stopped. This file is everything needed to resume. Delete it when the work is finished.

## Where things are

- `feature/v0.6.0` head (before this file): `1f9e4ff6 Plan: SN12 done on branch`. Clean tree.
- Merged and tested on the branch: SN2–SN11, SN12 (node dashboard), SN13 (Warden), SN14 (telemetry), SN23
  (RESP/S3 compatibility docs), SN10 (search catalog in snapshots/clones), SN17.1 + SN22 docs (`docs/SNAPSHOTS.md`,
  `docs/ARCHITECTURE.md` section), the version bump to 0.6.0 everywhere, the mixed-version guard, the CHANGELOG
  `[0.6.0] - Unreleased` entry, the Memory-mode maintenance fix (T-MSN-07), the SN19 review document
  `design/snapshots/DX.md`.
- Dropped by the owner: SN1, SN15 (moved to `FILE_PROTOCOLS_PLAN.md`), SN16 (no benchmarks).
- Plan status lines for SN0, SN18, SN19, SN20, SN21 are stale or open; SN17 and SN22 are "In progress". Update them
  as the work below lands.

## Unmerged work on worktree branches (not on feature/v0.6.0)

### 1. DX fixes (SN19 follow-up): branch `worktree-agent-ad3d068fd4e65e8df`

Worktree: `.claude/worktrees/agent-ad3d068fd4e65e8df`. Four commits on top of `feature/v0.6.0` (it already merged
1f9e4ff6's ancestors, including the SN12 dashboard):

- `608b4496` Server DX fixes: DX-01 (keep rules refuse 0), 03 (clone Wait answers 409 `CloneFailed` with the record
  in Context; `CloneFailed` event), 06 (`Succeeded` on rollback/restore results), 07–11 (expired rows, a Failed
  snapshot gives up its name, `CaptureTimeout` 503 + Retry-After and `ClusterUpgradeRequired` 409, clearer
  not-found messages, restore must name `Keys`/`KeysBase64`/`Prefix` or `All`), 14 (`RetentionDays` 0 keeps until
  deleted), 15–17, 23, 26, 28, 31 (docs/OpenAPI/model text, HEAD errors carry no body, schedule PUT 201 on create,
  clone name checked before an implicit snapshot).
- `7416cd51` merge of feature/v0.6.0 (SN12 dashboard).
- `3d21d29a` Dashboard: restore of everything sends `All: true`; keysBase64 passthrough; `Succeeded` marks partial.
- `4905ea24` SDKs (C#, JS, Python) and docs: the six snapshot/clone event types, new error codes, clone wait helpers
  (`WaitForCloneAsync` / `waitForClone` / `wait_for_clone`), `Succeeded`, restore `All`; DX-02, 04, 06, 09, 11, 12,
  15, 22.

**Unknown:** which test suites the agent ran on these commits (it was stopped before reporting). Treat them as
untested. Not done yet by that agent: DX-13 (below), the CHANGELOG update, the plan's SN19 log, and the
Fixed/Deferred column in `design/snapshots/DX.md`.

Owner-side deferrals already decided (record them in the plan's SN19 log): DX-05 (async conventions differ from
backups; the wait helpers cover the need, changing conventions churns every SDK) and DX-12 rename (the structured-value
`Snapshots` stats section shipped in a release; docs say which is which instead).

### 2. DX-13 (WebSocket/MCP parity): branch `worktree-agent-a5c7d5b6d4c5b180e`

Worktree: `.claude/worktrees/agent-a5c7d5b6d4c5b180e`. One commit, `df39fd40 WIP DX-13 ...`, on top of `a660d400`
(older than feature/v0.6.0 head; it does NOT contain branch 1). Saved mid-work when stopped: **unfinished, never
built or tested.** It adds WebSocket ops and MCP tools for clone create/read, lineage, snapshot space, and schedule
list/read, Warden scope rows and routing (`OperationScopeMap`, `McpToolRouter`, `WebsocketOperations`,
`RestSnapshotRoutes`), a new `src/PepperX.Server/Api/RestHint.cs`, and test changes in SnapshotSuite, McpProtocolSuite,
ExternalClientSuite.Http, WardenAuthorization/Breach/Snapshot suites. It was writing `docs/MCP_API.md` when stopped.
It also touches `SnapshotRestoreRequest.cs`, which branch 1 changed too: expect a conflict.

### 3. SN18 UX design review: nothing to keep

Branch `worktree-agent-a2902964a040a8434` has no commits. Restart SN18 from scratch.

## Next steps, in order

1. Merge branch 1 into feature/v0.6.0 (`git merge worktree-agent-ad3d068fd4e65e8df`; it should fast-forward or
   merge cleanly). Build and run the affected suites (below). Fix failures.
2. Finish DX-13: merge or cherry-pick `df39fd40` on top, resolve conflicts (`SnapshotRestoreRequest.cs`), finish
   `docs/MCP_API.md`, build, run suites, make WardenCoverage pass. If this is too tangled, redo DX-13 from the brief:
   WS ops and MCP tools for clone create (snapshot and live), clone read, lineage, space, schedule list/read; Warden
   scope rows; Warden clone creation must go through tenant provisioning like the REST clone routes, or Warden refuses
   the new clone op/tool pointing to REST. Destructive ops stay REST-only unless backups expose the equivalent.
3. Add the CHANGELOG `[0.6.0]` lines for the DX changes (new error codes, events, WS/MCP ops, SDK wait helpers,
   restore needs a selector or `All`, keep rules refuse 0, RetentionDays 0). Fill the Fixed/Deferred column of
   `design/snapshots/DX.md`; update the plan's SN19 (sub-items ticked, Log lines, deferrals above).
4. SN18 UX design review of the as-built dashboard, by a **separate subagent that did not write the code**, writing
   `design/snapshots/UX.md` (task walk-through plus a findings table UX-NN / Severity / Area / Finding with
   file:line / Recommendation). Then fix its Blockers and Majors (dashboard tests below).
5. SN20 UX validation and SN21 DX validation, each by a separate subagent that did not write the code, against the
   implementation after steps 1–4.
6. SN17.2: docs prose naming the current release (see how commit `8a436d61` did it for 0.5.0: README,
   DOCKERHUB_README ×2, docker/README, dashboard/README, sdk/README, docs/*.md). SN17.3: a simulated user session
   following `docs/SNAPSHOTS.md`'s walk-through. Mark SN17, SN22 (SN22.6 is the DX reviewer's check), SN0, the rollout
   guard (implemented: mixed-version guard, commit 65174cb2) done in the plan.
7. Delete this file. Do not open a PR or merge to main unless the owner asks.

## Known open items (documented, not fixed)

- Durable clone/rollback/restore drop a structured value's metadata object (backup restore path limitation).
- Rebuild from storage restores snapshots, not schedules or clone records (lineage).
- Rollback runs key by key and does not hold writers back.
- Snapshot string reads ignore `Range` (`SnapshotRoutes` `OpenStringAsync`); snapshot object rows have no `IsLatest`.
- Search catalog read just before capture can miss a concurrent index change; `SKIPINITIALSCAN` dropped on replay;
  clone warnings only reach the node log (a clone-record field would need a schema change; owner not yet asked).
- Warden: a tenant purge leaves the node's snapshots; a container recreated under the same name. MySQL and SQL Server
  Warden migration v4 SQL has never been run.
- `CHANGELOG.md` on `main` contains every entry from 0.5.0 down twice (pre-existing; not touched).

## How to work here (owner's standing rules)

- Never run the full test suite; run only affected suites, agents included. No long benchmarks; rebuild Docker images
  before any benchmark pass. No release milestones, preview gates, or opt-in labels in plans.
- Run suites: `cd src && dotnet build Test.Automated/Test.Automated.csproj && dotnet run --project Test.Automated
  --no-build -- --suite A,B`. Memory variants append `Memory` (e.g. `MemorySnapshot` is its own suite;
  `AdminSurfaceMemory`). Postgres test DB on localhost:5433. zsh has no `timeout`.
- Affected suites for this work: Snapshot, MemorySnapshot, SnapshotEnumeration, CloneSearch, CloneSearchMemory,
  AdminSurface, AdminSurfaceMemory, Telemetry, McpProtocol, ExternalClient (if touched), DurableSchema (migrations),
  WardenCoverage, WardenSnapshot, WardenAuthorization, WardenBreach. SDKs: `dotnet test` under sdk/csharp tests,
  `npm test` in sdk/js, pytest in sdk/python. Dashboard: `cd dashboard && npm run lint && npx vitest run
  src/components/__tests__/snapshots.test.jsx src/components/__tests__/navigation.test.jsx`.
- One commit per finished item; messages end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Worktree agents may start at `main`: tell them to `git reset --hard feature/v0.6.0` first.
