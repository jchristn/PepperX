# Files: NFS and SMB

Since 0.7.0 every container is also a folder tree that file clients can mount: Linux, macOS, and Windows over SMB, and Linux and macOS
over NFS. There is one copy of the data. A report saved on a mounted drive is an S3 object, and an object that an application
uploads is a file on the drive.

This page explains the model, turns the protocols on in the Docker stacks, and says what to expect. Each protocol has a reference:

| Document | For |
|---|---|
| [NFS.md](NFS.md) | NFS on a controller: exports, mounting, users and mode bits, locks, failover, settings |
| [SMB.md](SMB.md) | SMB on a controller: accounts, shares, connecting, durability, locks, settings |
| [WARDEN_NFS.md](WARDEN_NFS.md), [WARDEN_SMB.md](WARDEN_SMB.md) | The same through PepperX.Warden, with tenants, credentials, and roles |
| [FILESYSTEM_API.md](FILESYSTEM_API.md) | The folder tree over REST, WebSockets, and MCP |
| [ARCHITECTURE.md](ARCHITECTURE.md#files-nfs-smb-and-the-filesystem-api) | How it is built, in diagrams |
| [MULTIPROTOCOL_STORAGE_LAYOUT.md](MULTIPROTOCOL_STORAGE_LAYOUT.md) | What each read and write does to rows, extents, and storage nodes, and what protects the data |

## Contents

- [The model](#the-model)
- [Which protocol](#which-protocol)
- [Turn it on](#turn-it-on)
- [Through Warden](#through-warden)
- [What each protocol sees, and when](#what-each-protocol-sees-and-when)
- [Limits](#limits)
- [Clients](#clients)
- [Several controllers](#several-controllers)
- [Security](#security)
- [Benchmarks](#benchmarks)
- [Troubleshooting](#troubleshooting)

## The model

| Files | Objects |
|---|---|
| An NFS export or SMB share | A container, or a folder in it |
| The file `reports/2026/q1.csv` | The object with the key `reports/2026/q1.csv` |
| A folder | Exists when a key is below it, or when it was created |
| A rename | The same object under another key. No data moves, for a folder either |
| A file's owner, mode, and times | Attributes of the object, kept on every protocol |
| A Redis hash, list, or other structured value | Listed as a file, and cannot be opened as one |

Every key therefore has to be a possible file path: no empty parts, no `.` or `..`, no part over 255 bytes. Every protocol refuses other keys,
and the upgrade to 0.7.0 renames the ones it finds ([Key renames](REST_API.md#key-renames)).

## Which protocol

| | NFS | SMB |
|---|---|---|
| Suits | Linux servers and applications, build machines | People's desktops, Windows, mixed offices |
| Who the client is, on a controller | Its network address. The user IDs it sends are believed | An account with a password |
| Who the client is, through Warden | A client certificate registered on a credential | An access key, a user's SMB password, or a [Kerberos ticket](WARDEN_SMB.md#kerberos) |
| Encryption | Optional (RPC-with-TLS), on Linux clients that support it | On by default from SMB 3.0 |
| After a controller fails | The client goes on. Locks can be reclaimed, if it moves late enough | The client reconnects and opens its files again |

Both can serve one container at once, and respect each other's locks and share modes ([one exception](SMB.md#opens-locks-oplocks-and-leases)
is the Linux SMB client's cache).

## Turn it on

Both protocols are off by default. These steps are for `docker/compose.yaml`, which runs several controllers behind Switchboard. They need
server images of version 0.7.0 or later, or [a local build](../docker/README.md#running-a-local-build): earlier images ignore the settings.

1. In `docker/.env`:

   ```dotenv
   PEPPERX_NFS_ENABLED=true
   PEPPERX_SMB_ENABLED=true
   PEPPERX_SMB_ACCOUNT_KEY=<the output of: openssl rand -base64 32>
   ```

2. In `docker/compose.yaml`, uncomment the ports of the `switchboard` service that you need:

   | Port | For |
   |---|---|
   | 2049 | NFS. The only port NFSv4 needs |
   | 20048, 32803, 111 | NFSv3 as well: mounting, locks, and port lookup |
   | 445 | SMB |

3. `docker compose up -d`. A controller's log then has a line for each protocol, such as `NFS listening on 0.0.0.0:2049` and `SMB listening on *:445`.

4. Create a container, then an export or a share. `10.0.4.0/24` stands for your clients' network:

   ```bash
   PX=http://127.0.0.1:8000
   curl -X PUT $PX/v1.0/containers -H 'Content-Type: application/json' -d '{"Name":"team"}'

   # NFS. Root on a client is root in this export; see "Users, squash, and mode bits" in NFS.md
   curl -X POST $PX/v1.0/admin/nfs/exports -H 'Content-Type: application/json' \
     -d '{"Name":"team","ContainerName":"team","ClientNetworks":["10.0.4.0/24"],"Squash":"None"}'

   # SMB. ClientNetworks is the compose network, not the clients': see below
   curl -X POST $PX/v1.0/admin/smb/accounts -H 'Content-Type: application/json' -d '{"Name":"alice","Password":"<12 characters or more>"}'
   docker network inspect pepperx_pepperx -f '{{(index .IPAM.Config 0).Subnet}}'
   curl -X POST $PX/v1.0/admin/smb/shares -H 'Content-Type: application/json' \
     -d '{"Name":"team","ContainerName":"team","ClientNetworks":["<that subnet>"]}'
   ```

   The dashboard does the same under **System > File sharing**. A new share or export reaches the other controllers within 30 seconds
   (a third of `Files.LockLeaseSeconds`). Until then a client may be told that it does not exist.

5. Connect a client:

   ```bash
   sudo mount -t nfs -o vers=4.2 files.example.com:/team /mnt/team
   sudo mount -t cifs //files.example.com/team /mnt/team -o username=alice,vers=3.1.1,iocharset=utf8
   ```

**Client addresses.** Which addresses `ClientNetworks` has to name depends on what a controller sees:

- **NFS** through Switchboard shows each client's own address, because Switchboard passes it on in a PROXY protocol header.
- **SMB** on a controller has no PROXY protocol in this version (Warden's SMB has, see [WARDEN_SMB.md](WARDEN_SMB.md#settings)). Behind Switchboard every SMB client has Switchboard's address, so a share must
  admit the compose network, and cannot tell clients apart. Restrict who reaches port 445 with a firewall.
- **Docker Desktop** (macOS, Windows) hides the addresses of clients that come in through a published port. In tests on macOS they all
  appeared as one address: `192.168.65.1`, or the gateway of the compose network (such as `192.168.176.1`). An export has to admit that
  address. A controller's log names it when it refuses a share (`SMB connect to share team from 192.168.65.1 refused`) or an NFS client
  (`NFS access to /team refused for 192.168.65.1: not in client networks 10.0.4.0/24`, for NFSv4 once in 5 minutes for each client and export).
  An NFSv4 client itself only sees `No such file or directory`.

**Other host ports.** `docker/.env` can move the host side of each port. NFSv4 and SMB clients then name the port (`-o port=`). NFSv3
clients ask rpcbind, which answers with the ports inside the stack, so keep the standard numbers for NFSv3. Windows before
Windows 11 24H2 uses only 445 for SMB; the macOS Finder takes `smb://host:port/share`. The dashboards' Connect pages show the host ports.

**The other stacks.** `compose.single.yaml` and `compose.memory.yaml` read the same settings in `docker/.env`. The ports are commented out in
their `node` service, and `PEPPERX_SINGLE_NFS_PORT`, `PEPPERX_MEMORY_SMB_PORT`, and so on move them. All stacks use the same standard numbers, so
only one stack on a host can have them. There is no Switchboard in these two, so shares name the clients' own networks. Without Docker, set
`Nfs.Enabled` and `Smb.Enabled` in `pepperx.json`.

## Through Warden

With `docker/compose.warden.yaml`, Warden serves NFS and SMB itself, and the controllers' own listeners stay off. The export or share is the
tenant's container name, and roles decide what a client may do.

1. In `docker/.env`, set `WARDEN_NFS_ENABLED=true`, `WARDEN_SMB_ENABLED=true`, and `WARDEN_FILES_HOSTNAMES` to the name clients connect to.
2. For NFS, make a server certificate for that name. Put `server.pem` and `server.key` in `docker/warden/certs`, readable by the
   container's user, and set:

   ```dotenv
   WARDEN_NFS_TLS_CERTIFICATE=/app/certs/server.pem
   WARDEN_NFS_TLS_KEY=/app/certs/server.key
   ```

3. In `docker/compose.warden.yaml`, uncomment the ports of the `edge` service, and for NFS the `warden/certs` volume of the `warden` service.
4. `docker compose -f compose.warden.yaml up -d`.
5. Each tenant turns the protocols on for itself, and gives its credentials a certificate (NFS) or uses their access keys (SMB):
   [WARDEN_NFS.md](WARDEN_NFS.md#turn-it-on), [WARDEN_SMB.md](WARDEN_SMB.md#turn-it-on).

NFS through Warden needs a client that can present a certificate (`xprtsec=mtls`), which today means Linux 6.5 or later with `tlshd`. Use SMB for
macOS and Windows.

## What each protocol sees, and when

| A change made over | Is seen |
|---|---|
| S3, REST, RESP, WebSockets, MCP | By NFS and SMB as soon as the client asks the server again. Clients cache for a while by themselves |
| NFS | By every other protocol once the client commits (`fsync`) or closes the file |
| SMB | By every other protocol once the client flushes or closes the file |

- **Writes are buffered.** Until a commit, flush, or close, the bytes are in the memory of one controller, for at most about 5 seconds
  (`Files.WriteBackMaxAgeMs`). After it they are as safe as an S3 upload.
- **When a controller stops before a commit,** an NFS client notices and sends the bytes again. An SMB client does not, as with a Windows
  server. For applications that never flush, turn on `WriteThroughAlways` for the share.
- **Small changes are small.** Writing 4 KiB in the middle of a large file stores 4 KiB, not the file.
- **Versions.** In a container with versioning, one save adds one version, not one for each write
  ([STORAGE.md](STORAGE.md)).
- **Deleting an open file** removes its name at once. Whether clients that have it open can go on reading it depends on who deleted it and on
  versioning ([STORAGE.md](STORAGE.md#unlink-while-open), [NFS.md](NFS.md#filehandles)).
- **Locks and share modes** hold across controllers and between NFS and SMB. S3, RESP, and the object routes also respect share modes: they are
  refused while a client has the file open without sharing it.
- **Snapshots** appear as a hidden `.snapshot` folder over NFS, and as previous versions over SMB. The Previous Versions tab of
  Windows has not been tried yet ([SMB.md](SMB.md#previous-versions)).

## Limits

| Limit | Value | Setting |
|---|---|---|
| File size | 5 GiB | `Storage.MaxObjectBytes` |
| Whole path | 1024 bytes | `Storage.MaxKeyBytes`, up to 2048 |
| One name | 255 bytes | |
| Names of one file (hard links) | 65000 | `Files.MaxLinkCount` |
| Symbolic links in one path | 40 | `Files.MaxSymlinkDepth` |
| Uncommitted writes on one controller | 256 MiB, then writers wait | `Files.WriteBackMaxBytes` |
| Connections to one controller | 1024 for each protocol | `Nfs.MaxConnections`, `Smb.MaxConnections` |

Not supported: Kerberos (except through Warden, over [NFS](WARDEN_NFS.md#kerberos) and [SMB](WARDEN_SMB.md#kerberos)), NFS write delegations, extended attributes, Windows named streams and access control lists, and SMB 1. The references list every gap: [NFS](NFS.md#known-gaps), [SMB](SMB.md#what-is-not-supported).

## Clients

| Client | NFS | SMB |
|---|---|---|
| Linux | v3, v4.0, v4.1, v4.2. Prefer `vers=4.2` | `mount.cifs`, `smbclient`. Give `iocharset=utf8` |
| macOS | v3 and v4.0 with `mount_nfs`. Over v4.0, locks can be [lost after 300 seconds](NFS.md#locks-opens-and-grace) of only reading and writing | Finder and `mount_smbfs` |
| Windows | Not covered here | Explorer and `net use`, on port 445 only |

The Linux clients are tested automatically. The checks for Windows and macOS are done by hand and are listed in
[`tests/files/MANUAL.md`](../tests/files/MANUAL.md). For Windows and macOS users, create containers with `"NameCase": "Insensitive"`, so that
names behave as those systems expect.

The dashboard's **Connect** page writes the command for your container, with your ports and names.

## Several controllers

Switchboard sends each NFS client to a controller chosen by the client's address, so it finds the same one again after a reconnect. SMB connections
go to the controller with the fewest. [HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#nfs-and-smb) has the configuration.

**When a controller stops, Switchboard moves its clients at once.** Files stay available and nothing committed is lost. What happens to locks differs:

- **SMB** clients lose their open files whatever the balancer does. Moving at once is right for them.
- **NFSv4** clients that hold locks lose them, and Linux answers further writes to those files with an I/O error. A client could keep its locks
  only by arriving 120 to 150 seconds after the failure, and Switchboard 7.6 has no setting for that. If your applications depend on locks over NFS, use
  a proxy that waits, such as the tested HAProxy example in [NFS.md](NFS.md#several-nodes-and-failover).

- **NFSv3** clients that hold locks are told to take them again in the grace period, if they run rpcbind and `rpc.statd`, the
  controllers can reach both, and `PEPPERX_NFS_SERVER_HOSTNAMES` names the address they mount
  ([NFS.md](NFS.md#several-nodes-and-failover)). Linux reports its own restart over UDP, which Switchboard does not pass on.

A planned restart with `rolling-restart.sh` costs clients their locks too, one controller at a time. So does scaling: when the number of
controllers changes, some NFS clients that reconnect are sent to another one.

Behind Warden, the balancing is between Warden replicas. Each replica keeps its NFS and its SMB traffic on one controller until that one
cannot be reached.

## Security

- **A controller trusts NFS clients.** It checks the client's address against the export and believes the user IDs it sends. Export
  only to networks where you control the machines, and keep the default `Squash` of `Root` unless root on every client may be root in the export.
- **SMB accepts any user name and password by default,** and those sessions are neither signed nor encrypted. With `Smb.AllowGuest` false it takes accounts only, signs every session, and encrypts SMB 3. SMB 2 is signed only: set `Smb.MinDialect` to `3.0`
  to refuse it.
- **Set `PEPPERX_SMB_ACCOUNT_KEY`** before you create accounts. Without it, the key that protects the stored password hashes is in the database beside them.
- **Mode bits** apply to NFS on a controller. SMB decides by share and account.
- **The other ports are still open.** Whoever reaches a controller's REST port can read every file and create exports. Do not publish it to the
  networks you serve files to.
- **Through Warden** no client is trusted by address: NFS needs a registered certificate, SMB an access key or password, every operation needs a role, and
  refusals are audited. Use Warden wherever you do not control the clients.
- Do not publish either protocol to the internet.

## Benchmarks

<!-- FP17: benchmark results go here. No numbers before they are measured. -->

Benchmarks of NFS and SMB have not been run yet. This section will hold their results and the way they were measured.

## Troubleshooting

| What you see | Likely cause |
|---|---|
| NFS mount: `access denied by server` (v3), or `No such file or directory` (v4) | The client's address is not in the export's `ClientNetworks`, or there is no such export. v4 hides exports a client may not mount. Look at the address the controller sees ([Client addresses](#turn-it-on)) |
| NFS mount: `Connection refused`, or a connection that closes at once | The port is not published, or `Nfs.Enabled` is off behind a published port |
| NFSv3 mount hangs or fails, NFSv4 works | 20048, 32803, or 111 is not published, or moved to another number |
| NFS: mounted, but `Permission denied` on writing | The top folder of a new container belongs to user 0, and root is squashed by default ([NFS.md](NFS.md#turn-it-on)) |
| SMB: a share you just created does not exist (`mount error(2)`) | The controller the client reached has not heard of it yet. Wait 30 seconds |
| SMB: refused with the right password | The share does not admit Switchboard's address, or does not list the account. The controller logs the reason |
| SMB: `mount error(79)` | The client's kernel lacks `nls_utf8` ([SMB.md](SMB.md#connect-a-client)) |
| Accented names are garbled on Linux over SMB | The mount lacks `iocharset=utf8` |
| I/O errors on locked files after a controller stopped | The NFS client moved before the grace period ([Several controllers](#several-controllers)) |
| Through Warden: NFS `No such file or directory` | No certificate, one that is not registered, or a tenant that has NFS off |
