# pynfs

[pynfs](https://github.com/kofemann/pynfs) is the conformance suite for NFSv4 servers. This directory runs it with
NFSv4.0, 4.1, and 4.2 against a PepperX node, in Durable or Memory mode, and compares what failed with the lists here. The commit
is pinned in the `Dockerfile` (`cd4701827a8261fedbfb4c6e39029fb9671321a6`, the one OpenNFS uses).

For NFSv4.2 the 4.1 suite runs again with minor version 2, which adds its tests of ALLOCATE and extended attributes.

| File | What it is |
|---|---|
| `Dockerfile` | Debian bookworm-slim with pynfs at the pinned commit |
| `run-inside.sh` | Container entry point: creates a PepperX container and an export, runs a suite, compares, and removes them |
| `compare.py` | Compares `results.json` with the list and writes `summary.txt` |
| `nfs40-expected-failures.txt`, `nfs41-...`, `nfs42-...` | Every expected failure: test, mode, and reason |
| `run.sh`, `run.bat` | Build the image and run it |

## How to run

```bash
tests/files/run.sh pynfs --mode Durable
```

```bat
tests\files\run.bat pynfs --mode Durable
```

That starts a node, runs all three, and removes the node. To run against a node of your own, with `Nfs.Enabled` and REST
without credentials:

```bash
tests/files/pynfs/run.sh --network my-net --host my-pepperx --mode Durable --minors 1 --codes "RNM21 lock"
```

`--codes` takes test codes and flags. A 4.1 or 4.2 run takes about 10 minutes, a 4.0 run about 65: its lease tests wait for the v4.0
lease, which is 300 seconds. `COMP6` of the 4.0 suite is left out: it sends ever longer COMPOUNDs until the
server answers `NFS4ERR_RESOURCE`, which OpenNFS never does, so it would not end.

The results directory gets `nfs40/`, `nfs41/`, and `nfs42/`, each with:

- `summary.txt`: the counts, what failed or passed against the list, and the tests that did not run. A test does not run when
  its flag leaves it out of `all`, or when a test it depends on failed; `output.log` says which.
- `output.log`: what pynfs printed, with the reason of each failure.
- `results.json`: the results as pynfs writes them.

The exit status is 0 when exactly the listed tests failed, 1 when an unlisted one failed or a listed one passed.

## Results

Measured on 2026-12-26 against PepperX 0.7.0 development (OpenNFS.Server 0.4.0) in Durable mode, Docker Desktop on macOS. Memory mode
gave the same counts as Durable with 0.3.1 and was not run again.

| Suite | Passed | Failed as expected | Failed unexpectedly | Not run |
|---|---:|---:|---:|---:|
| NFSv4.0 | 410 | 9 | 0 | 270 |
| NFSv4.1 | 152 | 32 | 0 | 82 |
| NFSv4.2 | 152 | 46 | 0 | 68 |

Most tests that did not run need something the suite does not ask for by default: special files, delegations, pNFS layouts,
Kerberos, or a server restart in the middle of the run.
