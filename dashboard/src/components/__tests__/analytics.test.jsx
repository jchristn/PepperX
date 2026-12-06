/**
 * Phase M25 (Analytics, D41) dashboard tests, T-DSH-101 to 130: URL state, routes and the `/requests`
 * redirect, the WAI-ARIA tabs, one range control driving every chart on a tab, chart and frame states,
 * the data table and aria summary, request history inside the shared range, mode-specific panels,
 * filters from the catalog, top keys off, formatters, the Settings section, and locale parity.
 *
 * Every analytics route is answered by the same mock data layer the dev-only mock mode uses
 * (`utils/analyticsMock.js`), so the tests exercise the M25.6 contract's field names.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import App from '../../App.jsx';
import { AppProvider } from '../../context/AppContext.jsx';
import ActivityChart from '../ActivityChart.jsx';
import AutoRefresh from '../AutoRefresh.jsx';
import ChartFrame from '../analytics/ChartFrame.jsx';
import StackedBarChart from '../analytics/StackedBarChart.jsx';
import MultiLineChart from '../analytics/MultiLineChart.jsx';
import StackedAreaChart from '../analytics/StackedAreaChart.jsx';
import HistogramChart from '../analytics/HistogramChart.jsx';
import { linePath, niceTicks } from '../analytics/chartKit.jsx';
import { analyticsUpdate, toAnalyticsDraft, validateAnalyticsDraft } from '../AnalyticsSettings.jsx';
import {
  ANALYTICS_TABS,
  analyticsQuery,
  bucketForWindow,
  formatKey,
  gaugeBucketSum,
  parseAnalyticsParams,
  writeAnalyticsParams,
} from '../../utils/analytics.js';
import { MOCK_SETTINGS, mockAnalyticsResponse } from '../../utils/analyticsMock.js';
import { formatLatency, formatPercentOne, formatRate } from '../../i18n/formatters.js';

const ENDPOINT = 'http://node:8000';

function response({ status = 200, json }) {
  const body = json !== undefined ? JSON.stringify(json) : '';
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

/**
 * A fetch mock: the node root answers with the mode, analytics routes come from the mock data layer
 * (or `analytics(path)` when given, for 404 and special cases), request history answers empty pages,
 * and anything else answers an empty object.
 */
function routedFetch({ mode = 'Durable', analytics = null, scenario = 'data', settings = null } = {}) {
  return vi.fn(async (url, init = {}) => {
    const method = init.method || 'GET';
    const path = String(url).replace(ENDPOINT, '');
    if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.2.0', Mode: mode } });
    if (path.startsWith('/v1.0/admin/analytics')) {
      if (analytics) {
        const custom = analytics(path, method);
        if (custom) return response(custom);
      }
      const { status, body } = mockAnalyticsResponse(method, path, { mode, scenario });
      return response({ status, json: body });
    }
    if (path.startsWith('/v1.0/api/request-history/summary')) {
      return response({ json: { TotalCount: 3, TotalSuccess: 2, TotalFailure: 1, AverageDurationMs: 4, Buckets: [] } });
    }
    if (path.startsWith('/v1.0/api/request-history')) {
      return response({ json: { Entries: [{ Id: 'r1', Method: 'GET', StatusCode: 200, Path: '/v1.0/containers', DurationMs: 3, CreatedUtc: new Date().toISOString() }], TotalCount: 1 } });
    }
    if (path.startsWith('/v1.0/admin/settings') && method === 'GET') return response({ json: settings ?? {} });
    if (path.startsWith('/v1.0/admin/settings') && method === 'PUT') {
      const body = JSON.parse(init.body);
      return response({ json: { Analytics: { ...MOCK_SETTINGS, Enabled: body.AnalyticsEnabled } } });
    }
    return response({ json: {} });
  });
}

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{`${location.pathname}${location.search}`}</output>;
}

function renderApp(path, options = {}) {
  const fetchMock = routedFetch(options);
  vi.stubGlobal('fetch', fetchMock);
  const utils = render(
    <MemoryRouter initialEntries={[path]}>
      <App />
      <LocationProbe />
    </MemoryRouter>,
  );
  return { ...utils, fetchMock };
}

