# Linux kernel NFS client checks

This directory mounts a PepperX node's NFS exports with the Linux kernel client, inside a privileged container. It
checks NFS v3, v4.0, v4.1, and v4.2, then runs [pjdfstest](https://github.com/pjd/pjdfstest) over a real mount. The
pjdfstest sources are the ones `../pjdfstest` pins, at commit `85a8aea9e685999ef0540392fd80535f873d7ff7`, built as
the real helper binary. For the same suite run through the REST shim, see `../pjdfstest`.

| File | What it is |
|---|---|
| `Dockerfile` | Debian bookworm-slim with nfs-common, rpcbind, the pjdfstest build, and a checksum-verified Lua 5.4.6 tarball. The build context is `tests/files` |
| `run-inside.sh` | Container entry point. It creates a PepperX container and an export over REST, then runs the checks below |
| `hold_release.py` | An administrator releases the lock or open file of the client: nothing is held any more, and what the program sees |
| `cross_protocol.py` | NFS and S3 against each other: writes on one side, read back on the other |
| `run.sh`, `run.bat` | Build the image and run it (`docker run --rm --privileged`) |

For each version, `run-inside.sh` checks:

- Mount.
- Write and read.
- Rename.
- Symbolic link.
- Hard link.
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

Then:

- `fio` on each version: 128 MiB written in order in 1 MiB blocks, and 2 MiB in 4 KiB blocks at random, both with direct I/O,
  a final fsync, and a crc32c check of what is read back. The rates go to `fio.txt`; they say how this machine did, and are not
  judged.
- On the v4.2 mount: untar Lua and build it with `make`; clone zlib 1.3.1 with git from a repository in the image, `git fsck`
  it, build it, run its tests, and check out an older release.

Last, it runs pjdfstest over the v4.2 mount as root, with `prove`.

## How to run

`tests/files/run.sh linux-nfs` starts a node for each mode, runs the checks, and removes the node. For a node of your own:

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
- `--skip-build` skips the builds and the git clone, `--fio-mib 0` skips fio.
- `--keep` leaves the PepperX container and the export. Otherwise the run removes them.
- `--dirs`, `--jobs`, and `--timeout` work as in `../pjdfstest`.
- `--tls-ca FILE` mounts over RPC-with-TLS (see "Over TLS").

A full run takes about 5 minutes a mode. The results directory gets:

- `checks.txt`: one PASS, FAIL, or SKIP line per check; a SKIP says why.
- `fio.txt`: rates.
- `summary.txt`: the pjdfstest table.
- `results.tsv` and `failures.tsv`.
- `tap/`.

The exit code is 0 when every check passed. pjdfstest failures do not change it.

### Over TLS

With `--tls-ca`, the export has `RequireTls` and the mounts go through `../warden-nfs/tls_relay.py`, which speaks TLS 1.3
to the node and verifies its certificate and name with the CA file. Docker Desktop's kernel has no in-kernel TLS for
NFS, so the relay stands in for `xprtsec=tls`. The run also checks that a cleartext mount is refused, and that a
certificate for another name is refused.

1. Make a CA, and a certificate whose subject alternative name is the node's host name.
2. Start the node with `PEPPERX_NFS_TLS_PEM_CERTIFICATE_FILE` and `PEPPERX_NFS_TLS_PEM_PRIVATE_KEY_FILE`.
3. Run `run.sh --network my-net --host my-pepperx --versions "4.0 4.1 4.2" --tls-ca ca.pem`.

NFSv3 over TLS is covered by the `NfsNode` suite (`T-NFS-18`): its lock manager would need a second rpcbind here.

## Results (FP16, 2026-12-25)

All 83 checks passed in Memory mode and all 83 in Durable mode, `fio`, git, and the builds included; none was skipped. Over TLS (`--tls-ca`, v4.0 to v4.2, without pjdfstest)
all 59 checks of FP7.7 passed in each mode; that was not run again. pjdfstest over the NFSv4.2 mount:

| Mode | Points passed | Pass rate |
|---|---|---|
| Memory | 4949 of 8743 | 56.6% |
| Durable | 4949 of 8743 | 56.6% |

`fio` on that machine, which ran other work at the same time: in Durable mode 9 to 75 MiB/s in order, and 26 to 74 synchronous
4 KiB random writes a second; in Memory mode 237 to 347 MiB/s and about 6000 a second.

The REST shim in `../pjdfstest` passes 89.5%, because REST can make special files. Most of the remaining failures come from a few causes:

- **Special files.** FIFOs, device nodes, and sockets are not supported, so mkfifo, mknod, and bind fail. Many test
  files loop over every file type, so later points in those files fail too.
- **Rename over special files.** In `rename/09` and `rename/10`, the points that rename over those types fail.
- **ACCESS.** OpenNFS 0.3.1 answers ACCESS by itself and grants every right, so the client allows opens that the
  mode bits refuse (`open/06`).
- **EPERM.** OpenNFS 0.3.1 has no way to answer NFS3ERR_PERM or NFS4ERR_PERM, so chown, chmod, and utimensat refused
  for lack of ownership return EACCES where POSIX wants EPERM (`chown/00`, `chown/07`, `chmod/07`, `utimensat/07`).
