# File protocol harnesses

External clients and conformance suites against PepperX nodes built from this checkout. Only Docker is needed: one command
builds the images, starts the nodes, runs the harness, and removes the nodes with their data.

```bash
tests/files/run.sh pynfs --mode Durable
```

```bat
tests\files\run.bat pynfs --mode Durable
```

| Harness | Command | What it runs | About |
|---|---|---|---|
| [linux-nfs](linux-nfs/README.md) | `run.sh linux-nfs` | Linux kernel client on NFS 3, 4.0, 4.1, 4.2: files, locks, S3 against NFS, `fio`, a git clone and builds, pjdfstest over the mount | 5 min a mode |
| [pjdfstest](pjdfstest/README.md) | `run.sh pjdfstest` | pjdfstest over the filesystem REST API | 3 min a mode |
| [pynfs](pynfs/README.md) | `run.sh pynfs` | The NFSv4.0, 4.1, and 4.2 server conformance suites | 75 min a mode |
| [smb](smb/README.md) | `run.sh smb` | smbtorture, `mount.cifs`, `smbclient`, Python `smbprotocol`, pjdfstest over the mount, REST against SMB | 60 min a mode |
| [snapshots](snapshots/README.md) | `run.sh snapshots` | `.snapshot` over NFS and previous versions over SMB with the kernel clients and `smbclient` | 5 min a mode |
| [failover](failover/README.md) | `run.sh failover` | Two nodes on one database: one is killed or paused under NFS and SMB clients that hold locks and write | 25 min |
| [storage-layout](storage-layout/README.md) | its own `run.sh`, against a node that runs already | The walkthroughs of [MULTIPROTOCOL_STORAGE_LAYOUT.md](../../docs/MULTIPROTOCOL_STORAGE_LAYOUT.md): rows, pieces, records, and shard files after each kind of write | 2 min |
| [warden-nfs](warden-nfs/README.md) | `run.sh warden-nfs` | Linux kernel client through Warden | see its README |
| [warden-smb](warden-smb/README.md) | `run.sh warden-smb` | `smbclient` and `mount.cifs` through Warden | see its README |

`run.sh all` runs them one after another. `run.sh` without arguments prints every option.

- **Modes.** `--mode Durable`, `Memory`, or `both` (the default). Each mode gets a new node: `compose.yaml` describes them.
- **Arguments of a harness** go after `--`: `run.sh linux-nfs --mode Memory -- --versions "4.2" --pjd-version none`.
- **Against a node of your own,** run the harness's own `run.sh` with the node's address, as its README says.
- **Results** go to `./files-results/HARNESS-MODE` (`--results` sets another place), with the node's log as `node.log`.
- **Exit status:** 0 when every run did what is expected of it, 1 when one did not, 2 on bad arguments, 3 when Docker or a
  node is not available.
- **Skipped cases** are listed with their reason: `SKIP` lines in `checks.txt` (linux-nfs), rows with the outcome `skip` in
  `results.tsv` (smb), "Not run" in `summary.txt` (pynfs), and the closing table of `run.sh` for a whole harness.
- **Names.** Containers, networks, and volumes start with `px-files-` and a number, so runs do not disturb each other. No
  port is published. Images named `px-*:local`, and the
  volumes `px-warden-*-nuget`, stay as a build cache.

## Expected failures

`pynfs`, `smb`, and `failover` compare what failed with lists in the repository. A run fails when a test that is not listed
fails, and when a listed test passes: its line must then go. Every line has a reason of one of these kinds:

- a gap of OpenNFS or OpenCIFS, with the section of the RFC or the Microsoft specification it falls short of;
- a behavior PepperX has on purpose, with the document that describes it;
- a check that holds for one server implementation only.

`linux-nfs` and `pjdfstest` do not judge pjdfstest: their READMEs compare its counts.

## By hand

Windows and macOS clients cannot run in a container. [MANUAL.md](MANUAL.md) is the checklist for them.
