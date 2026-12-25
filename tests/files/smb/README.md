# SMB interoperability harness

This directory checks the PepperX SMB listener (FILE_PROTOCOLS_PLAN.md FP8.5; OpenCIFS.Server 0.3.1, SMB 2.0.2 to
3.1.1) against real clients, all from one privileged Linux container:

* **torture**: Samba's `smbtorture` SMB2 suites (Debian bookworm, Samba 4.17.12).
* **mount**: the Linux kernel client (`mount.cifs`, cifs-utils 7.0) at `vers=2.1`, `3.0`, `3.0.2`, and `3.1.1`: copy a
  tree in, compare checksums after a remount, rename files and folders, edit in place, set times, a 16 MiB file,
  delete; then a case-insensitive and a case-sensitive container.
* **smbclient**: `ls`, `put`, `get`, `mkdir`, `rename` (also case-only), `rm`, `rmdir`, a refused named stream, with the
  default dialect, `-m SMB2_02`, `-m SMB2` (2.1), and `-m SMB3` (3.1.1); then guest access to a `GuestAccess ReadOnly`
  share (listing and reading work, writing is refused, the user share and anonymous sessions are refused).
* **pjdfstest**: the classic pjdfstest suite (the commit `tests/files/pjdfstest` uses) as root in a folder of the
  kernel mount, for the directories that apply to SMB.
* **cross**: one container through two protocols: what is written over the mount is what `GET
  /v1.0/containers/{c}/object?key=...` returns after close or fsync (also after an in-place edit and a rename), and an
  object PUT, overwritten, or deleted over REST is what the mount shows.

| File | What it is |
|---|---|
| `Dockerfile` | Debian bookworm-slim with samba-testsuite (smbtorture), smbclient, cifs-utils, and pjdfstest built from the pinned, checksum-verified source |
| `inside/run-inside.sh` | Container entry point: creates the PepperX containers, account, and shares over REST, runs the parts, removes what it created, summarizes |
| `inside/torture.py` | Runs smbtorture suites under a timeout; a hung suite is resumed one subtest at a time |
| `inside/mount.sh`, `inside/smbclient.sh`, `inside/cross.sh`, `inside/pjdfstest.sh` | The other parts |
| `inside/common.sh` | Shared helpers (result rows, checks, REST calls) |
| `inside/summarize.py` | Compares every result with `expected-failures.txt`; writes `summary.txt`, `results.tsv`, `unexpected.tsv` |
| `run.sh`, `run.bat` | Build the image and run it (`docker run --rm --privileged`, so the container is removed when it exits) |
| `expected-failures.txt` | Every expected failure with a one-line reason |

## How to run

1. Start PepperX with SMB on and reachable from containers (`Smb.Enabled` true, `Smb.Hostname` `*`, a free
   `Smb.Port`), and the REST API without authentication. For example, from an empty working directory:
   `PEPPERX_MODE=Memory PEPPERX_REST_PORT=8000 PEPPERX_SMB_ENABLED=true PEPPERX_SMB_PORT=4450
   PEPPERX_SMB_ALLOW_GUEST=true dotnet PepperX.Server.dll`. Port 445 works too when nothing else holds it.
2. Run the harness (the SMB host defaults to the host of `--url`):

```bash
tests/files/smb/run.sh --url http://host.docker.internal:8000 --smb-port 4450 --label Memory --results /tmp/smb-memory
```

```bat
tests\files\smb\run.bat --url http://host.docker.internal:8000 --smb-port 4450 --label Memory --results %TEMP%\smb-memory
```

`--parts torture,mount,smbclient,pjdfstest,cross` picks parts (default all), `--suites "smb2.lock smb2.lease"` picks
smbtorture suites, `--torture-dialect SMB2_10` pins smbtorture to one dialect (`--torture-options` adds raw arguments),
`--mount-versions "3.0 3.1.1"` and `--mount-options seal` change the mounts, `--pjd-dirs` and `--jobs` control pjdfstest,
`--torture-timeout S` bounds each smbtorture suite (default 600 seconds; on a Durable controller with PostgreSQL in Docker
Desktop `smb2.dir` takes about 570 seconds and `smb2.maxfid` needs more than 600, so use 1800 there), `--keep` leaves the PepperX objects in place, and `--image`
and `--name` set the image tag and container name. Give the run label `Memory`, `Durable`, or `Encrypted` (a server
with `Smb.AllowGuest` false, so signing and SMB 3 encryption are required): expected failures can be specific to one
label. A full run takes about 15 minutes against Memory mode and about 50 against Durable mode.