const analyticsCalls = (fetchMock, route) =>
  fetchMock.mock.calls
    .map(([url]) => String(url).replace(ENDPOINT, ''))
    .filter((path) => path.startsWith(`/v1.0/admin/analytics/${route}`));

const location = () => screen.getByTestId('location').textContent;

beforeEach(() => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
  window.localStorage.setItem('pepperx.setupDismissed', 'true');
  window.localStorage.setItem('pepperx.autoRefresh.analytics', '0');
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
  window.localStorage.clear();
});

// ------------------------------------------------------------------ URL state (T-DSH-101..104)

describe('Analytics URL state', () => {
  it('parses the query string with defaults and drops invalid values', () => {
    const params = parseAnalyticsParams('range=week&protocol=Resp,Bogus&operation=GET&latency=TTFB&container=media');
    expect(params).toMatchObject({ range: 'week', protocol: 'Resp', operation: 'GET', latency: 'ttfb', container: 'media', from: null, to: null });
    expect(parseAnalyticsParams('range=year')).toMatchObject({ range: 'day', latency: 'total' });
    // A window needs both ends, in order.
    expect(parseAnalyticsParams('from=2026-12-06T10:00:00Z')).toMatchObject({ from: null, to: null });
    expect(parseAnalyticsParams('from=2026-12-06T11:00:00Z&to=2026-12-06T10:00:00Z')).toMatchObject({ from: null });
    expect(parseAnalyticsParams('from=2026-12-06T10:00:00Z&to=2026-12-06T11:00:00Z').from).toBe('2026-12-06T10:00:00.000Z');
  });

  it('writes patches, removes empty values and the default latency, and keeps unrelated keys', () => {
    const next = writeAnalyticsParams('lang=de&range=day&protocol=Rest', { range: 'month', protocol: '', latency: 'total', operation: 'GET' });
    expect(next.get('lang')).toBe('de');
    expect(next.get('range')).toBe('month');
    expect(next.has('protocol')).toBe(false);
    expect(next.has('latency')).toBe(false);
    expect(next.get('operation')).toBe('GET');
    expect(writeAnalyticsParams('', { latency: 'ttfb' }).get('latency')).toBe('ttfb');
  });

  it('sends range or fromUtc and toUtc, never both, and picks the bucket for a custom window', () => {
    expect(analyticsQuery(parseAnalyticsParams('range=week&protocol=S3'))).toEqual({ range: 'week', protocol: 'S3' });
    const custom = analyticsQuery(parseAnalyticsParams('range=week&from=2026-12-06T10:00:00Z&to=2026-12-06T11:00:00Z'));
    expect(custom.range).toBeUndefined();
    expect(custom.fromUtc).toBe('2026-12-06T10:00:00.000Z');
    expect(bucketForWindow(0, 3_600_000)).toBe(1);
    expect(bucketForWindow(0, 24 * 3_600_000)).toBe(15);
    expect(bucketForWindow(0, 7 * 24 * 3_600_000)).toBe(60);
    expect(bucketForWindow(0, 60 * 24 * 3_600_000)).toBe(360);
  });

  it('redirects /analytics and an unknown tab to protocols, and /requests to the request history tab, keeping the query string', async () => {
    const first = renderApp('/analytics?range=week');
    await waitFor(() => expect(location()).toBe('/analytics/protocols?range=week'));
    first.unmount();

    const second = renderApp('/analytics/nope?range=hour&protocol=Resp');
    await waitFor(() => expect(location()).toBe('/analytics/protocols?range=hour&protocol=Resp'));
    second.unmount();

    renderApp('/requests?range=week');
    await waitFor(() => expect(location()).toBe('/analytics/requests?range=week'));
    expect(await screen.findByRole('tab', { name: 'Request history' })).toHaveAttribute('aria-selected', 'true');
  });
});

// ------------------------------------------------------------------- tabs (T-DSH-105..106)

