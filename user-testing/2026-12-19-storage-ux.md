# Simulated user testing: storage in both dashboards, 2026-12-19

Items ST27.1 and ST21.5 of `archive/STORAGE_BACKEND_PLAN.md`. An operator who knows none of the code walks the journeys of
`design/storage/UX.md` on running processes, in the node dashboard and in the Warden dashboard. Findings of
`2026-12-19-storage-dx.md` are not repeated.

## Summary

- **The journeys that were walked can be completed**, with the exceptions below. Drain, retire, policies, re-protect, rebalance, and
  publishing to tenants work, and refusals name the policy with numbers.
- **Findings:** 0 Blocker, 6 Major, 21 Minor. None was fixed as part of this test; two were fixed by others meanwhile (UX-07, UX-19).
- **The weak place is a disk or storage node that fails in an unusual way**: for up to a minute the page says that all data is available
  while reads fail, a vanished disk takes its whole storage node down, and a full disk is shown as 0% full.
- **The two earlier reports are confirmed.** Tab can leave the publish dialog, but only while it saves (UX-08). Memory mode showed
  "Space left 0 B" (UX-07).

| ID | Severity | Surface | What |
|---|---|---|---|
| UX-01 | Major | Overview, Home | "All data is available" while reads fail, until a storage node counts as down |
| UX-02 | Major | Storage node, Cluster | One vanished disk takes the whole storage node down, and nothing names the disk |
| UX-03 | Major | Retire a volume | Following the dialog leaves a storage node that cannot start |
| UX-04 | Major | Overview, Jobs | After losing data nothing says which objects are lost, and the banner and the job never end |
| UX-05 | Major | Volumes, Home | A disk filled by other files shows 0%, Healthy, and no warning |
| UX-06 | Major | Settings | "Change them on every controller", but the dashboard cannot choose a controller |
| UX-07 to UX-27 | Minor | Several | See [Minor](#minor) |

## Setup

- macOS (arm64), commit `ab29d184`, exported with `git archive` and built in Release. Both dashboards as production builds, in headless
  Chromium. Commits up to `940554ff` came during the test. The code behind every Major finding was compared and is unchanged there;
  line numbers are from `ab29d184` and were looked up again for the Major findings.
- Two controllers, six storage nodes in three zones (one with two volumes), each volume a disk image of 200 or 320 MiB. One single node,
  one controller in Memory mode, one Warden in front of the two controllers.
- Repair delay shortened to 60 seconds. Not answering (15 s) and down (60 s) as shipped.

## Journeys

| Journey | Node dashboard | Warden dashboard |
|---|---|---|
| 1. Single node and its storage node | Pass | Not walked |
| 2. Grow and raise the policy | Pass for the steps shown, the notice, Edit, and Dismiss. The move itself was not done | Dialogs opened by the sweep |
| 3. A storage node stops, is repaired, returns | Pass, but UX-01, UX-02 | Same views, read only while healthy |
| 4. Drain, undrain, retire, add, rebalance | Pass, but UX-03, UX-04 | Dialogs opened, not executed by hand |
| 5. Policy for a container | Pass, with re-protect and its job | Pass as tenant administrator: none published, published, withdrawn |
| 6. Convert a legacy Disk deployment | Not covered | Not covered |
| 7. Find the slow storage node (Grafana) | Not covered | Not covered |
| Orphan purge, storage settings | Pass, but UX-06, UX-14 | Not walked |
| Memory mode | Pass, but UX-07 | Not applicable |
| Tenant viewer, forbidden pages | Not applicable | Pass: no Cluster or Storage in the menu, direct URLs say "Not allowed", containers are read-only |
| System, Proxy | Not applicable | Pass: draining a controller says that no data moves, and links to Cluster. The drain was not confirmed by hand |

Also seen and good: the data loss confirmation asks twice and empties the field, a wrong word does not confirm; "more than half of the
storage nodes are down", "no controller runs background jobs", and a wrong cluster key each get a plain sentence.

## Major

### UX-01: "All data is available" while reads fail

- **Tried:** A policy with 1 copy, 40 objects. Stopped the storage node `host-c2`, and read all objects through a controller without them in its cache.
- **Expected:** The page says that some data cannot be read at the moment.
- **Happened:** 20, 32, and 44 seconds after the stop, 5 of 40 reads failed with `503`. Overview said "All data is available, but a storage
  node is not answering. Every extent has all its copies or shards", Unavailable 0. Only after 60 seconds: "Some data cannot be read",
  5 extents.
- **Change:** Count volumes of storage nodes that are not answering as unreadable for this report. `IsReadable` excludes only `Down`
  (`src/PepperX.Core/Storage/Distributed/TopologyNode.cs:37`), and the count uses it (`src/PepperX.Core/Services/StorageHealthService.cs:181`).
  At the least, do not promise it in `dashboard/src/i18n/en.json:1966` and `:1987`, in all languages and in the Warden copy.

### UX-02: One vanished disk takes the whole storage node down, and nothing names the disk

- **Tried:** Unmounted one of the two volumes of `host-a1` by force. Repeated on a storage node with one volume.
- **Expected:** As `docs/STORAGE.md:368`: the volume is marked `Failed` and its shards are rebuilt at once. The storage node goes on.
- **Happened:** The storage node became Not answering, then Down, with its good disk. Last error: "The storage node at ... answered 500."
  Its log has no line about it, its own health route stays Healthy, and both volumes are still shown as Healthy. It recovers when
  the disk is mounted again.
- **Change:** `src/PepperX.StorageNode.Core/Volumes/DiskShardVolume.cs:36` and `:38`: `TotalSize` and `AvailableFreeSpace` throw, and only
  the constructor of `DriveInfo` is guarded (`Drive()`, `:235`). Catch it, and mark the volume Failed with a reason.
  `src/PepperX.StorageNode.Server/StorageNodeServer.cs:123` takes every `IOException` for a client that went away; log those of a volume as errors.

### UX-03: Following the retire dialog of a volume leaves a storage node that cannot start

- **Tried:** Drained and retired a volume. The dialog says "You can take the disk out afterwards." Took it out and restarted the storage node.
- **Expected:** It starts with the other volume.
- **Happened:** It refuses to start: "Volume '...' has no label, but this storage node also had volume vol_..., which is missing. Mount its
  disk, or set Initialize to true". Both suggestions are wrong here. It starts only when the path is taken out of its `Volumes` setting,
  which neither text says.
- **Change:** Dialog, `dashboard/src/i18n/en.json:2304`: "Take its path out of the storage node's Volumes setting before you take the disk
  out", in all languages and the Warden copy. Message, `src/PepperX.StorageNode.Core/Services/StorageNodeVolumes.cs:65` (line of `940554ff`):
  add "If that volume was retired, remove this path from Volumes".

### UX-04: After losing data nothing says which objects are lost, and the warning never ends

- **Tried:** Retired a storage node that was down, and confirmed the loss of 5 extents. Looked for what was lost.
- **Expected:** A list of the objects, or at least the containers, so that they can be restored or deleted.
- **Happened:** Home and Overview say "5 extents (610.4 KiB) are lost" for good. No page, filter, or list names an object or a
  container, and the Objects page shows no sign. The repair job stays at 96% as "No good copy can be read right now", cannot be canceled,
  and keeps the pages on "Work is in progress". After the container was deleted the verdict became Healthy within 12 seconds, but the
  job was still at 96.8% three minutes later.
- **Change:** List the affected objects, and link the list from the verdict (`dashboard/src/components/storage/Verdict.jsx`, text
  `dashboard/src/i18n/en.json:1983`) and from the job (`dashboard/src/components/storage/JobDialog.jsx`). This needs a route, since
  `CountExtentsAsync` (`src/PepperX.Core/Services/StorageHealthService.cs:181`) only counts. Let a repair whose rest is lost complete
  with that result.

### UX-05: A disk filled by other files shows 0%, Healthy, and no warning

- **Tried:** Filled the disk of a volume with a file that is not PepperX's, to 95% and then to 100%.
- **Expected:** The warning that comes from 85% on, on Home, Cluster, and Volumes.
- **Happened:** Cluster said "0%, 14.1 KiB of 320 MiB", Healthy, with 0.4 MiB free. "Fill at least 85%" found nothing, and Home had no
  line. The single node also said 0% of 3.6 TiB, with 1.7 TiB free. On one machine, where other programs share the disk, this is
  the usual way to run full, and then writes are refused (`docs/STORAGE.md`, "A full volume"; the refusal was not provoked here).
- **Change:** Compute the fill from what is free: `1 - FreeBytes / TotalBytes`
  (`src/PepperX.Core/Database/Postgresql/Implementations/PostgresqlStorageClusterMethods.cs:476` and
  `src/PepperX.Core/Services/StorageTopologyService.cs:471`). Show "used by other files" beside PepperX's share.

### UX-06: The dashboard cannot change storage settings on every controller

- **Tried:** Changed the repair delay with two controllers. The page says "These settings are this controller's. Change them on every controller."
- **Expected:** A way to do that, or to see which controller "this" is and what the others have.
- **Happened:** There is none. In the scale-out compose file only the load balancer is published, so the change reaches whichever controller
  answers. With 60 seconds on one and 600 on the other, the two gave 01:29:54 and 01:38:54 as the start of repair for the same outage, so
  a dashboard behind the balancer would alternate between them (concluded from the two answers; no balancer was run).
- **Change:** Keep the settings that concern the cluster (repair delay, suspect and down times, rates) in the database. Until then, name the
  controller and say when the others differ: `dashboard/src/components/DistributedStorageSettings.jsx:110`, `dashboard/src/i18n/en.json:831`.

## Minor

Files without a folder are in `dashboard/src`. The Warden dashboard has a copy of each under `dashboard/warden/src`.

| ID | Surface | Finding | Proposed change |
|---|---|---|---|
| UX-07 | Overview, Memory | "Space left 0 B" in a healthy, empty controller. Containers and Volumes say 96 GiB | Fixed in `940554ff` (`src/PepperX.Core/Storage/Distributed/StorageTopology.cs`). Not run again here |
| UX-08 | Warden, publish dialog | Tab leaves the dialog while it saves with "Not published" chosen: every third Tab lands on the page behind. With a save slowed to 1.5 s it happens each time. Not while idle, in 12 rounds of 30 Tabs. The trap takes the last, unchecked radio for the last stop, and both buttons are disabled | Count only the checked radio of a group in `focusableIn`, `components/Modal.jsx:25` |
| UX-09 | Dialogs, settings | The focus falls to the page after a refused Save, Create, or Drain, after Save in Settings and in a container, after retiring a volume, after a dry run, and after Execute or Pause. The button is disabled while busy | `aria-disabled` instead of `disabled`, or give the focus back: `components/ConfirmModal.jsx:60`, `components/Modal.jsx` |
| UX-10 | Toasts | At 1280 x 900 the success toast covers the row menu at the lower right for 4 seconds, so Cancel drain cannot be clicked right after Drain | Let clicks through, or place it at the top: `styles/components.css:1637`, `context/AppContext.jsx:166` |
| UX-11 | Re-protect hints | "24 extents use this policy" while choosing a policy that none of them uses yet, in a container and in Make default | "24 extents would be rewritten": `i18n/en.json:2136`, `:2138` and the singular forms |
| UX-12 | Container | Saving only the protection also says "Cache settings saved." | `views/ContainersView.jsx:965`, `i18n/en.json:280`: "Container saved." |
| UX-13 | Policies | "Uses 1 bytes of disk for every byte stored." | Singular form for `i18n/en.json:2125` |
| UX-14 | Orphan dialog | While loading it says "0 files match" and "None". With a slow list, Delete files can be pressed before the list is shown | Show loading at `components/storage/UnknownFilesDialog.jsx:181`, and keep the button off until the first page is there (`:101`) |
| UX-15 | Cluster, Volumes | Volumes of a storage node that is down are shown as Healthy, in green | Show "Unknown" or "Storage node down": `components/storage/VolumesTable.jsx:76` |
| UX-16 | Retire while down | "18 extents. Repair starts now instead of waiting", although repair had already run and was waiting for hosts | Choose the text by the state of the repair: `components/storage/StorageActionDialog.jsx:160`, `i18n/en.json:2249` |
| UX-17 | Drain | The job says "31.6 MiB of 31.6 MiB moved. 0 B left", Cluster says "40.7 MiB left to move" for about 30 seconds. On a drained storage node the main button is Return to service, and Retire, which the text recommends, is in the menu | One source for both numbers, `views/ClusterView.jsx:49` and `views/StorageNodeView.jsx:58`. Make Retire the main button when Drained, `views/StorageNodeView.jsx:118` |
| UX-18 | Top bar, Home | "Healthy" in green beside the red "Some data cannot be read". The banner on Home does not name the storage node that is down; Overview does | Say "Connected" at `components/TopBar.jsx:20`. Name it in `components/storage/HomeStorage.jsx` |
| UX-19 | Row menus | When a scroll closed a menu, the focus was lost (read in the source) | Fixed in `940554ff` (`components/ActionMenu.jsx`). Not run again here |
| UX-20 | Containers | All row menus are called "Actions" for screen readers. Storage tables name the row | Pass `label` at `views/ContainersView.jsx:561` |
| UX-21 | Jobs | The reason of a waiting repair alternates between "needs 6 hosts, and 5 are available" and "No good copy can be read right now". Attempts stays 0 | Show both reasons, or the one that the operator can act on |
| UX-22 | Jobs | "Run by" shows only the host name, the same for two controllers on one machine. When a new storage node takes the host name of a retired one, old jobs change from `host-c2` to the machine's host name with an address | Add the ID at `components/storage/JobDialog.jsx:94`. Count only storage nodes that are not retired in `nodeLabels`, `utils/storage.js:52` |
| UX-23 | 390 px | Refresh is cut off at the right edge on Policies and Rebalance in German (37 and 39 px), Spanish (20 and 41), and French (54 and 64) | `flex-wrap: wrap` for `.page-header-actions`, `styles/components.css:269` |
| UX-24 | 390 px | The state is not visible without scrolling on Cluster, Jobs, and Policies, because IDs widen the first column. Dialog buttons do not stack. `design/storage/UX.md:1906` and the rows after it ask for both | Let IDs break at this width; stack `.modal-footer`, `styles/components.css:859` |
| UX-25 | Settings | "Entries per stream storage node". A node of a RESP stream is not a storage node | "Entries per stream node", `i18n/*.json:749`, Warden `i18n/*.json:707`, all six languages |
| UX-26 | Memory mode | Storage stays in the sidebar, read-only. The plan wants that, `design/storage/UX.md` (U5 and "What each deployment shape shows") says hidden | Update `UX.md` |
| UX-27 | All | "Node" still means controller in many texts | See [Words](#words) |

## Words

For ST21.6. The Cluster and Storage pages are consistent in English. The texts below still say "node" for a controller, or for the product
as a whole. Each is on the same line in all six languages. Variables such as `{{node}}`, Node.js, and RESP stream nodes are left out.

**`dashboard/src/i18n/*.json`, 62 keys:** nav.node 40, home.noTraffic 152, home.keysByTypeHint 155, cache.enableHint 253, resp.hint 286,
requests.subtitle 501, requests.disabled 538, explorer.subtitle 579, explorer.specMissing 596, settings.subtitle 628, settings.protocolHint 639,
settings.nodeId 649, settings.rebootNote 654, settings.restart 660, settings.restartHint 661, settings.restartConfirm 662,
settings.restarting 663, settings.fullConfigHint 665, settings.modeHint 675, settings.toDurableWarning 677, settings.modeChangeDetail 679,
settings.memoryInDurable 683, settings.s3VirtualHostExample 766, settings.s3ChunkAnonymous 767, settings.scriptingAllowWarning 795,
settings.scriptingHint.Enabled 813, setup.subtitle 885, setup.modeMemoryTitle 895, setup.modeMemory 896, setup.modeDurableTitle 897,
mode.bannerText 912, scripts.notAllowed 1000, scripts.off 1007, query.unavailable 1150, query.unavailableHint 1151, backups.subtitle 1213,
backups.memoryHint 1215, backups.scopeNode 1234, backups.sourceHint 1262, clients.subtitle 1286, clients.memoryTitle 1287,
clients.memoryText 1288, clients.durableTitle 1289, clients.s3Signed 1323, restart.memoryDiscard 1338, restart.memoryDiscardUnknown 1339,
analytics.modeMemory 1348, analytics.mockHint 1351, analytics.filters.node 1386, analytics.filters.anyNode 1390,
analytics.charts.connectionsHelp 1501, analytics.columns.node 1550, analytics.empty.disabled 1591, analytics.empty.unavailableTitle 1594,
analytics.empty.unavailable 1595, analytics.empty.notPerContainer 1598, analytics.empty.notApplicable 1600, analytics.empty.partial 1601,
analytics.empty.diskMemory 1607, analytics.settings.unavailable 1633, analytics.settings.resetConfirm 1637,
objectAttributes.errors.tooLarge 1818.

**`dashboard/warden/src/i18n/*.json`, 56 keys:** the same keys without home.noTraffic, requests.disabled, settings.s3VirtualHostExample,
settings.s3ChunkAnonymous, clients.s3Signed, and objectAttributes.errors.tooLarge, on other lines (nav.node 37 to
analytics.settings.resetConfirm 1528).

**`dashboard/warden/src/i18n/warden/*.json`, 17 keys:** nav.nodeSettings 103, nav.section.node 111, enum.resourceType.node 406,
settings.sectionHelp.scripting 845, nuke.scriptFailures 877, dataPlane.unreachable 914, scripts.notAllowed 918, setup.help.container 933,
backups.notSupportedTitle 980, backups.notSupportedMessage 981, analytics.tenantNote 984, analytics.systemNote 985,
nodePages.clientsNote 989, nodePages.settingsNote 990, capacity.nodeNote 997, capacity.byContainerHelp 1001, capacity.views.node 1004.

**Only in translations, where the word alone means storage node** (lines of the node dashboard): Spanish 864, 866; Japanese 1938, 2033;
Chinese 1832, 1892, 1912, 1987, 1997, 2033.

The sidebar entry Node is kept by `design/storage/UX.md:192`, although its table of words forbids the word on its own. Decide which holds.

## Checks that passed

- **Sweeps:** `dashboard/qa/storage.mjs` for scale-out, single node, and Memory at 1280, 768, and 390 px, light and dark, and for scale-out in
  all six languages; `dashboard/warden/qa/warden-storage.mjs`. All report no problems. They do not see UX-23, because the shell hides the overflow.
- **Keyboard:** menus with arrows, Home, End, and Escape; Tab stays in the dialogs, except UX-08; Escape gives the focus back to the button;
  dangerous dialogs start on Cancel or on the field to type in.
- **German** at 1280 and 390 px: dialogs fit, and nothing overflows except UX-23.

## Not covered

- The compose stacks, a load balancer between dashboard and controllers, journey 6 (legacy conversion), and journey 7 (Grafana, alerts, traces).
- The whole move from a single node to separate storage nodes with its data. Only its dialog, and raising the policy on a running cluster.
- In Warden: repair, retire, rebalance, orphan purge, and storage settings by hand, and more than one Warden replica. These are copied views, so the
  findings above are expected there too.
- Screen readers (roles and names were only read from the page), browsers other than Chromium, zoom, and touch. Whether the Spanish, French,
  Japanese, and Chinese texts read well; only layout and words were checked.
- A disk that gives errors or is slow (only one that vanished), writes to a cluster whose disks are all full, and the notice for rebalance plans older than an hour.
- The fixes in commits after `ab29d184`.

## Fixes

The steps behind the Major findings were walked again on 2026-12-19 with two controllers, four storage nodes (one with two volumes), and
the node dashboard in Chromium. A vanished disk was a renamed directory, not a real disk. In Warden the same views were checked by their tests only.

| Finding | Now | Walked again |
|---|---|---|
| UX-01 | A storage node that is not answering counts as unreadable in the health, not only one that is down | "Unavailable" 15 s after the process was killed, while the state was still Suspect. Through a controller without them in its cache, reads failed for the same number of objects as the new list had |
| UX-02 | The volume is marked Failed with the path and what to do, the storage node stays Healthy with its other volumes, and the log says it once. The volume is used again when the disk is back | Failed after 4 s, healthy 3 s after the disk returned |
| UX-03 | Both retire dialogs of a volume, the message at the start, and `docs/STORAGE.md` say to take the path out of `Volumes` | With the path the storage node does not start and says so. Without it, it starts |
| UX-04 | `GET /v1.0/admin/storage/unreadable` lists the objects, and "Show the objects" opens the list from the verdict, Home, and a job. The repair of what is lost ends as Failed with `ExtentLost` and does not start again | 11 lost objects listed, no open job, Healthy after they were deleted |
| UX-05 | "Used" counts everything on the disk, in the API and the pages. Of a disk that is gone it shows nothing | 54%, as the operating system says |
| UX-06 | The card names the controller, says how to change all of them, and lists the controllers whose values differ | The second controller with another repair delay is named |
| UX-08 to UX-18, UX-20, UX-22 to UX-27, Words | As proposed | By tests, and header actions at 390 px in five languages |
| UX-21 | A job keeps the reason that an operator can act on, and Attempts counts its extents' attempts | By the repair suite |

Open:

- **UX-06**: settings of the cluster still live with each controller. Keeping them in the database would let one change reach all, and is a
  change of its own.
- Documents for developers (`bench`, `qa`, notes in `dashboard/warden`) still say "node" for a controller in places.
- A controller serves an object that is listed as unreadable while it is in its read cache. The documents say so; the list does not.
