# Snapshots and clones: UX design review (SN18)

Reviewer: a UX agent that did not design or build these pages. Reviewed at `feature/v0.6.0` 24912638. This pass came
after the build, so it covers the dashboards as built, not a proposal.

The base is good. On the node dashboard every page and dialog exists, the main path of each operation works, and the copy
is mostly plain and exact. What needs work is the moment before and after a destructive action: what will be deleted,
whether it all worked, and what to do next. The Warden dashboard is behind the node dashboard in several places.

Contents: [How it was done](#how-it-was-done) · [Journeys](#journeys) · [Inventory](#inventory) · [Copy](#copy) ·
[Languages](#languages) · [Accessibility](#accessibility) · [Grafana](#grafana) · [Findings](#findings)

---

## How it was done

- **Read:** the snapshot views, dialogs, columns, API clients and catalogs of both dashboards, the shared table, modal,
  menu and toast components, `SnapshotService.cs`, `docs/SNAPSHOTS.md`, `DX.md`, and the Grafana JSON and YAML.
- **Used, node dashboard:** the dev server against a running Durable node, driven with Playwright and read from
  screenshots. All five journeys were walked with containers made for the review (60 objects; one versioned; one deleted).
- **Used, Warden dashboard:** a separate Warden in front of the same node, signed in as a tenant administrator of the
  tenant `default`, with a live and a deleted container; and as a user with no role.
- **Layout:** the snapshots tab, snapshot page, rollback dialog, node-wide list, lineage page and, on Warden, the page
  and the detail dialog, in all six languages at 1280 and 390 pixels. A script looked for sideways scrolling, cut-off
  text and raw keys; a few of the screenshots were also read.
- **Keyboard:** first focus, focus return, Escape and Enter in the dialogs.

**Mocked, not real.** These answers were produced by intercepting the browser's request, because the node's settings were
not to be changed: `409 CloneFailed`, a partial rollback (`Succeeded` false), `SnapshotsDisabled`, `403` on the node
dashboard, and a network failure. The findings say so where it matters.

**Not checked:**

- A real screen reader. Accessibility notes come from the DOM, the code and the keyboard.
- Grafana on screen. The panels and alerts were read from their files; no alert was fired.
- A Memory-mode node, a node in a cluster, `CaptureTimeout`, and `ClusterUpgradeRequired`.
- Large containers and slow copies. The 60-object clone finished within a poll or two, so the progress bar was barely seen.
- Exclusive bytes in the Warden dashboard beyond the first computed values, and a schedule actually pruning.
- Warden users who hold some snapshot permissions but not others. Hidden buttons were read in the code.
- Dark theme, and translations by a native speaker.
- The other dashboard requirements documents in full; only the parts on tables, dialogs and language were used.

---

## Journeys

### 1. Take a snapshot, browse it, download a file, compare with live

| Step | As built (node dashboard) | Friction |
| --- | --- | --- |
| Find it | Data → Containers → row menu → Snapshots | None. The tab and the row menu both lead there. |
| Take | Take snapshot → name, description, expiry → toast, row appears | None. Defaults are right and an empty name works. |
| Browse | Click the name → details, then objects with prefix and "Include noncurrent versions" | None. Versions and delete markers read well. |
| Download | Click a row → object dialog → Download | JSON opens in a new tab instead of being saved (UX-24). The row menu has View and Restore, not Download. |
| Compare | Nothing | **Not built.** The user must open the live object in another tab and compare by eye (UX-04). |

On Warden the journey stops at Browse: the dialog lists objects and their records, but has no value and no download (UX-02).

### 2. Roll back, understand the safety snapshot, undo

| Step | As built (node dashboard) | Friction |
| --- | --- | --- |
| Start | Roll back on the row menu or the snapshot page | None |
| Decide | "Make ux18-shop match snapshot before-migration, taken …?" plus one hint line | Says keys are deleted, but not how many or which (UX-04) |
| Safety on | On by default, explained in one sentence | Good. Does not say it never expires and holds space (UX-35) |
| Safety off | Warning, then "Type … to confirm" | The label is shown in capitals, `UX18-SHOP`; typing that never enables the button (UX-05) |
| Result | Restored 2, deleted 1, unchanged 58, and a link to the safety snapshot | Good when it all worked. A partial rollback still says "rolled back" (UX-06) |
| Undo | Follow the link, press Roll back there | Works, in four steps. There is no Undo button (UX-23) |

Warden closes the dialog and leaves only a toast, so the counts and the safety snapshot's name vanish after four seconds.
It does not mention failed keys at all.

### 3. Clone for testing, see progress, lineage, shared space

| Step | As built (node dashboard) | Friction |
| --- | --- | --- |
| Start | Clone container, or Clone on a snapshot | None |
| Name | "Must not exist yet." | The naming rule appears only after a refusal: 3 to 63 lowercase letters, digits, hyphens (UX-25) |
| Progress | Bar and "n of m objects"; closing leaves it running | Good. The hint says where to look next. |
| Failure | Message in the form, which stays open | The message says to delete the partial copy, but the dialog offers no link, and pressing Clone again fails (UX-26) |
| Lineage | "Cloned from" and "Clones made from this container" | Works. A finished clone shows a full progress bar for ever (UX-27) |
| Shared space | Live data, Held only by snapshots, Shared with live data | Clear for snapshots. Nothing says a clone shares nothing and costs its full size (UX-28) |

Warden follows the copy, but has no lineage page (UX-08).

### 4. Schedule with keep rules; know what will be deleted and what it frees

| Step | As built (node dashboard) | Friction |
| --- | --- | --- |
| Add | Name, cron, four keep fields, enabled | Using an existing name replaces that schedule without a word (UX-03) |
| Keep rules | "Keep last", "Hourly", "Daily" (7), "Weekly" | No units; nothing says how the rules combine (UX-09) |
| Zero | The form accepts 0, the server refuses it | The browser's own range check says "from 0 to 10000" (UX-10) |
| Foresee | Nothing | **Not built.** No list of what the next run will delete or free (UX-09) |
| Follow | Next run, last run, "Last run failed" | The reason is only a tooltip. There is no quick on/off, which Warden has (UX-29) |
| Free space | Exclusive bytes per snapshot; "Held only by snapshots" per container | The delete dialog does not repeat the figure, and deleting two snapshots can free more than the sum of both (UX-30) |

### 5. The same as a Warden tenant administrator, with a deleted container

| Step | As built (Warden dashboard) | Friction |
| --- | --- | --- |
| Find it | Data → Snapshots → choose a container | The container row menu has no Snapshots entry (UX-31) |
| Take, clone, schedule | Work | New containers are missing from the picker until a reload (UX-32) |
| Roll back | Works. Always asks for the container name | No warning that turning safety off is final (UX-07) |
| Restore everything | **Always fails with a 400**, though it is the default choice | UX-01 |
| Download a file | **Not possible** | UX-02 |
| Lineage | **Not built** | UX-08 |
| Deleted container | Badge "Deleted" in the list, clear text in the dialog, Roll back off, a target required for Restore | Good, and better than the node dashboard. Restore everything fails here too; Clone works. |

After the refused restore, an empty container with the target's name was left in the tenant: Warden creates the target
before the node answers. The user sees an error and also gets a new, empty container.

---

## Inventory

`+` is present, `-` is missing, `~` is present with a problem described in the findings.

| Page or dialog | Route | Empty | Loading | Error | Partial | Forbidden |
| --- | --- | --- | --- | --- | --- | --- |
| Node: all snapshots | `/data/snapshots` | + | + | ~ | n/a | - |
| Node: container snapshots | `/data/containers/:c/snapshots` | + | + | ~ | n/a | - |
| Node: snapshot page | `/data/containers/:c/snapshots/:s` | + | + | + (own "not found") | n/a | - |
| Node: lineage | `/data/containers/:c/lineage` | + | + | + | + (failed objects) | - |
| Node: rollback, restore dialogs | dialog | n/a | + | + | ~ | - |
| Node: clone dialog | dialog | n/a | + | ~ | + | - |
| Node: schedule dialog | dialog | n/a | + | ~ | n/a | - |
| Warden: snapshots page | `/dashboard/data/snapshots[?container=]` | + | + | + | n/a | + ("Not allowed") |
| Warden: detail dialog | dialog | + | + | + | n/a | + (actions hidden) |
| Warden: rollback | dialog | n/a | + | + | - | + (hidden) |
| Warden: restore, clone | dialog | n/a | + | ~ | + | + (hidden) |

The node dashboard has no users, so a forbidden state matters there only behind a proxy: it then shows the server's text.

### Node: container snapshots

```text
Containers
Snapshots of ux18-shop                    [Refresh] [Clone container] [+ Take snapshot]
[Objects] [Snapshots] [Lineage]
+-----------+ +------------------------+ +-----------------------+ +-----------+
| LIVE DATA | | HELD ONLY BY SNAPSHOTS | | SHARED WITH LIVE DATA | | SNAPSHOTS |
| 1.4 KiB   | | 54 B                   | | 1.3 KiB               | | 1         |  <- list below says 2
+-----------+ +------------------------+ +-----------------------+ +-----------+
Snapshots                                              Kind [All kinds]  Page size [25]
[ ] NAME              KIND    STATUS  AS OF   OBJECTS  SIZE  EXCLUSIVE BYTES  EXPIRES   :
[ ] pre-rollback-…    Safety  Ready   …            61   …             10 B    Never     :
[ ] before-migration  Manual  Ready   …            60   …             44 B    Never     :
2 snapshots                                                       [Previous] [Next]
Schedules                                                            [+ Add schedule]
NAME     CRON    KEEP RULES  ENABLED  NEXT RUN     LAST RUN                              :
```

### Node: snapshot page

```text
Containers / ux18-shop
Snapshot before-migration                  [Refresh] [Clone] [Restore] [Roll back]
[Objects] [Snapshots] [Lineage]
Details                                                                    [Delete]
Status, Kind, ID, As of, Objects, Versions, Size, Exclusive bytes, Writers waited, …
Objects      Prefix [      ]  [ ] Include noncurrent versions and delete markers  [Clear] [Apply]
[ ] KEY   TYPE   SIZE   CREATED   EXPIRES                                           : (View, Restore this key)
```

### Rollback: as built, and what it should become

```text
As built, safety off                          Recommended
+------------------------------------------+  +------------------------------------------+
| Roll back to before-migration          x |  | Roll back to before-migration          x |
| Make ux18-shop match snapshot … ?        |  | This will change ux18-shop:              |
| Keys the snapshot holds get its value …  |  |   2 keys get the snapshot's value        |
| SAFETY SNAPSHOT                          |  |   1 key is deleted         [Show keys]   |
| [ ] Take a safety snapshot first         |  |   58 keys do not change                  |
| ! Without a safety snapshot …            |  | [x] Take a safety snapshot first         |
| TYPE UX18-SHOP TO CONFIRM                |  |     Kept until you delete it.            |
| [                                      ] |  |                                          |
|                    [Cancel] [Roll back]  |  |                    [Cancel] [Roll back]  |
+------------------------------------------+  +------------------------------------------+
```

### Warden: snapshots page and detail dialog

```text
Snapshots                                 [Refresh] [Clone container] [+ Take snapshot]
[Snapshots 1] [Live bytes] [Held only by snapshots] [Shared with live data 24 B]
Snapshots of shop            Container [shop]  Kind [Any kind]  Page size [25]
Schedules                                                             [+ Add schedule]

+-- before ---------------------------------------------------- x --+
| Status, Container, Kind, … Expires                                |
| OBJECTS  Prefix [    ] [Apply]  [ ] Include noncurrent …          |
| a.txt   String   8 B   11 seconds ago     <- click: record only   |
|                     [Delete] [Roll back] [Restore] [Clone]        |
+-------------------------------------------------------------------+
```

---

## Copy

Every snapshot string in both English catalogs was read. The ones not listed are fine as they are.

| Where | Now | Better |
| --- | --- | --- |
| Node, page subtitle | "Read-only views of a container at one instant, taken by reference: no payload is copied." | "Read-only views of a container at one instant." Memory mode does copy, so the rest is wrong there. |
| Warden, `containerHint` | "… by reference: no payload is copied. …" | Drop "by reference: no payload is copied." for the same reason. |
| Warden, `notSupportedMessage` | "… a controller in Memory mode cannot take, list, or restore them." | "This controller does not support snapshots. Snapshots need PepperX 0.6.0 or later." Memory mode does support them. |
| Node, `disabledHint` | "… (Snapshots.Enabled). Turn them on in the settings to use them." | "Snapshots are turned off on this controller. Existing snapshots stay. An administrator can turn them on with `SnapshotsEnabled`." Until the settings page has the switch. |
| Node, `snapshots.empty` | "No snapshots of this container yet. …" shown under an error | "Snapshots could not be loaded." |
| Node, metric `count` | "Snapshots" | "Manual and scheduled snapshots" |
| Node, `captureStall` | "Writers waited" | "Writes paused for". Use the same words in Warden ("Writer pause"). |
| Kinds | Node: "For a clone", "Safety". Warden: "Implicit (clone)", "Safety (rollback)" | "For a clone" and "Before a rollback", in both |
| `rolledBack`, partial | "ux18-shop rolled back to before-migration." | "ux18-shop was only partly rolled back: 6 keys failed. Roll back again, or roll back to {{safety}} to undo." |
| Warden, `rolledBack` | "… 3 restored, 1 deleted, 5 unchanged." | Add ", 6 failed" whenever it is not zero |
| `safetyOnHint` | "… so you can undo the rollback by rolling back to it." | Add "It is kept until you delete it." |
| Warden, safety off | No text | Reuse the node dashboard's "Without a safety snapshot the rollback cannot be undone: …" |
| `cloneLiveHint` | "Creates a new container as an independent full copy of this container as it is now." | Add "It takes as much space again: {{size}}." |
| `cloneNameHint` | "Must not exist yet. …" | "3 to 63 lowercase letters, digits, or hyphens. Must not exist yet." |
| Node, keep fields | "Keep last", "Hourly", "Daily", "Weekly" | "Newest (snapshots)", "One per hour (hours)", "One per day (days)", "One per week (weeks)" |
| Node, `keepRulesHint` | "Leave all empty to keep every snapshot until its own expiry." | "A snapshot that any rule keeps is kept; the schedule's other snapshots are deleted after each run. Leave all empty to keep every snapshot." Scheduled snapshots are given no expiry here. |
| Node, `keepInvalid` | "Keep rules take whole numbers from 0 to 10000." | "Use a whole number from 1 to 10000, or leave the field empty." |
| Node, `scheduleNameHint` | "Letters, digits, '.', '_', or '-'." | "1 to 64 letters, digits, '.', '_', or '-', starting with a letter or digit." |
| Warden, `nameInvalid` | "Use 1 to 128 letters, digits, '.', '_', or '-'." | Add "starting with a letter or digit"; schedules take 64 |
| `deleteDetail` | "Payloads only this snapshot holds are reclaimed. This cannot be undone." | "Frees about {{bytes}}. This cannot be undone." |
| Deleted container, rollback error | "Container 'ux18-gone' was not found." | "ux18-gone has been deleted, so there is nothing to roll back. Restore into another container, or clone the snapshot." |
| Server, `SnapshotsDisabled` | "… turn them on with PUT /v1.0/admin/settings and SnapshotsEnabled true." | Right for the API. The dashboard should show its own text for this code. |
| Server, restore with no selector | "Name Keys, KeysBase64, or Prefix, or set All …" | Never reaches the user once UX-01 is fixed |

Messages that are already good and should not change: the cron errors ("The minute field takes 0 to 59; '99' is not."),
"Snapshot not found … It may have expired or been deleted", Warden's text for a deleted container, and the copying hint.

---

## Languages

- **Missing keys:** none. All five translations hold every English snapshot key in both catalogs, and nothing extra.
  Values equal to English are real cognates, such as "Cron" and "Version".
- **Untranslated in practice:** every server message is shown in English in all languages: refusals, a schedule's last
  error, warnings, and the automatic description of a safety snapshot ("Taken before rolling back to snapshot …").
  The project's language requirements ask for translation by error code or for the trade-off to be documented (UX-33).
- **Hard-coded:** `ID` and `SHA-256` (`SnapshotDetailView.jsx:238`, `:550`). Harmless in these languages.
- **French:** the node dashboard says "Rétablir" for roll back and "Restaurer" for restore, which mean nearly the same.
  The undo hint, "rétablissez l'instantané de sécurité", reads as "restore the safety snapshot". Warden says "Revenir en
  arrière". Use the Warden wording in both (UX-34).
- **Between the dashboards:** German, Spanish, Chinese and Japanese also use different words for the kinds, the writer
  pause and the keep rules, because the English differs.
- **Layout:** no sideways page scroll, cut-off button or raw key in any language at either width. Two things to watch at
  390 pixels: the four buttons of the snapshot page wrap to two lines in German, and the snapshot ID runs past the edge
  of its card. On Warden the four stacked buttons of the detail dialog take about a quarter of the screen.

---

## Accessibility

What works: dialogs trap focus and give it back to the opener; row menus have arrow keys; snapshot names on the node
dashboard are links; status badges carry text, not only colour; the progress bar has a name and a value.

What does not:

- **Warden object rows cannot be opened with the keyboard.** They react to a click only and have no menu (UX-11).
- **Every row menu is called "Actions".** Containers and storage pages name the row (UX-36).
- **Checkboxes in the object list** are announced as `t:orders/2026/001.json|null`, an internal ID (UX-36).
- **Errors are not tied to their field.** One message at the bottom of the form is announced, but the field has no
  `aria-invalid` or `aria-describedby`, and focus does not move (UX-37).
- **Focus is lost when a dialog changes to its result.** After a clone started, focus was on the page body, because the
  button that had it was replaced (UX-37).
- **Clone progress is silent** until the final toast (UX-37).
- **The toast region is added together with its first message,** which some screen readers skip (`Toast.jsx:27-30`).
- **Object dialog tabs** use the tab role without arrow keys (`SnapshotDetailView.jsx:512`).
- **Enter does not submit** the clone dialog: there is no form element. This was tested on clone only.
- **Explanations in tooltips:** the space figures explain themselves only in a `title`, which touch and keyboard users
  never see.

---

## Grafana

Read from `docker/grafana/dashboards/pepperx/pepperx-storage.json:833` on and
`docker/grafana/provisioning/alerting/pepperx-snapshots.yaml`. Not seen on screen.

The row "Snapshots and clones" has the right eight panels: count, exclusive bytes, copies running, oldest copy, capture
time against the limit, operations by kind and outcome, copy progress, and durations.

- **"Clone copy progress" shows no progress.** It draws objects copied and objects per second on one axis with one unit,
  and has no total, so nobody can tell how far a copy is. Split the two, or call it "Clone copy throughput" (UX-38).
- **Alerts:** three, for a failed schedule, a stall over the limit, and a stuck clone. The first two print the raw
  result of `increase()`, so a mail can read "1.0169 scheduled snapshot(s) failed". Storage alerts format some numbers.
- **The stall alert fires at once** on an attempt that is retried and may succeed. Alert when the capture fails instead.
- **Nothing fires for a failed clone, rollback or restore.** A failed clone leaves the "stuck" alert quiet, because it is
  no longer copying (UX-12).
- **No alert says where to look.** None links to the panel or to the dashboard; the texts name REST calls (UX-38).

---

## Findings

Status, 2026-12-20: every finding is fixed except UX-33, UX-38, and most of UX-34, which are Minor and left as they are. The
plan's SN18 log says how. Line numbers are those of the build that was reviewed.

Paths: `node/` is `dashboard/src/`, `warden/` is `dashboard/warden/src/warden/`. "Mocked" means the server's answer was
simulated.

| ID | Severity | Area | Finding | Recommendation |
| --- | --- | --- | --- | --- |
| UX-01 | Blocker | Warden, restore | "Every object" is the default choice in Restore and always fails with 400, because the client never sends `All` (`warden/api/dataPlaneClient.js:309-314`). It fails for a deleted container too, and leaves an empty target container behind. The node dashboard was fixed earlier; this one was not. | Send `All: true` for that choice, with a test against a real node. Have Warden remove a target it created when the node refuses. |
| UX-02 | Blocker | Warden, browse | A tenant administrator cannot see or download a file from a snapshot. The detail dialog shows the record only (`warden/views/dataPlane/SnapshotModals.jsx:248`, `:387-406`). The only way out is to restore or clone. | Add the value viewer and a Download action, as on the node dashboard. |
| UX-03 | Blocker | Node, schedules | Add schedule with a name already in use replaces that schedule without a warning, keep rules included (`node/components/snapshots/SnapshotDialogs.jsx:745-768`). The form's default is Daily 7, so a schedule that kept a year loses the rest at its next run. Warden replaces too, but says so in the subtitle (`warden/views/dataPlane/SnapshotModals.jsx:919`). | In Add, refuse a name the list already holds and offer Edit, in both dashboards. Better: a create-only condition on the server. |
| UX-04 | Major | Compare, rollback | Neither dashboard can compare a snapshot with the live container, and Roll back does not say how many keys it will overwrite or delete (`node/components/snapshots/SnapshotDialogs.jsx:332-339`). The counts come only afterwards. | Add a dry run to the rollback call. Show its counts and keys in the dialog, and use the same result for a "Compare with live" view. |
| UX-05 | Major | Node, rollback | With safety off, the label is shown as "TYPE UX18-SHOP TO CONFIRM" while the match is case-sensitive (`SnapshotDialogs.jsx:254`, `:355`). Container names are lowercase, so typing what is shown never enables the button. | Use the `as-typed` label style that `ConfirmModal.jsx:97` already uses. |
| UX-06 | Major | Rollback result | A partial rollback reads as a success (mocked). Node: the toast says "rolled back" in a warning colour and the dialog only shows a red 6 (`SnapshotDialogs.jsx:267`, `:302-313`). Warden: the dialog closes and the toast leaves out the failures and warnings (`SnapshotModals.jsx:495-505`). `Succeeded` is never put into words. | Head the result "Rolled back in part", say what to do, and keep the Warden dialog open with the same result view. |
| UX-07 | Major | Warden, rollback | Turning the safety snapshot off gives no warning that the rollback is final (`SnapshotModals.jsx:524-534`). | Show the node dashboard's warning. |
| UX-08 | Major | Warden, lineage | There is no lineage: `readLineage` exists in the client and nothing calls it (`dataPlaneClient.js:340`). Once the clone dialog is closed, the copy's progress cannot be seen anywhere. | Add a lineage card to the container's snapshots, with copy progress. |
| UX-09 | Major | Schedules | Nothing shows which snapshots the keep rules will delete or how much that frees. The node form has no units and does not explain how rules combine (`node/components/snapshots/SnapshotDialogs.jsx:801-819`). | Reword the fields as in [Copy](#copy), then add a preview: "Next run keeps 9 and deletes 3 (about 1.2 GiB)". |
| UX-10 | Major | Node, schedules | Keep rules allow 0 (`node/utils/snapshots.js:47`), which the server refuses. For -1 the message says "from 0 to 10000", which is wrong. | Set the minimum to 1 and reword the message. |
| UX-11 | Major | Warden, keyboard | Object rows in the detail dialog open on click only; there is no link, button or menu (`SnapshotModals.jsx:387-406`). | Make the key a button, or add a row menu with View and Download. |
| UX-12 | Major | Grafana | No alert fires for a failed clone, rollback or restore (`pepperx-snapshots.yaml`). | Add one alert on failed operations, by operation. |
| UX-13 | Major | Node, deleted container | Its snapshots are listed with no "Deleted" mark, and the filter offers live containers only (`node/views/SnapshotsView.jsx:168`). Its tab still offers Take, Clone container and Add schedule, and shows a red "not found" in Schedules. Roll back is offered and fails after confirming, with no way forward (`node/views/ContainerSnapshotsView.jsx:158-165`, `:256`). | Do what Warden does: a badge, no live-container actions, Roll back off with a reason, and a required target for Restore. |
| UX-14 | Major | Node, settings | When snapshots are off, the page says to turn them on "in the settings" (mocked), but the Settings page has no snapshot settings: `SnapshotsEnabled` appears in neither dashboard (`node/i18n/en.json:1368`). | Add a Snapshots group to Settings, or correct the text until then. |
| UX-15 | Major | Warden, schedules | A failing schedule looks healthy. The Last error column is hidden by default (`warden/views/dataPlane/SnapshotsPage.jsx:233`) and nothing else shows the failure. | Show "Last run failed" in the Last run cell, as the node dashboard does. |
| UX-16 | Major | Node, dialogs | Escape, the backdrop and the close button work while a rollback runs (`node/components/Modal.jsx:67-68`, `:114`), although Cancel is off. The rollback goes on, and its result and safety link are lost (tested with a delayed answer). | Keep the dialog open while an operation runs, or show the result when it ends. |
| UX-17 | Major | Node, containers | The container list in Take snapshot and in the filter holds the first 100 containers, with no hint that there are more (`node/views/SnapshotsView.jsx:74`; also `ContainerSnapshotsView.jsx:108`). | Use a search box that queries the server, or allow typing a name. |
| UX-18 | Minor | Memory mode text | The node subtitle, and Warden's hint and "not supported" text, say snapshots copy nothing or do not exist in Memory mode. Both are wrong (`node/i18n/en.json:1359`, `docs/SNAPSHOTS.md:12`, `:364`). | Reword as in [Copy](#copy). |
| UX-19 | Minor | Node, errors | After a failed load (mocked 403 and network failure), the page shows the error and also "No snapshots of this container yet. Take one …" (`ContainerSnapshotsView.jsx:190`, `:267`). | Show no empty text while there is an error. |
| UX-20 | Minor | Node, count | The Snapshots figure leaves out safety and clone snapshots, so it says 1 above a list of 2 (`ContainerSnapshotsView.jsx:197`). | Label it, or count them all. |
| UX-21 | Minor | Names | Schedule names may be 64 characters, but the form allows 128 (`node/utils/snapshots.js:41`, `SnapshotDialogs.jsx:789`). Warden's pattern also accepts a leading '.', '_' or '-' (`SnapshotModals.jsx:38`). | Match the server's rules. |
| UX-22 | Minor | Confirming | Warden asks for the container name even with safety on; the node dashboard only with safety off. | Choose one rule. The node rule fits the risk. |
| UX-23 | Minor | Undo | The result has a link and a hint, not an action (`node/components/snapshots/SnapshotDialogs.jsx:315-327`). | Add "Undo this rollback", which opens the rollback dialog for the safety snapshot. |
| UX-24 | Minor | Node, download | Download opens text and JSON in a new tab; saving it gives the name `object` (`node/views/SnapshotDetailView.jsx:503`). The live object dialog does the same. | Send a file name from the server, or set `download`. Add Download to the row menu. |
| UX-25 | Minor | Clone name | The naming rule is not shown (`node/i18n/en.json:1530`). | Put it in the hint and check it in the form. |
| UX-26 | Minor | Clone failure | With "Wait" on, a failed copy leaves the form open and ignores the clone record in the answer (mocked; `node/…/SnapshotDialogs.jsx:636-637`, Warden `SnapshotModals.jsx:767-768`). The server's text does say to delete the partial copy; the dialog gives no way to do it. | Show the failed state from the record, with "Open container" and "Delete partial copy". |
| UX-27 | Minor | Lineage | A finished clone keeps a full progress bar (`node/views/ContainerLineageView.jsx:139-141`). Links to the source stay when the source is gone (`:122`, `:131`; read in code). | Show a "Ready" badge when done, and mark a deleted source. |
| UX-28 | Minor | Clone cost | Nothing says that a clone takes its full size again. | Show the size in the clone dialog. |
| UX-29 | Minor | Node, schedules | The reason for a failed run is only a tooltip (`ContainerSnapshotsView.jsx:396-400`). There is no on/off in the row menu; Warden has one. | Show the reason under the row, and add Enable/Disable. |
| UX-30 | Minor | Delete | The dialog does not say how much is freed. Nothing explains that shared bytes are freed only when the last snapshot that holds them goes. | Show the figure and its age. For several, say "at least". |
| UX-31 | Minor | Warden, finding it | The container row menu has no Snapshots entry; the node dashboard's has (`node/views/ContainersView.jsx:570-571`). | Add it. |
| UX-32 | Minor | Warden, picker | The container list loads once (`SnapshotsPage.jsx:334-349`), so a new clone is missing until a reload. Deleted containers are reached only through the full list. In the row menu, Roll back is off with no reason (`:390`), though the menu can show one. | Reload it with Refresh and after a clone. List deleted containers that have snapshots. Pass `reason`. |
| UX-33 | Minor | Languages | Server messages are English in every language. | Translate the snapshot error codes in the client, or document the trade-off. |
| UX-34 | Minor | Words | French "Rétablir" and "Restaurer" are easily confused (`node/i18n/fr.json:1479`, `:1498`). Kinds, writer pause and keep rules are named differently in the two dashboards. | One glossary for both catalogs. |
| UX-35 | Minor | Safety snapshots | Nothing says that they never expire and go on holding space. | Say so in the dialog, or offer an expiry for them. |
| UX-36 | Minor | Accessibility | Every row menu is named "Actions" (`ContainerSnapshotsView.jsx:253`, `:409`; `SnapshotsView.jsx:222`; `SnapshotDetailView.jsx:384`). Object checkboxes are named by an internal ID (`node/components/DataTable.jsx:271`). | Name both after the row, as `ContainersView.jsx:563` does. |
| UX-37 | Minor | Accessibility | Form errors are not tied to fields, focus is lost when a dialog changes to its result, and clone progress is not announced (`node/components/snapshots/SnapshotDialogs.jsx:66-80`, `:360-364`, `:653-656`, `:695-699`). | Pass errors to `Field`, move focus to the result heading, and announce progress at a few steps. |
| UX-38 | Minor | Grafana | "Clone copy progress" mixes two units and has no total (`pepperx-storage.json:1231`). Alert numbers are not rounded, the stall alert fires on retried attempts, and no alert links to a panel (`pepperx-snapshots.yaml:24`, `:45`, `:52`). | Split or rename the panel, format the values, alert on failed captures, and add links. |
| UX-39 | Minor | Page title | The browser tab says "PepperX \| Containers" on every snapshot page of a container (`node/utils/pageTitle.js`). | Put the container and page in the title. |

Summary: 3 Blockers (UX-01 to UX-03), 14 Majors (UX-04 to UX-17), 22 Minors (UX-18 to UX-39).
