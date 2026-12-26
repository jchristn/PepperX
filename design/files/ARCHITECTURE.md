# File protocols: what is not built yet

The target diagrams of the file protocols plan ([FILE_PROTOCOLS_PLAN.md](../../FILE_PROTOCOLS_PLAN.md), FP24.2 and FP24.3) that no
code backs yet. What is built was moved to [docs/ARCHITECTURE.md](../../docs/ARCHITECTURE.md) on 2026-12-25 (FP24.4) and deleted here.
When one of the parts below ships, move it there too.

- [Caching grants across controllers](#caching-grants-across-controllers)
- [Kerberos through Warden](#kerberos-through-warden)
- [Open points](#open-points)

## Caching grants across controllers

FP13: NFS delegations, and SMB oplocks and leases that every protocol respects (F11). Locks, opens, and share reservations are already
cluster-wide, and SMB oplocks already work between SMB clients of different controllers. What is missing is a grant that a write over
another protocol recalls.

```mermaid
flowchart TB
    nc["NFS client X"]
    sc["SMB client Y"]
    oc["S3 client Z"]
    c1["controller 1<br/>OpenNFS"]
    c2["controller 2<br/>OpenCIFS"]
    c3["controller 3<br/>S3 handler"]
    grants[("PostgreSQL: caching grants<br/>NFS delegations, SMB oplocks,<br/>file and directory leases")]
    notify["LISTEN/NOTIFY<br/>ObjectEventBus fan-out"]
    nc --> c1
    sc --> c2
    oc --> c3
    c1 -->|"grant a delegation"| grants
    c2 -->|"grant a lease"| grants
    c3 -->|"a write checks grants on the object"| grants
    c3 -.->|"publish: recall"| notify
    notify -.->|"recall a delegation"| c1
    notify -.->|"break a lease"| c2
```

A conflicting access waits for the recall or break, bounded by `Files.RecallTimeoutSeconds` (15), then the grant is revoked:

```mermaid
sequenceDiagram
    participant Z as S3 client
    participant C3 as Controller 3
    participant P as PostgreSQL
    participant C1 as Controller 1
    participant X as NFS client X
    Z->>C3: PUT build/out.log
    C3->>P: Grants on object 3002? X holds a write delegation through controller 1
    C3->>P: NOTIFY recall 3002
    P-->>C1: Recall 3002
    C1->>X: CB_RECALL
    X->>C1: Flush its cached writes, then DELEGRETURN
    C1->>P: Commit X's writes, delete the grant
    P-->>C3: Grant gone (or RecallTimeoutSeconds passed: revoke it)
    C3->>P: Commit the PUT under the object's lock
    C3-->>Z: 200
```

## Kerberos through Warden

SMB ships this (FP10.2b) and `docs/ARCHITECTURE.md` shows it; NFS waits for OpenNFS 0.4.0. It adds a third way to identify a client; authorization and the tenant mapping after it are those of
`docs/ARCHITECTURE.md`.

```mermaid
flowchart LR
    nfsk["NFS: RPCSEC_GSS ticket<br/>(krb5, krb5i, krb5p)"]
    smbk["SMB: Kerberos ticket"]
    kdc["Tenant KDC"]
    krb["Principal in the tenant's realm<br/>(keys from the tenant's keytab)<br/>to a user by the principal map"]
    gate["Tenant gate: protocol enabled, method allowed"]
    kdc -.->|"tickets"| nfsk
    kdc -.->|"tickets"| smbk
    nfsk --> krb
    smbk --> krb
    krb --> gate
```

## Open points

- **Host ports in `compose.memory.yaml` and `compose.single.yaml`.** FP18.1 names only `compose.yaml` and `compose.warden.yaml`, so the other two have
  no lines for NFS and SMB. They move every port so that stacks can run side by side, and Windows, the Finder, and NFSv3 need the standard numbers.
- **Keeping NFSv4 locks through Switchboard.** A client has to reach another controller 120 to 150 seconds after its own failed, and Switchboard 7.6 moves
  it at once. It needs a setting there that delays failover on a TCP endpoint.
- **Recall delivery to Warden.** DX.md proposes WebSocket `FileGrantRecall` events, pending FP13.
- **Inline content** (F21). The content form exists, and no protocol writes it yet.
