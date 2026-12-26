# Node dashboard route inventory

Every page of the node dashboard, and, for file protocols, what it covers of `design/files/UX.md`. The sections and their
tabs come from `src/utils/navigation.js`; the routes are in `src/App.jsx`. A page that lands or moves changes this file.

## Routes

| Section | Page (URL) | View |
|---|---|---|
| Start | Home `/`, Connect to a node `/connect` | `HomeView`, `ConnectView` |
| Data | Containers `/data/containers` | `ContainersView` |
| Data | One container: Objects `/data/containers/:container`, Files `.../files?path=`, Snapshots `.../snapshots`, one snapshot `.../snapshots/:snapshot`, Lineage `.../lineage`, Renamed keys `.../key-renames` | `ObjectsView`, `FilesView`, `ContainerSnapshotsView`, `SnapshotDetailView`, `ContainerLineageView`, `KeyRenamesView` |
| Data | Objects `/data/objects`, Uploads `/data/uploads`, Search `/data/search`, Query `/data/query`, Backups `/data/backups`, Snapshots `/data/snapshots` | One view each |
| File sharing | NFS exports `/files/exports`, SMB shares `/files/shares`, SMB accounts `/files/accounts`, Open files and locks `/files/open-files`, Renamed keys `/files/key-renames` | `NfsExportsView`, `SmbSharesView`, `SmbAccountsView`, `FileHoldsView`, `KeyRenamesView` |
| Cluster | `/cluster`, `/cluster/storage-nodes/:id`, `/jobs` | `ClusterView`, `StorageNodeView`, `JobsView` |
| Storage | `/storage/overview`, `volumes`, `policies`, `jobs`, `rebalance`, `rebalance/:id` | One view each |
| Node | Capacity `/node/capacity`, Clients `/node/clients`, Settings `/node/settings` | `CapacityView`, `ClientsView`, `SettingsView` |
| Observe | Analytics `/analytics/:tab`, API Explorer `/explorer` | `AnalyticsView`, `ApiExplorerView` |

The old top-level paths (`/containers`, `/objects`, `/settings`, ...) redirect to their tabs with the query and the hash.

## File protocols: what existed before FP15, and what FP15 builds

"Existed" means built by an earlier item (FP5.4, FP8.4, FP3.10) and kept as it was.

| UX.md section | Before FP15 | FP15 |
|---|---|---|
| Containers: create dialog, Files section | Missing | Build: chunk size, name case, default owner, group, and permissions |
| Containers: Shared and Name case columns | Missing | Build. Shared reads one page of a thousand exports and one of shares |
| Containers: row menu (Browse files, Export over NFS, Share over SMB) | Missing | Build |
| Container detail: Files section | Missing | Build |
| Files tab | Missing | Build: browse, filter, upload files and folders, download, new folder, rename, move, delete, details, permissions |
| Objects: Open in Files, Show as objects | Missing | Build |
| File sharing: NFS exports | Existed, with a folder picker | Add `?add=<container>` and How to connect after a save |
| File sharing: SMB shares | Existed; the folder is typed | Add the folder picker |
| File sharing: SMB accounts | Existed | None |
| File sharing: Renamed keys, the container's tab, the Home line | Existed | Add Open in Files |
| Clients: Endpoints rows for NFS, MOUNT, SMB | Existed | None |
| Clients: SMB card | Existed; the Linux commands failed when pasted from top to bottom | Fix |
| Clients: NFS card | Missing, although the exports list linked to it | Build: Linux, macOS, Windows, `/etc/fstab`, troubleshooting |
| Settings: NFS and SMB cards | Existed | None |
| Settings: Files card | Missing | Build |
| Home: a protocol is on and nothing is shared | Missing | Build |
| Object details: file attributes | Existed | None |

FP16.6 added Open files and locks, which UX.md does not have.

## Differs from UX.md, on purpose

The product is followed where the two disagree.

- The chunk size is `PieceBytes` in the API (`Files.PieceBytes` is the default), not `ChunkBytes`.
- A container's chunk size, name case, and file defaults are set at creation. No route changes them, so the detail dialog
  has no Edit for them.
- A folder with things in it is deleted entry by entry from the browser, because the server removes only empty folders.
- Folders are listed first among the rows that are loaded. The server lists folders and files together by name, so "Load
  more" can add a folder above files that were there.
- Moving uses the folder picker of the NFS export dialog, one level at a time, not a tree.
- Upload progress counts files, and bytes of the files that are done. It is not a bar per file.
- Upload files and Upload folder are two buttons, not one with a menu. On a phone every action stays a button.
- The list names no count of items after a folder rename: the server renames a folder in one step and does not report it.
- `Files.EnforceModeBits`, `MaxLinkCount`, and `MaxSymlinkDepth` stay in the NFS card of Settings, where they were built.
