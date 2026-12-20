# Parity log: PepperX dashboard to Warden dashboard

The Warden dashboard started as a copy of the PepperX dashboard (`dashboard/`) rather than a shared package
(`archive/WARDEN_PLAN.md`, Q5). A copy drifts unless someone watches it, so this file records where the copy came from and
every PepperX dashboard change since, with what happened to it here.

## Source

| Field | Value |
|---|---|
| Copied from | `dashboard/` |
| Commit | `8044a3db781b3d68776414c12b148b0a28b06c32` (2026-12-08, "Dashboard API Explorer: credential, container dropdown, card padding") |
| Copied on | 2026-12-09, on `feature/warden` |
| Method | `git archive` of `dashboard/` at that commit, extracted into `dashboard/warden/` |

Copied files keep their paths (`src/views/ContainersView.jsx` here is the PepperX view), so
`diff -r dashboard/src dashboard/warden/src` shows the PepperX side of any drift at a glance. Warden's own code lives
under `src/warden/`, plus the shell and entry files listed below.

## Deliberate differences from the source

These were changed in the copy on purpose and are not drift:

- Package name `pepperx-warden-dashboard` (the version stays the PepperX version), page title, and dev server port
  3010 so both dev servers can run at once.
- Every em-dash and en-dash replaced: placeholders for a missing value are `-`, numeric ranges use `-`, and one
  comment and one German string were reworded. The repository rule bans both characters.
- The loopback host name replaced with `127.0.0.1` in defaults, QA scripts, snippets, and tests.
- `public/config.json` carries both server URLs (management and data plane) instead of one node URL.
- The PepperX route table moved from `src/App.jsx` to `src/PepperXApp.jsx` unchanged (its tests import it from
  there). `src/App.jsx` is Warden's: login at `/`, the protected `/dashboard/*` routes, and role gates.
- W16.6 routes five copied PepperX views unchanged (`ContainersView`, `ObjectsView`, `UploadsView`, `SearchView`,
  `QueryView`) under `/dashboard/`. Each is wrapped by `src/warden/components/DataPlane.jsx`, which overrides the
  `AppContext` value with a `WardenDataClient` (`src/warden/api/dataPlaneClient.js`, a subclass of the copied
  `ApiClient` that adds the bearer token and `x-tenant-guid`). The views' absolute links (`/data/containers/x`,
  `/data/objects?...`, `/node/settings#...`, and the older `/containers/x`) redirect under `/dashboard`. No copied file was edited for this. `Layout.jsx`, `Sidebar.jsx`,
  `Topbar.jsx`, `ConnectView.jsx`, `SetupWizard.jsx`, and the other PepperX views stay in place, unrouted.
- Object downloads in `src/views/ObjectsView.jsx`, `src/components/ObjectModals.jsx` (`ObjectDetailModal`), and
  `src/components/values/ObjectValueModal.jsx`: when the client has `downloadObject` (the Warden data plane client
  does), the download is a button that fetches the payload with the session headers and saves it from a blob
  (failures go to a toast); otherwise the PepperX link to `client.objectUrl` stays. A plain link carries no token,
  so it answered 401 through Warden.
- `src/views/BackupsView.jsx` (`CreateBackupModal`): when the client is tenant-scoped (`client.tenantScoped`, the
  Warden data plane client on a tenant page) the scope list has only the tenant's containers, the first one is
  chosen, and Create stays disabled without one. A backup of all containers is for system administrators without a tenant,
  so the "All containers" option would only answer 403. Any other client keeps the PepperX list. The Memory-mode branch is
  unchanged; Warden's `BackupsPage` asks the node first and shows its `409 NotSupportedInMode` answer instead.
