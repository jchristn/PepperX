# PepperX Dashboard

An administrative console for operating a PepperX controller in either mode (Durable or Memory):
containers and objects with a viewer and editor for every data type, a command console, the Query
Engine, backups, container snapshots and clones, cross-container metadata search, capacity, memory, and cluster health, request
history, and an API explorer. Version 0.6.0, alpha.

```bash
npm install
npm run dev      # http://127.0.0.1:3000
```

The dashboard is a static single-page app. It talks to a controller directly from the browser and has no
backend of its own. The controller address is entered on the connect screen at runtime, not baked in at
build time, so one build can point at any controller.

---

## Structure

```
src/
  main.jsx            Entry point. Applies the theme before React mounts.
  App.jsx             Routes.
  index.css           Design tokens (light + dark) and base element styles.
  styles/
    components.css    Component styles. Every value comes from a token.
  context/
    AppContext.jsx    Endpoint, client, theme, locale, health polling, toasts.
    SettingsScope.jsx Where the settings page saves: every controller, or the one that answers.
  hooks/
    useFormatters.js  Locale-bound formatting helpers.
    useAsync.js       Request state with a stale-response guard.
    useAnalyticsParams.js  Analytics range and filters in the query string.
  utils/
    api.js            ApiClient, the single point of backend access.
    snapshots.js      Snapshot helpers, and the route inventory of the Snapshots pages.
    keyRenames.js     Renamed keys: links, the Home line and its dismissal, whether a container has any.
    analytics.js      Analytics tab keys, protocol colors, URL parsing, window arithmetic.
    analyticsMock.js  Dev-only mock of /v1.0/admin/analytics, also used by the tests.
    navigation.js     Sections (Data, Storage, File sharing, Node), their tabs, and the old URLs that redirect to them.
    valueTypes.js     Value types, envelopes, notification flags, geohashes, command replies.
    search.js         FT.SEARCH and FT.AGGREGATE builders.
    snippets.js       Client snippets for the Connect page.
    storageSettings.js The Settings Storage fields: live or restart, validation, partial update.
    scripts.js        Lua script calls, and the Settings fields for scripts.
    clusterSettings.js Settings with one value for all controllers: names, values, and what became of a change.
  i18n/
    index.js          i18next init, imported before first paint.
    localeRegistry.js Supported locales, normalization, document lang/dir.
    formatters.js     Intl wrappers, each taking an explicit locale.
    resources.js      Catalogs.
    en/es/fr/de/zh/ja.json  Translation catalogs.
  components/         Shared UI. Built before the views, and used by all of them.
    values/           The value viewer per type, the envelope editor, the command console, and the Lua script editor.
    analytics/        Analytics tabs, toolbar, ChartFrame, and the SVG chart kit.
    files/            The NFS export dialog and its folder picker.
    snapshots/        Container tabs, snapshot columns, and the snapshot, rollback, restore, clone, and schedule dialogs.
  views/              One file per route.
    analytics/        One lazily loaded panel per Analytics tab.
qa/                   Playwright QA sweeps. See qa/README.md.
```

### Conventions worth knowing before changing anything

**Views never call `fetch`.** Everything goes through `ApiClient` in `utils/api.js`, so paging,
error shapes, and header conventions stay consistent. Adding an endpoint means adding a method there.

**No hardcoded colors.** `index.css` defines semantic tokens (`--color-surface`, `--color-danger`,
`--color-chart-1`) for both themes. A component referencing a hex value will look wrong in one of
them.

**Every user-visible string goes through `t()`.** Adding one means adding it to all six catalogs;
a test asserts the key sets match exactly, so a missing translation fails the build rather than
silently falling back to English.

**Formatters take an explicit locale.** `i18n/formatters.js` never calls `toLocaleString` without
one: the browser default would drift from the language the operator selected. `useFormatters()`
binds the active locale so components do not have to thread it through.

**Tables use `TableFrame`.** It composes the pagination strip, optional bulk-action bar, and table so
paging behaves identically everywhere. `DataTable` alone is for inline card tables with no paging.

**Multi-delete.** Tables of deletable records (containers, objects, multipart uploads, backups, request
history) have a checkbox column with a select-all for the page, a bar with the count, "Delete selected",
and "Clear selection", a confirmation that names the count, and a list of the rows that could not be
deleted and why (they stay selected).