The run starts nothing it did not create. Through REST it creates a case-insensitive container `smbi-<id>` (the share
smbtorture, the mounts, smbclient, and the cross part use), a case-sensitive container `smbs-<id>` (pjdfstest and the
case-sensitive check), a container `smbg-<id>` with a `GuestAccess ReadOnly` share (only with the smbclient part), and
an SMB account `pxsmb<id>` with a random password (about 24 characters). The password goes into two credentials files inside the
container (`credentials=` for mount.cifs, `-A` for smbclient and smbtorture), never onto a command line. At the end it
deletes the shares, the account, and the containers (`force=true`), whether the parts passed or not.

The results directory gets `summary.txt` (pass, skip, expected, and unexpected counts per part and per group),
`results.tsv` (every result with its outcome and whether it was expected), `unexpected.tsv`, `torture/<suite>.log`
(raw smbtorture output), and `pjdfstest/tap/<dir>_<file>.tap`. The exit status is 0 when every failure is expected,
1 when one is not, 2 on bad arguments, and 3 when docker or the server cannot be used. A listed failure that now
passes is shown under "Listed as expected failures but passed" (not an error; remove the line).

## Results

Measured on 2026-12-25 against PepperX 0.7.0 development (branch `fp/fp8`, OpenCIFS.Server 0.3.1), Docker Desktop on
macOS (linuxkit kernel 7.0.14), Memory mode and Durable mode (PostgreSQL 17 in Docker, one in-process storage node),
`Smb.AllowGuest` true. Counts are results: smbtorture subtests, mount and smbclient checks, pjdfstest test points.

| Part | Memory: pass / skip / expected / unexpected | Durable: pass / skip / expected / unexpected |
|---|---|---|
| smbtorture (27 suites) | 236 / 90 / 159 / 0 | 224 / 90 / 172 / 0 |
| mount.cifs (2.1, 3.0, 3.0.2, 3.1.1, case checks) | 126 / 0 / 5 / 0 | 126 / 0 / 5 / 0 |
| smbclient (2.0.2, 2.1, 3.1.1, guest) | 80 / 0 / 0 / 0 | 80 / 0 / 0 / 0 |
| pjdfstest over the mount (8 directories) | 2257 / 0 / 3935 / 0 | 2257 / 0 / 3935 / 0 |
| cross-protocol (mount and REST) | 27 / 0 / 0 / 0 | 27 / 0 / 0 / 0 |

The Memory row is one full run that exited 0. The Durable smbtorture and pjdfstest counts come from one full run
(about 75 minutes) summarized against this list; mount, smbclient, and cross were run again with the final scripts
(exit 0). Almost all pjdfstest failures are the absence of POSIX modes, owners, links, and special files over SMB
without POSIX extensions; the pjdfstest lines in `expected-failures.txt` name the cause for each range.

smbtorture per suite (Memory; Durable matches unless noted), pass / fail (all expected) / skip:

