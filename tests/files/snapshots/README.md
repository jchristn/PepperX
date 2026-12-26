# Snapshots with real clients

| File | What it is |
|---|---|
| `run.sh`, `run.bat` | Builds the image and runs the checks in one privileged container against a node that runs already |
| `Dockerfile` | Debian with the NFS and SMB kernel client tools, `smbclient`, and Python |
| `run-inside.sh` | The checks |
| `versions.py` | Asks for the previous versions of an open file through the kernel client's `FSCTL_SRV_ENUMERATE_SNAPSHOTS` |

The node needs NFS, SMB, and REST without credentials. `run.sh` without arguments uses the default ports of the Docker host;
`run.sh -h` lists the options.

- **NFS** v3, v4.0, v4.1, and v4.2: `.snapshot` is reached by name and in no listing, old content beside live content, hard links,
  symbolic links, modes, distinct inode numbers, `find`, `cp`, and `cp -r`, every kind of change refused, and a lock on the live file
  that does not reach the snapshot (not v3, which is mounted with `nolock`).
- **SMB** 2.1, 3.0, and 3.1.1 with `mount.cifs`: the list of versions, reading and copying back with `@GMT-` paths, changes refused,
  and the same lock check.
- **A snapshot deleted under a reader** is gone for both, and the other one stays.
- **Known gaps** are reported as `GAP` and fail nothing: `mount.cifs -o snapshot=`, `smbclient` with an `@GMT-` path, and
  `smbclient allinfo`. They need OpenCIFS to pass the time of a create request to its host and to answer a query for the alternate
  name.

The script makes its own container, share, export, and snapshots, and removes them.

Results go to `./snapshots-results/checks.txt`. The exit code is 0 when no check failed.
