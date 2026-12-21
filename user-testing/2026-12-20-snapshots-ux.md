# UX validation: snapshots and clones in both dashboards, 2026-12-20

Item SN20. A second look, by a reviewer who wrote none of it, at the running node dashboard and Warden dashboard after the
fixes to `design/snapshots/UX.md` (UX-01 to UX-39).

## Summary

- **All five journeys can be completed in both dashboards, with one exception** (UXV-01).
- **Findings: 1 Blocker, 2 Major, 24 Minor.** All three serious ones are in Warden. Nothing was fixed here.
- **Of the 39 earlier findings, 33 are fixed on screen**, 2 are fixed in part (UX-34, UX-37), 1 was read in the file only (UX-12),
  1 is fixed in the node dashboard but present in Warden (UX-20), and 2 were left on purpose (UX-33, UX-38).
- Preview, rollback, undo, restore, clone, and the schedule preview were compared with the API. The numbers shown were right.

| ID | Severity | What |
|---|---|---|
| UXV-01 | Blocker | Warden: once a deleted container's name is used again, its old snapshots cannot be browsed, restored, or cloned |
| UXV-02 | Major | Warden: Enable/Disable on a schedule undoes another operator's change to it |
| UXV-03 | Major | Warden: restoring over live data gives no warning, and overwriting is the default |

## Setup

- macOS (arm64), commit `2d0e45c4`, servers and dashboards built in Release, headless Chromium (Playwright).
- A Durable node (PostgreSQL, in-process volume), a Memory node, and Warden (SQLite) in front of the Durable node.
- Warden users: a tenant administrator, a user with Snapshot:Read only, and a user with Snapshot Read/Create/Delete and Container:Read.
- Data: 61 objects with later changes, a versioned container, an empty one, a deleted one, one deleted and created again, one with a
  schedule every minute, one of 2,500 objects, and one with a snapshot object that really cannot be read (its shard was moved away).
- **Mocked, because it could not be provoked easily:** "snapshots not supported" (both), a 500 on Warden's list, and a 3-second delay
  in front of a real rollback. Everything else, partial failures included, is real.

## Journeys

| Journey | Node dashboard | Warden, tenant administrator |
|---|---|---|
| 1. Take, browse, download, compare | Pass. Bytes and names right; Compare changed nothing | Pass. One wrong file name (UXV-10) |
| 2. Preview, roll back, undo | Pass. Preview 3 restored, 1 deleted, 58 same, equal to the result; Undo right by API | Pass |
| 3. Clone, progress, lineage | Pass. Clone equal to its source, key by key | Pass. Raw placeholder in the dialog (UXV-04) |
| 4. Schedule, preview, keep rules | Pass | Pass, except the toggle (UXV-02) |
| 5. Restore, also from a deleted container | Pass, also when the name is in use again | Pass for a deleted container; **fails when the name is in use again** (UXV-01) |

- **Schedule preview against reality:** on the Durable node, the Memory node, and through Warden, the preview said "keeps 2, deletes 4".
  After the next run exactly the listed snapshots were gone.
- **`CreateOnly`:** adding a schedule under a taken name is refused (409), the other schedule is untouched, and "Edit" opens it.
- **Restore everything** works in both. In Warden it restored 4 and skipped 57; from the deleted container 5 of 5.
- **Memory node:** browse list, compare, rollback without a safety snapshot, clone, restore from a deleted container, and the
  schedule preview passed.
- **Limited users:** Snapshot:Read sees lists, details, downloads, and schedules, and is offered no action it lacks. The second
  user is also offered Take and Delete, and no more.

## Blocker and Major findings

### UXV-01 (Blocker): old snapshots are out of reach in Warden once the name is used again

- **Tried:** container `reborn`: snapshot `first-life`, delete the container, create it again. Then recover the old data in Warden.
- **Expected:** as in the node dashboard, which marks the snapshot "Earlier container" and restores and clones from it. `docs/WARDEN.md`
  (Ownership) says a deleted container's snapshots stay the tenant's and their objects can be listed and read.
- **Happened:** the page of `reborn` does not list `first-life`. "All snapshots" does, without a mark and with every action offered.
  Reading its objects, restoring into another container, and cloning all answer 404 "Container 'reborn' has no snapshot ...". The same
  calls on the node, by ID, answer 200 and 202.