describe('AnalyticsTabs', () => {
  it('implements the tabs pattern: tablist, selected tab, controls, roving tabIndex, and a labelled panel', async () => {
    renderApp('/analytics/latency');
    const tablist = await screen.findByRole('tablist', { name: 'Analytics views' });
    const tabs = within(tablist).getAllByRole('tab');
    expect(tabs).toHaveLength(ANALYTICS_TABS.length);
    const latency = within(tablist).getByRole('tab', { name: 'Latency' });
    expect(latency).toHaveAttribute('aria-selected', 'true');
    expect(latency).toHaveAttribute('tabindex', '0');
    expect(tabs.filter((tab) => tab.getAttribute('tabindex') === '0')).toHaveLength(1);
    const panel = screen.getByRole('tabpanel');
    expect(latency).toHaveAttribute('aria-controls', panel.id);
    expect(panel).toHaveAttribute('aria-labelledby', latency.id);
  });

  it('moves with Left, Right, Home, and End, keeping the query string', async () => {
    renderApp('/analytics/latency?range=week&protocol=Resp');
    const latency = await screen.findByRole('tab', { name: 'Latency' });
    latency.focus();
    fireEvent.keyDown(latency, { key: 'ArrowRight' });
    await waitFor(() => expect(location()).toBe('/analytics/errors?range=week&protocol=Resp'));
    expect(screen.getByRole('tab', { name: 'Error rates' })).toHaveFocus();
    fireEvent.keyDown(document.activeElement, { key: 'ArrowLeft' });
    await waitFor(() => expect(location()).toContain('/analytics/latency'));
    fireEvent.keyDown(document.activeElement, { key: 'End' });
    await waitFor(() => expect(location()).toContain('/analytics/hotspots'));
    fireEvent.keyDown(document.activeElement, { key: 'Home' });
    await waitFor(() => expect(location()).toContain('/analytics/requests'));
    expect(screen.getByRole('tab', { name: 'Request history' })).toHaveFocus();
  });
});

// ------------------------------------------------- one range control per tab (T-DSH-107..109)

describe('the shared range control', () => {
  it('sits outside every chart: one range group in the toolbar, none inside the panel', async () => {
    renderApp('/analytics/protocols');
    await screen.findByText('Requests by protocol', { selector: 'h3' });
    const toolbar = screen.getByRole('toolbar', { name: 'Time range and filters' });
    expect(within(toolbar).getByRole('group', { name: 'Time range for every chart on this tab' })).toBeInTheDocument();
    expect(within(screen.getByRole('tabpanel')).queryByRole('button', { name: 'Last week' })).toBeNull();
  });

  it('drives every chart on the tab: after picking a range, every load carries it', async () => {
    const { fetchMock } = renderApp('/analytics/latency?range=day');
    await screen.findByText(/percentiles/, { selector: 'h3' });
    await waitFor(() => expect(analyticsCalls(fetchMock, 'histogram').length).toBeGreaterThan(0));
    fetchMock.mockClear();

    fireEvent.click(screen.getByRole('button', { name: 'Last week' }));
    await waitFor(() => expect(location()).toBe('/analytics/latency?range=week'));
    await waitFor(() => {
      expect(analyticsCalls(fetchMock, 'series').length).toBeGreaterThanOrEqual(2);
      expect(analyticsCalls(fetchMock, 'breakdown').length).toBeGreaterThanOrEqual(1);
      expect(analyticsCalls(fetchMock, 'histogram').length).toBeGreaterThanOrEqual(1);
    });
    const loads = [...analyticsCalls(fetchMock, 'series'), ...analyticsCalls(fetchMock, 'breakdown'), ...analyticsCalls(fetchMock, 'histogram')];
    for (const path of loads) expect(path).toContain('range=week');
    expect(screen.getByRole('button', { name: 'Last week' })).toHaveAttribute('aria-pressed', 'true');
  });

  it('keeps range and filters across a tab switch, and a deep link pins tab, range, and filters', async () => {
    const { fetchMock } = renderApp('/analytics/latency?range=week&protocol=Resp&operation=GET');
    await waitFor(() => expect(analyticsCalls(fetchMock, 'series').length).toBeGreaterThan(0));
    const first = analyticsCalls(fetchMock, 'series')[0];
    expect(first).toContain('range=week');
    expect(first).toContain('protocol=Resp');
    expect(first).toContain('operation=GET');
    fireEvent.click(screen.getByRole('tab', { name: 'Error rates' }));
    await waitFor(() => expect(location()).toBe('/analytics/errors?range=week&protocol=Resp&operation=GET'));
    expect(screen.getByLabelText('Protocol')).toHaveValue('Resp');
  });
});

