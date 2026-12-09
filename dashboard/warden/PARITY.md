# Parity log: PepperX dashboard to Warden dashboard

The Warden dashboard started as a copy of the PepperX dashboard (`dashboard/`) rather than a shared package
(`WARDEN_PLAN.md`, Q5). A copy drifts unless someone watches it, so this file records where the copy came from and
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
- `localhost` replaced with `127.0.0.1` in defaults, QA scripts, snippets, and tests.
- `public/config.json` carries both server URLs (management and data plane) instead of one node URL.
- `src/main.jsx`, `src/App.jsx`, `src/components/Layout.jsx`, `src/components/Sidebar.jsx`, and
  `src/components/Topbar.jsx` are Warden's: login, protected routes, the grouped Warden navigation, and the Warden
  topbar. The PepperX connect screen (`ConnectView.jsx`) is replaced by Warden's login.
- The i18n catalogs gain the `warden.*` keys; the locale registry gains two pseudo-locales for development and tests.

## PepperX dashboard changes since the copy

Add a row for every commit that touches `dashboard/` (outside `dashboard/warden/`) after the source commit.

| PepperX commit | Date | Change | Warden status |
|---|---|---|---|
| (none yet) | | | |