- **Cause:** `RestSnapshotRoutes.FindAsync` (`src/PepperX.Warden.Server/DataPlane/Rest/RestSnapshotRoutes.cs:87-93`) returns the live
  container of that name and never tries the deleted one. The dashboard's `containerGone`
  (`dashboard/warden/src/warden/views/dataPlane/SnapshotModals.jsx:76`) compares names only, although the container ID differs.
- **Why Blocker:** deleting and recreating a container is a case snapshots exist for, and a tenant has no other way to the data.

### UXV-02 (Major): Enable/Disable in Warden undoes another operator's change

- **Tried:** open the schedules, change one elsewhere from `@weekly`, weekly 52 to `@monthly`, last 99, then press Enable or Disable.
- **Expected:** only the switch changes, as in the node dashboard, which reads the schedule again first.
- **Happened:** the schedule was back at `@weekly`, weekly 52. No message. Keep rules delete snapshots, so an old rule can cost data.
- **Cause:** `toggle` sends the whole row as the page loaded it (`SnapshotsPage.jsx:201-216`). The node version is
  `dashboard/src/views/ContainerSnapshotsView.jsx:170`.

### UXV-03 (Major): Warden restores over live data without a warning

- **Tried:** Restore, "Every object", target left empty (the snapshot's own container).
- **Expected:** the node dashboard's warning, "This replaces the current values of the restored keys in shop", and its red button.
- **Happened:** overwriting is on by default, the button is an ordinary one, and nothing says that live values are replaced. Unlike a
  rollback there is no safety snapshot, so it cannot be undone.
- **Cause:** the form has only the hint of the checkbox (`SnapshotModals.jsx:673`, `:797-800`).

## Findings

Paths: `node/` is `dashboard/src/`, `warden/` is `dashboard/warden/src/warden/`; `SnapshotsPage.jsx`, `SnapshotModals.jsx`, and
`SnapshotLineage.jsx` are in `warden/views/dataPlane/`. Where no line is given, the cause was not traced.

| ID | Severity | Surface | Finding and cause | Recommendation | Decision | Item |
|---|---|---|---|---|---|---|
| UXV-01 | Blocker | Warden, recovery | See above (`RestSnapshotRoutes.cs:87-93`, `SnapshotModals.jsx:76`) | Resolve a snapshot by its ID and own container, live or deleted; list and mark it "Earlier container"; decide "gone" by container ID | Fixed, server and dashboard (WardenSnapshot suite). RESP and S3 still reach the live container only; docs/WARDEN.md says so | SN20 |
| UXV-02 | Major | Warden, schedules | See above (`SnapshotsPage.jsx:201-216`) | Read the schedule first, as the node dashboard does | Fixed | SN20 |
| UXV-03 | Major | Warden, restore | See above (`SnapshotModals.jsx:797-800`) | Show the node dashboard's warning and danger button | Fixed | SN20 |
| UXV-04 | Minor | Warden, clone | Clone container shows a raw `{{container}}` in all six languages: the text gets no value (`SnapshotModals.jsx:952`) | Pass the container name | Fixed | SN20 |
| UXV-05 | Minor | Warden, names | Tenants see the backend name: `clone-wx-0m...` as the name of a kept clone snapshot and in lineage, and "in container 'wx-0m...'" in read errors (`src/PepperX.Core/Services/SnapshotService.cs:940`) | Let Warden name the implicit snapshot; rewrite names in errors | Fixed: a clone snapshot's name no longer holds a container name, and read errors are rewritten | SN20 |
| UXV-06 | Minor | Warden, partial restore | With 1 key failed the message says "2 keys restored into broken-r." and nothing of the failure; the result has no banner (`SnapshotModals.jsx:712`) | Say how many failed, as rollback does | Fixed | SN20 |
| UXV-07 | Minor | Warden, partial rollback | "1 keys failed" (`dashboard/warden/src/i18n/warden/en.json:1220`), and "Roll back again" is advised without the button the node dashboard has | Plural forms; add the button | Fixed | SN20 |
| UXV-08 | Minor | Warden, errors | After a failed load (mocked 500) the page shows the error and "No snapshots of this container yet." (`SnapshotsPage.jsx:635`) | "Snapshots could not be loaded", as in the node dashboard | Fixed | SN20 |
| UXV-09 | Minor | Warden, count | The Snapshots figure said 2 above a list of 4: safety and clone snapshots are left out without saying so (`SnapshotsPage.jsx:164`). UX-20 was fixed in the node dashboard only | Use the node label "Manual and scheduled snapshots" | Fixed | SN20 |
| UXV-10 | Minor | Warden, download | A structured object is saved as `user_1`; the node dashboard saves `user_1.json` (`warden/api/dataPlaneClient.js:53`, `:315`) | Add the extension | Fixed | SN20 |
| UXV-11 | Minor | Warden, forms | Enter does not submit Take snapshot. Clone and Schedule have no form element either (read in code) | Use a form, as in the node dashboard | Fixed | SN20 |
| UXV-12 | Minor | Warden, form errors | A refusal by the server (taken clone name, bad cron) is shown for the whole form and focus stays on the button (`SnapshotModals.jsx:154`, `:537`, `:715` show the pattern) | Tie it to the field and move focus there | Fixed | SN20 |
| UXV-13 | Minor | Warden, schedules | After "Edit" on a taken name, focus stays on "Add schedule" behind the dialog (`SnapshotsPage.jsx:219`) | Focus the first field | Fixed | SN20 |
| UXV-14 | Minor | Warden, switched off | With snapshots off, the user reads "turn them on with PUT /v1.0/admin/settings and SnapshotsEnabled true", which a tenant cannot do. The node dashboard has its own text | Say that the operator has turned snapshots off | Fixed | SN20 |
| UXV-15 | Minor | Warden, rollback | The question does not say when the snapshot was taken; the node dashboard's does (`SnapshotModals.jsx:618`) | Add the time | Fixed | SN20 |
| UXV-16 | Minor | Warden, page title | The tab says "PepperX Warden \| Snapshots" for every container (`warden/components/WardenLayout.jsx:56-60`) | Add the container | Fixed | SN20 |
| UXV-17 | Minor | Warden, list | The snapshot name is plain text; opening it by keyboard needs the row menu (`SnapshotsPage.jsx:588`) | Make the name a button | Fixed | SN20 |
| UXV-18 | Minor | Warden, Snapshot:Read only | The container picker is empty, since listing containers is refused, and deleted containers are not marked. A container's page is reached by URL only (`SnapshotsPage.jsx:395-409`) | Fill the picker from the snapshots the user can read | Fixed; deleted containers stay unmarked there, as the page cannot know them without the container list | SN20 |
| UXV-19 | Minor | Node, focus | Focus falls to the page when Compare opens and after its Refresh, because Refresh is disabled while it loads (`node/components/snapshots/SnapshotChanges.jsx:141`); also after deleting a partial copy | Focus Close or the result | Fixed for Compare. The loss after deleting a partial copy could not be reproduced | SN20 |
| UXV-20 | Minor | Both, focus | Focus falls to the page after a snapshot is deleted from its row menu, and while a rollback runs | Move it to the list heading, and to the dialog | Fixed | SN20 |
| UXV-21 | Minor | Node, 390 px | In a snapshot's details the ID is cut off and its copy button lies outside the screen, in all six languages (`node/views/SnapshotDetailView.jsx:282`, `node/styles/components.css:971`) | Let the ID wrap | Fixed | SN20 |
| UXV-22 | Minor | Both, contrast | Light theme: hints, field labels, and "Type ... to confirm" are 11 px at 3.7:1 (`node/index.css:22`, same value in Warden), and warning text is 4.0:1 (measured in the node dashboard). 4.5:1 is the usual minimum | Darken both colours | Fixed | SN20 |
| UXV-23 | Minor | Both, clone progress | A copy of 2,500 small objects took about 40 s and moved in steps of 500; it stayed at 0% for over 3 s with nothing moving. In a timed copy the first step came after 8 s | Update more often, or show that it is working | Fixed: progress is written every second, and the bar shows that it is working | SN20 |
| UXV-24 | Minor | Both, compare | "Differs or missing in live" is one group, so a deleted key cannot be told from a changed one | Split it | Deferred: the preview would have to report missing and changed keys apart, a change of API and SDKs for a detail that the key list lets one look up | SN20 |
| UXV-25 | Minor | Both, restore | With overwrite on, 57 unchanged keys are counted as "Skipped (exist)" | Call them "Unchanged" | Fixed | SN20 |
| UXV-26 | Minor | Both, failures | Failed keys and clones show long server text with REST routes ("GET /v1.0/admin/storage/nodes?state=Down ...") | One plain sentence, details on request | Deferred: the texts are shared with the API, where the route is the useful part; needs codes for each cause | SN20 |
| UXV-27 | Minor | Node, container states | A container that never existed is marked "Deleted" (`node/views/ContainerSnapshotsView.jsx:135`), and the Lineage tab of a deleted one is a red "not found" with Retry (`node/views/ContainerLineageView.jsx:132`) | Mark "Deleted" only when it has snapshots; explain on Lineage | Fixed | SN20 |

## State of UX-01 to UX-39

| Finding | State |
|---|---|
| UX-01 to UX-11 | Fixed, seen on screen |
| UX-12 | A failed-operation alert is in `pepperx-snapshots.yaml:98-108`. Read only; Grafana was not run |
| UX-13 | Fixed: badge, banner, and no live actions |
| UX-14 | Fixed: Settings has "Allow snapshots" and the limit per container. Switching off was done through the API |
| UX-15 | Fixed: a schedule that really failed shows "Last run failed" and the reason |
| UX-16 | Fixed: Escape and the backdrop did not close a running rollback, in both |
| UX-17 | Fixed: with 127 containers the node dashboard says "first 50 of 127" and finds the rest by typing |
| UX-18 | Fixed on the pages seen |
| UX-19 | Fixed in the node dashboard. Warden has it now (UXV-08) |
| UX-20 | Fixed in the node dashboard. Not in Warden (UXV-09) |
| UX-21 to UX-32 | Fixed |
| UX-33 | Left on purpose; still so |
| UX-34 | Partly: kinds are aligned. French "Rétablir" and "Restaurer" still stand side by side in the node dashboard |
| UX-35, UX-36 | Fixed |
| UX-37 | Partly: node fields, result focus, and announced progress are right; see UXV-12, UXV-19, UXV-20 |
| UX-38 | Left on purpose; the panel is still called "Clone copy progress" |
| UX-39 | Fixed in the node dashboard, which it was about. Warden: UXV-16 |

## States

| State | Node dashboard | Warden |
|---|---|---|
| Node stopped, page open | Error with Retry, old rows kept | Same |
| Node stopped, fresh load | "Snapshots could not be loaded" | "Data plane not available", names the URL |
| Snapshots off | Lists stay, clear refusal in the dialogs | Lists stay, technical text (UXV-14) |
| Limit per container reached | Names the limit and what to do | Shown for a schedule |
| Not supported (mocked) | Clear page | Clear page |
| Partial rollback, failed clone | Count, reason, Undo, "Delete partial copy" | Same, see UXV-06, UXV-07 |
| Loading | Text in the compare dialog | Same |

## Languages, width, theme

Eleven pages and dialogs in the node dashboard and twelve in Warden, each in en, de, es, fr, ja, and zh, at 390 and 1440 px, light
and dark: 552 screenshots. A script checked all of them for raw keys, unfilled placeholders, page overflow, and cut-off text. It found only
UXV-04 and UXV-21. 24 of the narrow and 12 of the wide ones were looked at by eye. Wide tables scroll sideways inside their frame at 390 px.
The translations were not judged by native speakers.

## Keyboard

Take, compare, rollback, undo, and delete were done by keyboard alone in both dashboards; browsing and object tabs were started from a focused
row. Clone, restore, and schedule were **not** run by keyboard from start to end.

- Focus starts in the first field, stays in the dialog, and Escape returns it to the button or row menu that opened it.
- After a rollback, focus is on the result heading. Object tabs work with the arrow keys.
- Every visible control on the snapshot page has a name; row menus and checkboxes name the snapshot. Toasts and progress are live regions.

## Not covered

- A screen reader; names, roles, and live regions were read from the page.
- Grafana, S3 clients, Firefox, Safari, and touch.
- A full Memory node (507), several controllers, and more than 1,000 containers in Warden's picker.
- Memory mode through Warden, and Memory mode in all languages.
- The close button (x) while a rollback runs, and the Settings page's snapshot fields by hand.
- Whether a message appears when a clone finishes after its dialog was closed.

## Re-run, 2026-12-20

Item SN20.2, commit `3d6aa14e`, done by the same reviewer on 2026-12-21 (UTC). Same setup, rebuilt, plus a second Warden in front of the
Memory node and a second tenant. No product code was changed.

- **The Blocker and both Majors are fixed.** Of the 24 Minors, 20 are fixed, 2 are fixed in part (UXV-12, UXV-19), and 2 are deferred.
- **New: 1 Major, 5 Minor** (UXV-28 to UXV-33).
- Journeys 2, 3, and 5 pass again in both dashboards, and through Warden on the Memory node. Contents were compared key by key.

| ID | Result |
|---|---|
| UXV-01 | **Fixed**, by screen and by API; see below |
| UXV-02 | **Fixed.** Another operator's cron and keep rules survive both Enable and Disable. A schedule deleted meanwhile is not created again |
| UXV-03 | **Fixed.** Warning and red button when an existing container is overwritten; neither with overwrite off or for a new target |
| UXV-04 | Fixed in all six languages |
| UXV-05 | Fixed for new snapshots, lineage, and read errors. Clone snapshots kept from before the fix still show `clone-wx-0m...`. See UXV-31 |
| UXV-06, UXV-07, UXV-08 | Fixed; the first two with a real unreadable object |
| UXV-09 | Fixed. The figure leaves out snapshots of earlier containers, which the list shows (2 above a list of 5) |
| UXV-10, UXV-11 | Fixed: `user_1.json`; Enter submits Take, Clone, and Schedule |
| UXV-12 | **Partly.** Fixed for a bad cron and a taken snapshot name. **A taken clone name is still a message for the whole form**: focus stays on Clone, and the field is not marked. `isNameTaken` (`warden/views/dataPlane/SnapshotParts.jsx:67-69`) expects `Conflict`, but Warden answers `ContainerExists` (`src/PepperX.Warden.Core/Services/ContainerProvisioningService.cs:572`). The unit test mocks `Conflict` (`snapshots.test.jsx:689`), so it passes |
| UXV-13 to UXV-17 | Fixed |
| UXV-18 | Fixed: the picker is filled. See UXV-30 |
| UXV-19 | **Partly.** Fixed for Compare. The loss after deleting a partial copy is real: it needs a second clone in the same visit to the page. Cause and wider effect in UXV-29 |
| UXV-20 | Fixed in both, also on the pages of all snapshots |
| UXV-21 | Fixed: the ID wraps and its copy button is on screen |
| UXV-22 | Fixed. Measured in both dashboards, light: hints and labels 5.3:1, warnings 5.0:1; dark 4.9:1 and 6.7:1 |
| UXV-23 | Fixed: the figure moves about every second, and the bar is animated |
| UXV-24, UXV-26 | Deferred, not tested |
| UXV-25, UXV-27 | Fixed |

### UXV-01 in detail

Container `phx` was made three times, with a snapshot `same` in each life and one of its own.

- **List:** all six, with the earlier ones marked, on the page of `phx` and among all snapshots. By API they differ in `ContainerId`.
- **Browse and download:** each gives the value of its own life. The name `same` finds the live container's, as documented.
- **Rollback and compare:** off with a reason on screen; 404 by API, by ID and by name.
- **Restore:** without a target the button is off, and the API answers 400. Into another container and into the new `phx`: right.
- **Clone, delete by ID:** right; the other snapshots stayed. Lineage names the source and marks it.
- **The new container** was unchanged after every refused call, and after everything not aimed at it.
- **Snapshot:Read only:** can list, open, and download from all; restore, clone, and delete are refused (403).
- **Second tenant:** sees nothing, with and without a `phx` of its own; read, restore, clone, and delete answer 404 by ID and by name.

After this re-run, the taken clone name of UXV-12 was fixed too: the dashboard now knows Warden's `ContainerExists`. That fix and those in
the table below are covered by tests; the reviewer has not walked them again.

### New findings

| ID | Severity | Surface | Finding and cause | Recommendation | Decision | Item |
|---|---|---|---|---|---|---|
| UXV-28 | Major | API, node and Warden | **A repeated `DELETE .../snapshots/same` deletes a second snapshot.** The first call removes the live container's; the second answers 204 again and removes the earlier container's snapshot of that name, for good. A client that retries after a lost answer does this. The dashboards delete by ID and are not affected. The name falls through to earlier containers in `src/PepperX.Core/Services/SnapshotService.cs:391` and, since the fix of UXV-01, in Warden's `RestSnapshotRoutes.FindAsync`. It was so on the node before | For deletes, let a name mean the live container only while there is one, and ask for the ID otherwise | Fixed: a delete by name means the live container's snapshot only (`404` when it has none of that name, naming the earlier one's ID on a node). With no live container, a name that several earlier ones used answers `409`. The same over WebSockets and MCP | SN20 |
| UXV-29 | Minor | Node, focus | **From the second use on, Clone and Restore lose the focus.** After one has shown a result, opening it again in the same visit starts on Cancel instead of the first field, so the next Tab is the red Restore button; closing it drops the focus to the page. For one frame the old result is drawn, its heading takes the focus (`node/components/snapshots/SnapshotDialogs.jsx:76-79`), and the dialog takes that heading for its opener; the reset comes later (`:528`, `:726`). Roll back resets the same way (`:309`) and was not tried. Warden does not have it | Key the dialogs by opening, or clear the result on close | Fixed: the three dialogs forget an old result before they are drawn. This also fixes the rest of UXV-19 | SN20 |
| UXV-30 | Minor | Warden, Snapshot:Read only | Two snapshots named `same` of different containers look the same: no mark, and the dialog says only `phx`. The IDs of their containers differ in the answer | Say that they are of different containers, even if not which one is live | Fixed: when nobody can say which container is live, the container's ID is shown in its details, and in the list where one name has several | SN20 |
| UXV-31 | Minor | Warden, clone snapshot | Its description reads "Taken to clone 'docs' into '(hidden)'.", though the clone is the tenant's own. The node writes the backend name into it, and Warden blanks it (`RestJsonRewriter.cs:26`) | Leave the target out of the text, or translate it | Fixed: the text no longer names the target, which the clone's record and lineage do. Snapshots taken before keep their text | SN20 |
| UXV-32 | Minor | Both, focus | After a schedule is deleted, the focus falls to the page. UXV-20 was fixed for snapshots only (`node/views/ContainerSnapshotsView.jsx:170-179`, `SnapshotsPage.jsx:234-243`) | Focus the heading of the schedules | Fixed in both: the heading of the schedules takes the focus | SN20 |
| UXV-33 | Minor | Both, delete | "Delete snapshot same of phx?" is the same question for the live container's snapshot and an earlier one's (`SnapshotsPage.jsx:758`, `node/views/ContainerSnapshotsView.jsx:418`) | Add the time and "Earlier container" | Fixed in both: the question gives the time and says when it is an earlier container's | SN20 |

### Languages and layout

The changed pages and dialogs, 3 in the node dashboard and 11 in Warden, in six languages at 390 px (light) and 1440 px (dark): 168 screenshots.
The script found no raw keys, placeholders, overflow, or cut-off text; 23 were looked at by eye. On a name nobody used, the message in the
empty table is cut off at 390 px until the table is scrolled sideways; the script does not look inside tables. Partial results, "snapshots
off", and the failed load were mocked for these screenshots only; each was also seen unmocked in English, except the failed load.

### Keyboard, start to end

Clone (with a refused name first), restore of listed keys, and a schedule (add, edit, turn off, delete) were done without a mouse in both
dashboards, and checked by API. All can be completed. Focus starts in the first field, errors return it to their field, results take it,
and Escape gives it back, except for UXV-29 and UXV-32.

### Memory mode through Warden

Take, browse, download, compare, preview, rollback, undo, rollback without a safety snapshot, both kinds of clone, lineage, a schedule that ran,
and restore, clone, and delete from a deleted container whose name was then used again: all pass.

### Not checked in the re-run

- UXV-01 over MCP, WebSockets, RESP, and S3, and with rights limited to a single container.
- More than 1,000 containers in Warden, where the page cannot tell an earlier container.
- Warden with PostgreSQL, SQL Server, or MySQL; several controllers; a full Memory node.
- A screen reader, Firefox, Safari, and touch. The translations were not judged by native speakers.
