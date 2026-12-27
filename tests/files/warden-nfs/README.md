# NFS through Warden checks

| File | What it is |
|---|---|
| `run-suite-in-linux.sh`, `.bat` | Runs the WardenNfs suite, or the suites named, in a Linux .NET SDK container. Set `PEPPERX_TEST_DB_*` for suites that need PostgreSQL. The client certificate cases need TLS 1.3, which .NET on macOS does not offer |
| `run.sh`, `run.bat` | Builds the image and runs the kernel client checks in one privileged container |
| `Dockerfile`, `entrypoint.sh` | The image: builds the test runner and runs the WardenNfsKernel suite, which starts a node and Warden |
| `run-inside.sh` | The checks |
| `start-kdc.sh`, `kdc.conf`, `krb5.conf` | An MIT KDC with a realm for each of the two tenants |
| `tls_relay.py` | RPC-with-TLS for the kernel client, one relay per identity, because Docker Desktop's kernel has no in-kernel TLS for NFS |

`run-inside.sh` checks, for v3, v4.0, v4.1, and v4.2: mount, write and read, rename, symbolic link, chmod, truncate, an
8 MiB write, listing, a lock conflict, and `rm -rf`. Then, one identity at a time: the root lists only the tenant's
containers, a viewer reads and cannot create or write, another tenant cannot mount the container, and AUTH_SYS without
TLS mounts nothing. The administrator reads `.snapshot` in each version, restores a file from it, cannot change it, and holds a
lock on the live file that does not reach the snapshot; the viewer cannot open `.snapshot`.

With tickets of the MIT KDC: v4.0, v4.1, and v4.2 with krb5, krb5i, and krb5p mount, write, and read back (a v3 mount is refused,
because the Linux client sends its MOUNT call without the ticket); two users of one
machine share a mount with a ticket each, and the viewer's cannot write; a lock conflict over NFSv4.2. A ticket of tenant A does
not open tenant B's container, nor the other way round. Refused are a ticket for a host whose key Warden does not have, one of a
principal without a user, and krb5 and krb5i where the tenant takes krb5p only.

The identities must not be mounted together. The NFSv4.1 client would send every mount through its first session
(server trunking), and the later identities would not be tested.

Results go to `./warden-nfs-results` (`checks.txt`, `suite.json`, `relay-*.log`, `gssd.log`). The exit code is 0 when every check
passed.