| Suite | Pass | Fail | Skip | Durable, where it differs |
|---|---:|---:|---:|---|
| `smb2.compound` | 9 | 10 | 0 |  |
| `smb2.compound_async` | 2 | 0 | 0 |  |
| `smb2.compound_find` | 2 | 1 | 0 |  |
| `smb2.connect` | 1 | 0 | 0 |  |
| `smb2.create` | 8 | 8 | 0 | 7 / 9 / 0 |
| `smb2.credits` | 0 | 3 | 0 |  |
| `smb2.delete-on-close-perms` | 2 | 7 | 0 |  |
| `smb2.dir` | 5 | 2 | 1 |  |
| `smb2.dosmode` | 0 | 1 | 0 |  |
| `smb2.durable-open` | 20 | 3 | 0 | 13 / 10 / 0 |
| `smb2.durable-v2-open` | 12 | 3 | 0 | 11 / 4 / 0 |
| `smb2.getinfo` | 1 | 7 | 0 |  |
| `smb2.ioctl` | 23 | 6 | 44 |  |
| `smb2.lease` | 31 | 5 | 3 | 30 / 6 / 3 |
| `smb2.lock` | 21 | 1 | 3 | 20 / 2 / 3 |
| `smb2.maxfid` | 1 | 0 | 0 | 0 / 2 / 0 |
| `smb2.notify` | 20 | 3 | 0 |  |
| `smb2.oplock` | 38 | 4 | 0 |  |
| `smb2.read` | 3 | 1 | 1 |  |
| `smb2.rename` | 11 | 0 | 0 |  |
| `smb2.replay` | 1 | 28 | 27 |  |
| `smb2.rw` | 2 | 1 | 0 |  |
| `smb2.session` | 17 | 39 | 10 |  |
| `smb2.setinfo` | 0 | 1 | 0 |  |
| `smb2.sharemode` | 3 | 0 | 0 |  |
| `smb2.streams` | 0 | 13 | 1 |  |
| `smb2.timestamps` | 3 | 12 | 0 |  |

The Durable-only failures are listed under "Durable runs only" in `expected-failures.txt` and in Findings 10-12
(`smb2.create.mkdir-dup` is the intermittent race of Finding 4; `smb2.maxfid` ran out of time).

An `Encrypted` run (Memory, `Smb.AllowGuest` false: signing required, SMB 3 sessions encrypted) of the mount,
smbclient, and cross parts and seven smbtorture suites (connect, read, rw, lock, durable-open, session, compound)
had 0 unexpected failures: mount 126 pass / 5 expected, smbclient 68 pass, cross 27 pass, smbtorture 58 pass /
28 skip / 56 expected. The Encrypted-only smbtorture failures (`smb2.connect`, `smb2.lock.cancel-logoff`,
`smb2.durable-open.reopen1a`, `reopen1a-lease`, `smb2.session.reconnect1`, `reconnect2`, `smb2.compound.related9`) are
the server refusing unencrypted or wrongly keyed requests on an encrypted session, as [MS-SMB2] 3.3.5.2.9 requires
(server log: "does not have an SMB3 decryption key", "first decrypted SMB2 request has
SMB2_FLAGS_RELATED_OPERATIONS"). A run with smbtorture pinned to 2.0.2 (`--torture-dialect SMB2_02 --label SMB2_02`,
eleven suites) had 105 pass / 13 skip / 38 expected, 0 unexpected.

## What is covered, and what is not

* **Dialects.** smbtorture negotiates 3.1.1; smbclient covers 2.0.2, 2.1, and 3.1.1; the kernel client covers 2.1,
  3.0, 3.0.2, and 3.1.1. `vers=2.0` is not mounted by default: the Docker Desktop kernel is built without legacy
  dialects ("vers=2.0 mount not permitted when legacy dialects disabled"); smbclient covers 2.0.2 instead.
* **pjdfstest directories.** `ftruncate mkdir open rename rmdir truncate unlink utimensat` run. `chmod`, `chown`,
  `granular`, `link`, `mkfifo`, `mknod`, and `symlink` do not apply: SMB without POSIX extensions has no mode bits,
  owners, ACL semantics, hard links, special files, or symlinks the Linux client can use, and PepperX offers none of
  them over SMB. Even in the directories that run, most failing points come from those same gaps (the scripts loop over
  every file type and check modes and owners as they go), so the expected list is long; each entry names its cause.
* **Not covered here.** Windows clients (Explorer, robocopy, Office) and macOS clients need a Windows or macOS host;
  Kerberos is not offered; durable handles are checked within one server process only (no restart while a client is
  disconnected); there is no multichannel or RDMA.

## Expected failures

Every line of `expected-failures.txt` has a reason. The causes:

* **(a) PepperX behavior a Windows file server would not show**: the findings below. They are listed so the harness
  passes today; each is a candidate for a fix, after which its line is removed.
