# bench/

Benchmark scripts. Results, with the commit, images, and host they ran on, go to `results/`.

| Script | What it measures |
|---|---|
| `run.sh` | `REDIS_PERFORMANCE_COMPARISON.md`: PepperX against Redis on the `pepperx-bench` stack (`compose.yaml`) |
| `memtier.sh` | The same comparison with `memtier_benchmark` as an independent client |
| `warden.sh` | `WARDEN_PLAN.md` W19: what Warden costs, on the running Warden stack (`docker/compose.warden.yaml`) |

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
