# PepperX Dashboard

An administrative console for operating a PepperX node in either mode (Durable or Memory):
containers and objects with a viewer and editor for every data type, a command console, the Query
Engine, backups, cross-container metadata search, capacity, memory, and cluster health, request
history, and an API explorer. Version 0.2.0, alpha.

```bash
npm install
npm run dev      # http://localhost:3000
```

The dashboard is a static single-page app. It talks to a node directly from the browser and has no
backend of its own. The node address is entered on the connect screen at runtime, not baked in at
build time, which is what lets one build point at any node.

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
  hooks/
    useFormatters.js  Locale-bound formatting helpers.
    useAsync.js       Request state with a stale-response guard.
  utils/
    api.js            ApiClient, the single point of backend access.
    valueTypes.js     Value types, envelopes, notification flags, geohashes, command replies.
    search.js         FT.SEARCH and FT.AGGREGATE builders.
    snippets.js       Client snippets for the Connect page.
    storageSettings.js The Settings Storage fields: live or restart, validation, partial update.
  i18n/
    index.js          i18next init, imported before first paint.
    localeRegistry.js Supported locales, normalization, document lang/dir.
    formatters.js     Intl wrappers, each taking an explicit locale.
    resources.js      Catalogs.
    en/es/fr/de/zh/ja.json  Translation catalogs.
  components/         Shared UI. Built before the views, and used by all of them.
    values/           The value viewer per type, the envelope editor, and the command console.
  views/              One file per route.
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
one: the browser default would drift from the language the operator actually selected. `useFormatters()`
binds the active locale so components do not have to thread it through.

**Tables use `TableFrame`.** It composes the pagination strip, optional bulk-action bar, and table so
paging behaves identically everywhere. `DataTable` alone is for inline card tables with no paging.

**Row menus are portaled.** `ActionMenu` renders into `document.body` with fixed positioning to
escape the table's `overflow: auto` wrapper. The same applies to `Modal` and the toast host.

---

## The chart

`components/ActivityChart.jsx` is hand-rolled SVG rather than a charting library, because the library would
be the larger part of the bundle for one chart. Two techniques in it are worth understanding before
modifying it:

- **The bucket skeleton is generated client-side** and the server's buckets are merged onto it, so a
  time window always renders the same number of bars regardless of what the server returns.
- **A fixed internal coordinate space with `width="100%"`** makes it fluid with no resize observer.

Axis labels are thinned by measuring a real rendered label rather than guessing a character count,
because label width varies enormously across locales.

---

## Internationalization

Six locales: English (the source), Spanish, French, German, Chinese (Simplified), and Japanese,
registered in `i18n/localeRegistry.js`. Each falls back to English for a missing key, and a test
asserts that every catalog has exactly the English key set.

Switch locales from the topbar, or pin one with `?lang=de`.

---

## Testing

```bash
npm test          # component and formatter tests
npm run lint
```

The Playwright sweeps in [`qa/`](qa/) catch what unit tests cannot: layout that breaks at a
particular width, a theme that renders unreadable text, a locale that overflows its container. They
need a running node and dev server:

```bash
npm install --no-save playwright
node qa/visual.mjs ./qa-output           # 8 routes × 3 widths × 2 themes
node qa/locales.mjs ./qa-output-locales  # all six locales
node qa/modals.mjs ./qa-output-modals    # new dialogs: focus order, Escape, both themes
```

Both fail on console errors and horizontal overflow. Review the screenshots even when the report is
clean, they catch things assertions do not, like colliding axis labels or an unbalanced card header.

---

## Building

```bash
npm run build     # -> dist/
```

Serve `dist/` from any static host. It must fall back to `index.html` for unknown paths, or reloading
a route like `/containers` returns a 404. See [`../docker/dashboard/nginx.conf`](../docker/dashboard/nginx.conf)
for a working configuration.

---

## Per-container caching

Each container has an in-memory read cache for strings in Durable mode (a Memory-mode node has no
cache, and the panel says so), configured from the Containers view. The **create**
modal exposes a Caching section that mirrors the server's defaults (enabled, LRU, 1,000 objects, a
256 MiB memory cap, evict 10, and a 1 MiB per-object ceiling); leaving it on creates the container
exactly as the server would by default. The container **detail** modal reads the live settings and
per-node statistics through `ApiClient.containerCache(name)` (hit rate, cached-object count, cache
memory, hits, misses, and evictions), and its **edit** mode saves changes via
`ApiClient.updateContainerCache(name, settings)` and refreshes the displayed stats. A memory cap or
per-object ceiling of `0` means no limit. All labels live under the `cache.*` translation keys.