* **(b) Not offered by design**: named streams (alternate data streams) are refused (`STATUS_OBJECT_NAME_INVALID`);
  creation time and change time cannot be set (only last write and last access); security descriptors beyond the
  defaults (`SMB2_CREATE_SD_BUFFER`, `SMB2_0_INFO_SECURITY` are `STATUS_INVALID_DEVICE_REQUEST`); directory leases;
  quotas; object IDs; resilient handles; multichannel; anonymous sessions; sizes over `Storage.MaxObjectBytes`.
* **(c) Client, test, or environment limits**: Samba-only test FSCTLs and share options, smbd-only behavior
  (`FilePositionInformation` after READ), and the Linux client's own rules: it shows `file_mode`/`dir_mode` instead of
  POSIX modes, checks permissions locally against one identity, never shows an access time older than the write time,
  and treats a case-only rename on a case-insensitive share as a rename onto the same inode (a no-op; smbclient's
  case-only rename works).
* **(d) OpenCIFS.Server 0.3.1 library behavior**, shared with its own sample server: spec-conformant answers that a
  test written against Windows or smbd does not accept (compound error propagation, durable reconnect status order,
  lease response versions, break queueing, no 8.3 names), the library's 64-credit limit, and its handling of
  `SMB2_FLAGS_REPLAY_OPERATION` (below).

## Findings

Behavior that looks like a PepperX (or OpenCIFS library) defect, with the evidence. Each is in the expected list today.

1. **Parent folder times do not change.** Creating, renaming, or removing an entry over SMB leaves the parent folder's
   last write and change times as they were (Memory and Durable). Over the mount: `mkdir pd; touch pd/f; mkdir pd/sub;
   mv pd/f pd/g; rm pd/g; rmdir pd/sub` with `actimeo=0` shows the same `mtime` and `ctime` for `pd` throughout, and
   `GET /v1.0/containers/{c}/fs/resolve?path=pd` shows the folder's `ModifiedUtc` unchanged after the SMB create.
   Windows (NTFS) updates both. pjdfstest `mkdir/00.t` 33-34, `open/00.t` 33-34, `rmdir/00.t` 8-9, `unlink/00.t` 74-75.
2. **A WRITE does not update LastWriteTime until FLUSH or CLOSE.** After an SMB2 WRITE on an open handle, a query on
   that handle or on another handle still returns the old LastWriteTime 3 seconds later; the time changes at FLUSH or
   CLOSE. smbtorture `smb2.timestamps.delayed-1write`, `delayed-2write` ("Write-time not updated (wrong!)") and
   `delayed-write-vs-setbasic` ("setinfo basicinfo hasn't updated writetime").
3. **Fixed: a path over 1024 bytes was STATUS_DISK_FULL.** A create, lookup, or rename whose path is longer than
   `Storage.MaxKeyBytes` (1024) is now answered `STATUS_OBJECT_NAME_INVALID`. pjdfstest `*/03.t` and `rename/02.t` 2-3
   still fail, because they expect paths up to PATH_MAX (4096) to work.
4. **Fixed: concurrent create of one new name could give a loser STATUS_ACCESS_DENIED** instead of
   `STATUS_OBJECT_NAME_COLLISION` (about 1 run in 8 of smbtorture `smb2.create.multi` and `smb2.create.mkdir-dup`).
   A create the namespace refuses is now reported as a collision when the name exists afterwards.
