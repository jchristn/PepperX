# File protocols: what is not built yet

The target diagrams of the file protocols plan ([FILE_PROTOCOLS_PLAN.md](../../FILE_PROTOCOLS_PLAN.md), FP24.2 and FP24.3) that no
code backs yet. What is built was moved to [docs/ARCHITECTURE.md](../../docs/ARCHITECTURE.md) on 2026-12-25 (FP24.4) and deleted here.
When one of the parts below ships, move it there too.

- [Caching grants across controllers](#caching-grants-across-controllers)
- [Kerberos through Warden](#kerberos-through-warden)
- [Open points](#open-points)

## Caching grants across controllers

FP13. SMB oplocks and leases that every protocol respects are built, and are described in
[docs/ARCHITECTURE.md](../../docs/ARCHITECTURE.md#opens-and-locks-across-controllers). What is missing is NFS delegations. They join as a second
`ICachingGrantHolder`:

```mermaid
flowchart LR
    w["A change over any protocol"] --> svc["CachingGrantService"]
    svc -->|"who holds a grant?"| grants[("fs_caching_grants")]
    svc --> smb["SMB holder: oplocks and leases"]
    svc -.->|"not built"| nfs["NFS holder: delegations"]
    nfs -.->|"CB_RECALL"| nc["NFS client"]
    smb -->|"break"| sc["SMB client"]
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
- **Recall delivery to Warden.** Not needed: Warden grants no caching ([why](../../docs/WARDEN_SMB.md#locks-and-share-modes)). DX.md's WebSocket
  `FileGrantRecall` events stay a proposal.
- **Inline content** (F21). The content form exists, and no protocol writes it yet.