**Related pages are tabs, not sidebar entries.** The sidebar has eight entries: Home, Data, Analytics,
API Explorer, Cluster, Storage, File sharing, and Controller. Data (`/data/<tab>`) holds Containers, Objects, Uploads, Search,
Query, Backups, and Snapshots; Storage (`/storage/<tab>`) holds Overview, Volumes, Policies, Jobs, and Rebalance; File sharing
(`/files/<tab>`) holds NFS exports, SMB shares, SMB accounts, Open files and locks, and Renamed keys; Controller
(`/node/<tab>`) holds Capacity, Connect, and Settings. Each tab is a link with its own URL
(`SectionTabs.jsx`), so back, forward, and bookmarks land on it; the section URL opens the first tab. The
old top-level URLs (`/containers`, `/containers/:container`, `/capacity`, `/settings#analytics-settings`,
...) redirect to their tabs and keep the query string and hash. A new page joins a section in
`utils/navigation.js` rather than adding a sidebar entry.

**Row menus are portaled.** `ActionMenu` renders into `document.body` with fixed positioning to
escape the table's `overflow: auto` wrapper. The same applies to `Modal` and the toast host.

---

## The chart

`components/ActivityChart.jsx` is hand-rolled SVG rather than a charting library, because the
library would be the larger part of the bundle for one chart. Before modifying it, know the two
techniques it relies on:

- **The bucket skeleton is generated client-side** and the server's buckets are merged onto it, so a
  time window always renders the same number of bars regardless of what the server returns.
- **A fixed internal coordinate space with `width="100%"`** makes it fluid with no resize observer.

Axis labels are thinned by measuring a real rendered label rather than guessing a character count,
because label width varies widely across locales.

The range control is `components/TimeRangeControl.jsx`, an `aria-pressed` button group inside
`role="group"`: last hour, day, week, or month everywhere, and "Last 90 days" on Analytics.
`ActivityChart` renders it by default (`showRangeControl`), so Home keeps the four presets (a controller keeps
30 days of request history by default); the Analytics page turns it off and puts one control in its
toolbar instead.

---

## Analytics

The Analytics page, `/analytics/:tab` (`views/AnalyticsView.jsx`) in the Observability group of the
sidebar, charts the controller's built-in analytics: requests, errors, latency (time to first byte and
total), throughput, connections, capacity, keyspace counters, and hot spots, over the last hour, day,
week, month, or 90 days. The controller's `range` stops at `month`, so "Last 90 days" is sent as `fromUtc`,
`toUtc`, and `bucketMinutes=360` (the six-hour tier keeps 90 days). It reads only the rollups of Phase M25 from `GET /v1.0/admin/analytics/{series,
breakdown,histogram,gauges,live,slow-requests,top-keys,catalog}` through `ApiClient.analytics*()`
methods, one per route, with the field names of the M25.6 contract; the catalog fills the filters.
What the numbers mean, per protocol, is in [`ANALYTICS.md`](../docs/ANALYTICS.md).

**Routes.** `/analytics` redirects to `/analytics/protocols`, and an unknown view does too. `/requests`
redirects to `/analytics/requests`; both keep the query string, so old links land on the same data.
The view is part of the route, so back and forward move between views.

**View selector.** A native, labelled `<select>` (`components/analytics/AnalyticsViewSelect.jsx`,
label "View") replaces a row of tabs, with the eleven views in four `<optgroup>`s: Traffic (request
history, requests by protocol, throughput and payloads), Performance (latency, error rates), Resources
(active connections, multipart uploads, capacity, containers and objects), and Insights (keyspace, hot
spots). Changing it navigates to `/analytics/<view>` with the same query string; focus stays on the
select. The page heading names the current view, and the content region (`<section
aria-labelledby>`) is labelled by that heading. Only the active panel mounts, and each is `React.lazy`.

**One toolbar, outside every chart.** The layout is header, toolbar, panel. The toolbar is one
wrapping row: the view selector, the range control, the custom window chip, the TTFB/Total switch on
Latency, the protocol, operation, container, and controller (Durable only) filters filled from `/catalog`,
auto refresh (key `analytics`, default 30 s, skipping a tick while a load is running), and a refresh
button. A filter that is set is outlined and shows as a removable chip under the row, with "Clear
filters". Every chart on a view reads its window and filters from the toolbar through
`AnalyticsContext`; no chart has a range control of its own. Range and filters live in the query
string (`range`, `from`, `to`, `protocol`, `operation`, `container`, `node`, `latency`), parsed and
written by `hooks/useAnalyticsParams.js`, so switching views keeps them and a link such as
`/analytics/latency?range=week&protocol=Resp&operation=GET` pins all of it. Clicking a bar (or Enter on
a focused bucket) narrows the window to that bucket; a table row sets a filter. Nothing on the page
scrolls sideways at any width except a data table wider than a phone, inside its own frame.

