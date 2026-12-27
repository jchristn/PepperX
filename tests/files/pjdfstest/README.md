# pjdfstest against the node filesystem REST API

This directory runs the classic [pjdfstest](https://github.com/pjd/pjdfstest) POSIX filesystem suite (the C and sh
version, `tests/*/*.t`, pinned at commit `85a8aea9e685999ef0540392fd80535f873d7ff7`) against the PepperX node
filesystem API, `/v1.0/containers/{container}/fs`. No kernel mount is involved: a Python shim stands in for the
`pjdfstest` helper binary and turns each syscall into REST calls.

| File | What it is |
|---|---|
| `pjdfstest-shim.py` | The helper replacement (Python 3, standard library only). Installed as `/opt/pjdfstest/pjdfstest` in the image |
| `Dockerfile` | Debian bookworm-slim with perl, python3, openssl, the pjdfstest sources (checksum-verified), and the shim |
| `run-inside.sh` | Container entry point: creates a fresh PepperX container, runs the test files in parallel, writes TAP logs |
| `summarize.py` | Turns the TAP logs into `summary.txt`, `results.tsv` (per file), and `failures.tsv` (per failed point) |
| `run.sh`, `run.bat` | Build the image and run it (`docker run --rm`, so the container is removed when it exits) |
| `expected-failures.txt` | Every failing test point and every skipped file, with a one-line reason |

## How to run

`tests/files/run.sh pjdfstest` starts a node for each mode, runs the suite, and removes the node. For a node of your own:

1. Start a PepperX node with the REST API reachable from containers and no authentication (the default), in Memory
   or Durable mode. For example, from an empty working directory:
   `PEPPERX_MODE=Memory PEPPERX_REST_PORT=8000 dotnet PepperX.Server.dll`.
2. Run the suite:

```bash
tests/files/pjdfstest/run.sh --url http://host.docker.internal:8000 --label Memory --results /tmp/pjdfs-memory
```

```bat
tests\files\pjdfstest\run.bat --url http://host.docker.internal:8000 --label Memory --results %TEMP%\pjdfs-memory
```

Options: `--dirs "mkdir rename"` limits the directories, `--jobs N` runs N test files at once (default 4; 6 was used
for the numbers below), `--timeout S` bounds each file, `--image` and `--name` set the image tag and container name,
`--network NET` joins a Docker network, and `--special-as-file` makes regular files instead of special files, for an older node. A full run takes about 2.5 minutes. Each run creates
a new PepperX container named `pjdfs-<time>-<pid>` and leaves it in place for inspection.

The results directory gets `summary.txt` (the table below), `results.tsv`, `failures.tsv`, and `tap/<dir>_<file>.tap`.
Compare a run with `expected-failures.txt`: a new failure, or a listed one that now passes, is a change to explain.
For debugging one call, run the shim by hand with `PX_SHIM_LOG=/tmp/shim.log`, which records every REST request.

## How the shim works

* **Paths.** The tests run with their working directory in `/mnt/px` (a tmpfs, so pjdfstest's `conf` sees the type
  `TMPFS`) and use relative paths. `/mnt/px/a/b` is the key `a/b` in the run's container. The folder part of a path is
  resolved with `followSymlinks=true`; the last part is looked up without following, then followed or not as the
  syscall requires (`stat` follows, `lstat`, `lchown`, `unlink`, and `rename` do not).
* **Local folder mirror.** The tests use the shell's own `cd`, so every folder made through the shim is also made
  under `/mnt/px` (and removed and renamed with it). Only folders are mirrored; files, attributes, and links live in
  PepperX only.
* **Shell commands.** The image puts links named `mkdir`, `rm`, `ln`, `dd`, and `touch` first on `PATH`. For a path
  below `/mnt/px` they also act on PepperX (`mkdir -p` with `CreateParents`, `rm -rf` as a recursive delete, `ln -s`,
  `dd of=` as create, truncate, and write, `touch`); anything else runs the real command. `open/00.t` writes one file
  with `echo test > name`; the shim moves such a local file into PepperX the first time a lookup misses it.
