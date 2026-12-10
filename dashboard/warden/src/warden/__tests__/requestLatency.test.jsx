/**
 * Request latency versus connection lifetime. A RESP or MCP over TCP connection (`SESSION`) and an accepted WebSocket
 * upgrade (101) are recorded once, when they close, with how long they were open as `durationMs`. The server leaves
 * them out of the summary's averages and reports them as `connectionCount`; the activity chart weights its average
 * the same way, and the inspector shows their duration as "Connection open".
 */

import React from 'react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import ActivityChart from '../../components/ActivityChart.jsx';
import { isConnectionEntry } from '../format.js';
import { RequestInspector } from '../views/RequestHistoryView.jsx';

afterEach(() => cleanup());

const HOUR = 3_600_000;
const FROM = Date.UTC(2026, 11, 1, 0, 0, 0);

function entry(overrides) {
  return {
    id: 'req_test',
    protocol: 'Rest',
    method: 'GET',
    path: '/v1.0/containers',
    statusCode: 200,
    durationMs: 8.4,
    createdUtc: '2026-12-01T00:00:00Z',
    completedUtc: '2026-12-01T00:00:00Z',
    requestHeaders: {},
    responseHeaders: {},
    ...overrides,
  };
}

function renderChart(summary) {
  i18n.changeLanguage('en');
  return render(
    <MemoryRouter>
      <ActivityChart summary={summary} title="Activity" showRangeControl={false} window={{ fromMs: FROM, toMs: FROM + 2 * HOUR - 1, stepMs: HOUR }} />
    </MemoryRouter>,
  );
}

function averageStat() {
  const label = screen.getByText(i18n.t('chart.avgDuration'));
  return label.parentElement.querySelector('.activity-stat-value').textContent;
}

describe('connection entries', () => {
  it('are SESSION entries and accepted WebSocket upgrades, not refused upgrades', () => {
    expect(isConnectionEntry({ method: 'SESSION', statusCode: 200 })).toBe(true);
    expect(isConnectionEntry({ method: 'SESSION', statusCode: 504 })).toBe(true);
    expect(isConnectionEntry({ method: 'GET', statusCode: 101 })).toBe(true);
    expect(isConnectionEntry({ method: 'GET', statusCode: 401 })).toBe(false);
    expect(isConnectionEntry({ method: 'POST', statusCode: 200 })).toBe(false);
    expect(isConnectionEntry(null)).toBe(false);
  });

  it("weights the chart's average by requests only, leaving connections out", () => {
    renderChart({
      buckets: [
        // Two entries, one of them a connection: the 10 ms average is over one request.
        { bucketStartUtc: new Date(FROM).toISOString(), successCount: 2, failureCount: 0, connectionCount: 1, averageDurationMs: 10 },
        { bucketStartUtc: new Date(FROM + HOUR).toISOString(), successCount: 1, failureCount: 0, connectionCount: 0, averageDurationMs: 40 },
      ],
    });
    // (10 x 1 + 40 x 1) / 2 = 25. Weighting by every entry would give (10 x 2 + 40) / 3 = 20.
    expect(averageStat()).toBe('25 ms');
    expect(screen.getByText('Avg latency')).toBeInTheDocument();
  });

  it('shows no latency for a window of connections only', () => {
    renderChart({
      buckets: [{ bucketStartUtc: new Date(FROM).toISOString(), successCount: 3, failureCount: 0, connectionCount: 3, averageDurationMs: 0 }],
    });
    expect(averageStat()).toBe('0 ms');
  });

  it('keeps the old weighting for summaries without connectionCount', () => {
    renderChart({
      buckets: [
        { bucketStartUtc: new Date(FROM).toISOString(), successCount: 2, failureCount: 0, averageDurationMs: 10 },
        { bucketStartUtc: new Date(FROM + HOUR).toISOString(), successCount: 1, failureCount: 0, averageDurationMs: 40 },
      ],
    });
    expect(averageStat()).toBe('20 ms');
  });

  it('shows a connection entry as "Connection open" with its lifetime, and a request as its latency', () => {
    i18n.changeLanguage('en');
    const onClose = vi.fn();
    const { unmount } = render(<RequestInspector entry={entry({ protocol: 'Resp', method: 'SESSION', path: '/resp', durationMs: 830_000, sessionCommands: 12, sessionDenials: 0 })} onClose={onClose} />);
    const dialog = screen.getByRole('dialog');
    const open = within(dialog).getByText('Connection open');
    expect(open.nextElementSibling).toHaveTextContent('13m 50s');
    expect(within(dialog).queryByText('Duration')).not.toBeInTheDocument();
    unmount();

    render(<RequestInspector entry={entry({ durationMs: 8.4 })} onClose={onClose} />);
    const second = screen.getByRole('dialog');
    expect(within(second).getByText('Duration').nextElementSibling).toHaveTextContent('8.4 ms');
    expect(within(second).queryByText('Connection open')).not.toBeInTheDocument();
  });
});
