# SMB through Warden

PepperX.Warden serves a tenant's containers to Windows, macOS, and Linux as SMB shares, with authentication, roles, and
audit (archive/FILE_PROTOCOLS_PLAN.md FP10). It hosts the [OpenCIFS](https://github.com/jchristn/OpenCIFS) 0.4.0 server itself
(SMB 2.0.2 to 3.1.1) and reaches files through the nodes' [filesystem API](FILESYSTEM_API.md). SMB on a node, without
Warden, is in [SMB.md](SMB.md), and [FILES.md](FILES.md#through-warden) has the steps for the Docker stack.

SMB is off in two places until someone turns it on: the listener (`dataPlane.smb.enabled`, the system administrator)
and each tenant (`smb.enabled`, the tenant administrator).

## Contents

- [Turn it on](#turn-it-on)
- [Signing in](#signing-in)
- [Kerberos](#kerberos)
- [Signing and encryption](#signing-and-encryption)
- [Connecting](#connecting)
- [Shares and tenants](#shares-and-tenants)
- [Roles](#roles)
- [Locks and share modes](#locks-and-share-modes)
- [Previous versions](#previous-versions)
- [Change notifications](#change-notifications)
- [Audit, history, and telemetry](#audit-history-and-telemetry)
- [Settings](#settings)
- [Known gaps](#known-gaps)
- [Testing](#testing)

## Turn it on

1. Enable the listener and restart Warden:

   ```json
   {
     "dataPlane": {
       "smb": {
         "enabled": true,
         "serverHostnames": [ "warden.example.com" ]
       }
     }
   }
   ```

   Port 445 needs privileges on Linux and macOS. In a container, publish it (`-p 445:445`).

2. As the tenant administrator, turn SMB on with at least one sign-in method, on the dashboard's **Access > File
   protocols** page or with [the management API](WARDEN_REST_API.md#file-protocols):

   ```bash
   curl -X PUT http://127.0.0.1:9000/v1.0/tenants/$TENANT/file-protocols \
     -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
     -d '{"smb":{"enabled":true,"accessKey":true,"password":true}}'
   ```

3. For people who sign in with a password, set one on the user (**Access > Users > SMB password**, or
   [the API](WARDEN_REST_API.md#smb-passwords)).

## Signing in

| Method | Tenant setting | User name | Password |
|---|---|---|---|
| Access key | `smb.accessKey` | The access key | The secret key. The credential's mode must be `SignedRequest` or `Hybrid` |
| SMB password | `smb.password` | The user's ID (`usr_...`) | The user's SMB password |
| Kerberos | `smb.kerberos` | | None: the client presents a ticket ([Kerberos](#kerberos)) |

Access keys and SMB passwords use NTLMv2. Guests, anonymous sessions, and SMB 1 are always refused.

An SMB password is separate from the login password and must differ from it, because SMB needs a reusable hash of it.
Warden keeps the NT hash, encrypted with `auth.secretEncryptionKey`, and never returns it. It has 12 to 256 characters.
For an access key the hash is computed from the stored secret at each sign-in and is not kept.

A session ends when its credential or user is disabled, its secret or SMB password changes, or the tenant turns SMB or the
method off, or changes the encryption policy.

## Kerberos

A user with a ticket of the tenant's realm (Active Directory, Samba, or an MIT KDC) signs in without a password of Warden's.

1. In the realm, make a service principal `cifs/<host>` for every name clients connect to, with an AES key, and export it to a keytab.
   With an MIT KDC:

   ```bash
   kadmin.local -q "addprinc -randkey cifs/warden.example.com@CORP.EXAMPLE"
   kadmin.local -q "ktadd -k warden.keytab cifs/warden.example.com@CORP.EXAMPLE"
   ```

   In Active Directory, set the name on an account of its own (`setspn -S cifs/warden.example.com svc-warden`), allow it AES
   encryption, and export the keytab with `ktpass`.
2. As the tenant administrator, register the realm, upload the keytab, and map principals to users, on **Access > File protocols** or
   with [the API](WARDEN_REST_API.md#file-protocols). A keytab may hold `nfs/` keys too.
3. Turn `smb.kerberos` on.
4. Connect by that host name, not by an address. A Windows PC in the domain needs only `net use Z: \\warden.example.com\shop`. Elsewhere run
   `kinit alice@CORP.EXAMPLE` first:

   | Client | Command |
   |---|---|
   | macOS | `open 'smb://warden.example.com/shop'` |
   | Linux | `sudo mount -t cifs -o sec=krb5,cruid=$(id -u),uid=$(id -u),gid=$(id -g),vers=3.1.1,iocharset=utf8,nosharesock //warden.example.com/shop /mnt/shop` (needs `cifs.upcall`, from `cifs-utils`, and `keyutils`) |
   | smbclient | `smbclient //warden.example.com/shop --use-kerberos=required` |

- **The realm of the ticket names the tenant.** The client's principal must map to a user of that same tenant, also when it comes from
  another realm the first one trusts. That other realm has to be registered by the tenant too.
- **Kerberos signs in a user,** with the user's roles, never a credential.
- Tickets with AES keys are accepted. RC4 and DES are not; such keys in a keytab are ignored.
- The clocks of the client, the KDC, and Warden must agree within five minutes.
- A session ends when the user, the mapping, the realm, or its keytab goes or is disabled. Replacing a keytab with a new key does not end
  sessions, but clients need a new ticket for the next one. A session may outlast its ticket.
- A ticket Warden has no key for is answered `SEC_E_NO_CREDENTIALS`, any other refused one `STATUS_LOGON_FAILURE`. The reason is in
  the audit log.
- A sign-in sent twice to one Warden is refused. Several Wardens do not share what they have seen. A sign-in copied to another one
  is accepted there, but gives nothing: every session is signed with a key that only the ticket's owner has.
- Without `kerberos` in `files.allowedSmbMethods` the listener does not offer it to clients.

## Signing and encryption

Every session is signed. `smb.encryption` sets what SMB 3 sessions must do:

| Policy | SMB 3.0, 3.0.2, 3.1.1 | SMB 2.0.2, 2.1 |
|---|---|---|
| `preferred` (default) | Encrypted when the client can, else signed | Signed, not encrypted |
| `required` | Encrypted; a client that cannot is refused | Signed, not encrypted |
| `off` | Signed | Signed, not encrypted |

With `preferred` a client needs no option: Warden turns encryption on for every SMB 3 client that can encrypt. With `required`, add `seal`
to the options of `mount -t cifs` and `--client-protection=encrypt` to `smbclient`, as the dashboard does.

**SMB 2 sessions are never encrypted, even with `required`.** Anyone on the network path can read them. Set
`dataPlane.smb.minDialect` to `3.0` to refuse them for every tenant.

## Connecting

The share is the container name. **Data > Shares** lists them, and **Data > Connect** fills these commands in. An access key
can do nothing until it and the user who owns it each have a role (**Access > Assignments**, under **Credential scopes** and
**User role assignments**).

| Client | Command |
|---|---|
| Windows | `net use Z: \\warden.example.com\shop /user:ACCESS_KEY *` |
| macOS | `open 'smb://ACCESS_KEY@warden.example.com/shop'` |
| Linux | `sudo mount -t cifs -o username=ACCESS_KEY,uid=$(id -u),gid=$(id -g),vers=3.1.1,iocharset=utf8,nosharesock //warden.example.com/shop /mnt/shop` |
| smbclient | `smbclient //warden.example.com/shop -U ACCESS_KEY` |

- `iocharset=utf8` keeps names with accents or other scripts intact. Without it, a Linux kernel whose default character set
  is Latin-1 stores such names wrongly. If the mount answers `mount error(79)`, the kernel lacks the `nls_utf8` module:
  install the package that holds it (`linux-modules-extra-$(uname -r)` on Ubuntu).
- Most Windows versions connect only to port 445. Windows 11 24H2 and later accept `/TCPPORT:`.
- **One tenant per connection.** The first sign-in ties the connection to its tenant, and a sign-in of another tenant on it is
  refused and audited. The Linux client shares one connection between mounts of the same server, so give each mount
  `nosharesock`. On Windows use a separate host name for each tenant.

## Shares and tenants

A connection sees its tenant's active containers, by name, ignoring case. A container made later appears on the next
connection. At most 16384 are offered.

| The share is | Answer |
|---|---|
| A container the caller may read | Connected |
| A container of the tenant the caller may not read | `STATUS_ACCESS_DENIED`, audited |
| A container that is not offered over SMB | `STATUS_ACCESS_DENIED`, audited with the reason |
| Another tenant's container, or none at all | `STATUS_BAD_NETWORK_NAME`, the same for both |

Shares cannot be listed by a client (`net view`, `smbclient -L`); type the name.

Every container is offered while the tenant offers SMB. An administrator of the tenant or of the container can withdraw one, or let
NFS and SMB clients only read it: in the container's details in the dashboard, or with
[`PUT .../file-access`](WARDEN_REST_API.md#file-access). It never grants anything. Connected clients of every Warden follow within
seconds: every request to a withdrawn share is refused with `STATUS_ACCESS_DENIED`, and one to a read-only share when it would change
something, administrators included. Open files of such a client no longer keep others from the file, and their locks are released.
When the container is offered again the connection goes on.

## Roles

Every request is authorized against the container, so a grant or a removal takes effect without a new connection. A refusal is
audited with `protocol` `Smb`.

| SMB operation | Permission |
|---|---|
| Tree connect | `Container:Read` |
| Open to read, read, list a folder, query information | `Object:Read` |
| Create a file or folder | `Object:Create`, and `Object:Update` when opened to write |
| Open to write, write, flush, set attributes, times, or size, rename | `Object:Update` |
| Byte-range lock, shared or exclusive | `Object:Update` |
| Delete, delete on close, rename over an existing name | `Object:Delete` |
| List or open previous versions | The above, and `SnapshotContent:Read` |

A caller refused a lock sees `STATUS_INVALID_PARAMETER`.

## Locks and share modes

A caller who may only read cannot hold up a writer:

- A caller without `Object:Update` cannot lock a byte range.
- Its share modes block nobody. A viewer that opens a file with "deny write" still reads, and others still write.
- Nobody gets an oplock or a lease, so no write waits for a client of Warden to answer. A write through Warden does take back what SMB and NFS
  clients of the nodes themselves cache ([SMB.md](SMB.md#what-breaks-a-clients-cache)).

Oplocks and leases stay off on purpose, because a client that caches does not ask Warden any more:

- Warden checks every request against the caller's permissions, the container's sharing, read-only, and withdrawal, and writes it to the audit
  log. Reads and opens from a client's cache would skip all of that, so withdrawing a container would not take effect at once.
- Writes that a client cached could be refused when it sends them, because its container became read-only or its permission is gone. They
  would be lost after the program was told that they succeeded.
- A break would have to go from a node through Warden to the client, and its answer back. The nodes have no such channel, and one that a
  Warden could not answer would hold up writers of every protocol for the recall timeout.

A caller who loses `Object:Update` loses its locks and share modes within a second or so.

The nodes hold opens, share modes, locks, and pending deletes. They hold between any number of Wardens, NFS through Warden, and
SMB and NFS on the nodes.

- **A node stops.** Nothing is lost. Warden goes on with another node.
- **No node answers.** Opens, locks, reads, and writes are refused. Closing and unlocking succeed, and Warden tells the nodes when
  they are back. A file closed meanwhile that was marked for deletion is not deleted.
- **Warden stops or dies.** Its clients reconnect and open their files again. After a crash, what they held is released when the
  nodes' lease (`Files.LockLeaseSeconds`) ends.

Every open, lock, read, write, and close asks a node first, which costs one round trip.

A client that disappears without closing its connection keeps its opens and locks until the connection ends. A tenant's administrator
can release them: **Open files and locks** in the dashboard, or [the management API](WARDEN_REST_API.md#open-files-and-locks).
[SMB.md](SMB.md#a-client-that-vanished) says how a proxy in front should be set up.

## Previous versions

A container's snapshots are previous versions, as on a node, with the same limits ([SMB.md](SMB.md#previous-versions)). Warden checks
the live path first, as for any request, and then `SnapshotContent:Read` on the container. A caller without it gets
`STATUS_ACCESS_DENIED`, and the refusal is audited. Of the built-in roles, `TenantAdmin` and `ContainerAdmin` have it; give
others a custom role.

## Change notifications

A client that watches a folder hears of changes made over every protocol, through every Warden, and at the nodes, as long as its
credential may read the container. Warden learns of them from the nodes' object events (`backend.websocketsPort`).

- A client may hear twice of a change made on its own connection.
- Changes made while the events are not available are not reported. Refresh to see them.

## Audit, history, and telemetry

- Refused sign-ins, tree connects, and operations are audited with `protocol` `Smb`, as are setting and removing an SMB password
  (`SmbPasswordSet`, `SmbPasswordRemoved`).
- The first use of a credential in each `audit.credentialUsedIntervalSeconds` is audited. A sign-in with an SMB password or by Kerberos is
  not audited, but shows in request history.
- Request history has one entry per connection, with its operations and denials.
- Metrics use `protocol="smb"`: `warden_requests_total` by outcome, `warden_file_operation_duration_seconds` by operation and
  outcome, `warden_request_duration_seconds` for the stages `authorize` and `backend`, and the connection gauge. Calls to nodes
  count under the surface `smb`. A permission answered from the cache is not timed as `authorize`.
- `LOCK` counts locks and unlocks, once here and once on the node that holds the state. A lock that waits or is refused because of
  another client's lock is not counted: OpenCIFS decides that before Warden is asked. A lock the role does not allow is `denied`
  here and does not reach a node.
- Each operation has a span `smb <OPERATION>` that holds its node calls, except `LOCK`, whose node calls stand beside it. It names
  no file, tenant, or user.
- `PepperX.Warden - Protocols` in Grafana shows all of this. [TELEMETRY.md](TELEMETRY.md#nfs-and-smb) has the metrics of the nodes.

## Settings

Settings are under `dataPlane.smb` in `warden.json` and take effect at the next start, unless marked Live.

| Setting | Environment | Range, default |
|---|---|---|
| `enabled` | `PEPPERX_WARDEN_SMB_ENABLED` | false |
| `hostname` | | `*` or an IP address |
| `serverHostnames` (Live) | `PEPPERX_WARDEN_SMB_SERVER_HOSTNAMES` | The names clients connect to; empty uses the machine's name |
| `port` | `PEPPERX_WARDEN_SMB_PORT` | 1 to 65535, 445 |
| `minDialect` | `PEPPERX_WARDEN_SMB_MIN_DIALECT` | `2.0.2`, `2.1`, `3.0`, `3.0.2`, `3.1.1`; 2.0.2 |
| `maxDialect` | `PEPPERX_WARDEN_SMB_MAX_DIALECT` | The same; 3.1.1 |
| `maxConnections` | | 1 to 65536, 1024 |
| `nodeTimeoutMs` | | 1000 to 300000, 30000 |
| `nodeConnections` | | 1 to 1024, 64 |
| `previousVersions` | | true: offer snapshots as previous versions |
| `proxyProtocol.enabled`, `trustedProxies` | `PEPPERX_WARDEN_SMB_PROXY_PROTOCOL`, `PEPPERX_WARDEN_SMB_TRUSTED_PROXIES` | false, none: take the client's address from a PROXY v1 or v2 header, from these load balancers (addresses or CIDR) only |
| `proxyProtocol.headerTimeoutMs` | | 100 to 60000, 5000: how long a header may take to arrive |

`files.allowedSmbMethods` (`PEPPERX_WARDEN_FILES_ALLOWED_SMB_METHODS`, Live) caps the methods tenants may turn on:
`accessKey`, `password`, and `kerberos` by default. Removing one refuses it for every tenant.

Warden sends its SMB calls to one node until that one cannot be reached, because a file's buffered writes and their commit must meet on
the same node. `backend.nodeHostname` therefore has to resolve to the nodes' own addresses. Where it names a load balancer in
front of several nodes, list the nodes in `backend.nodes` instead.

Behind a TCP load balancer turn `proxyProtocol` on, there and here. Without it every client has the balancer's address, in the audit log
and for the limit on failed sign-ins, so one client with a wrong password can lock out all of them. The Docker stack has it on.

## Known gaps

- **No durable handles.** A client that loses its connection opens its files again.
- **Kerberos sessions do not end with their ticket.** OpenCIFS has no session expiry.
- **Kerberos has not been tried with Windows, macOS, or Active Directory,** only with an MIT KDC and `smbclient`.
- **Volume size** is a constant, not the space left.

## Testing

`WardenSmb` and `WardenSmbKerberos` run in process with the OpenCIFS client. [`tests/files/warden-smb`](../tests/files/warden-smb/README.md) runs
`smbclient` and the Linux kernel client in a container, and `smbclient` with tickets of an MIT KDC.