// -------------------------------------------------------- charts and states (T-DSH-110..113)

describe('chart kit', () => {
  const times = [0, 60_000, 120_000, 180_000];

  it('draws stacked bars and a line, and Enter on a focused bucket selects it', () => {
    const onSelect = vi.fn();
    const { container } = render(
      <StackedBarChart
        times={times}
        series={[{ key: 'a', label: 'A', color: 'red', values: [1, 2, 0, 4] }, { key: 'b', label: 'B', color: 'blue', values: [1, 0, 3, 0] }]}
        line={{ label: 'Rate', color: 'black', values: [0.1, null, 0.2, 0.3], format: String }}
        formatValue={String}
        onSelect={onSelect}
        ariaLabel="Stacked"
      />,
    );
    expect(container.querySelectorAll('g[opacity] rect')).toHaveLength(5);
    const columns = container.querySelectorAll('.analytics-chart-column');
    expect(columns).toHaveLength(4);
    // Roving tabIndex: only the last bucket is in the tab order at first.
    expect([...columns].map((column) => column.getAttribute('tabindex'))).toEqual(['-1', '-1', '-1', '0']);
    act(() => columns[3].focus());
    fireEvent.keyDown(columns[3], { key: 'ArrowLeft' });
    expect(container.querySelectorAll('.analytics-chart-column')[2]).toHaveAttribute('tabindex', '0');
    expect(screen.getByRole('tooltip')).toHaveTextContent('B: 3');
    fireEvent.keyDown(container.querySelectorAll('.analytics-chart-column')[2], { key: 'Enter' });
    expect(onSelect).toHaveBeenCalledWith(2);
  });

  it('breaks lines and areas at gaps instead of drawing zeros', () => {
    expect(linePath([1, null, 3, 4], (index) => index, (value) => value)).toBe('M0.0,1.0 M2.0,3.0 L3.0,4.0');
    const { container } = render(
      <MultiLineChart times={times} series={[{ key: 'p99', label: 'p99', color: 'red', values: [5, null, 7, 8] }]} formatValue={String} ariaLabel="Lines" />,
    );
    expect(container.querySelector('path').getAttribute('d').match(/M/g)).toHaveLength(2);
    // An isolated reading between gaps gets a dot so it is still visible.
    expect(container.querySelectorAll('circle')).toHaveLength(1);
    const area = render(
      <StackedAreaChart times={times} series={[{ key: 'used', label: 'Used', color: 'red', values: [1, 2, null, 4] }]} formatValue={String} ariaLabel="Area" />,
    );
    expect(area.container.querySelectorAll('polygon')).toHaveLength(1);
    expect(gaugeBucketSum({ SampleCount: 0, Average: 5 })).toBeNull();
    expect(gaugeBucketSum({ SampleCount: 4, Average: 2.5 })).toBe(10);
  });

  it('draws a histogram on a log scale and computes nice axis ticks', () => {
    const { container } = render(
      <HistogramChart bins={[{ LowerBound: 0.5, UpperBound: 1, Count: 3 }, { LowerBound: 10, UpperBound: 20, Count: 9 }]} unit="ms" ariaLabel="Histogram" />,
    );
    const bars = [...container.querySelectorAll('rect:not(.analytics-chart-column)')];
    expect(bars).toHaveLength(2);
    expect(Number(bars[1].getAttribute('x'))).toBeGreaterThan(Number(bars[0].getAttribute('x')) + 200);
    expect(niceTicks(1234)).toEqual({ ceiling: 1500, ticks: [0, 500, 1000, 1500] });
    expect(niceTicks(0).ceiling).toBeGreaterThan(0);
  });

  it('renders loading, error with retry, empty, disabled, unavailable, not applicable, and partial states', () => {
    const retry = vi.fn();
    const frame = (state, extra = {}) => render(<ChartFrame title="Frame" state={state} {...extra}><p>chart body</p></ChartFrame>);
    let view = frame({ loading: true });
    expect(view.getByText('Loading…')).toBeInTheDocument();
    view.unmount();
    view = frame({ error: { message: 'boom' }, onRetry: retry });
    fireEvent.click(view.getByRole('button', { name: 'Retry' }));
    expect(retry).toHaveBeenCalled();
    view.unmount();
    view = frame({ empty: true });
    expect(view.getByText('Nothing in this window')).toBeInTheDocument();
    view.unmount();
    view = render(<MemoryRouter><ChartFrame title="Frame" state={{ empty: true, disabled: true }}><p>x</p></ChartFrame></MemoryRouter>);
    expect(view.getByText('Analytics is off')).toBeInTheDocument();
    expect(view.getByRole('link', { name: 'Open Analytics settings' })).toHaveAttribute('href', '/settings#analytics-settings');
    view.unmount();
    view = frame({ unavailable: true });
    expect(view.getByText('Not available on this node')).toBeInTheDocument();
    view.unmount();
    view = frame({}, { notApplicable: true });
    expect(view.getByText('Not applicable')).toBeInTheDocument();
    view.unmount();
    view = frame({ partial: true });
    expect(view.getByRole('note')).toHaveTextContent('older than the stored retention');
    expect(view.getByText('chart body')).toBeInTheDocument();
  });
});

