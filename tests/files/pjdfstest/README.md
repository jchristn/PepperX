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
and `--special-as-file` is the diagnostic mode described below. A full run takes about 2.5 minutes. Each run creates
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
* **Not offered.** `mkfifo`, `mknod` (other than `d` and `o`), and `bind` answer `EPERM`: the API has no FIFO, device,
  or socket kind. `lchmod` and `chflags` do not exist in a Linux build of pjdfstest either.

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

PepperX 0.7.0 development build (branch `fp/fp6`, Release), Linux container on Docker Desktop, 6 files at once.
Memory mode with a 1 GiB limit; Durable mode on PostgreSQL 17 and a local disk root.

| Directory | Files | Skipped | Points | Memory passed | Memory failed | Durable passed | Durable failed |
|---|---:|---:|---:|---:|---:|---:|---:|
| chmod | 13 | 2 | 325 | 176 | 149 | 176 | 149 |
| chown | 11 | 2 | 1495 | 572 | 896 | 572 | 896 |
| ftruncate | 15 | 3 | 86 | 81 | 5 | 81 | 5 |
| granular | 7 | 7 | 0 | 0 | 0 | 0 | 0 |
| link | 18 | 6 | 353 | 140 | 213 | 174 | 179 |
| mkdir | 13 | 3 | 115 | 86 | 29 | 86 | 29 |
| mkfifo | 13 | 3 | 117 | 45 | 72 | 45 | 72 |
| mknod | 12 | 0 | 186 | 60 | 126 | 60 | 126 |
| open | 27 | 8 | 329 | 194 | 135 | 196 | 133 |
| rename | 25 | 5 | 4852 | 2736 | 2116 | 2746 | 2106 |
| rmdir | 16 | 4 | 141 | 109 | 32 | 109 | 32 |
| symlink | 13 | 3 | 92 | 76 | 16 | 76 | 16 |
| truncate | 15 | 3 | 81 | 74 | 7 | 74 | 7 |
| unlink | 15 | 3 | 437 | 212 | 224 | 218 | 218 |
| utimensat | 10 | 0 | 122 | 95 | 27 | 95 | 27 |
| **total** | **223** | **52** | **8731** | **4656 (53.3%)** | **4047** | **4708 (53.9%)** | **3995** |

28 more points are pjdfstest's own `# TODO` marks for Linux (27 in `chown/00.t`, 1 in `unlink/00.t`) and are counted
as neither. No file stopped early or timed out.

The raw pass rate is dominated by two things the API does not offer: special files and permission checks. pjdfstest
scripts loop over file types and keep going after a failure, so one missing FIFO fails every check that uses it. A
diagnostic run with `--special-as-file` (FIFOs, devices, and sockets made as regular files, so `lstat` says `regular`)
passes 7509 points in Memory mode and 7625 in Durable mode (86.0% and 87.3%); those numbers only locate the other
failures and are not results.

### Failures by cause

Every failed point is attributed in `expected-failures.txt`. Points after a failure that depend on it carry its cause.

| Cause | Category | Memory | Durable | Example |
|---|---|---:|---:|---|
| No FIFO, device, or socket kind | (b) | 2973 | 2969 | `mkfifo/00.t` 2 and 3: `mkfifo N 0755` expected 0, got EPERM; then `lstat N type,mode` expected `fifo,0755`, got ENOENT |
| No permission enforcement | (b) | 951 | 959 | `open/06.t` 18: `-u 65534 -g 65534 open N O_WRONLY` on a file whose mode forbids it expected EACCES, got 0; `rename/09.t` sticky-folder renames by another uid succeed |
| No hard links in Memory mode | (b) | 63 | 0 | `link/00.t`: `link N N` expected 0, got EPERM (409 NotSupportedInMode) |
| setuid and setgid kept where POSIX clears them | (b) | 15 | 15 | `chown/00.t` 599: after `-u 65534 -g 65533,65532 chown N 65534 65532` on a 06555 file, expected `0555,65534,65532`, got `06555,65534,65532`; `chmod/12.t`: a write by a non-owner keeps 04777 |
| Parent folder mtime and ctime not updated | (a) | 20 | 30 | `mkdir/00.t` 33 and 34: after `mkdir N`, `stat . mtime` and `stat . ctime` are unchanged; same for create, symlink, link, unlink, and rmdir |
| A path over `_PC_PATH_MAX` whose folders could not be created | (b) | 11 | 7 | `chmod/03.t` 5: `chmod <path over 1024 bytes> 0642` expected ENAMETOOLONG, got ENOENT: the folders above it are each over the key limit, so they were never made and the lookup stops at the first one (the shim checks only the 4096-byte kernel `PATH_MAX`) |
| Key limit is 1024 bytes for a file, 1023 for a folder | (b) | 5 | 8 | `open/03.t` 4: a 1024-byte path is created where `_PC_PATH_MAX` 1024 says ENAMETOOLONG (a folder of the same length is refused, so no single PATH_MAX fits both) |
| Folder LinkCount always 1 | (b) | 4 | 4 | `rename/24.t` 4: `lstat N nlink` expected 3 (a folder with one subfolder), got 1 |
| Unlinked open file not readable | (a) | 2 | 2 | `unlink/14.t` 6: `open N O_RDWR : write 0 Hello,_World! : unlink N : pread 0 13 0` expected `Hello,_World!`, got ENOENT (404 StaleObject even with the open recorded in `/fs/state/opens`) |
| Symlink target length unchecked | (b) | 1 | 1 | `symlink/03.t` 6: a 1024-byte target is stored where ENAMETOOLONG is expected |
| Sparse write at 2 GiB in Memory mode | (a) | 2 | 0 | `open/25.t` 2: `pwrite 0 a 2147483649` fails 507 InsufficientStorage ("OOM command not allowed"): the hole is allocated |

Categories: (a) PepperX server behavior a POSIX filesystem would not show; (b) semantics the REST API does not offer;
(c) shim limitations. No failure remains in (c): the shim gaps found while building this (`--` and empty open flags in
the helper's arguments, a file written by shell redirection, long paths through `mkdir -p`) were fixed or bridged.

### Server findings worth a decision

1. **Parent folder times** (a). Creating, linking, or removing an entry leaves the parent folder's `ModifiedUtc` and
   `ChangedUtc` alone in both modes. NFS clients revalidate cached directory listings from the directory's mtime and
   change attribute, so a client can keep a stale listing after another client adds or removes a name.
2. **Over-long names** (fixed). Lookups (`GET /fs/resolve`, `DELETE .../entries?name=`, a rename source) of a name
   with a part over 255 bytes or a key over 1024 bytes answered 404 NotFound, and `POST /fs/rename` and `POST /fs/link`
   accepted a target over the key limit. The first run found both; the API now answers 400 InvalidKey or 413 TooLarge
   before any lookup (T-FSAPI-25), which removed 13 failures in each mode.
3. **Open-unlinked files** (a). DX.md says an object that loses its last name while a file client holds it open keeps
   its content until the open ends. Over REST, `GET /objects/{id}` and `/data` answer 404 StaleObject right after the
   unlink, even with the open recorded in `/fs/state/opens`, so a REST client (and anything built on these routes)
   cannot reach that content.
4. **Sparse files in Memory mode** (a). A 1-byte write at offset 2 GiB + 1 fails 507 with a 1 GiB limit; Durable mode
   keeps the hole (`SizeBytes` 2147483650).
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
