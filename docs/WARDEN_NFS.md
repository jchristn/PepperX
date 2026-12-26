# NFS through Warden

PepperX.Warden serves a tenant's containers over NFSv3, NFSv4.0, v4.1, and v4.2, with authentication, roles, and audit
(FILE_PROTOCOLS_PLAN.md FP9). It hosts the [OpenNFS](https://github.com/jchristn/OpenNFS) 0.3.1 server itself and reaches
files through the nodes' [filesystem API](FILESYSTEM_API.md). NFS on a node, without Warden, is in [NFS.md](NFS.md),
and [FILES.md](FILES.md#through-warden) has the steps for the Docker stack.

NFS is off in two places until someone turns it on: the listener (`dataPlane.nfs.enabled`, the system administrator)
and each tenant (`nfs.enabled`, the tenant administrator).

## Contents

- [Turn it on](#turn-it-on)
- [Authentication](#authentication)
- [Mounting](#mounting)
- [Roles](#roles)
- [Containers](#containers)
- [Owners and mode bits](#owners-and-mode-bits)
- [Locks](#locks)
- [Snapshots](#snapshots)
- [Audit, history, and telemetry](#audit-history-and-telemetry)
- [Settings](#settings)
- [Known gaps](#known-gaps)
- [Testing](#testing)

## Turn it on

1. Give Warden a server certificate and enable the listener, then restart it:

   ```json
   {
     "dataPlane": {
       "nfs": {
         "enabled": true,
         "pemCertificateFile": "/etc/pepperx/warden.pem",
         "pemPrivateKeyFile": "/etc/pepperx/warden.key",
         "serverHostnames": [ "warden.example.com" ]
       }
     }
   }
   ```

2. As the tenant administrator, turn NFS on and allow client certificates, on the dashboard's **Access > File protocols**
   page or with [the management API](WARDEN_REST_API.md#file-protocols):

   ```bash
   curl -X PUT http://127.0.0.1:9000/v1.0/tenants/$TENANT/file-protocols \
     -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
     -d '{"nfs":{"enabled":true,"tls":"allowed"}}'
   ```

3. Register the client's certificate on a credential ([Client certificates](WARDEN_REST_API.md#client-certificates)).

## Authentication

| Method | Tenant setting | The caller is |
|---|---|---|
| Client certificate over RPC-with-TLS (RFC 9289, TLS 1.3) | `nfs.tls`: `off`, `allowed`, `required` | The credential the certificate is registered on |
| Kerberos (`krb5`, `krb5i`, `krb5p`) | `nfs.kerberos`: `off`, `allowed`, `required`, and `nfs.kerberosMinimumFlavor` | The user the principal maps to. Realms, keytabs, and mappings can be registered now; tickets are accepted once OpenNFS 0.4.0 ships |
| AUTH_SYS alone | None | Nobody. It is refused and audited |

A certificate is pinned by its SHA-256 thumbprint, so a self-signed one works. Set `dataPlane.nfs.clientCaPemFile` to also
require a chain to your own authority. Each call is authenticated by the connection it arrives on, so a session or
filehandle copied to another connection carries no rights.

## Mounting

The export is the tenant's container name. Mounting `/` over NFSv4 lists the containers the caller may read.

The dashboard's **Data > Connect** page fills these commands in for a container. First make a certificate on the client, and
register what it prints on a credential (**Access > Credentials**, then Client certificates on its row). The credential needs
a role that reads the container:

```bash
sudo mkdir -p /etc/pki/nfs && sudo openssl req -x509 -newkey rsa:3072 -sha256 -nodes -days 365 -subj "/CN=$(hostname)" -addext "extendedKeyUsage=clientAuth" -keyout /etc/pki/nfs/client.key -out /etc/pki/nfs/client.pem && sudo chmod 600 /etc/pki/nfs/client.key && sudo cat /etc/pki/nfs/client.pem
```

On Linux, RPC-with-TLS needs a kernel with `xprtsec=` (6.5 or later) and `tlshd` from ktls-utils:

```ini
# /etc/tlshd.conf
[authenticate.client]
x509.certificate= /etc/pki/nfs/client.pem
x509.private_key= /etc/pki/nfs/client.key
x509.truststore= /etc/pki/nfs/warden-ca.pem
```

```bash
sudo mount -t nfs -o vers=4.2,xprtsec=mtls warden.example.com:/shop /mnt/shop
```

**One identity per host.** The Linux client recognizes one server behind several addresses (server trunking, RFC 8881
2.10.5) and sends every NFSv4.1 and v4.2 mount through the session it already has. Two mounts of one Warden from one
host therefore act as whichever certificate connected first, even through different addresses. Use separate hosts or
network namespaces for separate identities.

## Roles

Every operation is authorized against the container, and a refusal is audited with `protocol` `Nfs`.

| NFS operation | Permission |
|---|---|
| MOUNT, and appearing in the export list | `Container:Read` |
| GETATTR, LOOKUP, READDIR, READ, READLINK | `Object:Read` |
| CREATE, MKDIR, SYMLINK, LINK | `Object:Create` |
| WRITE, COMMIT, SETATTR, RENAME, LOCK | `Object:Update` |
| REMOVE, RMDIR, a RENAME onto an existing name | `Object:Delete` |
| LOCKT, LOCKU, NLM TEST, UNLOCK, and CANCEL | `Object:Read` |
| Anything in `.snapshot` | The above, and `SnapshotContent:Read` |

An application on a client may see a write succeed and the refusal later: the kernel sends the data on `fsync` or
`close`, and that call returns the error.

## Containers

Every container is offered while the tenant offers NFS. An administrator of the tenant or of the container can withdraw one, or let
NFS and SMB clients only read it: in the container's details in the dashboard, or with
[`PUT .../file-access`](WARDEN_REST_API.md#file-access). It never grants anything.

| Setting | A new client | A client that has it mounted |
|---|---|---|
| `nfs` false | The container is on no export list, and cannot be mounted or found under `/` | Every call is refused with `EACCES`. When it is offered again the mount goes on |
| `readOnly` true | Mounts it and reads | Reads. Whatever changes anything, and every lock, is refused with `EACCES`, administrators included; NLM locks it holds are released |

Changes reach clients of every Warden within seconds. An NFSv4 client can still unlock. Refusals are audited with the reason.

## Owners and mode bits

New files belong to the caller's POSIX uid and gid, which Warden allocates per tenant for users and credentials. Mode bits
are stored and shown. They are enforced only when `files.enforceModeBits` is on; roles always apply.

## Locks

NFSv3 locks (NLM) and NFSv4 locks are decided in one place, so a v3 and a v4 client conflict. Taking a lock, shared or
exclusive, needs `Object:Update`, because it can hold up writers. Testing and releasing need only `Object:Read`.

An NLM caller that may not lock gets `NLM4_FAILED`, which Linux reports as `ENOLCK`.

The nodes hold every lock and open. They hold between any number of Wardens, SMB through Warden, and NFS and SMB on the nodes,
and all of these share the nodes' lease (`Files.LockLeaseSeconds`) and grace period (`Nfs.GracePeriodSeconds`).

- **A node stops.** Nothing is lost. Warden goes on with another node.
- **No node answers.** Opens and locks wait or are refused, never granted. Closing and unlocking succeed, and Warden tells the
  nodes when they are back. A client that waits longer than the lease loses what it held.
- **Warden restarts.** Clients reclaim their opens and locks in the grace period. During it nobody, on any server of the
  cluster, gets a new lock. A Warden knows itself by host name and NFS port: keep both across a restart, for example with a
  fixed container host name.
- **Warden does not come back.** Its clients' locks are released after the lease, the nodes' next janitor run
  (`Cluster.JanitorIntervalSeconds`), and a grace period.
- **Warden starts without a node.** It starts, and NFS starts listening when a node answers.

Every open, lock, unlock, and close costs one request to a node and one database commit, where it was a memory lookup before:
milliseconds, not fractions of one. NFS reads and writes do not ask, except in a grace period.

NFSv4 clients have a lease. NFSv3 clients do not, so Warden releases a v3 client's locks when:

- its credential or user is disabled, or loses `Object:Update` on the container (within about 10 seconds);
- it restarts and asks for a lock again;
- it makes no call for `lockClientTimeoutSeconds`, and its host then does not answer three probes of TCP port 111. A refused
  connection is an answer. A host that never answered a probe, such as one whose firewall drops them, keeps its locks.

What stays, a tenant's administrator releases: **Open files and locks** in the dashboard, or
[the management API](WARDEN_REST_API.md#open-files-and-locks). The Warden that serves the client lets go of the lock too. A client that
is still there loses it without being asked ([what it sees](REST_API.md#open-files-and-locks)).

## Snapshots

Every folder has a hidden `.snapshot` with the container's snapshots, as on a node ([NFS.md](NFS.md#snapshots)). Warden checks the
live folder first, as for any call, and then `SnapshotContent:Read` on the container. A caller without it is refused, and the refusal
is audited: NFSv3 clients see `EACCES`, NFSv4 clients `ENOENT`, because OpenNFS answers a refused lookup as a missing name there. Of the built-in roles, `TenantAdmin` and `ContainerAdmin` have it; give others a custom role.

A deleted snapshot answers `ESTALE` within about two seconds. Locking a file in a snapshot needs `Object:Update`, as on a live file.

## Audit, history, and telemetry

- Refused calls and mounts are audited with `protocol` `Nfs`.
- Request history has one entry per connection, with who called first, its calls, and its refusals. OpenNFS does not say when a
  connection ends, so the entry is written after 5 minutes without a call, or when Warden stops. A connection that calls again
  after that gets another entry. One whose caller was never accepted has status 401.
- Metrics use `protocol="nfs"`: `warden_requests_total` by outcome, `warden_file_operation_duration_seconds` by operation and
  outcome, `warden_request_duration_seconds` for the stages `authenticate`, `authorize`, and `backend`, and the connection gauge,
  which counts connections that called in the last 5 minutes. Calls to nodes count under the surface `nfs`. A permission answered
  from the cache is not timed as `authorize`.
- `OPEN`, `CLOSE`, `LOCK`, `LOCKT`, and `LOCKU` are counted once here and once on the node that holds the state. A call that no
  node answered is a `backend_error`. A lock the role does not allow is `denied` here and does not reach a node.
- Each operation has a span `nfs <OPERATION>` that holds its node calls. It names no file, tenant, or user.
- `PepperX.Warden - Protocols` in Grafana shows all of this. [TELEMETRY.md](TELEMETRY.md#nfs-and-smb) has the metrics of the nodes.

## Settings

Settings are under `dataPlane.nfs` in `warden.json` and take effect at the next start, unless marked Live.

| Setting | Environment | Range, default |
|---|---|---|
| `enabled` | `PEPPERX_WARDEN_NFS_ENABLED` | false |
| `hostname` | | `*` or an IP address |
| `serverHostnames` (Live) | `PEPPERX_WARDEN_NFS_SERVER_HOSTNAMES` | The names clients mount; empty uses the machine's name |
| `port` | `PEPPERX_WARDEN_NFS_PORT` | 1 to 65535, 2049 |
| `mountPort` | `PEPPERX_WARDEN_NFS_MOUNT_PORT` | 1 to 65535, 20048 |
| `lockManagerPort` | `PEPPERX_WARDEN_NFS_LOCK_MANAGER_PORT` | 1 to 65535, 32803 |
| `rpcBindPort` | `PEPPERX_WARDEN_NFS_RPCBIND_PORT` | 0 (off) to 65535, 111 |
| `enableV3`, `enableV40`, `enableV41`, `enableV42` | | true |
| `pemCertificateFile`, `pemPrivateKeyFile` | `PEPPERX_WARDEN_NFS_TLS_CERTIFICATE`, `PEPPERX_WARDEN_NFS_TLS_KEY` | none |
| `clientCaPemFile` | `PEPPERX_WARDEN_NFS_CLIENT_CA` | none |
| `requireTls` | `PEPPERX_WARDEN_NFS_REQUIRE_TLS` | false |
| `maxConnections` | | 1 to 65536, 1024 |
| `maxIoBytes` | | 65536 to 4194304, 1048576 |
| `attributeCacheMs` | | 0 to 10000, 1000 |
| `nodeTimeoutMs` | | 1000 to 300000, 30000 |
| `nodeConnections` | | 1 to 1024, 64 |
| `lockClientTimeoutSeconds` | | 0 (never), or 30 to 86400; 600 |
| `snapshotDirectory` | | true: a hidden `.snapshot` in every folder |
| `proxyProtocol` | | off |

`files.allowedNfsMethods` (`PEPPERX_WARDEN_FILES_ALLOWED_NFS_METHODS`) caps what tenants may enable.

Warden sends its NFS calls to one node until that one cannot be reached, because a file's buffered writes and their commit must meet on
the same node. `backend.nodeHostname` therefore has to resolve to the nodes' own addresses. Where it names a load balancer in
front of several nodes, list the nodes in `backend.nodes` instead.

Warden subscribes to the nodes' object events (the nodes' WebSocket port, `backend.websocketsPort`) and drops cached attributes
when an object changes, so a change made through another Warden or another protocol shows at once, and in a folder's times
within about 300 ms. When the events are not available (the port is closed, or `Notifications.Enabled` is off on the nodes),
Warden logs a warning, keeps trying, and a change shows after at most `attributeCacheMs`.

## Known gaps

- **NFSv3 clients are not told that Warden restarted** (there is no status monitor, NSM), so a v3 client does not reclaim its
  locks by itself and loses them when the grace period ends. Use NFSv4 where locks must outlive a restart.
- **A waiting NFSv3 lock is not called back** when it becomes free. The client asks again, after up to 30 seconds on Linux.
- **NFSv4 locks of a client that lost its access**, or whose container was withdrawn or made read-only, stay until the client's lease ends, it unlocks, or an administrator releases them.
- **Two NFSv4 clients that give the same name** are one client to OpenNFS 0.3.1, whatever their certificates: the second ends the
  first one's opens and locks. It gets no access to them. Give hosts distinct names.
- **Kerberos** tickets need OpenNFS 0.4.0.
- An NFSv4.0 client that opens a file in a container it may not use any more gets an RPC error (an I/O error), not "Permission denied":
  OpenNFS lets that one refusal out as `SYSTEM_ERR`. The open is refused all the same.
- The OpenNFS 0.3.1 gaps in [NFS.md](NFS.md#known-gaps) (special files, NFSv3 owners, ACCESS, EPERM, space) apply here too.

## Testing

`tests/files/warden-nfs` holds two harnesses, described in its [README](../tests/files/warden-nfs/README.md): the WardenNfs
suite in a Linux container (TLS 1.3 client certificates, which .NET on macOS lacks), and the Linux kernel client.