- `src/views/AnalyticsView.jsx`: reads `analyticsTabs` and `warden` from `AppContext`. `analyticsTabs` is passed to
  the view selector, so a tenant is offered only the views Warden lets it read; with `warden` the Grafana link and
  the Observability section (both point at the node's own monitoring stack) are left out.
- `src/components/analytics/AnalyticsViewSelect.jsx`: an optional `views` prop limits the options; groups left empty
  are dropped. Without it the select is unchanged.
- `src/views/SettingsView.jsx` (Controller settings): with `warden` in `AppContext` the Appearance card is left out, since
  theme and language are in Warden's topbar and there is no PepperX setup wizard to run again.
- W16.6 later pages route copied views through the data plane: `BackupsView` (tenant), `AnalyticsView` (tenant, with
  `/analytics/:tab` redirected under `/dashboard`), and `CapacityView`, `ClientsView`, and `SettingsView` as node pages
  (`nodePage` in `DataPlane.jsx`: no tenant needed, the node's own `/v1.0/admin/stats`). The data plane context sets
  `warden: true`.
- `src/main.jsx` imports `src/warden/warden.css` after the PepperX styles.
- `src/utils/runtimeConfig.js` fetches `config.json` from the site root (`import.meta.env.BASE_URL`) instead of
  relative to the page, because Warden's routes are nested (`/dashboard/users` would otherwise fetch
  `/dashboard/config.json` and get `index.html`).
- `src/i18n/resources.js` merges `src/i18n/warden/<locale>.json` under the `warden` key; `src/i18n/index.js` and
  `src/i18n/localeRegistry.js` gain two pseudo-locales (`en-XA`, `ar-XB`) in development and tests.
- 47 keys that no source file references were removed from the six copied catalogs (found by `npm run i18n:check`,
  for example `app.tagline`, `nav.requests`, `errors.retry`, `explorer.invalidJson`). The same keys are orphans in
  `dashboard/src/i18n/` and can be removed there too.
- `eslint.config.js` adds the hard-coded string rule (`eslint/no-hardcoded-strings.js`); four copied files with
  code samples (`JsonTree.jsx`, `ObjectsView.jsx`, `QueryView.jsx`, `RequestHistoryView.jsx`) are exempt.
- `scripts/i18nScan.mjs` and `scripts/i18n-check.mjs` (missing, orphan, drift, and encoding checks) are new.
- Warden's Data > Connect page (`src/warden/views/ConnectView.jsx`, S22.4: S3 endpoints and client snippets through
  Warden) is Warden's own, not the copied `src/views/ConnectView.jsx` (PepperX's connection screen, still unrouted).
  No copied file changed for S22; `src/warden/warden.css` drops the stacked-form margin inside `.form-grid`, which
  affects Warden's own forms only.
- Lua scripts: `src/components/values/ScriptEditor.jsx` and `CommandConsole.jsx` read `warden` from `AppContext`. With it
  they show `warden.scripts.notAllowed` (the permission and the two settings a script needs), treat a 403 as a refused
  script (`isScriptRefused` in `src/utils/scripts.js`), and only a system administrator's editor reads the node's
  settings and links to them. The editor does not offer the node's function names, because that list covers every tenant.
  `src/views/QueryView.jsx` shows the editor to callers with `Script:Read` (`mayDo`). Tests:
  `src/warden/__tests__/scripts.test.jsx`.
