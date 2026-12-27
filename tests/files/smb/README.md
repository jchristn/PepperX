# SMB interoperability harness

This directory checks the PepperX SMB listener (archive/FILE_PROTOCOLS_PLAN.md FP8.5; OpenCIFS.Server 0.4.0, SMB 2.0.2 to
3.1.1) against real clients, all from one privileged Linux container:

* **torture**: Samba's `smbtorture` SMB2 suites (Debian bookworm, Samba 4.17.12).
* **mount**: the Linux kernel client (`mount.cifs`, cifs-utils 7.0) at `vers=2.1`, `3.0`, `3.0.2`, and `3.1.1`: copy a
  tree in, compare checksums after a remount, rename files and folders, edit in place, set times, a 16 MiB file,
  delete; then a case-insensitive and a case-sensitive container.
* **smbclient**: `ls`, `put`, `get`, `mkdir`, `rename` (also case-only), `rm`, `rmdir`, a refused named stream, with the
  default dialect, `-m SMB2_02`, `-m SMB2` (2.1), and `-m SMB3` (3.1.1); then guest access to a `GuestAccess ReadOnly`
  share (listing and reading work, writing is refused, the user share and anonymous sessions are refused).
* **python**: [smbprotocol](https://github.com/jborean93/smbprotocol) 1.18.0, a client that shares no code with Samba or the
  kernel, at 2.0.2, 2.1 (signed), 3.0, 3.0.2, and 3.1.1 (encrypted): files, a listing, rename, share modes, byte-range locks
  between two connections, delete on close.
* **pjdfstest**: the classic pjdfstest suite (the commit `tests/files/pjdfstest` uses) as root in a folder of the
  kernel mount, for the directories that apply to SMB.
* **cross**: one container through two protocols: what is written over the mount is what `GET
  /v1.0/containers/{c}/object?key=...` returns after close or fsync (also after an in-place edit and a rename), and an
  object PUT, overwritten, or deleted over REST is what the mount shows, also when the client caches the file and the listing
  (`actimeo=60`, held by a lease).

| File | What it is |
|---|---|
| `Dockerfile` | Debian bookworm-slim with samba-testsuite (smbtorture), smbclient, cifs-utils, smbprotocol, and pjdfstest built from the pinned, checksum-verified source |
| `inside/run-inside.sh` | Container entry point: creates the PepperX containers, account, and shares over REST, runs the parts, removes what it created, summarizes |
| `inside/torture.py` | Runs smbtorture suites under a timeout; a hung suite is resumed one subtest at a time |
| `inside/mount.sh`, `inside/smbclient.sh`, `inside/cross.sh`, `inside/pjdfstest.sh` | The other parts |
| `inside/pyclient.py` | The python part |
| `inside/common.sh` | Shared helpers (result rows, checks, REST calls) |
| `inside/summarize.py` | Compares every result with `expected-failures.txt`; writes `summary.txt`, `results.tsv`, `unexpected.tsv` |
| `run.sh`, `run.bat` | Build the image and run it (`docker run --rm --privileged`, so the container is removed when it exits) |
| `expected-failures.txt` | Every expected failure with a one-line reason |

## How to run

`tests/files/run.sh smb` starts a node for each mode, runs everything, and removes the node. For a node of your own:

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

`--network NET` joins a Docker network, for a node in a container there. `--parts torture,mount,smbclient,python,pjdfstest,cross` picks parts (default all), `--suites "smb2.lock smb2.lease"` picks
smbtorture suites, `--torture-dialect SMB2_10` pins smbtorture to one dialect (`--torture-options` adds raw arguments),
`--mount-versions "3.0 3.1.1"` and `--mount-options seal` change the mounts, `--pjd-dirs` and `--jobs` control pjdfstest,
`--torture-timeout S` bounds each smbtorture suite (default 600 seconds; on a Durable controller with PostgreSQL in Docker
Desktop `smb2.dir` takes about 570 seconds, so use 1800 there; `smb2.maxfid` always gets 3600), `--keep` leaves the PepperX objects in place, and `--image`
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
1 when one is not or a listed one passes (remove its line then), 2 on bad arguments, and 3 when docker or the server cannot
be used. A line whose pattern has a `*`, or whose reason says "intermittent", may pass.

## Results

Measured on 2026-12-26 against PepperX 0.7.0 development (OpenCIFS.Server 0.4.0), Docker Desktop on
macOS (linuxkit kernel 7.0.14), Memory mode and Durable mode (PostgreSQL 17 in Docker, one in-process storage node),
`Smb.AllowGuest` true. Counts are results: smbtorture subtests, mount and smbclient checks, pjdfstest test points.

| Part | Memory: pass / skip / expected / unexpected | Durable: pass / skip / expected / unexpected |
|---|---|---|
| smbtorture (28 suites) | 242 / 90 / 154 / 0 | 241 / 90 / 155 / 0 |
| mount.cifs (2.1, 3.0, 3.0.2, 3.1.1, case checks) | 126 / 0 / 5 / 0 | 126 / 0 / 5 / 0 |
| smbclient (2.0.2, 2.1, 3.1.1, guest) | 80 / 0 / 0 / 0 | 80 / 0 / 0 / 0 |
| Python smbprotocol (2.0.2, 2.1, 3.0, 3.0.2, 3.1.1) | 50 / 0 / 0 / 0 | 50 / 0 / 0 / 0 |
| pjdfstest over the mount (8 directories) | 2267 / 0 / 3925 / 0 | 2267 / 0 / 3925 / 0 |
| cross-protocol (mount and REST) | 36 / 0 / 0 / 0 | 36 / 0 / 0 / 0 |

Each column is one full run that exited 0, except that the last line is from a later run, with the checks of a caching client. Almost all pjdfstest failures are the absence of POSIX modes, owners, links, and special files over SMB
without POSIX extensions; the pjdfstest lines in `expected-failures.txt` name the cause for each range.

smbtorture per suite (Memory; Durable matches unless noted), pass / fail (all expected) / skip:

| Suite | Pass | Fail | Skip | Durable, where it differs |
|---|---:|---:|---:|---|
| `smb2.compound` | 9 | 10 | 0 |  |
| `smb2.compound_async` | 2 | 0 | 0 |  |
| `smb2.compound_find` | 2 | 1 | 0 |  |
| `smb2.connect` | 1 | 0 | 0 |  |
| `smb2.create` | 9 | 7 | 0 |  |
| `smb2.credits` | 3 | 0 | 0 |  |
| `smb2.delete-on-close-perms` | 2 | 7 | 0 |  |
| `smb2.dir` | 5 | 2 | 1 |  |
| `smb2.dosmode` | 0 | 1 | 0 |  |
| `smb2.durable-open` | 21 | 2 | 0 |  |
| `smb2.durable-v2-open` | 12 | 3 | 0 |  |
| `smb2.getinfo` | 1 | 7 | 0 |  |
| `smb2.ioctl` | 23 | 6 | 44 |  |
| `smb2.lease` | 31 | 5 | 3 | 30 / 6 / 3 |
| `smb2.lock` | 21 | 1 | 3 |  |
| `smb2.maxfid` | 1 | 0 | 0 |  |
| `smb2.notify` | 20 | 3 | 0 |  |
| `smb2.notify-inotify` | 0 | 1 | 0 |  |
| `smb2.oplock` | 38 | 4 | 0 |  |
| `smb2.read` | 3 | 1 | 1 |  |
| `smb2.rename` | 11 | 0 | 0 |  |
| `smb2.replay` | 1 | 28 | 27 |  |
| `smb2.rw` | 2 | 1 | 0 |  |
| `smb2.session` | 17 | 39 | 10 |  |
| `smb2.setinfo` | 0 | 1 | 0 |  |
| `smb2.sharemode` | 3 | 0 | 0 |  |
| `smb2.streams` | 0 | 13 | 1 |  |
| `smb2.timestamps` | 4 | 11 | 0 |  |

The Durable-only failures are listed under "Durable runs only" in `expected-failures.txt` and in Findings 10-12
(`smb2.maxfid` passes there in about 22 minutes).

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
  defaults (`SMB2_CREATE_SD_BUFFER`, `SMB2_0_INFO_SECURITY` are `STATUS_INVALID_DEVICE_REQUEST`);
  quotas; object IDs; resilient handles; multichannel; anonymous sessions; sizes over `Storage.MaxObjectBytes`.
* **(c) Client, test, or environment limits**: Samba-only test FSCTLs and share options, smbd-only behavior
  (`FilePositionInformation` after READ), and the Linux client's own rules: it shows `file_mode`/`dir_mode` instead of
  POSIX modes, checks permissions locally against one identity, never shows an access time older than the write time,
  and treats a case-only rename on a case-insensitive share as a rename onto the same inode (a no-op; smbclient's
  case-only rename works).
* **(d) OpenCIFS.Server 0.4.0 library behavior**, shared with its own sample server: spec-conformant answers that a
  test written against Windows or smbd does not accept (compound error propagation, durable reconnect status order,
  lease response versions, break queueing, no 8.3 names), its 64 KiB MaxTransactSize, and its handling of
  `SMB2_FLAGS_REPLAY_OPERATION` (below).

## Findings

Behavior that looks like a PepperX (or OpenCIFS library) defect, with the evidence. Each is in the expected list today.

1. **Fixed: parent folder times.** Creating, renaming, or removing an entry over SMB updates the parent folder's last write
   and change times, the container's root folder included, and times set on a share's root folder are kept.
2. **Fixed: a WRITE did not update LastWriteTime until FLUSH or CLOSE.** The first write to a file shows as its write time
   after about a second, as on Windows; later writes show at FLUSH, a size or attribute change, or CLOSE. Two library
   limits remain: an all-zero FileBasicInformation does not reach the file system (`delayed-write-vs-setbasic`), and a
   CLOSE response carries the attributes from before the close (`delayed-2write`).
3. **Fixed: a path over 1024 bytes was STATUS_DISK_FULL.** A create, lookup, or rename whose path is longer than
   `Storage.MaxKeyBytes` (1024) is now answered `STATUS_OBJECT_NAME_INVALID`. pjdfstest `*/03.t` and `rename/02.t` 2-3
   still fail, because they expect paths up to PATH_MAX (4096) to work.
4. **Fixed: concurrent create of one new name could give a loser STATUS_ACCESS_DENIED** instead of
   `STATUS_OBJECT_NAME_COLLISION` (about 1 run in 8 of smbtorture `smb2.create.multi` and `smb2.create.mkdir-dup`).
   A create the namespace refuses is now reported as a collision when the name exists afterwards.
5. **Fixed: a requested allocation size was not kept.** It is reported until the last open of the file on that controller
   closes, as NTFS keeps it. It lives in memory, so another controller does not show it.
6. **OpenCIFS.Server 0.4.0: a request with SMB2_FLAGS_REPLAY_OPERATION drops the connection** at every dialect,
   including 3.x where the flag is defined for replaying a request after a reconnect. Server log:
   `Warn [SmbFrontend] connection failed: The SMB2 request header contains flags that are not supported in the current
   SMB 2.0.2 slice. (Parameter 'requestHeader')`. smbtorture `smb2.replay.*` (28 of 56 fail, 27 skip). A Windows client
   that replays a CREATE, WRITE, or LOCK after a network blip would be disconnected again. This is in the library;
   the fix is an OpenCIFS update.
7. **Fixed: 64 credits.** `Smb.MaxCredits` sets the limit (default 8192, as Windows and smbd). `compound_find_close` still
   fails: it asks for 8 MiB of directory entries, and the library's MaxTransactSize is 64 KiB.
8. **Fixed: a guest session logged a refusal** (`refused: unknown account 'guest'`) before it was accepted as a guest.
9. **Durable-mode metadata latency.** The time goes to round trips to PostgreSQL, about 0.6 ms each from the host to Docker
   Desktop, not to slow queries. The state store and the attribute reads now send their statements in batches: creating,
   reading the attributes of, writing, and deleting one file from a Linux mount takes about 600 database transactions, down
   from 800, and 85 to 100 ms on a quiet host, down from 143 ms (Memory mode: 2 to 3 ms). On a busy host it takes 100 to 480
   ms. What is left is reading the container by name, resolving entries, and commits.
10. **Fixed: Durable mode lost durable handles after a disconnect.** The server writes the detached open to the store before
   it lets a new connection claim it, and a client that reconnected in between was told that the handle did not exist.
   The detach is now answered at once, and a tree connect waits (up to 5 seconds) for the cleanup of connections that
   are already lost.
11. **Fixed: Durable mode kept the first range of a failed multi-range LOCK.** OpenCIFS removes locks by object reference, and
   the PostgreSQL store built new lock objects on each read, so nothing was removed.
12. **Explained: `smb2.lease.rename_wait` in Durable mode.** The server accepts the acknowledgement of a break that a rename
   waits for. The test copies the lease key before the break notification has arrived when the server is slow, and then
   acknowledges a zero key. A capture of FP16 shows the break 1 ms after the answer the test waited for, and the zero key. With a faster
   database it passes, so it is listed as intermittent.
13. **Explained: `smb2.notify-inotify`** fails in both modes. It renames a folder while its own handle on the parent folder has
   DELETE access and expects that to work, as smbd lets it. Windows answers STATUS_SHARING_VIOLATION, which
   `smb2.rename.share_delete_and_delete_access` expects and PepperX passes. The notification itself is not reached.
14. **Fixed: zeros in a file just written, in Durable mode.** The mount part's compare before a remount read small files as zeros,
   in about 4 of 10 copies of a folder. The Linux client had sent the right bytes, and no READ: a folder listing had given size 0
   for a file whose CLOSE was committing, and the client believed it. After the fix 65 copies had none (`SizeDuringClose` in
   `SmbNodeSuite`).
15. **Library defect: `smb2.compound.interim1` in Durable mode**, since directory leases are on. One compound creates a folder and starts a
   CHANGE_NOTIFY on it, and the test cancels that at once. OpenCIFS 0.4.0 still counts the compound as being processed while it sends the
   directory lease breaks after its answer (a database read), and drops a CANCEL that arrives then. The test waits until it is
   stopped, in 19 of 20 runs; Memory mode passes.
16. **Fixed: `mv` of a folder was refused with directory leases on.** The Linux client keeps folders it listed open, and OpenCIFS refuses to rename
   a folder with anything open in it without asking for cached handles first. PepperX asks for them before the rename.

## Notes

* The kernel client defers the SMB CLOSE of a closed file for up to a second (`closetimeo`, default 1). PepperX makes
  written data visible to other protocols at SMB CLOSE or FLUSH, so a REST read right after a plain `close()` can see
  the old contents. The cross part mounts with `closetimeo=0` for its close checks (and `fsync` makes data visible at
  once in any case), and separately measures the default: the data reached REST about one second after `close()`.
* `smbclient`'s `allinfo` stops at `FileAlternateNameInformation` (no 8.3 names, `STATUS_OBJECT_NAME_NOT_FOUND`);
  listings of an empty folder print `NT_STATUS_NO_SUCH_FILE` because PepperX lists no `.` and `..` entries.
* Guest is the NTLM user `guest` (any case) with an empty password (`smbclient -U 'guest%'`); `-N` (anonymous) is refused.