**Filters on every request.** Series, breakdown, histogram, slow requests, and top keys get every
toolbar filter. Gauges take only `container` (where the gauge has a container dimension) and `node`
(contract clarification 22: `protocol` there is a 400), so a gauge chart that a set filter cannot
narrow says so in a note ("Not narrowed by Protocol: ..."). Connection gauges carry a protocol
dimension, so the Connections view narrows them to the chosen protocols itself. Hide 404 on Error rates
sends `excludeStatus=404`, so chart, tiles, and table agree.

**Not kept per container.** With the container filter set, the charts that need figures the controller keeps
controller-wide only (RESP command families, the "by API" tables, the size and first-byte histograms, the
status code, error kind, and client tables, and the "hide 404" toggle) say "Not kept per container"
without asking the controller, and every other chart on the tab loads. A `403` shows "Not available for your
role" rather than an error banner.

**Disk.** On Capacity (Durable), "Disk used and free" is one series for the cluster: what clients can store over all storage
nodes. The Controller filter does not change it. Memory mode shows the chart's not-applicable state.

**Charts.** Hand-drawn SVG, no chart dependency: `StackedBarChart`, `MultiLineChart` (percentile
lines and a dashed average, gaps for missing readings, optional limit line), `HistogramChart` (log
scale), and `StackedAreaChart`, sharing `chartKit.jsx`. Each bucket is focusable with a roving
`tabIndex` and an HTML tooltip with `role="tooltip"`, so no chart needs a mouse. Protocols keep one
color and dash pattern on every tab (`PROTOCOL_STYLE`, `--color-chart-1..8` in both themes).

**Charts size to their container.** `ChartCanvas` measures the chart with a `ResizeObserver` and uses
that width as its coordinate space, so labels keep their size on a phone and no chart scrolls sideways.

**ChartFrame.** Every chart sits in `components/analytics/ChartFrame.jsx`: a `<figure>` with title,
legend, a `<figcaption>` summary sentence built from the data, a "Show data table" toggle, a share
menu, and the states: loading, error with retry, no data in the window, analytics disabled (with a link to
Settings), not applicable in this mode, partial (`Partial: true`), and not available on this controller (the
controller answers 404 for the analytics routes, for example a build without them). Gaps (`SampleCount: 0`)
are drawn as gaps, never as zeros.

**Share menu.** Each frame's header has a share button (`components/analytics/ShareMenu.jsx`,
`aria-haspopup="menu"`, label "Share or download") with "Download CSV" wherever the frame has tabular
data and "Download PNG" wherever it draws an SVG chart. Up, Down, Home, and End move in the menu;
Escape closes it and returns focus to the button; a click outside closes it. Downloads use a `Blob`,
an object URL, and a temporary `<a download>` (`utils/chartExport.js`); nothing needs a secure
context, so they work over plain http on any host. The CSV is the data table's rows and columns (RFC
4180 quoting, UTF-8 with a byte order mark, ISO 8601 UTC times, raw numbers with units in the headers,
the current range and filters). The PNG inlines the computed styles of the chart's SVG (the current
theme's colors, system fonts), draws it on a canvas at the device pixel ratio (at least 2x) on the
theme's background, with the title, range, filters, and legend as a caption. Files are named
`pepperx-<view>-<chart>-<range>-<yyyyMMdd-HHmmss>.csv` or `.png`.

**Settings.** `components/AnalyticsSettings.jsx` adds an Analytics section to Settings (recording,
intervals, retention per tier, the Memory-mode limit, slow requests, key and client capture), saved
through the flat `Analytics*` fields of `PUT /v1.0/admin/settings`, and a typed-confirmation reset
(`DELETE /v1.0/admin/analytics?confirm=true`).

**Mock mode (development only).** Until a controller serves the analytics routes, a development build can
answer them itself from `utils/analyticsMock.js`, shaped exactly like the contract:

```bash
VITE_PEPPERX_ANALYTICS_MOCK=1 npm run dev     # or, in the browser console:
localStorage.setItem('pepperx.analyticsMock', 'data')   # data, empty, disabled, partial, nokeys
```

`?analyticsMock=data` in the URL works too, and `localStorage.setItem('pepperx.analyticsMockMode',
'Durable')` makes it answer as a three-controller Durable cluster (one controller not live) on a Memory controller. The
mock applies every filter before aggregating, exactly as the server will (groups restricted to the
chosen protocols, totals and percentiles recomputed, `excludeStatus`, a 400 for `protocol` on gauges).
The page shows a "Mock data" badge while it is on. The production build compiles the check to `null`
and never bundles the mock. Everything else (request history, Settings) still talks to the controller.

---

## Cluster and Storage

The controllers, the storage nodes, and the protection of stored data. The design is
[`design/storage/UX.md`](../design/storage/UX.md). Route inventory:

| Route | View | Reads | Changes |
|---|---|---|---|
| `/cluster` | `ClusterView` | `admin/cluster`, `storage/nodes`, `storage/health`, `storage/jobs` | drain, cancel drain, return to service, retire a storage node |
| `/cluster/storage-nodes/:id` | `StorageNodeView` | `storage/nodes/{id}`, `storage/volumes`, `storage/jobs` | the same, and for its volumes |
| `/storage/overview` | `StorageOverviewView` | `storage/health`, `storage/nodes`, `storage/policies`, `storage/orphans` | delete files without a record |
| `/storage/volumes` | `VolumesView` | `storage/volumes` | drain, cancel drain, return to service, retire a volume |
| `/storage/policies` (`?edit=ID`) | `PoliciesView` | `storage/policies` | create, edit, make default, delete, re-protect |
| `/storage/jobs` (`?job=ID`) | `StorageJobsView` | `storage/jobs` | retry, cancel; links to `/jobs` |
| `/storage/rebalance` | `RebalanceView` | `storage/rebalance/plans` | new dry run |
| `/storage/rebalance/:id` | `RebalancePlanView` | the plan and its moves | execute, pause, resume, cancel, discard, retry |

Home has a banner and lines under Needs attention, Containers has the protection of a container, Capacity has
the space left and used on disk, and Settings has the Storage nodes card.

- **The rules are in `utils/storage.js`**, without React: names, what may be done in which state, what a policy
  survives, and how a refusal reads. A refusal is translated from its `Error` and `Context`; the English
  message of the server is the fallback.
- **The server decides.** A dialog sends the request and shows the 409 inside, and stays open. Retiring with
  data loss takes a second, typed confirmation that carries the numbers of the first answer.
- **`useLive` keeps the last good answer** when a later load fails, with its age in a banner, and polls every
  5 seconds while work is in progress and no dialog is open. Health that could not be loaded reads "Cannot
  tell", never healthy.
- **Memory mode shows the same pages read-only**: no create buttons, and the menu entries say why they are off.

---

## Jobs

`/jobs` (`JobsView`, FP3.10) shows every background job of every kind in one place: folder renames, deferred deletes,
expiry sweeps, and the data protection kinds (repair, drain, re-protect, rebalance, file cleanup). It reads
`/v1.0/admin/jobs` (list, with `kind`, `state`, and `container` filters and server paging), `/jobs/summary`,
`/jobs/kinds`, `/jobs/schedules`, and `/jobs/liveness`; `?job=ID` opens one job (`/jobs/{id}`).

- Summary: pending (queued, running, or failed), failed, and the lag, then the same per kind with units per second and
  a totals row. A kind's name filters the list to it.
- Jobs: kind, state, progress in units done of total (keys, objects, or extents), container, attempts, created.
- Detail: progress in units and bytes, the payload as JSON, the lease owner (`OwnerNodeId`), lease epoch and expiry,
  attempts and the next one, error and error code, schedule and parent job, and the timestamps. Cancel
  (`/jobs/{id}/cancel`, after a confirmation) is enabled only when the job is `Cancellable`; Retry (`/jobs/{id}/retry`)
  only when it is Failed. A data protection job links to its page under Storage jobs, which keeps the failed extents.
- Schedules: on or off (a checkbox, `PUT /jobs/schedules/{id}` with `Enabled`), the timing (an interval in seconds
  from 1 to 2,592,000 or a cron expression, never both), Reset to defaults when the schedule was changed, Run now
  (`/jobs/schedules/{id}/run`), last result, last run, next run, runs, and failures.