// ---------------------------------------------- data table toggle and summaries (T-DSH-114..115)

describe('ChartFrame data table and summary', () => {
  it('toggles a data table with the same points and carries the summary in the figcaption', () => {
    render(
      <ChartFrame
        title="Requests"
        summary="Requests, last day: 12 requests."
        state={{}}
        table={{ columns: [{ key: 'v', label: 'Value', render: (row) => row.v }], rows: [{ id: 1, v: 'seven' }], rowId: (row) => row.id }}
      >
        <p>chart</p>
      </ChartFrame>,
    );
    const figure = screen.getByRole('figure', { name: 'Requests' });
    expect(within(figure).getByText('Requests, last day: 12 requests.').tagName).toBe('FIGCAPTION');
    const toggle = screen.getByRole('button', { name: 'Show data table' });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    fireEvent.click(toggle);
    expect(screen.getByRole('button', { name: 'Hide data table' })).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByRole('cell', { name: 'seven' })).toBeInTheDocument();
  });

  it('builds the protocol chart summary from the data', async () => {
    renderApp('/analytics/protocols?range=day');
    const caption = await screen.findByText(/^Requests by protocol, Last day, 15-minute buckets: .* requests, peak .*\/s at .*, RESP .*%\.$/);
    expect(caption.tagName).toBe('FIGCAPTION');
  });
});

// -------------------------------------------- request history inside Analytics (T-DSH-116..117)

describe('request history tab', () => {
  it('uses the shared range: the summary asks for the range bucket and the chart has no range control of its own', async () => {
    const { fetchMock } = renderApp('/analytics/requests?range=hour');
    await screen.findByText('/v1.0/containers');
    const summaries = fetchMock.mock.calls.map(([url]) => String(url)).filter((url) => url.includes('/request-history/summary'));
    expect(summaries.at(-1)).toContain('bucketMinutes=1');
    expect(screen.getAllByRole('group', { name: /Time range|API requests over time/ })).toHaveLength(1);
    // REST only: protocol and container filters are disabled with an explanation.
    expect(screen.getByLabelText('Protocol')).toBeDisabled();
    expect(screen.getByLabelText('Container')).toBeDisabled();
  });

  it('a custom window from the URL drives its loads and shows a removable chip', async () => {
    const { fetchMock } = renderApp('/analytics/requests?range=day&from=2026-12-06T10:00:00Z&to=2026-12-06T10:15:00Z');
    await screen.findByText('/v1.0/containers');
    const list = fetchMock.mock.calls.map(([url]) => String(url)).filter((url) => url.includes('/request-history?'));
    expect(list.at(-1)).toContain('fromUtc=2026-12-06T10%3A00%3A00.000Z');
    expect(list.at(-1)).toContain('toUtc=2026-12-06T10%3A15%3A00.000Z');
    fireEvent.click(screen.getByRole('button', { name: 'Remove the custom window' }));
    await waitFor(() => expect(location()).toBe('/analytics/requests?range=day'));
  });
});

// ------------------------------------------------------- mode-specific panels (T-DSH-118..120)

