# SMB through Warden checks

| File | What it is |
|---|---|
| `run.sh`, `run.bat` | Builds the image and runs the checks in one privileged container |
| `Dockerfile`, `entrypoint.sh` | The image: builds the test runner and runs the WardenSmbClients suite, which starts a node and Warden |
| `start-kdc.sh`, `krb5.conf`, `kdc.conf` | An MIT KDC in the container, with a realm for each of two tenants |
| `run-inside.sh` | The checks |

`run-inside.sh` checks `smbclient` with SMB 2.0.2, 2.1, 3.0, 3.0.2, and 3.1.1, and the Linux kernel client (`mount.cifs`)
with 2.1, 3.0, 3.0.2, and 3.1.1: write, read, append, rename, truncate, a 3 MB file, a folder of 300 files, a lock
conflict between two connections, and `rm -rf`. Then:

- an access key and an SMB password both sign in; a wrong key, an anonymous session, and SMB 1 do not
- a viewer reads and cannot create, write, rename, or delete
- the administrator reads a previous version by a time in the path, restores a file from it, cannot change it, and holds a lock on
  the live file that does not reach the version; the viewer cannot open one
- `smbclient` signs in with a ticket of the KDC (SMB 2.1, 3.0, 3.1.1), each realm reaches its own tenant only, and a principal mapped to
  nobody and a ticket for a host whose key Warden lacks are refused. The kernel client is not tried with a ticket: it asks a helper
  (`cifs.upcall`) that the kernel starts outside the container
- another tenant's share answers the same as one that does not exist
- a tenant that requires encryption, one with the default (preferred: a client set not to ask for encryption connects, and the kernel
  client encrypts without `seal`), and one that turned it off

Credentials are made for the run, stay inside the container, and are deleted with it.

Results go to `./warden-smb-results` (`checks.txt`, `suite.json`). The exit code is 0 when every check passed.