- Liveness: each loop's state, last tick, time since it, ticks, failures, and last error.

Storage jobs and Jobs link to each other. Home lists failed jobs of every kind under Needs attention (from the job
summary), with a link to `/jobs?state=Failed`; a controller without the jobs routes keeps the failed storage jobs line.

---

## Internationalization

Six locales: English (the source), Spanish, French, German, Chinese (Simplified), and Japanese,
registered in `i18n/localeRegistry.js`. Each falls back to English for a missing key, and a test
asserts that every catalog has exactly the English key set.

Switch locales from the topbar, or pin one with `?lang=de`.

---

## Testing

```bash
npm test          # component, formatter, and Analytics tests
npm run lint
```

Set `PEPPERX_ANALYTICS_MOCK=data` for the sweeps to cover the Analytics tabs against a controller that does
not serve the analytics routes yet (see [`qa/README.md`](qa/README.md)).

The Playwright sweeps in [`qa/`](qa/) catch what unit tests cannot: layout that breaks at a
particular width, a theme that renders unreadable text, a locale that overflows its container. They
need a running controller and dev server:

```bash
npm install --no-save playwright
node qa/visual.mjs ./qa-output           # every route, Analytics tabs included, × 3 widths × 2 themes
node qa/locales.mjs ./qa-output-locales  # all six locales
node qa/modals.mjs ./qa-output-modals    # dialogs, the Analytics view selector, filters, both themes
node qa/downloads.mjs ./qa-output-dl      # CSV and PNG downloads on every Analytics view, both themes
```

Each script prints the problems it finds, or a CLEAN line. `visual.mjs` reports console errors, page
errors, and horizontal overflow; `locales.mjs` reports page errors and overflow; `modals.mjs` reports
console errors, page errors, and focus problems; `downloads.mjs` reports page errors and bad CSV or
PNG files. Review the screenshots even when the report is clean: they catch things assertions do not,
like colliding axis labels or an unbalanced card header.

---

## Building

```bash
npm run build     # -> dist/
```

Serve `dist/` from any static host. It must fall back to `index.html` for unknown paths, or reloading
a route like `/data/containers` returns a 404. See [`../docker/dashboard/nginx.conf`](../docker/dashboard/nginx.conf)
for a working configuration.

---

## Per-container caching

Each container has an in-memory read cache for strings in Durable mode (a Memory-mode controller has no
cache, and the panel says so), configured from the Containers view. The create
modal exposes a Caching section that mirrors the server's defaults (enabled, LRU, 1,000 objects, a
256 MiB memory cap, evict 10, and a 1 MiB per-object ceiling); leaving it on creates the container
exactly as the server would by default. The container detail modal reads the live settings and
per-controller statistics through `ApiClient.containerCache(name)` (hit rate, cached-object count, cache
memory, hits, misses, and evictions), and its edit mode saves changes via
`ApiClient.updateContainerCache(name, settings)` and refreshes the displayed stats. A memory cap or
per-object ceiling of `0` means no limit. All labels live under the `cache.*` translation keys.

## RESP (Redis) database index

A container can be addressed over the RESP protocol by an explicit database index: a Redis client
that issues `SELECT n` with a container's assigned index reaches that container instead of the
default `resp{n}`. The index is unique across all containers and must fall within the controller's
`Resp.DatabaseCount` (16 by default) to be reachable. The Containers view exposes this in both the
create modal (an optional field, blank means unset) and the container detail modal, read in
view mode ("Not set" when unassigned) and editable in edit mode, where clearing the field releases
the index. Edits save through `ApiClient.updateContainerRespIndex(name, index)` (`null` to clear); a
`409` means the index is already claimed by another container and a `400` means it was negative. The
dashboard validates only that the value is a whole number `>= 0`; it does not know the controller's
`DatabaseCount`, so the upper bound is left to the server. All strings live under the `resp.*`
translation keys.

## In-progress multipart uploads

The container detail modal lists the container's in-progress multipart uploads: uploads that
were initiated but never completed or aborted, which hold storage until they finish or expire. The
list loads when the modal opens through `ApiClient.containerMultipartUploads(name)` (which caps at
`maxUploads=1000`) and shows the object key, upload ID, and initiated/expires times. An **Abort**
action on each row calls `ApiClient.abortMultipartUpload(name, uploadId)` behind a confirmation, then
refreshes the list; the abort is idempotent server-side. When there are none, the panel shows an
empty state. All strings live under the `multipart.*` translation keys.

