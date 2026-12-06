# Dashboard QA scripts

Three Playwright sweeps that catch the class of regression unit tests cannot: layout that breaks at a
particular width, a theme that renders unreadable text, a locale whose longer strings overflow their
container, and console errors that only appear against a live server.

Both need a PepperX node and the dev server running:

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

Every script reads three environment variables:

| Variable | Default | Meaning |
|---|---|---|
| `PEPPERX_DASHBOARD` | `http://localhost:3000` | The dev server |
| `PEPPERX_ENDPOINT` | `http://localhost:8100` | The node's REST endpoint |
| `PEPPERX_QA_PREFIX` | none | Prefix for screenshot and report names, so a Durable and a Memory sweep can share one directory |
| `PEPPERX_ANALYTICS_MOCK` | none | Turns on the dashboard's dev-only analytics mock (`data`, `empty`, `disabled`, `partial`, `nokeys`) so the Analytics tabs have data on a node without `/v1.0/admin/analytics`. Needs the dev server, not a production build |

Run each sweep once against a Durable node and once against a Memory node: several views and dialogs
differ by mode.

```bash
PEPPERX_ENDPOINT=http://localhost:8000 PEPPERX_QA_PREFIX=durable node qa/visual.mjs ./qa-output
PEPPERX_ENDPOINT=http://localhost:8100 PEPPERX_QA_PREFIX=memory node qa/visual.mjs ./qa-output
```

## visual.mjs

Every route at 1280 / 768 / 390 px in both light and dark themes. Fails on any console error,
uncaught exception, or horizontal page overflow. The routes include every Analytics tab
(`/analytics/<tab>?range=day`), a deep link with filters, a custom window, and the `/requests`
redirect. Without the mock, a node that lacks the analytics routes answers them with 404 and the tabs
show their "not available on this node" state; those 404s are counted in the report, not failed.

```bash
node qa/visual.mjs ./qa-output
```

## locales.mjs

Every supported locale (en, es, fr, de, zh, ja, read from `src/i18n/localeRegistry.js`) across the
main routes and every Analytics tab. Checks that `document.documentElement` carries the right `lang`
and `dir`, that nothing overflows, and that no raw `analytics.*` translation key is printed.

```bash
node qa/locales.mjs ./qa-output-locales
```

German and Spanish run longest and Chinese and Japanese exercise CJK line breaking, so overflow
problems show up there first.

## modals.mjs

The dialogs added in v0.2.0, in both themes: the value viewer for every value type, its command
console, the envelope editor, the restart confirmation, the mode-switch confirmation (cancelled, never
confirmed), and the backup form (Durable only). For each it checks that focus starts inside the dialog,
Tab and Shift+Tab stay inside it, Escape closes it, and focus returns to the control that opened it, and
it records the Tab order in the report.

It also checks the Analytics tab list by keyboard (Left, Right, Home, End move selection and focus
together, the panel stays labelled by the selected tab, and the query string survives) and, with
`PEPPERX_ANALYTICS_MOCK` set, a chart by keyboard (arrow keys move between buckets with a tooltip,
Enter sets a custom window shown as a chip, the chip clears it) and the Analytics reset confirmation in
Settings.

The value viewers read one key per type from the container `resp0` (RESP database 0; override with
`PEPPERX_QA_CONTAINER`): `str:1`, `h:1`, `l:1`, `s:1`, `z:1`, `stream:1`, `geo:1`, `hll:1`, `json:1`,
`bf:1`, `cf:1`, `cms:1`, `topk:1`, `td:1`, `ts:1`, `vs:1`. Write them over RESP first; a missing key is
reported.

```bash
node qa/modals.mjs ./qa-output-modals
```

Every script writes screenshots plus a report into the output directory. Review the screenshots
even when the report is clean: they catch what assertions cannot, like a chart with colliding axis
labels or a card with an unbalanced header.