* **What the shim does as a kernel would.** `.` and `..` as the last part (for example `rmdir .` is `EINVAL`), a
  trailing `/`, the 4096-byte `PATH_MAX` check on one argument, `-U` (umask), `-u` and `-g` (they become the new
  object's `Uid` and `Gid`; nothing is enforced), `NULL` and `DEADCODE` arguments (`EFAULT`), descriptors and their
  access modes (`ftruncate` on a read-only descriptor is `EINVAL`), following a link in the last part for `open`,
  `rename` of two names of the same file (a no-op), and `link` of a folder (`EPERM`). When more calls follow on the
  same command line (`open ... : unlink ... : fstat 0`), each `open` is also recorded in `/fs/state/opens`, as Warden
  does for NFS and SMB clients, and released at exit.
* **Errors.** `NotFound` and `StaleObject` are `ENOENT`, `AlreadyExists` `EEXIST`, `NotADirectory` `ENOTDIR`,
  `IsADirectory` `EISDIR` (`EPERM` for `link`), `NotEmpty` `ENOTEMPTY`, `RenameCycle` `EINVAL`, `InvalidKey` with
  reason `LongPart` `ENAMETOOLONG` (other reasons `EINVAL`), `TooLarge` on a key `ENAMETOOLONG`, `NotSupportedInMode`
  `EPERM`, `TooManyLinks` `EMLINK`, a resolve that passes through more than 40 links `ELOOP`, other `BadRequest`
  `EINVAL`.
* **stat fields.** `type` from `Kind`, `mode` from `FileAttributes.Mode`, `inode` is `ObjectId`, `nlink` is
  `LinkCount`, `uid`, `gid`, `size` (a link's size is the length of its target), `blocks` from the size, `atime`,
  `mtime`, `ctime` and their `_ns` forms from `AccessedUtc`, `ModifiedUtc`, `ChangedUtc`. `pathconf` answers
  `_PC_NAME_MAX` 255, `_PC_PATH_MAX` 1024 (the server's key limit), `_PC_LINK_MAX` 65000.
* **utimensat.** `UTIME_NOW` for mtime is `ModifiedToServerTime`; for atime it sends the client clock. `UTIME_OMIT`
  leaves the field out. Times are sent with 100 ns precision, which is what the server keeps.
* **Special files.** `mkfifo`, `mknod`, and `bind` create the kinds `Fifo`, `CharacterDevice`, `BlockDevice`, and `Socket`
  with their mode and device numbers. The kernel's own rules are the shim's: opening a socket is `ENXIO`, and so is
  opening a FIFO without a reader for writing with `O_NONBLOCK`.
* **Not offered.** `lchmod` and `chflags` do not exist in a Linux build of pjdfstest either.

## What is covered and what is not

Run: `chmod chown ftruncate granular link mkdir mkfifo mknod open rename rmdir symlink truncate unlink utimensat`,
223 test files, 8731 planned test points in the 171 files that apply to Linux. 52 files skip themselves on Linux
(`quick_exit`): chflags(2) flags, read-only, full, and link-limit filesystems built on FreeBSD md(4) devices, NFSv4
ACLs (all of `granular`), `EXDEV` across mounts, `ETXTBSY`, and `O_EXLOCK`. `chflags` and `posix_fallocate` are not
run: both are FreeBSD-only in pjdfstest, and the API has neither call.

What this harness cannot show: anything that needs a real mount (mmap, page cache coherence, file locking from the
kernel, close-to-open behavior), and permission enforcement, which the node REST API does not do (it trusts its
caller; Warden is where tenant identity lives). It tests the namespace and attribute semantics of the API itself, the
layer NFS and SMB in Warden are built on.

## Results

PepperX 0.7.0 development build (branch `fp/fpgaps`, Release), Linux container on Docker Desktop, 6 files at once.
Memory mode with a 1 GiB limit; Durable mode on PostgreSQL 17 and a local disk root.

| Directory | Files | Skipped | Points | Memory passed | Memory failed | Durable passed | Durable failed |
|---|---:|---:|---:|---:|---:|---:|---:|
| chmod | 13 | 2 | 325 | 296 | 29 | 296 | 29 |
| chown | 11 | 2 | 1495 | 1252 | 216 | 1252 | 216 |
| ftruncate | 15 | 3 | 86 | 81 | 5 | 81 | 5 |
| granular | 7 | 7 | 0 | 0 | 0 | 0 | 0 |
| link | 18 | 6 | 353 | 330 | 23 | 330 | 23 |
| mkdir | 13 | 3 | 115 | 111 | 4 | 111 | 4 |
| mkfifo | 13 | 3 | 117 | 112 | 5 | 112 | 5 |
| mknod | 12 | 0 | 186 | 179 | 7 | 179 | 7 |
| open | 27 | 8 | 329 | 262 | 67 | 262 | 67 |
| rename | 25 | 5 | 4852 | 4406 | 446 | 4406 | 446 |
| rmdir | 16 | 4 | 141 | 130 | 11 | 130 | 11 |
| symlink | 13 | 3 | 92 | 86 | 6 | 86 | 6 |
| truncate | 15 | 3 | 81 | 74 | 7 | 74 | 7 |
| unlink | 15 | 3 | 437 | 378 | 58 | 378 | 58 |
| utimensat | 10 | 0 | 122 | 115 | 7 | 115 | 7 |
| **total** | **223** | **52** | **8731** | **7812 (89.5%)** | **891** | **7812 (89.5%)** | **891** |

28 more points are pjdfstest's own `# TODO` marks for Linux (27 in `chown/00.t`, 1 in `unlink/00.t`) and are counted
as neither. No file stopped early or timed out.

The first run (FP6) passed 53.3% in Memory mode and 53.9% in Durable mode. Since then the API gained FIFOs, devices, and
sockets, which most scripts loop over, Memory mode gained hard links, parent folder times move, and Memory mode keeps
holes. Most of what is left is permission checks. pjdfstest scripts keep going after a failure, so one call that
succeeds where it should be refused fails the checks after it.

### Failures by cause

Every failed point is attributed in `expected-failures.txt`. Points after a failure that depend on it carry its cause.

| Cause | Category | Points | Example |
|---|---|---:|---|
| No permission enforcement | (b) | 818 | `open/06.t` 18: `-u 65534 -g 65534 open N O_WRONLY` on a file whose mode forbids it expected EACCES, got 0; `rename/09.t` sticky-folder renames by another uid succeed |
| setuid and setgid kept where POSIX clears them | (b) | 47 | `chown/00.t` 621: after a chown by the owner of a 06555 file, expected `0555,65534,65533`, got `06555,65534,65533`; `chmod/12.t`: a write by a non-owner keeps 04777 |
| Key limit is 1024 bytes for a file, 1023 for a folder | (b) | 12 | `open/03.t` 4: a 1024-byte path is created where `_PC_PATH_MAX` 1024 says ENAMETOOLONG (a folder of the same length is refused, so no single PATH_MAX fits both) |
| A path over `_PC_PATH_MAX` whose folders could not be created | (b) | 7 | `chmod/03.t` 5: `chmod <path over 1024 bytes> 0642` expected ENAMETOOLONG, got ENOENT: the folders above it are each over the key limit, so they were never made and the lookup stops at the first one (the shim checks only the 4096-byte kernel `PATH_MAX`) |
| Folder LinkCount always 1 | (b) | 4 | `rename/24.t` 4: `lstat N nlink` expected 3 (a folder with one subfolder), got 1 |
| Unlinked open file not readable | (a) | 2 | `unlink/14.t` 6: `open N O_RDWR : write 0 Hello,_World! : unlink N : pread 0 13 0` expected `Hello,_World!`, got ENOENT (404 StaleObject even with the open recorded in `/fs/state/opens`) |
| Symlink target of 1024 bytes stored | (b) | 1 | `symlink/03.t` 6: ENAMETOOLONG expected at `_PC_PATH_MAX`; the API takes 4096 bytes, as Linux does |

The same points fail in both modes.

Categories: (a) PepperX server behavior a POSIX filesystem would not show; (b) semantics the REST API does not offer;
(c) shim limitations. No failure remains in (c): the shim gaps found while building this (`--` and empty open flags in
the helper's arguments, a file written by shell redirection, long paths through `mkdir -p`) were fixed or bridged.

### Server findings worth a decision

1. **Parent folder times** (fixed in FP6.7). Creating, linking, renaming, or removing an entry moves the parent folder's
   `ModifiedUtc` and `ChangedUtc` in both modes.
2. **Over-long names** (fixed). Lookups (`GET /fs/resolve`, `DELETE .../entries?name=`, a rename source) of a name
   with a part over 255 bytes or a key over 1024 bytes answered 404 NotFound, and `POST /fs/rename` and `POST /fs/link`
   accepted a target over the key limit. The API now answers 400 InvalidKey or 413 TooLarge before any lookup
   (T-FSAPI-25).
3. **Open-unlinked files** (a). Over REST, `GET /objects/{id}` and `/data` answer 404 StaleObject right after the last
   name is removed, even with the open recorded in `/fs/state/opens`, so a REST client cannot reach that content.
4. **Sparse files in Memory mode** (fixed in FP6.7). A 1-byte write at offset 2 GiB + 1 failed 507 with a 1 GiB limit; a
   hole now costs no memory.
5. **Folder key length** (b). A folder's key limit is one byte shorter than a file's because folder keys end in `/`.
6. **Smaller gaps** (b): folders always report `LinkCount` 1; symlinks report mode `0644` (Linux reports `0777`; no
   pjdfstest point checks it); setuid and setgid bits are never cleared by the server.

## Maintenance

* The pjdfstest commit and the tarball's SHA-256 are build arguments in the `Dockerfile`. GitHub archive tarballs are
  usually stable; if the checksum check fails, download the tarball, compare, and update both values together.
* After a server change, rerun both modes and update `expected-failures.txt` (its points are TAP numbers, which
  shift only when pjdfstest itself changes).
* The shim is one file with no dependencies, so it also runs on a host with Python 3:
  `PX_URL=http://127.0.0.1:8000 PX_CONTAINER=c PX_MOUNT=$PWD ./pjdfstest-shim.py mkdir d 0755`.