## RESP (Redis) database index

A container can be addressed over the RESP protocol by an explicit database index: a Redis client
that issues `SELECT n` with a container's assigned index reaches that container instead of the
default `resp{n}`. The index is unique across all containers and must fall within the node's
`Resp.DatabaseCount` (16 by default) to be reachable. The Containers view exposes this in both the
**create** modal (an optional field, blank means unset) and the container **detail** modal, read in
view mode ("Not set" when unassigned) and editable in edit mode, where clearing the field releases
the index. Edits save through `ApiClient.updateContainerRespIndex(name, index)` (`null` to clear); a
`409` means the index is already claimed by another container and a `400` means it was negative. The
dashboard validates only that the value is a whole number `>= 0`; it does not know the node's
`DatabaseCount`, so the upper bound is left to the server. All strings live under the `resp.*`
translation keys.

## In-progress multipart uploads

The container **detail** modal lists the container's in-progress multipart uploads: uploads that
were initiated but never completed or aborted, which hold storage until they finish or expire. The
list loads when the modal opens through `ApiClient.containerMultipartUploads(name)` (which caps at
`maxUploads=1000`) and shows the object key, upload ID, and initiated/expires times. An **Abort**
action on each row calls `ApiClient.abortMultipartUpload(name, uploadId)` behind a confirmation, then
refreshes the list; the abort is idempotent server-side. When there are none, the panel shows a clear
empty state. All strings live under the `multipart.*` translation keys.

## Objects and Uploads pages

Two discrete Store-group pages sit alongside the container drill-down.

**Objects** (`/objects`) is the same object manager as the `containers/:container` drill-down;
`ObjectsView` serves both. Mounted on the route param it behaves exactly as before; mounted at
`/objects` it shows a container `<select>` at the top and mirrors the choice in `?container=`, so a
refresh or a shared link reopens the same container. Selecting one reveals the identical
list/filter/upload/download/view/edit/delete UI (`ObjectModals`, `TableFrame`); with none selected it
shows an `EmptyState` prompting a choice. The drill-down path is unchanged.

**Uploads** (`/uploads`, `UploadsView`) is a discrete page over the same in-progress multipart-upload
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

The console follows the node's mode, read from `GET /` (`Mode`, through `useApp().mode`).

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

**Query** (`/query`) lists a container's search indexes, shows `FT.INFO`, and runs `FT.SEARCH` and
`FT.AGGREGATE` built from forms (`utils/search.js`). On a node without the Query Engine it explains
that search is unavailable instead of showing raw errors. **Connect** (`/clients`) explains the
mode and shows client snippets for redis-cli, Python, Node.js, C#, and curl (`utils/snippets.js`).

**Settings** has a Storage section (`StorageSettings`, `utils/storageSettings.js`): the mode, the
memory settings, the snapshot delay, structured-value caps, and RESP data-type settings with the
keyspace-notification flags as checkboxes. Each field says whether a change applies now or at the
next start; after saving, the server's `AppliedLive` and `RestartRequired` lists are shown. A mode
change needs the target mode typed. Value-type helpers (geohash decoding, notification flags,
envelope validation, the command tokenizer, reply parsers) live in `utils/valueTypes.js`, with tests
in `components/__tests__/datatypes*.test.*`.

## Analytics

The **Analytics** page (OBSERVABILITY group, `/analytics`) charts the node's built-in analytics: requests,
errors, latency (time to first byte and total), throughput, connections, capacity, keyspace counters,
and hot spots, over the last hour, day, week, or month. It reads only the
`/v1.0/admin/analytics/*` routes, and the catalog (`/v1.0/admin/analytics/catalog`) fills its
filters. Request History is the page's first tab; the old `/requests` address redirects to
`/analytics/requests` with its query string. What the numbers mean, per protocol, is in
[`ANALYTICS.md`](../ANALYTICS.md).

## Known gaps

- **No focus trap in modals.** Escape closes them and focus moves into the dialog on open, but Tab
  can still reach the page behind.
- **Object payload previews are text only.** The value viewer shows the first 64 KiB of a string
  value as text (or base64 when it is binary); it does not render images inline.
