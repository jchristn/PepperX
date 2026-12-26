# PepperX.Warden Dashboard

The administrative console for PepperX.Warden (`archive/WARDEN_PLAN.md`, W16): sign in against Warden's management API,
provision tenants, users, and credentials, govern roles and permissions, and observe requests, audit, and the proxy.
The default sign-in is `admin@pepperx` with password `password` (public development defaults; change them before the
server is reachable by others).

Tables of deletable records select several rows for one "Delete selected" (protected rows, such as the system
tenant, built-in roles, and your own session, cannot be selected). Home and Request history offer "Last 60 days",
matching the Docker stack's 60-day request history, and Analytics offers "Last 90 days". The light and dark themes
apply to native controls too.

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
writes at start (`docker/warden/dashboard/`); `public/config.json` serves the dev server. `s3Url` (default
`http://127.0.0.1:8001`, `WARDEN_S3_URL` in the container) is Warden's S3 port as clients reach it, used only for the
snippets on Data > Connect. `nfsPort` and `smbPort` (`WARDEN_NFS_PUBLIC_PORT` and `WARDEN_SMB_PUBLIC_PORT`) are the ports clients reach
NFS and SMB on, for Data > Connect and Data > Shares; without them the pages show the listeners' own.

S3 through Warden (S22): Data > Connect lists the active tenant's S3 endpoints (path-style, and virtual-hosted for the
tenant's `s3BaseDomain` and the shared base domains) with AWS CLI, boto3, JavaScript v3, and AWSSDK.S3 snippets,
presigned URLs, and presigned POSTs; the same dialog opens from "S3 connection" on a tenant or a credential. System >
Settings has an S3 card for `dataPlane.s3Protocol`. `src/warden/s3.js` holds the snippets, endpoints, and the S3
request types and status codes the Audit and Request history filters offer.

NFS through Warden (FP9): Access > File protocols turns NFS on for the active tenant, sets mutual TLS and Kerberos each
to off, allowed, or required (a method the system does not allow is disabled, and AUTH_SYS alone is never accepted),
chooses the weakest Kerberos flavor, and manages Kerberos realms with their keytabs and principal mappings. "Client
certificates" on a credential registers the certificates NFS clients present over mutual TLS (never a private key).
Users and credentials show and take POSIX user and group IDs. Data > Connect has an NFS card with mount commands for
both methods, and System > Settings explains the `files` and `dataPlane.nfs` sections. `src/warden/fileProtocols.js`
holds the rules, the keytab reading, and the mount commands.

SMB through Warden (FP10): the same page turns SMB on, with access keys, SMB passwords, or both, and an encryption policy
for SMB 3. "SMB password" on a user sets or removes the password SMB clients use with the user's ID; it is never shown.
Data > Connect has an SMB card with commands for Windows, macOS, Linux, and smbclient, for the methods the tenant allows.

Open files and locks (FP16.6): Activity > Open files and locks lists what NFS and SMB clients hold in the active tenant's
containers, for tenant administrators, and releases what a client that is gone still holds. The list and the dialog are
the node dashboard's (`src/components/files/FileHolds.jsx`, see `PARITY.md`), over Warden's management API.

Storage (ST18, ST24): system administrators get Cluster (controllers and storage nodes) and Storage (overview, volumes,
policies, jobs, rebalance), the PepperX pages through Warden's data plane. Storage > Policies also publishes a protection
policy to no tenant, to all, or to chosen ones. Whoever may update a container chooses its protection on Data > Containers,
among the policies published to the tenant; a container keeps a policy that is withdrawn later. "Drain" on System > Proxy
stops client traffic to a controller and moves no data; on Cluster it empties a storage node.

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
- `src/warden/protection.js` and `src/warden/components/PublishPolicyDialog.jsx`: what a tenant may choose, and the dialog
  that decides it.
- `qa/warden-smoke.mjs`: a Playwright smoke test against a mocked API; `qa/warden-live.mjs`, a visual sweep against a live
  Warden; and `qa/warden-storage.mjs`, the storage pages and the choice of a policy against a live Warden with storage nodes
  (instructions in each file). The other `qa/` scripts are described in
  [`qa/README.md`](qa/README.md).

## Conventions

- A route the server does not answer (an older Warden, say) shows "Not available on this server yet" with the
  route and plan item, detected from Warden's 404 "No route matches" answer, rather than an error.
- The sidebar is short: related pages are tabs inside one entry (Data, Tenants, Access, Activity, Storage, Controller, System), each
  tab with its own URL (`/dashboard/access/users`), so back and bookmarks work. `src/warden/navigation.js` is the one
  table for the sidebar, the routes, the tabs, titles, and the tour; `ROUTES.md` lists the entries and tabs. Old page
  URLs (`/dashboard/users`) redirect to their tabs.
- Pages a role cannot open are hidden (a tab, or an entry with no tab left) and show "Not allowed" if typed in.
- Every visible string goes through i18next; `npm run lint` fails on JSX text that does not.
- Styles use only the design tokens in `src/index.css`; Warden's own classes are in `src/warden/warden.css`.
