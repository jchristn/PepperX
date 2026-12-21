# Distributed storage: UX design

Work item ST25 of `archive/STORAGE_BACKEND_PLAN.md`. Build the dashboards, Grafana files, alerts, and operator-facing messages from
this file as written. Where it and the plan disagree, this file holds for what people see, and the last section lists the
plan text to change.

## Contents

- [How to read this file](#how-to-read-this-file)
- [Design decisions](#design-decisions)
- [Words](#words)
- [Journeys](#journeys)
- [Navigation and route inventory](#navigation-and-route-inventory)
- [What each deployment shape shows](#what-each-deployment-shape-shows)
- [Pages](#pages)
- [Dialogs](#dialogs)
- [Changes to existing pages](#changes-to-existing-pages)
- [Warden](#warden)
- [Offline conversion and startup messages](#offline-conversion-and-startup-messages)
- [States](#states)
- [Copy](#copy)
- [Six languages](#six-languages)
- [Keyboard and accessibility](#keyboard-and-accessibility)
- [Narrow screens](#narrow-screens)
- [Grafana dashboards](#grafana-dashboards)
- [Alerts](#alerts)
- [Data the pages need](#data-the-pages-need)
- [Changes to the plan](#changes-to-the-plan)

## How to read this file

"Node dashboard" is `dashboard/src`; "Warden dashboard" is `dashboard/warden/src`. Component names in code font exist today in
`dashboard/src/components` unless the text says "new". Wireframes show English copy and sample data; the JSON in
[Copy](#copy) is the authority for wording. Where a wireframe shows `[Word]` it is a button, `(Word)` is a `Badge`,
`<Word>` is a link, and `[...]` is the `ActionMenu` trigger.

Routes, fields, and enum values are those of `design/storage/DX.md`. Where a page needs something that file does not give, it is
listed in [Data the pages need](#data-the-pages-need). Dashboards use `DX.md` as it stood on 2026-12-19; check names against it again before building.

## Design decisions

| # | Decision | Why |
|---|---|---|
| U1 | **Cluster** answers "what is running": controllers and storage nodes, with every action on them. **Storage** answers "is my data safe": health, volumes, policies, jobs, rebalance. There is no separate Nodes page under Storage. | Two lists of the same storage nodes with the same actions would drift apart, and nobody could say which one to open. |
| U2 | There is no Migration page. | Conversion runs with every controller stopped, so there is no API for a page to call. The tool's own output does that job. |
| U3 | Four verdicts on data, always in this order of severity: Unavailable, At risk, Degraded, Healthy. | "Degraded" alone would cover both a routine reboot and data one disk away from loss. |
| U4 | A policy with 1 copy, fully written, is Healthy. It never raises a banner, a badge, or an alert. One muted sentence says what 1 copy means. | A single-node deployment is a supported shape, not a fault. |
| U5 | In Memory mode Storage stays in the sidebar, and its pages are read-only. | The menu is the same in every mode, and the pages show the one storage node, its volume, and its policy as they are. A note on each page says that nothing can be changed. |
| U6 | A job is one piece of work a person would recognize ("Repair after host-c2 went down"), with counts. Individual extents appear only as failures inside it. | One storage node can hold a million extents. A million rows is not a list. |
| U7 | Drain and retire dialogs say what will happen to the data. When the server refuses a drain because it could never finish, or a retire because it would lose data, the dialog stays open and says why in the reader's language. | With 3 copies on 3 hosts, draining one host has nowhere to put the third copy. Finding that out from a job that never ends is too late. |
| U8 | A storage node that is down and will not come back can be retired without draining it. | Otherwise a dead machine stays in the list forever, and so do deletes aimed at it. |
| U9 | Changing a policy asks in the same dialog whether stored data should follow, with the box ticked. | Raising 1 copy to 3 and leaving existing data at 1 copy is what nobody means. |
| U10 | A rebalance is always a dry run first. There is no "rebalance now". | Moves cost disk and network time; the person should see the size first. |
| U11 | The Warden Proxy page lists controllers only. Storage nodes are on Warden's Cluster page. | "Drain" means stopping traffic on one and moving data on the other. Side by side in one table they would be confused. |
| U12 | Tenant administrators choose a policy for new writes. Re-protecting stored data stays with system administrators. | It spends disk and network shared with every other tenant. |
| U13 | A storage node has one badge, its `State`. Repair and drain progress are a line under it. | "Repairing" as the state of a dead machine would read as good news about the machine. |
| U14 | Files that are not in the database are counted, explained, and deleted only by a person who typed a confirmation. | After a database restore they may be real data. |

## Words

Use these words in both dashboards, in Grafana, in the tool, and in the docs. The right-hand column lists words that must
not appear in the interface.

| Word | Meaning in the interface | Do not write |
|---|---|---|
| Controller | A `pepperx-server` process. It answers clients. | Node (on its own), API node |
| Storage node | A `pepperx-storage` process, or the one inside a controller. It holds data. | Node (on its own), pool |
| Volume | One disk or directory of a storage node. | Disk driver, mount |
| Protection policy | How many copies, or which erasure coding, and across what. | Durability template, storage class |
| Copy | One full replica of an extent. Used wherever the policy is replication. | Replica |
| Shard | One piece of an erasure-coded extent, or a file on a volume. Used in counts and details. | Fragment, chunk |
| Extent | One stored object version or snapshot. Pages that count extents explain the word in the card's help. | Blob |
| Integrity check | What the plan and the API call scrub. | Scrub |
| Re-protect | Rewrite stored data to match its policy. | Migrate, restripe |
| Drain (storage node) | Move all data off it. | Evacuate |
| Retire | Remove it from the cluster for good. | Delete, remove, decommission |

Every title, menu label read by a screen reader, and confirmation names the type: "Drain storage node host-c2", never
"Drain node". The short menu label "Drain" is allowed only inside a row whose table heading names the type.

People recognize host names, not IDs. A storage node is called by its `Hostname` everywhere, which is what `{{host}}` stands for in the copy; its ID is shown
below it with `CopyableId`. When two storage nodes share a `Hostname`, the address is added: "host-c2 (10.0.3.12:8010)".

## Journeys

Each journey lists what a person does, what the product does today, and what this design gives them. "Today" was read from the
code on the branch, not from a running storage backend, which does not exist yet.

### Journey 1: start a single node and see its storage node

| Step | Today | Design |
|---|---|---|
| Start `docker/compose.single.yaml`, open the dashboard, connect | `SetupWizard` opens because there are no containers. Its Durable text says writes go to disk and PostgreSQL. | Unchanged. The wizard asks nothing about storage nodes: the default is right. |
| Look at Home | A metric card "Nodes: 1 of 1 alive". | A card "Cluster": value "1 controller", note "Storage node in process". No banner, nothing under Needs attention. |
| Open Cluster | No such page. Nodes are a table at the bottom of Capacity, with "This is a single-node deployment." | Cluster has one controller row and one storage node row marked "In process". Drain and retire are off, with the reason. |
| Ask "is it safe?" | No answer in the product. | Storage > Overview says "All data is available" and, below it in muted text, what 1 copy means, including that backups on the same disk do not protect against losing it. |
| Wonder what comes next | `docs/HIGH_AVAILABILITY.md`. | "Add storage nodes" on Cluster opens the steps for this shape. It is a secondary button, not a suggestion banner. |

Finding: the Backups page says backups share extents with live objects. In a single node a backup is therefore no protection
against a lost disk, and nothing says so. The muted sentence on Storage > Overview says it.

### Journey 2: grow to scale-out and raise the policy

| Step | Today | Design |
|---|---|---|
| Read how to add storage nodes | Not possible. | Cluster > Add storage nodes. For an in-process shape the dialog starts with moving the existing storage node into its own container on the same volume (ST22.4), then starting more. |
| Start the controller again with `Seeds` | Settings has a restart flow (`RestartModal`). | Controller > Settings > Storage nodes shows both settings. Adding the first seed needs a restart, and the volume must be handed over while the controller is stopped, so the dialog says to stop it, not to restart it. |
| See the storage nodes arrive | Not possible. | Cluster lists them within one probe (5 seconds). Each shows "No data yet" until its first shard. |
| Notice that the policy still keeps 1 copy | Nothing would say so. | Storage > Overview shows one dismissible info banner: "You have 3 storage nodes, and the default policy still keeps 1 copy", with "Edit default policy". |
| Raise the policy | Not possible. | Storage > Policies > Edit: copies 1 to 3. The dialog shows "Survives the loss of any 2 hosts", the space needed, and the ticked box "Also re-protect data already stored". |
| Watch it finish | Not possible. | The dialog closes to Storage > Jobs with the re-protect job at the top: extents done, bytes, time left. Overview shows the same bar. It ends at "All data is available" with a success toast if the page is open. |

Finding: raising the policy in one step and re-protecting in another would leave people believing in protection they do not
have. The design makes it one step, and until the job ends the policy row says "1,204 extents still have the old layout".

### Journey 3: a storage node stops

| Time | Grafana | Dashboard |
|---|---|---|
| 0 s | | Reads fail over at once. Nothing is shown yet. |
| 15 s | | Cluster: the row turns to (Not answering), a warning. Home: one line under Needs attention. No banner: a quick restart should not look like an incident. |
| 60 s | | Cluster: (Down). Home and Storage > Overview: a banner with the number of extents that have fewer copies than they should, how many more losses they survive, and "Repair starts in 10 min if it does not come back." |
| Within 5 min | Alert "Storage node host-c2 is down". | |
| 11 min | | Still (Down), with "Repair: 38% done" below it. A repair job appears with progress. Overview shows the bar and the time left. |
| Data whole again | The alert stays until the machine is back or retired. Its text says whether data is at risk, so it is not mistaken for data loss. | Overview says "All data is available, but a storage node is not answering". Cluster still shows (Down). Home keeps one line: "host-c2 is still down. All its data has been copied elsewhere; you can retire it." |
| Machine returns | Alert resolves. | (Healthy). Its outdated shards are removed in the background and need no message. |

Three cases the plan's text hides:

- **Repair that cannot run.** Erasure coding 4+2 across 6 hosts, with one host down, has no sixth host to rebuild on. Repair
  waits forever. The design shows this as a separate state, "Repair is waiting", with the policy, the number of hosts needed, and
  the number available. A bar stuck at 0% would say nothing.
- **Most storage nodes down.** Automatic repair pauses while more than half are down, since the cause is probably the network. The verdict block says
  that it is paused and why, or people will look for a fault in repair.
- **Single node.** When the in-process storage node stops, so does the controller. The dashboard can only say "The controller is
  not responding". The alert "PepperX metrics stopped" covers it, since no alert based on a live metric can.

### Journey 4: drain, retire, add capacity, rebalance

| Step | Design |
|---|---|
| Decide to replace host-b1 | Cluster > row menu > Drain. |
| Find out whether it can work | The dialog shows the bytes to move and the free space elsewhere, and warns when they do not fit. If a policy could not be met without this storage node, the server refuses and the dialog says which policy, how many hosts it needs, and how to go on. |
| Watch | The row shows (Draining) with "152 GiB left to move". The storage node page shows the same with the time left. Cancel drain is in the same menu. |
| Retire | When it is (Drained), the row menu's Retire comes on. The dialog says it holds no data and that the process can be stopped afterwards. |
| Add a machine | Cluster > Add storage nodes. It arrives empty; placement already prefers it for new writes. |
| Balance | Storage > Rebalance > New dry run. The plan page shows the emptiest and fullest volume now and afterwards, the bytes to move, and every move. Nothing has moved. |
| Run | Execute, with a confirmation. Pause and Resume are buttons on the plan page. Cancel keeps what has moved. |
| Failures | "3 moves failed" with the reason per move and Retry failed moves. Data of a failed move is where it was, and the page says so. |

Finding: if the dry run is a day old, its moves may no longer make sense. Moves that no longer apply are skipped. From one hour on, the
page says how old the plan is and offers a new one beside Execute.

### Journey 5: choose a policy for a container

As a node operator: Data > Containers > New container has a Protection section with one select, set to "Cluster default". The line under
it states what the choice survives and what it costs in space. In an existing container, View > Edit has the same select, plus the box
to re-protect stored data. Choosing a policy the cluster cannot satisfy is possible to see and impossible to save: the option is
disabled and reads "Needs 6 hosts; 3 available".

As a Warden tenant administrator: the same select, filled with only the policies published to the tenant. If none is published, the
section is one sentence, not an empty select. There is no re-protect box; a hint says who can do it. Nothing on the page names a storage
node, a host, or how many there are: an unsatisfiable policy says "Not available right now" to a tenant, without numbers.

### Journey 6: convert a legacy Disk deployment

| Step | Design |
|---|---|
| Upgrade without reading the notes | The new controller exits with a message that names the command and says that nothing was changed (text in `DX.md`, "Errors that stop a controller at startup"). In the dashboard this is only "The controller is not responding", so the container log is where it is read: the message is the last thing written. |
| Run the tool | It prints a plan first: extents, bytes, space needed, target, policy. It asks for "yes" on a terminal and needs `--yes` otherwise. |
| Wait | One line of progress every 5 seconds on a terminal, every 60 seconds when output is not a terminal. |
| Lose the terminal | Run the same command again. The first line says how much was already done. |
| Damaged source files | The tool finishes the rest, lists them in a file, and exits with code 2. The controller will not start until each is fixed or given up with `--skip-damaged`, whose text says those objects are lost. |
| Start the controllers | Home and Cluster look like journey 1 or 2. |
| Delete the old files | Days later, the same tool with `--delete-old-files`. It says that going back to the previous version will no longer be possible. |

### Journey 7: find the storage node that made writes slow

1. The alert "Slow disk on host-b2", or a person, opens **PepperX - Storage**. The row "Write path" shows p99 by stage. `shard_write`
   has grown; `plan` and `commit` have not. The database is not the cause.
2. The panel's link opens **PepperX - Storage nodes**. "Slowest storage nodes, write p99" has one line above the others. The table next to it
   gives the host, and fsync p99 per volume says whether it is the disk (fsync high) or the network (fsync normal, request time high).
3. The exemplar dots on "Write p99" open a trace in Tempo. The controller's `storage.write` span has one `storage.shard_write` child per
   copy, each with `pepperx.storage_node.id`, and below each the storage node's own spans `shard.receive` and `shard.fsync`.
4. "Logs for this span" shows the log lines of both processes, separated by role.

Finding: with 3 copies and write quorum 2, one slow storage node often does not slow a write, because the write returns after two. Panel
help says so; otherwise a slow node with fast writes looks like a broken graph.

## Navigation and route inventory

### Node dashboard navigation

The System group of `Sidebar.jsx` becomes Cluster, Storage, Controller, in that order. Cluster uses `NodeIcon`. Storage uses `CapacityIcon`, which
no sidebar entry uses today. Controller is the entry that was called Node. It keeps its routes (`/node/*`) and its tabs (Capacity, Connect, Settings), and takes `SettingsIcon`.

`SECTIONS.storage` is added to `utils/navigation.js` with five tabs. `LEGACY_PATHS` is derived from every tab ID, which would create
`/overview`, `/volumes`, `/policies`, `/jobs`, and `/rebalance` as top-level redirects to pages that never lived there. Give the new section
`legacy: false` and filter on it.

In Memory mode `Sidebar` shows the same entries. The Storage pages are read-only there, with the note in [States](#states).

### Node dashboard routes

Backend routes without a version are below `/v1.0/admin/storage`. The node dashboard has no sign-in, so every page is for whoever can reach it.
Roles are in Warden's table below.

| Route | User job | Backend resources | Table and filter needs | Actions and modals | Empty and error states |
|---|---|---|---|---|---|
| `/cluster` | See what is running and what is not | `GET /v1.0/admin/cluster?role=Controller`, `GET /nodes`, `GET /health` | Two tables: Controllers; Storage nodes. Server paging on both. Storage nodes filter: state, zone, host name prefix | Add storage nodes; per storage node: View, Drain, Cancel drain, Return to service, Retire, View JSON; per controller: View JSON | Never empty: at least one of each. Error: `ErrorBanner` with retry |
| `/cluster/storage-nodes/:id` | Judge one storage node and act on it | `GET /nodes/{id}`, `GET /volumes?storageNodeId=`, `GET /jobs?storageNodeId=` | Volumes; Recent jobs (10, link to all) | Same as the row menu, as page actions; per volume: Drain, Cancel drain, Return to service, Retire | Unknown ID: `EmptyState` with a link to Cluster |
| `/storage/overview` | "Is my data safe, and when will it be?" | `GET /health`, `GET /nodes`, `GET /orphans`, `GET /policies?isDefault=true`, `GET /jobs?state=Running` | None | Review files without a record; otherwise links | Each card degrades alone |
| `/storage/volumes` | Find full or failing disks | `GET /volumes` | Filter: state, health, storage node, fill at least; order by fill | Drain, Cancel drain, Return to service, Retire, View JSON | Filtered to nothing: "No volumes match" |
| `/storage/policies` | Define protection | `/policies` | Filter: text | New policy, Edit, Make default, Delete, View JSON | Never empty (`pol_default`) |
| `/storage/jobs` | Follow work, fix failures | `GET /jobs`, `GET /jobs/{id}`, `GET /jobs?parentJobId=&state=Failed`, `POST /jobs/{id}/retry`, `/cancel` | Filter: kind, state, storage node | View (dialog), Retry, Cancel, View JSON | "Nothing is running and nothing has run yet" |
| `/storage/rebalance` | Even out fill | `/rebalance/plans` | Filter: state | New dry run; row opens the plan | "No plans yet" |
| `/storage/rebalance/:id` | Review and run one plan | `GET /rebalance/plans/{id}`, `.../moves` | Moves; filter: state | Execute, Pause, Resume, Cancel, Retry failed moves, New dry run | Unknown ID: `EmptyState` with a link back |

Filters live in the query string (`?state=Down&zone=c`) with `useSearchParams`, as `UploadsView.jsx` does, so links from Home, alerts, and other
pages can open a filtered list.

Links that other surfaces rely on, which must not change: `/cluster`, `/cluster/storage-nodes/:id`, `/storage/overview`, `/storage/volumes?minFill=85`,
`/storage/jobs?state=Failed`.

### Warden dashboard routes

Add to `dashboard/warden/ROUTES.md`, under "Navigation" and the System table. `GLOBAL_ADMIN` forevery one.

| Route under `/dashboard/` | Entry | User job | Primary roles | Backend | Notes |
|---|---|---|---|---|---|
| `cluster` | Cluster | As above | System administrator | Data plane, forwarded admin routes | Copied `ClusterView`, wrapped by `nodePage`, under `NodeScopeNote` |
| `cluster/storage-nodes/:id` | Cluster | As above | System administrator | Same | Copied `StorageNodeView` |
| `storage/overview`, `storage/volumes`, `storage/jobs`, `storage/rebalance`, `storage/rebalance/:id` | Storage | As above | System administrator | Same | Copied views |
| `storage/policies` | Storage | Define policies and publish them to tenants | System administrator | Data plane, plus the management API for publishing | Copied `PoliciesView` with one extra column and one extra row action |
| `data/containers` | Data | Choose a published policy | Tenant administrator, or any role that may update the container | Management API for the list; data plane for the assignment | Existing route |
| `system/proxy` | System | Route traffic to controllers | System administrator | Management API | Existing route; text changes only |

`navigation.js`: the `system` group becomes Cluster, Storage, Controller, System, API Explorer. New tabs use `legacy: null`. `App.jsx` needs `/cluster/*` and
`/storage/*` redirects to `/dashboard/...` beside the existing `/node/*` one, because the copied views link with absolute paths.

## What each deployment shape shows

| Surface | Memory | Durable, single node | Durable, scale-out |
|---|---|---|---|
| Sidebar | Cluster, Storage, Controller. The Storage pages are read-only. | Cluster, Storage, Controller | Cluster, Storage, Controller |
| Home metric "Cluster" | "1 controller", "Storage node in process" | Same | "3 controllers", "6 of 6 storage nodes healthy" |
| Cluster: storage node row | Backend Memory, used against `MemoryMaxBytes`, no domain, no actions but View and View JSON | Backend Disk, marked In process, Drain and Retire off with the reason | Everything |
| Add storage nodes | Hidden. Memory mode cannot have them. | Shown, with the steps to leave the in-process shape | Shown |
| Storage > Overview | Read-only, with the note that Memory mode keeps one copy in memory | Verdict, capacity, integrity check, files, the 1 copy sentence. No topology map: one tile is not a map. | Everything |
| Storage > Policies | Read-only: no New policy, no Edit | Works, but only 1 copy can be saved, since more need more hosts. The form says so. | Works |
| Storage > Jobs | Read-only, and empty | Integrity checks and file cleanup appear here | Works |
| Storage > Rebalance | Read-only: no New dry run | "Nothing to balance" when there is one volume; works when there are several | Works |
| Container policy field | Hidden | Hidden while the only satisfiable policy is the default; the detail row reads "Cluster default (1 copy)" | Shown |
| Alerts | None can fire except "PepperX metrics stopped" | Volume full, slow fsync, file check failing, data unavailable, metrics stopped | All |

Do not guess the shape from row counts. Memory is the existing `mode`. Single node means that a storage node has `IsInProcess: true`. Anything else is scale-out, including one
separate storage node with one controller. Put this in one helper, `utils/storageShape.js`.

## Pages

Every page uses `PageHeader`, then `.metric-grid` with `Metric`, then `Card`s. Timestamps use `relative` with the full date as `title`. Numbers, bytes, and
durations go through `i18n/formatters.js`; a missing value is `MISSING_VALUE`.

`AutoRefresh` sits in the page header with a default of 15 seconds on Cluster and every Storage page. While a drain, a running job, or an executing plan is
on the page, it polls every 5 seconds and shows `storage.polling`, as Warden's Proxy page does. Polling stops while a dialog is open.

### Cluster (`/cluster`)

New view `ClusterView.jsx`. Scale-out, one storage node down:

```
Cluster                                             [Auto-refresh: 15s v] [Refresh]
The controllers that answer clients and the storage nodes that hold data.
+------------------+ +------------------+ +--------------------+ +------------------+
| Controllers      | | Storage nodes    | | Data               | | Used             |
| 3 of 3 alive     | | 5 of 6 healthy   | | Degraded           | | 1.8 TiB          |
|                  | | 1 down           | | 14,210 extents     | | 42% of 4.3 TiB   |
+------------------+ +------------------+ +--------------------+ +------------------+

+-- Controllers ----------------------------------------------------------------(i)-+
| Showing 1-3 of 3 records                                                          |
| Controller       Status    Version  Protocols          Background jobs  Heartbeat |
| ctl-1            (Alive)   0.5.0    REST, RESP, S3     On               2 s ago  [...]|
|  nod_mx3...(copy)                                                                 |
| ctl-2            (Alive)   0.5.0    REST, RESP, S3     On               1 s ago  [...]|
| ctl-3            (Alive)   0.5.0    REST, RESP, S3     Off              4 s ago  [...]|
+-----------------------------------------------------------------------------------+

+-- Storage nodes ----------------------------------------[Add storage nodes]---(i)-+
| State [All v]   Zone [All v]   Search [____________]            [Clear] [Apply]   |
| Showing 1-6 of 6 records                                                          |
| Storage node     State                Zone  Rack  Used           Errors  Last seen|
| <host-a1>        (Healthy)            a     r1    [#####---] 61% 0       1 s ago  [...]|
|  stn_mx4...(copy)  10.0.1.11:8010                                                 |
| <host-b1>        (Draining)           b     r1    [###-----] 38% 0       3 s ago  [...]|
|                  152 GiB left to move                                             |
| <host-c2>        (Down)               c     r1    [####----] 44% 12      4 min ago[...]|
|                  Repair starts in 6 min                                           |
+-----------------------------------------------------------------------------------+
```

- Both tables are `DataTable` in `TableFrame`, each with its own `storageKey` (`cluster.controllers`, `cluster.storageNodes`) and server paging.
- The storage node name is a `Link` to its page. That is the keyboard path: `DataTable` rows react to the mouse only.
- The second line of a cell uses `.cell-stack` and `.cell-secondary`. Under the badge stands the reason, when there is one: time until repair (only when one storage node is down, since `Repair.StartsUtc` is the cluster's), repair progress, bytes left to move.
- Fill is a `.usage-bar` with the percentage as text beside it. From 85% it takes the warning tone, from 95% danger, and the text adds "nearly full" for screen readers.
- A controller's row reads (Not responding) when its heartbeat is late, from the existing `capacity.dead`.
- `LastErrorCode` `ProtocolMismatch` shows (Version mismatch) next to the version, and `NotAuthorized` shows (Cluster key refused). Each adds a `banner-warning` above the table naming the hosts. `ClusterKeyMatch: "Previous"` shows a neutral (Old cluster key) with a hint, since key rotation passes through it.
- "Data" is a link to `/storage/overview`.

Single node:

```
+------------------+ +------------------+ +--------------------+ +------------------+
| Controllers      | | Storage nodes    | | Data               | | Used             |
| 1 of 1 alive     | | 1 of 1 healthy   | | Healthy            | | 12 GiB           |
|                  | | In process       | |                    | | 9% of 128 GiB    |
+------------------+ +------------------+ +--------------------+ +------------------+
...
| pepperx          (Healthy) (In process)     [#-------]  9%  0       1 s ago  [...]|
|  stn_mx4...(copy)                                                                 |
```

Zone and Rack columns are left out when every storage node has the value `default`, which is what `DX.md` fills in when nobody set one. The address is left out for an in-process storage node. The storage node filters are hidden
while there are fewer than 10 storage nodes and no filter is set. In Memory mode the Data card is replaced by "Memory", with used against the limit, and the Add storage nodes button is
not rendered.

Row menu of a storage node. Items that do not apply are `disabled` with a `title`, never hidden, except where noted:

| `State` | View | Drain | Cancel drain | Return to service | Retire | View JSON |
|---|---|---|---|---|---|---|
| `Healthy`, `Suspect` | On | On | Hidden | Hidden | Off: drain it first | On |
| `Draining` | On | Hidden | On | Hidden | Off: wait until the drain ends | On |
| `Drained` | On | Hidden | Hidden | On | On | On |
| `Down` | On | Off: it is down | On when `DrainJobId` is set, otherwise hidden | Hidden | On | On |
| `Retired` | On | Hidden | Hidden | Hidden | Hidden | On |
| In process, or the only one | On | Off: only storage node | Hidden | Hidden | Off: only storage node | On |

Retired storage nodes are left out of the list unless the state filter asks for them.

### Storage node (`/cluster/storage-nodes/:id`)

New view `StorageNodeView.jsx`. Breadcrumb: Cluster / host-b1.

```
Cluster / host-b1
host-b1  (Draining)                       [Cancel drain] [Open in Grafana] [Refresh]
stn_mx4c9...(copy)   10.0.2.11:8010

+-- Drain ------------------------------------------------------------------------+
| [##########------------------]  38%                                             |
| 93 GiB of 245 GiB moved. 152 GiB left. About 25 min left.      <View the job>   |
+---------------------------------------------------------------------------------+

+-- Details ---------------------------+  +-- Capacity ---------------------------+
| Zone / rack / host   b / r1 / host-b1|  | [####------] 38%                      |
| Backend              Disk            |  | Used       152 GiB                    |
| Version              0.5.0           |  | Free       248 GiB                    |
| Protocol version     1.0             |  | Reserved   10 GiB                     |
| Last seen            3 s ago         |  | Shards     211,904                    |
| Added                3 weeks ago     |  |                                       |
+--------------------------------------+  +---------------------------------------+

+-- Volumes --------------------------------------------------------------------(i)-+
| Volume       Health and state     Used             Errors  Last integrity check   |
| /data/1      (Healthy) (Draining) [####----] 41%   0       2 days ago        [...]|
|  vol_mx...(copy)                                                                  |
| /data/2      (Healthy) (Draining) [###-----] 35%   3       2 days ago        [...]|
+-----------------------------------------------------------------------------------+

+-- Recent jobs ------------------------------------------------------<All jobs>----+
| Drain host-b1      (Running)   38%    started 12 min ago                          |
| Integrity check    (Completed) 100%   2 days ago                                  |
+-----------------------------------------------------------------------------------+
```

The Drain card appears only while Draining, or when Drained ("Every shard has been moved. You can retire this storage node."). For Down, the card in its place is titled
"Repair" and says when repair starts, how far it is, or why it waits. `LastError` is shown under Details as Last error, in `.mono`, untranslated, when it is set. "Open in Grafana" goes to `/d/pepperx-storage-nodes?var-instance={id}` on the
same host and port as `ObservabilitySection`, where the ID is the storage node's, or its controller's when it is in process; move `observabilityHost` into `utils/` so both use it.

### Storage overview (`/storage/overview`)

New view `StorageOverviewView.jsx`. Repair running:

```
Storage
Whether your data is safe, and what PepperX is doing about it.

+--------------------------------------------------------------------------------+
| (!) Some data has fewer copies than its policy asks                            |
|     14,210 extents (212 GiB) are degraded. All of them can be read.            |
|     host-c2 is down.                                        <View storage node>|
|     [##########------------------]  38%   About 7 min left     <View repair>   |
+--------------------------------------------------------------------------------+

+------------------+ +------------------+ +------------------+ +------------------+
| Degraded         | | At risk          | | Unavailable      | | Space left       |
| 14,210 extents   | | 0 extents        | | 0 extents        | | 820 GiB          |
| 212 GiB          | |                  | |                  | | of new data, with|
|                  | |                  | |                  | | the default policy|
+------------------+ +------------------+ +------------------+ +------------------+

+-- Where data lives -----------------------------------------------------------(i)-+
| Zone a                    Zone b                    Zone c                        |
| +-----------------------+ +-----------------------+ +-----------------------+     |
| | <host-a1>  (Healthy)  | | <host-b1>  (Draining) | | <host-c1>  (Healthy)  |     |
| | [#####---] 61%        | | [###-----] 38%        | | [#####---] 60%        |     |
| +-----------------------+ +-----------------------+ +-----------------------+     |
| | <host-a2>  (Healthy)  | | <host-b2>  (Healthy)  | | <host-c2>  (Down)     |     |
| | [#####---] 59%        | | [####----] 57%        | | [####----] 44%        |     |
| +-----------------------+ +-----------------------+ +-----------------------+     |
+-----------------------------------------------------------------------------------+

+-- Integrity check ------------------+  +-- Files ----------------------------------+
| Oldest check of a volume  3 d ago   |  | Deletes waiting for a storage node   1,120|
| This round        62% of 1.8 TiB    |  | Files without a record      214 files,    |
| Damaged shards    0                 |  |                             1.1 GiB <Review>|
+-------------------------------------+  +-------------------------------------------+
```

The first block is `.banner` in the tone of the verdict, with `role="status"` for Degraded and `role="alert"` for At risk and Unavailable. The verdict comes from the API's
`Status` and is never computed in the dashboard, so the MCP tool `pepperx_storage_health`, the SDKs, and both dashboards always agree:

| Verdict | Condition | Tone | Home |
|---|---|---|---|
| `Unavailable` | Any extent that cannot be read now | danger | Banner |
| `AtRisk` | Otherwise, any extent with fewer shards than its policy asks that cannot lose one more | danger | Banner |
| `Degraded`, `Extents.Degraded` above 0 | Otherwise, any extent with fewer shards than its policy asks | warning | Banner when a storage node is down; otherwise a line under Needs attention |
| `Degraded`, `Extents.Degraded` is 0 | All extents are whole, but a storage node is suspect or down, or a volume has failed | warning | A line under Needs attention |
| `Healthy` | None of these | success | Nothing |

An extent fully written to a 1 copy policy meets none of the first three, so it is Healthy. When `Extents.SingleCopy` is above 0 and the default policy keeps more, the block ends with the muted line `verdictText.singleCopy`. The server's `Summary` is English and is not shown; it is for logs and agents.
The fourth row gets its own title, `verdict.DegradedNodes`, or `verdict.DegradedVolumes` when no storage node is suspect or down.

Below the verdict, one line about repair. The first that holds:

1. Every healthy controller has `RunBackgroundJobs: false` and extents are waiting: `repair.noWorkers`.
2. `Repair.PausedReason` is set: `repair.paused`. The reason itself is English and is not shown; there is only one.
3. `Repair.StartsUtc` is in the future: `repair.starts`.
4. `Repair.BlockedReason` is set: `repair.blocked`, then the reason with the policy and the numbers.
5. `Repair.ActiveJobs` is above 0: `repair.running`, with the bar and the time from `EstimatedCompletionUtc`.
6. Otherwise nothing.

Healthy single node:

```
+--------------------------------------------------------------------------------+
| (v) All data is available                                                      |
|     The default policy keeps 1 copy, so losing this disk would lose the data.  |
|     PepperX backups are on the same disk. To survive its loss, keep a copy of  |
|     the volume and of the database elsewhere, or add storage nodes.            |
+--------------------------------------------------------------------------------+
```

The second paragraph is `.muted`. "Where data lives" is left out with one storage node. With every zone `default`, hosts are shown in one unlabeled group. Racks, unless all `default`, are a small
heading inside the zone. The map shows 60 storage nodes at most, worst state first, with "Show all on the Cluster page" below.

When the shape is `ScaleOut`, at least 2 hosts are healthy, and the default policy keeps 1 copy, a `banner-info` below the verdict suggests raising it. It has a Dismiss
button and remembers the choice in `localStorage` under `pepperx.storage.raisePolicyDismissed`.

### Volumes (`/storage/volumes`)

New view `VolumesView.jsx`.

```
Volumes
Every disk that holds data, across all storage nodes.
| State [All v]  Storage node [All v]  Fill at least [ 85 ]%      [Clear] [Apply]   |
| Volume          Storage node   Health     Used              Free     Errors  Integrity check |
| /data/2         <host-b1>      (Healthy)  [########] 91%    9 GiB    3       2 days ago [...]|
|  vol_mx...(copy)                                                                  |
```

Default order is fullest first. A volume that PepperX drained itself after too many errors shows (Draining) with the second line "Too many errors. Replace
this disk." The row menu follows the storage node's table, with volume wording; a volume shows its `Health`, and its `State` beside it when that is not `Active`. While its storage node is down, "Storage node down" stands in place of the health, which is not known then, unless the volume has failed. One that is `ReadOnly` can be drained, and one that is `Failed` is treated like a storage node that is down.

### Policies (`/storage/policies`)

New view `PoliciesView.jsx`.

```
Protection policies                                                  [New policy]
How many copies PepperX keeps, and across what. Containers use the default unless they name another.
| Policy                Protection          Survives              Space   Containers  Status       |
| default (Default)     3 copies, by host   Any 2 hosts           3x      41          (OK)    [...]|
|  pol_default (copy)                                                                             |
| archive               4+2 by host         Any 2 hosts           1.5x    3           (Cannot be met now)[...]|
|  pol_mx...(copy)                          Needs 6 hosts; 5 available                            |
| scratch               1 copy              Nothing               1x      2           (OK)    [...]|
```

"Space" is raw bytes stored per byte of data. "Containers" counts containers that use the policy, including those that follow the default. The status badge comes from `IsSatisfiable`; the line "Needs 6 hosts; 5 available" is computed from the policy and from the active, healthy storage nodes. When stored extents still have an
older layout, the second line of Protection reads "1,204 extents still have the old layout". Row menu: Edit, Make default (hidden on the default), Delete (off on the default and
on a policy in use, with the reason), View JSON. The policy name is a button that opens Edit.

### Jobs (`/storage/jobs`)

New view `StorageJobsView.jsx`.

```
Storage jobs
Work PepperX does in the background: repair, drains, re-protection, rebalancing, and checks.
| Kind [All v]  State [All v]  Storage node [All v]               [Clear] [Apply]   |
| Job                           State        Progress             Failed  Started     |
| <Repair after host-c2 went    (Running)    [####----] 38%       0       7 min ago [...]|
|  down>                                     About 7 min left                         |
| <Re-protect policy default>   (Waiting)    [#-------] 12%       0       1 h ago   [...]|
|                               Policy default needs 3 hosts, and 2 are available.   |
| <Drain host-b1>               (Failed)     [#######-] 97%       14      2 h ago   [...]|
```

The job name is a button that opens the job dialog. It is built in the dashboard from `Kind`, `Reason`, and the typed IDs (`storage.jobs.name.*`), never from a server sentence, so it translates. Host names come from the storage node list; a
retired storage node that is no longer there shows its ID. (Waiting) is shown for a `Queued` job that has already been tried, with the next attempt and the reason. Single-extent jobs are never listed here.

### Rebalance (`/storage/rebalance`) and plan (`/storage/rebalance/:id`)

New views `RebalanceView.jsx` and `RebalancePlanView.jsx`.

```
Rebalance                                                           [New dry run]
Move data so that every volume is about equally full.
+------------------+ +------------------+ +------------------+
| Fullest volume   | | Emptiest volume  | | Allowed spread   |
| 91%              | | 12%              | | 10%              |
| host-b1 /data/2  | | host-d1 /data/1  | | <Change>         |
+------------------+ +------------------+ +------------------+
| Plan                State          To move     Moved    Failed   Created     |
| <rbp_mx...>(copy)   (Dry run)      310 GiB     0 B      0        just now [...]|
| <rbp_mw...>(copy)   (Completed)    88 GiB      88 GiB   0        12 Dec   [...]|
```

```
Rebalance / rbp_mx...
Dry run  (Dry run)                                       [Execute] [Discard]
Nothing has been moved. Created just now from the state of the cluster at that time.

+------------------+ +------------------+ +------------------+ +------------------+
| To move          | | Moves            | | Volumes now      | | Volumes after    |
| 310 GiB          | | 48,112           | | 12% to 91%       | | 54% to 58%       |
+------------------+ +------------------+ +------------------+ +------------------+

+-- Moves -----------------------------------------------------------------------+
| State [All v]                                                                  |
| Extent              From               To                Size     State         |
| ext_mx...(copy)     host-b1 /data/2    host-d1 /data/1   8 MiB    (Planned)     |
+--------------------------------------------------------------------------------+
```

Buttons by plan state, the main one first:

| State | Buttons |
|---|---|
| `Planning` | Cancel |
| `Ready` | Execute, Discard (the `cancel` route) |
| `Running` | Pause, Cancel |
| `Paused` | Resume, Cancel |
| `Completed`, `Failed` | Retry failed moves (only when some failed), New dry run |
| `Cancelled` | New dry run |

While Running, the first card becomes a progress bar with moved, left, and time left. The time left is worked out in the dashboard from `CompletedBytes` and `StartedUtc`, once 1% is done; jobs use the same helper. `Planning` shows the page with a progress note and no numbers.
A `Ready` plan older than one hour shows `rebalance.old` as a `banner-info`. When `TotalMoves` is 0, a dry run opens as "Already balanced", with no Execute button. With one volume in the cluster, the Rebalance page shows its empty state and New
dry run is disabled.

## Dialogs

Dialogs use `Modal` or `ConfirmModal`. `ConfirmModal` gets one optional prop, `children`, rendered between the message and the typed confirmation. Its `detail` is a paragraph, so
it cannot hold a list. Change both dashboards' copies.

Dialogs are never blocked by a check that runs before them. The facts shown come from records the page already has; the server decides when the button is pressed. On a 409 the dialog stays open, the reason appears at its top as
`banner-danger`, and the button stays usable for another try.

| Answer | What the dialog shows |
|---|---|
| `PolicyUnsatisfiable` | `storage.reason.drainHost` or `policyHost` (or the rack or zone form), filled from `Context` |
| `DataLossConfirmationRequired` | The data loss form of the dialog, filled from `Context` |
| `Conflict` | `storage.reason.conflict`; the page behind refreshes |
| Anything else | The server's `Message`, in English |

### Add storage nodes

`Modal` medium, no form. It tells, it does not do: the dashboard cannot start a process on another machine. Scale-out:

```
+-- Add storage nodes --------------------------------------------------- [x] --+
| 1. Start a pepperx-storage container on each new machine. Give it the same    |
|    cluster key as the others, and its own zone, rack, and host.               |
| 2. Add its address to Seeds, unless a name already in Seeds resolves to it.   |
|    Current seeds: storage.internal:8010                    <Open settings>    |
| 3. It appears on this page within a few seconds and takes new writes at once. |
| 4. To move existing data onto it, run a rebalance.          <Open Rebalance>  |
|                                                                               |
| <Read the guide>                                                    [Close]   |
+-------------------------------------------------------------------------------+
```

From the in-process shape, steps 1 and 2 are replaced:

```
| 1. Stop this controller.                                                      |
| 2. Start a pepperx-storage container on the same volume, with a cluster key.  |
|    It keeps its ID and its data; nothing is copied.                           |
| 3. In the controller's settings file, add the container's address to Seeds    |
|    and set the same cluster key. Start the controller.                        |
| 4. Start more pepperx-storage containers on other machines and add them too.  |
| 5. Raise the default protection policy to keep more copies.                   |
```

### Drain a storage node

`ConfirmModal`, not `danger`: nothing is lost and it can be cancelled.

```
+-- Drain storage node host-b1? ----------------------------------------- [x] --+
| PepperX moves everything on host-b1 to other storage nodes. Reads and writes  |
| keep working. No data is deleted until its new copy has been checked.         |
|                                                                               |
|  To move             245 GiB in 341,780 shards                                |
|  Free elsewhere      1.1 TiB                                                  |
|                                                                               |
| You can cancel at any time. What has moved stays where it is.                 |
|                                                  [Cancel] [Drain storage node]|
+-------------------------------------------------------------------------------+
```

"To move" is `UsedBytes` and `ShardCount`. "Free elsewhere" adds `FreeBytes` of the other active, healthy storage nodes. When it is smaller than what has to move, `impact.noSpace` appears as a `banner-warning`; the button stays on, because deletes may make room.

Refused by the server:

```
|  (!) This drain could not finish:                                             |
|      Policy default needs 3 hosts, and 2 would be left.                       |
|      Add a storage node on another host, or lower the policy, and try again.  |
|                                                  [Cancel] [Drain storage node]|
```

Cancel drain and Return to service are `ConfirmModal`s with one sentence each.

### Retire a storage node

Drained: `ConfirmModal` with `danger`, no typing.

```
+-- Retire storage node host-b1? ---------------------------------------- [x] --+
| host-b1 holds no data. Retiring removes it from the cluster for good, and its |
| ID cannot join again. You can stop its process afterwards.                    |
|                                                 [Cancel] [Retire storage node]|
+-------------------------------------------------------------------------------+
```

Down: `danger`, and typing the host name.

```
+-- Retire storage node host-c2? ---------------------------------------- [x] --+
| host-c2 is down. Retiring gives up on it: PepperX never reads its disks       |
| again, and if the machine returns, it is refused.                             |
|                                                                               |
|  Still to repair     14,210 extents. Repair starts now instead of waiting.    |
|                                                                               |
| Type host-c2 to confirm  [______________]                                     |
|                                                 [Cancel] [Retire storage node]|
+-------------------------------------------------------------------------------+
```

The first request is sent without `confirmDataLoss`. If the server answers `DataLossConfirmationRequired`, nothing has happened yet. The dialog then empties the typed field and changes to its second form, with a `banner-danger` first:

```
| (!) 318 extents (2.1 GiB) exist only on host-c2. Retiring it loses them for   |
|     good. If the disks can be recovered, start host-c2 again instead.         |
```

The button then reads "Retire and lose data" and sends `confirmDataLoss=true`. When `Context` says that no extent would be lost, only that some are still to be rebuilt, the second form has a `banner-warning` with the Still to repair line instead, keeps the button "Retire storage node", and does not ask for the name again. The parameter is never sent without a second press.

Lost objects stay listed, and reading them fails, until they are deleted or written again; the dialog says so below the red banner.

### Volumes: drain, cancel, return, retire

The same four dialogs with volume wording (`storage.volumeActions.*`), naming both: "Drain volume /data/2 on host-b1?".

### New policy and Edit policy

`Modal` medium with `Field`s. Two forms in one, chosen by a `.segmented` control.

```
+-- New protection policy ----------------------------------------------- [x] --+
| Name            [ archive                ]                                    |
| Protection      ( Copies | Erasure coding )                                   |
|                                                                               |
|   Copies        [ 3 v]                      <- Copies                         |
|   -- or --                                                                    |
|   Data shards   [ 4 v]   Parity shards [ 2 v]   <- Erasure coding             |
|                                                                               |
| Spread across   [ Hosts v]                                                    |
|                                                                               |
| +---------------------------------------------------------------------------+ |
| | Survives the loss of any 2 hosts.                                         | |
| | Uses 1.5 bytes of disk forevery byte stored.                             | |
| | Needs 6 hosts; 6 available.                                               | |
| +---------------------------------------------------------------------------+ |
|                                                                               |
| > Advanced                                                                    |
|   Accept writes with at least [ 5 ] shards                                    |
|   Keep copies instead of shards below [ 1 ] MiB                               |
|   Chunk size  [ 1 ] MiB                                                       |
|                                                              [Cancel] [Create]|
+-------------------------------------------------------------------------------+
```

- The summary box has `aria-live="polite"` and is recomputed on every change from the form and the healthy domain counts in the cluster answer. The server validates again on save.
- Advanced is a `Collapsible`, closed. Defaults follow the fields above until the person edits them: the write minimum is half the copies plus 1, rounded down, or data shards plus 1; the small object limit applies to erasure coding only.
- Limits: copies 1 to 8, data shards 2 to 16, parity shards 1 to 4. The write minimum cannot go below 2 with two or more copies, nor below data shards plus 1. With one parity shard the box adds `oneParity`.
- The server refuses a policy that the cluster cannot meet. The box then shows `notSavable` in the warning tone and the button is disabled. The same 409 on save is handled too, because a storage node can go down in between.
- Edit sends only the fields that changed.

Edit adds, above the buttons, when protection or spread has changed and data uses the policy:

```
| [x] Also re-protect data already stored                                       |
|     88,400 extents (1.2 TiB) use this policy. They will need 2.4 TiB more     |
|     space; 3.9 TiB is free.                                                   |
```

Unticked, the hint changes to "Data already stored keeps its old protection until you re-protect it." When the new policy keeps less, the hint says "frees about" instead of "will need", and saving asks once more, with
`danger`, because redundancy goes down. If the space is not there, the box is off and disabled, with the shortfall as its hint.

### Delete policy, Make default

Delete is a `ConfirmModal` with `danger`: no data is affected, since it is refused while anything uses the policy. Make default is a `ConfirmModal` that says how many containers follow the default, with the same re-protect checkbox. It sends `IsDefault: true`, and `Reprotect` when ticked.

### Job

`Modal` large, size of the existing detail dialogs, refreshed every 5 seconds while running.

```
+-- Drain host-b1 ------------------------------------------------------- [x] --+
| job_mx...(copy)   (Failed)                                                    |
| [##########################--]  97%                                           |
| 211,890 of 211,904 extents. 238 GiB of 245 GiB.                               |
|                                                                               |
| Started      2 h ago          Run by     ctl-2                                |
| Finished     1 h ago          Attempts   5                                    |
|                                                                               |
| Failures (14)                                                                 |
| | Extent            Reason                              Last attempt        | |
| | ext_mx...(copy)   No storage node with enough space   1 h ago             | |
|                                                                               |
|                                        [View JSON] [Close] [Retry]            |
+-------------------------------------------------------------------------------+
```

Failures are the single-extent jobs from `GET /jobs?parentJobId={id}&state=Failed`, paged by the server. Reasons are translated from `ErrorCode` (`storage.reason.*`); `Error` is the fallback for an unknown code and is shown in `.mono`.

Cancel is offered for re-protect jobs, integrity checks, and file cleanup. Repairs cannot be cancelled. Drains and rebalances are cancelled from the storage node, volume, or plan; their Cancel item is off with that reason.

### Rebalance

New dry run is a `Modal` small with one field, the allowed spread, filled from settings, and the sentence "Nothing moves until you execute the plan." Execute is a `ConfirmModal`:

```
+-- Move 310 GiB? ------------------------------------------------------- [x] --+
| PepperX copies 48,112 extents to their new volumes, checks each copy, and     |
| only then deletes the old one. Reads and writes keep working, and may be      |
| slower while it runs.                                                         |
| You can pause or cancel at any time. What has moved stays where it is.        |
|                                                             [Cancel] [Execute]|
+-------------------------------------------------------------------------------+
```

Pause and Resume act at once, with a toast. Cancel and Discard confirm with one sentence.

### Files without a record

Opened by Review on Storage > Overview. `Modal` large, with the typed confirmation of `ConfirmModal` in its footer. New component `UnknownFilesDialog.jsx`.

```
+-- Files without a record --------------------------------------------- [x] --+
| Files on storage nodes that the database does not know.                       |
|                                                                               |
| (!) Was the database restored from a backup? Then these files can be objects  |
|     written after that backup. Bring them back first: run Repair under        |
|     Rebuild the database from storage.                       <Open Capacity>  |
|                                                                               |
| Otherwise they are leftovers of writes that a database failure interrupted,   |
| and can be deleted.                                                           |
|                                                                               |
| Storage node [ All storage nodes v]  Not changed for at least (hours) [ 48 ]  |
| 214 files match.                                                              |
| | Storage node  Volume    Extent            Size      Last written  |         |
| | host-a1       /data/1   ext_mx...(copy)   1.2 KiB   9 days ago    |         |
| | host-b2       /data/2   ext_mx...(copy)   8 MiB     9 days ago    |         |
|                                                                               |
| Type delete to confirm  [______________]                                      |
|                                                  [Cancel] [Delete files]      |
+-------------------------------------------------------------------------------+
```

The table is `GET /orphans`, paged by the server, filtered by the two fields; the number of matches is its `TotalRecords`. Hours start at 48 and cannot go below `OrphanGraceSeconds`. Delete files sends `POST /orphans/purge` with the same two values and `Confirm: true`, then opens the job.

The word to type is `delete` in every language, inserted as `{{word}}`, as `restart.typeToConfirm` does.

### Container protection

In the create dialog of `ContainersView.jsx`, after the name and tags, and in `ContainerDetailModal` under its own `detail-heading`:

```
| PROTECTION                                                                    |
| Protection policy  [ Cluster default (default, 3 copies) v]                   |
|                    Survives the loss of any 2 hosts. Uses 3 bytes of disk for |
|                    every byte stored.                                         |
| [ ] Volatile: may be lost when a storage node restarts                        |
|     Allows storage nodes that keep data in memory. Only for data that you can |
|     rebuild.                                                                  |
```

Options in order: Cluster default, then the active policies by name. Unsatisfiable ones are disabled, with the need in the label. The value is read from and written to `/v1.0/containers/{container}/protection`; `PUT` replaces all of it, so always send `PolicyId` and `Volatile` together. Volatile is shown only when the cluster has a storage node with the Memory backend, or the
container already has the flag. In the edit form a changed policy adds the re-protect box from Edit policy, counted for this container. Ticking Volatile on a container that holds data asks for confirmation with `danger`. Save order in
the edit form: policy first, then the existing calls, with `stage: 'policy'` so that a refusal lands under the select.

In view mode the section shows Policy, Protection, and, when not zero, "1,204 extents still have the old layout".

### Rehydrate

The existing dialog stays on Capacity with new text (see the changed strings in [Copy](#copy)). In scale-out it adds a line when any storage node is down, since a rebuild without it would miss data: "host-c2 is down. Extents that exist only there would be dropped
from the database. Wait until it is back." Rebuild is then disabled; Verify and Repair are not.

## Changes to existing pages

| Page | Change |
|---|---|
| Home | The Nodes metric becomes Cluster, linking to `/cluster`. At most one storage banner, above the metrics, chosen by severity: Unavailable, At risk, storage node down. Everything else is a line under Needs attention: a storage node not answering, a volume at 85% or more, a volume that failed or was drained after errors, a failed job, a version mismatch, a storage node still down after repair finished. |
| Home | `attentionDeadNode` says controller and links to `/cluster`. |
| Capacity | "Stored across containers" stays (what clients stored). "Free on volume" becomes Space left, the amount of new data that fits with the default policy. New metric Used on disk: all copies and shards. Cluster nodes table removed, replaced by a link to Cluster. |
| Containers | New column Protection after Versioning: the policy name, or "Cluster default" in muted text. Left out in Memory mode and for a single-node deployment. |
| Settings | The Storage card loses Storage driver and Extent directory. It gains, in a single node, the paths from `InProcessStorageNode.Volumes`, read only. New card Storage nodes (below). |
| Connect | `clients.durableText` no longer says "extent files". Clients connect to controllers only; storage node addresses never appear on this page. |
| Analytics > Capacity | "Disk used and free" charts controllers' view of their own volume today. Feed it from storage nodes; the per-node selector lists storage nodes. The note about shared volumes goes, because volumes are no longer shared. |
| Observability links | `GRAFANA_DASHBOARDS` gains `cluster` and `storageNodes`, first in the list. Remove `isNew` from the older two. |
| Backups | No layout change. Hint: "Backups are stored with the same protection as the data." |

### Settings: Storage nodes

New component `DistributedStorageSettings.jsx`, after `StorageSettings`, following its pattern: `LiveBadge` on every label, only changed fields sent, a report of what applied. Hidden in Memory mode.

```
+-- Storage nodes --------------------------------------------------------[Save]-+
| How this controller talks to storage nodes and when it repairs data.           |
| CONNECTION                                                                     |
| Seeds            (Applies now)    [ storage.internal:8010          ]           |
| Cluster key      (Needs restart)  Set                                          |
| Write timeout    (Applies now)    [ 30000 ] ms                                 |
| FAILURE DETECTION                                                              |
| Check every [ 5 ] s   Not answering after [ 15 ] s   Down after [ 60 ] s       |
| Start repair after [ 600 ] s                                                   |
| BACKGROUND WORK                                                                |
| Run background jobs on this controller  [x]                                    |
| Repairs at once [ 4 ]     Repair speed limit [ 100 ] MiB/s                     |
| Allowed spread [ 10 ] %   Drain a volume after [ 10 ] errors                   |
| > Advanced                                                                     |
|   Second request after, report files without a record after                    |
+--------------------------------------------------------------------------------+
```

- The cluster key is shown only as Set or Not set, from `ClusterKeySet`. It has no field. The raw JSON editor does show it, as it shows the database password; the existing hint there already warns about credentials.
- Seeds can be changed live while at least one remains. Emptying the list in the form is refused with `settings.distributedError.seedsEmpty`, since it changes the shape of the deployment.
- In the in-process shape, Seeds, Cluster key, Write timeout, and Failure detection are left out.
- The order "Not answering after" below "Down after" is validated in the form with `settings.distributedError.order`.
- These settings belong to one controller. A `banner-info` at the top says so when the cluster has more than one: "These settings are this controller's. Change them on every controller."
- The default policy is not here. It belongs to the cluster, not to a controller, and is set on Policies.
- Saving sends `DistributedSeeds`, `DistributedRepairConcurrency`, and so on, as `DX.md` names them.

## Warden

### What system administrators see

The Cluster and Storage pages are copies of the node dashboard's views, imported through `nodePage` like `NodeSettingsPage.jsx`, under `NodeScopeNote`. `PARITY.md` gets one row per copied file. Warden serves the cluster's host names and zones to system
administrators only.

Warden wraps `PoliciesView` with two props that the node dashboard never passes: `extraColumns` and `extraActions`. They add the column Published to and the action Publish to tenants:

```
| Policy              Protection          ...  Containers  Status  Published to          |
| default (Default)   3 copies, by host   ...  41          (OK)    All tenants      [...]|
| archive             4+2 by host         ...  3           (OK)    2 tenants        [...]|
| scratch             1 copy              ...  2           (OK)    Not published    [...]|

+-- Publish archive to tenants ------------------------------------------ [x] --+
| Tenants you choose can use this policy for their containers.                  |
| (o) Not published                                                             |
| ( ) All tenants, including new ones                                           |
| ( ) Chosen tenants                                                            |
|     Search [__________]                                                       |
|     [x] acme        [ ] globex        [x] initech                             |
|                                                                               |
| Containers that already use the policy keep it when you stop publishing it.   |
|                                                              [Cancel] [Save]  |
+-------------------------------------------------------------------------------+
```

New component `PublishPolicyDialog.jsx` in `warden/components`. The tenant list pages and searches on the server; checked tenants stay checked across pages. New policies are not published.

A tenant always may use the cluster default, published or not, because that is what a container gets when it names nothing. The default's name is shown to tenants only if it is published; otherwise the option reads "Cluster default".

### What tenants see

`ContainersView` asks the context for its policies: `policies()` on the node dashboard calls `/policies`; on Warden it calls the published list of the current tenant. Whoever may read the container sees the section, and `mayDo('Container', 'Update')` enables
the select, the same permission that `DX.md` gives `ContainerProtectionUpdate`. No new resource type is needed. Warden refuses `Reprotect: true` and `Volatile: true` from anyone but a system administrator, and the form leaves both boxes out. The tenant answer carries name, protection in words (scheme, copies or shards, level), space factor, and `Available`. It carries no host counts and no IDs of storage nodes.

A container whose policy is no longer published shows its name with "(no longer offered)" and can keep it or move to another. Audit adds one event, "Protection policy changed", on the container, one, "Protection policy published", on the policy, and one, "Storage node state changed", for drain, undrain, and retire.

### Proxy page

The card "PepperX nodes" becomes "Controllers". Its help gains one sentence: "Storage nodes are not listed: the proxy never sends clients to them." with a link to Cluster. The drain dialogs say "Drain controller" and state that no data moves.

### Tour and Setup

`warden.tour.groups.system` is replaced (see [Copy](#copy)). The Setup wizard's container step shows the same Protection section as the create dialog, and only when the tenant has at least one published policy.

## Offline conversion and startup messages

`DX.md` has the text of every startup refusal. They are the last lines in the log of a controller that exits, and the dashboard can show nothing but "The controller is not responding".

The tool is `dotnet PepperX.Server.dll convert-storage`, as `DX.md` names it, with `--verify-only` and `--delete-old-files`. This design adds `--yes` (no questions) and `--skip-damaged`. Its messages are English, like every other console message of PepperX.

First run, on a terminal:

```
PepperX storage conversion
  From        /app/data/extents (old Disk format)
  To          the storage node in this controller, volume /app/data/storage
  Policy      default (1 copy)
  To convert  1,204,118 extents, 812.4 GiB
  Free space  1.6 TiB; 829 GiB needed. The old files stay until you delete them.

No controller may run until this ends. You can stop it at any time and start it again.
Continue? Type yes: yes

  41%   493,688 of 1,204,118 extents   333.1 GiB   312 MiB/s   about 26 min left   0 damaged
```

Started again:

```
Continuing: 493,688 of 1,204,118 extents were already converted.
```

Ended:

```
Done. 1,204,118 extents converted and checked. 0 damaged.
Start PepperX now. The old files are still in /app/data/extents (812.4 GiB).
When you are sure you will not go back to the previous version, delete them with:
  dotnet PepperX.Server.dll convert-storage --delete-old-files
```

Ended with damage, exit code 2:

```
1,204,115 extents converted. 3 could not be: see /app/data/convert-damaged.csv.
PepperX will not start until they are dealt with. Either restore those files from a backup and run this again,
or give them up:
  dotnet PepperX.Server.dll convert-storage --skip-damaged
With --skip-damaged, those 3 objects are removed from the database and cannot be recovered by PepperX.
```

Refusals, exit code 1:

```
A controller is running (ctl-1, last seen 3 seconds ago). Stop every controller, then run this again. Nothing was changed.
Not enough free space: 829 GiB needed, 410 GiB free on /app/data/storage. Nothing was changed.
Policy default needs 3 hosts, and 2 storage nodes answered. Nothing was changed.
```

With `--delete-old-files`:

```
This deletes 812.4 GiB of old files in /app/data/extents.
All 1,204,118 extents were converted and checked on 2026-12-19.
After this, the previous version of PepperX can no longer read this data.
Type delete to continue:
```

It refuses when the conversion has not ended. Without a terminal the tool needs `--yes`, otherwise it prints the plan, changes nothing, and exits with code 1. Progress uses one rewritten line on a terminal and one line a minute otherwise.

## States

| State | Component | Where | Content |
|---|---|---|---|
| Loading, first | `LoadingState` | Every page | Existing `common.loading`. Header and filters render at once. |
| Loading, refresh | None | Every page | Old data stays. No spinner over content. |
| Error, whole page | `ErrorBanner` with Retry | Every page | Existing `errors.unreachable`, or the server's message |
| Error, refresh failed | `ErrorBanner` above the old data | Cluster, Overview, Jobs | `storage.stale` with the time of the last good answer. Old health must not look current. |
| Partial | In place of one card | Overview, storage node page, Home | `storage.cardFailed` with Retry. Other cards stay. If `/health` fails, the verdict block says "Cannot tell whether data is safe right now" in the warning tone: never Healthy by default. |
| Empty | `EmptyState` | Jobs, Rebalance, Volumes filtered | `storage.jobs.empty*`, `storage.rebalance.empty*`, `storage.volumes.empty` |
| Unknown ID | `EmptyState` | Storage node, plan | `cluster.notFound*`, `storage.rebalance.notFound*`, with a link back |
| Memory mode | `banner-info` above the content, which stays | Every `/storage/*` route | `storage.memoryHint`, link to Cluster. Every action is off or left out. |
| Forbidden, Warden | `ForbiddenState` | Cluster, Storage | Existing `warden.states.forbidden*` |
| Forbidden, node dashboard behind a proxy | `EmptyState`, no retry | Cluster, Storage (HTTP 403) | `storage.refusedTitle`, `storage.refused` |
| Older controller (`isMissingRouteError`) | `EmptyState` | Cluster, Storage | `storage.unsupportedTitle`, `storage.unsupported` |
| Action refused (409) | Inside the open dialog, `banner-danger` | Every dialog | Text from `storage.reason.*`; the dialog stays open with its fields |
| Action accepted, effect pending | `notify` success, row updates | Drain, retire, policy save | Says what has started, not that it is done |

## Copy

Three blocks of English strings. The first two go into `dashboard/src/i18n/en.json` and Warden's copied `dashboard/warden/src/i18n/en.json`; the third into `dashboard/warden/src/i18n/warden/en.json`, below `warden` as today. Every wireframe word that is not here is an existing key, mostly `common.*` (Status, Host, View, View JSON, Edit, Delete, Cancel, Close, Save, Create,
Retry, Refresh, Clear, Apply) and `table.*`.

Two naming rules. A map keyed by an API value keeps that value's spelling (`storage.jobs.state.Cancelled`). `{{host}}` is a `Hostname`, `{{volume}}` a `Path`.

### New keys

```json
{
  "nav": {
    "cluster": "Cluster",
    "storage": "Storage",
    "storageOverview": "Overview",
    "storageVolumes": "Volumes",
    "storagePolicies": "Policies",
    "storageJobs": "Jobs",
    "storageRebalance": "Rebalance"
  },
  "cluster": {
    "title": "Cluster",
    "subtitle": "The controllers that answer clients and the storage nodes that hold data.",
    "subtitleMemory": "The controller that answers clients and the storage node inside it, which holds data in memory.",
    "controllers": "Controllers",
    "controllersAlive": "{{alive, number}} of {{total, number}} alive",
    "controllersHelp": "A controller answers REST, RESP, S3, WebSocket, and MCP clients. Any controller can serve any object.",
    "storageNodes": "Storage nodes",
    "storageNodesHealthy": "{{healthy, number}} of {{total, number}} healthy",
    "storageNodesHelp": "A storage node holds data on one or more volumes. Clients never connect to it. To stop one for good, drain it first, then retire it.",
    "nodesDown_one": "{{count, number}} down",
    "nodesDown_other": "{{count, number}} down",
    "inProcess": "In process",
    "inProcessHint": "Runs inside the controller",
    "data": "Data",
    "used": "Used",
    "usedOf": "{{percent}} of {{total}}",
    "extents_one": "{{count, number}} extent",
    "extents_other": "{{count, number}} extents",
    "columns": {
      "controller": "Controller",
      "storageNode": "Storage node",
      "state": "State",
      "version": "Version",
      "protocols": "Protocols",
      "backgroundJobs": "Background jobs",
      "heartbeat": "Heartbeat",
      "zone": "Zone",
      "rack": "Rack",
      "used": "Used",
      "errors": "Errors",
      "lastSeen": "Last seen"
    },
    "on": "On",
    "off": "Off",
    "filterState": "State",
    "filterZone": "Zone",
    "filterText": "Search",
    "filterTextHint": "Host or address",
    "all": "All",
    "noMatch": "No storage nodes match these filters.",
    "nearlyFull": "nearly full",
    "fillLabel": "{{name}}: {{percent}} full",
    "noDataYet": "No data yet",
    "repairIn": "Repair starts in {{duration}}",
    "leftToMove": "{{bytes}} left to move",
    "versionMismatchBanner": "These hosts run a version that does not work with the rest of the cluster: {{hosts}}. Update them so that every controller and storage node runs the same release.",
    "openGrafana": "Open in Grafana",
    "details": "Details",
    "domain": "Zone / rack / host",
    "backend": "Backend",
    "backendName": {
      "Disk": "Disk",
      "Memory": "Memory"
    },
    "protocolVersion": "Protocol version",
    "capacity": "Capacity",
    "free": "Free",
    "reserved": "Reserved",
    "shards": "Shards",
    "recentJobs": "Recent jobs",
    "allJobs": "All jobs",
    "noJobs": "No jobs for this storage node.",
    "viewJob": "View the job",
    "notFoundTitle": "Storage node not found",
    "notFound": "No storage node has the ID {{id}}. It may belong to another cluster.",
    "backToCluster": "Back to Cluster",
    "add": {
      "action": "Add storage nodes",
      "title": "Add storage nodes",
      "start": "Start a pepperx-storage container on each new machine. Give it the same cluster key as the others, and its own zone, rack, and host.",
      "seeds": "Add its address to Seeds, unless a name already in Seeds resolves to it.",
      "currentSeeds": "Current seeds: {{seeds}}",
      "openSettings": "Open settings",
      "appears": "It appears on this page within a few seconds and takes new writes at once.",
      "rebalance": "To move existing data onto it, run a rebalance.",
      "openRebalance": "Open Rebalance",
      "singleStop": "Stop this controller.",
      "singleStart": "Start a pepperx-storage container on the same volume, with a cluster key. It keeps its ID and its data; nothing is copied.",
      "singleSwitch": "In the controller's settings file, add the container's address to Seeds and set the same cluster key. Start the controller.",
      "singleMore": "Start more pepperx-storage containers on other machines and add them too.",
      "singlePolicy": "Raise the default protection policy to keep more copies.",
      "guide": "Read the guide"
    },
    "added": "Added",
    "lastError": "Last error",
    "repairing": "Repair: {{percent}} done",
    "versionMismatch": "Version mismatch",
    "keyMismatch": "Cluster key refused",
    "keyPrevious": "Old cluster key",
    "keyPreviousHint": "This storage node still receives requests signed with the previous key. Keep PreviousClusterKey on it until this badge is gone.",
    "keyMismatchBanner": "These storage nodes refuse this cluster's key: {{hosts}}. Set the same cluster key on every controller and storage node."
  },
  "storage": {
    "memoryHint": "Memory mode keeps one copy of everything in this controller's memory. This page shows its state; nothing here can be changed.",
    "refusedTitle": "Not available for your role",
    "refused": "Your role does not include managing storage. Ask a system administrator.",
    "unsupportedTitle": "Not available on this controller",
    "unsupported": "This controller does not answer the storage routes (/v1.0/admin/storage). It runs an older version of PepperX.",
    "cardFailed": "This part could not be loaded.",
    "stale": "The controller stopped answering. Everything below is from {{when}} and may be out of date.",
    "polling": "Work is in progress: this page refreshes every {{seconds}} seconds.",
    "about": "About {{duration}}",
    "timeLeft": "About {{duration}} left",
    "timeLeftUnknown": "Working out the time left",
    "progressLabel": "{{name}}: {{percent}} done",
    "nodeState": {
      "Healthy": "Healthy",
      "Suspect": "Not answering",
      "Down": "Down",
      "Draining": "Draining",
      "Drained": "Drained",
      "Retired": "Retired"
    },
    "nodeStateHint": {
      "Healthy": "Answers and takes new data.",
      "Suspect": "Has not answered for a few seconds. Reads and writes avoid it; nothing is moved yet.",
      "Down": "Has not answered for over a minute. Its data is served from other storage nodes where copies exist.",
      "Draining": "Takes no new data. What it holds is being moved elsewhere.",
      "Drained": "Holds no data and takes none. It can be retired.",
      "Retired": "Removed from the cluster for good."
    },
    "volumeState": {
      "Active": "Active",
      "Draining": "Draining",
      "Drained": "Drained",
      "Retired": "Retired"
    },
    "volumeHealth": {
      "Healthy": "Healthy",
      "ReadOnly": "Read-only",
      "Failed": "Failed"
    },
    "volumeHealthHint": {
      "Healthy": "Can be read and written.",
      "ReadOnly": "The disk reported an error, so nothing more is written to it. It can still be read.",
      "Failed": "The storage node can no longer use this volume. Its data is rebuilt elsewhere. Check that the disk is mounted and works."
    },
    "verdict": {
      "Healthy": "All data is available",
      "Degraded": "Some data has fewer copies than its policy asks",
      "AtRisk": "Some data cannot survive another failure",
      "Unavailable": "Some data cannot be read",
      "Unknown": "Cannot tell whether data is safe right now",
      "DegradedNodes": "All data is available, but a storage node is not answering",
      "DegradedVolumes": "All data is available, but a volume has failed"
    },
    "verdictShort": {
      "Healthy": "Healthy",
      "Degraded": "Degraded",
      "AtRisk": "At risk",
      "Unavailable": "Unavailable",
      "Unknown": "Unknown"
    },
    "verdictText": {
      "Healthy": "Every extent has all the copies or shards its policy asks for.",
      "Degraded_one": "{{count, number}} extent ({{bytes}}) is degraded. It can be read.",
      "Degraded_other": "{{count, number}} extents ({{bytes}}) are degraded. All of them can be read.",
      "AtRisk_one": "{{count, number}} extent ({{bytes}}) can be read, but would be lost if one more disk or storage node holding it fails.",
      "AtRisk_other": "{{count, number}} extents ({{bytes}}) can be read, but would be lost if one more disk or storage node holding them fails.",
      "Unavailable_one": "{{count, number}} extent ({{bytes}}) has no readable copy right now. Reading it fails until a storage node that holds it returns.",
      "Unavailable_other": "{{count, number}} extents ({{bytes}}) have no readable copy right now. Reading them fails until a storage node that holds them returns.",
      "Unknown": "The health summary could not be loaded. This does not mean that data is lost.",
      "DegradedNodes": "Every extent has all its copies or shards. Writes have fewer storage nodes to choose from until it is back or retired.",
      "singleCopy_one": "{{count, number}} extent is kept as 1 copy because its policy asks for that. Losing its disk loses it.",
      "singleCopy_other": "{{count, number}} extents are kept as 1 copy because their policy asks for that. Losing their disk loses them.",
      "DegradedVolumes": "Every extent has all its copies or shards. Replace the disk, or retire the volume."
    },
    "repair": {
      "title": "Repair",
      "starts": "Repair starts in {{duration}} if it does not come back.",
      "running": "Repair is running.",
      "blocked": "Repair is waiting.",
      "paused": "Repair is paused, because more than half of the storage nodes are down. It continues when enough of them are back.",
      "noWorkers": "Repair is waiting: no controller runs background jobs. Turn on \"Run background jobs on this controller\" in the settings of at least one.",
      "view": "View repair"
    },
    "node": {
      "hostDown": "{{host}} is down.",
      "viewNode": "View storage node"
    },
    "overview": {
      "title": "Storage",
      "subtitle": "Whether your data is safe, and what PepperX is doing about it.",
      "degraded": "Degraded",
      "atRisk": "At risk",
      "unavailable": "Unavailable",
      "spaceLeft": "Space left",
      "spaceLeftNote": "of new data, with the default policy",
      "extentsHelp": "An extent is one stored object version or snapshot. An object with five versions is five extents.",
      "oneCopy": "The default policy keeps 1 copy, so losing this disk would lose the data. PepperX backups are on the same disk. To survive its loss, keep a copy of the volume and of the database elsewhere, or add storage nodes.",
      "raisePolicy_one": "You have {{count, number}} storage node, and the default policy still keeps 1 copy. A lost disk would lose data.",
      "raisePolicy_other": "You have {{count, number}} storage nodes, and the default policy still keeps 1 copy. A lost disk would lose data.",
      "editDefault": "Edit default policy",
      "dismiss": "Dismiss",
      "topology": "Where data lives",
      "topologyHelp": "Storage nodes by zone and rack. Copies of the same extent are kept apart at the level that its policy names.",
      "zone": "Zone {{zone}}",
      "rack": "Rack {{rack}}",
      "noZone": "No zone",
      "showAll": "Show all on the Cluster page",
      "integrity": "Integrity check",
      "integrityHelp": "PepperX reads every stored shard on a schedule and compares it with its checksum. A damaged shard is rebuilt from a good one.",
      "integrityLast": "Oldest check of a volume",
      "integrityRound": "This round",
      "integrityProgress": "{{percent}} of {{total}}",
      "integrityDamaged": "Damaged shards",
      "integrityNever": "Some volumes have not been checked yet",
      "cleanup": "Files",
      "cleanupHelp": "Deletes sent to a storage node that is down wait until it is back or retired. Files without a record are not in the database. PepperX never deletes them by itself.",
      "cleanupWaiting": "Deletes waiting for a storage node",
      "unknownFiles": "Files without a record",
      "unknownFilesValue_one": "{{count, number}} file, {{bytes}}",
      "unknownFilesValue_other": "{{count, number}} files, {{bytes}}",
      "review": "Review"
    },
    "volumes": {
      "title": "Volumes",
      "subtitle": "Every disk that holds data, across all storage nodes.",
      "volume": "Volume",
      "integrity": "Last integrity check",
      "minFill": "Fill at least",
      "autoDrained": "Too many errors. Replace this disk.",
      "empty": "No volumes match these filters.",
      "notChecked": "Not checked yet"
    },
    "policies": {
      "title": "Protection policies",
      "subtitle": "How many copies PepperX keeps, and across what. Containers use the default unless they name another.",
      "create": "New policy",
      "createTitle": "New protection policy",
      "editTitle": "Edit policy {{name}}",
      "policy": "Policy",
      "default": "Default",
      "protection": "Protection",
      "survives": "Survives",
      "space": "Space",
      "spaceFactor": "{{factor, number}}x",
      "spaceHelp": "Bytes on disk forevery byte stored.",
      "containers": "Containers",
      "ok": "OK",
      "needsMore": "Cannot be met now",
      "oldLayout_one": "{{count, number}} extent still has the old layout",
      "oldLayout_other": "{{count, number}} extents still have the old layout",
      "nameHelp": "Up to 64 characters. Shown wherever a container chooses its policy.",
      "nameRequired": "Give the policy a name.",
      "nameTaken": "A policy with that name already exists.",
      "scheme": {
        "Replication": "Copies",
        "ErasureCoding": "Erasure coding"
      },
      "schemeHint": {
        "Replication": "Keeps whole copies. Fastest to read and repair.",
        "ErasureCoding": "Splits data into shards and adds parity. Uses less disk for the same protection, and more processor and network."
      },
      "copies": "Copies",
      "dataShards": "Data shards",
      "parityShards": "Parity shards",
      "level": "Spread across",
      "levelHint": "No two copies or shards of an extent are placed in the same one.",
      "levelName": {
        "Host": "Hosts",
        "Rack": "Racks",
        "Zone": "Zones"
      },
      "layoutHost": {
        "Replication_one": "{{count, number}} copy",
        "Replication_other": "{{count, number}} copies, by host",
        "ErasureCoding": "{{data}}+{{parity}} by host"
      },
      "layoutRack": {
        "Replication_one": "{{count, number}} copy",
        "Replication_other": "{{count, number}} copies, by rack",
        "ErasureCoding": "{{data}}+{{parity}} by rack"
      },
      "layoutZone": {
        "Replication_one": "{{count, number}} copy",
        "Replication_other": "{{count, number}} copies, by zone",
        "ErasureCoding": "{{data}}+{{parity}} by zone"
      },
      "survivesNone": "Does not survive the loss of a disk.",
      "survivesHost_one": "Survives the loss of any {{count, number}} host.",
      "survivesHost_other": "Survives the loss of any {{count, number}} hosts.",
      "survivesRack_one": "Survives the loss of any {{count, number}} rack.",
      "survivesRack_other": "Survives the loss of any {{count, number}} racks.",
      "survivesZone_one": "Survives the loss of any {{count, number}} zone.",
      "survivesZone_other": "Survives the loss of any {{count, number}} zones.",
      "survivesShortNone": "Nothing",
      "survivesShortHost_one": "Any {{count, number}} host",
      "survivesShortHost_other": "Any {{count, number}} hosts",
      "survivesShortRack_one": "Any {{count, number}} rack",
      "survivesShortRack_other": "Any {{count, number}} racks",
      "survivesShortZone_one": "Any {{count, number}} zone",
      "survivesShortZone_other": "Any {{count, number}} zones",
      "needsHost_one": "Needs {{count, number}} host; {{available, number}} available.",
      "needsHost_other": "Needs {{count, number}} hosts; {{available, number}} available.",
      "needsRack_one": "Needs {{count, number}} rack; {{available, number}} available.",
      "needsRack_other": "Needs {{count, number}} racks; {{available, number}} available.",
      "needsZone_one": "Needs {{count, number}} zone; {{available, number}} available.",
      "needsZone_other": "Needs {{count, number}} zones; {{available, number}} available.",
      "usesSpace_one": "Uses {{count, number}} byte of disk for every byte stored.",
      "usesSpace_other": "Uses {{count, number}} bytes of disk for every byte stored.",
      "advanced": "Advanced",
      "minWrite": "Accept writes with at least",
      "minWriteHint": "When storage nodes are missing, a write succeeds with this many copies or shards, and the rest are added later. Below it, writes are refused.",
      "minWriteInvalid": "Between {{min}} and {{max}}.",
      "smallObjects": "Keep copies instead of shards below",
      "smallObjectsHint": "Small objects are faster and no larger as copies. They survive the same number of failures.",
      "chunk": "Chunk size",
      "chunkHint": "The unit that is checksummed. Applies to new data.",
      "reprotect": "Also re-protect data already stored",
      "reprotectMore_one": "{{count, number}} extent ({{bytes}}) would be rewritten. It will need {{needed}} more space; {{free}} is free.",
      "reprotectMore_other": "{{count, number}} extents ({{bytes}}) would be rewritten. They will need {{needed}} more space; {{free}} is free.",
      "reprotectLess_one": "{{count, number}} extent ({{bytes}}) would be rewritten. This frees about {{freed}}.",
      "reprotectLess_other": "{{count, number}} extents ({{bytes}}) would be rewritten. This frees about {{freed}}.",
      "reprotectNoSpace": "There is not enough space to re-protect stored data: {{needed}} more is needed and {{free}} is free. Add storage nodes first.",
      "reprotectOff": "Data already stored keeps its old protection until you re-protect it.",
      "lessTitle": "Keep less protection?",
      "lessMessage": "The new settings survive fewer failures than the old ones.",
      "lessDetail": "Extra copies and shards are deleted as the job runs. No object is removed, but a failure that it would have survived before may now lose it.",
      "lessConfirm": "Keep less protection",
      "created": "Policy {{name}} created.",
      "saved": "Policy {{name}} saved.",
      "savedReprotecting": "Policy {{name}} saved. Re-protecting stored data has started.",
      "makeDefault": "Make default",
      "makeDefaultTitle": "Make {{name}} the default policy?",
      "makeDefaultMessage_one": "{{count, number}} container follows the default. Its new data will use {{name}}.",
      "makeDefaultMessage_other": "{{count, number}} containers follow the default. Their new data will use {{name}}.",
      "madeDefault": "{{name}} is the default policy now.",
      "deleteTitle": "Delete policy {{name}}?",
      "deleteMessage": "No container and no stored data uses it. No data is affected.",
      "deleted": "Policy {{name}} deleted.",
      "deleteDefaultOff": "This is the default policy. Make another one the default first.",
      "deleteInUseOff": "Containers or stored data still use this policy.",
      "notSavable": "The cluster cannot meet this policy now, so it cannot be saved. Add storage nodes first, or choose less.",
      "oneParity": "With one parity shard, writes are refused while any host, rack, or zone that the policy needs is down. Two parity shards keep writes going."
    },
    "jobs": {
      "title": "Storage jobs",
      "subtitle": "Work PepperX does in the background: repair, drains, re-protection, rebalancing, and checks.",
      "job": "Job",
      "progress": "Progress",
      "failed": "Failed",
      "started": "Started",
      "finished": "Finished",
      "runBy": "Run by",
      "attempts": "Attempts",
      "kindFilter": "Kind",
      "kind": {
        "Repair": "Repair",
        "Drain": "Drain",
        "Reprotect": "Re-protect",
        "Rebalance": "Rebalance",
        "OrphanPurge": "File cleanup"
      },
      "state": {
        "Queued": "Queued",
        "Running": "Running",
        "Completed": "Completed",
        "Failed": "Failed",
        "Cancelled": "Cancelled"
      },
      "name": {
        "StorageNodeDown": "Repair after {{host}} went down",
        "DegradedWrite": "Add copies that writes left out",
        "CorruptShard": "Repair damaged data",
        "MissingShard": "Repair missing data",
        "Repair": "Repair",
        "DrainNode": "Drain {{host}}",
        "DrainVolume": "Drain {{volume}} on {{host}}",
        "ReprotectPolicy": "Re-protect policy {{policy}}",
        "ReprotectContainer": "Re-protect container {{container}}",
        "Rebalance": "Rebalance",
        "OrphanPurge": "Delete files without a record"
      },
      "failures": "Failures ({{count, number}})",
      "extent": "Extent",
      "reason": "Reason",
      "lastAttempt": "Last attempt",
      "retry": "Retry",
      "retryOff": "Nothing to retry.",
      "retried": "The failed parts will be tried again.",
      "cancelTitle": "Cancel this job?",
      "cancelMessage": "What is already done stays. Data that the job has not reached keeps its current protection.",
      "cancelConfirm": "Cancel job",
      "keep": "Keep running",
      "cancelled": "The job was cancelled.",
      "cancelOffRepair": "Repairs cannot be cancelled: data would stay short of copies.",
      "cancelOffDrain": "Cancel the drain on the storage node or volume.",
      "cancelOffRebalance": "Cancel the plan on the Rebalance page.",
      "cancelOffDone": "This job has ended.",
      "emptyTitle": "No storage jobs yet",
      "empty": "Nothing is running and nothing has run yet. Jobs appear here when PepperX repairs, moves, or checks data.",
      "noMatch": "No jobs match these filters.",
      "waiting": "Waiting",
      "nextAttempt": "Next attempt {{when}}",
      "items_one": "{{done, number}} of {{count, number}} extent. {{doneBytes}} of {{totalBytes}}.",
      "items_other": "{{done, number}} of {{count, number}} extents. {{doneBytes}} of {{totalBytes}}."
    },
    "reason": {
      "drainHost": "Policy {{policy}} needs {{needed, number}} hosts, and {{available, number}} would be left.",
      "drainRack": "Policy {{policy}} needs {{needed, number}} racks, and {{available, number}} would be left.",
      "drainZone": "Policy {{policy}} needs {{needed, number}} zones, and {{available, number}} would be left.",
      "policyHost": "Policy {{policy}} needs {{needed, number}} hosts, and {{available, number}} are available.",
      "policyRack": "Policy {{policy}} needs {{needed, number}} racks, and {{available, number}} are available.",
      "policyZone": "Policy {{policy}} needs {{needed, number}} zones, and {{available, number}} are available.",
      "volatile": "Every copy could land on storage nodes that keep data in memory. Mark the container volatile, or choose another policy.",
      "noSpace": "No storage node has enough free space.",
      "noSource": "No good copy can be read right now.",
      "targetDown": "The storage node that should receive it did not answer.",
      "conflict": "Its state has changed in the meantime. Refresh and try again.",
      "planRunning": "Another rebalance is running or paused. Finish or cancel it first."
    },
    "impact": {
      "toMove": "To move",
      "toMoveValue_one": "{{bytes}} in {{count, number}} shard",
      "toMoveValue_other": "{{bytes}} in {{count, number}} shards",
      "freeElsewhere": "Free elsewhere",
      "noSpace": "There is less free space elsewhere than this drain has to move. It would stop part of the way. Add storage nodes first.",
      "stillToRepair": "Still to repair",
      "stillToRepairValue_one": "{{count, number}} extent. Repair starts now instead of waiting.",
      "stillToRepairValue_other": "{{count, number}} extents. Repair starts now instead of waiting.",
      "stillToRepairStarted_one": "{{count, number}} extent. Repair has already started, and retiring does not make it faster.",
      "stillToRepairStarted_other": "{{count, number}} extents. Repair has already started, and retiring does not make it faster."
    },
    "nodeActions": {
      "drain": "Drain",
      "cancelDrain": "Cancel drain",
      "returnToService": "Return to service",
      "retire": "Retire",
      "actionsFor": "Actions for storage node {{host}}",
      "drainTitle": "Drain storage node {{host}}?",
      "drainMessage": "PepperX moves everything on {{host}} to other storage nodes. Reads and writes keep working. No data is deleted until its new copy has been checked.",
      "drainDetail": "You can cancel at any time. What has moved stays where it is.",
      "drainConfirm": "Drain storage node",
      "drainBlocked": "This drain could not finish:",
      "drainUnblock": "Add a storage node on another host, or lower the policy, and try again.",
      "drainStarted": "Draining {{host}} has started.",
      "cancelDrainTitle": "Stop draining {{host}}?",
      "cancelDrainMessage": "{{host}} takes new data again. What has already moved stays on the other storage nodes.",
      "cancelDrainConfirm": "Stop draining",
      "drainCancelled": "{{host}} is no longer draining.",
      "returnTitle": "Return {{host}} to service?",
      "returnMessage": "{{host}} takes new data again. It starts empty; run a rebalance to move existing data onto it.",
      "returned": "{{host}} is back in service.",
      "retireTitle": "Retire storage node {{host}}?",
      "retireDrained": "{{host}} holds no data. Retiring removes it from the cluster for good, and its ID cannot join again. You can stop its process afterwards.",
      "retireDown": "{{host}} is down. Retiring gives up on it: PepperX never reads its disks again, and if the machine returns, it is refused.",
      "retireLoss_one": "{{count, number}} extent ({{bytes}}) exists only on {{host}}. Retiring it loses that data for good. If the disks can be recovered, start {{host}} again instead.",
      "retireLoss_other": "{{count, number}} extents ({{bytes}}) exist only on {{host}}. Retiring it loses them for good. If the disks can be recovered, start {{host}} again instead.",
      "retireLossAfter": "The objects stay listed, and reading them fails, until they are deleted or written again.",
      "retireType": "Type {{host}} to confirm",
      "retireConfirm": "Retire storage node",
      "retireLossConfirm": "Retire and lose data",
      "retired": "{{host}} has been retired.",
      "offOnlyNode": "This is the only storage node.",
      "offDown": "It is down, so nothing can be moved off it. Retire it if it will not come back.",
      "offNotDrained": "Drain it first.",
      "offDraining": "Wait until the drain ends.",
      "drainedCard": "Every shard has been moved. You can retire this storage node.",
      "drainProgress": "{{moved}} of {{total}} moved. {{left}} left."
    },
    "volumeActions": {
      "actionsFor": "Actions for volume {{volume}} on {{host}}",
      "drainTitle": "Drain volume {{volume}} on {{host}}?",
      "drainMessage": "PepperX moves everything on this volume to other volumes. Reads and writes keep working. No data is deleted until its new copy has been checked.",
      "drainConfirm": "Drain volume",
      "drainUnblock": "Add space on another host, or lower the policy, and try again.",
      "drainStarted": "Draining {{volume}} on {{host}} has started.",
      "cancelDrainTitle": "Stop draining {{volume}} on {{host}}?",
      "cancelDrainMessage": "The volume takes new data again. What has already moved stays where it is.",
      "drainCancelled": "{{volume}} on {{host}} is no longer draining.",
      "returnTitle": "Return {{volume}} on {{host}} to service?",
      "returnMessage": "The volume takes new data again. It starts empty; run a rebalance to move existing data onto it.",
      "returned": "{{volume}} on {{host}} is back in service.",
      "retireTitle": "Retire volume {{volume}} on {{host}}?",
      "retireDrained": "This volume holds no data. Retiring removes it from the cluster for good. You can take the disk out afterwards.",
      "retireOffline": "This volume is offline. Retiring gives up on it: PepperX never reads it again.",
      "retireLoss_one": "{{count, number}} extent ({{bytes}}) exists only on this volume. Retiring it loses that data for good. If the disk can be recovered, bring it back instead.",
      "retireLoss_other": "{{count, number}} extents ({{bytes}}) exist only on this volume. Retiring it loses them for good. If the disk can be recovered, bring it back instead.",
      "retireConfirm": "Retire volume",
      "retired": "{{volume}} on {{host}} has been retired.",
      "offOnlyVolume": "This is the only volume."
    },
    "rebalance": {
      "title": "Rebalance",
      "subtitle": "Move data so that every volume is about equally full.",
      "fullest": "Fullest volume",
      "emptiest": "Emptiest volume",
      "tolerance": "Allowed spread",
      "toleranceHint": "A volume may be this far above or below the average before data is moved. 1 to 50.",
      "change": "Change",
      "newDryRun": "New dry run",
      "dryRunTitle": "New dry run",
      "dryRunMessage": "PepperX works out which data to move and shows you the plan. Nothing moves until you execute the plan.",
      "dryRunConfirm": "Create dry run",
      "plan": "Plan",
      "toMove": "To move",
      "moved": "Moved",
      "moves": "Moves",
      "created": "Created",
      "state": {
        "Planning": "Planning",
        "Ready": "Dry run",
        "Running": "Running",
        "Paused": "Paused",
        "Completed": "Completed",
        "Cancelled": "Cancelled",
        "Failed": "Failed"
      },
      "stateText": {
        "Planning": "Working out which data to move. Nothing is moved yet.",
        "Ready": "Nothing has been moved. Created {{when}} from the state of the cluster at that time.",
        "Running": "Moving data. Reads and writes keep working.",
        "Paused": "Paused. What has moved stays where it is.",
        "Completed": "Finished {{when}}.",
        "Cancelled": "Cancelled {{when}}. What had moved stays where it is.",
        "Failed": "Stopped {{when}}. What had moved stays where it is, and the rest is where it was."
      },
      "balancedTitle": "Already balanced",
      "balanced": "Every volume is within {{percent}} of the average. There is nothing to move.",
      "before": "Before",
      "after": "After",
      "from": "From",
      "to": "To",
      "size": "Size",
      "moveState": {
        "Pending": "Planned",
        "Running": "Moving",
        "Completed": "Moved",
        "Failed": "Failed",
        "Skipped": "Skipped"
      },
      "skippedHint": "The data was deleted or had already moved.",
      "execute": "Execute",
      "executeTitle": "Move {{bytes}}?",
      "executeMessage_one": "PepperX copies {{count, number}} extent to its new volume, checks the copy, and only then deletes the old one. Reads and writes keep working, and may be slower while it runs.",
      "executeMessage_other": "PepperX copies {{count, number}} extents to their new volumes, checks each copy, and only then deletes the old one. Reads and writes keep working, and may be slower while it runs.",
      "executeDetail": "You can pause or cancel at any time. What has moved stays where it is.",
      "started": "The rebalance has started.",
      "pause": "Pause",
      "paused": "The rebalance is paused.",
      "resume": "Resume",
      "resumed": "The rebalance is running again.",
      "cancelTitle": "Cancel this rebalance?",
      "cancelMessage": "What has moved stays where it is. Nothing else will move. A cancelled plan cannot be resumed.",
      "cancelConfirm": "Cancel rebalance",
      "cancelled": "The rebalance was cancelled.",
      "discard": "Discard",
      "discardTitle": "Discard this dry run?",
      "discardMessage": "Nothing has been moved, and nothing will be.",
      "discarded": "The dry run was discarded.",
      "retryFailed": "Retry failed moves",
      "failedBanner_one": "{{count, number}} move failed. That data is still where it was, with full protection.",
      "failedBanner_other": "{{count, number}} moves failed. That data is still where it was, with full protection.",
      "emptyTitle": "No plans yet",
      "empty": "Create a dry run to see whether moving data would even out your volumes.",
      "oneVolumeTitle": "Nothing to balance",
      "oneVolume": "This cluster has one volume. Rebalancing needs at least two.",
      "notFoundTitle": "Plan not found",
      "notFound": "No rebalance plan has the ID {{id}}.",
      "back": "Back to Rebalance",
      "fill": "Fill of volumes",
      "fillRange": "{{min}} to {{max}}",
      "fillHelp": "The emptiest and the fullest volume, now and after the plan has run.",
      "old": "This dry run is {{age}} old. Moves that no longer make sense are skipped. Create a new one for exact numbers."
    },
    "unknownFiles": {
      "title": "Files without a record",
      "message_one": "{{count, number}} file ({{bytes}}) on your storage nodes is not in the database.",
      "message_other": "{{count, number}} files ({{bytes}}) on your storage nodes are not in the database.",
      "restored": "Was the database restored from a backup? Then these files can be objects written after that backup. Bring them back first: run Repair under Rebuild the database from storage.",
      "openCapacity": "Open Capacity",
      "leftover": "Otherwise they are leftovers of writes that a database failure interrupted, and can be deleted.",
      "type": "Type {{word}} to confirm",
      "confirm": "Delete files",
      "size": "Size",
      "started": "Deleting files without a record has started.",
      "subtitle": "Files on storage nodes that the database does not know.",
      "storageNode": "Storage node",
      "allNodes": "All storage nodes",
      "volume": "Volume",
      "extent": "Extent",
      "lastWrite": "Last written",
      "olderThan": "Not changed for at least (hours)",
      "olderThanHint": "{{min, number}} to 87,600.",
      "matching_one": "{{count, number}} file matches.",
      "matching_other": "{{count, number}} files match.",
      "searching": "Looking for files…",
      "running": "Files are already being deleted. Wait for that job or cancel it."
    }
  },
  "containers": {
    "protection": "Protection",
    "policy": "Protection policy",
    "policyDefault": "Cluster default",
    "policyDefaultNamed": "Cluster default ({{name}}, {{layout}})",
    "policyOption": "{{name}} ({{layout}})",
    "policyOptionOff": "{{name}} ({{reason}})",
    "policyUnavailable": "Not available right now",
    "policyNotOffered": "{{name}} (no longer offered)",
    "policyTenantNone": "Your data is protected by the cluster's default policy.",
    "policyTenantHint": "Applies to new data. Ask a system administrator to re-protect data already stored.",
    "policyChanged": "{{container}} uses {{policy}} for new data.",
    "policyChangedReprotecting": "{{container}} uses {{policy}}. Re-protecting its stored data has started.",
    "volatile": "Volatile: may be lost when a storage node restarts",
    "volatileHint": "Allows storage nodes that keep data in memory. Only for data that you can rebuild.",
    "volatileTitle": "Make {{container}} volatile?",
    "volatileMessage": "Data in this container may then be lost whenever a storage node restarts, without warning.",
    "volatileConfirm": "Make volatile",
    "volatileBadge": "Volatile"
  },
  "home": {
    "cluster": "Cluster",
    "clusterControllers_one": "{{count, number}} controller",
    "clusterControllers_other": "{{count, number}} controllers",
    "clusterInProcess": "Storage node in process",
    "clusterStorageNodes": "{{healthy, number}} of {{total, number}} storage nodes healthy",
    "bannerNodeDown": "{{host}} is down. Data that has other copies is served from them.",
    "bannerNodesDown_one": "{{count, number}} storage node is down. Data that has other copies is served from them.",
    "bannerNodesDown_other": "{{count, number}} storage nodes are down. Data that has other copies is served from them.",
    "bannerOpen": "Open Storage",
    "attentionSuspect": "Storage node {{host}} is not answering.",
    "attentionStillDown": "{{host}} is still down. All its data has been copied elsewhere; you can retire it.",
    "attentionVolumeFull": "Volume {{volume}} on {{host}} is {{percent}} full.",
    "attentionVolumeDrained": "Volume {{volume}} on {{host}} had too many errors and is being emptied. Replace the disk.",
    "attentionDegraded_one": "{{count, number}} extent has fewer copies than its policy asks.",
    "attentionDegraded_other": "{{count, number}} extents have fewer copies than their policy asks.",
    "attentionJobs_one": "{{count, number}} storage job failed.",
    "attentionJobs_other": "{{count, number}} storage jobs failed.",
    "attentionMismatch": "Some storage nodes refuse requests because of their version or cluster key.",
    "attentionVolumeFailed": "Volume {{volume}} on {{host}} has failed."
  },
  "capacity": {
    "usedOnDisk": "Used on disk",
    "usedOnDiskNote": "with all copies and shards",
    "clusterMoved": "Controllers and storage nodes are on the Cluster page.",
    "rehydrateNodeDown": "{{host}} is down. Extents that exist only there would be dropped from the database. Wait until it is back."
  },
  "settings": {
    "distributed": "Storage nodes",
    "distributedHintCard": "How this controller talks to storage nodes and when it repairs data.",
    "distributedPerController": "These settings are this controller's. Change them on every controller.",
    "distributedSaved": "Storage node settings saved.",
    "distributedGroup": {
      "connection": "Connection",
      "detection": "Failure detection",
      "background": "Background work"
    },
    "clusterKeySet": "Set",
    "clusterKeyNotSet": "Not set",
    "inProcessPaths": "Data directories",
    "distributedField": {
      "Seeds": "Seeds",
      "ClusterKey": "Cluster key",
      "WriteTimeoutMs": "Write timeout (ms)",
      "StorageNodeHealthIntervalSeconds": "Check every (seconds)",
      "StorageNodeSuspectAfterSeconds": "Not answering after (seconds)",
      "StorageNodeDownAfterSeconds": "Down after (seconds)",
      "RepairDelaySeconds": "Start repair after (seconds)",
      "RunBackgroundJobs": "Run background jobs on this controller",
      "RepairConcurrency": "Repairs at once",
      "RepairBytesPerSecond": "Repair speed limit (MiB per second)",
      "RebalanceTolerancePercent": "Allowed spread (%)",
      "OrphanGraceSeconds": "Report files without a record after (hours)",
      "HedgeAfterMs": "Second request after (ms)",
      "VolumeErrorLimit": "Drain a volume after (errors)"
    },
    "distributedHint": {
      "Seeds": "Host names or addresses of storage nodes, one per line. A name that resolves to several addresses adds each. With none, this controller keeps data itself.",
      "ClusterKey": "Shared by every controller and storage node. Change it in the settings file or the environment; docs/STORAGE.md has the order.",
      "WriteTimeoutMs": "How long a write waits for a storage node before it counts as failed. 1,000 to 600,000.",
      "StorageNodeHealthIntervalSeconds": "1 to 60.",
      "StorageNodeSuspectAfterSeconds": "Reads and writes then avoid the storage node. 5 to 600.",
      "StorageNodeDownAfterSeconds": "Its data then counts as missing. 10 to 3,600.",
      "RepairDelaySeconds": "Counted from the moment a storage node is down, so that a reboot does not start copying data. 0 to 86,400.",
      "RunBackgroundJobs": "Repairs, drains, and rebalancing need at least one controller with this on.",
      "RepairConcurrency": "Extents repaired at the same time on this controller. 1 to 256.",
      "RepairBytesPerSecond": "Also limits drains and rebalancing. 1 to 10,240.",
      "RebalanceTolerancePercent": "How far from the average a volume may be before a rebalance moves data. 1 to 50.",
      "OrphanGraceSeconds": "Files that are not in the database are counted on the Storage page once they are this old. 1 to 720.",
      "HedgeAfterMs": "If a read has not started after this time, another copy is asked as well. 0 turns it off. 0 to 10,000.",
      "VolumeErrorLimit": "A volume with more damaged or unreadable files than this is emptied and marked for replacement. 1 to 10,000."
    },
    "distributedError": {
      "range": "Enter a number between {{min, number}} and {{max, number}}.",
      "order": "Down must come later than not answering.",
      "seedsEmpty": "Removing the last seed needs the settings file and a restart."
    }
  },
  "observability": {
    "dashboard": {
      "cluster": "PepperX cluster",
      "storageNodes": "PepperX storage nodes"
    },
    "dashboardHint": {
      "cluster": "Controllers and storage nodes by state, data at risk, repair, and capacity by zone. Start here when something is wrong.",
      "storageNodes": "Each storage node and volume: speed, sync times, errors, and integrity checks."
    }
  },
  "backups": {
    "protectionHint": "Backups are stored with the same protection as the data."
  }
}
```

Which key goes where, when the name does not say it:

| Key | Use |
|---|---|
| `storage.verdict.DegradedNodes`, `storage.verdictText.DegradedNodes` | `Status` is `Degraded` and `Extents.Degraded` is 0 |
| `storage.verdict.DegradedVolumes`, `storage.verdictText.DegradedVolumes` | The same, when no storage node is suspect or down |
| `storage.verdict.Unknown` | `/health` failed |
| `storage.policies.layoutHost`, `survivesHost`, `needsHost`, and their Rack and Zone forms | Chosen by `FailureDomainLevel`. The number in `needs*` is copies, or data plus parity shards |
| `storage.policies.survivesShort*` | The Survives column of the table; the long forms are for the form and the container dialog |
| `storage.jobs.name.*` | `Repair` jobs by `Reason`; `Drain` by whether a volume, a storage node, or nothing is set; `Reprotect` by whether a container is set; the rest by `Kind`. `storage.jobs.name.Repair` is for a `Reason` the dashboard does not know |
| `storage.jobs.waiting` | A `Queued` job with `Attempts` above 0 |
| `storage.reason.noSpace`, `noSource`, `targetDown` | `ErrorCode` `InsufficientStorage`, `SourceUnavailable`, `Unavailable` |
| `storage.nodeActions.drainDetail` | Also below the volume drain message |
| `home.bannerNodeDown` | Exactly one storage node down; otherwise `home.bannerNodesDown` |
| `cluster.add.single*` | The steps for an in-process storage node, in the order stop, start, switch, more, policy |

### Changed keys

Existing keys with new English text. Update all six languages. Other strings that say "node" for a controller change with ST21.6.

```json
{
  "connect.errorUnreachable": "Could not reach that server. Check the URL and that the controller is running.",
  "connect.errorNotPepperX": "That URL responded, but it is not a PepperX controller.",
  "errors.unreachable": "The controller is not responding.",
  "home.subtitle": "Current state of this controller and the traffic it is serving.",
  "home.attentionDeadNode": "Controller {{id}} has not sent a heartbeat in {{age}}.",
  "capacity.subtitle": "How much is stored, and how much more fits.",
  "capacity.storageFree": "Space left",
  "capacity.rehydrateTitle": "Rebuild the database from storage",
  "capacity.rehydrateHint": "Compares the metadata database with what the storage nodes hold. Verify only reports differences. Repair fixes them. Rebuild replaces the database's object records with what is found in storage.",
  "capacity.rehydrateMemory": "This compares the database with storage nodes. Memory mode has no database, so it does not apply here.",
  "cache.memoryMode": "This controller runs in Memory mode, so every value already lives in memory and there is no extent cache to tune. The container cache applies in Durable mode only.",
  "clients.durableText": "Every write is persisted: objects to storage nodes and their records to PostgreSQL, structured values as snapshots. Clients see the same commands as in Memory mode, and data survives restarts.",
  "settings.toMemoryWarning": "Switching to Memory mode starts the controller empty at the next restart. The data in PostgreSQL and on storage nodes is not loaded, and nothing written in Memory mode persists.",
  "observability.collectorDesc": "OTLP ingest endpoint that controllers and storage nodes push telemetry to. Not a browsable UI.",
  "analytics.charts.diskNodeHelp": "The volumes of this storage node.",
  "analytics.charts.diskAllHelp": "The sum of used and free over every storage node, with all copies and shards.",
  "analytics.charts.allNodes": "All storage nodes"
}
```

Remove `capacity.clusterNodes`, `capacity.lastHeartbeat`, and `capacity.singleNode` once the table has moved. Keep `capacity.alive` and `capacity.dead`, which Cluster uses.

### Warden keys

```json
{
  "nav": {
    "cluster": "Cluster",
    "storageOverview": "Overview",
    "storageVolumes": "Volumes",
    "storagePolicies": "Policies",
    "storageJobs": "Jobs",
    "storageRebalance": "Rebalance",
    "section": {
      "storage": "Storage"
    }
  },
  "nodePages": {
    "clusterNote": "The controllers and storage nodes behind Warden, across every tenant. To stop client traffic to a controller, use the Proxy page:",
    "storageNote": "Storage is shared by every tenant. Changes here affect all of them.",
    "proxyLink": "Proxy"
  },
  "policies": {
    "publishedTo": "Published to",
    "notPublished": "Not published",
    "allTenants": "All tenants",
    "tenants_one": "{{count, number}} tenant",
    "tenants_other": "{{count, number}} tenants",
    "publish": "Publish to tenants",
    "publishTitle": "Publish {{name}} to tenants",
    "publishMessage": "Tenants you choose can use this policy for their containers.",
    "allTenantsOption": "All tenants, including new ones",
    "chosenTenants": "Chosen tenants",
    "searchTenants": "Search tenants",
    "chooseOne": "Choose at least one tenant, or choose Not published.",
    "unpublishHint": "Containers that already use the policy keep it when you stop publishing it.",
    "saved": "Publishing of {{name}} saved."
  },
  "pages": {
    "proxy": {
      "summary": "Controllers behind Warden, and the Warden replicas sharing its database. System administrators only.",
      "nodes": "Controllers",
      "nodesHelp": "Health and drain state as Warden's proxy sees them. A draining controller finishes its requests and takes no new ones; drains apply on every replica. Storage nodes are not listed: the proxy never sends clients to them.",
      "noNodes": "No controllers resolve from the controller host name.",
      "detailsTitle": "Controller {{node}}",
      "clusterLink": "See storage nodes on the Cluster page"
    }
  },
  "confirm": {
    "drainTitle": "Drain controller?",
    "drainMessage": "{{node}} stops receiving new requests and connections. Requests in flight complete. No data moves.",
    "undrainTitle": "Resume controller?"
  },
  "tour": {
    "groups": {
      "system": "The cluster behind Warden (its controllers, storage nodes, and whether data is safe), one controller's capacity, client connections, and settings, Warden itself, and an explorer to call the API directly."
    }
  },
  "enum": {
    "auditEvent": {
      "containerPolicyChanged": "Protection policy changed",
      "protectionPolicyPublished": "Protection policy published",
      "storageNodeStateChanged": "Storage node state changed"
    }
  }
}
```

## Six languages

English is the source. Every key exists in `en`, `es`, `fr`, `de`, `ja`, and `zh` in the same commit; `npm run i18n:check` in Warden and the catalog test in the node dashboard fail otherwise.

**Sentences are whole.** The three failure-domain levels have separate keys (`survivesHost`, `survivesRack`, `survivesZone`) instead of `{{level}}` in one sentence, because Spanish, French, and German need a different article and gender for each.
The same holds for storage node and volume dialogs: two sets of keys, not one set with a noun slotted in. Add further sentences the same way.

**Plurals.** Only one number in a key is plural (`count`). Where a sentence has two numbers, the second is written so that it reads the same for one and for many ("5 available"). Japanese and Chinese need only `_other`. Spanish and French also use the `_many`
form for round millions; give it the text of `_other`.

**Placeholders that are names** (`{{host}}`, `{{volume}}`, `{{policy}}`) are inserted as typed by the operator. Put them where a case ending or article is not needed. Japanese puts them in 「」 where they open a sentence.

**Lists** (`{{hosts}}`, `{{seeds}}`) are joined with the existing `list` formatter. Durations, bytes, and percentages arrive formatted; never put a unit in the translated text except where English does.

**Wire values are not shown.** States, health, verdicts, kinds, and reasons are maps keyed by the value the API returns. An unknown value shows itself in a neutral `Badge`, so a newer controller does not break an older dashboard.

**Not translated:** Seeds, InProcessStorageNode, pepperx-storage, REST, RESP, S3, Grafana, and IDs. Tool output, log lines, Grafana titles, and alert text are English only, as they are today.

Terms. The existing catalogs already translate "drain" for Warden's proxy; keep the same verb, since both dialogs now say what is drained.

| English | es | fr | de | ja | zh |
|---|---|---|---|---|---|
| cluster | clúster | cluster | Cluster | クラスター | 集群 |
| controller | controlador | contrôleur | Controller | コントローラー | 控制器 |
| storage node | nodo de almacenamiento | nœud de stockage | Speicherknoten | ストレージノード | 存储节点 |
| in process | dentro del controlador | dans le contrôleur | im Controller | コントローラー内 | 控制器内置 |
| volume | volumen | volume | Volume | ボリューム | 卷 |
| protection policy | política de protección | politique de protection | Schutzrichtlinie | 保護ポリシー | 保护策略 |
| copy | copia | copie | Kopie | コピー | 副本 |
| erasure coding | codificación de borrado | codage à effacement | Erasure Coding | イレイジャーコーディング | 纠删码 |
| data shard | fragmento de datos | fragment de données | Daten-Shard | データシャード | 数据分片 |
| parity shard | fragmento de paridad | fragment de parité | Paritäts-Shard | パリティシャード | 校验分片 |
| zone, rack, host | zona, bastidor, host | zone, baie, hôte | Zone, Rack, Host | ゾーン、ラック、ホスト | 区域、机架、主机 |
| drain | drenar | drainer | entleeren | ドレイン | 排空 |
| retire | retirar | retirer | ausmustern | 廃止 | 退役 |
| repair | reparación | réparation | Reparatur | 修復 | 修复 |
| re-protect | volver a proteger | reprotéger | neu schützen | 再保護 | 重新保护 |
| rebalance | reequilibrar | rééquilibrer | neu verteilen | リバランス | 重新平衡 |
| dry run | simulación | simulation | Probelauf | ドライラン | 试运行 |
| integrity check | comprobación de integridad | contrôle d'intégrité | Integritätsprüfung | 整合性チェック | 完整性检查 |
| degraded | degradado | dégradé | beeinträchtigt | 冗長性低下 | 降级 |
| at risk | en riesgo | à risque | gefährdet | 消失のおそれ | 有风险 |
| volatile | volátil | volatil | flüchtig | 揮発性 | 易失 |

**Room to grow.** German and French run 30 to 50 percent longer. State badges wrap under the name instead of widening the column; a storage node can carry two, such as Healthy and Draining. Action menus are 190 pixels wide, so the menu labels are the short ones
(`nodeActions.drain`), and the long ones belong to dialogs. The dialog button "Retire and lose data" must not be shortened in any language: it has to say that data is lost.

**Checks in UX validation.** Every page in all six, in the states Healthy, Unavailable, and refused drain, plus the `en-XA` and `ar-XB` pseudo-locales in Warden.

## Keyboard and accessibility

1. Every action works without a mouse. `DataTable` rows respond only to clicks, so the first cell holds a link or a button that does the same thing.
2. `ActionMenu` needs two repairs first, in both dashboards: Escape closes it and returns focus to its button, and the arrow keys, Home, and End move through the items. Disabled items stay focusable with `aria-disabled`, since their reason is the useful part. The reason is linked with `aria-describedby`; a `title`
   alone is not read reliably and does not exist on touch screens.
3. The menu button's label names the row: `nodeActions.actionsFor`, `volumeActions.actionsFor`.
4. State is always text. Color and the fill bar repeat it. The topology map is a nested list (`ul` of zones, `ul` of storage nodes), and each tile reads "host-c2, Down, 44% full".
5. Fill bars use `role="meter"` with `aria-valuenow` and `cluster.fillLabel`. Job progress uses `role="progressbar"` with `storage.progressLabel`.
6. Polling must not talk. Tables and bars are not live regions. The verdict block is one, and its text is replaced only when the verdict or the repair state changes, not when a count does.
7. Focus after a dialog goes back to the button that opened it. When that row is gone (a retired storage node), focus goes to the table's heading, or to the page title when a page button is gone; both have `tabindex="-1"`. A button that turns off while it works keeps the focus (`KeepFocusButton`).
8. A confirmation opens with focus on Cancel when it is `danger`, and in the typed field when there is one. `Enter` in that field confirms only when it matches.
9. A refusal inside a dialog is announced with `role="alert"`, and the confirming button is described by it.
10. The policy form is one `fieldset` per group, with `legend`; the scheme control is a radio group. The summary box is `aria-live="polite"`, updated 500 ms after the last change.
11. Tones come from existing variables, which meet 4.5 to 1 in both themes. The map and bars add no colors of their own.
12. Nothing relies on motion. The moving stripe on a running bar stops under `prefers-reduced-motion`.

## Narrow screens

Sizes to check: 1280, 768, and 390 pixels wide.

| Part | 768 | 390 |
|---|---|---|
| Sidebar | As today | Icons only, as today |
| Metric cards | Two columns | One column. On Storage > Overview the verdict comes first, then the cards. |
| Tables | Scroll sideways inside `.table-wrapper` | Same. Column order puts name, state, and fill first, so that what matters is visible before scrolling. |
| Topology map | Two zones per row | One zone per row, storage nodes as full-width tiles |
| Storage node page | Two columns | One column, in the order Drain or Repair, Capacity, Volumes, Details, Recent jobs |
| Fill before and after | Two bars side by side | One under the other |
| Page actions | In the header | Below the title, full width; at most two, the rest in an `ActionMenu` |
| Dialogs | Centered | Full width. Buttons stack, with the confirming one on top. |
| Section tabs | One row | Scrolls sideways; the active tab scrolls into view |

The page body never scrolls sideways. IDs and addresses break anywhere (`.break-all`).

## Grafana dashboards

Same conventions as the existing files: folder `PepperX`, title "PepperX - Name", refresh 30 s, last 6 hours, 24 columns, stat panels 4 high and 6 wide, graphs 8 high and 12 wide, datasource UIDs `prometheus`, `tempo`, `loki`. Every panel has a description written for someone who has never seen it.

Metric names below are the names ST15 gives them. Every controller reports the cluster-wide gauges from the same database, so panels take `max`, never `sum`, across controllers.

### Variables

| Variable | Label | Query | On |
|---|---|---|---|
| `role` | Role | `Controller`, `StorageNode`, All | `pepperx-overview`, `pepperx-runtime`, `pepperx-logs` |
| `instance` | Instance | `label_values(pepperx_storagenode_requests, service_instance_id)` | `pepperx-storage-nodes` |
| `instance` | Instance | As today | All others |

The plan asks for role and node variables on every dashboard. Only three have data from both roles; on the HTTP, RESP, S3, MCP, and WebSocket dashboards the role would always be `Controller`.

### PepperX - Cluster (`pepperx-cluster.json`, new)

| Row | Panel | Type | Query | Description |
|---|---|---|---|---|
| Now | Controllers alive | stat | `max by (pepperx_state) (pepperx_cluster_controllers)` | Controllers with a recent heartbeat. |
| Now | Storage nodes healthy | stat | `max(pepperx_cluster_storage_nodes{pepperx_state="Healthy"})` | Storage nodes that answer and take new data. |
| Now | Extents at risk | stat, red above 0 | `max(pepperx_extents_at_risk)` | Readable, with fewer shards than the policy asks, and one more failure would lose them. Policies that keep 1 copy on purpose are not counted. |
| Now | Extents unavailable | stat, red above 0 | `max(pepperx_extents_unavailable)` | Cannot be read right now. |
| Storage nodes | Storage node states | state timeline, 24 wide | `max by (pepperx_storage_node_host, pepperx_state) (pepperx_cluster_storage_node_state) == 1` | One line per storage node, in the states of the Cluster page. |
| Data | Degraded, at risk, unavailable | time series | The three `pepperx_extents_*` gauges | Should return to 0 after a failure. A flat line above 0 means that repair cannot proceed: see the Storage page. |
| Data | Repair left, by priority | stacked time series | `max by (pepperx_priority) (pepperx_repair_queue_items)` | Shards waiting for repair. Priority 0 can lose nothing more and goes first. |
| Data | Repair speed | time series | `sum(rate(pepperx_storage_job_bytes{pepperx_kind="Repair"}[$__rate_interval]))` | Limited by the repair speed limit in Settings. |
| Data | Rebalance left | time series | `max(pepperx_rebalance_bytes_remaining)` | Bytes that the running plan still has to move. |
| Capacity | Fill by zone | bar gauge | `max by (pepperx_zone) (pepperx_cluster_capacity_used_bytes) / max by (pepperx_zone) (pepperx_cluster_capacity_total_bytes)` | When one zone fills before the others, new data cannot be spread across zones. |
| Capacity | Used and total | time series | Same two gauges, summed by zone | With all copies and shards. |
| Jobs | Jobs by outcome | stacked bars | `sum by (pepperx_kind, pepperx_outcome) (increase(pepperx_storage_jobs[$__rate_interval]))` | Finished jobs. |

Dashboard links: PepperX - Storage nodes, PepperX - Storage.

### PepperX - Storage nodes (`pepperx-storage-nodes.json`, new)

| Row | Panel | Type | Query | Description |
|---|---|---|---|---|
| Slowest | Slowest storage nodes, write p99 | time series | `topk(5, histogram_quantile(0.99, sum by (le, service_instance_id) (rate(pepperx_storagenode_request_duration_bucket{pepperx_operation="put"}[$__rate_interval]))))` | One slow storage node may not slow clients: a write returns once enough copies are stored. Compare with Write p99 on PepperX - Storage. |
| Slowest | Storage nodes now | table | Write p99, read p99, fsync p99, requests, errors, fill, by `service_instance_id` and `host_name` | Click a row to filter this dashboard to it. |
| Disk | Fsync p99 by volume | time series | `histogram_quantile(0.99, sum by (le, host_name, pepperx_volume) (rate(pepperx_storagenode_fsync_duration_bucket{service_instance_id=~"$instance"}[$__rate_interval])))` | Time for the disk to confirm a write. High here: the disk is slow. Normal here while requests are slow: look at the network or the processor. |
| Disk | Volume fill | time series, lines at 85% and 95% | `pepperx_storagenode_volume_used_bytes / pepperx_storagenode_volume_total_bytes` | |
| Requests | Requests by operation | time series | `sum by (pepperx_operation) (rate(pepperx_storagenode_requests{...}[$__rate_interval]))` | |
| Requests | Bytes in and out | time series | `pepperx_storagenode_bytes_in`, `pepperx_storagenode_bytes_out` | Includes repair and rebalance traffic. |
| Requests | Errors by operation | time series | `pepperx_storagenode_requests{pepperx_status=~"5.."}` | |
| Integrity | Bytes checked | time series | `rate(pepperx_storagenode_scrub_bytes[...])` | The integrity check. |
| Integrity | Damaged or missing shards | stat | `sum(increase(pepperx_storagenode_scrub_errors[$__range]))` | Each one is rebuilt from a good copy when there is one. |
| Logs | Storage node logs | logs, 24 wide | `{service_name="PepperX.StorageNode", service_instance_id=~"$instance"}` | Empty for an in-process storage node: its lines are in the controller's log. |

In a single node, the storage node's metrics carry the controller's `service_instance_id`, so the same dashboard shows one line.

### PepperX - Storage (existing, extended)

A row "Write path" goes first, since that is where journey 7 starts, and a row "Read path" second; the existing panels follow. Capacity panels switch to the cluster gauges. Today they add up every controller's view of its own disk.

| Panel | Type | Query | Description |
|---|---|---|---|
| Write p99 | time series, exemplars on, link to Storage nodes | `histogram_quantile(0.99, sum by (le) (rate(pepperx_storage_operation_duration_bucket{pepperx_operation="put"}[$__rate_interval])))` | Dots are single writes. Click one to see its trace, with one span per storage node. |
| Write p99 by stage | time series | By `pepperx_stage` over `pepperx_storage_write_stage_duration_bucket` | `plan` and `commit`: the database. `encode`: the processor. `shard_write` and `quorum_wait`: storage nodes. |
| Degraded writes | time series | `sum(rate(pepperx_storage_degraded_writes[$__rate_interval]))` | Writes accepted with fewer copies than the policy asks, because storage nodes were missing. |
| Read p99 by stage | time series | By `pepperx_stage` over `pepperx_storage_read_stage_duration_bucket` | |
| Failovers and second requests | time series | `pepperx_storage_read_failovers`, `pepperx_storage_read_hedges` | Reads that another copy had to answer. |

### Traces

One trace per client write, with these spans: the request, `storage.write`, one child per stage, `storage.shard_write` for each copy or shard (attributes `pepperx.storage_node.id`, `pepperx.storage_node.host`, `pepperx.volume.id`, `pepperx.shard.index`), and under each the storage node's `shard.receive` and
`shard.fsync`. A shard write that finishes after the quorum stays in the trace, with `pepperx.after_quorum=true`, so that a slow storage node can be seen even when it did not slow the client. Keep slow writes when traces are sampled; otherwise the exemplar a person clicks may lead nowhere.

## Alerts

File `docker/grafana/provisioning/alerting/pepperx-rules.yaml`, folder `PepperX`, group `PepperX storage`, evaluated every 30 seconds. No data counts as OK forevery rule except the last, whose purpose is missing data. Queries must be silent in a healthy single node and in Memory mode. No contact point is provisioned: alerts show in Grafana, and
`TELEMETRY.md` explains how to send them somewhere.

`{{ host }}` and `{{ value }}` stand for Grafana's label and value templates. Each rule has the annotation `runbook_url`, pointing at the matching heading in `docs/STORAGE.md`, and links its dashboard panel.

| UID | Severity | Condition | For | Summary | Description |
|---|---|---|---|---|---|
| `pepperx-storage-node-down` | warning | `max by (pepperx_storage_node, pepperx_storage_node_host) (pepperx_cluster_storage_node_state{pepperx_state="Down"}) > 0` | 1 m | Storage node {{ host }} is down | It has not answered for over a minute. Data with other copies is still served. After the repair delay (10 minutes unless changed), PepperX starts rebuilding its data elsewhere. Bring it back, or retire it on the Cluster page if it will not return. |
| `pepperx-data-unavailable` | critical | `max(pepperx_extents_unavailable) > 0` | 1 m | {{ value }} extents cannot be read | Every storage node that holds them is down or damaged. Reads of these objects fail. Bring the storage nodes back first; do not retire them. The Storage page names them. |
| `pepperx-data-at-risk` | critical | `max(pepperx_extents_at_risk) > 0` | 2 m | {{ value }} extents would be lost by one more failure | They can still be read, but have fewer copies than their policy asks and can lose no more. Do not stop or restart any storage node until this is 0. If the number does not fall, the Storage page says what repair is waiting for. |
| `pepperx-repair-growing` | warning | Repair queue larger than 30 minutes ago, and not empty 30 minutes ago | 5 m | Repair is falling behind | {{ value }} shards are waiting, more than half an hour ago. Data is being damaged or lost faster than it is repaired, or repair is stuck. Check storage node states, then raise the repair speed limit in Settings if disks and network allow. |
| `pepperx-volume-full` | warning | `pepperx_storagenode_volume_used_bytes{pepperx_backend="Disk"} / pepperx_storagenode_volume_total_bytes{pepperx_backend="Disk"} > 0.85` | 10 m | A volume on {{ host }} is {{ value }} full | New data goes to emptier volumes while there are any. When all are full, writes are refused. Add storage nodes and run a rebalance, or delete data. |
| `pepperx-fsync-slow` | warning | p99 of `pepperx_storagenode_fsync_duration_bucket` over 5 minutes above 0.1, at 1 write a second or more | 10 m | Slow disk on {{ host }} | One percent of writes wait {{ value }} or longer for this disk. Often a failing disk, a full write cache, or another program on the same disk. If it stays slow, drain the volume. |
| `pepperx-file-check-failing` | warning | 3 or more `pepperx_storage_inventory_comparisons{pepperx_outcome="failed"}` and none completed in 24 hours | 10 m | The check for files without a record is failing | PepperX cannot compare the files on storage nodes with the database. No data is at risk, but leftover files are not noticed. The controllers' logs say why. |
| `pepperx-version-mismatch` | warning | `max(pepperx_cluster_protocol_mismatch) > 0` | 15 m | Controllers and storage nodes run versions that do not work together | Some requests between them are refused. Update all of them to the same release. The Cluster page marks the hosts. |
| `pepperx-metrics-stopped` | critical | `count(last_over_time(pepperx_cluster_controllers[6h])) unless count(pepperx_cluster_controllers)` | 2 m | PepperX metrics stopped | No controller has reported for over two minutes. Either every controller is down, or telemetry was turned off or cannot reach the collector. In a single-node deployment this is the alert for PepperX being down. |

Notes for whoever writes the rules:

- **Down stays down.** A storage node keeps the state `Down` while its data is repaired, so the first rule does not resolve itself in the middle of an outage. Retired storage nodes must not report the gauge.
- **Repair backlog.** Compare `sum(max by (pepperx_priority) (pepperx_repair_queue_items))` with itself at `offset 30m`, and require the older value above 0. A plain `delta` over 30 minutes fires on every lost storage node, when the queue jumps from 0 and then shrinks as it should.
- **Version mismatch** waits 15 minutes so that a rolling update does not fire it.
- **The first rule within five minutes.** 60 seconds to Down, up to 60 for the metric export, 15 for the scrape, 60 of waiting, 30 for evaluation: 3 minutes 45 seconds at worst.

## Data the pages need

`DX.md` covers most of what the pages show. What it does not give, most important first. "Without it" says what the page does until the field exists; nothing here justifies showing a guess.

| # | Need | Where it is used | Proposed | Without it |
|---|---|---|---|---|
| A1 | Why repair is not moving although it is not paused | Overview, storage node page, jobs | `StorageHealth.Repair.BlockedReason` (`PolicyUnsatisfiable`, `InsufficientStorage`, `SourceUnavailable`) with the `Context` that `PolicyUnsatisfiable` has | A bar that stands still with no explanation |
| A2 | Codes beside English errors | Jobs, moves, storage nodes, volumes | `ErrorCode` beside `Error` on `StorageJob` and `RebalanceMove`, with `Context`; `LastErrorCode` beside `LastError` on `StorageNode` (values of `StorageNodeErrorEnum`). Built so; a volume has `Health` as its code, and its `LastError` is the text of the operating system | English text in five languages, and no version or key badge |
| A3 | Numbers for data loss | Retire dialogs | `Context` on `DataLossConfirmationRequired`: `UnrebuiltShards`, `LostExtents`, `LostBytes` | The server's English message |
| A4 | Extents that do not match their policy yet | Policies, container, journey 2 | `OutdatedExtentCount` on `ProtectionPolicy` and `ContainerProtection` | Nobody can see that a policy was raised without re-protecting |
| A5 | Size of what a policy protects | Policy dialog, space needed | `ExtentBytes` (stored by clients, before copies) on `ProtectionPolicy`; `ExtentCount` and `ExtentBytes` on `ContainerProtection` | The box names the number of extents and no space |
| A6 | Publishing to tenants | Warden policies, container form | Management API: `GET`, `PUT /v1.0/protection-policies/{policyId}/publication` with `{ scope: "none" \| "all" \| "tenants", tenantIds }`; `GET /v1.0/tenants/{tenantId}/protection-policies`, paged, with `name`, the scheme fields, `failureDomainLevel`, `storageOverhead`, `isDefault`, `available` | Tenants cannot choose at all |
| A7 | Nearly full volumes | Volumes, Home, Rebalance, alert link | `GET /volumes?minFillPercent=`, and an ordering by fill | Home and the Rebalance page would have to read every volume |
| A8 | Who drained a volume | Volumes, Home | `DrainReason` (`Operator`, `Errors`) on `StorageVolume` | A disk that should be replaced looks like routine work |
| A9 | At-risk and unavailable bytes | Verdict text | `Extents.AtRiskBytes`, `Extents.UnavailableBytes` beside `DegradedBytes` | The text leaves out the size for those two |
| A10 | Does `Reprotect` with `IsDefault: true` reach containers that follow the default? | Make default dialog | Yes: it covers every extent whose container resolves to the policy after the change | The checkbox would promise too much |
| A11 | Keeping a damaged upgrade from being stuck | Journey 6 | `--yes` and `--skip-damaged` on `convert-storage` | One damaged file blocks the upgrade |

## Changes to the plan

The plan was not edited. Rows marked DX also ask for a change in `DX.md`.

| Where | Old text | New text | Reason |
|---|---|---|---|
| Admin API, after the route table | "The node dashboard gains a **Storage** area (topology map by domain, nodes, volumes, policies, health, jobs, rebalance, migration)." | "The node dashboard gains a **Cluster** page (controllers and storage nodes, with their actions) and a **Storage** area (overview with health and a topology map, volumes, policies, jobs, rebalance)." | U1, U2 |
| ST17.2 | "Storage overview (topology by domain, health, capacity), Nodes, Volumes, Policies, Jobs, Rebalance, Migration pages; container policy selector." | "Storage overview (verdict, topology by domain, capacity, integrity check, files without a record), Volumes, Policies, Jobs, and Rebalance pages; container policy selector. Storage nodes are on the Cluster page (ST24.2)." | U1, U2. Conversion is offline (D9), so there is nothing for a Migration page to show |
| ST17, new item | (none) | "ST17.5 Shared components: `ConfirmModal` takes `children`; `ActionMenu` closes on Escape, moves with the arrow keys, and shows why an item is off." | Both dashboards' row actions depend on them |
| ST24.2 | "Home shows degraded-data and down-node banners." | "Home shows at most one storage banner: data unavailable, data at risk, or a storage node down. Everything else is a line under Needs attention." | Three banners at once hide the worst one |
| ST24.3 | "`system/proxy` gains a node-type column and shows storage nodes (read-only; Switchboard never routes to them); a system **Storage** page mirrors ST17 for global administrators" | "`system/proxy` lists controllers only and links to a new **Cluster** page; **Cluster** and **Storage** entries mirror ST17 and ST24.2 for global administrators" | U11 |
| ST18.1 | "(system administrator only, except policy listing and container policy assignment, which take a new tenant permission)" | "(system administrator only, except container protection, which takes Container Read and Update, limited to published policies)" | Agrees with `DX.md`; a second permission for one select would lock out container administrators |
| ST18.2 | "Publish policies to tenants; tenant policy selection; audit records for assignments." | Add: "Publishing is none, all tenants, or chosen tenants, through two management routes. Only system administrators may re-protect stored data or mark a container volatile." | A6, U12 |
| ST24.5 | "role and node variables on the existing PepperX dashboards" | "a role variable on the overview, runtime, and logs dashboards; the existing instance variable covers nodes" | The other dashboards have data from one role only |
| ST24.6 | "storage node Down, data with no redundancy left, repair backlog growing for 30 minutes, volume above 85% full, fsync p99 above 100 ms, orphan sweeper failing, controller and storage node protocol version mismatch" | "storage node Down; data unavailable; data below its policy with no redundancy left; repair backlog larger than 30 minutes before; volume above 85% full; fsync p99 above 100 ms; comparison of inventories with the database failing; protocol version mismatch; PepperX metrics stopped" | Unavailable is worse than at risk and had no alert. "Below its policy" keeps 1 copy policies silent. Only an alert on missing data can report a dead single node |
| Telemetry, labels | "No extent IDs, keys, container names, or node addresses on metrics; node identity lives on spans and in the dashboard." | "No extent IDs, keys, container names, or node addresses on metrics. Three labels name parts of the cluster, whose number is small and bounded: `pepperx_volume` on storage node volume metrics, `pepperx_zone` on capacity gauges, and `pepperx_storage_node` with `pepperx_storage_node_host` on the one health gauge that controllers report." | A storage node that is down sends no metrics of its own, so without the last label the alert cannot say which one it is. ST24.5 asks for charts per volume and per domain |
| Telemetry, gauges | "degraded extents and bytes, unavailable extents, repair queue depth by priority" | Add at-risk extents, controllers and storage nodes by state, and protocol mismatches | Alerts and the Cluster dashboard need them |
| Drain, rebalance, and backfill | "When nothing is left it becomes `Drained` and can be retired." | Add: "A storage node that is down can be retired without a drain. If extents would be lost, it has to be confirmed. Their objects stay listed and reads of them fail until they are deleted or written again." | U8; agrees with `DX.md`, and says what happens to the objects |
| Deletes, orphans, and garbage; ST8.3 | "is deleted, and counted. Unlike today's Disk report, which only reports, the distributed sweeper deletes" | Strike, as "Answers to the design review" and `DX.md` already do. Add: "The Storage overview counts these files, and a dialog lists and deletes them after a typed confirmation that first asks about a restored database." | U14 |
| ST14.2 | "Command-line tool: convert, verify, resume, report progress; delete old files only with an explicit flag." | Add: "prints a plan and asks before it starts (`--yes` without a terminal); lists damaged source files and exits with code 2; `--skip-damaged` gives them up" | Journey 6: one damaged file must not block an upgrade forever, nor be dropped in silence |
| Settings (DX) | `RepairBytesPerSecond` and the other live settings belong to each controller's file | No change to storage. The form says that it changes one controller | A person would expect a cluster-wide setting. The dashboard states the truth instead |
| Design reviews, journey 2 | "Grow to scale-out: add storage nodes, raise the policy, watch re-protection finish." | "Grow to scale-out: move the in-process storage node into its own container, add storage nodes, raise the policy, watch re-protection finish." | The first step is the one that can go wrong, and UX validation should walk it |
