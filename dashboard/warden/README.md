# PepperX Warden Dashboard

The administrative console for PepperX Warden (`WARDEN_PLAN.md`, W16): sign in against Warden's management API,
provision tenants, users, and credentials, govern roles and permissions, and observe requests, audit, and the proxy.

```bash
npm install
npm run dev          # http://127.0.0.1:3010
npm test             # Vitest, including the i18n checks
npm run lint         # ESLint, including the hard-coded string rule
npm run i18n:check   # missing, orphan, drifted, and badly encoded catalog keys
npm run build
```

The app is static and talks to Warden from the browser: the management API (default `http://127.0.0.1:9000`) and
the data plane (default `http://127.0.0.1:8000`). Both come from `config.json` in the web root, which the container
writes at start (`docker/warden/dashboard/`); `public/config.json` serves the dev server.

## Where things are

- `ROUTES.md`: the route inventory (every page, its group, who sees it, the API routes it calls, and its status).
- `HANDOFF.md`: the W16.13 handoff draft, including every W15 route and shape this app assumes.
- `PARITY.md`: where the copy of the PepperX dashboard came from and every deliberate difference.
- `src/App.jsx`: Warden's routes. `src/PepperXApp.jsx` is the copied PepperX route table, kept for its tests.
- `src/warden/api/`: the API client. `wardenApi.js` holds the one route table (`WARDEN_ROUTES`) with every path,
  which plan item adds it, and whether it is assumed; nothing else in the app knows a URL.
- `src/warden/auth/`: the session (`AuthContext.jsx`: sign-in, restore, refresh, logout, health polling, active
  tenant) and the role helpers (`access.js`).
- `src/warden/components/`: the shell (sidebar, topbar, layout, tenant switcher, role badge) and the generic record
  page (`ResourcePage.jsx`, `RecordModal.jsx`, `ColumnSelector.jsx`, `SecretDialog.jsx`).
- `src/warden/views/`: Login, Home, Request history, API Explorer, Settings, Server, and the administration pages
  (`admin/resources.jsx` configures each record table; `admin/AdminViews.jsx` adds the special pages).
- `src/i18n/warden/<locale>.json`: Warden's strings, merged under the `warden` key, in English, Spanish, French,
  German, Simplified Chinese, and Japanese.
- `qa/warden-smoke.mjs`: a Playwright smoke test against a mocked API (instructions in the file).

## Conventions

- A route the server does not answer (an older Warden, say) shows "Not available on this server yet" with the
  route and plan item, detected from Warden's 404 "No route matches" answer, rather than an error.
- The sidebar is short: related pages are tabs inside one entry (Data, Tenants, Access, Activity, Node, System), each
  tab with its own URL (`/dashboard/access/users`), so back and bookmarks work. `src/warden/navigation.js` is the one
  table for the sidebar, the routes, the tabs, titles, and the tour; `ROUTES.md` lists the entries and tabs. Old page
  URLs (`/dashboard/users`) redirect to their tabs.
- Pages a role cannot open are hidden (a tab, or an entry with no tab left) and show "Not allowed" if typed in.
- Every visible string goes through i18next; `npm run lint` fails on JSX text that does not.
- Styles use only the design tokens in `src/index.css`; Warden's own classes are in `src/warden/warden.css`.
