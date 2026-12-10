/**
 * Phase M25 (Analytics, D41) dashboard tests, T-DSH-101 to 130: URL state, routes and the `/requests`
 * redirect, the view selector, one range control driving every chart on a view, chart and frame states,
 * the data table and aria summary, request history inside the shared range, mode-specific panels,
 * filters from the catalog (every view type honors the protocol filter, in the request and in what it
 * draws), the disk node selector, chart downloads (CSV and PNG) and the share menu, top keys off,
 * formatters, the Settings section, and locale parity.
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
import App from '../../PepperXApp.jsx';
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
import ShareMenu from '../analytics/ShareMenu.jsx';
import AnalyticsViewSelect from '../analytics/AnalyticsViewSelect.jsx';
import { csvBlob, exportFileName, renderPng, tableCsv, toCsv } from '../../utils/chartExport.js';
import { diskByNode, sumByBucket } from '../../views/analytics/CapacityPanel.jsx';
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
    expect(await screen.findByLabelText('View')).toHaveValue('requests');
    expect(screen.getByRole('heading', { level: 1, name: 'Request history' })).toBeInTheDocument();
  });
});

// ------------------------------------------------------------- view selector (T-DSH-105..106)

describe('the view selector', () => {
  it('is a labelled native select with every view in four groups, and no tab roles', async () => {
    renderApp('/analytics/latency');
    const select = await screen.findByLabelText('View');
    expect(select.tagName).toBe('SELECT');
    expect(select).toHaveValue('latency');
    const groups = [...select.querySelectorAll('optgroup')].map((group) => [group.label, [...group.querySelectorAll('option')].map((option) => option.textContent)]);
    expect(groups).toEqual([
      ['Traffic', ['Request history', 'Requests by protocol', 'Throughput and payloads']],
      ['Performance', ['Latency', 'Error rates']],
      ['Resources', ['Active connections', 'Multipart uploads', 'Capacity', 'Containers and objects']],
      ['Insights', ['Keyspace', 'Hot spots']],
    ]);
    expect(within(select).getAllByRole('option')).toHaveLength(ANALYTICS_TABS.length);
    expect(screen.queryByRole('tablist')).toBeNull();
    expect(screen.queryByRole('tab')).toBeNull();
    expect(screen.queryByRole('tabpanel')).toBeNull();
    // The heading names the view, and the content region is labelled by it.
    const heading = screen.getByRole('heading', { level: 1, name: 'Latency' });
    const region = screen.getByRole('region', { name: 'Latency' });
    expect(region).toHaveAttribute('aria-labelledby', heading.id);
  });

  it('navigates on change, keeps the query string, and leaves focus on the select (keyboard selection)', async () => {
    renderApp('/analytics/latency?range=week&protocol=Resp');
    const select = await screen.findByLabelText('View');
    select.focus();
    // A keyboard user changes a native select with the arrow keys, which fires change.
    fireEvent.keyDown(select, { key: 'ArrowDown' });
    fireEvent.change(select, { target: { value: 'errors' } });
    await waitFor(() => expect(location()).toBe('/analytics/errors?range=week&protocol=Resp'));
    expect(screen.getByLabelText('View')).toBe(select);
    // Named by its label alone (not 'View Latency'), and the filters likewise.
    expect(screen.getByRole('combobox', { name: 'View' })).toBe(select);
    expect(screen.getByRole('combobox', { name: 'Protocol' })).toBeInTheDocument();
    expect(select).toHaveFocus();
    expect(select).toHaveValue('errors');
    expect(await screen.findByRole('heading', { level: 1, name: 'Error rates' })).toBeInTheDocument();
    fireEvent.change(select, { target: { value: 'hotspots' } });
    await waitFor(() => expect(location()).toBe('/analytics/hotspots?range=week&protocol=Resp'));
    expect(select).toHaveFocus();
  });

  it('mounts only the active view panel', async () => {
    renderApp('/analytics/errors');
    await screen.findByText('Errors over time', { selector: 'h3' });
    expect(screen.queryByText('Requests by protocol', { selector: 'h3' })).toBeNull();
    expect(screen.queryByText(/percentiles/, { selector: 'h3' })).toBeNull();
  });
});

// ------------------------------------------------- one range control per tab (T-DSH-107..109)

describe('the shared range control', () => {
  it('sits outside every chart: one range group in the toolbar, none inside the panel', async () => {
    renderApp('/analytics/protocols');
    await screen.findByText('Requests by protocol', { selector: 'h3' });
    const toolbar = screen.getByRole('toolbar', { name: 'View, time range, and filters' });
    expect(within(toolbar).getByRole('group', { name: 'Time range for every chart on this view' })).toBeInTheDocument();
    expect(within(toolbar).getByLabelText('View')).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'Requests by protocol' })).queryByRole('button', { name: 'Last week' })).toBeNull();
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

  it('offers the last 90 days, which the 6-hour tier keeps, and asks for it as a window of 360 six-hour buckets', async () => {
    const { fetchMock } = renderApp('/analytics/protocols?range=day');
    await screen.findByText('Requests by protocol', { selector: 'h3' });
    expect(screen.queryByRole('button', { name: 'Last 60 days' })).toBeNull();
    fetchMock.mockClear();
    fireEvent.click(screen.getByRole('button', { name: 'Last 90 days' }));
    await waitFor(() => expect(location()).toBe('/analytics/protocols?range=ninetyDays'));
    await waitFor(() => expect(analyticsCalls(fetchMock, 'series').length).toBeGreaterThan(0));
    for (const path of analyticsCalls(fetchMock, 'series')) {
      const query = new URLSearchParams(path.split('?')[1]);
      expect(query.get('range')).toBeNull();
      expect(query.get('bucketMinutes')).toBe('360');
      expect((Date.parse(query.get('toUtc')) - Date.parse(query.get('fromUtc'))) / 3_600_000).toBe(2160);
    }
    expect(screen.getByRole('button', { name: 'Last 90 days' })).toHaveAttribute('aria-pressed', 'true');
  });

  it('builds the 90-day window from aligned six-hour buckets that stay put until the next bucket opens', () => {
    const now = Date.parse('2026-12-10T08:20:00Z');
    const query = analyticsQuery(parseAnalyticsParams('range=ninetyDays'), {}, now);
    expect(query).toEqual({ fromUtc: '2026-09-11T12:00:00.000Z', toUtc: '2026-12-10T12:00:00.000Z', bucketMinutes: 360 });
    expect(analyticsQuery(parseAnalyticsParams('range=ninetyDays'), {}, now + 3 * 3_600_000)).toEqual(query);
    expect(analyticsQuery(parseAnalyticsParams('range=month'), {}, now)).toEqual({ range: 'month' });
    // Sixty days is a request-history range, not an analytics one.
    expect(parseAnalyticsParams('range=sixtyDays').range).toBe('day');
  });

  it('navigates once per view change, though type-ahead fires a change per keystroke', () => {
    const onChange = vi.fn();
    render(<AnalyticsViewSelect value="latency" onChange={onChange} />);
    const select = screen.getByRole('combobox', { name: 'View' });
    fireEvent.change(select, { target: { value: 'latency' } });
    expect(onChange).not.toHaveBeenCalled();
    fireEvent.change(select, { target: { value: 'errors' } });
    expect(onChange).toHaveBeenCalledWith('errors');
    // Before the route lands (the value prop is still latency), the select keeps the new view and a
    // repeated change for it does not navigate twice.
    expect(select).toHaveValue('errors');
    fireEvent.change(select, { target: { value: 'errors' } });
    expect(onChange).toHaveBeenCalledTimes(1);
  });

  it('keeps range and filters across a tab switch, and a deep link pins tab, range, and filters', async () => {
    const { fetchMock } = renderApp('/analytics/latency?range=week&protocol=Resp&operation=GET');
    await waitFor(() => expect(analyticsCalls(fetchMock, 'series').length).toBeGreaterThan(0));
    const first = analyticsCalls(fetchMock, 'series')[0];
    expect(first).toContain('range=week');
    expect(first).toContain('protocol=Resp');
    expect(first).toContain('operation=GET');
    fireEvent.change(screen.getByLabelText('View'), { target: { value: 'errors' } });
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
    expect(view.getByRole('link', { name: 'Open Analytics settings' })).toHaveAttribute('href', '/node/settings#analytics-settings');
    view.unmount();
    view = frame({ unavailable: true });
    expect(view.getByText('Not available on this node')).toBeInTheDocument();
    view.unmount();
    view = frame({}, { notApplicable: true });
    expect(view.getByText('Not applicable')).toBeInTheDocument();
    view.unmount();
    view = frame({ refused: true });
    expect(view.getByText('Not available for your role')).toBeInTheDocument();
    expect(view.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
    expect(view.queryByText('chart body')).not.toBeInTheDocument();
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
  it('Capacity shows disk in Durable mode and memory against the limit in Memory mode', async () => {
    const durable = renderApp('/analytics/capacity', { mode: 'Durable' });
    expect(await screen.findByText('Disk used and free, All nodes')).toBeInTheDocument();
    expect(screen.queryByText('Memory used against the limit')).toBeNull();
    durable.unmount();
    renderApp('/analytics/capacity', { mode: 'Memory' });
    expect(await screen.findByText('Memory used against the limit')).toBeInTheDocument();
    // Memory mode: the disk chart is not applicable and has no node selector.
    expect(screen.getByText('Disk used and free', { selector: 'h3' })).toBeInTheDocument();
    expect(screen.getByText(/there is no disk volume to chart/)).toBeInTheDocument();
    expect(document.getElementById('analytics-disk-node')).toBeNull();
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
    expect(screen.getByLabelText('View')).toHaveValue('latency');
  });

  it('shows the role state, not an error, when the server refuses analytics with 403', async () => {
    renderApp('/analytics/errors', {
      analytics: (path) => (path.includes('/catalog') ? null : { status: 403, json: { Error: 'AuthorizationDenied', Message: 'The request is not permitted.' } }),
    });
    expect((await screen.findAllByText('Not available for your role')).length).toBeGreaterThan(0);
    expect(screen.queryByText(/The request is not permitted/)).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('shows the neutral empty state on every chart when every answer is empty (a tenant with no containers)', async () => {
    for (const tab of ['protocols', 'throughput', 'latency', 'errors', 'hotspots']) {
      const view = renderApp(`/analytics/${tab}`, { scenario: 'empty' });
      expect((await screen.findAllByText('Nothing in this window')).length).toBeGreaterThan(0);
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      expect(screen.queryByText(/not permitted/)).not.toBeInTheDocument();
      view.unmount();
    }
  });

  it('with the container filter, charts the node keeps for the whole node only say so and send nothing', async () => {
    const nodeOnly = /groupBy=(operation|commandFamily|statusClass|statusCode|client|errorKind)|excludeStatus=|measure=(ttfb|requestBytes|responseBytes)/;
    for (const tab of ['protocols', 'throughput', 'latency', 'errors', 'hotspots']) {
      const view = renderApp(`/analytics/${tab}?container=orders`);
      expect((await screen.findAllByText(/Not kept per container/)).length).toBeGreaterThan(0);
      const sent = view.fetchMock.mock.calls.map(([url]) => String(url)).filter((url) => /\/analytics\/(series|breakdown|histogram)/.test(url));
      expect(sent.length).toBeGreaterThan(0);
      for (const url of sent) expect(url, `${tab}: ${url}`).not.toMatch(nodeOnly);
      view.unmount();
    }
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

// --------------------------------------------- the protocol filter on every view type (owner item 2)

const frameOf = (title) => screen.getByText(title, { selector: 'h3' }).closest('figure');
const legendOf = (figure) => within(within(figure).getByRole('list', { name: 'Legend' })).getAllByRole('listitem').map((item) => item.textContent);
const param = (path, name) => new URLSearchParams(path.split('?')[1] ?? '').get(name);

async function chooseProtocol(value) {
  const select = await screen.findByLabelText('Protocol');
  await waitFor(() => expect(within(select).getByRole('option', { name: 'REST' })).toBeInTheDocument());
  fireEvent.change(select, { target: { value } });
}

describe('RESP command families', () => {
  it('labels each family from the row Value, as the server sends it (Operation is null)', async () => {
    const body = mockAnalyticsResponse('GET', '/v1.0/admin/analytics/breakdown?range=hour&groupBy=commandFamily&protocol=Resp&orderBy=count&limit=20', { mode: 'Durable', now: 1_800_000_000_000 }).body;
    expect(body.Rows.length).toBeGreaterThan(0);
    for (const row of body.Rows) expect([row.Operation, typeof row.Value]).toEqual([null, 'string']);
    renderApp('/analytics/protocols?range=hour');
    const frame = (await screen.findByText('RESP command families', { selector: 'h3' })).closest('figure');
    await waitFor(() => expect(within(frame).getAllByText('@string').length).toBeGreaterThan(0));
    expect(within(frame).queryByText('?')).toBeNull();
  });
});

describe('the protocol filter, per view type', () => {
  it('series (Requests by protocol): the request carries protocol and the chart draws only that protocol', async () => {
    const { fetchMock } = renderApp('/analytics/protocols?range=hour');
    await waitFor(() => expect(legendOf(frameOf('Requests by protocol'))).toContain('RESP'));
    fetchMock.mockClear();
    await chooseProtocol('Rest');
    await waitFor(() => expect(location()).toBe('/analytics/protocols?range=hour&protocol=Rest'));
    await waitFor(() => expect(legendOf(frameOf('Requests by protocol'))).toEqual(['REST']));
    const series = analyticsCalls(fetchMock, 'series');
    expect(series.length).toBeGreaterThan(0);
    for (const path of series) expect(param(path, 'protocol')).toBe('Rest');
    for (const path of analyticsCalls(fetchMock, 'breakdown').filter((path) => param(path, 'groupBy') !== 'commandFamily')) expect(param(path, 'protocol')).toBe('Rest');
    // The data table has one column per protocol shown: the bucket and REST.
    fireEvent.click(within(frameOf('Requests by protocol')).getByRole('button', { name: 'Show data table' }));
    const headers = within(frameOf('Requests by protocol')).getAllByRole('columnheader').map((cell) => cell.textContent);
    expect(headers).toEqual(['Bucket', 'REST']);
  });

  it('breakdown and histogram (Latency): requests carry protocol and the totals are recomputed', async () => {
    const all = mockAnalyticsResponse('GET', '/v1.0/admin/analytics/histogram?range=day&measure=total', { mode: 'Durable', now: 1_800_000_000_000 }).body;
    const rest = mockAnalyticsResponse('GET', '/v1.0/admin/analytics/histogram?range=day&measure=total&protocol=Rest', { mode: 'Durable', now: 1_800_000_000_000 }).body;
    expect(rest.Count).toBeGreaterThan(0);
    expect(rest.Count).toBeLessThan(all.Count);
    const { fetchMock } = renderApp('/analytics/latency?range=day');
    await screen.findByText(/percentiles/, { selector: 'h3' });
    fetchMock.mockClear();
    await chooseProtocol('Rest');
    await waitFor(() => expect(analyticsCalls(fetchMock, 'histogram').length).toBeGreaterThan(0));
    for (const path of [...analyticsCalls(fetchMock, 'histogram'), ...analyticsCalls(fetchMock, 'breakdown')]) expect(param(path, 'protocol')).toBe('Rest');
    // The p99 small multiples show REST alone.
    await waitFor(() => {
      const titles = [...frameOf('p99 by protocol').querySelectorAll('.small-multiple-title')].map((node) => node.textContent);
      expect(titles).toEqual(['REST']);
    });
  });

  it('gauges (Connections): no protocol is sent, the per-protocol chart is narrowed, and other gauges say the filter does not apply', async () => {
    const { fetchMock } = renderApp('/analytics/connections?range=day');
    await waitFor(() => expect(legendOf(frameOf('Connections by protocol'))).toContain('RESP'));
    fetchMock.mockClear();
    await chooseProtocol('Rest');
    await waitFor(() => expect(legendOf(frameOf('Connections by protocol'))).toEqual(['REST']));
    const gauges = analyticsCalls(fetchMock, 'gauges');
    expect(gauges.length).toBeGreaterThan(0);
    for (const path of gauges) expect(param(path, 'protocol')).toBeNull();
    // Live table rows follow the filter too.
    await waitFor(() => expect(within(frameOf('Live connections')).queryByText('RESP')).toBeNull());
    expect(within(frameOf('Connections by protocol')).queryByRole('note')).toBeNull();

    // A gauge without a protocol dimension says so instead of silently ignoring the filter.
    fireEvent.change(screen.getByLabelText('View'), { target: { value: 'uploads' } });
    await waitFor(() => expect(within(frameOf('Active uploads')).getByRole('note')).toHaveTextContent('Not narrowed by Protocol'));
  });

  it('slow requests and top keys (Hot spots): requests carry protocol and only that protocol is listed', async () => {
    const { fetchMock } = renderApp('/analytics/hotspots?range=day');
    await screen.findByText('Slow requests', { selector: 'h3' });
    fetchMock.mockClear();
    await chooseProtocol('S3');
    await waitFor(() => expect(analyticsCalls(fetchMock, 'slow-requests').length).toBeGreaterThan(0));
    expect(param(analyticsCalls(fetchMock, 'slow-requests')[0], 'protocol')).toBe('S3');
    await waitFor(() => expect(analyticsCalls(fetchMock, 'top-keys').length).toBeGreaterThan(0));
    expect(param(analyticsCalls(fetchMock, 'top-keys')[0], 'protocol')).toBe('S3');
    await waitFor(() => {
      const protocols = within(frameOf('Slow requests')).getAllByRole('row').slice(1).map((row) => row.children[1].textContent);
      expect(protocols.length).toBeGreaterThan(0);
      expect(new Set(protocols)).toEqual(new Set(['S3']));
    });
  });

  it('shows a set filter as a removable chip', async () => {
    renderApp('/analytics/protocols?protocol=Resp&container=media');
    const chips = await screen.findByRole('group', { name: 'Active filters' });
    expect(within(chips).getByText('Protocol: RESP')).toBeInTheDocument();
    fireEvent.click(within(chips).getByRole('button', { name: 'Remove filter Protocol: RESP' }));
    await waitFor(() => expect(location()).toBe('/analytics/protocols?container=media'));
  });

  it('clears every filter at once and keeps the range', async () => {
    renderApp('/analytics/errors?range=week&protocol=Resp&operation=GET');
    fireEvent.click(await screen.findByRole('button', { name: 'Clear filters' }));
    await waitFor(() => expect(location()).toBe('/analytics/errors?range=week'));
    expect(screen.queryByRole('group', { name: 'Active filters' })).toBeNull();
  });

  it('the mock filters before aggregating, as the server does', () => {
    const now = 1_800_000_000_000;
    const get = (query) => mockAnalyticsResponse('GET', `/v1.0/admin/analytics/series?${query}`, { mode: 'Durable', now }).body;
    const all = get('range=day&metric=requests&groupBy=protocol');
    const rest = get('range=day&metric=requests&groupBy=protocol&protocol=Rest');
    expect(rest.Series.map((item) => item.Protocol)).toEqual(['Rest']);
    const restInAll = all.Series.find((item) => item.Protocol === 'Rest').Points.reduce((sum, point) => sum + point.Count, 0);
    expect(rest.Totals.Count).toBe(restInAll);
    expect(rest.Totals.TotalP99Ms).not.toBe(all.Totals.TotalP99Ms);
    const without404 = get('range=day&metric=errors&excludeStatus=404');
    const errors = get('range=day&metric=errors');
    expect(without404.Totals.Count).toBeLessThan(errors.Totals.Count);
    expect(mockAnalyticsResponse('GET', '/v1.0/admin/analytics/gauges?range=day&metric=Connections&protocol=Rest', { mode: 'Durable', now }).status).toBe(400);
    const catalog = mockAnalyticsResponse('GET', '/v1.0/admin/analytics/catalog?range=day', { mode: 'Durable', now }).body;
    expect(catalog.Nodes.length).toBeGreaterThanOrEqual(2);
    expect(catalog.Nodes[0]).toMatchObject({ Id: expect.any(String), Name: expect.any(String), Live: true });
    expect(catalog.Containers[0]).toMatchObject({ Id: expect.any(String), Name: expect.any(String) });
  });

  it('the Hide 404 switch asks the series route for excludeStatus=404', async () => {
    const { fetchMock } = renderApp('/analytics/errors?range=day');
    await screen.findByText('Errors over time', { selector: 'h3' });
    fetchMock.mockClear();
    fireEvent.click(screen.getByRole('checkbox', { name: /Hide 404/ }));
    await waitFor(() => expect(analyticsCalls(fetchMock, 'series').some((path) => param(path, 'excludeStatus') === '404')).toBe(true));
  });
});

// ------------------------------------------------------------- the disk node selector (item 3)

describe('the disk chart node selector', () => {
  it('sums used and free over every node per bucket for All nodes, skipping missing readings', () => {
    expect(sumByBucket([[1, 2, null], [10, null, null], [100, 200, null]])).toEqual([111, 202, null]);
    const now = 1_800_000_000_000;
    const data = mockAnalyticsResponse('GET', '/v1.0/admin/analytics/gauges?range=day&metric=DiskTotalBytes,DiskFreeBytes&groupBy=node', { mode: 'Durable', now }).body;
    const nodes = diskByNode(data);
    expect(nodes.map((item) => item.node)).toEqual(['node-a', 'node-b', 'node-c']);
    const index = 10;
    const free = sumByBucket(nodes.map((item) => item.free));
    const used = sumByBucket(nodes.map((item) => item.used));
    expect(free[index]).toBe(nodes.reduce((sum, item) => sum + (item.free[index] ?? 0), 0));
    expect(used[index]).toBe(nodes.reduce((sum, item) => sum + (item.used[index] ?? 0), 0));
  });

  it('defaults to All nodes, and choosing a node writes the shared node parameter and narrows the request', async () => {
    const { fetchMock } = renderApp('/analytics/capacity?range=day', { mode: 'Durable' });
    const select = await screen.findByLabelText('Node', { selector: '#analytics-disk-node' });
    expect(select).toHaveValue('');
    await waitFor(() => expect(within(select).getAllByRole('option').map((option) => option.textContent)).toEqual(['All nodes', 'pepperx-a', 'pepperx-b', 'pepperx-c (not live)']));
    fetchMock.mockClear();
    fireEvent.change(select, { target: { value: 'node-b' } });
    await waitFor(() => expect(location()).toBe('/analytics/capacity?range=day&node=node-b'));
    expect(await screen.findByText('Disk used and free, pepperx-b')).toBeInTheDocument();
    await waitFor(() => expect(analyticsCalls(fetchMock, 'gauges').some((path) => param(path, 'metric') === 'DiskTotalBytes,DiskFreeBytes' && param(path, 'node') === 'node-b')).toBe(true));
    // One source of truth: the toolbar's Node filter shows the same node.
    expect(screen.getByLabelText('Node', { selector: '#analytics-node' })).toHaveValue('node-b');
  });

  it('follows the toolbar Node filter', async () => {
    renderApp('/analytics/capacity?node=node-a', { mode: 'Durable' });
    expect(await screen.findByText('Disk used and free, pepperx-a')).toBeInTheDocument();
    expect(screen.getByLabelText('Node', { selector: '#analytics-disk-node' })).toHaveValue('node-a');
  });
});

// ------------------------------------------------------ chart downloads and the share menu (item 4)

async function blobText(blob) {
  const buffer = await new Promise((resolve) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.readAsArrayBuffer(blob);
  });
  return new TextDecoder('utf-8', { ignoreBOM: true }).decode(buffer);
}

describe('CSV downloads', () => {
  it('quotes fields per RFC 4180 and starts with a UTF-8 byte order mark', async () => {
    expect(toCsv(['a', 'b'], [['x,y', 'say "hi"'], ['line\nbreak', 3.5], [null, 0]])).toBe('a,b\r\n"x,y","say ""hi"""\r\n"line\nbreak",3.5\r\n,0\r\n');
    const text = await blobText(csvBlob('é,ü\r\n'));
    expect(text.charCodeAt(0)).toBe(0xfeff);
    expect(text.slice(1)).toBe('é,ü\r\n');
  });

  it('uses raw values, ISO 8601 UTC times, and units in the headers', () => {
    const csv = tableCsv(
      {
        columns: [
          { key: 'time', label: 'Bucket', value: (row) => new Date(row.time).toISOString(), render: () => 'Dec 6, 10:00' },
          { key: 'bytes', label: 'Used', unit: 'bytes', value: (row) => row.bytes, render: () => '1.5 GiB' },
          { key: 'Key', label: 'Key', render: () => 'ignored' },
        ],
        rows: [{ time: 0, bytes: 1_610_612_736, Key: null, KeyBase64: 'AAE=' }, { time: 60_000, bytes: null, Key: 'a "b"' }],
      },
      (unit) => unit,
    );
    expect(csv).toBe('Bucket,Used (bytes),Key\r\n1970-01-01T00:00:00.000Z,1610612736,base64:AAE=\r\n1970-01-01T00:01:00.000Z,,"a ""b"""\r\n');
  });

  it('downloads the filtered rows of a chart, named pepperx-<view>-<chart>-<range>-<time>.csv', async () => {
    const created = [];
    const names = [];
    // jsdom has no object URLs; the browser path is covered by the Playwright download step.
    URL.createObjectURL = (blob) => {
      created.push(blob);
      return 'blob:test';
    };
    URL.revokeObjectURL = () => {};
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function record() {
      names.push(this.download);
    });
    renderApp('/analytics/protocols?range=hour&protocol=Rest');
    await waitFor(() => expect(legendOf(frameOf('Requests by protocol'))).toEqual(['REST']));
    fireEvent.click(within(frameOf('Requests by protocol')).getByRole('button', { name: 'Share or download' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Download CSV' }));
    expect(names[0]).toMatch(/^pepperx-protocols-requests-by-protocol-hour-\d{8}-\d{6}\.csv$/);
    const text = await blobText(created[0]);
    expect(text.charCodeAt(0)).toBe(0xfeff);
    const lines = text.slice(1).trim().split('\r\n');
    expect(lines[0]).toBe('Bucket,REST');
    expect(lines).toHaveLength(61);
    expect(lines[1]).toMatch(/^\d{4}-\d\d-\d\dT\d\d:\d\d:00\.000Z,\d+$/);
    click.mockRestore();
    // The export revokes its object URL on the next tick; let that run before removing the stub.
    await new Promise((resolve) => setTimeout(resolve, 10));
    delete URL.createObjectURL;
    delete URL.revokeObjectURL;
  });

  it('builds safe file names', () => {
    expect(exportFileName({ view: 'capacity', chart: 'Disk used and free, Ünïcode/../x', range: 'week', extension: 'png', now: new Date(2026, 11, 6, 9, 5, 7) }))
      .toBe('pepperx-capacity-disk-used-and-free-unicode-x-week-20261206-090507.png');
    expect(exportFileName({ view: 'latency', chart: '延迟分布', range: null, extension: 'csv', now: new Date(2026, 0, 2, 3, 4, 5) }))
      .toBe('pepperx-latency-chart-custom-20260102-030405.csv');
  });
});

describe('the share menu', () => {
  it('opens a menu by keyboard, moves with the arrow keys, and Escape returns focus to the button', async () => {
    const onCsv = vi.fn();
    render(<ShareMenu items={[{ key: 'csv', label: 'Download CSV', onSelect: onCsv }, { key: 'png', label: 'Download PNG', onSelect: vi.fn() }, null]} />);
    const button = screen.getByRole('button', { name: 'Share or download' });
    expect(button).toHaveAttribute('aria-haspopup', 'menu');
    expect(button).toHaveAttribute('aria-expanded', 'false');
    button.focus();
    fireEvent.keyDown(button, { key: 'ArrowDown' });
    const menu = await screen.findByRole('menu');
    expect(button).toHaveAttribute('aria-expanded', 'true');
    const items = within(menu).getAllByRole('menuitem');
    expect(items.map((item) => item.textContent)).toEqual(['Download CSV', 'Download PNG']);
    await waitFor(() => expect(items[0]).toHaveFocus());
    fireEvent.keyDown(items[0], { key: 'ArrowDown' });
    expect(items[1]).toHaveFocus();
    fireEvent.keyDown(items[1], { key: 'ArrowDown' });
    expect(items[0]).toHaveFocus();
    fireEvent.keyDown(items[0], { key: 'End' });
    expect(items[1]).toHaveFocus();
    fireEvent.keyDown(items[1], { key: 'Escape' });
    expect(screen.queryByRole('menu')).toBeNull();
    expect(button).toHaveFocus();
    fireEvent.click(button);
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Download CSV' }));
    expect(onCsv).toHaveBeenCalledTimes(1);
    expect(button).toHaveFocus();
  });

  it('closes on a click outside', async () => {
    render(
      <div>
        <ShareMenu items={[{ key: 'csv', label: 'Download CSV', onSelect: vi.fn() }]} />
        <p>outside</p>
      </div>,
    );
    fireEvent.click(screen.getByRole('button', { name: 'Share or download' }));
    expect(await screen.findByRole('menu')).toBeInTheDocument();
    fireEvent.mouseDown(screen.getByText('outside'));
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('omits PNG for a frame without a chart and offers both for a chart frame', async () => {
    const table = { columns: [{ key: 'a', label: 'A' }], rows: [{ id: 1, a: 1 }] };
    render(
      <>
        <ChartFrame title="Only a table" table={table}>
          <p>table</p>
        </ChartFrame>
        <ChartFrame title="A chart" table={table}>
          <MultiLineChart times={[0, 60_000]} series={[{ key: 'a', label: 'A', color: 'red', values: [1, 2] }]} formatValue={String} ariaLabel="A chart" />
        </ChartFrame>
      </>,
    );
    const [tableOnly, chart] = screen.getAllByRole('button', { name: 'Share or download' });
    fireEvent.click(tableOnly);
    expect(within(await screen.findByRole('menu')).getAllByRole('menuitem').map((item) => item.textContent)).toEqual(['Download CSV']);
    fireEvent.keyDown(screen.getByRole('menuitem'), { key: 'Escape' });
    fireEvent.click(chart);
    expect(within(await screen.findByRole('menu')).getAllByRole('menuitem').map((item) => item.textContent)).toEqual(['Download CSV', 'Download PNG']);
  });
});

describe('PNG downloads', () => {
  it('draws the caption and every chart SVG on a canvas at 2x or more and returns a non-empty PNG blob', async () => {
    const calls = [];
    const state = {};
    const context = new Proxy(state, {
      get: (target, name) => (name in target
        ? target[name]
        : (...args) => {
          calls.push([name, ...args]);
          return { width: String(args[0] ?? '').length * 7 };
        }),
      set: (target, name, value) => {
        target[name] = value;
        return true;
      },
    });
    const canvases = [];
    const createCanvas = () => {
      const canvas = {
        width: 0,
        height: 0,
        getContext: () => context,
        toBlob: (done, type) => done(new Blob([new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3])], { type })),
      };
      canvases.push(canvas);
      return canvas;
    };
    const blob = await renderPng(
      { svgs: [{ markup: '<svg xmlns="http://www.w3.org/2000/svg"/>', width: 600, height: 200, x: 0, y: 0 }], width: 600, height: 200 },
      { title: 'Requests by protocol', subtitle: 'Last day; Protocol: REST', legend: [{ label: 'REST', color: '#1d6fa5' }], background: '#ffffff', text: '#111', muted: '#555', scale: 1 },
      { createCanvas, loadImage: async () => ({ image: true }) },
    );
    expect(blob.type).toBe('image/png');
    expect(blob.size).toBeGreaterThan(8);
    const drawn = canvases[canvases.length - 1];
    expect(drawn.width).toBe(640 * 2);
    expect(calls.some(([name, text]) => name === 'fillText' && text === 'Requests by protocol')).toBe(true);
    expect(calls.some(([name, text]) => name === 'fillText' && text === 'Last day; Protocol: REST')).toBe(true);
    expect(calls.some(([name]) => name === 'drawImage')).toBe(true);
    expect(calls.find(([name]) => name === 'scale')).toEqual(['scale', 2, 2]);
  });
});