## Object versioning

Containers can keep every version of their objects (`S3_VERSIONING_PLAN.md`). The Containers table has a
Versioning column, and the container detail a versioning section (`components/Versioning.jsx`): the state
(Unversioned, Enabled, Suspended), the noncurrent versions, noncurrent bytes, and delete markers, Enable
and Suspend (Enable warns first: a container cannot return to unversioned once enabled), and the retention
settings (delete noncurrent versions after 1 to 36500 days, keep 1 to 100 newer noncurrent versions,
remove expired delete markers; an empty field is not set). Each change is applied at once with
`ApiClient.setVersioning` or `setRetention`.

On the Objects page of a versioned or suspended container, "Show versions" swaps the object table for the
version listing (`ApiClient.listVersions`, paged by key and version markers), which also lists keys whose
latest version is a delete marker. A row's Versions action opens that key's history. Each version offers
Download (`versionId`), Restore as current (`restoreVersion`, a copy to a new current version), and
Delete permanently (behind a confirmation that it cannot be undone); a latest delete marker offers
Undelete, which deletes the marker by its version ID. Delete markers offer no download: reading one by
its version ID answers 405. Capacity shows each container's noncurrent figures, and the backup form has
"Include all versions". Strings live under `versioning.*`.

## Renamed keys

The keys the 0.7.0 upgrade renamed so every key is also a valid file path (F20, `design/files/UX.md` U13), from
`GET /v1.0/admin/key-renames`. They show in three places:

- **File sharing > Renamed keys** (`KeyRenamesView`, `/files/key-renames`): container, old key, new key, rule, and when,
  filtered by container and rule (`?container=` and `?rule=`, so other pages can link to a filtered list), paged by
  continuation token. **Download CSV** asks the same route with `Accept: text/csv` for every matching row. An old key that
  was not text (not UTF-8, or with a NUL byte) is shown in its quoted form with a (Binary) badge. Row menu: Copy old key,
  Copy new key, Open object (the Objects view at the new key), View JSON.
- **A container's Renamed keys tab** (`/data/containers/:c/key-renames`, the same view with the container fixed), shown in
  `ContainerTabs` only when that container has renames. A Memory controller is not asked: it has nothing to rename.
- **Home**: a "Needs attention" line with the count of keys and containers and a link to the list, until dismissed. The
  dismissal is kept per controller in local storage, with the count it was dismissed at, so more renames bring it back.

Strings live under `keyRenames.*`.

## Files

A container as folders and files, the way NFS and SMB clients see it (`design/files/UX.md`). `ROUTES.md` lists what is
built and where it differs from the design.

- **The Files tab** (`FilesView`, `/data/containers/:c/files?path=`): one folder at a time, 200 entries a page, with a
  filter on the start of the name. Upload files and folders (also by drop), download, new folder, rename, move, delete,
  and details with owner and permissions. `pathBase64=` names a path that is not text.
- **Names are used exactly as stored.** Nothing trims them; a space at either end is drawn as a box. Every change names
  its entry by the folder's object ID and the listed name, and a delete says which kind it expects, so it never follows a
  path that changed hands. `utils/files.js` holds these rules.
- **Deleting a folder** counts what is in it first and says so. Above 1,000 entries it asks for the name. The server
  removes only empty folders, so the browser goes through them and can be stopped.
- **New container** has a Files section (`utils/containerFiles.js`): chunk size, whether names differ by case, and the
  owner and permissions of new files. They cannot be changed later.
- **Connect** has an NFS card and an SMB card. `utils/nfsSnippets.js` and `utils/smbSnippets.js` build the commands from
  the listener settings. A block must work when it is pasted as it is; `qa/mount.mjs` pastes them into a real client.

Strings live under `files.*`, `permissions.*`, and `filesSettings.*`.

## Open files and locks

File sharing > Open files and locks (`FileHoldsView`, `/files/open-files`): what NFS and SMB clients have open and the byte
ranges they lock (`GET /v1.0/admin/files/holds`), filtered by `?kind=`, `?protocol=`, and `?container=`. Release takes one,
or everything a client holds, away from a client that is gone (`POST .../holds/release`). The dialog says that nothing
checks that it is gone and what the client notices, and then shows what was released, is pending, or failed. SMB clients
before 2.1 share an ID of zeros, so theirs are released one by one.

