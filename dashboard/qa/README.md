# Dashboard QA scripts

Playwright scripts that catch regressions unit tests cannot: layout that breaks at a particular
width, a theme that renders unreadable text, a locale whose longer strings overflow their container,
and console errors that only appear against a live server.

All of them need a PepperX node and the dev server running:

```bash
# terminal 1, a node with some data in it
PepperX.Server

# terminal 2
cd dashboard && npm run dev
```

Playwright is not a dependency of the dashboard, so install it on demand:

```bash
npm install --no-save playwright
npx playwright install chromium
```

The scripts read these environment variables:

| Variable | Default | Meaning |
|---|---|---|
| `PEPPERX_DASHBOARD` | `http://localhost:3000` | The dev server |
| `PEPPERX_ENDPOINT` | `http://localhost:8100` | The node's REST endpoint |
| `PEPPERX_QA_PREFIX` | none | Prefix for screenshot and report names, so a Durable and a Memory sweep can share one directory |
| `PEPPERX_QA_BULK` | on | `visual.mjs` only: `0` skips the multi-delete pass |
| `PEPPERX_QA_VERSIONED_CONTAINER` | none | `modals.mjs` only: a container with versioning enabled and an overwritten key, for the version listing and history dialog; unset skips them |
| `PEPPERX_ANALYTICS_MOCK_MODE` | none | With the mock, answer as `Durable` (three nodes, one not live) or `Memory`, whatever the node's mode |
| `PEPPERX_DOWNLOAD_BASES` | `PEPPERX_DASHBOARD=PEPPERX_ENDPOINT` | `downloads.mjs` only: space-separated `dashboard=endpoint` pairs, for example a loopback and a LAN address, so an insecure non-loopback origin is covered |
| `PEPPERX_ANALYTICS_MOCK` | none | Turns on the dashboard's dev-only analytics mock (`data`, `empty`, `disabled`, `partial`, `nokeys`) so the Analytics tabs have data on a node without `/v1.0/admin/analytics`. Needs the dev server, not a production build |

Run each sweep once against a Durable node and once against a Memory node: several views and dialogs
differ by mode.

```bash
PEPPERX_ENDPOINT=http://127.0.0.1:8000 PEPPERX_QA_PREFIX=durable node qa/visual.mjs ./qa-output
PEPPERX_ENDPOINT=http://127.0.0.1:8100 PEPPERX_QA_PREFIX=memory node qa/visual.mjs ./qa-output
```

## visual.mjs

Every route at 1280 / 768 / 390 px in both light and dark themes. Fails on any console error,
uncaught exception, or horizontal page overflow. The routes include every Analytics tab
(`/analytics/<tab>?range=day`), a deep link with filters, a custom window, and the `/requests`
redirect, and the Snapshots pages (`/data/snapshots`, and the Snapshots and Lineage tabs of `telemetry`). Without the
mock, a node that lacks the analytics routes answers them with 404 and the views show their "not available on this node"
state; those 404s are counted in the report, not failed. A node without snapshots (`Snapshots.Enabled` off) answers the
snapshot routes with 409, which is counted the same way. On
the Analytics routes it also fails on any element that scrolls sideways, at every width; a data table
wider than the viewport scrolls inside its frame and is listed in the report as a note.

It also runs a multi-delete pass on the Containers page at 1280 and 390 px in both themes: it creates
three `qa-bulk-` containers (one holding an object), selects them, deletes one behind the page's back so
the run shows a partial failure, and deletes the rest from the page. It touches only the containers it
creates; `PEPPERX_QA_BULK=0` skips it.

```bash
node qa/visual.mjs ./qa-output
```

## locales.mjs

Every supported locale (en, es, fr, de, zh, ja, read from `src/i18n/localeRegistry.js`) across the
main routes, the Snapshots pages, and every Analytics tab. Checks that `document.documentElement` carries the right
`lang` and `dir`, that nothing overflows, and that no raw `analytics.*` or `snapshots.*` translation key is printed.

```bash
node qa/locales.mjs ./qa-output-locales
```

German and Spanish run longest and Chinese and Japanese exercise CJK line breaking, so overflow
problems show up there first.

## modals.mjs

The dialogs added in v0.2.0, in both themes: the value viewer for every value type, its command
console, the envelope editor, the restart confirmation, the mode-switch confirmation (cancelled, never
confirmed), the backup form (Durable only), and the snapshot dialogs (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12) on the
Snapshots tab of the QA container: take snapshot, clone container, and add schedule (opened, never submitted). For each it checks that focus starts inside the
dialog, Tab and Shift+Tab stay inside it, Escape closes it, and focus returns to the control that
opened it. It records the Tab order in the report.

Binary and empty keys (M24): load `SET "\xff\x00abc" bin`, `HSET "h:\xff" f v`, and `SET "" empty` over
RESP into the same container. The sweep opens the binary string and the binary hash through
`?keyBase64=` (the dialog shows `"\xff\x00abc"` and the "binary" badge, with the same keyboard checks),
opens the empty key's `?key=` link on the console tab, checks both badges in the listing, and checks that
the empty key's row disables View and the other object-route actions with a tooltip and offers "Open
in console".

