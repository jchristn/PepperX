# Linux kernel NFS client checks

This directory mounts a PepperX node's NFS exports with the Linux kernel client, inside a privileged container. It
checks NFS v3, v4.0, v4.1, and v4.2, then runs [pjdfstest](https://github.com/pjd/pjdfstest) over a real mount. The
pjdfstest sources are the ones `../pjdfstest` pins, at commit `85a8aea9e685999ef0540392fd80535f873d7ff7`, built as
the real helper binary. For the same suite run through the REST shim, see `../pjdfstest`.

| File | What it is |
|---|---|
| `Dockerfile` | Debian bookworm-slim with nfs-common, rpcbind, the pjdfstest build, and a checksum-verified Lua 5.4.6 tarball. The build context is `tests/files` |
| `run-inside.sh` | Container entry point. It creates a PepperX container and an export over REST, then runs the checks below |
| `cross_protocol.py` | NFS and S3 against each other: writes on one side, read back on the other |
| `run.sh`, `run.bat` | Build the image and run it (`docker run --rm --privileged`) |

For each version, `run-inside.sh` checks:

- Mount.
- Write and read.
- Rename.
- Symbolic link.
- Hard link (refused in Memory mode).
- chmod.
- chown. NFSv3 only checks that the call is accepted (see "Known gaps" in [docs/NFS.md](../../../docs/NFS.md)).
- Truncate.
- An 8 MiB write.
- Folder listing.
- Lock conflicts. Two processes contend for an `fcntl` lock, which goes through NLM on v3 and through the server on v4.
- `rm -rf`.
- Six cross-protocol checks:
  - S3 reads an NFS write after fsync, and after close.
  - S3 reads an NFS overwrite.
  - NFS sees a new object created over S3, and a replaced one.
  - NFS no longer sees an object deleted over S3.

After the per-version checks, it untars Lua and builds it with `make` on the v4.2 mount. Last, it runs pjdfstest over
the v4.2 mount as root, with `prove`.

## How to run

1. Start a PepperX node with these settings:
   - `Nfs.Enabled` on, with the standard ports: NFS 2049, MOUNT 20048, NLM 32803, rpcbind 111.
   - REST without credentials.
   - S3 with `S3.AllowAnonymous`.

   The simplest setup is a node in a container on a Docker network. Binding port 111 on a host usually needs root.
2. Run the checks:

```bash
tests/files/linux-nfs/run.sh --network my-net --host my-pepperx --mode Durable --results /tmp/nfs-durable
```

```bat
tests\files\linux-nfs\run.bat --network my-net --host my-pepperx --mode Durable --results %TEMP%\nfs-durable
```

Options:

- `--versions "3 4.2"` limits the mounts.
- `--pjd-version none` skips pjdfstest.
- `--skip-build` skips the Lua build.
- `--dirs`, `--jobs`, and `--timeout` work as in `../pjdfstest`.

A full run takes about 6 minutes. The results directory gets:

- `checks.txt`: one PASS or FAIL line per check.
- `summary.txt`: the pjdfstest table.
- `results.tsv` and `failures.tsv`.
- `tap/`.

The exit code is 0 when every check passed. pjdfstest failures do not change it.

## Results (FP7, 2026-12-25)

All 73 checks passed in Memory mode and all 73 in Durable mode (Memory refuses the hard-link check, as expected).
pjdfstest over the NFSv4.2 mount:

| Mode | Points passed | Pass rate |
|---|---|---|
| Memory | 4897 of 8743 | 56.0% |
| Durable | 4949 of 8743 | 56.6% |

The REST shim in `../pjdfstest` passes about 54%. Most of the remaining failures come from a few causes:

- **Special files.** FIFOs, device nodes, and sockets are not supported, so mkfifo, mknod, and bind fail. Many test
  files loop over every file type, so later points in those files fail too.
- **Rename over special files.** In `rename/09` and `rename/10`, the points that rename over those types fail.
- **ACCESS.** OpenNFS 0.3.1 answers ACCESS by itself and grants every right, so the client allows opens that the
  mode bits refuse (`open/06`).
- **EPERM.** OpenNFS 0.3.1 has no way to answer NFS3ERR_PERM or NFS4ERR_PERM, so chown, chmod, and utimensat refused
  for lack of ownership return EACCES where POSIX wants EPERM (`chown/00`, `chown/07`, `chmod/07`, `utimensat/07`).
- **Hard links in Memory mode.** Memory mode refuses them (`link/*`).
