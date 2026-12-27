# File protocols: open points of the architecture

Every target diagram of the file protocols plan ([archive/FILE_PROTOCOLS_PLAN.md](../../archive/FILE_PROTOCOLS_PLAN.md), FP24.2 and FP24.3) is built, was moved
to [docs/ARCHITECTURE.md](../../docs/ARCHITECTURE.md), and was deleted here (FP24.4), last Kerberos and the caching grants (FP13) on
2026-12-26. These points are open:

- **Host ports in `compose.memory.yaml` and `compose.single.yaml`.** FP18.1 names only `compose.yaml` and `compose.warden.yaml`, so the other two have
  no lines for NFS and SMB. They move every port so that stacks can run side by side, and Windows, the Finder, and NFSv3 need the standard numbers.
- **Keeping NFSv4 locks through Switchboard.** A client has to reach another controller 120 to 150 seconds after its own failed, and Switchboard 7.6 moves
  it at once. It needs a setting there that delays failover on a TCP endpoint.
- **Recall delivery to Warden.** Not needed: Warden grants no caching (why: [SMB](../../docs/WARDEN_SMB.md#locks-and-share-modes),
  [NFS](../../docs/WARDEN_NFS.md#no-delegations)). DX.md's WebSocket `FileGrantRecall` events stay a proposal.
- **Inline content** (F21). The content form exists, and no protocol writes it yet.