It also checks the Analytics view selector (four groups, no tab roles, the region labelled by the
heading; choosing a view keeps the query string and focus, type-ahead works, and the back button
returns) and, with `PEPPERX_ANALYTICS_MOCK` set, a chart by keyboard (arrow keys move between buckets
with a tooltip, Enter sets a custom window shown as a chip, the chip clears it), the protocol filter
(after choosing REST the data table of "Requests by protocol" has the bucket and REST columns only, and
a chip shows the filter), the disk chart's node selector in Durable mode (it writes the shared `node`
parameter), and the Analytics reset confirmation in Settings.

S3 attributes (S3_IMPROVEMENTS_PLAN.md S23): the upload dialog with its "S3 attributes" section open, with the
same keyboard checks, and the Details tab of `qa-s3-attributes.txt`, which the sweep writes into the container
over REST with user metadata (one value RFC 2047 encoded), `Content-Disposition`, and `Cache-Control`. It checks
that the section shows the `x-amz-meta-` names, the decoded value, the content header, and the default CRC64NVME
`FULL_OBJECT` checksum (a node with `S3.DefaultChecksumAlgorithm` `None` reports the checksum as missing).

Snapshots: on a node that offers them, the sweep takes one snapshot `qa-snap-<time>` of the QA container over REST
(retention one day) and deletes it at the end. On it, it opens the row menu's Roll back, Restore, and Clone dialogs
with the same keyboard checks, checks that Roll back is disabled after unchecking the safety snapshot until the
container's name is typed, screenshots the snapshot's page, and opens `str:1` in it. A node without snapshots skips
these and says so.

The value viewers read one key per type from the container `resp0` (RESP database 0; override with
`PEPPERX_QA_CONTAINER`): `str:1`, `h:1`, `l:1`, `s:1`, `z:1`, `stream:1`, `geo:1`, `hll:1`, `json:1`,
`bf:1`, `cf:1`, `cms:1`, `topk:1`, `td:1`, `ts:1`, `vs:1`. Write them over RESP first; a missing key is
reported.

```bash
node qa/modals.mjs ./qa-output-modals
```

## storage.mjs

Cluster, the Storage pages, the pages that show storage (Home, Containers, Backups, Capacity, Settings), and
their dialogs, at 1280, 768, and 390 px in both themes. It fails on a console error, sideways overflow of the
page, a translation key or an unfilled value in the text, and a dialog that does not open. It changes nothing
on the server. A dialog that the cluster does not offer (Memory mode, one storage node) is listed as "not
offered here". `PEPPERX_QA_LOCALE` sweeps the pages in another language, without the dialogs, and
`PEPPERX_QA_ONLY=volumes,policies` limits the sweep. Sweep a cluster of several storage nodes, a single
node, and Memory mode, and use `PEPPERX_QA_PREFIX` to keep the screenshots apart.

```bash
PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://127.0.0.1:8000 node qa/storage.mjs ./qa-output-storage
```

## downloads.mjs

On every Analytics view, in both themes, downloads one CSV and one PNG through a chart's share menu
(Playwright's download event) and checks them: the CSV has a UTF-8 byte order mark, a header row, and
a safe `pepperx-...` file name; the PNG has the PNG signature, decodes, is at least 2x, and is not
blank. Hot spots has tables only, so it must offer CSV and no PNG. Run it with a loopback base and a
LAN address in `PEPPERX_DOWNLOAD_BASES` to cover plain http on a non-loopback host.

```bash
node qa/downloads.mjs ./qa-output-dl
```

## files.mjs

The Files tab against a running node. It makes two containers of its own and deletes them. It checks that names with
spaces at the ends, Unicode, quotes, HTML, `%`, `{{ }}`, and backslashes are shown as stored, and that rename and delete
act on exactly the chosen one, by reading the folder back over REST after each. Also upload with each answer to a taken
name, folder upload, download (bytes compared), zip download (read with `python3`), move, a folder that is not empty, a folder of 450 files (page by page),
permissions, the empty and missing states, and three widths in both themes.

```bash
PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://127.0.0.1:8000 node qa/files.mjs ./qa-output-files
```

## mount.mjs

From nothing to a mounted share with the dashboard alone: it creates a container, an NFS export, an SMB account, and a
share, then pastes the Linux commands of the Connect page into a terminal in a client container, for every NFS version,
the `/etc/fstab` line, and SMB. It writes and reads a file over each. The head of the script says what the node and the
client container need. It removes what it made.

```bash
PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://px-node:8000 \
  PEPPERX_QA_RESOLVE=px-node:8000=127.0.0.1:8000 PEPPERX_QA_CLIENT=px-client node qa/mount.mjs ./qa-output-mount
```

## files-pages.mjs

The Files tab, its dialogs, and the pages that share a container: six languages at 1280 and 768 px, accessibility with
axe-core (WCAG A and AA) in both themes, a journey with the keyboard alone, and the loading and error states. It needs
`npm install --no-save playwright axe-core`, takes the variables of `files.mjs`, and also runs through Warden.

```bash
PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://127.0.0.1:8000 node qa/files-pages.mjs ./qa-output-files
```

## Files through Warden

`files.mjs` and `files-pages.mjs` run the same checks against the Warden dashboard. `warden/qa/tenant.mjs` makes a tenant with an administrator and
writes the signed-in session, which `PEPPERX_QA_SESSION` names; see `warden/qa/README.md`.

Every script writes screenshots plus a report into the output directory. Review the screenshots
even when the report is clean: they catch what assertions cannot, like a chart with colliding axis
labels or a card with an unbalanced header.
