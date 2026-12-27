# File protocols: UX design

Work item FP20 of `archive/FILE_PROTOCOLS_PLAN.md`. Build the node dashboard, the Warden dashboard, the Connect pages, and every
message a person reads about NFS and SMB from this file. Where it and the plan disagree, this file holds for what people
see, and [Changes to the plan](#changes-to-the-plan) lists the plan text to change. Choices the plan does not make are
marked **Proposed**; each needs the maintainer's nod in FP20.4.

UX and DX design by an agent reviewer, 2026-12-23. The reviewer did not design the storage model or build any of it, and
worked from the plan at `feature/v0.7.0` 2f28a936, `DASHBOARD_STYLE_AND_USABILITY.md`, `FRONTEND_ARCHITECTURE.md`, and
`I18N.md`. Routes, fields, and error codes are those of `design/files/DX.md`, written in the same pass.

## Contents

- [How to read this file](#how-to-read-this-file)
- [Design decisions](#design-decisions)
- [Words](#words)
- [Journeys](#journeys)
- [Navigation and route inventory](#navigation-and-route-inventory)
- [What each deployment shape shows](#what-each-deployment-shape-shows)
- [Node dashboard pages](#node-dashboard-pages)
- [Node dashboard dialogs](#node-dashboard-dialogs)
- [Warden dashboard pages](#warden-dashboard-pages)
- [Warden dashboard dialogs](#warden-dashboard-dialogs)
- [Connect: commands per client](#connect-commands-per-client)
- [Troubleshooting](#troubleshooting)
- [States](#states)
- [Copy](#copy)
- [Six languages](#six-languages)
- [Keyboard and accessibility](#keyboard-and-accessibility)
- [Narrow screens](#narrow-screens)
- [Grafana and alerts](#grafana-and-alerts)
- [Data the pages need](#data-the-pages-need)
- [Changes to the plan](#changes-to-the-plan)

## How to read this file

"Node dashboard" is `dashboard/src`; "Warden dashboard" is `dashboard/warden/src`. Components in code font exist today
(`PageHeader`, `Card`, `Metric`, `DataTable`, `ActionMenu`, `Modal`, `ConfirmModal`, `CopyButton`, `EmptyState`,
`SectionTabs`, `ContainerTabs`, `SecretDialog`, `ResourcePage`) unless the text says "new". In wireframes `[Word]` is a
button, `(Word)` a `Badge`, `<Word>` a link, `[...]` the `ActionMenu` trigger, `( )` and `(o)` radio buttons, `[ ]` and
`[x]` check boxes, `[____]` a text field, and `[v Value]` a select. Wireframes show English copy and sample data; the
JSON in [Copy](#copy) is the authority for wording.

**How it was done.** The reviewer read both dashboards' routes, navigation tables, the container create dialog, the
object browser, the Connect page (`ClientsView.jsx`), the settings page, both i18n catalogs, Warden's `ROUTES.md`, its
management routes, models, and audit event types, and the plan in full. The journeys were walked against the code as it
is on the branch, so "Today" in each journey is read from code, not from a running product: nothing in this plan is
built yet.

**Not checked:** a real screen reader; translations by a native speaker; the exact error text each client operating
system prints (the strings in [Troubleshooting](#troubleshooting) are the ones those clients are known to print, and FP22
must capture them for real); Windows 11 24H2 policy names, which the plan also lists as unverified.

## Design decisions

| # | Decision | Why |
|---|---|---|
| U1 | Every container is a filesystem. There is no "file container" kind and no switch to turn file access on for a container. Creating a container adds one folded section, **Files**, with chunk size and name case. Both say plainly that they cannot be changed later. | F1 and F14. A switch that does nothing would be read as a promise; two permanent choices hidden behind defaults that are right for almost everyone keep creation one click. |
| U2 | The file browser is a new container tab, **Files**, beside Objects, Snapshots, and Lineage. Objects stays the flat key list. Each tab links to the other at the same place ("Open in Files", "Show as objects"). | Two views of the same data are both useful: S3 people think in keys, file people in folders. Replacing Objects would break every link and every habit. |
| U3 | A new sidebar entry, **File sharing** (`/files`), in the System group, with four tabs: NFS exports, SMB shares, SMB accounts, Renamed keys. | Exports and shares are controller configuration, like Settings, but they are records with lists and row actions, which Settings is not. Seven tabs under Data are already the limit. |
| U4 | Controller > Connect gains two cards, NFS and SMB, with a client picker (Linux, macOS, Windows) and the export or share to mount. Every command is built from the controller's own listener settings and copied with `CopyButton`. | Journey 1 must succeed from this page alone. Hand-written commands with a wrong port are the most common reason a mount fails. |
| U5 | Commands never contain a secret. SMB commands prompt for the password (`*` on Windows, a credentials file on Linux). | A command pasted into a shell lands in its history, and a command copied into a ticket lands in the ticket. |
| U6 | On the Warden dashboard, the tenant's file-protocol policy is one page, **Access > File protocols**, for the tenant administrator. Kerberos realms are a second tab, **Access > Kerberos**, and client certificates a third, **Access > Client certificates**. | The tenant administrator decides who may connect and how (F7, F8). The decision sits with users, credentials, and roles, where the same person already decides who may sign in. |
| U7 | A Warden Connect page shows only the methods the tenant allows, and, per method, only the clients that can use it. Methods the tenant does not allow are not shown as disabled options; one muted line says that the tenant administrator chooses methods. | Plan, "File protocol authentication through Warden". A disabled option invites a support ticket asking to enable it. |
| U8 | macOS and Windows have no NFS client that can do RPC-with-TLS. When a tenant allows only mutual TLS for NFS, the Warden Connect page shows NFS for Linux only and says, for macOS and Windows, to use SMB. | Otherwise Journey 4 fails on two of three platforms with no explanation. (Windows' NFS client is NFSv3 with AUTH_SYS only; macOS supports NFSv4.0 and Kerberos, not RPC-with-TLS.) |
| U9 | A generated SMB password is shown once, in the existing `SecretDialog`, and never again. A typed one is never echoed back. | Same rule as access-key secrets today. |
| U10 | The certificate dialog takes a public certificate only. A file or paste that contains `PRIVATE KEY` is refused in the browser before anything is sent, with a sentence that says why. | A private key pasted into a web form has left the machine it protects. The server refuses it too (DX.md), but the browser should not even send it. |
| U11 | Settings that weaken protection need a second look, not a typed confirmation: an export open to `0.0.0.0/0` or `::/0`, squash set to None, guest access with write, and SMB encryption off each show an inline warning beside the field and a warning line in the save dialog. | They are legitimate on a lab network. A typed confirmation for each would train people to type without reading. |
| U12 | Deleting a folder in the file browser first counts what is in it, then deletes it with one call (FP28) and a progress bar, and lists what could not be deleted. A folder holding more than 1,000 entries also needs the folder name typed. **Proposed**: the server has no recursive delete (FP3.5: rmdir of empty directories only), so the dashboard walks. | A one-click recursive delete of a home directory is the classic file-browser accident. Counting first makes the size visible. |
| U13 | Renamed keys (F20) are shown in three places: a Home "Needs attention" line until dismissed, a tab on each container that has any, and the node-wide **File sharing > Renamed keys** list with CSV download. | The rename is silent to clients. The people who must fix client code need a list they can hand over. |
| U14 | Exports, shares, and accounts can be created while NFS or SMB is off. The page then shows a banner that says the listener is off, which setting turns it on, and that a restart is needed. | Configuring first and enabling second is the order operators follow. Refusing to save would force the reverse. |
| U15 | The Warden dashboard does not show the node File sharing pages. If a node behind Warden has `Nfs.Enabled` or `Smb.Enabled` on, Warden's Controller settings page shows a danger banner: clients could reach that node's data without Warden. | A node's NFS and SMB are unauthenticated. Behind Warden they are a bypass. |
| U16 | In the UI the word is **folder**, not directory. Help text that names an API or protocol term uses its own word in code font (`Directory`, `READDIR`). | The dashboard's readers are mostly Windows and macOS users. Developers read DX.md. |

## Words

Use these words in both dashboards, Grafana, and the docs. The right-hand column lists words that must not appear in the
interface.

| Word | Meaning in the interface | Do not write |
|---|---|---|
| Export | An NFS export: a container (or a folder in it) offered to NFS clients on given networks. | Mount, mount point, NFS share |
| Share | An SMB share: a container (or a folder in it) offered to SMB clients. | Export (for SMB), drive |
| Mount, connect | What a client does. "Mount" for NFS and Linux SMB, "connect" for Windows and macOS SMB. | Attach, map (except in the Windows command name) |
| Folder | A directory in the file browser. | Directory (in UI copy), prefix (in the Files tab) |
| File | Any entry that is not a folder or a link. A structured value is a "read-only file" with its type as a badge. | Blob, inode |
| Link | A symbolic link. A hard link is "another name for the same file". | Symlink (in UI copy), hardlink |
| File attributes | Owner, group, permissions, times, and Windows attributes of a file. | Object attributes (that phrase already means user metadata and content headers in `REST_API.md`), POSIX attributes, inode |
| Permissions | Mode bits, shown as `rw-r--r--` with the octal value `0644` beside it. | Mode, chmod |
| Client network | An address range, in CIDR form, allowed to mount. | ACL, allow list, whitelist |
| Squash | How client user IDs are mapped. Shown as three choices: "Map root to anonymous" (`root_squash`), "Map everyone to anonymous" (`all_squash`), "Trust client IDs" (no squash). | Squashing |
| Guest | SMB access without an account. | Anonymous (for SMB), public |
| Account (node) | A user name and password for SMB on a controller (F9). | User (a Warden word), login |
| SMB password | A password for SMB through Warden, set separately from the sign-in password. | NT hash, NTLM password |
| Access key | A Warden credential's public half. With its secret it signs in to SMB as user name and password. | API key |
| Client certificate | A public certificate a client presents on NFS through Warden. | Cert (except in commands), key |
| Realm | A Kerberos realm such as `CORP.EXAMPLE`. Always in upper case, as Kerberos writes it. | Domain (for Kerberos) |
| Principal | A Kerberos identity such as `alice@CORP.EXAMPLE`. | Kerberos user |
| Keytab | The file of service keys for a realm. | Key file |
| Signing, encryption | SMB message signing and SMB 3 encryption. | Sealing (except `seal`, the Linux option) |
| Chunk size | The largest piece a file's content is split into on storage. Help text explains it. | Block size, extent size, piece |
| Name case | Whether `Report.txt` and `report.txt` are two files or one. | Case folding |
| Renamed key | A key the 0.7.0 upgrade changed so it could be a path (F20). | Migrated key, invalid key |

Every confirmation and every screen-reader label names the type: "Delete NFS export shop", never "Delete export". Short
menu labels ("Delete") are allowed inside a row whose table heading names the type.

## Journeys

The plan lists five journeys; this design adds two the plan implies (the upgrade with renamed keys, and a tenant
administrator setting up file protocols). "Today" is read from the code on the branch.

### Journey 1: create a container and mount it from Windows, macOS, and Linux using only the Connect page

Node dashboard, NFS and SMB enabled in settings.

| Step | Today | Design |
|---|---|---|
| Create a container | Data > Containers > Create: name, tags, protection, cache, RESP, expiry. | Same dialog, plus a folded **Files** section (chunk size 4 MiB, names case-sensitive) and, under the name, the line "Files in this container can be shared over NFS and SMB." Nothing else to decide. |
| Offer it to clients | Not possible. | The success toast has two actions, **Export over NFS** and **Share over SMB**. Each opens the export or share dialog with the container filled in, name equal to the container name, and client networks prefilled with the network the browser reached the controller from (`10.0.4.0/24`), editable. |
| Find how to mount | Connect lists listeners and Redis, curl, and S3 snippets. | Connect has NFS and SMB cards. The card's picker preselects the export or share just made (the dialog's success toast links to `/node/clients?share=shop#smb`). |
| Windows | Not possible. | SMB card, Windows tab: one `net use` command with the account name and `*` for the password; below it the Explorer path `\\pepperx.example\shop` with copy. If the share allows guest only, the tab says Windows 11 refuses guest access by default and offers **Add an account** first. |
| macOS | Not possible. | SMB card, macOS tab: Finder "Connect to Server" address `smb://alice@pepperx.example/shop`, and the `mount_smbfs` command. NFS card, macOS tab: `mount -t nfs -o vers=4`, with a muted line that macOS speaks NFSv4.0 and NFSv3 only. |
| Linux | Not possible. | NFS card, Linux tab: `mkdir` and `mount -t nfs -o vers=4.2` lines, then an `/etc/fstab` line in a second block. SMB card, Linux tab: `mount -t cifs` with a credentials file. |
| It works | | The card shows "Last client connected 12 seconds ago from 10.0.4.17" once a client has mounted (from analytics), so the person knows the server saw them. |

Finding: the plan's FP15.2 has no path from a new container to an export. Without the toast actions the person has to
know that exports live under another sidebar entry.

### Journey 2: browse, upload, rename, and delete files in the file browser, and see the same files over S3

| Step | Today | Design |
|---|---|---|
| Open | Data > Containers > row > Objects: a flat key list with a prefix filter. | Row menu **Browse files**, or the **Files** tab. Opens at the root, a folder list first, then files, sorted by name. |
| Move around | Type a prefix. | Click a folder; the breadcrumb (`shop / reports / 2026`) goes back. The path is in the URL (`?path=reports/2026`), so back, forward, and bookmarks work. |
| Upload | Upload one object, or drop files (keys from file names). | **Upload** takes files, or a folder (`webkitdirectory`), into the current folder, with per-file progress. Dropping onto the table does the same; dropping onto a folder row uploads into that folder. Name clashes ask once: Replace, Keep both (adds ` (1)`), Skip, with "Do this for every clash". |
| New folder | Not possible. | **New folder** asks for a name, validates it as it is typed (F15 rules, 255 bytes), and creates it. |
| Rename and move | Not possible (S3 copy and delete). | Row menu **Rename** edits the name in place; **Move** opens a folder picker. Both are one request and instant whatever the size (F18), and the toast says so for folders: "Renamed reports to archive. 48,210 items moved with it." |
| Delete | Delete one object, or bulk delete selected keys. | Delete a file: confirmation. Delete a folder: U12. Bulk select works across files and folders, with the same counting step. |
| See it over S3 | Possible. | Each file's details dialog shows its S3 key and URL (`ObjectUrls`), and the Files tab header has **Show as objects**, which opens Objects with the prefix set to the current folder. |

Finding: case-insensitive containers need the clash prompt to treat `Report.txt` and `report.txt` as the same name, or
an upload fails with `409 NameCaseConflict` midway through a folder. The prompt asks before sending.

### Journey 3: create an export and a share with network limits, read-only, and squash options

| Step | Design |
|---|---|
| Open | File sharing > NFS exports > **+ Add export**. |
| Choose what | Container (searchable select), folder inside it (folder picker, default the root), name (default the container name; clients mount `/name`). |
| Limit networks | Client networks: one CIDR per line, validated as typed. Empty is refused: "Add at least one client network. Use 0.0.0.0/0 to allow any IPv4 address." Adding `0.0.0.0/0` shows the U11 warning. |
| Read-only, squash | Read-only check box. Squash as three radio buttons with one line each saying what a file created by root will be owned by. Anonymous user and group IDs below, default 65534. |
| TLS | "Require TLS (RPC-with-TLS)". Disabled with the reason when `Nfs.Tls` has no certificate. |
| Save | The export appears in the list. If NFS is off, U14's banner. |
| Share | File sharing > SMB shares > **+ Add share**: container, folder, name (Windows share name rules, checked as typed), client networks, read-only, accounts allowed (all accounts, or chosen ones), guest access (None, Read only, Read and write; the last two disabled with a reason while `Smb.AllowGuest` is false), encryption (Preferred, Required, Off). |
| Check it | Each row's menu has **Connect**, which opens the Connect page at that export or share. |

### Journey 4: through Warden, register a certificate and mount over NFS; connect over SMB with an access key; be refused and understand why

| Step | Design |
|---|---|
| Know what is allowed | Data > Connect > NFS lists the methods the tenant allows. For "Mutual TLS required" it shows three numbered steps: create a key and certificate (an `openssl` command), register the certificate, configure `tlshd` and mount. |
| Register | Step 2's button **Register a certificate** opens the dialog for the signed-in credential (or asks which credential, for a user session). The certificate's subject, SHA-256 thumbprint, and expiry are shown before **Register**. |
| Mount | Step 3's commands use the tenant's container picked at the top (`shop`). Files created show the principal's uid and gid ("Files you create are owned by 20017:20000"), so `ls -l` is not a surprise. |
| SMB with an access key | Data > Connect > SMB > "Access key and secret": user name is the access key (copy), password is the secret key, with the reminder that the secret was shown once when the credential was made, and a link to **Rotate** if it is lost. Windows, macOS, and Linux tabs as on the node. |
| Be refused | `cp report.pdf /mnt/shop/` prints `Permission denied`. Windows says "Access is denied." Nothing on the client can say more. |
| Understand why | Activity > Audit, Protocol filter **NFS**, shows the denial at the top: "NFS WRITE on shop/report.pdf was denied: role Viewer does not allow Write on Object." The Connect page's troubleshooting section maps `Permission denied` to "Your role does not allow this. Your tenant administrator can see the denial in Audit." |

Finding: NFS clients retry some denied operations and cache attributes, so one `cp` can produce several denials. The audit
list groups identical denials from one connection within 10 seconds into one row with a count. **Proposed**; the
server records each, and the grouping is in the view.

### Journey 5: recover from a mount that fails

| Failure | What the person sees on the client | Where the design answers |
|---|---|---|
| Wrong export name | `mount.nfs: access denied by server while mounting ...` (NFS cannot tell a missing export from a refused one) | Troubleshooting on Connect, first row, which says both causes and links to the export list filtered by name. |
| Network not allowed | Same text as above | Same row. The export row in the list shows its client networks, and the export dialog shows "Your browser reached this controller from 10.0.4.17", which is often the same network as the client. |
| Listener off or port blocked | `Connection refused`, or a timeout | Row "Connection refused or timed out": NFS or SMB is off (link to the setting), or a firewall blocks port 2049, 20048, or 445. A `nc -vz host 2049` command to test. |
| Windows refuses guest | `System error 1272 ... your organization's security policies block unauthenticated guest access` | Row "Windows refuses guest access", which says to use an account (link to Accounts) and, only below that, which policy allows guest, with the warning that it weakens every SMB connection the machine makes. |
| SMB password wrong | `System error 86` or `1326`, `mount error(13): Permission denied` | Row "User name or password is not correct", with the exact user name form to type for this controller or tenant. |
| Old dialect | `mount error(95): Operation not supported` (Linux with `vers=1.0`) | Row "The client asked for an SMB version this server does not offer", with the dialect range from settings. |

## Navigation and route inventory

### Node dashboard navigation

`Sidebar.jsx` System group becomes Cluster, Storage, **File sharing**, Controller. File sharing uses a new `FolderIcon`.
`SECTIONS.files` is added to `utils/navigation.js` with `legacy: false` (these pages never lived at the top level):

```js
files: {
  id: 'files', path: '/files', labelKey: 'nav.files', legacy: false,
  tabs: [
    { id: 'exports', labelKey: 'nav.filesExports' },
    { id: 'shares', labelKey: 'nav.filesShares' },
    { id: 'accounts', labelKey: 'nav.filesAccounts' },
    { id: 'key-renames', labelKey: 'nav.filesKeyRenames' },
  ],
},
```

`ContainerTabs` gains **Files** after Objects, and **Renamed keys** at the end, shown only when the container's
`KeyRenameCount` is above zero.

### Node dashboard routes

The node dashboard has no sign-in, so every page is for whoever can reach it.

| Route | User job | Backend resources (DX.md) | Table and filter needs | Actions and modals | Empty and error states |
|---|---|---|---|---|---|
| `/data/containers` (changed) | Create a container with file options; see which containers are exported or shared | `PUT /v1.0/containers` with `ChunkBytes`, `NameCase`, `FileDefaults`; `GET /v1.0/admin/nfs/exports?container=`, `GET /v1.0/admin/smb/shares?container=` for the detail dialog | New hidden-by-default columns **Name case**, **Chunk size**; a **Shared** column with NFS and SMB badges | Create (Files section); detail dialog gains a **Files** section (chunk size, name case, default owner, group, permissions; exports and shares that use it, with links); row menu **Browse files**, **Export over NFS**, **Share over SMB** | As today |
| `/data/containers/:container/files` (new) | Browse, upload, download, rename, move, delete, and edit attributes | `GET .../fs/resolve?path=`, `GET` and `POST .../fs/objects/{id}/entries[/enumerate]`, `POST .../fs/objects/{id}/entries`, `DELETE .../entries?name=`, `POST .../fs/rename`, `PATCH .../fs/objects/{id}`, `GET .../fs/objects/{id}/data`, object write routes for uploads | Server paging by name (`ContinuationToken`), 100 per page, **Load more** at the end; filter by name prefix within the folder; columns Name, Size, Modified, Owner, Permissions (hidden), Type (hidden) | Upload files, Upload folder, New folder, per row: Open (folder) or Download (file), Rename, Move, Copy path, Details, View JSON, Delete; bulk Delete, Move, Download (zip, **Proposed**, later) | Empty folder; folder not found (renamed or deleted elsewhere: offers the parent); container not found; read-only file (structured value) |
| `/data/containers/:container/key-renames` (new) | See which keys of this container the upgrade renamed | `GET /v1.0/admin/key-renames?container=` | Rule filter; server paging | Copy new key, Open in Files, Download CSV | Shown only when there are renames; no matches for a filter |
| `/files/exports` (new) | Offer containers to NFS clients | `/v1.0/admin/nfs/exports`, `GET /v1.0/admin/settings` (is NFS on, TLS configured) | Filter: container, name prefix; server paging | **+ Add export**, View, Edit, Duplicate, Connect, View JSON, Delete; bulk Delete | No exports yet (with a button); NFS off banner (U14); error with retry |
| `/files/shares` (new) | Offer containers to SMB clients | `/v1.0/admin/smb/shares`, settings | Same | **+ Add share**, and the same row actions | Same; guest-off note when any share wants guest |
| `/files/accounts` (new) | Manage SMB accounts on this controller (F9) | `/v1.0/admin/smb/accounts`, `PUT .../{name}/password` | Filter: name prefix; source (Dashboard or Settings) | **+ Add account**, Edit, Set password, Duplicate, View JSON, Delete; accounts from settings are read-only with a badge | No accounts: explains guest versus accounts and that Windows needs an account |
| `/files/key-renames` (new) | See every key the upgrade renamed | `GET /v1.0/admin/key-renames` | Filter: container, rule, renamed range; server paging | Download CSV (`Accept: text/csv`), Open in Files, Copy | "No keys needed renaming" (the good outcome, said as such) |
| `/node/clients` (changed) | Mount an export or connect to a share | `GET /v1.0/admin/settings` (`Protocols` gains NFS, MOUNT, SMB), exports and shares lists, `GET /v1.0/admin/analytics/live` for the last client | None | Export or share picker, client tabs, copy, troubleshooting | NFS off; no exports; no shares; guest-only share on Windows |
| `/node/settings` (changed) | Configure NFS, SMB, and file behavior | `GET` and `PUT /v1.0/admin/settings` | None | Three new cards: NFS (`#nfs-settings`), SMB (`#smb-settings`), Files (`#files-settings`), with Live and Restart badges per field as the other cards have | As today |
| `/` Home (changed) | Notice what needs doing | `GET /v1.0/admin/key-renames?maxResults=1` (its `TotalRecords`), settings | None | "Needs attention" lines: renamed keys (dismissible, remembered per controller in local storage); NFS or SMB enabled with no export or share | As today |

Links that other surfaces rely on, which must not change: `/files/exports?container=`, `/files/shares?container=`,
`/files/key-renames?container=`, `/data/containers/:container/files?path=`, `/node/clients?export=&share=#nfs`
and `#smb`.

### Warden dashboard routes

Add to `dashboard/warden/ROUTES.md` under Data and Govern, and to `src/warden/navigation.js`.

| Route under `/dashboard/` | Entry | User job | Primary roles | Backend (management unless marked "data plane") | Notes |
|---|---|---|---|---|---|
| `access/file-protocols` (new) | Access | Choose whether the tenant offers NFS and SMB, and how users authenticate | Tenant admin, global admin in a chosen tenant | `GET` and `PUT /v1.0/tenants/{t}/file-protocols` | Requires `Tenant:Update` to change; others see it read-only |
| `access/kerberos` (new) | Access | Register Kerberos realms, upload keytabs, map principals to users | Tenant admin | `/v1.0/tenants/{t}/kerberos-realms`, `PUT .../{r}/keytab`, `.../{r}/principal-maps`, `POST .../{r}/test` | Shown only when the system allows a Kerberos method (`files.allowedNfsMethods` or `allowedSmbMethods`) |
| `access/client-certificates` (new) | Access | See and revoke every client certificate of the tenant | Tenant admin | `GET /v1.0/tenants/{t}/client-certificates`, `DELETE .../credentials/{c}/certificates/{id}` | Shown only when the system allows `MutualTls` |
| `access/credentials` (changed) | Access | Register certificates on a credential | Tenant admin; a credential for itself | `.../credentials/{c}/certificates` | Row menu **Client certificates**; detail shows uid and gid |
| `access/users` (changed) | Access | Set or reset a user's SMB password | Tenant admin | `PUT` and `DELETE .../users/{u}/smb-password` | Row menu **Set SMB password**, **Clear SMB password**; columns SMB password (Set, Not set), uid (hidden) |
| `data/connect` (changed) | Data | Connect S3, NFS, and SMB clients | Everyone | Existing S3 sources; `GET /v1.0/tenants/{t}/file-protocols/connect`; `PUT .../users/{me}/smb-password` for a user setting its own | Becomes three tabs, `data/connect/s3`, `data/connect/nfs`, `data/connect/smb`; `data/connect` opens S3, so existing links still work |
| `data/containers` (changed) | Data | Offer a container over NFS and SMB, read-only or not | Tenant admin, container admin | `GET /v1.0/tenants/{t}/containers/{id}` and `PUT .../file-access` | Detail dialog, section **Files**, under **File access** |
| `data/containers/:container/files` (new, copied) | Data | The file browser | Operator, viewer (read) | Data plane `/fs/` routes | The node view copied, wrapped by `nodePage`; actions hidden without the permission |
| `activity/audit` (changed) | Activity | Investigate denials | Tenant admin, auditor | `/v1.0/tenants/{t}/audit` | Protocol filter gains NFS and SMB; request type lists NFS operations and SMB commands; event types gain the ones in DX.md |
| `system/settings` (changed) | System | Turn on Warden's NFS and SMB listeners; cap tenant methods | Global admin | `GET` and `PUT /v1.0/settings` | Cards NFS, SMB, File protocols (caps) |
| `node/settings` (changed) | System | Edit node settings | Global admin | Data plane, forwarded | Danger banner when a node has NFS or SMB on (U15) |

`navigation.js`, Access section: after `assignments`, add `tab('fileProtocols', 'file-protocols', TENANT_ADMIN, {
tenantScoped: true, legacy: null })`, `tab('kerberos', 'kerberos', TENANT_ADMIN, { tenantScoped: true, legacy: null,
when: 'kerberosAllowed' })`, `tab('clientCertificates', 'client-certificates', TENANT_ADMIN, { tenantScoped: true,
legacy: null, when: 'mutualTlsAllowed' })`. The `when` gate is new: it reads `offered` from the file-protocols answer.

## What each deployment shape shows

| Surface | Memory node | Durable node | Node behind Warden (Warden dashboard) |
|---|---|---|---|
| Container Files section | Shown | Shown | Shown, from the data plane; Warden adds File access |
| File browser | Works | Works | Works through the data plane, per RBAC |
| File sharing pages | Work. A note says exports, shares, and accounts made here are kept in memory and lost on restart; accounts in settings survive. **Proposed**, see [Changes to the plan](#changes-to-the-plan) | Work | Not shown (U15) |
| Connect NFS and SMB cards | Shown | Shown | Data > Connect > NFS and SMB, per tenant policy |
| Renamed keys | Never: a Memory node starts empty and has nothing to rename | Shown when the upgrade renamed keys | Shown to system administrators through the copied node pages; tenants see their containers' renames in the container dialog |
| Settings cards | NFS, SMB, Files; `Files.CompactionMaxBytesPerSecond` and `ManifestCheckpointEvery` hidden (no extent store) | All | Warden's own cards; node cards for system admins |

Shapes are told apart by `mode` and by the settings answer. Put the helper in `utils/fileSharing.js`
(`nfsState(settings)` returns `off`, `restartPending`, or `on`, and the same for SMB).

## Node dashboard pages

Every page uses `PageHeader`, `Card`, and `DataTable` with server paging. Timestamps use `relative` with the full date as
`title`. Bytes, numbers, and durations go through `i18n/formatters.js`. Permissions are shown by a new `PermissionBits`
component: `rw-r--r--` in monospace, `0644` after it in muted text, and a `title` that reads the bits out
("Owner: read, write. Group: read. Others: read.").

### Container create: the Files section

Folded by default, after Protection.

```text
+-- Create container ------------------------------------------------ x --+
| Name     [shop_____________]                                            |
|          3 to 63 lowercase letters, digits, and hyphens.                 |
|          Files in this container can be shared over NFS and SMB.        |
| Tags     ...                                                            |
| PROTECTION ...                                                          |
| v FILES                                                                 |
|   Chunk size   [v 4 MiB (recommended)]                                  |
|                Large files are stored in pieces up to this size. Larger |
|                pieces suit big sequential files; smaller ones suit many |
|                small edits. Cannot be changed later.                    |
|   Names        (o) Case-sensitive: Report.txt and report.txt are two    |
|                    files (Linux, macOS, S3)                             |
|                ( ) Case-insensitive: one file, spelled as first written |
|                    (Windows-first shares)                               |
|                Cannot be changed later.                                 |
|   > Defaults for new files (owner 0, group 0, files rw-r--r--,          |
|     folders rwxr-xr-x)                                                  |
| CACHE ...                                                               |
|                                                      [Cancel] [Create]  |
+-------------------------------------------------------------------------+
```

Chunk size options are 1, 2, 4, 8, 16, 32, and 64 MiB (DX.md: powers of two). The default option reads "(recommended)"
and follows `Files.DefaultChunkBytes`. "Defaults for new files" unfolds to owner and group (numbers, 0 to 4294967294)
and two `PermissionBits` editors: a 3 by 3 grid of check boxes (Owner, Group, Others by Read, Write, Open or list),
with the octal field beside it, each updating the other. Setuid, setgid, and sticky are behind "Special bits" and off.

When the server refuses: `400 BadRequest` on `ChunkBytes` puts the message under the field; the dialog stays open.

### Container detail: the Files section

```text
FILES
Chunk size      4 MiB
Names           Case-sensitive
New files       owner 0, group 0, rw-r--r-- (0644)          [Edit]
New folders     rwxr-xr-x (0755)
Exported as     <shop> (NFS, 10.0.4.0/24, read and write)
Shared as       <shop> (SMB, accounts: alice, bob)
                [Export over NFS] [Share over SMB]
Renamed keys    3 keys were renamed by the 0.7.0 upgrade  <Show>
```

"Exported as" and "Shared as" list every export and share naming this container (first 5, then "and 3 more" linking to
the filtered list). The Renamed keys row appears only when there are any.

### Files tab (`/data/containers/:container/files`)

New view `FilesView.jsx`. The table is `DataTable` with `ColumnsControl`.

```text
Containers / shop
Files in shop                     [Show as objects] [New folder] [Upload v]
[Objects] [Files] [Snapshots] [Lineage]
shop / reports / 2026                                  Filter [q1_____] (x)
+---+---------------------+----------+-------------------+--------+-----+
|[ ]| NAME                | SIZE     | MODIFIED          | OWNER  |     |
+---+---------------------+----------+-------------------+--------+-----+
|[ ]| [F] drafts          |          | 2 hours ago       | 1000   | [...] |
|[ ]| [F] final           |          | yesterday         | 1000   | [...] |
|[ ]| q1-summary.pdf      | 2.4 MiB  | 3 minutes ago     | 1000   | [...] |
|[ ]| q1.csv              | 18.2 KiB | 3 minutes ago     | 1000   | [...] |
|[ ]| latest -> q1.csv    | (Link)   | 3 minutes ago     | 1000   | [...] |
|[ ]| session-index       | (Hash)   | 1 day ago         | 0      | [...] |
+---+---------------------+----------+-------------------+--------+-----+
6 items in this folder                                       [Load more]
```

- `[F]` is a folder icon with the hidden text "Folder". Folders sort first, then files, each by name (the server's byte
  order within each group; the view groups, it does not re-sort a page).
- Clicking a folder row opens it. Clicking a file row opens its details dialog (rows open view, not edit, because a file
  is not edited in a form). Enter on a focused row does the same.
- A link shows its target after `->`. Opening a link that points at a folder follows it; one that points outside the
  container or nowhere opens its details with "This link points at a path that does not exist in shop."
- A structured value shows its type as a badge in place of the size and is read-only: its menu has Details, Download
  (its serialized form, F12), Rename, Move, View JSON, and Delete (a rename is one entry update for any kind), and no
  Edit. Upload onto its name is refused with the message in [Copy](#copy).
- **Filter** narrows the current folder by name prefix (server side). It does not search subfolders; the placeholder
  says "Filter this folder by name". Search across the container stays on Data > Find objects.
- **Upload** is a split button: Upload files, Upload folder. Both write into the current folder through the object write
  routes, creating parent folders, so a folder upload of `site/` with 400 files is 400 writes and one progress panel.
- Header actions are hidden, not disabled, when the folder is read-only (a snapshot view, **Proposed** for FP25).
- The `(x)` clears the filter. **Load more** fetches the next page and appends; there is no page-number control,
  because a directory has no stable offset under concurrent changes.

Selection bar, when rows are selected: "3 selected · [Move] [Delete] · Clear selection".

### NFS exports (`/files/exports`)

New view `NfsExportsView.jsx`.

```text
File sharing
NFS exports                                          [Refresh] [+ Add export]
[NFS exports] [SMB shares] [SMB accounts] [Renamed keys]
+---------------------------------------------------------------------------+
| ! NFS is off on this controller. Exports are saved, but clients cannot    |
|   mount them until Nfs.Enabled is on. <Open NFS settings> (restart needed)|
+---------------------------------------------------------------------------+
Container [v Any]   Name [______]                               Page size [25]
+---+--------+-----------+--------+------------------+-----------+---------+-----+
|[ ]| NAME   | CONTAINER | FOLDER | CLIENT NETWORKS  | ACCESS    | SQUASH  |     |
+---+--------+-----------+--------+------------------+-----------+---------+-----+
|[ ]| /shop  | shop      | /      | 10.0.4.0/24      | Read and  | Root to | [...] |
|   |        |           |        |                  | write     | anon.   |       |
|[ ]| /media | media     | /films | 10.0.0.0/8 +1    | (Read only)| All to | [...] |
|   |        |           |        |                  |           | anon.   |       |
+---+--------+-----------+--------+------------------+-----------+---------+-----+
2 exports                                                      [Previous] [Next]
```

`+1` is a link-styled button that shows the full list in a popover. A row that requires TLS has a (TLS) badge after its
name. An export open to every address has a warning badge (Any address) in the networks cell. Row menu: View, Edit,
Duplicate, Connect, View JSON, Delete. Row click opens Edit.

### SMB shares (`/files/shares`)

New view `SmbSharesView.jsx`. Columns: Name (`\\host\name` in the detail, `name` in the row), Container, Folder, Client
networks, Access (Read and write, Read only), Accounts (All accounts, or "alice, bob" through the list formatter),
Guest (None, Read only, Read and write), Encryption (Preferred, Required, Off). Same banners, filters, and row actions
as exports.

A banner when any share allows guest while `Smb.AllowGuest` is off: "2 shares allow guest access, but guest access is off
on this controller, so guests are refused. <Open SMB settings>".

### SMB accounts (`/files/accounts`)

New view `SmbAccountsView.jsx`.

```text
SMB accounts                                        [Refresh] [+ Add account]
Accounts let Windows, macOS, and Linux connect with a user name and password.
They protect against people on an allowed network who do not know the password,
not against someone who can read this controller's traffic or settings.
+---+---------+-------+-------+-----------+----------------+--------------------+-----+
|[ ]| NAME    | UID   | GID   | GROUPS    | PASSWORD       | SOURCE             |     |
+---+---------+-------+-------+-----------+----------------+--------------------+-----+
|[ ]| alice   | 1000  | 1000  | 2000      | Set 3 days ago | Dashboard          | [...] |
|[ ]| backup  | 0     | 0     |           | Set            | (Settings)         | [...] |
+---+---------+-------+-------+-----------+----------------+--------------------+-----+
```

An account whose source is Settings (`Smb.Accounts`, F9) has a muted row menu with View and View JSON only, and its
detail says "Defined in pepperx.json and the environment. Change it there and restart." Its password column reads
"Set" without a date, because the server does not know when the environment changed.

### Renamed keys (`/files/key-renames` and the container tab)

New view `KeyRenamesView.jsx`, used by both routes; the container route fixes the container filter.

```text
Renamed keys                                                 [Download CSV]
The 0.7.0 upgrade renamed these keys so every key is also a valid file path.
Clients that use the old keys get 404 until they use the new ones.
Container [v Any]  Rule [v Any]                                 Page size [25]
+-----------+----------------------+----------------------------+-------------+------------+-----+
| CONTAINER | OLD KEY              | NEW KEY                    | RULE        | RENAMED    |     |
+-----------+----------------------+----------------------------+-------------+------------+-----+
| shop      | logs//2026/a.txt     | logs/_/2026/a.txt          | Empty part  | 2 days ago | [...] |
| shop      | cfg/../x             | cfg/%2E%2E/x               | Dot part    | 2 days ago | [...] |
| media     | a                    | a.file                     | File and    | 2 days ago | [...] |
|           |                      |                            | folder clash|            |       |
+-----------+----------------------+----------------------------+-------------+------------+-----+
```

Keys are shown as text in monospace; a key that is not UTF-8 is shown as its escaped form with a (Binary) badge, as
`KeyLabel` does today. Row menu: Copy old key, Copy new key, Open in Files, View JSON. The Home line reads "The upgrade
renamed 3 keys in 2 containers so they are valid paths. <Review renamed keys>" with a dismiss control.

### Connect (`/node/clients`)

Two new cards after "Endpoints", described in full in [Connect: commands per client](#connect-commands-per-client).
The Endpoints card lists NFS, MOUNT (when `Nfs.EnableV3`), and SMB like the other listeners, with "(disabled)" when off.

### Settings (`/node/settings`)

Three new cards, built like `S3Settings.jsx`.

| Card | Fields shown (setting name in help) | Notes |
|---|---|---|
| NFS | Enabled, Port, MOUNT port, Versions (four check boxes: NFSv3, NFSv4.0, NFSv4.1, NFSv4.2), TLS (certificate file, private key file, required), Grace period, PROXY protocol (enabled, trusted proxies) | File handle secret is shown as "Set" with no value and the help "Shared by every controller; change it only with every NFS client unmounted." No field to edit it here. |
| SMB | Enabled, Port, Lowest and highest dialect (selects), Allow guest, Guest user and group IDs, Server name, PROXY protocol | The dialect select says beside 2.0.2 and 2.1: "No encryption. Signing only." |
| Files | Default chunk size, Inline size, Write-back buffer and age, Lock lease, Recall timeout, Delegations and leases (two switches), Enforce permission bits, Default permissions and owner for new objects, Compaction rate, Manifest checkpoints | Each field has its Live or Restart badge. "Enforce permission bits" has help that says what turning it off does on a node: every client can read and write every file its export allows. |

## Node dashboard dialogs

All dialogs use `Modal` (size medium unless stated), primary action right, Cancel beside it, inline validation under
fields, and a summary error at the top for server refusals. Focus goes to the first field; Escape closes when nothing
is being saved.

### New folder

```text
+-- New folder in /reports/2026 ------------------ x --+
| Name [__________________]                            |
|      Up to 255 bytes. Not "." or "..", and no "/".   |
|                                   [Cancel] [Create]  |
+------------------------------------------------------+
```

Errors under the field: empty, too long ("That name is 263 bytes; the limit is 255."), forbidden ("A name cannot be . or
.."), contains `/` ("A name cannot contain /. To make nested folders, create them one at a time."), exists
("A file or folder named drafts already exists here."), case clash in a case-insensitive container ("Drafts already
exists here. In this container, names that differ only in case are the same name.").

### Upload progress and clashes

The existing drop progress line grows into a panel docked at the bottom right (a `Card` with `role="status"`), so
browsing goes on during an upload:

```text
+-- Uploading 412 files to /site -------------- [Cancel] --+
| [==============>                  ] 188 of 412, 41 MiB    |
| index.html ............................................ ok |
| img/logo.png ................................ 2.1 MiB 64% |
| 2 failed  <Show>                                          |
+-----------------------------------------------------------+
```

Clash prompt (small modal), before the first clashing file is sent:

```text
+-- q1.csv already exists in /reports/2026 --------- x --+
| ( ) Replace it                                         |
| (o) Keep both: upload as "q1 (1).csv"                  |
| ( ) Skip this file                                     |
| [ ] Do this for the other 6 clashes                    |
|                                [Cancel upload] [Go on] |
+--------------------------------------------------------+
```

### Rename, Move

Rename is an inline edit in the Name cell (Enter saves, Escape cancels), with the same validation as New folder. For
screen readers the input's label is "New name for q1.csv". Move is a medium modal with a folder tree (lazy, one level per
expand, paged by **Load more**) and **Move here**. Moving a folder into itself or below itself is disabled in the tree
with the hidden text "Cannot move a folder into itself"; the server's `409 RenameCycle` would say the same.

When the target name exists, the dialog asks: "A file named q1.csv already exists in /archive. Replace it?" with
**Replace** (danger) and **Cancel**. A folder over a non-empty folder is refused by the server (`409 NotEmpty`) and the
dialog says "A folder named final already exists in /archive and is not empty."

### Delete

File: `ConfirmModal`, "Delete q1.csv? It is gone for every protocol: NFS, SMB, S3, and REST." In a versioned container
the second sentence is "A delete marker is added; earlier versions stay." Folder (U12):

```text
+-- Delete folder drafts ----------------------------------------- x --+
| Counting... 1,204 files and 37 folders, 2.3 GiB                      |
| They are gone for every protocol: NFS, SMB, S3, and REST.            |
| Type drafts to confirm [__________]   (only above 1,000 entries)     |
|                                                  [Cancel] [Delete]   |
+----------------------------------------------------------------------+
```

While deleting, the body becomes a progress bar and a Stop button; a failure ends it with "Stopped at
drafts/old/a.bin: Permission denied by an NFS lock held by another client. 912 entries were deleted; 329 remain."

### File details

Large modal. Title is the file name; subtitle the path; `CopyableId` with the object ID.

```text
+-- q1.csv ---------------------------------------------------------------- x --+
| /reports/2026/q1.csv                                   Object ID 4182 [copy]   |
| [Download] [Open as object] [Rename] [Move] [Delete]                          |
| GENERAL                                                                       |
|   Size 18.2 KiB      Type file      Links 1      Content type text/csv        |
|   Modified 3 minutes ago   Changed 3 minutes ago   Created yesterday          |
|   Accessed 3 minutes ago   Change counter 43                                  |
| PERMISSIONS                                                       [Edit]      |
|   Owner 1000   Group 1000   rw-r--r-- (0644)                                  |
|   Windows attributes  Read-only [ ]  Hidden [ ]  System [ ]  Archive [x]      |
| AS AN OBJECT                                                                  |
|   S3 key reports/2026/q1.csv [copy]   URLs (ObjectUrls)                       |
|   Version 7, ETag "c-43", labels, tags (links to the object dialog)           |
| > JSON                                                                        |
+-------------------------------------------------------------------------------+
```

**Edit** turns Permissions into fields (owner, group, `PermissionBits` editor, Windows attribute check boxes) with
Save and Cancel. A save that the server refuses because a lock is held says so, and keeps the edits.

### NFS export: add, edit, duplicate

```text
+-- Add NFS export ------------------------------------------------------- x --+
| Container   [v shop                ]                                         |
| Folder      [/                     ] [Choose...]                             |
| Name        /[shop                 ]                                         |
|             Clients mount host:/shop                                         |
| Client      [10.0.4.0/24                    ]                                |
| networks    [                               ]                                |
|             One address range per line, such as 10.0.4.0/24 or fd00::/64.  |
|             Your browser reached this controller from 10.0.4.17.            |
| Access      [ ] Read only                                                    |
| User IDs    (o) Map root to anonymous: root on the client acts as 65534     |
|             ( ) Map everyone to anonymous: every client user acts as 65534  |
|             ( ) Trust client IDs: root on the client is root here           |
|             Anonymous user [65534]  Anonymous group [65534]                  |
| Security    [ ] Require TLS (RPC-with-TLS)                                   |
|             Clients mount with -o xprtsec=tls. Needs a certificate in NFS   |
|             settings.                                                        |
|                                                         [Cancel] [Save]      |
+------------------------------------------------------------------------------+
```

Name rules (checked as typed): 1 to 64 characters of letters, digits, `.`, `_`, `-`, and `/` between segments; unique
on the controller. Choosing "Trust client IDs" shows the warning under it: "Anyone on these networks who is root on their
own machine can read and change every file in this export." Choosing `0.0.0.0/0` shows "Any IPv4 address can mount this
export. Use this only on a network you control."

### SMB share: add, edit, duplicate

```text
+-- Add SMB share -------------------------------------------------------- x --+
| Container   [v shop ]   Folder [/ ] [Choose...]                              |
| Name        [shop   ]   Clients connect to \\pepperx.example\shop           |
| Client networks [10.0.4.0/24 ]                                               |
| Access      [ ] Read only                                                    |
| Accounts    (o) Every account   ( ) Only these: [alice x] [bob x] [+]        |
| Guest       [v None ]  None, Read only, Read and write                      |
|             Guest access is off on this controller. <Open SMB settings>      |
| Encryption  [v Preferred ]  Preferred, Required, Off                         |
|             Required refuses SMB 2 clients, which cannot encrypt.           |
|                                                         [Cancel] [Save]      |
+------------------------------------------------------------------------------+
```

Name rules: 1 to 80 characters, none of `\ / : * ? " < > |`, not ending in `.` or space, unique without regard to case
(Windows treats share names that way). The name `IPC$` and names ending in `$` are refused ("Names ending in $ are
hidden administrative shares on Windows and are reserved.").

### SMB account: add, edit, set password

```text
+-- Add SMB account ------------------------------------------- x --+
| Name      [alice        ]  Letters, digits, ., _, -; up to 32.   |
| User ID   [1000 ]  Group ID [1000 ]                               |
| Groups    [2000, 2001   ]  More group IDs, separated by commas.   |
| Password  [************ ] (eye)   At least 12 characters.         |
| Confirm   [************ ] (eye)                                   |
|           [Generate a password]                                   |
|                                              [Cancel] [Add]       |
+-------------------------------------------------------------------+
```

Generate fills both fields and shows the value once with `CopyButton` ("Copy it now. It is not shown again."). Set
password is the same two fields alone. Edit has no password fields.

### Delete export, share, account

`ConfirmModal`: "Delete NFS export /shop? Clients that have it mounted get errors on their next operation. The files
are not deleted." Share: "Delete SMB share shop? Connected clients are disconnected from it. The files are not
deleted." Account: "Delete SMB account alice? Sessions signed in as alice end now."

## Warden dashboard pages

Warden pages use `ResourcePage` where they list records and the Warden form components otherwise. Every write control is
hidden, not disabled, when the caller lacks the permission, and the page says once at the top "You can see these settings
but not change them" for a reader.

### Access > File protocols (`access/file-protocols`)

New view `FileProtocolsPage.jsx`. One form, saved as one `PUT`, because methods depend on each other.

```text
Access
File protocols                                                       [Save]
[Users] [Credentials] [Roles] ... [File protocols] [Kerberos] [Client certificates]
Choose whether people in tenant Acme can mount its containers over NFS and SMB,
and how they prove who they are. Roles still decide what each person may do.

+-- NFS ------------------------------------------------------------------+
| [x] Offer NFS                                                           |
| Mutual TLS     ( ) Off  ( ) Allowed  (o) Required                       |
|                Clients present a client certificate registered to a     |
|                credential. Linux only.                                  |
|                Required: every NFS connection must present one; a       |
|                Kerberos ticket, if used too, names the user.            |
| Kerberos       [v Off ]   Off, krb5 and stronger, krb5i and stronger,  |
|                           krb5p only                                    |
|                Needs a realm on the Kerberos tab. <Open Kerberos>       |
| ! With only mutual TLS, macOS and Windows users cannot use NFS. They     |
|   can use SMB.                                                          |
+-------------------------------------------------------------------------+
+-- SMB ------------------------------------------------------------------+
| [x] Offer SMB                                                           |
| Sign in with   [x] Access key and secret                                |
|                [ ] SMB password (set per user, separate from sign-in)   |
|                [ ] Kerberos   (not offered by this Warden)              |
| Encryption     (o) Preferred  ( ) Required  ( ) Off                     |
|                Preferred: SMB 3 clients encrypt when they can; the      |
|                others connect, signed.                                  |
| Signing        Always required. Warden does not offer unsigned SMB.     |
+-------------------------------------------------------------------------+
Last changed 2 hours ago by admin@acme.example. Every change is audited.
```

- A method the system has not allowed (`offered` in the answer) is shown with "(not offered by this Warden)" and is not
  selectable. **Exception to U7**: this page is for the administrator who must know the cap exists; the Connect page
  hides such methods.
- Turning NFS or SMB off asks: "Turn off NFS for Acme? Clients that have containers mounted get errors on their next
  operation." with **Turn off** (danger).
- Saving with no method chosen for an offered protocol is refused inline: "Choose at least one way to sign in, or turn
  SMB off."
- Choosing a Kerberos method with no realm saves, and shows a warning: "No Kerberos realm is registered yet, so
  Kerberos sign-in fails until you add one."
- Encryption Off shows "SMB traffic, including file contents, crosses the network unencrypted."
- The encryption choices follow F5 and the plan's method table; see [Changes to the plan](#changes-to-the-plan) for the
  conflict between them.

### Access > Kerberos (`access/kerberos`)

New view `KerberosRealmsPage.jsx`. A list of realms (usually one) and, per realm, a detail page-dialog.

```text
Kerberos realms                                                 [+ Add realm]
Warden accepts Kerberos tickets only for realms registered here, and only
for this tenant's containers.
+----------------+-------------------------+-----------------------+--------------+-----+
| REALM          | KDCS                    | KEYTAB                | PRINCIPALS   |     |
+----------------+-------------------------+-----------------------+--------------+-----+
| CORP.EXAMPLE   | kdc1.corp.example:88 +1 | nfs/, cifs/ (kvno 3)  | Rule + 4     | [...] |
|                |                         | uploaded 5 days ago   | explicit     |       |
+----------------+-------------------------+-----------------------+--------------+-----+
```

Row menu: View, Edit, Upload keytab, Test a principal, View JSON, Delete. The realm detail (large modal) has three
sections: Realm (name, KDCs), Keytab (what it holds, never the keys), Principal mapping (rule, explicit mappings table
with + Add and Delete, and **Test a principal**).

### Access > Client certificates (`access/client-certificates`)

New view `ClientCertificatesPage.jsx`: every certificate of the tenant, across credentials.

| Column | Content |
|---|---|
| Name | The name given at registration |
| Credential | Credential name, linking to it, and its access key (muted) |
| Subject | `CN=build-agent-01` |
| Thumbprint | SHA-256, first 16 hex digits with `CopyButton` for the whole value |
| Expires | Relative, with a warning badge within 30 days and a danger badge (Expired) after |
| Last used | Relative, or Never |
| Status | (Active), (Revoked) |

Row menu: View, Revoke (danger, confirmation: "Revoke certificate build-agent-01? NFS clients using it are disconnected
now."), View JSON. Filter: credential, status, expiring within 30 days.

### Users and Credentials (changed)

Users: a column **SMB password** ("Set 3 days ago", "Not set"), hidden unless the tenant allows SMB passwords; hidden
columns **UID** and **GID**. Row menu adds **Set SMB password** (or **Reset SMB password** when one is set) and **Clear
SMB password**. The user detail shows "Files this user creates are owned by 20017:20000" and the SMB user name with
copy.

Credentials: row menu adds **Client certificates** (when mutual TLS is allowed), which opens the certificate dialog
listing that credential's certificates with **+ Register**. Detail shows UID and GID.

### Data > Connect (`data/connect/s3`, `/nfs`, `/smb`)

The existing page becomes the S3 tab, unchanged. NFS and SMB tabs: [Connect: commands per client](#connect-commands-per-client).

### Data > Containers: File access (changed)

The container detail dialog gains, in its Files section (built with FP29.2; the addresses are in its How to connect section):

```text
FILE ACCESS
NFS    [x] Offer over NFS as warden.example:/shop
SMB    [x] Offer over SMB as \\warden.example\shop
       [ ] Read only for everyone (roles can still allow less, never more)
       Both are off for the whole tenant when File protocols turns them off.
```

Defaults are on for every container while the tenant offers the protocol. A tenant administrator can withdraw one
container (a payroll archive, say) without touching roles.

### Activity > Audit (changed)

The protocol filter gains NFS and SMB. The request type filter, when NFS is chosen, lists NFS operations (`READ`,
`WRITE`, `CREATE`, `REMOVE`, `RENAME`, `SETATTR`, `LOCK`, ...), and for SMB its commands (`CREATE`, `READ`, `WRITE`,
`SET_INFO`, `LOCK`, ...), each with the scope it needs ("WRITE: Write on Object"). A denial's detail reads:

```text
NFS WRITE denied                                         2 minutes ago
Principal   build-agent-01 (credential, access_IixG...) via client certificate
Container   shop          Path   report.pdf
Needed      Write on Object
Why         Role Viewer, assigned at tenant scope, grants Read only.
Client      10.0.4.17:871     Connection opened 4 minutes ago
Count       3 identical denials on this connection within 10 seconds
```

The count is of the records on the page (FP29.3): identical denials within 10 seconds of the first share its row, a button shows
each, and paging keeps counting records, since every one is stored.

New event types get labels (DX.md): File protocols changed, Kerberos realm added, changed, or deleted, Keytab
uploaded, Principal mapping changed, Client certificate registered or revoked, SMB password set or cleared.

### System > Settings (changed)

Three cards: **NFS listener** (`dataPlane.nfs` and `dataPlane.nfsProtocol`), **SMB listener** (`dataPlane.smb` and
`dataPlane.smbProtocol`), **File protocols** (`files.allowedNfsMethods`, `allowedSmbMethods`, `enforceModeBits`,
`serviceHostNames`, `minSmbPasswordLength`, uid and gid range). The caps card says: "Tenants choose among these. Removing
one that a tenant uses turns it off for that tenant at once, and the tenant's File protocols page says so."

## Warden dashboard dialogs

### Register a client certificate

```text
+-- Register a client certificate for build-agent-01 --------------------- x --+
| Name         [ci-runner-3                     ]                              |
| Certificate  [Choose file...]  or paste below                                |
|              [-----BEGIN CERTIFICATE-----                    ]               |
|              [MIIB...                                        ]               |
|              Public certificate only (PEM). Never paste the private key.     |
| Subject      CN=ci-runner-3                                                  |
| Thumbprint   9F:3A:...:C1 (SHA-256)                                          |
| Valid        until 2027-12-23 (in 365 days)                                  |
|                                                    [Cancel] [Register]       |
+------------------------------------------------------------------------------+
```

Subject, thumbprint, and validity are parsed in the browser as soon as a certificate is present (a small ASN.1 reader,
or `crypto.subtle` digest over the DER for the thumbprint), so the person checks the file before sending it. Refusals in
the browser: contains a private key (U10); not PEM; more than one certificate ("Paste one certificate. For a chain,
register the client's own certificate, the first one."); expired. Server refusals: already registered to another
credential (409, names which); `files.maxCertificatesPerCredential` reached.

Below the form, folded "Do not have a certificate yet?" shows the `openssl` command from the Connect page.

### Set or reset an SMB password

```text
+-- Set SMB password for alice@acme.example ------------------- x --+
| (o) Generate one for me (recommended)                             |
| ( ) Type one                                                      |
|     Password [            ] (eye)  At least 12 characters.        |
|     Confirm  [            ] (eye)                                 |
| This is not alice's sign-in password, and changing one does not   |
| change the other. Existing SMB connections stay signed in until   |
| they reconnect.                                                   |
|                                              [Cancel] [Set]       |
+-------------------------------------------------------------------+
```

Generate ends in `SecretDialog` with the password and the SMB user name (`ten_...\alice@acme.example`), both with copy,
and "Shown once. If it is lost, reset it." The same dialog, without the user name in the title, is offered to a signed-in
user for itself on Connect > SMB ("Set my SMB password").

### Add or edit a Kerberos realm

```text
+-- Add Kerberos realm ---------------------------------------------- x --+
| Realm    [CORP.EXAMPLE        ]  Upper case, as in krb5.conf.           |
| KDCs     [kdc1.corp.example:88 ]                                        |
|          [kdc2.corp.example    ]  One per line; port 88 if omitted.     |
| MAPPING PRINCIPALS TO USERS                                              |
|          (o) By e-mail: alice@CORP.EXAMPLE is the user whose e-mail is   |
|              alice@[corp.example____]                                   |
|          ( ) Exactly: the principal, lower-cased, is the user's e-mail  |
|          ( ) Only the explicit mappings below                           |
|          Explicit mappings always win over the rule.                    |
|                                               [Cancel] [Add realm]      |
+--------------------------------------------------------------------------+
```

After **Add realm** the dialog moves to the keytab step: "Upload the keytab for CORP.EXAMPLE" with a file input (at most
64 KiB, `files.maxKeytabBytes`). The answer is shown as a table of principals found, with a check or a cross for each
Warden host name in `files.serviceHostNames`:

```text
KEYTAB FOR CORP.EXAMPLE                       uploaded just now
PRINCIPAL                                 KVNO  ENCRYPTION         USED FOR
nfs/warden.example@CORP.EXAMPLE           3     aes256-cts, aes128  NFS   (ok)
cifs/warden.example@CORP.EXAMPLE          3     aes256-cts          SMB   (ok)
nfs/warden-2.example@CORP.EXAMPLE         -                         NFS   (missing)
! No key for nfs/warden-2.example. Clients that connect to that host name
  are refused. Add it to the keytab and upload again.
```

### Test a principal

```text
+-- Test a principal in CORP.EXAMPLE ----------------- x --+
| Principal [alice@CORP.EXAMPLE    ]           [Test]      |
| -> alice@acme.example (user, by e-mail rule)             |
|    Role TenantMember; files owned by 20017:20000         |
+----------------------------------------------------------+
```

Not found: "No user in Acme matches alice@CORP.EXAMPLE. Add an explicit mapping, or a user with the e-mail
alice@corp.example." A principal of another realm: "bob@OTHER.EXAMPLE is not in CORP.EXAMPLE."

## Connect: commands per client

**How to connect to one container.** Both dashboards also show these instructions for a single container: its REST and S3
addresses, then a tab each for SMB and NFS (and Redis on the node) with that container's own shares and exports only. They are in
the container's details, under **How to connect** in its menu, and behind a button of the same name on the Objects page. A
container that is not shared or exported says so and offers to do it. The container details dialog takes 95% of the window in both
directions: the figures on top, a list of sections on the left, and one section at a time at full width.

Both dashboards build the same cards from a shared helper, `utils/fileSnippets.js` (node) and its copy in Warden, with
unit tests per client, port, and option. Inputs: host, ports, export or share, account or user name, method, TLS. The host
follows `listenerHost` in `ClientsView.jsx`; when the browser reached the controller by `localhost` or `127.0.0.1`, the
card says "Replace localhost with an address clients can reach."

### Node: NFS card

```text
+-- NFS ------------------------------------------------------------------------+
| Export [v /shop (shop) ]                  Client [Linux] [macOS] [Windows]   |
| Version [v NFSv4.2 ]  (lists only enabled versions)                           |
|                                                                               |
| sudo mkdir -p /mnt/shop                                                [copy] |
| sudo mount -t nfs -o vers=4.2 pepperx.example:/shop /mnt/shop                 |
|                                                                               |
| Mount at boot, in /etc/fstab:                                          [copy] |
| pepperx.example:/shop  /mnt/shop  nfs  vers=4.2,_netdev  0  0                 |
|                                                                               |
| This export allows 10.0.4.0/24. Root on the client acts as user 65534.        |
| Last client: 10.0.4.17, 12 seconds ago.                    <Troubleshooting>  |
+-------------------------------------------------------------------------------+
```

| Client | Commands | Notes on the card |
|---|---|---|
| Linux, NFSv4.x | `sudo mount -t nfs -o vers=4.2 host:/shop /mnt/shop`; with a port other than 2049, `-o vers=4.2,port=12049`; with TLS required, `-o vers=4.2,xprtsec=tls` | TLS: "Needs Linux 6.5 or later and the `tlshd` service (ktls-utils)." |
| Linux, NFSv3 | `sudo mount -t nfs -o vers=3,proto=tcp,port=2049,mountport=20048 host:/shop /mnt/shop` | "File locks over NFSv3 need the lock service; if `flock` fails, see Troubleshooting." (see [Changes to the plan](#changes-to-the-plan): NLM and rpcbind) |
| macOS | `sudo mkdir -p /Volumes/shop` then `sudo mount -t nfs -o vers=4 host:/shop /Volumes/shop`; Finder > Go > Connect to Server: `nfs://host/shop` | "macOS speaks NFSv4.0 and NFSv3. If NFSv4.0 is off on this controller, use `vers=3`." Shown only when NFSv4.0 or NFSv3 is enabled. |
| Windows | Turn on "Services for NFS > Client for NFS" (Pro and Enterprise), then `mount -o anon \\host\shop Z:` | "Windows' NFS client speaks NFSv3 only and is slow with many small files. SMB is the better choice on Windows." with a link to the SMB card. Shown only when NFSv3 is on. |

### Node: SMB card

```text
+-- SMB ------------------------------------------------------------------------+
| Share [v shop ]   Sign in as [v alice ] (accounts this share allows, or Guest)|
| Client [Windows] [macOS] [Linux]                                              |
|                                                                               |
| net use Z: \\pepperx.example\shop /user:alice *                        [copy] |
| Windows asks for alice's password.                                            |
| Or in Explorer: \\pepperx.example\shop                                 [copy] |
+-------------------------------------------------------------------------------+
```

| Client | Commands | Notes on the card |
|---|---|---|
| Windows, account | `net use Z: \\host\shop /user:alice *`; on a port other than 445, `net use Z: \\host\shop /TCPPORT:4450 /user:alice *` | Port other than 445: "Windows 11 24H2 and Windows Server 2025 or later only. Earlier Windows connects on port 445 alone." (unverified, check in FP22) |
| Windows, guest | No command at first. The card says "Windows 11 refuses guest access by default (it requires signing and blocks insecure guest logons). Use an account." with **Add an account**. Folded below: the policy names and a warning. | |
| macOS | Finder > Go > Connect to Server: `smb://alice@host/shop`; Terminal: `mkdir -p ~/shop && mount_smbfs //alice@host/shop ~/shop`; port: `smb://alice@host:4450/shop` | |
| Linux | `sudo mount -t cifs //host/shop /mnt/shop -o credentials=/etc/pepperx-shop.cred,uid=$(id -u),gid=$(id -g),vers=3.1.1`; then the credentials file (`username=alice` and `password=` on two lines, `chmod 600`); guest: `-o guest`; encryption required: add `,seal`; port: `,port=4450` | "Install cifs-utils first." |

### Warden: NFS tab

Order: one block per allowed method, mutual TLS first. A method needs: a tenant container picker at the top (from the
tenant's containers, `File access` NFS on), and the Warden host and port from the connect answer.

```text
Connect > NFS                          Container [v shop ]
NFS through Warden for tenant Acme. Files you create are owned by 20017:20000.

1  MUTUAL TLS (Linux, kernel 6.5 or later)
   a. Create a key and certificate on the client:                        [copy]
      openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes \
        -keyout client.key -out client.crt -days 365 -subj "/CN=$(hostname)"
   b. Register client.crt with your credential.     [Register a certificate]
      You have 1 registered certificate. <Manage>
   c. Tell tlshd about it, in /etc/tlshd.conf:                           [copy]
      [authenticate.client]
      x509.truststore= /etc/pki/warden-ca.pem
      x509.certificate= /etc/pki/client.crt
      x509.private_key= /etc/pki/client.key
      Save Warden's CA as /etc/pki/warden-ca.pem.  [Download CA]
   d. Mount:                                                             [copy]
      sudo mount -t nfs -o vers=4.2,xprtsec=mtls warden.example:/shop /mnt/shop

2  KERBEROS (Linux and macOS), realm CORP.EXAMPLE, krb5i or stronger
   kinit alice@CORP.EXAMPLE                                              [copy]
   sudo mount -t nfs -o vers=4.2,sec=krb5p warden.example:/shop /mnt/shop
   macOS: sudo mount -t nfs -o vers=4,sec=krb5p warden.example:/shop /Volumes/shop
   The client needs rpc.gssd (Linux) and CORP.EXAMPLE in /etc/krb5.conf.

macOS and Windows cannot use mutual TLS for NFS. Use Kerberos, or SMB.  <SMB>
```

`sec=` uses the tenant's minimum flavor, or `krb5p` when the minimum is lower (the strongest is offered by default).
"Download CA" serves the certificate Warden presents (`GET /v1.0/tenants/{t}/file-protocols/connect` gives its PEM).
When the tenant offers no NFS: the tab says "Tenant Acme does not offer NFS. Your tenant administrator can turn it on in
Access > File protocols." with a link only for those who can open that page.

### Warden: SMB tab

```text
Connect > SMB                          Container [v shop ]
Share \\warden.example\shop. SMB 3 clients encrypt when they can; others are signed.

1  ACCESS KEY AND SECRET
   User name   access_IixG8h23M36ZoY58pVW3TdsCUMBmutxV      [copy]
   Password    your secret key (shown once when the credential was made;
               <Rotate> if it is lost)
   [Windows] [macOS] [Linux]
   net use Z: \\warden.example\shop /user:access_IixG8h23M36ZoY58pVW3TdsCUMBmutxV *

2  SMB PASSWORD
   User name   ten_mxgodfhy_CXurpQqrgZ9\alice@acme.example  [copy]
   Password    your SMB password. You have none yet. [Set my SMB password]

3  KERBEROS, realm CORP.EXAMPLE
   Windows joined to CORP.EXAMPLE: net use Z: \\warden.example\shop
   Linux: kinit alice@CORP.EXAMPLE, then mount -t cifs ... -o sec=krb5,vers=3.1.1
```

When the session is a credential (signed in with an access key), block 1 fills in that credential's access key, and
block 2 is hidden. When it is a user, block 1 has a credential picker of the user's credentials. Encryption Required
adds `,seal` to the Linux command.

## Troubleshooting

A folded section at the bottom of each Connect card, the same on both dashboards with the Warden rows added. Each row:
what the client printed, what it means, what to do. The strings are what the clients are known to print; FP22 replaces
any that differ with what was seen.

| Client says | Means | Do |
|---|---|---|
| `mount.nfs: access denied by server while mounting host:/shop` | The export does not exist, or this client's address is not in its client networks. Through Warden: the certificate or ticket was refused. | Check the name in File sharing > NFS exports and the client networks. Through Warden: check that the certificate is registered and not expired, and that the tenant offers this method. |
| `mount.nfs: Connection refused`, or a timeout | NFS is off, or a firewall blocks port 2049 (and 20048 for NFSv3). | Test with `nc -vz host 2049`. Turn NFS on in Settings (restart needed). |
| `mount.nfs: Protocol not supported` | The version asked for is off. | Use a version this controller offers: the Version select lists them. |
| `mount.nfs: an incorrect mount option was specified` with `xprtsec` | The client kernel is older than 6.5, or `tlshd` is not running. | `uname -r`; `systemctl status tlshd`. |
| `Permission denied` on a file | Node: the file's permissions do not allow this user (squash may have mapped root to 65534). Warden: your role does not allow it. | Node: check owner and permissions in the file browser. Warden: ask your tenant administrator; the denial is in Activity > Audit. |
| `flock: ... No locks available` (NFSv3) | The lock service is not reachable. | Use NFSv4, which has locking built in. |
| Windows `System error 1272` | Windows blocks guest access. | Use an account (node) or an access key or SMB password (Warden). |
| Windows `System error 53` or `67` | Windows cannot reach the server or the share does not exist. | Check the share name; test with `Test-NetConnection host -Port 445`. |
| Windows `System error 86` or `1326`; Linux `mount error(13)`; macOS "The user name or password is not correct" | Wrong user name or password. | Type the user name exactly as shown above, with the domain part for an SMB password. |
| Linux `mount error(95)` or `mount error(112)` | The SMB version asked for is not offered, or encryption is required and the client did not encrypt. | Use `vers=3.1.1`, and `seal` where the Warden tenant requires encryption. |
| macOS "There was a problem connecting to the server" | Any of the above; macOS does not say which. | Run the `mount_smbfs` command in Terminal, which prints the reason. |

## States

`+` the page or dialog has it; `n/a` cannot happen.

| Page or dialog | Empty | Loading | Error | Partial | Forbidden |
|---|---|---|---|---|---|
| Node: Files tab | Folder is empty: "This folder is empty. Upload files or create a folder." | Skeleton rows, header and breadcrumb drawn at once | `ErrorBanner` with Retry; "This folder no longer exists (renamed or deleted, perhaps over NFS or SMB)." with **Open the parent** | A page that loaded, then **Load more** failed: rows stay, the button becomes "Could not load more. Try again." | Proxy 403: the server's message |
| Node: NFS exports, SMB shares, SMB accounts | Product-specific `EmptyState` with the add button | `DataTable` loading | Retry | Settings failed but list loaded: list shown, banner "Could not read whether NFS is on." | Proxy 403 |
| Node: Renamed keys | "No keys needed renaming. Every key was already a valid path." | + | + | n/a | Proxy 403 |
| Node: Connect cards | NFS off: "NFS is off on this controller." with the setting link; no exports: "No exports yet." with **+ Add export** | Card skeleton | "Could not read the listener settings." with Retry; commands then use defaults and say so | Exports failed, settings loaded: commands with `EXPORT` as a placeholder and a warning | n/a |
| Node: dialogs | n/a | Primary button shows a spinner and the dialog stays | Summary at the top, field errors inline | Upload and folder delete show done and failed counts | n/a |
| Warden: File protocols | Never empty (defaults are Off) | + | + | `offered` missing (older Warden): methods shown without caps, with a note | Read-only notice; hidden Save |
| Warden: Kerberos | "No realms yet. Add your realm to accept Kerberos tickets." | + | + | Keytab missing on a realm: warning badge in its row | Tab hidden |
| Warden: Client certificates | "No client certificates. Register one from a credential." | + | + | n/a | Tab hidden |
| Warden: Connect NFS, SMB | Tenant offers none: the sentence of U7 | + | Connect answer failed: "Could not read how to connect. Try again." | A method allowed but not usable (Kerberos with no realm): its block says why | n/a (every principal may read) |
| Warden: certificate, SMB password, realm dialogs | n/a | + | + | Keytab with some host names missing (warning, not error) | Actions hidden |

Memory mode, on File sharing pages: an info banner "This controller runs in Memory mode. Exports, shares, and accounts
made here are lost when it restarts. Accounts in pepperx.json are kept."

## Copy

English JSON for every new message. Keys under existing namespaces are additions. `{{name}}` placeholders follow
i18next; counts use `_one` and `_other` (plus the forms each language needs; see [Six languages](#six-languages)).

### Node dashboard (`dashboard/src/i18n/en.json`)

```json
{
  "nav": {
    "files": "File sharing",
    "filesExports": "NFS exports",
    "filesShares": "SMB shares",
    "filesAccounts": "SMB accounts",
    "filesKeyRenames": "Renamed keys"
  },
  "containers": {
    "filesSection": "Files",
    "filesNote": "Files in this container can be shared over NFS and SMB.",
    "chunkSize": "Chunk size",
    "chunkSizeOption": "{{size}}",
    "chunkSizeRecommended": "{{size}} (recommended)",
    "chunkSizeHint": "Large files are stored in pieces up to this size. Larger pieces suit big sequential files; smaller ones suit many small edits. Cannot be changed later.",
    "nameCase": "Names",
    "nameCaseSensitive": "Case-sensitive: Report.txt and report.txt are two files (Linux, macOS, S3)",
    "nameCaseInsensitive": "Case-insensitive: one file, spelled as first written (Windows-first shares)",
    "nameCaseHint": "Cannot be changed later.",
    "nameCaseColumn": "Name case",
    "nameCaseSensitiveShort": "Case-sensitive",
    "nameCaseInsensitiveShort": "Case-insensitive",
    "fileDefaults": "Defaults for new files",
    "fileDefaultsSummary": "owner {{uid}}, group {{gid}}, files {{fileMode}}, folders {{directoryMode}}",
    "defaultOwner": "Owner (user ID)",
    "defaultGroup": "Group (group ID)",
    "defaultFileMode": "Files",
    "defaultDirectoryMode": "Folders",
    "exportedAs": "Exported as",
    "sharedAs": "Shared as",
    "andMore_one": "and {{count}} more",
    "andMore_other": "and {{count}} more",
    "exportOverNfs": "Export over NFS",
    "shareOverSmb": "Share over SMB",
    "browseFiles": "Browse files",
    "sharedColumn": "Shared",
    "renamedKeys_one": "{{count}} key was renamed by the 0.7.0 upgrade",
    "renamedKeys_other": "{{count}} keys were renamed by the 0.7.0 upgrade",
    "createdWithActions": "Container {{name}} created. Share it with file clients:"
  },
  "permissions": {
    "owner": "Owner",
    "group": "Group",
    "others": "Others",
    "read": "Read",
    "write": "Write",
    "execute": "Open or list",
    "special": "Special bits",
    "setuid": "Set user ID",
    "setgid": "Set group ID",
    "sticky": "Sticky",
    "octal": "Octal",
    "spoken": "Owner: {{owner}}. Group: {{group}}. Others: {{others}}.",
    "none": "none",
    "invalidOctal": "Use three or four octal digits, such as 0644."
  },
  "files": {
    "title": "Files in {{container}}",
    "subtitle": "Folders and files as NFS and SMB clients see them. The same data as the Objects tab.",
    "tab": "Files",
    "breadcrumb": "Path",
    "root": "{{container}}",
    "showAsObjects": "Show as objects",
    "openInFiles": "Open in Files",
    "newFolder": "New folder",
    "upload": "Upload",
    "uploadFiles": "Upload files",
    "uploadFolder": "Upload folder",
    "filter": "Filter",
    "filterPlaceholder": "Filter this folder by name",
    "clearFilter": "Clear filter",
    "columnName": "Name",
    "columnSize": "Size",
    "columnModified": "Modified",
    "columnOwner": "Owner",
    "columnGroup": "Group",
    "columnPermissions": "Permissions",
    "columnType": "Type",
    "folder": "Folder",
    "file": "File",
    "link": "Link",
    "readOnlyFile": "Read-only file ({{type}})",
    "itemCount_one": "{{count}} item in this folder",
    "itemCount_other": "{{count}} items in this folder",
    "loadMore": "Load more",
    "loadMoreFailed": "Could not load more. Try again.",
    "empty": "This folder is empty. Upload files or create a folder.",
    "emptyFiltered": "Nothing in this folder starts with {{filter}}.",
    "folderGone": "This folder no longer exists. It may have been renamed or deleted, perhaps over NFS or SMB.",
    "openParent": "Open the parent folder",
    "linkBroken": "This link points at a path that does not exist in {{container}}.",
    "actionsFor": "Actions for {{name}}",
    "open": "Open",
    "download": "Download",
    "rename": "Rename",
    "renameLabel": "New name for {{name}}",
    "move": "Move",
    "moveHere": "Move here",
    "moveTitle_one": "Move {{name}}",
    "moveTitle_other": "Move {{count}} items",
    "moveIntoItself": "Cannot move a folder into itself",
    "copyPath": "Copy path",
    "details": "Details",
    "delete": "Delete",
    "selected_one": "{{count}} selected",
    "selected_other": "{{count}} selected",
    "clearSelection": "Clear selection",
    "renamed": "Renamed {{from}} to {{to}}.",
    "renamedFolder_one": "Renamed {{from}} to {{to}}. {{count}} item moved with it.",
    "renamedFolder_other": "Renamed {{from}} to {{to}}. {{count}} items moved with it.",
    "moved_one": "Moved {{count}} item to {{target}}.",
    "moved_other": "Moved {{count}} items to {{target}}.",
    "replaceTitle": "Replace {{name}}?",
    "replaceText": "A file named {{name}} already exists in {{folder}}. Replace it?",
    "replace": "Replace",
    "targetNotEmpty": "A folder named {{name}} already exists in {{folder}} and is not empty.",
    "newFolderTitle": "New folder in {{path}}",
    "nameHint": "Up to 255 bytes. Not \".\" or \"..\", and no \"/\".",
    "nameEmpty": "Enter a name.",
    "nameTooLong": "That name is {{bytes}} bytes; the limit is 255.",
    "nameDot": "A name cannot be . or ..",
    "nameSlash": "A name cannot contain /. To make nested folders, create them one at a time.",
    "nameNul": "A name cannot contain a NUL character.",
    "nameExists": "A file or folder named {{name}} already exists here.",
    "nameCaseClash": "{{existing}} already exists here. In this container, names that differ only in case are the same name.",
    "folderCreated": "Created folder {{name}}.",
    "uploadingTitle_one": "Uploading {{count}} file to {{path}}",
    "uploadingTitle_other": "Uploading {{count}} files to {{path}}",
    "uploadProgress": "{{done}} of {{total}}, {{bytes}}",
    "uploadDone_one": "Uploaded {{count}} file to {{path}}.",
    "uploadDone_other": "Uploaded {{count}} files to {{path}}.",
    "uploadFailed_one": "{{count}} failed",
    "uploadFailed_other": "{{count}} failed",
    "uploadCancel": "Cancel",
    "uploadCancelled": "Upload stopped. {{done}} of {{total}} files were uploaded.",
    "clashTitle": "{{name}} already exists in {{path}}",
    "clashReplace": "Replace it",
    "clashKeepBoth": "Keep both: upload as \"{{newName}}\"",
    "clashSkip": "Skip this file",
    "clashAll_one": "Do this for the other {{count}} clash",
    "clashAll_other": "Do this for the other {{count}} clashes",
    "clashCancel": "Cancel upload",
    "clashGoOn": "Go on",
    "structuredUpload": "{{name}} is a {{type}} value, which only RESP and the value routes can change. Choose another name.",
    "deleteFileTitle": "Delete {{name}}?",
    "deleteFileText": "It is gone for every protocol: NFS, SMB, S3, and REST.",
    "deleteFileVersioned": "A delete marker is added; earlier versions stay.",
    "deleteFolderTitle": "Delete folder {{name}}",
    "deleteCounting": "Counting...",
    "deleteCounted": "{{files}} files and {{folders}} folders, {{bytes}}",
    "deleteFolderText": "They are gone for every protocol: NFS, SMB, S3, and REST.",
    "deleteTypeToConfirm": "Type {{name}} to confirm",
    "deleteProgress": "Deleted {{done}} of {{total}}",
    "deleteStop": "Stop",
    "deleteStopped": "Stopped at {{path}}: {{reason}}. {{done}} entries were deleted; {{remaining}} remain.",
    "deleteDone_one": "Deleted {{count}} item.",
    "deleteDone_other": "Deleted {{count}} items.",
    "detailsObjectId": "Object ID",
    "general": "General",
    "size": "Size",
    "type": "Type",
    "links": "Links",
    "contentType": "Content type",
    "modified": "Modified",
    "changed": "Changed",
    "created": "Created",
    "accessed": "Accessed",
    "changeCounter": "Change counter",
    "permissionsSection": "Permissions",
    "windowsAttributes": "Windows attributes",
    "dosReadOnly": "Read-only",
    "dosHidden": "Hidden",
    "dosSystem": "System",
    "dosArchive": "Archive",
    "asObject": "As an object",
    "s3Key": "S3 key",
    "openAsObject": "Open as object",
    "attributesSaved": "Saved the attributes of {{name}}.",
    "lockedByClient": "{{name}} is locked by a file client ({{holder}}). Try again when it is closed."
  },
  "exports": {
    "title": "NFS exports",
    "subtitle": "Containers, or folders in them, that NFS clients on the networks you choose can mount.",
    "add": "Add export",
    "addTitle": "Add NFS export",
    "editTitle": "Edit NFS export {{name}}",
    "duplicateTitle": "Duplicate NFS export {{name}}",
    "container": "Container",
    "folder": "Folder",
    "chooseFolder": "Choose...",
    "name": "Name",
    "nameHint": "Clients mount {{host}}:/{{name}}",
    "nameRules": "1 to 64 characters: letters, digits, ., _, -, and / between parts.",
    "nameTaken": "An export named /{{name}} already exists on this controller.",
    "clientNetworks": "Client networks",
    "clientNetworksHint": "One address range per line, such as 10.0.4.0/24 or fd00::/64.",
    "browserAddress": "Your browser reached this controller from {{address}}.",
    "clientNetworksEmpty": "Add at least one client network. Use 0.0.0.0/0 to allow any IPv4 address.",
    "clientNetworkInvalid": "{{value}} is not an address range. Write it as 10.0.4.0/24 or fd00::/64.",
    "anyAddressWarning": "Any {{family}} address can mount this export. Use this only on a network you control.",
    "anyAddressBadge": "Any address",
    "access": "Access",
    "readOnly": "Read only",
    "readWrite": "Read and write",
    "squash": "User IDs",
    "squashRoot": "Map root to anonymous: root on the client acts as {{uid}}",
    "squashAll": "Map everyone to anonymous: every client user acts as {{uid}}",
    "squashNone": "Trust client IDs: root on the client is root here",
    "squashNoneWarning": "Anyone on these networks who is root on their own machine can read and change every file in this export.",
    "squashRootShort": "Root to anonymous",
    "squashAllShort": "All to anonymous",
    "squashNoneShort": "Trusted",
    "anonymousUid": "Anonymous user",
    "anonymousGid": "Anonymous group",
    "security": "Security",
    "requireTls": "Require TLS (RPC-with-TLS)",
    "requireTlsHint": "Clients mount with -o xprtsec=tls. Needs a certificate in NFS settings.",
    "requireTlsUnavailable": "Add a certificate in NFS settings first.",
    "tlsBadge": "TLS",
    "connect": "Connect",
    "saved": "Saved NFS export /{{name}}.",
    "created": "Created NFS export /{{name}}.",
    "deleteTitle": "Delete NFS export /{{name}}?",
    "deleteText": "Clients that have it mounted get errors on their next operation. The files are not deleted.",
    "deleted": "Deleted NFS export /{{name}}.",
    "empty": "No NFS exports yet. Add one to let NFS clients mount a container.",
    "noMatches": "No exports match these filters.",
    "nfsOff": "NFS is off on this controller. Exports are saved, but clients cannot mount them until Nfs.Enabled is on.",
    "nfsRestartPending": "NFS is turned on but the controller has not restarted yet.",
    "openSettings": "Open NFS settings",
    "restartNeeded": "restart needed",
    "settingsUnknown": "Could not read whether NFS is on.",
    "count_one": "{{count}} export",
    "count_other": "{{count}} exports"
  },
  "shares": {
    "title": "SMB shares",
    "subtitle": "Containers, or folders in them, that Windows, macOS, and Linux can connect to over SMB.",
    "add": "Add share",
    "addTitle": "Add SMB share",
    "editTitle": "Edit SMB share {{name}}",
    "duplicateTitle": "Duplicate SMB share {{name}}",
    "nameHint": "Clients connect to \\\\{{host}}\\{{name}}",
    "nameRules": "1 to 80 characters, none of \\ / : * ? \" < > |, not ending in a period or space.",
    "nameReserved": "Names ending in $ are hidden administrative shares on Windows and are reserved.",
    "nameTaken": "A share named {{name}} already exists. Share names ignore case.",
    "accounts": "Accounts",
    "accountsAll": "Every account",
    "accountsOnly": "Only these",
    "accountsNone": "This share allows only chosen accounts, and none is chosen. Choose one, or allow every account.",
    "guest": "Guest",
    "guestNone": "None",
    "guestReadOnly": "Read only",
    "guestReadWrite": "Read and write",
    "guestOff": "Guest access is off on this controller.",
    "guestWriteWarning": "Anyone on these networks can change files here without signing in.",
    "guestBanner_one": "{{count}} share allows guest access, but guest access is off on this controller, so guests are refused.",
    "guestBanner_other": "{{count}} shares allow guest access, but guest access is off on this controller, so guests are refused.",
    "encryption": "Encryption",
    "encryptionPreferred": "Preferred",
    "encryptionRequired": "Required",
    "encryptionOff": "Off",
    "encryptionRequiredHint": "Required refuses SMB 2 clients, which cannot encrypt.",
    "encryptionOffWarning": "File contents cross the network unencrypted.",
    "smbOff": "SMB is off on this controller. Shares are saved, but clients cannot connect until Smb.Enabled is on.",
    "openSettings": "Open SMB settings",
    "saved": "Saved SMB share {{name}}.",
    "created": "Created SMB share {{name}}.",
    "deleteTitle": "Delete SMB share {{name}}?",
    "deleteText": "Connected clients are disconnected from it. The files are not deleted.",
    "deleted": "Deleted SMB share {{name}}.",
    "empty": "No SMB shares yet. Add one to let Windows, macOS, and Linux connect to a container.",
    "noMatches": "No shares match these filters.",
    "count_one": "{{count}} share",
    "count_other": "{{count}} shares"
  },
  "smbAccounts": {
    "title": "SMB accounts",
    "subtitle": "User names and passwords for SMB on this controller.",
    "explain": "Accounts let Windows, macOS, and Linux connect with a user name and password. They protect against people on an allowed network who do not know the password, not against someone who can read this controller's traffic or settings.",
    "add": "Add account",
    "addTitle": "Add SMB account",
    "editTitle": "Edit SMB account {{name}}",
    "setPassword": "Set password",
    "setPasswordTitle": "Set password for {{name}}",
    "name": "Name",
    "nameRules": "Letters, digits, ., _, -; up to 32.",
    "nameTaken": "An account named {{name}} already exists.",
    "uid": "User ID",
    "gid": "Group ID",
    "groups": "Groups",
    "groupsHint": "More group IDs, separated by commas.",
    "password": "Password",
    "confirm": "Confirm",
    "passwordHint": "At least {{min}} characters.",
    "passwordTooShort": "Use at least {{min}} characters.",
    "passwordMismatch": "The two passwords are not the same.",
    "generate": "Generate a password",
    "generatedOnce": "Copy it now. It is not shown again.",
    "passwordSet": "Set {{when}}",
    "passwordSetUnknown": "Set",
    "passwordNotSet": "Not set",
    "source": "Source",
    "sourceDashboard": "Dashboard",
    "sourceSettings": "Settings",
    "settingsAccount": "Defined in pepperx.json and the environment. Change it there and restart.",
    "created": "Added SMB account {{name}}.",
    "saved": "Saved SMB account {{name}}.",
    "passwordSaved": "Set the password for {{name}}.",
    "deleteTitle": "Delete SMB account {{name}}?",
    "deleteText": "Sessions signed in as {{name}} end now.",
    "deleted": "Deleted SMB account {{name}}.",
    "empty": "No accounts yet. Windows needs an account to connect; guest access is refused by Windows by default.",
    "memoryNote": "This controller runs in Memory mode. Exports, shares, and accounts made here are lost when it restarts. Accounts in pepperx.json are kept."
  },
  "keyRenames": {
    "title": "Renamed keys",
    "subtitle": "The 0.7.0 upgrade renamed these keys so every key is also a valid file path.",
    "explain": "Clients that use the old keys get 404 until they use the new ones.",
    "download": "Download CSV",
    "container": "Container",
    "oldKey": "Old key",
    "newKey": "New key",
    "rule": "Rule",
    "renamed": "Renamed",
    "ruleEmptySegment": "Empty part",
    "ruleLeadingSlash": "Leading slash",
    "ruleDotSegment": "Dot part",
    "ruleNulByte": "NUL byte",
    "ruleLongComponent": "Part over 255 bytes",
    "ruleFileDirectoryClash": "File and folder clash",
    "ruleTargetTaken": "New name was taken",
    "copyOld": "Copy old key",
    "copyNew": "Copy new key",
    "empty": "No keys needed renaming. Every key was already a valid path.",
    "noMatches": "No renamed keys match these filters.",
    "homeLine_one": "The upgrade renamed {{count}} key in {{containers}} so it is a valid path.",
    "homeLine_other": "The upgrade renamed {{count}} keys in {{containers}} so they are valid paths.",
    "homeContainers_one": "{{count}} container",
    "homeContainers_other": "{{count}} containers",
    "review": "Review renamed keys",
    "dismiss": "Dismiss"
  },
  "clients": {
    "nfsTitle": "NFS",
    "smbTitle": "SMB",
    "export": "Export",
    "share": "Share",
    "client": "Client",
    "linux": "Linux",
    "macos": "macOS",
    "windows": "Windows",
    "version": "Version",
    "signInAs": "Sign in as",
    "guestOption": "Guest",
    "fstab": "Mount at boot, in /etc/fstab:",
    "explorerPath": "Or in Explorer:",
    "finder": "In Finder, choose Go > Connect to Server and enter:",
    "terminal": "In Terminal:",
    "credentialsFile": "Then create the credentials file (readable by root only):",
    "windowsPrompts": "Windows asks for {{name}}'s password.",
    "exportAllows": "This export allows {{networks}}.",
    "squashRootNote": "Root on the client acts as user {{uid}}.",
    "squashAllNote": "Every client user acts as user {{uid}}.",
    "readOnlyNote": "This export is read-only.",
    "lastClient": "Last client: {{address}}, {{when}}.",
    "noClientYet": "No client has connected yet.",
    "localhostWarning": "Replace {{host}} with an address clients can reach.",
    "nfsOff": "NFS is off on this controller.",
    "smbOff": "SMB is off on this controller.",
    "noExports": "No exports yet.",
    "noShares": "No shares yet.",
    "tlsNote": "Needs Linux 6.5 or later and the tlshd service (ktls-utils).",
    "v3LockNote": "File locks over NFSv3 need the lock service; if flock fails, see Troubleshooting.",
    "macosVersions": "macOS speaks NFSv4.0 and NFSv3. If NFSv4.0 is off on this controller, use vers=3.",
    "windowsNfs": "Windows' NFS client speaks NFSv3 only and is slow with many small files. SMB is the better choice on Windows.",
    "windowsNfsFeature": "Turn on Services for NFS > Client for NFS (Windows Pro and Enterprise), then:",
    "windowsPortNote": "Ports other than 445 need Windows 11 24H2 or Windows Server 2025 or later. Earlier Windows connects on port 445 alone.",
    "windowsGuest": "Windows 11 refuses guest access by default: it requires signing and blocks insecure guest logons. Use an account.",
    "windowsGuestPolicy": "Allowing guest access on Windows",
    "windowsGuestPolicyWarning": "These policies weaken every SMB connection the machine makes, not only this one.",
    "addAccount": "Add an account",
    "cifsUtils": "Install cifs-utils first.",
    "placeholderExport": "Commands use EXPORT in place of an export name because the exports could not be read.",
    "settingsDefaults": "Could not read the listener settings. Commands use the default ports.",
    "troubleshooting": "Troubleshooting",
    "clientSays": "Client says",
    "means": "Means",
    "do": "Do"
  },
  "fileSettings": {
    "nfsTitle": "NFS",
    "nfsSubtitle": "NFS listener for Linux and macOS clients.",
    "smbTitle": "SMB",
    "smbSubtitle": "SMB listener for Windows, macOS, and Linux clients.",
    "filesTitle": "Files",
    "filesSubtitle": "How file content is written, cached, and locked, for every protocol.",
    "enabled": "Enabled",
    "port": "Port",
    "mountPort": "MOUNT port (NFSv3)",
    "versions": "Versions",
    "tls": "TLS",
    "tlsCertificate": "Certificate file (PEM)",
    "tlsPrivateKey": "Private key file (PEM)",
    "tlsRequired": "Require TLS on every connection",
    "gracePeriod": "Grace period",
    "fileHandleSecret": "File handle secret",
    "fileHandleSecretSet": "Set",
    "fileHandleSecretHint": "Shared by every controller; change it only with every NFS client unmounted.",
    "proxyProtocol": "PROXY protocol",
    "trustedProxies": "Trusted proxies",
    "minDialect": "Lowest SMB version",
    "maxDialect": "Highest SMB version",
    "dialectNoEncryption": "No encryption. Signing only.",
    "allowGuest": "Allow guest access",
    "guestUid": "Guest user ID",
    "guestGid": "Guest group ID",
    "serverName": "Server name",
    "chunkSize": "Default chunk size for new containers",
    "inlineMax": "Store files up to this size in the database",
    "writeBackMax": "Write-back buffer",
    "writeBackAge": "Flush buffered writes after",
    "lockLease": "Lock lease",
    "recallTimeout": "Recall timeout",
    "delegations": "NFS delegations",
    "leases": "SMB oplocks and leases",
    "enforceModeBits": "Enforce permission bits",
    "enforceModeBitsOffHint": "Off: every client can read and write every file its export or share allows.",
    "compaction": "Compaction rate",
    "compactionOff": "0 turns compaction off.",
    "manifestCheckpoint": "Full manifest every",
    "behindWardenDanger": "NFS or SMB is on for this controller, which sits behind Warden. Clients could reach its data without Warden. Turn Nfs.Enabled and Smb.Enabled off."
  },
  "errors": {
    "InvalidKey": "That name or key cannot be a file path: {{message}}",
    "AlreadyExists": "Something with that name already exists here.",
    "NotADirectory": "Part of that path is a file, not a folder.",
    "IsADirectory": "That is a folder, not a file.",
    "NotEmpty": "That folder is not empty.",
    "RenameCycle": "A folder cannot be moved into itself.",
    "NameCaseConflict": "A name that differs only in case already exists, and this container ignores case.",
    "LockConflict": "A file client holds a lock on this file. Try again when it is closed.",
    "TooManyLinks": "This file already has the most names it can have.",
    "StaleObject": "That file or folder no longer exists.",
    "NotAFile": "That is a structured value or a link, which cannot be written as a file.",
    "ShareModeConflict": "A file client has this open and does not allow that. Try again when it is closed.",
    "WriteBufferFull": "The controller is busy writing to storage. Try again in a moment.",
    "ExportNotFound": "That export no longer exists.",
    "ShareNotFound": "That share no longer exists.",
    "AccountNotFound": "That account no longer exists."
  }
}
```

### Warden dashboard (`dashboard/warden/src/i18n/warden/en.json`)

```json
{
  "nav": {
    "fileProtocols": "File protocols",
    "kerberos": "Kerberos",
    "clientCertificates": "Client certificates",
    "connectS3": "S3",
    "connectNfs": "NFS",
    "connectSmb": "SMB"
  },
  "fileProtocols": {
    "title": "File protocols",
    "subtitle": "Choose whether people in tenant {{tenant}} can mount its containers over NFS and SMB, and how they prove who they are. Roles still decide what each person may do.",
    "readOnly": "You can see these settings but not change them.",
    "nfs": "NFS",
    "offerNfs": "Offer NFS",
    "mutualTls": "Mutual TLS",
    "mutualTlsHint": "Clients present a client certificate registered to a credential. Linux only.",
    "mutualTlsRequiredHint": "Required: every NFS connection must present one; a Kerberos ticket, if used too, names the user.",
    "off": "Off",
    "allowed": "Allowed",
    "required": "Required",
    "kerberos": "Kerberos",
    "kerberosOff": "Off",
    "kerberosKrb5": "krb5 and stronger",
    "kerberosKrb5i": "krb5i and stronger",
    "kerberosKrb5p": "krb5p only",
    "kerberosNeedsRealm": "Needs a realm on the Kerberos tab.",
    "kerberosNoRealm": "No Kerberos realm is registered yet, so Kerberos sign-in fails until you add one.",
    "openKerberos": "Open Kerberos",
    "nfsTlsOnlyWarning": "With only mutual TLS, macOS and Windows users cannot use NFS. They can use SMB.",
    "smb": "SMB",
    "offerSmb": "Offer SMB",
    "signInWith": "Sign in with",
    "ntlmAccessKey": "Access key and secret",
    "ntlmSmbPassword": "SMB password (set per user, separate from sign-in)",
    "smbKerberos": "Kerberos",
    "notOffered": "not offered by this Warden",
    "encryption": "Encryption",
    "encryptionRequiredHint": "Required: SMB 3 clients must encrypt; SMB 2 clients, which cannot, are refused.",
    "encryptionPreferredHint": "Preferred: SMB 3 clients encrypt; SMB 2 clients are signed but not encrypted.",
    "encryptionOffWarning": "SMB traffic, including file contents, crosses the network unencrypted.",
    "signing": "Signing",
    "signingAlways": "Always required. Warden does not offer unsigned SMB.",
    "noMethod": "Choose at least one way to sign in, or turn {{protocol}} off.",
    "turnOffTitle": "Turn off {{protocol}} for {{tenant}}?",
    "turnOffText": "Clients that have containers mounted get errors on their next operation.",
    "turnOff": "Turn off",
    "lastChanged": "Last changed {{when}} by {{who}}. Every change is audited.",
    "neverChanged": "Not changed yet. Both protocols are off for new tenants.",
    "saved": "Saved file protocol settings for {{tenant}}.",
    "capRemoved": "A system administrator no longer allows {{method}}, so it is off for this tenant."
  },
  "kerberos": {
    "title": "Kerberos realms",
    "subtitle": "Warden accepts Kerberos tickets only for realms registered here, and only for this tenant's containers.",
    "add": "Add realm",
    "addTitle": "Add Kerberos realm",
    "editTitle": "Edit Kerberos realm {{realm}}",
    "realm": "Realm",
    "realmHint": "Upper case, as in krb5.conf.",
    "realmInvalid": "Write the realm in upper case letters, digits, dots, and hyphens, such as CORP.EXAMPLE.",
    "realmTaken": "{{realm}} is already registered, by this or another tenant. A realm belongs to one tenant.",
    "kdcs": "KDCs",
    "kdcsHint": "One per line; port 88 if omitted.",
    "kdcInvalid": "{{value}} is not a host name or host:port.",
    "mapping": "Mapping principals to users",
    "mapByEmail": "By e-mail: {{principal}} is the user whose e-mail is {{local}}@",
    "mapExact": "Exactly: the principal, lower-cased, is the user's e-mail",
    "mapExplicitOnly": "Only the explicit mappings below",
    "explicitWins": "Explicit mappings always win over the rule.",
    "explicit": "Explicit mappings",
    "principal": "Principal",
    "user": "User",
    "addMapping": "Add mapping",
    "mappingOtherRealm": "{{principal}} is not in {{realm}}.",
    "keytab": "Keytab",
    "uploadKeytab": "Upload keytab",
    "uploadKeytabTitle": "Upload the keytab for {{realm}}",
    "keytabHint": "At most {{size}}. Warden stores it encrypted and never shows the keys.",
    "keytabUploaded": "uploaded {{when}}",
    "keytabMissing": "No keytab",
    "keytabMissingWarning": "This realm has no keytab, so its tickets are refused.",
    "keytabInvalid": "That file is not a keytab.",
    "keytabTooLarge": "That keytab is {{size}}; the limit is {{max}}.",
    "keytabNoUsableKeys": "That keytab has no nfs/ or cifs/ key for {{realm}}.",
    "kvno": "KVNO",
    "encryptionTypes": "Encryption",
    "usedFor": "Used for",
    "hostMissing": "No key for {{principal}}. Clients that connect to that host name are refused. Add it to the keytab and upload again.",
    "test": "Test a principal",
    "testTitle": "Test a principal in {{realm}}",
    "testButton": "Test",
    "testResult": "{{user}} ({{how}})",
    "testHowRule": "user, by e-mail rule",
    "testHowExplicit": "user, by explicit mapping",
    "testHowExact": "user, exact e-mail",
    "testOwnership": "Role {{roles}}; files owned by {{uid}}:{{gid}}",
    "testNoUser": "No user in {{tenant}} matches {{principal}}. Add an explicit mapping, or a user with the e-mail {{email}}.",
    "deleteTitle": "Delete Kerberos realm {{realm}}?",
    "deleteText": "Its keytab and mappings are deleted, and Kerberos clients of this realm are refused at once.",
    "empty": "No realms yet. Add your realm to accept Kerberos tickets.",
    "created": "Added Kerberos realm {{realm}}.",
    "saved": "Saved Kerberos realm {{realm}}."
  },
  "certificates": {
    "title": "Client certificates",
    "subtitle": "Certificates that NFS clients present to prove which credential they act as.",
    "forCredential": "Client certificates of {{credential}}",
    "register": "Register",
    "registerTitle": "Register a client certificate for {{credential}}",
    "name": "Name",
    "certificate": "Certificate",
    "chooseFile": "Choose file...",
    "orPaste": "or paste below",
    "publicOnly": "Public certificate only (PEM). Never paste the private key.",
    "privateKeyRefused": "This contains a private key. Keep the private key on the client; register only the certificate (the part between BEGIN CERTIFICATE and END CERTIFICATE).",
    "notPem": "This is not a PEM certificate. It should start with -----BEGIN CERTIFICATE-----.",
    "oneOnly": "Paste one certificate. For a chain, register the client's own certificate, the first one.",
    "expired": "This certificate expired on {{date}}.",
    "subject": "Subject",
    "thumbprint": "Thumbprint",
    "thumbprintSha256": "{{value}} (SHA-256)",
    "valid": "Valid",
    "validUntil": "until {{date}} ({{relative}})",
    "expires": "Expires",
    "expiresSoon": "Expires soon",
    "expiredBadge": "Expired",
    "lastUsed": "Last used",
    "never": "Never",
    "status": "Status",
    "active": "Active",
    "revoked": "Revoked",
    "revoke": "Revoke",
    "revokeTitle": "Revoke certificate {{name}}?",
    "revokeText": "NFS clients using it are disconnected now.",
    "registered": "Registered certificate {{name}}.",
    "revokedToast": "Revoked certificate {{name}}.",
    "takenByOther": "This certificate is already registered to credential {{credential}}. A certificate can belong to one credential.",
    "limitReached": "This credential already has {{max}} certificates. Revoke one first.",
    "noCertificateYet": "Do not have a certificate yet?",
    "empty": "No client certificates. Register one from a credential.",
    "credentialEmpty": "This credential has no certificates yet.",
    "manage": "Manage",
    "youHave_one": "You have {{count}} registered certificate.",
    "youHave_other": "You have {{count}} registered certificates."
  },
  "smbPassword": {
    "column": "SMB password",
    "set": "Set SMB password",
    "reset": "Reset SMB password",
    "clear": "Clear SMB password",
    "setFor": "Set SMB password for {{user}}",
    "setMine": "Set my SMB password",
    "generate": "Generate one for me (recommended)",
    "type": "Type one",
    "password": "Password",
    "confirm": "Confirm",
    "hint": "At least {{min}} characters.",
    "tooShort": "Use at least {{min}} characters.",
    "mismatch": "The two passwords are not the same.",
    "separate": "This is not {{user}}'s sign-in password, and changing one does not change the other. Existing SMB connections stay signed in until they reconnect.",
    "shownOnce": "Shown once. If it is lost, reset it.",
    "userName": "SMB user name",
    "isSet": "Set {{when}}",
    "notSet": "Not set",
    "saved": "Set the SMB password for {{user}}.",
    "clearTitle": "Clear the SMB password of {{user}}?",
    "clearText": "SMB sign-in with a password stops working for {{user}} at once.",
    "cleared": "Cleared the SMB password of {{user}}.",
    "notOffered": "This tenant does not offer SMB passwords."
  },
  "fileAccess": {
    "section": "File access",
    "nfs": "Offer over NFS as {{path}}",
    "smb": "Offer over SMB as {{path}}",
    "readOnly": "Read only for everyone (roles can still allow less, never more)",
    "tenantOff": "Both are off for the whole tenant when File protocols turns them off.",
    "saved": "Saved file access for {{container}}."
  },
  "connectFiles": {
    "nfsIntro": "NFS through Warden for tenant {{tenant}}. Files you create are owned by {{uid}}:{{gid}}.",
    "smbIntro": "Share {{path}}.",
    "smbEncryptionRequired": "Encryption is required; SMB 2 clients are refused.",
    "smbEncryptionPreferred": "SMB 3 clients encrypt; SMB 2 clients are signed but not encrypted.",
    "container": "Container",
    "methodMutualTls": "Mutual TLS (Linux, kernel 6.5 or later)",
    "stepKey": "Create a key and certificate on the client:",
    "stepRegister": "Register client.crt with your credential.",
    "stepTlshd": "Tell tlshd about it, in /etc/tlshd.conf:",
    "stepCa": "Save Warden's CA as /etc/pki/warden-ca.pem.",
    "downloadCa": "Download CA",
    "stepMount": "Mount:",
    "methodKerberos": "Kerberos (Linux and macOS), realm {{realm}}, {{flavor}} or stronger",
    "kerberosNeeds": "The client needs rpc.gssd (Linux) and {{realm}} in /etc/krb5.conf.",
    "noTlsOnMacWindows": "macOS and Windows cannot use mutual TLS for NFS. Use Kerberos, or SMB.",
    "noTlsOnMacWindowsOnlyTls": "macOS and Windows cannot use mutual TLS for NFS. Use SMB.",
    "methodAccessKey": "Access key and secret",
    "userName": "User name",
    "passwordIsSecret": "your secret key (shown once when the credential was made; rotate the credential if it is lost)",
    "rotate": "Rotate",
    "methodSmbPassword": "SMB password",
    "passwordIsSmb": "your SMB password.",
    "noSmbPassword": "You have none yet.",
    "methodSmbKerberos": "Kerberos, realm {{realm}}",
    "joinedWindows": "Windows joined to {{realm}}:",
    "chooseCredential": "Credential",
    "notOffered": "Tenant {{tenant}} does not offer {{protocol}}. Your tenant administrator can turn it on in Access > File protocols.",
    "methodUnusable": "{{method}} is allowed but cannot work yet: {{reason}}",
    "noRealmReason": "no Kerberos realm is registered",
    "loadFailed": "Could not read how to connect. Try again.",
    "methodsChosenByAdmin": "Your tenant administrator chooses which sign-in methods are offered."
  },
  "audit": {
    "protocolNfs": "NFS",
    "protocolSmb": "SMB",
    "denialTitle": "{{protocol}} {{operation}} denied",
    "needed": "Needed",
    "neededScope": "{{operation}} on {{resource}}",
    "why": "Why",
    "count": "Count",
    "countText": "{{count}} identical denials on this connection within 10 seconds",
    "viaCertificate": "via client certificate",
    "viaKerberos": "via Kerberos ({{principal}})",
    "viaAccessKey": "via access key",
    "viaSmbPassword": "via SMB password",
    "event": {
      "FileProtocolsChanged": "File protocols changed",
      "KerberosRealmCreated": "Kerberos realm added",
      "KerberosRealmUpdated": "Kerberos realm changed",
      "KerberosRealmDeleted": "Kerberos realm deleted",
      "KeytabUploaded": "Keytab uploaded",
      "PrincipalMapChanged": "Principal mapping changed",
      "ClientCertificateRegistered": "Client certificate registered",
      "ClientCertificateRevoked": "Client certificate revoked",
      "SmbPasswordSet": "SMB password set",
      "SmbPasswordCleared": "SMB password cleared",
      "ContainerFileAccessUpdated": "Container file access changed"
    }
  },
  "errors": {
    "FileProtocolMethodNotOffered": "This Warden does not offer that method. A system administrator can allow it in Settings.",
    "CertificateContainsPrivateKey": "The server refused the certificate because it contains a private key.",
    "CertificateAlreadyRegistered": "This certificate is already registered to another credential.",
    "CertificateLimitReached": "This credential has as many certificates as it may have.",
    "KerberosRealmTaken": "That realm is already registered.",
    "KeytabInvalid": "That file is not a keytab.",
    "SmbPasswordTooShort": "That SMB password is too short.",
    "UidTaken": "That user or group ID is already used in this tenant."
  }
}
```

## Six languages

The dashboards ship `en`, `de`, `es`, `fr`, `ja`, and `zh` (Simplified). Every key above is added to all six in the
same change, and the existing i18n tests (missing keys, placeholder parity, pseudo-locale) must pass.

**Never translate:** NFS, SMB, NFSv3, NFSv4.x, Kerberos, krb5, krb5i, krb5p, NTLMv2, TLS, RPC-with-TLS, PEM, CIDR,
keytab file names, KVNO, setting names (`Nfs.Enabled`), commands and their options, file paths, error strings printed by
clients (the "Client says" column quotes them as printed; the other two columns are translated), and UNC paths. Realm
names are shown as stored.

**Terms.** Use these, and keep them consistent with the words each operating system uses in that language.

| English | de | es | fr | ja | zh |
|---|---|---|---|---|---|
| File sharing | Dateifreigabe | Uso compartido de archivos | Partage de fichiers | ファイル共有 | 文件共享 |
| Export (NFS) | Export | Exportación | Export | エクスポート | 导出 |
| Share (SMB) | Freigabe | Recurso compartido | Partage | 共有 | 共享 |
| Mount | Einhängen | Montar | Monter | マウント | 挂载 |
| Folder | Ordner | Carpeta | Dossier | フォルダー | 文件夹 |
| File attributes | Dateiattribute | Atributos de archivo | Attributs de fichier | ファイル属性 | 文件属性 |
| Permissions | Berechtigungen | Permisos | Autorisations | アクセス許可 | 权限 |
| Owner, group, others | Besitzer, Gruppe, Andere | Propietario, grupo, otros | Propriétaire, groupe, autres | 所有者、グループ、その他 | 所有者、组、其他 |
| Client network | Clientnetz | Red de clientes | Réseau client | クライアントネットワーク | 客户端网络 |
| Guest | Gast | Invitado | Invité | ゲスト | 来宾 |
| Account | Konto | Cuenta | Compte | アカウント | 帐户 |
| Client certificate | Clientzertifikat | Certificado de cliente | Certificat client | クライアント証明書 | 客户端证书 |
| Realm | Realm (Bereich in help text once) | Dominio Kerberos (realm) | Royaume (realm) | レルム | 领域 |
| Principal | Principal | Entidad de seguridad | Principal | プリンシパル | 主体 |
| Signing, encryption | Signierung, Verschlüsselung | Firma, cifrado | Signature, chiffrement | 署名、暗号化 | 签名、加密 |
| Chunk size | Blockgröße | Tamaño de fragmento | Taille de bloc | チャンクサイズ | 块大小 |
| Name case | Groß-/Kleinschreibung | Mayúsculas y minúsculas | Casse des noms | 大文字と小文字の区別 | 名称大小写 |
| Renamed key | Umbenannter Schlüssel | Clave renombrada | Clé renommée | 名前変更されたキー | 已重命名的键 |
| Squash | Benutzerzuordnung | Asignación de usuarios | Mappage des utilisateurs | ユーザー マッピング | 用户映射 |

Notes per language:

- **de.** Compound words run long: "Clientzertifikat registrieren", "Groß-/Kleinschreibung beachten". Check the file
  browser's selection bar, the Files section labels, and the Connect client tabs at 390 px; labels wrap, they never
  ellipsize. Use "Sie" forms, as the existing catalog does.
- **es.** Use "carpeta" and "recurso compartido" as Windows does. "Montar" for NFS and Linux, "conectar" for Windows
  and macOS SMB, as in English. Placeholders keep their order freedom; do not concatenate sentence halves.
- **fr.** "Partage" for an SMB share and "export" (masculine) for NFS. A non-breaking space goes before `:`, `?`, and
  `!`; the formatters already do this for numbers, and copy must carry `\u00a0` itself.
- **ja.** No spaces between words; line breaks need `word-break: keep-all` off and `overflow-wrap: anywhere` on for
  paths and UNC names only, so a long path does not push a table wider than the screen. Counts take no plural form
  (`_other` only). Use katakana for protocol terms listed above and keep `NFS` and `SMB` half-width.
- **zh.** Simplified Chinese, as the existing catalog. No plural forms. "共享" is both "share" (noun) and "to share";
  the share title is "SMB 共享" and the verb in "Share over SMB" becomes "通过 SMB 共享".
- **Plural rules.** All six use i18next's `Intl.PluralRules`; ja and zh have only `other`; fr treats 0 and 1 as `one`.
  The count strings above are written so that `_one` reads right for French 0 ("0 export").
- **Bytes and IDs.** Sizes go through `formatters.bytes` (binary units, `KiB` and `MiB` in every language, as today). UIDs,
  GIDs, ports, and octal permission values are never grouped with thousands separators: use `formatters.plainNumber`
  (new, a `String(value)` wrapper documented as intentional), because `20,017` as a UID reads wrong in every language.
- **Text direction.** None of the six is right to left. Paths and commands are wrapped in `dir="ltr"` anyway, so an
  RTL language added later does not reverse `/mnt/shop`.

## Keyboard and accessibility

- The file browser table is a `table` with `scope="col"` headers. Folder rows are links (`<a>` to the folder's URL)
  inside the Name cell, so they open with Enter and can be opened in a new tab; file rows open details with Enter on the
  row's name button. Space toggles the row check box.
- The breadcrumb is a `nav` with `aria-label="Path"` and `aria-current="page"` on the last part.
- Inline rename moves focus into the input, selects the name without its extension, and returns focus to the row's name
  on Enter or Escape. The result is announced through the existing toast live region.
- Upload and delete progress panels are `role="status"` with `aria-live="polite"`, updating at most once a second, and
  their Stop and Cancel buttons are reachable by Tab from anywhere on the page through a skip link that appears while
  they are open ("Go to upload progress").
- Drag and drop always has a button alternative (Upload, Move). Dropping onto a folder row is announced ("Drop to upload
  into drafts").
- `PermissionBits` reads out its meaning through `title` and a visually hidden span; the editor's check boxes are a
  `fieldset` per row (Owner, Group, Others) with `legend`. The octal field and the grid update each other, and the
  change is not announced twice.
- Badges never carry meaning by color alone: (Read only), (TLS), (Any address), (Expired), (Settings) are words.
- Client tabs on Connect are a `tablist` with arrow-key navigation, like the existing snippet tabs. Each command block is
  a `pre` with a `CopyButton` labelled "Copy command" plus the client name ("Copy Linux mount command").
- Every dialog traps focus, returns it to the control that opened it, and has its title as `aria-labelledby`. Typed
  confirmation fields have the expected word in their label, not only in a placeholder.
- Spinners respect `prefers-reduced-motion`, as the existing components do.

## Narrow screens

- **Files tab at 390 px.** Columns Owner, Permissions, Group, and Type are hidden; Size and Modified move under the name
  as a second line in muted text. The breadcrumb collapses to "... / 2026" with the full path in a menu. Header actions
  collapse to **Upload** and an overflow menu (New folder, Show as objects).
- **Export and share lists.** Client networks show the first range and "+n". Tables scroll horizontally inside their
  frame, never the page.
- **Connect.** Commands wrap at spaces (`white-space: pre-wrap`) with a visible continuation indent, and the copy button
  copies the unwrapped command. Client tabs become a select below 480 px.
- **Dialogs.** Two-column field rows (Anonymous user and group, uid and gid) stack. The permissions grid stays a grid
  (it is only 3 by 3).
- **Warden File protocols.** The two cards stack; radio groups go vertical below 600 px.

## Grafana and alerts

FP14 builds `pepperx-files.json`. What a person must be able to read from it, with the words above:

| Row | Panels | Help text says |
|---|---|---|
| Overview | Operations per second by protocol (NFS, SMB) and operation; errors by status; active connections | "One mount is one connection. A spike in connections is usually a client retrying." |
| Write path | Write-back buffer bytes and oldest age, against the limit; flushes per second; write amplification | "Amplification above 1.2 for a long time means many small random writes; compaction brings reads back." |
| Content | Pieces per object (p50, p99); compaction bytes per second against `Files.CompactionMaxBytesPerSecond`; manifest records written | |
| Locks and caching | Lock conflicts; delegation and lease recalls and their duration; grace-period reclaims | "Recalls that take near `Files.RecallTimeoutSeconds` mean a client is slow to give a file back." |

Alert copy (summary, then description):

| Alert | Summary | Description |
|---|---|---|
| Write-back buffer near full | "File write buffer on {{instance}} is {{value}}% full" | "Writes from NFS and SMB clients will slow down until it drains. Check storage write latency on PepperX - Storage." |
| Lock table growing | "File locks keep growing on {{instance}}" | "Locks are not being released. A client may be stuck, or a node died and its locks wait for the lease to expire." |
| Grace-period storm | "Many NFS clients are reclaiming state" | "A controller restarted or failed over. Clients wait up to the grace period ({{grace}} s) before new opens succeed." |

## Data the pages need

Fields the pages use that DX.md defines; build against DX.md and recheck names before building.

| Page | Needs | DX.md section |
|---|---|---|
| Container create and detail | `ChunkBytes`, `NameCase`, `FileDefaults`, `KeyRenameCount` on the container | Containers |
| Files tab | `FileEntry` with `IncludeAttributes`, `EntryCount` on folders, `Kind`, `SymlinkTarget`, `ValueType` for structured values | Node filesystem API |
| Exports, shares, accounts | Their records, `Warnings` on save (listener off) | Exports, shares, and accounts |
| Connect | `Protocols` entries for NFS, MOUNT, SMB in `GET /v1.0/admin/settings`; `LastClientUtc` and `LastClientAddress` per export and share (**Proposed**: from analytics, on the export and share records) | Settings; Exports |
| Home | `TotalRecords` of the key-renames list | Key renames |
| Warden File protocols | `offered` caps in the answer, `lastChangedUtc`, `lastChangedBy` | Warden routes |
| Warden Connect | `GET .../file-protocols/connect`: host, ports, CA PEM, realms, the caller's uid, gid, SMB user name | Warden routes |
| Warden Audit | `protocol` Nfs and Smb, `operation`, `path`, `requiredScope`, `denialReason` on audit records | Warden audit |

## Changes to the plan

Each is to be folded into `archive/FILE_PROTOCOLS_PLAN.md` in FP20.4, striking out what it replaces.

1. **FP15.2** gains: the File sharing section with SMB accounts and Renamed keys; the Files section in container
   create and detail; the Home line for renamed keys; Settings cards. **FP15.3** gains: Access > File protocols,
   Kerberos, Client certificates; SMB password actions; Connect tabs; container File access; Audit changes; the
   behind-Warden danger banner.
2. **SMB encryption through Warden conflicts.** **Answered 2026-12-26: a tenant chooses, and the default is Preferred (FP29.1).** ~~F5 says encryption is required on SMB 3.0 and later, and FP10.1 repeats
   it; the method table says the tenant chooses off, preferred, or required. The design follows the table with Required
   as the default and the F5 wording for what Required means. The maintainer should say which holds; if F5 holds, the
   tenant setting goes and the page shows one line.~~
3. **Kerberos flavors.** "Off or allowed, each flavor separately, with a minimum flavor" is two controls for one
   choice. The design has one: a minimum flavor (Off, krb5, krb5i, krb5p).
4. **Node accounts.** F9's `Smb.Accounts` with secrets from the environment cannot be managed from a dashboard.
   **Proposed:** keep `Smb.Accounts` for compose and bootstrap, and add runtime accounts at `/v1.0/admin/smb/accounts`,
   like exports, stored as a password-equivalent NT hash. The page shows both, settings accounts read-only.
5. **Memory mode storage of exports, shares, and accounts.** The plan stores them in PostgreSQL, which a Memory node does
   not have. **Proposed:** in memory, lost on restart, with the banner above; seed lists in settings for compose.
6. **Tenant export and share views (FP15.3)** are undefined in the plan. **Proposed:** every tenant container is offered
   while the tenant offers the protocol, with a per-container File access setting (NFS, SMB, read-only).
7. **Journey 1 through Warden** cannot succeed on macOS and Windows with NFS and mutual TLS only. The plan should say
   that SMB is the path for those clients, as the Connect page does (U8).
8. **Recursive folder delete** (answered: FP28 has a batch call, and the dashboard uses it) was not in the plan (FP3.5 removes empty directories only). The dashboard walks (U12);
   a server-side recursive delete is a later item if FP22 finds the walk too slow.
9. **NFSv3 locking.** NLM needs a port and, for most clients, rpcbind (port 111); Windows' NFS client also needs rpcbind
   to find MOUNT. F13 lists MOUNT 20048 and "NLM for v3" with no port and no portmapper. DX.md proposes settings; the plan
   should decide whether PepperX answers rpcbind.
10. **Audit grouping** of identical denials is a view choice (**Proposed**); the plan's audit rows stay one per denial.
11. **FP22** must capture the exact client error strings in [Troubleshooting](#troubleshooting) on each operating system,
    and confirm Windows' `/TCPPORT` support and the 24H2 guest policy names (the plan already lists the latter as
    unverified).