describe('mode-specific panels', () => {
  it('Capacity shows disk per node in Durable mode and memory against the limit in Memory mode', async () => {
    const durable = renderApp('/analytics/capacity', { mode: 'Durable' });
    expect(await screen.findByText('Disk used and free per node')).toBeInTheDocument();
    expect(screen.queryByText('Memory used against the limit')).toBeNull();
    durable.unmount();
    renderApp('/analytics/capacity', { mode: 'Memory' });
    expect(await screen.findByText('Memory used against the limit')).toBeInTheDocument();
    expect(screen.queryByText('Disk used and free per node')).toBeNull();
  });

  it('Keyspace shows the keyspace hit ratio in Memory mode and the cache hit ratio in Durable mode', async () => {
    const memory = renderApp('/analytics/keyspace', { mode: 'Memory' });
    expect(await screen.findByText('Keyspace hit ratio')).toBeInTheDocument();
    memory.unmount();
    renderApp('/analytics/keyspace', { mode: 'Durable' });
    expect(await screen.findByText('Cache hit ratio by container')).toBeInTheDocument();
  });

  it('offers the node filter only in Durable mode', async () => {
    const durable = renderApp('/analytics/protocols', { mode: 'Durable' });
    expect(await screen.findByLabelText('Node')).toBeInTheDocument();
    durable.unmount();
    renderApp('/analytics/protocols', { mode: 'Memory' });
    await screen.findByLabelText('Protocol');
    expect(screen.queryByLabelText('Node')).toBeNull();
  });
});

// ------------------------------------------------ filters, row clicks, top keys (T-DSH-121..124)

describe('filters and row clicks', () => {
  it('fills the operation filter from the catalog and writes it to the URL', async () => {
    renderApp('/analytics/protocols?protocol=Resp');
    const select = await screen.findByLabelText('Operation');
    await waitFor(() => expect(within(select).getByRole('option', { name: 'HGET' })).toBeInTheDocument());
    fireEvent.change(select, { target: { value: 'HGET' } });
    await waitFor(() => expect(location()).toBe('/analytics/protocols?protocol=Resp&operation=HGET'));
  });

  it('a row in the latency table sets the operation filter', async () => {
    renderApp('/analytics/latency?protocol=S3');
    const cell = await screen.findByText('UploadPart', { selector: 'td span' });
    fireEvent.click(cell.closest('tr'));
    await waitFor(() => expect(location()).toBe('/analytics/latency?protocol=S3&operation=UploadPart'));
  });

  it('a bar click narrows the window to the bucket and shows a chip', async () => {
    const { container } = renderApp('/analytics/protocols?range=hour');
    await screen.findByText('Requests by protocol', { selector: 'h3' });
    await waitFor(() => expect(container.querySelectorAll('.analytics-chart-column').length).toBeGreaterThan(10));
    fireEvent.click(container.querySelectorAll('.analytics-chart-column')[5]);
    await waitFor(() => expect(location()).toMatch(/range=hour&from=.*&to=/));
    expect(screen.getByRole('button', { name: 'Remove the custom window' })).toBeInTheDocument();
  });

  it('explains top keys with a link to Settings when key capture is off', async () => {
    renderApp('/analytics/hotspots', { scenario: 'nokeys' });
    expect(await screen.findByText('Keys are not captured')).toBeInTheDocument();
  });
});

// ------------------------------------------------------- availability (404) and disabled

describe('availability', () => {
  it('shows the not-available state, not a crash, when the node answers 404 for analytics routes', async () => {
    renderApp('/analytics/latency', { analytics: () => ({ status: 404, json: { Error: 'NotFound', Message: 'No matching route.' } }) });
    expect((await screen.findAllByText('Not available on this node')).length).toBeGreaterThan(0);
    expect(screen.getByRole('tablist')).toBeInTheDocument();
  });

  it('says analytics is off when the catalog reports Enabled false and nothing is stored', async () => {
    renderApp('/analytics/protocols', { scenario: 'disabled' });
    expect(await screen.findByText(/Analytics recording is off/)).toBeInTheDocument();
    expect((await screen.findAllByText('Analytics is off')).length).toBeGreaterThan(0);
  });
});

// ------------------------------------------------------------- formatters (T-DSH-125..127)

