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

`--codes` takes test codes and flags. A full 4.1 run takes about 10 minutes, a 4.0 run about an hour: its lease tests wait for the v4.0
lease, which is 300 seconds in OpenNFS 0.3.1. `COMP6` of the 4.0 suite is left out: it sends ever longer COMPOUNDs until the
server answers `NFS4ERR_RESOURCE`, which OpenNFS never does, so it would not end.

The results directory gets `nfs40/`, `nfs41/`, and `nfs42/`, each with:

- `summary.txt`: the counts, what failed or passed against the list, and the tests that did not run. A test does not run when
  its flag leaves it out of `all`, or when a test it depends on failed; `output.log` says which.
- `output.log`: what pynfs printed, with the reason of each failure.
- `results.json`: the results as pynfs writes them.

The exit status is 0 when exactly the listed tests failed, 1 when an unlisted one failed or a listed one passed.