5. **A requested allocation size is not kept.** `AllocationSize` follows the file size rounded to 4096; an
   `SMB2_CREATE_ALLOCATION_SIZE` context (or the create's allocation size) is not stored, so an empty file created with
   1 MiB reads back 0. smbtorture `smb2.create.blob`, `smb2.durable-open.alloc-size`.
6. **OpenCIFS.Server 0.3.1: a request with SMB2_FLAGS_REPLAY_OPERATION drops the connection** at every dialect,
   including 3.x where the flag is defined for replaying a request after a reconnect. Server log:
   `Warn [SmbFrontend] connection failed: The SMB2 request header contains flags that are not supported in the current
   SMB 2.0.2 slice. (Parameter 'requestHeader')`. smbtorture `smb2.replay.*` (28 of 56 fail, 27 skip). A Windows client
   that replays a CREATE, WRITE, or LOCK after a network blip would be disconnected again. This is in the library;
   the fix is an OpenCIFS update.
7. **64 credits.** The server grants at most 64 credits (the OpenCIFS.Server 0.3.1 default; PepperX does not set it),
   which caps a client at 64 outstanding requests and makes smbtorture's `compound_find_close` fail on the client
   ("Insufficient credits. 64 available, 128 needed"). smbd and Windows grant up to 8192 (`smb2.credits.*`).
8. **Fixed: a guest session logged a refusal** (`refused: unknown account 'guest'`) before it was accepted as a guest.
9. **Durable-mode metadata latency.** Over the mount, 100 empty-file creates take 8.1 s and 100 deletes 6.3 s on the
   Durable controller (PostgreSQL in Docker Desktop on the same machine), against 0.2 s and 0.3 s in Memory mode, so
   `smb2.dir.large-files` (over 1000 files) takes 3.5 minutes, `smb2.maxfid` does not finish in 600 s, and a full
   Durable run takes about 75 minutes.
10. **Durable mode: a durable handle cannot be reclaimed after a disconnect.** The reconnect CREATE (DHnC or DH2C
   context) after the TCP connection drops returns `STATUS_OBJECT_NAME_NOT_FOUND`; the same tests pass in Memory mode.
   Server log (Debug) for `smb2.durable-open.reopen2`, after the first connection's open with `OpenIf` and a batch
   oplock succeeded: `Create request received for session 2, tree 1, name 'durable_open_reopen2_7xu_BPjx.dat',
   disposition Supersede, options None, desired access 0x00000000` then
   `Completed request entry 1/1: command=Create, status=ObjectNameNotFound`. Reproduce:
   `smbtorture //host/share -p 24213 -A auth smb2.durable-open.reopen2`. smbtorture `smb2.durable-open.reopen2`,
   `reopen2a`, `delete_on_close2`, `file-position`, `lock-oplock`, `lock-lease`, `read-only`, and
   `smb2.durable-v2-open.reopen2`. The PostgreSQL state store (`PostgresqlCifsSharedStateStore` behind
   `SeverableCifsStateStore`) is where the preserved open should be found. A client that loses its connection (Wi-Fi
   change, sleep) loses its open files and unflushed state in Durable mode.
11. **Durable mode: a failed multi-range LOCK leaves its first range locked.** `smb2.lock.multiple-unlock` test 3:
   lock range B; request A and B in one LOCK with FAIL_IMMEDIATELY (correctly `STATUS_LOCK_NOT_GRANTED`); then lock A
   alone: `STATUS_LOCK_NOT_GRANTED`, expected `STATUS_OK` (lock.c:1968). [MS-SMB2] 3.3.5.14 requires the locks the
   failed request took to be released. Passes in Memory mode.
12. **Durable mode: a lease break acknowledgement is refused while a rename waits on it.** `smb2.lease.rename_wait`:
   the rename (SET_INFO FileRenameInformation) waits for the lease break as it should, but the client's LEASE_BREAK
   acknowledgement returns `STATUS_OBJECT_NAME_NOT_FOUND` (log: `command=OplockBreak, status=ObjectNameNotFound`); the
   rename then completes and the test's open of the new name fails (lease.c:3843). Passes in Memory mode.

## Notes

* The kernel client defers the SMB CLOSE of a closed file for up to a second (`closetimeo`, default 1). PepperX makes
  written data visible to other protocols at SMB CLOSE or FLUSH, so a REST read right after a plain `close()` can see
  the old contents. The cross part mounts with `closetimeo=0` for its close checks (and `fsync` makes data visible at
  once in any case), and separately measures the default: the data reached REST about one second after `close()`.
* `smbclient`'s `allinfo` stops at `FileAlternateNameInformation` (no 8.3 names, `STATUS_OBJECT_NAME_NOT_FOUND`);
  listings of an empty folder print `NT_STATUS_NO_SUCH_FILE` because PepperX lists no `.` and `..` entries.
* Guest is the NTLM user `guest` (any case) with an empty password (`smbclient -U 'guest%'`); `-N` (anonymous) is refused.