describe('analytics formatters', () => {
  it('formats latency with automatic units, including p99.9 fractions of a millisecond', () => {
    expect(formatLatency(0.042, 'en')).toBe('42 µs');
    expect(formatLatency(3.456, 'en')).toBe('3.46 ms');
    expect(formatLatency(45.67, 'en')).toBe('45.7 ms');
    expect(formatLatency(450.2, 'en')).toBe('450 ms');
    expect(formatLatency(2500, 'en')).toBe('2.5 s');
    expect(formatLatency(null, 'en')).toBe('\u2014');
    expect(formatLatency(1234.5, 'de')).toBe('1,23 s');
  });

  it('formats rates per second', () => {
    expect(formatRate(1240.4, 'en')).toBe('1,240/s');
    expect(formatRate(2.25, 'en')).toBe('2.3/s');
    expect(formatRate(undefined, 'en')).toBe('\u2014');
  });

  it('formats percent with one decimal from a ratio or from a percent', () => {
    expect(formatPercentOne(0.125, 'en')).toBe('12.5%');
    expect(formatPercentOne(0, 'en')).toBe('0.0%');
    expect(formatPercentOne(82.04, 'en', { percent: true })).toBe('82.0%');
    expect(formatPercentOne(0.5, 'fr')).toMatch(/^50,0\s?%$/);
  });
});

// ------------------------------------------------------------ Settings (T-DSH-128..129)

describe('Analytics settings', () => {
  it('validates whole numbers in range, and the Memory-only limit only in Memory mode', () => {
    const draft = toAnalyticsDraft(MOCK_SETTINGS);
    expect(validateAnalyticsDraft(draft, 'Durable')).toEqual({});
    expect(validateAnalyticsDraft({ ...draft, FlushIntervalSeconds: '4' })).toHaveProperty('FlushIntervalSeconds');
    expect(validateAnalyticsDraft({ ...draft, SixHourRetentionDays: '3651' })).toHaveProperty('SixHourRetentionDays');
    expect(validateAnalyticsDraft({ ...draft, MemoryMaxMiB: '0' }, 'Durable')).toEqual({});
    expect(validateAnalyticsDraft({ ...draft, MemoryMaxMiB: '0' }, 'Memory')).toHaveProperty('MemoryMaxMiB');
    expect(analyticsUpdate(draft, 'Memory').MemoryMaxBytes).toBe(67108864);
    expect(analyticsUpdate(draft, 'Durable').MemoryMaxBytes).toBeUndefined();
  });

  it('saves through the flat Analytics fields and blocks an invalid value', async () => {
    const { fetchMock } = renderApp('/settings', { settings: { Analytics: MOCK_SETTINGS } });
    const flush = await screen.findByLabelText('Flush interval (seconds)');
    const section = flush.closest('section');
    fireEvent.change(flush, { target: { value: '2' } });
    fireEvent.click(within(section).getByRole('button', { name: 'Save' }));
    expect(await within(section).findByText('Must be a whole number from 5 to 60.')).toBeInTheDocument();
    expect(fetchMock.mock.calls.filter(([, init = {}]) => init.method === 'PUT')).toHaveLength(0);

    fireEvent.change(flush, { target: { value: '30' } });
    fireEvent.click(within(section).getByRole('checkbox', { name: /Record analytics/ }));
    fireEvent.click(within(section).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(fetchMock.mock.calls.filter(([, init = {}]) => init.method === 'PUT')).toHaveLength(1));
    const body = JSON.parse(fetchMock.mock.calls.find(([, init = {}]) => init.method === 'PUT')[1].body);
    expect(body).toMatchObject({ AnalyticsFlushIntervalSeconds: 30, AnalyticsEnabled: false, AnalyticsCaptureKeys: true });
  });
});

// ------------------------------------------------------------- i18n parity (T-DSH-130)

describe('analytics translations', () => {
  it('has every analytics key, plural forms included, in all six locales', async () => {
    const keys = (object, prefix = '') =>
      Object.entries(object).flatMap(([key, value]) => (typeof value === 'string' ? [`${prefix}${key}`] : keys(value, `${prefix}${key}.`)));
    const source = keys(resources.en.translation.analytics);
    expect(source).toContain('aria.requests_one');
    expect(source).toContain('aria.requests_other');
    for (const locale of ['es', 'fr', 'de', 'zh', 'ja']) {
      expect(keys(resources[locale].translation.analytics).sort()).toEqual([...source].sort());
      expect(resources[locale].translation.nav.analytics).toBeTruthy();
    }
    await i18n.changeLanguage('en');
    expect(i18n.t('analytics.aria.requests', { count: 1 })).toBe('1 request');
    expect(i18n.t('analytics.aria.requests', { count: 1200 })).toBe('1,200 requests');
  });
});