`components/files/FileHolds.jsx`, `ReleaseHoldsDialog.jsx`, and `utils/fileHolds.js` are the same files in Warden's
dashboard. Strings live under `fileHolds.*`.

## Snapshots, clones, and lineage

Container snapshots (`archive/SNAPSHOTS_AND_CLONES_PLAN.md` SN12). Which page calls which route is listed at the top of
`utils/snapshots.js`. A container's pages have their own tabs under the header (`components/snapshots/ContainerTabs.jsx`):
Objects (`/data/containers/:c`), Snapshots (`.../snapshots`), Lineage (`.../lineage`), and, when there are any, Renamed keys
(`.../key-renames`, see [Renamed keys](#renamed-keys)); the Containers row menu opens
the last two, and its Create snapshot and Create clone open the dialogs of the Snapshots tab where it is.

- **Snapshots tab** (`ContainerSnapshotsView`): the space split from `snapshot-space` (live, held only by snapshots,
  shared with live data), the snapshots with kind, state, as-of time, objects, exclusive bytes, and expiry (filter by kind,
  paged by continuation token, multi-delete), and the schedules (cron, keep rules, enabled, next and last run). Take
  snapshot (name, description, expiry never, after 1 to 36500 days, or at a time), Clone container (from live, optionally
  keeping the implicit snapshot), Add or edit schedule (cron or `@hourly`..`@monthly`, keep last, hourly, daily, weekly),
  and per snapshot Browse, Roll back, Restore, Clone, and Delete.
- **Snapshot page** (`SnapshotDetailView`, `.../snapshots/:id`): the record, the objects by prefix (noncurrent versions
  and delete markers on request), an object's value and record read through the snapshot's object routes (read-only; the
  value viewers that would send commands to the live key show the envelope instead), and restore of the selected keys.
- **Roll back** says up front that a safety snapshot of the container is taken first, so the rollback can be undone by
  rolling back to it; unchecking it shows a warning and needs the container's name typed. The result links the safety
  snapshot.
- **Restore** takes everything, a list of keys (at most 1000), or a prefix; into the container or another one (created
  when missing); overwriting or skipping keys that exist. Restoring over the source container's keys uses the danger
  button and says so.
- **Clone** (from a snapshot or from live) waits for the copy when asked, otherwise shows its progress from
  `GET /containers/{new}/clone` and keeps following it after the dialog closes.
- **Lineage tab** (`ContainerLineageView`): what the container was cloned from (with the copy's progress while it runs)
  and the clones made from it.
- **Data > Snapshots** (`SnapshotsView`, `/data/snapshots`): every container's snapshots, deleted containers' included,
  with the `ContainerSnapshots` section of `/v1.0/admin/stats` above them, as Backups shows its section.

Snapshots work in both modes. A controller with `Snapshots.Enabled` off, or without a snapshot store, answers 409
(`SnapshotsDisabled`, `NotSupportedInMode`); every snapshot page then explains that instead of showing an error. Strings live under
`snapshots.*`.

## Objects and Uploads pages

Two tabs of the Data section sit alongside the container drill-down.

**Objects** (`/data/objects`) is the same object manager as the `/data/containers/:container`
drill-down; `ObjectsView` serves both. Mounted on the route param it behaves exactly as before; mounted at
`/data/objects` it shows a container `<select>` at the top and mirrors the choice in `?container=`, so a
refresh or a shared link reopens the same container. Selecting one reveals the identical
list/filter/upload/download/view/edit/delete UI (`ObjectModals`, `TableFrame`); with none selected it
shows an `EmptyState` prompting a choice. The drill-down path is unchanged.

**Uploads** (`/data/uploads`, `UploadsView`) is a separate page over the same in-progress multipart-upload
list the container detail modal shows. A container `<select>` (reflected in `?container=`) drives a
`DataTable` with the object key, upload ID, and initiated/expires times; each row has an **Abort**
action behind a `ConfirmModal` that calls `ApiClient.abortMultipartUpload(name, uploadId)`, refreshes,
and toasts. Empty states distinguish "no container selected" from "no multipart uploads in progress".
Strings live under `uploads.*` for the page chrome and reuse `multipart.*` for the shared table and
abort flow.

### KPI cards

The Containers, Objects, and Uploads pages each carry a `metric-grid` KPI row using the same `Metric`
component as Home, sourced from `ApiClient.statistics()`. Containers shows the cluster rollup (total
containers, objects, stored bytes, free storage). Objects shows the selected container's object count
and size (from the matching `statistics().Containers` entry) plus a global rollup, falling back to
the cluster rollup when no container is selected. Uploads shows the selected container's in-progress
upload count plus its object/size rollup, and the cluster rollup when none is selected. Every card
falls back to an em dash rather than surfacing an error when statistics are unavailable.

## Data types and modes

The console follows the controller's mode, read from `GET /` (`Mode`, through `useApp().mode`).

- **Memory mode** shows a banner on every page that cannot be dismissed (`ModeBanner`). Home and
  Capacity show memory used against the limit with marks at 50, 80, and 95 percent (`MemoryGauge`),
  the eviction policy, hit rate, evictions, and expirations, per-type and per-container usage, and
  the largest keys (`MemoryCapacity`, `GET /admin/memory`, `/admin/memory/top-keys`). The container
  cache panel is replaced by an explanation, Backups explains why it is empty, and restarting needs
  `restart` typed after the modal states how many keys and bytes will be lost (`RestartModal`).
- **Durable mode** shows snapshot lag and failures on Home, and Backups lists, creates (sync, or in
  the background with progress), restores (into any container, optionally clearing it first, with a
  result summary), and deletes backups (`BackupsView`).

**Objects** has a value-type column and filter (`?valueType=`), and opens a value viewer per type
(`components/values/`): hashes with field expiry, lists, sets, sorted sets with geo coordinates
decoded from their scores, streams with consumer groups, JSON as a collapsible tree with copyable
paths, Bloom and cuckoo filter testers, count-min and top-k queries, t-digest quantiles, time series
charts with aggregation, vector sets with a similarity tester, and HyperLogLog counts. Collections
are paged by `offset` and `count`; binary members toggle between text and base64; any value copies as
an envelope. **New value** and **Edit value** open `EnvelopeEditor`, which validates an envelope
client-side and lists each problem by JSON path, as the server does. The **Console** runs commands
through `POST /containers/{c}/command`, bound to the open key or free-standing, with history.

**Query** (`/data/query`) lists a container's search indexes, shows `FT.INFO`, and runs `FT.SEARCH` and
`FT.AGGREGATE` built from forms (`utils/search.js`). On a controller without the Query Engine it explains
that search is unavailable instead of showing raw errors. **Connect** (`/node/clients`) explains the
mode and shows client snippets for redis-cli, Python, Node.js, C#, and curl (`utils/snippets.js`).

**Settings** has a Storage section (`StorageSettings`, `utils/storageSettings.js`): the mode, the
memory settings, the snapshot delay, structured-value caps, and RESP data-type settings with the
keyspace-notification flags as checkboxes. Each field says whether a change applies now or at the
next start; after saving, the server's `AppliedLive` and `RestartRequired` lists are shown. A mode
change needs the target mode typed. Value-type helpers (geohash decoding, notification flags,
envelope validation, the command tokenizer, reply parsers) live in `utils/valueTypes.js`, with tests
in `components/__tests__/datatypes*.test.*`.

In Durable mode the first card of **Settings** says where changes go: to all controllers
(`PUT /v1.0/admin/settings?scope=cluster`) or to this one. All is the default when more than one controller is
live; the choice is not kept. The card lists what is set for all with the state of each controller
(`GET /v1.0/admin/settings/cluster`) and releases a setting (`DELETE /v1.0/admin/settings/cluster/{name}`). It can
also hand a value of this controller to all, because a form sends only what was edited.
Sections save with `useSettingsScope().save`, use `ScopedField` and `useLockProps` for their fields, and show the result
with `ScopeOutcome` (`components/SettingsScope.jsx`). A new section that saves settings does the same, and adds its
fields to `utils/clusterSettings.js` so that the list can name them. The mode, the JSON editor, and the restart
are for one controller. How often and how fast separate storage nodes check their data shows only for all
controllers. Tests: `components/__tests__/settingsScope.test.jsx`.

## Known gaps

- **Object payload previews are text only.** The value viewer shows the first 64 KiB of a string
  value as text (or base64 when it is binary); it does not render images inline.
