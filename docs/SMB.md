# SMB

Since 0.7.0 a PepperX controller can serve containers to SMB clients: Windows Explorer and `net use`, the macOS Finder
and `mount_smbfs`, and Linux `mount.cifs` and `smbclient`. A share is a container, or a folder in it, offered to the
client networks you name. Files an SMB client writes are the same objects S3, REST, RESP, WebSockets, MCP, and the
[filesystem API](FILESYSTEM_API.md) read and write, and the other way around.

The listener is OpenCIFS (SMB 2.0.2 to 3.1.1, NTLMv2 sign-in, signing, and SMB 3.x encryption). It is off by default.
Shares and accounts are managed over REST, WebSockets, the SDKs, and the dashboard (System > File sharing) whether or not
the listener runs, so they can be prepared before it is turned on.

[FILES.md](FILES.md) is the overview, with the steps for the Docker stacks. SMB for tenants, with Warden's authentication and roles, is in [WARDEN_SMB.md](WARDEN_SMB.md).

## Contents

- [Turn it on](#turn-it-on)
- [Accounts](#accounts)
- [Shares](#shares)
- [Connect a client](#connect-a-client)
- [Durability](#durability)
- [Names, attributes, and times](#names-attributes-and-times)
- [Opens, locks, oplocks, and leases](#opens-locks-oplocks-and-leases)
- [Previous versions](#previous-versions)
- [Change notification](#change-notification)
- [Several controllers](#several-controllers)
- [Memory mode](#memory-mode)
- [Settings](#settings)
- [REST routes](#rest-routes)
- [WebSockets](#websockets)
- [Logs, analytics, and telemetry](#logs-analytics-and-telemetry)
- [What is not supported](#what-is-not-supported)
- [Testing](#testing)

## Turn it on

```json
{
  "Smb": {
    "Enabled": true,
    "Hostname": "*",
    "Port": 445
  }
}
```

Or `PEPPERX_SMB_ENABLED=true`. Restart the controller. It logs:

```
SMB listening on *:445 (dialects 2.0.2 to 3.1.1, guest on, 1 accounts)
```

Port 445 needs privileges on Linux and macOS. In containers publish it (`-p 445:445`); on a workstation pick a high
port with `Smb.Port` and give it to the client (`port=` for `mount.cifs`, `-p` for `smbclient`, `smb://host:port/share` in
the macOS Finder; Windows before Windows 11 24H2 only uses 445). When a container publishes 445 on another port, set
`PEPPERX_PUBLIC_SMB_PORT` to it, and the Connect page shows it.

## Accounts

An account is a user name and password for SMB clients, with the POSIX uid, gid, and groups that files it creates are
owned by. The controller keeps the NT one-way function value of the password (what NTLM needs), encrypted with AES-256-GCM
under `Smb.AccountKey`, never the password, and never returns either.

```bash
curl -X POST "$PX/v1.0/admin/smb/accounts" -H 'Content-Type: application/json' \
  -d '{"Name":"alice","Uid":1000,"Gid":1000,"Groups":[2000],"Password":"correct horse battery"}'

# Or let the server choose one; it is in this answer only.
curl -X PUT "$PX/v1.0/admin/smb/accounts/alice/password" -H 'Content-Type: application/json' -d '{"Generate":true}'
```

- Names are 1 to 32 letters, digits, `.`, `_`, `-`, unique ignoring case.
- Passwords are at least `Smb.MinAccountPasswordLength` (12) characters.
- `Uid` and `Gid` default to 65534 (nobody); `Groups` holds at most 32 IDs.
- An account without a password exists but cannot sign in.

Accounts can also come from settings, for deployments that keep everything in `pepperx.json` or the environment:

```json
{ "Smb": { "Accounts": [ { "Name": "backup", "Uid": 1500, "Gid": 1500 } ] } }
```

with the password in `PEPPERX_SMB_ACCOUNT_PASSWORD_BACKUP` (upper case; `.` and `-` become `_`), or the list in
`PEPPERX_SMB_ACCOUNTS=backup:1500:1500,scan:1501:1501:2000;2001`. A listed account whose password variable is missing
stops the controller at start:

```
Smb.Accounts lists 'backup', but PEPPERX_SMB_ACCOUNT_PASSWORD_BACKUP is not set. Set it, or remove the account.
```

These accounts list with `Source: "Settings"`; changing or deleting one over the API is `409 Conflict`. They are read
when the controller starts.

### The account key

`Smb.AccountKey` (`PEPPERX_SMB_ACCOUNT_KEY`, 32 bytes in base64) encrypts the stored password hashes. When it is not
set the controller makes one and keeps it in the metadata database, shared by every controller, and warns once in
Durable mode that the key sits beside the data it protects. Set it explicitly in production, the same on every
controller. Changing it makes stored passwords unreadable; set them again.

## Shares

```bash
curl -X POST "$PX/v1.0/admin/smb/shares" -H 'Content-Type: application/json' -d '{
  "Name": "shop",
  "ContainerName": "shop",
  "Path": "",
  "ClientNetworks": ["10.0.4.0/24"],
  "Accounts": ["alice", "bob"],
  "GuestAccess": "ReadWrite",
  "Encryption": "Preferred",
  "WriteThroughAlways": false
}'
```

| Field | Rules |
|---|---|
| `Name` | Default the container name. 1 to 80 characters, none of `\ / : * ? " < > \|` or control characters, not ending in `.`, a space, or `$`; unique ignoring case |
| `ContainerName` | Must exist |
| `Path` | A folder in the container (default the root). The share holds the folder's object ID, so it follows a rename of the folder; `GET` shows the current path |
| `ClientNetworks` | 1 to 64 CIDR ranges, IPv4 or IPv6. A bare address means one host. `0.0.0.0/0` or `::/0` is allowed with a warning |
| `ReadOnly` | Every session is read-only |
| `Accounts` | `null` (default): every account. A list: only those, each must exist; an empty list is `400`. It does not keep guests out: set `GuestAccess` to `None` for that |
| `GuestAccess` | `ReadWrite` (default), `ReadOnly`, `None`. Needs `Smb.AllowGuest`; saved either way, with a warning |
| `Encryption` | `Preferred` (default), `Required`, `Off`. See below |
| `WriteThroughAlways` | Commit every write before answering it. See [Durability](#durability) |

A create or update answer carries `Warnings` when clients cannot connect yet (SMB off, guests off), when a guest share
requires encryption (guests cannot encrypt), when a share with a list of `Accounts` still lets guests in, when a network lets any address in, or in Memory mode. A share goes when
its container is deleted. Deleting a share leaves the files; connected clients get `STATUS_NETWORK_NAME_DELETED` at their
next request.

Changes reach the listener of the controller that made them at once and the other controllers within a third of
`Files.LockLeaseSeconds`. A change to `ReadOnly`, `WriteThroughAlways`, `ClientNetworks`, `Accounts`, guest access, or
encryption applies at the next request or tree connect. A new share is seen by connections made after it exists.

### Encryption and signing

With `Smb.AllowGuest` false every session must sign, and SMB 3.x sessions must encrypt. With guests
allowed the listener cannot require either globally (a guest has no session key), so:

- `Encryption: Required` refuses a session that is not encrypted (so guests, and SMB 2.x, which cannot encrypt).
- `Preferred` encrypts whenever the client can.
- `Off` cannot turn encryption off where the listener requires it.

## Connect a client

The dashboard's Controller > Connect page builds these commands from the listener's own settings. None of them holds a
password.

Linux. The second command asks for the password and saves it in a file that only root can read:

```bash
sudo mkdir -p /mnt/shop
sudo sh -c 'umask 077; printf "Password for alice: "; stty -echo; IFS= read -r p; stty echo; echo; printf "username=alice\npassword=%s\n" "$p" > /etc/pepperx-shop.cred'
sudo mount -t cifs //pepperx.example.com/shop /mnt/shop -o credentials=/etc/pepperx-shop.cred,uid=$(id -u),gid=$(id -g),vers=3.1.1,iocharset=utf8
```

`iocharset=utf8` keeps names with accents or other scripts intact. Without it, a Linux kernel whose default character set is
Latin-1 stores such names wrongly. If the mount answers `mount error(79)`, the kernel lacks the `nls_utf8` module: install
the package that holds it (`linux-modules-extra-$(uname -r)` on Ubuntu).

macOS:

```bash
open 'smb://alice@pepperx.example.com/shop'
```

Windows:

```bat
net use S: \\pepperx.example.com\shop /user:alice *
```

`smbclient //pepperx.example.com/shop -U alice -m SMB3` lists and copies without mounting.

With `Smb.AllowGuest` true (the default) any user name without an account signs in as a guest, with any password. A name that has an account
needs that account's password. Some clients refuse to be guests under another name: in the macOS Finder choose **Guest** (or use
`smb://guest@host/share`), and Windows 11 needs an account unless its policy allows guests. For example, a guest signs in with the user name `guest` (`smbclient //pepperx.example.com/shop -U 'guest%'`), on a
share with guest access while `Smb.AllowGuest` is true.

## Durability

SMB on PepperX follows the rules a Windows file server follows (F22):

- A write is buffered by the controller and answered at once.
- `FLUSH`, a write on an open made with `FILE_WRITE_THROUGH` (or unbuffered), and `CLOSE` commit the file's buffered
  writes before they answer. A client that saved a file and closed it has it committed.
- Setting a file's times or attributes commits its buffered writes first, so the times stay as set.
- `WriteThroughAlways` on a share commits every write before answering it, for applications that never flush.

Committed data is the same data the other protocols read: an object `GET` after an SMB `FLUSH` or close returns the new
bytes, and an SMB read after an S3 or REST write returns the new object. Buffered writes are also committed in the
background by the controller's write-back (`Files.WriteBackMaxAgeMs`, `Files.WriteBackMaxBytes`).

## Names, attributes, and times

- Paths map to keys: `docs\2026\report.pdf` in share `shop` is the key `docs/2026/report.pdf` in container `shop`.
- Case: a container created with `NameCase: "Insensitive"` answers SMB names in any case, keeps the case a name was first
  written with, and allows a rename that changes only case. That is what Windows and macOS clients expect; create
  containers for Windows users that way. A case-sensitive container (the default) is offered as case-sensitive, and
  `Name.txt` and `NAME.TXT` are two files.
- DOS attributes: ReadOnly, Hidden, System, Archive, Temporary, Offline, and NotContentIndexed are kept in the object's
  `FileAttributes.DosAttributes`, visible on every surface. Folders report Directory.
- Times: the last write time is the object's `ModifiedUtc`, the last access time its `AccessedUtc`, the creation time its
  `BirthUtc`, and the change time its `ChangedUtc`. Clients can set the last write and last access times; the creation
  and change times are kept by the server. As on Windows, the first write to an open file shows as its last write time after
  about a second, and later writes show when the file is flushed, resized, or closed.
- Allocation size: a size a client reserves is reported until the last open of the file on that controller closes.
- Owners: files and folders a session creates are owned by the account's uid and gid (guests: `Smb.GuestUid` and
  `Smb.GuestGid`). Access is decided per share (accounts, read-only, guest access); POSIX mode bits are kept but not
  checked for SMB sessions.
- File IDs are object IDs and the volume ID is the container ID, so every controller gives the same IDs.
- Symbolic links and structured values (RESP hashes, lists, and other non-string types) list as read-only files;
  opening a structured value is refused.

## Opens, locks, oplocks, and leases

Share modes, byte-range locks, delete-on-close and delete-pending, oplocks (Level II, exclusive, batch), and file and directory leases
work as on a Windows server. Their state lives in the file protocol state store every controller shares (PostgreSQL in
Durable mode), so they hold across controllers: an open that denies writes on controller A refuses a writer on
controller B, and a batch oplock held through A is broken when B opens the file. Share modes and byte-range locks also hold
against NFS clients, and against clients of [Warden's](WARDEN_SMB.md) SMB and NFS servers. S3, RESP, and the object routes keep to share
modes too ([Share modes](FILESYSTEM_API.md#reading-and-writing-bytes)).

That is true of the locks a client sends. The Linux client (`mount.cifs`) keeps byte-range locks to itself while it holds a lease
that lets it cache the file, so an NFS client can be granted the same range at the same time. Where Linux SMB clients and NFS
clients lock the same files, mount with `cache=none`, or reach the files over one protocol only.

### What breaks a client's cache

An oplock or a lease lets a client keep a file's data, its writes, or its open handle to itself. Before anything else changes the file,
the client is told to give that up, whichever controller it is connected to. NFSv4 clients give up their
[delegations](NFS.md#delegations) in the same way:

| Change | What is taken back |
|--------|--------------------|
| A write, truncation, delete, or rename of the file, over SMB, NFS, S3, REST, RESP (`MULTI` and scripts included), WebSockets, MCP, or the filesystem API; a change of its metadata; its expiry; a restore or rollback | Everything cached of the file. For a renamed or removed folder: of every file in it |
| A read over NFS or the filesystem API | Cached writes, which the client sends first. Whether a client of another controller caches writes is asked once a second per file |
| A name added to, removed from, or changed in a folder, or the size of a file in it | The folder's directory lease |

The change waits until the client has answered and its cached writes are stored, for `Files.RecallTimeoutSeconds` (15) at most. After
that the grant is revoked, the controller that makes the change logs `Revoked ... did not return it` with the client's GUID, and the change goes on.
When the change is answered, no client holds a grant from before it, so none that follows the protocol reads the old data from its cache.
Directory leases, Level II oplocks, and leases that only cache reads are taken back without waiting for an answer: the protocol has none, or needs none.

- **Reads over S3, REST, and RESP take nothing back.** They return what is stored. Writes that a client still keeps to itself are not in
  it, as writes in a [write-back buffer](#durability) are not. Mount with `cache=none`, or share with
  `WriteThroughAlways` and flush, where that matters.
- **Unstable NFS writes** are not visible on other controllers before they are committed, and break the leases there when they are.
- **An unresponsive client loses its cache.** It may still show old data to its programs until it hears of the break, and cached
  writes it did not send within the time are lost if the file changed meanwhile. A longer timeout gives slow clients more time, and
  makes writers wait longer for dead ones.
- **Renaming a folder over SMB** first asks every client to close the files and folders in it that it only keeps open in its cache. One that a
  program still has open refuses the rename, as on Windows.
- **A new share grants no oplock, lease, or durable handle for its first 2 seconds**, until every controller has learned of it (Durable mode).
- **What it costs.** A write to a container that has no SMB share and no NFS export sends nothing more to the database. In a container with
  either, or both, a write sends two more statements, one before it and one after.
- **Rolling upgrades.** A controller of an earlier version breaks nothing for changes over the other protocols. Upgrade every
  controller before relying on it.

## Previous versions

A container's [snapshots](SNAPSHOTS.md) are the previous versions of its files and folders. A path holds the time of the snapshot,
in UTC, as a part of its own:

```sh
mount -t cifs //files/shop /mnt/shop -o username=alice
ls "/mnt/shop/@GMT-2026.12.23-01.00.00"
cp "/mnt/shop/reports/@GMT-2026.12.23-01.00.00/q1.csv" /mnt/shop/reports/
```

| Client | Works |
|---|---|
| Linux `mount.cifs`, with the time in the path | Listing, reading, copying back |
| Linux `mount.cifs -o snapshot=@GMT-...` | The whole share as it was, read-only |
| `smbclient` | `allinfo` lists the times; `get` with the time in the path |
| Windows, Previous Versions tab | Lists and opens versions the same way as `smbclient`, but has not been tried yet ([checklist](../tests/files/MANUAL.md)) |

- **Which snapshots.** The versions of a file or folder are the snapshots that hold its folder, found by the folder's object ID, so
  a renamed folder keeps its versions. A share of a folder shows only that folder. The newest 1310 times are listed. Times
  have whole seconds: of several snapshots taken in one second, the newest counts.
- **Changes are refused.** With the time in the path, opening to write or delete, creating, overwriting, and delete on close are
  `STATUS_ACCESS_DENIED`. A client that sends the time beside the path (the last three in the table) may open to write, as on Windows, and gets
  `STATUS_MEDIA_WRITE_PROTECTED` when it writes. Copy the version back over the live file to restore it; a server-side copy works.
- **A real file or folder** with such a name is served instead.
- **Permission** is the share's: accounts, networks, guest access, and encryption.
- **A snapshot that goes.** A file open in a snapshot that is deleted answers `STATUS_FILE_CLOSED`.
- **Opens and locks.** A version has its own share modes and locks. They hold between its readers, on every controller and through
  Warden, whichever way the time was sent, and never meet those of the live file or of another version.

`Smb.PreviousVersions` turns this off, live. A folder that no snapshot holds by ID (see [NFS.md](NFS.md#snapshots)) has no versions;
use the time on a folder above it.

## Change notification

A client that watches a folder (CHANGE_NOTIFY, as Windows Explorer does) hears of every change under it, whichever way it was
made: over SMB, NFS, S3, REST, RESP, WebSockets, or MCP, through another share, or on another controller. Explorer shows a
file added over S3 without a refresh.

- A new key also reports the folders that appeared with it, and a deleted key those that went with it (an object delete takes a folder
  that only its files made; a file client's delete leaves it).
- A share of a folder reports paths from that folder. A name that moves in or out is reported as added or removed.
- Changes from other protocols arrive a moment after the change, usually within a few milliseconds.
- Notification is a hint, as on Windows. A change made on another controller is not reported when `Notifications.Enabled` or
  `Notifications.ClusterFanout` is off, or while a controller's database listener is reconnecting. A client that must be sure
  lists the folder again. The changes of a container restore or rollback are reported key by key.

## Several controllers

Every controller with `Smb.Enabled` serves every share. Put them behind DNS or a TCP load balancer that keeps a client on
one controller (SMB is one long TCP connection). Each listener registers an instance in the shared state store and renews
it every third of `Files.LockLeaseSeconds`. When a controller dies its opens, locks, oplocks, and leases stay until that
lease lapses, then the `cluster-cleanup` schedule releases them, and clients reconnecting elsewhere can open the files.

**When a controller dies,** its clients lose their open files. SMB has no way to reclaim opens and locks on another server without
persistent handles, which PepperX does not offer, so an application that had a file open or locked gets an error at its next
request and has to open the file again. Everything that was flushed is there. Others can open the files 60 to 90 seconds after
the death with the default lease, and the schedule's interval (60 seconds) later at most. Unlike NFS clients
([docs/NFS.md](NFS.md#several-nodes-and-failover)), move SMB clients to another controller at once: waiting gains nothing.
Behind a proxy, turn on TCP keepalive towards the clients (`option clitcpka` in HAProxy): the opens of a client that vanished
without closing its connection stay until the proxy closes it.

### A client that vanished

SMB has no lease. When a client disappears without closing its connection (power, network), its opens and locks stay as long as the
connection does. OpenCIFS 0.4.0 has no setting for TCP keepalive on its connections, and behind a proxy that ends the client's
connection it would not help: the proxy answers for the client. So the proxy has to notice, as above.

For what stays, open **Open files and locks** in the dashboard, or `GET /v1.0/admin/files/holds?protocol=Smb`, make sure that the
client is gone, and release the file or everything of the client. What it had written is kept. What a client that is still there sees:
[REST_API.md](REST_API.md#open-files-and-locks).

A controller that runs but cannot reach the database for as long as the lease loses it the same way. When it notices, it logs
a warning, closes its SMB connections (their opens and locks are no longer protected), and starts its listener again within
seconds. Clients reconnect and open their files again.
Set `Smb.AccountKey` the same on every controller.

## Memory mode

SMB works in Memory mode with the same behaviour. Shares, accounts, files, and protocol state are in memory and are lost
when the controller restarts; share create answers warn about it.

Under an evicting policy a file can disappear like any key, but never while it is open, and a folder never does. A write that does not
fit under the memory limit answers `STATUS_DISK_FULL`. See [Files and eviction](MEMORY_MODE.md#files-and-eviction).

## Settings

| Setting | Update field (`PUT /v1.0/admin/settings`) | Environment | Default | Range | Applies |
|---|---|---|---|---|---|
| `Smb.Enabled` | `SmbEnabled` | `PEPPERX_SMB_ENABLED` | false | | Restart |
| `Smb.Hostname` | | `PEPPERX_SMB_HOSTNAME` | `*` | IP address, host name, or `*` | Restart |
| `Smb.Port` | `SmbPort` | `PEPPERX_SMB_PORT` | 445 | 1 to 65535 | Restart |
| `Smb.MinDialect`, `Smb.MaxDialect` | `SmbMinDialect`, `SmbMaxDialect` | `PEPPERX_SMB_MIN_DIALECT`, `PEPPERX_SMB_MAX_DIALECT` | `2.0.2`, `3.1.1` | `2.0.2`, `2.1`, `3.0`, `3.0.2`, `3.1.1`; min at most max | Restart |
| `Smb.ServerName` | `SmbServerName` | `PEPPERX_SMB_SERVER_NAME` | host name, upper case, 15 characters | 1 to 15 letters, digits, `-` | Restart |
| `Smb.AllowGuest` | `SmbAllowGuest` | `PEPPERX_SMB_ALLOW_GUEST` | true | | Live (new connections) |
| `Smb.PreviousVersions` | `SmbPreviousVersions` | `PEPPERX_SMB_PREVIOUS_VERSIONS` | true | | Live |
| `Smb.GuestUid`, `Smb.GuestGid` | `SmbGuestUid`, `SmbGuestGid` | `PEPPERX_SMB_GUEST_UID`, `PEPPERX_SMB_GUEST_GID` | 65534 | 0 to 4294967294 | Live |
| `Smb.Accounts` | | `PEPPERX_SMB_ACCOUNTS`, `PEPPERX_SMB_ACCOUNT_PASSWORD_<NAME>` | `[]` | | Restart |
| `Smb.MinAccountPasswordLength` | `SmbMinAccountPasswordLength` | | 12 | 8 to 128 | Live |
| `Smb.MaxConnections` | `SmbMaxConnections` | `PEPPERX_SMB_MAX_CONNECTIONS` | 1024 | 1 to 1000000 | Restart |
| `Smb.MaxCredits` | `SmbMaxCredits` | `PEPPERX_SMB_MAX_CREDITS` | 8192 | 1 to 65535 | Live (new connections) |
| `Smb.AccountKey` | | `PEPPERX_SMB_ACCOUNT_KEY` | made and kept in the database | 32 bytes, base64 | Restart |

`GET /v1.0/admin/settings` shows the `Smb` section (without the key; `AccountKeySet` says whether it is set) and a
`Protocols` entry `{ "Name": "SMB", "Scheme": "smb", "Hostname": "*", "Port": 445, "PublicPort": 445, "Enabled": true, "Running": true }`. The instance
lease, the time a client gets to answer an oplock or lease break, the write-back buffer, and the largest read and write come from
`Files` (`LockLeaseSeconds`, `RecallTimeoutSeconds`, `WriteBack*`, `MaxRangeIoBytes`). A changed `RecallTimeoutSeconds` applies at once
to changes over other protocols, and between SMB clients when the SMB server starts again.

The controller refuses to start with a message naming the fix when `Smb.MinDialect` is above `Smb.MaxDialect`
(`Smb.MinDialect 3.1.1 is above Smb.MaxDialect 3.0. Set the lowest version at or below the highest.`), a dialect is not
one of the five, `Smb.ServerName` breaks NetBIOS rules, a settings account has no password variable, or the port cannot
be bound.

## REST routes

All under the REST port, in `/openapi.json` under **File sharing**. Through Warden they are system-only.

| Route | |
|---|---|
| `GET /v1.0/admin/smb/shares?container=&prefix=&maxResults=&skip=&continuationToken=` | List shares by name |
| `POST /v1.0/admin/smb/shares/enumerate` | The same with the query in the body |
| `POST /v1.0/admin/smb/shares` | Create (`201`) |
| `GET`, `PUT`, `DELETE /v1.0/admin/smb/shares/{id}` | Read, replace, delete (`204`) |
| `GET /v1.0/admin/smb/accounts?source=&prefix=&...` | List accounts by name |
| `POST /v1.0/admin/smb/accounts/enumerate` | The same with the query in the body |
| `POST /v1.0/admin/smb/accounts` | Create (`201`) |
| `GET`, `PUT`, `DELETE /v1.0/admin/smb/accounts/{name}` | Read, replace IDs, delete (`204`) |
| `PUT /v1.0/admin/smb/accounts/{name}/password` | `{ "Password": "..." }` or `{ "Generate": true }` |

Errors use the usual body. A bad field is `400 BadRequest` with `Context.Field` naming it; a missing container, folder,
or account is `404`; a taken name is `409 Conflict`; a share folder that is a file is `409 NotADirectory`.

## WebSockets

`SmbShareList`, `SmbShareCreate`, `SmbShareRead`, `SmbShareUpdate`, `SmbShareDelete`, `SmbAccountList`,
`SmbAccountCreate`, `SmbAccountRead`, `SmbAccountUpdate`, `SmbAccountDelete`, and `SmbAccountSetPassword`. The envelope's
`Key` is the share ID or account name and `Body` the REST body. See [WEBSOCKETS_API.md](WEBSOCKETS_API.md).

## Logs, analytics, and telemetry

| Severity | Line |
|---|---|
| Info | `SMB listening on {host}:{port} (dialects {min} to {max}, guest {on/off}, {n} accounts)` |
| Warn | `SMB session from {client} refused: {reason}` (unknown account, no password, address not in the share's networks, guest access off, account not listed, encryption required) |
| Warn | `Smb.AccountKey is not set, so SMB account secrets are encrypted with a key kept in the database. ...` (once, Durable mode, SMB on) |

Analytics records SMB as its own protocol (`Smb`): per-command series (`TREE_CONNECT`, `CREATE`, `READ`, `WRITE`, `FLUSH`,
`CLOSE`, `LOCK`, `QUERY_INFO`, `SET_INFO`, `QUERY_DIRECTORY`, `DELETE`, `IOCTL`) with latency, bytes in and out, and status class, per
container, and the open connection gauge. OpenTelemetry metrics and spans from the `OpenCIFS.Server` meter and activity
source (connections, sessions, commands, storage calls) are exported with the controller's own when telemetry is on.

## What is not supported

- Alternate data streams (named streams such as `file:Zone.Identifier`): refused. Windows copies that carry a stream
  drop it.
- Setting creation and change times; security descriptors beyond the defaults; hard links and symbolic links over SMB;
  extended attributes.
- Kerberos sign-in on a node; [Warden](WARDEN_SMB.md#kerberos) has it.
- SMB 1.
- The PROXY protocol in front of SMB (so `Smb.ProxyProtocol` is not offered); put SMB behind a TCP load balancer that
  keeps the client address, or allow the balancer's network in `ClientNetworks`, as the Docker stack needs ([FILES.md](FILES.md#turn-it-on)).

## Testing

- `SmbNode` and `SmbNodeMemory` (Test.Automated, Test.Xunit, Test.Nunit) run a real SMB client against a controller:
  the REST routes, a copy, rename, and edit of a tree, attributes and times, case-insensitive containers, share modes,
  locks, delete-on-close, durable handles over broken connections, guest and account access, durability, cross-protocol reads, and two controllers on one database
  (share modes, oplock breaks, and a killed controller's opens released after its lease).
- The SMB file tree writer (`smb` in `FileTreeWriters`) seeds containers for the object-view and client-matrix suites
  through an SMB client.
- `tests/files/failover/` kills and pauses one of two controllers under a Linux client that holds a lock and writes, and
  `tests/files/MANUAL.md` lists the checks for Windows and macOS.
- `tests/files/smb/` runs smbtorture, `mount.cifs` with pjdfstest, `smbclient`, Python `smbprotocol`, and cross-protocol checks in Docker
  against a controller, with the expected failures and their reasons. Its README lists the latest results and the known
  gaps (no SMB2 replay flag in OpenCIFS 0.4.0, no security descriptors, no named streams).