// --------------------------------------------------------- contract, Home, auto refresh

describe('contract and regressions', () => {
  it('the mock layer answers every route with the M25.6 field names', () => {
    const get = (path, mode = 'Durable') => mockAnalyticsResponse('GET', `/v1.0/admin/analytics/${path}`, { mode }).body;
    const series = get('series?metric=latency&range=hour&groupBy=protocol');
    expect(Object.keys(series)).toEqual(expect.arrayContaining(['Mode', 'FromUtc', 'ToUtc', 'BucketMinutes', 'Resolution', 'Partial', 'Nodes', 'Metric', 'Latency', 'Totals', 'Series']));
    expect(series.Series[0].Points).toHaveLength(60);
    expect(series.Series[0].Points.at(-1).Open).toBe(true);
    expect(Object.keys(series.Series[0].Points[0])).toEqual(expect.arrayContaining(['BucketStartUtc', 'Count', 'ErrorRate', 'RequestsPerSecond', 'BytesInPerSecond', 'P50Ms', 'P999Ms', 'MaxMs', 'Open']));
    expect(Object.keys(get('breakdown?groupBy=operation').Rows[0])).toEqual(expect.arrayContaining(['SharePercent', 'Ttfb', 'Total', 'TotalMeasured', 'BytesMeasured', 'RequestBytesP95']));
    expect(get('gauges?metric=Connections&groupBy=protocol').Series[0].Points[0]).toHaveProperty('SampleCount');
    expect(get('live')).toHaveProperty('Capacity.ObjectCount');
    expect(get('top-keys')).toHaveProperty('Applicable', true);
    expect(get('catalog')).toHaveProperty('Tiers');
    expect(mockAnalyticsResponse('GET', '/v1.0/admin/analytics/series?range=day&fromUtc=x', {}).status).toBe(400);
    expect(mockAnalyticsResponse('DELETE', '/v1.0/admin/analytics', {}).status).toBe(400);
    expect(formatKey(null, 'AAE=')).toEqual({ text: 'AAE=', empty: false, binary: true });
    expect(formatKey('', null)).toMatchObject({ empty: true });
  });

  it("keeps Home's activity chart range control: an aria-pressed group of four ranges", () => {
    vi.stubGlobal('fetch', routedFetch());
    const onRange = vi.fn();
    render(
      <MemoryRouter>
        <AppProvider>
          <ActivityChart summary={null} rangeId="day" onRangeChange={onRange} title="Activity" />
        </AppProvider>
      </MemoryRouter>,
    );
    const group = screen.getByRole('group', { name: 'API requests over time' });
    const buttons = within(group).getAllByRole('button');
    expect(buttons.map((button) => button.textContent)).toEqual(['Last hour', 'Last day', 'Last week', 'Last month']);
    expect(within(group).getByRole('button', { name: 'Last day' })).toHaveAttribute('aria-pressed', 'true');
    fireEvent.click(within(group).getByRole('button', { name: 'Last week' }));
    expect(onRange).toHaveBeenCalledWith('week');
  });

  it('auto refresh skips a tick while the previous refresh is still running', async () => {
    vi.useFakeTimers();
    window.localStorage.setItem('pepperx.autoRefresh.test', '15');
    let resolve;
    const onRefresh = vi.fn(() => new Promise((done) => { resolve = done; }));
    render(<AutoRefresh onRefresh={onRefresh} storageKey="test" />);
    await act(async () => { vi.advanceTimersByTime(15_000); });
    await act(async () => { vi.advanceTimersByTime(15_000); });
    expect(onRefresh).toHaveBeenCalledTimes(1);
    await act(async () => { resolve(); });
    await act(async () => { vi.advanceTimersByTime(15_000); });
    expect(onRefresh).toHaveBeenCalledTimes(2);
  });
});