- Storage (ST18.3, ST24.3). `ClusterView`, `StorageNodeView`, `StorageOverviewView`, `VolumesView`, `PoliciesView`,
  `StorageJobsView`, `RebalanceView`, and `RebalancePlanView` are node pages (`views/dataPlane/ClusterPages.jsx` and
  `StoragePages.jsx` under `src/warden/`), and `/cluster/*` and `/storage/*` redirect under `/dashboard`. The copies differ
  from the source in this:
  - `views/PoliciesView.jsx` takes `extraColumns`, `extraActions(policy)`, and `paused`, for "Published to" and "Publish to
    tenants". Without them it is the PepperX view.
  - `views/StorageNodeView.jsx`: with `warden` in `AppContext` the links to Grafana are left out, as in Analytics.
  - `components/storage/ContainerProtection.jsx`: with `offeredPolicies` in `AppContext` (set for everyone but system
    administrators) the choice is the policies published to the tenant, without numbers of storage nodes, Volatile, or
    re-protecting. A policy that is no longer published stays shown, and the name of an unpublished default is not.
  - `views/ContainersView.jsx`: `mayDo('Container', 'Create')` and `mayDo('Container', 'Update')` decide whether New container
    and Edit are offered; a row opens read-only without Update. `ProtectionNotAllowed` lands on the policy field. The file has
    LF line endings now, as in the source.
  - `utils/storage.js` (`reasonText`): texts for `ProtectionNotAllowed` and for `PolicyUnsatisfiable` without numbers.
  - `utils/observability.js`: the loopback host name is `127.0.0.1`.
  - `views/SettingsView.jsx` has no S3 card (Warden has not taken over the source's `S3Settings`).
  - `scripts/i18nScan.mjs` counts the prefix given to `wireText(t, 'prefix', value)` as a reference to the keys under it.

## PepperX dashboard changes since the copy

Add a row for every commit that touches `dashboard/` (outside `dashboard/warden/`) after the source commit.

| PepperX commit | Date | Change | Warden status |
|---|---|---|---|
| `b0fb487` | 2026-12-09 | `TableFrame.jsx` wraps the pagination strip, bulk bar, and table in a `.table-frame` box (`styles/components.css`), so `.page`'s gap no longer opens between the strip and the rows; a `components.test.jsx` case checks it | Applied here in the same change (`src/components/TableFrame.jsx`, `src/styles/components.css`, `src/components/__tests__/components.test.jsx`) |
| `4859e9b` | 2026-12-09 | Navigation by sections with tabs: `utils/navigation.js` (Data: containers, objects, uploads, search, query, backups; Node: capacity, clients, settings; the old paths), `components/SectionTabs.jsx` (a tab strip of links, one URL per tab), `App.jsx` (section routes, redirects from the old paths keeping query and hash), `Sidebar.jsx` (five entries), `Icons.jsx` (`NodeIcon`), `.section-tabs` styles in `styles/components.css`; internal links in `DataTypePanels.jsx`, `SetupWizard.jsx`, `ChartFrame.jsx`, `HomeView.jsx`, `ObjectsView.jsx`, `SearchView.jsx`, `ContainersView.jsx`, and the `Capacity`, `Hotspots`, and `Uploads` analytics panels point at `/data/...` and `/node/...`; `nav.data`, `nav.node`, `nav.sectionTabs` in the six catalogs; `navigation.test.jsx` and three test expectations; QA routes | Applied here with the same edits: `App.jsx`'s went to `PepperXApp.jsx`, the copied `navigation.test.jsx` imports `PepperXApp.jsx`, and the three keys are in the copied catalogs. Warden's own navigation (`src/warden/navigation.js`, `src/warden/components/SectionLayout.jsx`) draws its tabs with the copied `SectionTabs`, and `src/App.jsx` redirects the copied views' new absolute links (`/data/*`, `/node/*`, `/settings`) under `/dashboard`. The same commit restored CRLF line endings in `components.test.jsx` |
| `4b0c15e` | 2026-12-10 | Multi-delete on tables, shared: `DataTable.jsx` takes `bulkDelete` (checkbox column with a select-all for the page and an indeterminate state, a bar with the count, "Delete selected", and "Clear selection", a confirmation naming the count, a result panel naming each failed row and why, failed rows left selected, disabled checkboxes with the reason as tooltip and label) and `selectionKey`; new `components/BulkActions.jsx` and `utils/bulk.js` (row-by-row deletes, four at a time); `TableFrame.jsx` passes `bulkDelete` and clears the selection on page, page size, and `selectionKey` changes, and drops its unused `selectable`, `onBulkDelete`, `bulkDeleteLabel`, and `bulkDeleteMessage` props; `.bulk-action-bar`, `.bulk-result`, and selected-row styles in `styles/components.css`; `table.*`, `containers.bulkNotEmpty`, `backups.bulkCreating`, and four `multipart.*` keys in the six catalogs; `components/__tests__/bulk.test.jsx` | Applied here in the same change: the four files, the stylesheet, the test, and the keys in the copied catalogs are identical |
| `43b95e0` | 2026-12-10 | Multi-delete on `ContainersView.jsx` (list, and the container detail's multipart uploads), `ObjectsView.jsx`, `UploadsView.jsx` (uploads and an upload's parts), `BackupsView.jsx`, and `RequestHistoryView.jsx`; each reads an optional `mayDelete(resourceType)` from `AppContext` and shows no checkboxes when it answers false; `components/__tests__/bulkViews.test.jsx` | Applied here with the same edits (the copied views keep their CRLF endings) and the same test. Warden's `DataPlaneProvider` (`src/warden/components/DataPlane.jsx`) supplies `mayDelete` from the caller's effective permissions (`can(whoami, type, 'Delete')`), so a viewer gets no checkboxes on the data plane pages. Warden's own pages (`ResourcePage.jsx` with `deleteBlocked` in `views/admin/resources.jsx`, and `src/warden/views/RequestHistoryView.jsx`) use the same `bulkDelete` |
| `a05610b` | 2026-12-10 | Multi-delete strings reworded so the count reads for one or many (`table.bulkConfirm`, `table.bulkDeleted`, `table.bulkPartial`, `containers.bulkNotEmpty`, three `multipart.*` keys) in the six catalogs, with the tests' expectations; `qa/visual.mjs` gains a multi-delete pass on Containers (`PEPPERX_QA_BULK=0` skips it) | Applied here: the same catalog values and tests, and the same pass in the copied `qa/visual.mjs`. Warden's own `qa/warden-live.mjs` gains its own multi-delete step on Tenants (`WARDEN_QA_BULK`) |
| `df20865` | 2026-12-10 | `index.css`: `color-scheme: light` on `:root` and `color-scheme: dark` on `[data-theme='dark']`, so native controls follow the theme | Applied here with the same edit |
| "Warden analytics: an empty tenant reads empty results, not 403" (same commit) | 2026-12-10 | `utils/analytics.js` adds `isAnalyticsRefused` (403); `components/analytics/AnalyticsContext.jsx` (`frameState`) marks a 403 as `refused` instead of an error; `components/analytics/ChartFrame.jsx` renders `refused` as an empty state ("Not available for your role", no retry); `analytics.empty.refusedTitle` and `analytics.empty.refused` in the six catalogs; two `analytics.test.jsx` cases (the role state, and the empty state on every chart) and a `ChartFrame` state check | Applied here in the same change with the same edits: the three files, the keys in the copied catalogs, and the same tests |
| "Analytics: charts the node keeps node-wide say so under a container scope" (same commit) | 2026-12-10 | `views/analytics/panelKit.jsx`: `NODE_ONLY_GROUPS`, `useContainerScope` (the container filter, or a client with `tenantScoped`), `needsNodeWide`, and `useNotPerContainer`; `useSeries`, `useBreakdown`, and `useHistogram` send nothing for a request the node refuses with a container filter and mark it `notPerContainer`. `ErrorsPanel.jsx` (by API, status codes, error kinds; the 404 toggle is hidden), `ThroughputPanel.jsx` (size histograms, by API), `LatencyPanel.jsx` (by API, a non-total histogram), `ProtocolsPanel.jsx` (command families), and `HotspotsPanel.jsx` (clients) show those charts as not applicable. `analytics.empty.notPerContainer` in the six catalogs; an `analytics.test.jsx` case | Applied here in the same change with the same edits and test. Warden's `WardenDataClient.tenantScoped` turns the scope on for every tenant page; `src/warden/__tests__/analyticsPage.test.jsx` checks every tenant view, and `warden.analytics.tenantNote` (six catalogs) no longer says those charts show the node's error |
| "Dashboards: Last 90 days in Analytics; Warden: Last 60 days of request history" (same commit) | 2026-12-10 | `components/TimeRangeControl.jsx`: `sixtyDays` and `ninetyDays` presets (6-hour buckets), `BASE_RANGES`, `ANALYTICS_RANGES`, `LONG_HISTORY_RANGES`, and a `ranges` prop (the four presets by default); `components/ActivityChart.jsx` passes `ranges` through; `components/analytics/AnalyticsToolbar.jsx` offers `ANALYTICS_RANGES`; `utils/analytics.js` accepts `ninetyDays` and sends it as an aligned `fromUtc`/`toUtc` window with `bucketMinutes=360`; `utils/analyticsMock.js` knows the new range; `range.sixtyDays` and `range.ninetyDays` in the six catalogs; two `analytics.test.jsx` cases | Applied here in the same change with the same edits and tests. Warden's own `src/warden/views/HomeView.jsx` and `src/warden/views/RequestHistoryView.jsx` pass `LONG_HISTORY_RANGES`; `warden.home.range.sixtyDays` in the six Warden catalogs; `shell.test.jsx` and `api.test.js` cases |
| `fddca73` | 2026-12-10 | Copy control, shared: `components/CopyButton.jsx` stays icon only and turns into a check in `--color-success` (both themes) after a copy; `copyToClipboard` runs the textarea and `execCommand('copy')` fallback synchronously inside the click when `navigator.clipboard` is missing or the context is not secure (plain http to a host other than 127.0.0.1), puts the textarea inside the focused dialog, selects with `setSelectionRange` for iOS, and restores focus and selection; the button stops Enter and Space from reaching a row's key handler; `CopyableId` shows `-` for an empty value; copy styles in `styles/components.css`; new `components/__tests__/copyButton.test.jsx` | Applied here in the same change: the three files are identical, so `CopyButton.jsx`'s `-` placeholder is no longer a difference |
| `2e428b4` | 2026-12-10 | API Explorer layout: new `components/ResponseTabs.jsx` (Headers and Body tabs, each with the copy control); `views/ApiExplorerView.jsx` stacks the operation dropdown, the request card (the credential section moved into it), and the response card, and drops the Metadata tab; `.response-tabs`, `.response-headers`, `.copy-block`, and `.explorer-section-heading` styles in `styles/components.css`; `explorer.copyHeaders` added and `explorer.responseMetadata` and `explorer.responseTime` removed in the six catalogs; new `components/__tests__/explorer.test.jsx` | Applied here in the same change (the copied view keeps its `-` placeholders). Warden's own explorer (`src/warden/views/ApiExplorerView.jsx`) uses the same layout and `ResponseTabs.jsx`: a dropdown grouped by tag replaces the filtered list, and `.explorer-layout`, `.explorer-list`, and `.explorer-operation` left `src/warden/warden.css`; `warden.explorer.operation` added, `warden.explorer.filter` removed, `warden.explorer.pick` reworded; `src/warden/__tests__/explorer.test.jsx` |
| `bd41352` | 2026-12-10 | IDs get the copy control: upload IDs in `views/UploadsView.jsx`, `views/ContainersView.jsx`, and `views/analytics/UploadsPanel.jsx`; node IDs in `views/analytics/ConnectionsPanel.jsx` and `views/analytics/HotspotsPanel.jsx`; stream entry, last, and last delivered IDs in `components/values/CollectionViewers.jsx`; `components/values/ValueViewer.jsx` drops the text beside its copy button | Applied here in the same change. Warden's own pages got the same control on their IDs (`resources.jsx`, `RecordModal.jsx`, `RequestHistoryView.jsx`, `ProxyView.jsx`, `AdminViews.jsx`, `ServerInfoView.jsx`, `AdminDialogs.jsx`, `UnavailableState.jsx`, `WardenTopbar.jsx`), with `src/warden/__tests__/copyIds.test.jsx` |
| "Dashboards: one scrollbar; the workspace contains its positioned content" (same commit) | 2026-12-10 | `styles/components.css`: `.app-content` gets `position: relative`, so absolutely positioned content inside it (the visually hidden labels of table selection checkboxes) scrolls with the workspace instead of stretching the page past the viewport and adding a second, page-wide scrollbar | Applied here in the same change with the same edit |
| "Dashboards: GitHub and Discord links in the top bar" (same commit) | 2026-12-10 | `components/Icons.jsx`: `GitHubIcon`; `components/Topbar.jsx`: a GitHub link (`topbar.repository`) left of the Discord link; `topbar.repository` in the six shared catalogs here | Applied here in the same change. Warden's own `src/warden/components/WardenTopbar.jsx` adds the Discord link (`topbar.discord`) to the right of its GitHub link, from `discordUrl` in `src/warden/config.js` (runtime config, default https://discord.gg/tRAN8HgvK5) |
| "Dashboards: the request activity chart draws in pixels; 400 px in request history" (same commit) | 2026-12-10 | `components/ActivityChart.jsx` measures its width (ResizeObserver, as `components/analytics/chartKit.jsx` does), so `height` is the height on screen at any window width instead of scaling with it; `views/RequestHistoryView.jsx` (the Analytics request history tab) passes 400, the height of the Analytics charts (was 440 in a 1000-wide drawing) | Applied here in the same change with the same edits. Warden's own `src/warden/views/RequestHistoryView.jsx` (Activity > Request history) passes 400 too; Home keeps the 220 default |
| "V14, V15: versioning in the node and Warden dashboards" (same commit) | 2026-12-11 | Object versioning (`S3_VERSIONING_PLAN.md` V14): `utils/api.js` gains `getVersioning`, `setVersioning`, `getRetention`, `setRetention`, `listVersions`, `enumerateVersions`, `readObject`, `readMetadata`, `restoreVersion`, a `versionId` option on `readObjectMetadata` and `deleteObject`, a version on `objectUrl`, `includeVersions` on `createBackup`, `ApiError.deleteMarker` (from `x-pepperx-delete-marker`), and the helpers `isVersioned`, `versionQuery`, `versionIdOf`, `isDeleteMarkerError`, `toVersionPage`, `VERSIONING_STATES`, `RETENTION_LIMITS`; new `components/Versioning.jsx` (state badge, the container's versioning section with Enable, Suspend, and retention, the version listing, one object's history dialog, and their row actions); `ContainersView.jsx` (Versioning column, the section in the detail), `ObjectsView.jsx` (reads the container record; "Show versions", a Versions row action, the delete confirmation says a marker is left), `CapacityView.jsx` (noncurrent versions, bytes, and delete markers per container, and noncurrent bytes under Storage used), `BackupsView.jsx` ("Include all versions"); the `versioning.*` keys in the six catalogs; `components/__tests__/versioning.test.jsx`; a versions step in `qa/modals.mjs` (`PEPPERX_QA_VERSIONED_CONTAINER`) | Applied here in the same change: the shared files are identical. `Versioning.jsx` reads an optional `mayDo(resourceType, operation)` from `AppContext`, which Warden's `DataPlaneProvider` now supplies (`can(whoami, ...)`), so reading versions needs Object:Read, restoring Object:Update, deleting a version or undeleting ObjectVersion:Delete, and changing versioning or retention Container:Update (D3); a PepperX node has no `mayDo`, so everything is offered. A version downloads through `WardenDataClient.downloadObject(container, key, doc, { versionId })` with the session headers. `WardenDataClient.tenantStatistics` carries each container record's versioning figures, and the tenant view of Capacity (`views/dataPlane/CapacityPage.jsx`) shows them as three columns when the node reports them. `src/warden/__tests__/versioning.test.jsx`; `dataPages.test.jsx` expects `includeVersions: false` |
| `eca26435` to `ec270199` (E14) | 2026-12-16 | Lua scripts: `components/values/ScriptEditor.jsx` (on the Query page), `components/ScriptingSettings.jsx` and `components/FunctionLibraries.jsx` (Settings), `utils/scripts.js`, script commands in `CommandConsole.jsx`, a script body in `views/ApiExplorerView.jsx`, script snippets in `utils/snippets.js` and `views/ClientsView.jsx`, `functionLibraries` in `utils/api.js`, styles, texts in the six catalogs, and `components/__tests__/scripts.test.jsx` | Applied here with the same edits, except for the differences listed above. Node settings shows the two new sections |
| `ad76a644` | 2026-12-19 | Cluster and Storage (ST17, ST24.2): `views/ClusterView.jsx`, `StorageNodeView.jsx`, `StorageOverviewView.jsx`, `VolumesView.jsx`, `PoliciesView.jsx`, `StorageJobsView.jsx`, `RebalanceView.jsx`, `RebalancePlanView.jsx`; `components/storage/*`; `components/DistributedStorageSettings.jsx`; `hooks/useLive.js` and `useListState.js`; `utils/storage.js`, `storageShape.js`, `distributedSettings.js`, `observability.js`; the storage calls in `utils/api.js`; protection in `ContainersView.jsx`; storage in `HomeView.jsx`, `CapacityView.jsx`, `BackupsView.jsx`, and `SettingsView.jsx`; `ActionMenu.jsx` by keyboard and with reasons; `ConfirmModal.jsx` with children; new routes, styles, and keys in six languages; `components/__tests__/storage.test.jsx`; `qa/storage.mjs` | Applied here, file by file with a three-way merge, with the differences listed under "Storage" above. The route table is in `src/PepperXApp.jsx`; Warden routes the pages itself. `qa/storage.mjs` is copied; Warden's own sweep is `qa/warden-storage.mjs` |
