# NFS

A PepperX node serves containers over NFS v3, v4.0, v4.1, and v4.2, on top of the same model as REST, S3, RESP,
WebSockets, MCP, and the filesystem API (archive/FILE_PROTOCOLS_PLAN.md FP7). A file written over NFS is an object over S3 and
REST once it is committed or closed. An object written over S3 is a file over NFS at once. NFS is off by default.

The server is [OpenNFS](https://github.com/jchristn/OpenNFS) 0.4.0 over PepperX's namespace, file data, and file state
services. NFS works in both modes. In Durable mode every node of a cluster serves the same exports, filehandles, and
locks.

[FILES.md](FILES.md) is the overview, with the steps for the Docker stacks.

## Contents

- [Turn it on](#turn-it-on)
- [Exports](#exports)
- [Mounting](#mounting)
- [Users, squash, and mode bits](#users-squash-and-mode-bits)
- [Data and COMMIT](#data-and-commit)
- [Locks, opens, and grace](#locks-opens-and-grace)
- [Delegations](#delegations)
- [Snapshots](#snapshots)
- [Filehandles](#filehandles)
- [TLS](#tls)
- [Behind a load balancer (PROXY protocol)](#behind-a-load-balancer-proxy-protocol)
- [Several nodes and failover](#several-nodes-and-failover)
- [Settings](#settings)
- [Analytics and telemetry](#analytics-and-telemetry)
- [Memory mode](#memory-mode)
- [Known gaps](#known-gaps)
- [Testing](#testing)

## Turn it on

1. Set `Nfs.Enabled` to `true` (or `PEPPERX_NFS_ENABLED=true`) and restart the node.
2. Create an export: `POST /v1.0/admin/nfs/exports` (below), or use the dashboard's **NFS exports** page.
3. Mount it from a client: `mount -t nfs -o vers=4.2 node:/name /mnt/name`. The dashboard's **Connect** page shows the command for
   Linux, macOS, and Windows with this node's ports and versions, and the line for `/etc/fstab`.

A new container's top folder belongs to user 0 unless the container was created with another default owner, so other users can read but
not write. Set the owner under Files when you create the container, or in the folder's details in the container's Files tab.

When it starts, the node logs every port and version it serves, for example:
`NFS listening on *:2049 (versions 3, 4.0, 4.1, 4.2, TLS off); MOUNT on 20048, NLM on 32803, rpcbind on 111`.

## Exports

An export makes one folder of a container available to the clients in a list of networks. Clients mount it as
`host:/{Name}`. Exports are stored in the metadata database, so every node of a cluster serves the same ones.

| Field | Meaning |
|---|---|
| `Name` | What clients mount. 1 to 64 letters, digits, `.`, `_`, or `-`, with single `/` between parts (`team/docs`). Unique ignoring case. One export's name cannot be a parent of another's (`team` and `team/docs`), because v4 clients walk names part by part |
| `ContainerName` | The container |
| `Path` | The folder, empty for the root. The export follows the folder by object ID, so renaming the folder keeps the export |
| `ClientNetworks` | 1 to 64 CIDR ranges, IPv4 or IPv6. A bare address means one host. MOUNT refuses any other client with `MNT3ERR_ACCES`, and every NFS request checks again (`NFS3ERR_ACCES`, `NFS4ERR_ACCESS`) |
| `ReadOnly` | Clients may read but change nothing (`NFS3ERR_ROFS`, `NFS4ERR_ROFS`) |
| `Squash` | `Root` (default), `All`, or `None`. See below |
| `AnonymousUid`, `AnonymousGid` | Who squashed and AUTH_NONE callers act as. Default 65534 |
| `RequireTls` | Refuse clients that do not use RPC-with-TLS. Needs an `Nfs.Tls` certificate |

Routes. All of them are system-only under Warden, because an export grants access under AUTH_SYS, outside Warden's
credentials.

| Method and path | What it does |
|---|---|
| `GET /v1.0/admin/nfs/exports?container=&prefix=&maxResults=&skip=&continuationToken=` | List exports |
| `POST /v1.0/admin/nfs/exports/enumerate` | The same list, with the query in the body |
| `POST /v1.0/admin/nfs/exports` | Create an export. Answers `201` with the export and its `Warnings` |
| `GET /v1.0/admin/nfs/exports/{id}` | Read an export |
| `PUT /v1.0/admin/nfs/exports/{id}` | Replace an export. Answers `200` with `Warnings` |
| `DELETE /v1.0/admin/nfs/exports/{id}` | Delete an export. Answers `204` |

Create and replace answer with warnings for these cases:

- A network admits any address (`0.0.0.0/0` or `::/0`).
- `Squash` is `None`.
- NFS is off on the node that answered.

Errors use the usual body, with `Context.Field` naming the field at fault:

| Status and error | When |
|---|---|
| `400 BadRequest` | A name, network, or anonymous ID is malformed |
| `404` | No such container or folder |
| `409 NotADirectory` | The path is a file |
| `409 Conflict` | The name is taken or nests with another export's, or `RequireTls` is set but there is no certificate |

The same operations exist over WebSockets (`NfsExportList`, `NfsExportCreate`, `NfsExportRead`, `NfsExportUpdate`,
`NfsExportDelete`), in the three SDKs, in the Postman collection's **File sharing** folder, and in OpenAPI.

Changes reach every node within a few seconds. Narrowing an export's networks refuses clients that are already mounted
on their next request. Deleting a container deletes its exports.

## Mounting

NFSv4 needs only port 2049. Use `vers=4.2`, or 4.1: over v4.0 a client that only reads and writes for more than 300 seconds can lose its
locks ([Known gaps](#known-gaps)).

```bash
mount -t nfs -o vers=4.2 node:/team/docs /mnt/docs
mount -t nfs -o vers=4.1 node:/team/docs /mnt/docs
mount -t nfs -o vers=4.0 node:/team/docs /mnt/docs
```

v4 clients see a root that joins the exports. `mount node:/ /mnt` lists every export the client's address may mount.

NFSv3 also uses MOUNT (port 20048) and, for locks, NLM (port 32803). The node runs an rpcbind listener on port 111 by
default, where clients look those ports up, so a plain mount works:

```bash
mount -t nfs -o vers=3 node:/team/docs /mnt/docs
```

Turn the node's rpcbind off (`Nfs.RpcBindPort` 0) when the host runs its own. The node also serves without it when
it cannot bind port 111, and logs a warning saying so. Clients then name the ports themselves:

```bash
mount -t nfs -o vers=3,port=2049,mountport=20048,nolock node:/team/docs /mnt/docs
```

`nolock` keeps locks local to the client. Without rpcbind, Linux's lock manager cannot find NLM.

NFS uses TCP only.

## Users, squash, and mode bits

NFS clients send AUTH_SYS credentials: a uid, a gid, and supplementary groups. The node does not verify them, so the
export's client networks are the only access control. Treat an export like a classic NFS server export on a trusted
network.

Squash maps credentials before any check:

| Squash | Effect |
|---|---|
| `Root` | uid 0 acts as `AnonymousUid` and `AnonymousGid`. Everyone else keeps their ids |
| `All` | Everyone acts as `AnonymousUid` and `AnonymousGid` |
| `None` | Credentials are used as sent. Root on a client is root in the export |

AUTH_NONE callers always act as the anonymous ids.

With `Files.EnforceModeBits` on (the default, a live setting), the node checks each object's owner, group, and mode:

- **Read, write, search:** reading a file needs r, writing needs w, and looking up names in a folder needs x on the
  folder. Creating, removing, or renaming needs w and x on the folder.
- **Sticky folders:** in a folder with the sticky bit (1777), only the owner of an entry, the owner of the folder, or
  root may remove or rename the entry.
- **chmod, chown, times:** only the owner or root may chmod, or set explicit times. Only root may change the owner. The
  owner may change the group to one of their own groups. chown clears setuid and setgid.
- **New entries:** they belong to the caller. A new entry takes the folder's group when the folder has setgid, and a
  new folder inherits setgid.
- **Root:** uid 0, after squash, passes every check.
- **Open files:** like a local filesystem, the owner of an open file keeps reading and writing it after a chmod that
  would refuse a new open.

With `Files.EnforceModeBits` off, every request that reaches the namespace is allowed.

The node answers ACCESS by the same rules, and an NFSv4 open the caller may not make is refused at the open. What only the owner or
root may do is refused with `NFS3ERR_PERM` or `NFS4ERR_PERM` ("Operation not permitted"), the rest with `NFS3ERR_ACCES` or
`NFS4ERR_ACCESS` ("Permission denied"). Linux keeps an answer to ACCESS until the file's attributes change or its attribute cache
ends, so a new right can take a few seconds to show.

Owners and groups are numeric. NFSv4 sends them as `uid@domain` or as bare numbers, and the node accepts both.
Objects written over REST or S3 belong to uid 0 and gid 0, with mode 0644 for files and 0755 for folders.

## Data and COMMIT

- **Writes:** an NFS write goes through the node's write-back buffer. An UNSTABLE write is answered at once, a later
  COMMIT makes it durable, and a FILE_SYNC write is durable before it is answered.
- **Write verifier:** it changes when the node restarts, so a client resends uncommitted writes after a restart, as
  NFS requires.
- **Other protocols:** they see an NFS write once it is committed, or once the file is closed. NFS sees writes made
  over every other protocol at once.
- **Times and size:** a file's mtime, ctime, and size reflect uncommitted writes to NFS clients.
- **Folder times:** a folder's mtime and ctime change when an entry is created, linked, removed, or renamed in it,
  the container's root folder included; the root also takes chmod, chown, and times. When S3, REST, RESP, WebSockets, or MCP
  adds or removes a name, the folder's times move within about 50 ms, so a client that revalidates its cached listing sees it.
- **Change attribute and fileid:** the v4 change attribute comes from the object's change time, which always moves
  forward for a folder, also when controllers' clocks differ a little. The fileid is the
  object ID, so it is stable across nodes and restarts.

## Locks, opens, and grace

- **One lock table:** v3 locks (NLM) and v4 opens, share reservations, and byte-range locks are kept in the file state
  service. In Durable mode that is PostgreSQL, so a lock taken through one node conflicts with a lock taken through
  any other node, and with a lock taken over the filesystem API.
- **With SMB:** NFS and SMB locks on the same bytes conflict, and so do opens: an SMB open that shares nothing refuses an NFSv4
  open, and an NFSv4 open that denies writes refuses an SMB writer. NFSv3 has no opens, so share modes do not stop it.
- **With objects:** S3, RESP, and the object routes are refused what an open does not share
  ([Share modes](FILESYSTEM_API.md#reading-and-writing-bytes)).
  During a grace period SMB clients cannot lock bytes that an NFS client may still reclaim.
- **With Warden:** the NFS and SMB servers of [Warden](WARDEN_NFS.md) keep their locks and opens in the same place.
- **Leases:** each node holds a lease on its NFS state, `Files.LockLeaseSeconds`. The v4.1 and v4.2 lease clients see is the
  same value, clamped to 10 to 3600 seconds. The v4.0 lease is always 300 seconds. A v4.0 client that only reads and writes for longer
  than that, with no open, close, or lock in between, loses its locks and gets `EIO`: the server does not count a read or write as a
  sign of life, and Linux expects it to. Mount v4.1 or v4.2 for programs that hold a lock for long.
- **Grace:** a node that stops renewing loses its lease `Files.LockLeaseSeconds` after its last renewal, and within a third of
  the lease after that another node notices. The cluster then stays in a grace period for `Nfs.GracePeriodSeconds` (default 90). During it, new locks are refused (`NLM4_DENIED_GRACE_PERIOD`,
  `NFS4ERR_GRACE`). The failed node's clients may reclaim exactly the locks they held, through any node. When it ends,
  whatever was not reclaimed is released. It ends early once every client has said it is done, which only v4.1 and v4.2
  clients do: a v3 or v4.0 client with something to reclaim keeps it going to the end.
- **A client's own lease:** an NFSv4 client that goes silent loses its state when its lease ends. Because its node may be the one
  that failed, other nodes keep that state until the node's next lease renewal, up to a third of `Files.LockLeaseSeconds` more.
- **Restarts:** a node that restarts while it still has state begins a grace period for its own clients.
- **A lapsed lease:** a node that runs but cannot reach the database for as long as its lease loses it too. When it notices, at
  its next renewal, it logs a warning, closes its NFS connections, and starts its listeners again, so its clients reclaim their
  locks as after a restart.

### A client that vanished

An NFSv4 client renews a lease, so what it held is released soon after it is gone. An NFSv3 client has no lease: its locks stay until
it unlocks. After a restart of its machine the client says so through NSM, and the node then releases them. **Linux says it over UDP
only**, which the node hears with `Nfs.EnableNsmUdp`. That is off by default because of its risk: a UDP packet can carry any sender's
address, so whoever reaches the port and knows a client's name and address can make the node release that client's locks while
the client goes on as if it held them. Turn it on only where no untrusted machine reaches the port. Otherwise an
administrator releases the locks. There is no time limit, because a server cannot tell a client that is gone from one that is quiet.

1. Open **Open files and locks** in the dashboard, or `GET /v1.0/admin/files/holds?protocol=Nfs`. It shows the client, the file, the
   ranges, and since when.
2. Make sure that the client is gone. One that is still running goes on as if it held the lock and may damage the file.
3. Release the lock, or everything of the client.

What clients see and how it works: [REST_API.md](REST_API.md#open-files-and-locks).

## Delegations

A read delegation lets an NFSv4 client read and reopen a file from its own cache without asking the node. A client gets one when it opens a
file to read and nobody, on any node and over any protocol, has the file open to write, denies others to read it, caches writes to it
(an SMB lease or oplock), or holds an exclusive lock on it. There is nothing to turn on. NFSv3 has no delegations.

The node must be able to call the client back, and checks that before it gives out the first one:

- **v4.1 and v4.2** use the connection the client made, so NAT and load balancers do not matter.
- **v4.0** has the node connect to the address the client names. Behind NAT, a firewall, or a load balancer that address often leads nowhere. The
  client then gets no delegations and works as without them.

### What takes a delegation back

Before one of these is answered, the client is asked to return its delegation, whichever node it is connected to:

- a write, truncation, delete, or rename of the file, or a change of its attributes or metadata, over NFS, SMB, S3, REST, RESP (`MULTI` and scripts
  included), WebSockets, MCP, or the filesystem API; a restore or rollback. A renamed or removed folder counts for every file in it;
- an open to write or one that denies reads, and an exclusive lock, over NFS, SMB, or the filesystem API;
- a change or removal of the export, in the background.

Reads take nothing back. The change waits for `Files.RecallTimeoutSeconds` (15) at most. After that the node revokes the delegation, logs
`Revoked delegation on object ...`, and goes on. So once a change is answered, no client that follows the protocol reads the old data from its cache.

- **An unresponsive client.** One that is alive and does not answer may show old data until its own node ends the delegation too, one client lease
  after the recall: `Files.LockLeaseSeconds` (90) for v4.1 and v4.2, 300 seconds for v4.0. A client that is cut off stops trusting its delegations when its
  lease ends.
- **Two NFSv4 clients of one node.** An open to write is answered `NFS4ERR_DELAY`, and the client tries again, until the delegation is back.
  If its holder does not answer, that lasts until the holder's lease ends, not `Files.RecallTimeoutSeconds`.
- **Expiry.** A file that expires is gone before its client can answer, so the client is told and nothing waits.
- **UNSTABLE writes** take back the delegations of the writer's own node at once, and those of other nodes when they are committed, which is when
  others can see them.
- **A node that dies** takes its delegations with it when its lease ends. A client that reclaims its open on another node returns the
  delegation that came with it, because the file may have changed meanwhile.
- **A new export** gives out none in its first 2 seconds, until every node has learned of it (Durable mode).
- **What it costs.** A write to a container without an export or share sends nothing more to the database. In a container with either, or both,
  it sends two more statements.
- **Rolling upgrades.** A node of an earlier version takes nothing back. Upgrade every node before relying on it.

## Snapshots

Every folder has a `.snapshot` folder with the container's [snapshots](SNAPSHOTS.md), by name, read-only:

```sh
ls /mnt/shop/.snapshot                              # nightly-2026-12-23  nightly-2026-12-24
cp /mnt/shop/reports/.snapshot/nightly-2026-12-23/q1.csv /mnt/shop/reports/
```

- **Finding it.** `.snapshot` is not in listings, so `ls -a`, `cp -r`, `rm -r`, and backup tools pass it by. Open it by name. A new
  or deleted snapshot shows within a second, plus the client's own attribute cache.
- **Renamed folders.** A folder is found by its object ID. One renamed since the snapshot shows its old content, and another folder
  that had the same name then is not shown. An export of a folder shows only that folder, as it does live.
- **Folders without their own snapshots.** Some folders have an empty `.snapshot`, though the snapshots of a folder above them hold
  their files: for snapshots taken before this version or rebuilt from storage, folders that were not made explicitly; in Memory mode,
  folders that exist only because of the keys under them, until a file client or the filesystem API opens them.
- **A real `.snapshot`.** One that another protocol made is shown instead of the snapshots, for that folder. NFS clients cannot make,
  rename to, or link to the name while `Nfs.SnapshotDirectory` is on.
- **Writes** are refused with `NFS3ERR_ACCES` or `NFS4ERR_ACCESS`. Read-only file systems normally answer "read-only file system";
  OpenNFS gives the node no way to say so for one folder.
- **Permission.** A client needs what it needs on the live folder: the export, its networks and squash, and search permission on the
  folder. Inside, the owner and mode bits of the time of the snapshot apply. A later `chmod` of the live file does not reach into
  a snapshot.
- **Handles and file IDs.** Handles work on every node and across restarts. A file in a snapshot has another file ID than the live
  file and than itself in another snapshot, and names of one hard-linked file share theirs. A symbolic link holds its target as it
  was, so an absolute one leads to live files.
- **A snapshot that goes.** When it is deleted or expires, what clients had open in it answers `NFS3ERR_STALE` or `NFS4ERR_STALE`
  within about a second.
- **Opens and locks.** A file in a snapshot has its own. They hold between its readers, on every node and through Warden, and never
  meet those of the live file, of the same file in another snapshot, or of an SMB client that reads the snapshot. A lock
  held when the snapshot goes ends with its client, as on a removed file.
- **Clones.** The snapshot a clone keeps for itself is not shown.

`Nfs.SnapshotDirectory` turns this off, live.

## Filehandles

- **What a handle names:** an NFS filehandle names an export by ID and an object by ID. It carries an HMAC tag, so
  clients cannot forge one.
- **Where handles work:** a handle works on every node of a cluster and keeps working across restarts, renames of the
  object, and renames of the export.
- **Stale handles:** a handle for a removed object answers `NFS3ERR_STALE` or `NFS4ERR_STALE`.
- **Removed while open:** a file that an NFSv4 client holds open keeps working by its handle after an NFS client of the same
  node removes it or renames another file over it. It can be read, written, and closed, and goes at the last close. When
  another node or another protocol removes the name, the handle is stale at once.
- **The secret:** the HMAC secret is generated on first start and kept in the metadata database (`nfs_server`), so
  every node shares it. You can supply your own with `PEPPERX_NFS_FILE_HANDLE_SECRET`: base64 of 32 bytes, set only
  from the environment. Changing the secret makes every handle stale.
- **Memory mode:** there is no database, so the secret is per process unless you set it. Handles then go stale when
  the node restarts.

## TLS

RPC-with-TLS (RFC 9289) encrypts NFS traffic. It does not map identities.

1. Set `Nfs.Tls.PemCertificateFile` and `Nfs.Tls.PemPrivateKeyFile`. Clients can then upgrade with
   `mount -o xprtsec=tls`.
2. To refuse clients without TLS everywhere, set `Nfs.Tls.Required`. To refuse them for one export, set that export's
   `RequireTls`.

TLS is TLS 1.3 only, as the RFC requires. .NET on macOS does not offer it, so a node on macOS cannot serve NFS over TLS.

## Behind a load balancer (PROXY protocol)

Set `Nfs.ProxyProtocol.Enabled` and list the load balancers in `Nfs.ProxyProtocol.TrustedProxies` (CIDR). The node then
reads a PROXY v1 or v2 header on each connection from those addresses. Exports' client networks, logs, and analytics
then see the client's address, not the load balancer's. Connections from other addresses are served as they are, under
their own address, and a header from them ends the connection. This covers the NFS, MOUNT, NLM, and NSM ports. A trusted load balancer
that sends no header is served under its own address.

## Several nodes and failover

Every node serves every export with the same handles, so a client whose address leads to another node goes on where it was.
Give clients a floating address: a virtual IP, or a TCP proxy, that leads all four ports (2049, 20048, 32803, and 111) to one
node, and to another one when that node is dead. `tests/files/failover/haproxy.cfg` is a working example that the failover
harness tests. The Switchboard of the Docker stack also works, and moves clients at once, so it does not keep their locks
([HIGH_AVAILABILITY.md](HIGH_AVAILABILITY.md#nfs-and-smb)).

**Move NFS clients late.** A client gets its locks back only during the grace period, and grace begins when the dead node's
lease has lapsed. A v4 client that arrives earlier is told `NFS4ERR_NO_GRACE` and loses its locks: on Linux, reads and writes
of files it had locked fail with EIO. A client that arrives after grace may find its locks taken. With L for
`Files.LockLeaseSeconds` and G for `Nfs.GracePeriodSeconds`, counted from the death of the node:

| What | Earliest | Latest | With the defaults (90 and 90) |
|---|---|---|---|
| The lease lapses | 2/3 L | L | 60 to 90 s |
| Another node starts grace | 2/3 L | 4/3 L | 60 to 120 s |
| Grace ends | 2/3 L + G | 4/3 L + G | 150 to 210 s |
| **Move clients between** | **4/3 L** | **2/3 L + G** | **120 to 150 s** |

- Clients wait in between; nothing that was committed is lost, and Linux sends again what was not (mount `hard`, the default).
- A longer grace period widens the window: with `Nfs.GracePeriodSeconds` 180 it is 120 to 240 seconds. A shorter lease moves
  it forward, and also makes a node lose its state sooner when the database does not answer.
- If no client locks files, move at once: the pause is then a few seconds.
- A v4.0 client that is idle asks its server for a sign of life only every 200 seconds or so, so it can miss the grace period and lose
  its locks. v4.1 and v4.2 clients ask in time.
- Do not move clients back while their node works. Moving a client off a live node costs it its locks.

**NFSv3 clients are told to reclaim.** An NFSv3 client does not notice by itself that its server lost its locks. When half of the grace
period is over, one of the remaining nodes tells each client that held locks (`SM_NOTIFY` of NSM), and tries for 15 minutes. Linux then looks for
the server for about a minute, takes its locks again, and gives them up when it finds none, so its address must lead to a node by
then. The window above does that with the defaults. For this:

- The client runs rpcbind and `rpc.statd`, and nodes can reach both, UDP included. A firewall or NAT between them stops it.
- The client recognizes the server by the address it mounted. Nodes know it from the client's connection, also with the PROXY protocol. A
  load balancer without the PROXY protocol, or a port mapping, hides it: list the address in `Nfs.ServerHostnames`.

A client that is not told keeps writing as if it held the lock, and after grace another client can take it. Use v4.1 or v4.2 where
locks matter.

**With HAProxy** use version 3.2 or later. 3.0.33 can leave a client connected to nothing, for as long as `timeout client`, when
its connection to a node was being made at the moment the node was marked down. Turn on client keepalive (`option clitcpka`) as
well, so that the connections of clients that vanished are closed.

## Settings

Settings are set in `pepperx.json`, from the environment, or through `PUT /v1.0/admin/settings` with the field in the API
column. Out-of-range values are clamped in the file and refused with `400` by the API. Settings marked Restart take effect
at the next start. The dashboard's **Settings > NFS** page shows each setting with its Live or Restart badge.

| Setting | API | Environment | Range, default | |
|---|---|---|---|---|
| `Nfs.Enabled` | `NfsEnabled` | `PEPPERX_NFS_ENABLED` | false | Restart |
| `Nfs.Hostname` | `NfsHostname` | `PEPPERX_NFS_HOSTNAME` | `*` (every IPv4 address), an IP address, or a host name | Restart |
| `Nfs.Port` | `NfsPort` | `PEPPERX_NFS_PORT` | 1 to 65535, 2049 | Restart |
| `Nfs.MountPort` | `NfsMountPort` | `PEPPERX_NFS_MOUNT_PORT` | 1 to 65535, 20048 | Restart |
| `Nfs.LockManagerPort` | `NfsLockManagerPort` | `PEPPERX_NFS_LOCK_MANAGER_PORT` | 1 to 65535, 32803 | Restart |
| `Nfs.RpcBindPort` | `NfsRpcBindPort` | `PEPPERX_NFS_RPCBIND_PORT` | 0 (off) to 65535, 111 | Restart |
| `Nfs.NsmPort` | `NfsNsmPort` | `PEPPERX_NFS_NSM_PORT` | 0 (a free port, which clients find through rpcbind) to 65535, 0. Where restarted NFSv3 clients report. Set it when a firewall, a port mapping, or a load balancer is in between | Restart |
| `Nfs.EnableNsmUdp` | `NfsEnableNsmUdp` | `PEPPERX_NFS_NSM_UDP` | false. [The risk](#a-client-that-vanished) | Restart |
| `Nfs.ServerHostnames` | `NfsServerHostnames` | `PEPPERX_NFS_SERVER_HOSTNAMES` | none: names and addresses clients mount by, when a load balancer hides them ([failover](#several-nodes-and-failover)) | Live |
| `Nfs.EnableV3`, `EnableV40`, `EnableV41`, `EnableV42` | `NfsEnableV3`, `NfsEnableV40`, and so on | `PEPPERX_NFS_ENABLE_V3` and so on | true | Restart |
| `Nfs.GracePeriodSeconds` | `NfsGracePeriodSeconds` | `PEPPERX_NFS_GRACE_PERIOD_SECONDS` | 15 to 600, 90 | Live |
| `Nfs.SnapshotDirectory` | `NfsSnapshotDirectory` | `PEPPERX_NFS_SNAPSHOT_DIRECTORY` | true: a hidden `.snapshot` in every folder | Live |
| `Nfs.MaxConnections` | `NfsMaxConnections` | `PEPPERX_NFS_MAX_CONNECTIONS` | 1 to 65536, 1024 | Restart |
| `Nfs.MaxIoBytes` | `NfsMaxIoBytes` | `PEPPERX_NFS_MAX_IO_BYTES` | 65536 to 4194304, 1048576 (`rsize` and `wsize`) | Restart |
| `Nfs.FileHandleSecret` | none | `PEPPERX_NFS_FILE_HANDLE_SECRET` | base64 of 32 bytes, generated | Restart |
| `Nfs.Tls.PemCertificateFile`, `PemPrivateKeyFile` | `NfsTlsPemCertificateFile`, `NfsTlsPemPrivateKeyFile` | `PEPPERX_NFS_TLS_PEM_CERTIFICATE_FILE`, `..._PRIVATE_KEY_FILE` | none | Restart |
| `Nfs.Tls.Required` | `NfsTlsRequired` | `PEPPERX_NFS_TLS_REQUIRED` | false | Restart |
| `Nfs.ProxyProtocol.Enabled`, `TrustedProxies` | `NfsProxyProtocolEnabled`, `NfsTrustedProxies` | `PEPPERX_NFS_PROXY_PROTOCOL`, `PEPPERX_NFS_TRUSTED_PROXIES` | off | Restart |
| `Nfs.ProxyProtocol.HeaderTimeoutMs` | `NfsProxyProtocolHeaderTimeoutMs` | none | 100 to 60000, 5000: how long a PROXY header may take to arrive | Restart |
| `Files.EnforceModeBits` | `FilesEnforceModeBits` | `PEPPERX_FILES_ENFORCE_MODE_BITS` | true | Live |
| `Files.MaxLinkCount` | `FilesMaxLinkCount` | `PEPPERX_FILES_MAX_LINK_COUNT` | 65000 | Live |
| `Files.MaxSymlinkDepth` | `FilesMaxSymlinkDepth` | `PEPPERX_FILES_MAX_SYMLINK_DEPTH` | 40 | Live |

The API neither accepts nor shows `Nfs.FileHandleSecret`: settings and request history are readable by administrators, and the
secret signs every file handle. `pepperx.json` does not hold it either. Set it in the environment.

The node refuses to start in these cases:

- Two listeners share a port, NFS ones included.
- `Nfs.Tls.Required` is set without a certificate, or a certificate or key file cannot be read.
- Every NFS version is off.
- `Nfs.FileHandleSecret` is not base64 of 32 bytes.

## Analytics and telemetry

- **Analytics:** NFS requests appear in analytics as protocol `Nfs`, with one operation per NFS procedure
  (`READ`, `WRITE`, `COMMIT`, `LOOKUP`, `READDIR`, `CREATE`, `MKDIR`, `REMOVE`, `RENAME`, `SETATTR`, and so on), and `OPEN`, `CLOSE`,
  `LOCK`, `LOCKT`, and `LOCKU` for the state operations (the lock manager's for NFSv3). Each carries its status, bytes in
  and out, and container; all but the state operations also carry the client address. Open connections are in the `Connections`
  gauge.
- **OpenTelemetry:** OpenNFS's meter and activity source, `OpenNFS.Server`, are exported with PepperX's own (see
  [TELEMETRY.md](TELEMETRY.md)).

## Memory mode

NFS works in Memory mode with these differences:

- Hard links work as in Durable mode; they last until the process ends, like everything else in Memory mode.
- Filehandles go stale on restart unless `PEPPERX_NFS_FILE_HANDLE_SECRET` is set.
- There is no second node, so there is no cross-node grace. A node that stood still for longer than `Files.LockLeaseSeconds` (a suspended
  machine) closes its connections, starts its listeners again, and gives its clients a grace period to reclaim their locks, as in
  Durable mode.
- Under an evicting policy a file can disappear like any key; its handle is then stale. Files that are open (NFSv4), locked, or partly
  written, and folders, are never evicted. NFSv3 has no opens, so only a lock or an uncommitted write protects a file there. See
  [Files and eviction](MEMORY_MODE.md#files-and-eviction).
- A write that does not fit under the memory limit answers `NFS3ERR_IO` or `NFS4ERR_IO`, because OpenNFS offers the host no "no space"
  answer.
- A node that stops takes its list of NFSv3 clients with it, so they are not told to reclaim their locks.

## Known gaps

These come from OpenNFS 0.4.0 or are not built yet.

- **Special files.** FIFOs, device nodes, and sockets cannot be created (`NFS3ERR_NOTSUPP`, `NFS4ERR_BADTYPE`): OpenNFS
  has no v3 MKNOD, and the node does not offer them over v4 alone.
  Those made through the [filesystem API](FILESYSTEM_API.md) show as empty files.
- **Hard links to symbolic links.** A symbolic link has one name: LINK of one is `NFS3ERR_NOTSUPP` or `NFS4ERR_NOTSUPP`.
- **NFSv4.2 extras.** ALLOCATE, DEALLOCATE, SEEK, READ_PLUS, COPY, and CLONE are `NFS4ERR_NOTSUPP`; they are optional. Linux
  copies through the client instead, and finds no holes in sparse files. Extended attributes are not supported on any version.
- **A full write-back buffer.** A WRITE that finds the buffer full because storage does not take its writes
  (`Files.WriteBackMaxBytes`) is answered `NFS3ERR_JUKEBOX` or `NFS4ERR_DELAY`: the client waits and sends it again, and the
  application sees no error, only a slow write.
- **Space.** `df` shows the size and free space of the storage, which every container shares, not a container's quota. The number of
  files is reported as 0.
- **Long reads and writes over v4.0** do not keep the client's 300 second lease alive ([Locks](#locks-opens-and-grace)). Use v4.1 or v4.2.
- **Write delegations** are not given out, only [read delegations](#delegations).
- **Kerberos** (RPCSEC_GSS) is offered by [Warden](WARDEN_NFS.md#kerberos), not by a node.
- **A waiting NFSv3 lock is not called back** when it becomes free. The client asks again, after up to 30 seconds on Linux.
- **Share reservations over NFSv3** (NLM SHARE) are kept in the controller's memory only. Other controllers and other
  protocols do not see them, and they are gone when the controller restarts.
- **Two NFSv4 clients that give the same name** are one client to OpenNFS: the second ends the first one's opens and locks. Give hosts distinct
  names.
- **Export root attributes.** OpenNFS checks every export's folder before it answers MOUNT, so a client outside an
  export's networks can read the attributes of the export's root folder, though nothing else.

## Testing

- **In process:** the `NfsNode` suite (Durable, and Memory with skips) runs the OpenNFS client against a node started
  in the test process. It covers:
  - export CRUD and validation;
  - data and COMMIT;
  - cross-protocol reads;
  - client networks, read-only, and squash;
  - mode bits;
  - folder times;
  - handles, on one node and across two;
  - NLM locks, on one node and across two;
  - grace and reclaim after a node dies.
- **Writer suites:** an NFS writer is registered with the file tree writers, so FsObjectView, ProtocolParity, and the
  S3 client matrix in ExternalClient also run over trees written through NFS.
- **Kernel client:** `tests/files/linux-nfs` mounts with the Linux kernel client (v3, v4.0, v4.1, v4.2). It runs
  file, lock, and cross-protocol checks, a source build, and pjdfstest over the real mount. See its README for how to
  run it and the current results.
- **Conformance:** `tests/files/pynfs` runs pynfs with NFSv4.0, v4.1, and v4.2, with every expected failure explained.
- **Failover:** `tests/files/failover` kills and pauses one of two nodes under Linux clients that hold locks and write.
- **By hand:** `tests/files/MANUAL.md` lists the checks for Windows and macOS.
- **TLS:** `T-NFS-18` checks NFSv3, MOUNT, and NLM over TLS with a certificate the client verifies, that cleartext
  cannot mount an export with `RequireTls`, and that a client refuses a certificate it does not trust. It needs Linux:
  `tests/files/warden-nfs/run-suite-in-linux.sh NfsNode NfsNodeMemory`. `tests/files/linux-nfs/run.sh --tls-ca` runs the
  kernel client checks over TLS on v4.0, v4.1, and v4.2.
