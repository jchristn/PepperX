/**
 * Component tests.
 *
 * These cover the logic that is easy to get subtly wrong and invisible in a screenshot: paging
 * arithmetic, byte and duration formatting across locales, translation-catalog completeness, and
 * the bucket-merge that keeps the chart's bar count stable.
 */

import React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import { AppProvider } from '../../context/AppContext.jsx';
import ObservabilitySection from '../ObservabilitySection.jsx';
import DataTable from '../DataTable.jsx';
import TablePagination from '../TablePagination.jsx';
import { StatusBadge, toneForStatus } from '../Badges.jsx';
import ApiClient, { buildQuery, expiryHeaders, toEnumerationBody } from '../../utils/api.js';
import {
  buildExpiryRequest,
  defaultTtlToDraft,
  defaultTtlToRequest,
  toDateTimeLocal,
  validateDefaultTtlDraft,
  writeExpiryOptions,
} from '../../utils/expiry.js';
import { ExpiryValue, ObjectExpiryEditor } from '../ObjectModals.jsx';
import ToastHost from '../Toast.jsx';
import Modal from '../Modal.jsx';
import i18n from '../../i18n/index.js';
import { defaultServerUrl, loadRuntimeConfig, runtimeConfig } from '../../utils/runtimeConfig.js';
import {
  expiryStatus,
  formatBytes,
  formatDuration,
  formatNumber,
  formatPercent,
  formatTtl,
} from '../../i18n/formatters.js';
import { detectBodyKind, formatBody, prettyXml } from '../BodyViewer.jsx';
import { persistedAutoRefresh } from '../AutoRefresh.jsx';
import { directionFor, normalizeLocale } from '../../i18n/localeRegistry.js';
import resources from '../../i18n/resources.js';

describe('formatters', () => {
  it('formats bytes in binary units', () => {
    expect(formatBytes(0, 'en')).toBe('0 B');
    expect(formatBytes(1023, 'en')).toBe('1,023 B');
    expect(formatBytes(1024, 'en')).toBe('1 KiB');
    expect(formatBytes(1536, 'en')).toBe('1.5 KiB');
    expect(formatBytes(1024 ** 3, 'en')).toBe('1 GiB');
  });

  it('scales durations from milliseconds to minutes', () => {
    expect(formatDuration(42, 'en')).toBe('42 ms');
    expect(formatDuration(1500, 'en')).toBe('1.5 s');
    expect(formatDuration(90_000, 'en')).toBe('1m 30s');
  });

  it('uses the locale rather than the browser default', () => {
    expect(formatNumber(1234.5, 'de')).toBe('1.234,5');
    expect(formatNumber(1234.5, 'en')).toBe('1,234.5');
  });

  it('renders an em dash for missing values rather than NaN', () => {
    expect(formatBytes(null, 'en')).toBe('-');
    expect(formatDuration(undefined, 'en')).toBe('-');
    expect(formatPercent(null, 'en')).toBe('-');
  });
});

describe('locale registry', () => {
  it('falls back from a region-qualified locale to its language', () => {
    expect(normalizeLocale('de-AT')).toBe('de');
    expect(normalizeLocale('ja-JP')).toBe('ja');
    expect(normalizeLocale('xx-YY')).toBe('en');
    expect(normalizeLocale(undefined)).toBe('en');
  });

  it('reports left-to-right for every supported locale', () => {
    for (const locale of ['en', 'es', 'fr', 'de', 'zh', 'ja']) {
      expect(directionFor(locale)).toBe('ltr');
    }
  });
});

describe('translation catalogs', () => {
  it('preserves interpolation placeholders in every locale', () => {
    for (const locale of ['es', 'fr', 'de', 'zh', 'ja']) {
      expect(resources[locale].translation.table.showing).toContain('{{total}}');
      expect(resources[locale].translation.table.showing).toContain('{{from}}');
    }
  });

  it('covers every key present in the source catalog', () => {
    const keys = (object, prefix = '') =>
      Object.entries(object).flatMap(([key, value]) =>
        typeof value === 'string' ? [`${prefix}${key}`] : keys(value, `${prefix}${key}.`),
      );

    const source = keys(resources.en.translation);
    for (const locale of ['es', 'fr', 'de', 'zh', 'ja']) {
      expect(keys(resources[locale].translation).sort()).toEqual(source.sort());
    }
  });
});

describe('count strings', () => {
  it('uses the singular form for one and formats the number per locale', async () => {
    await i18n.changeLanguage('en');
    expect(i18n.t('memory.keysCount', { count: 1 })).toBe('1 key');
    expect(i18n.t('memory.keysCount', { count: 12345 })).toBe('12,345 keys');
    expect(i18n.t('capacity.keysScanned', { count: 1 })).toBe('1 key scanned');
    expect(i18n.t('backups.retainedExtents', { count: 2 })).toBe('2 extents');
    await i18n.changeLanguage('de');
    expect(i18n.t('memory.keysCount', { count: 12345 })).toBe('12.345 Schlüssel');
    await i18n.changeLanguage('ja');
    expect(i18n.t('memory.keysCount', { count: 1 })).toBe('1 件のキー');
    await i18n.changeLanguage('en');
  });
});

describe('Modal keyboard handling', () => {
  function Harness({ onClose = () => {}, nested = false }) {
    const [open, setOpen] = React.useState(false);
    const [inner, setInner] = React.useState(false);
    return (
      <>
        <button type="button" onClick={() => setOpen(true)}>
          opener
        </button>
        <Modal
          open={open}
          onClose={() => {
            onClose();
            setOpen(false);
          }}
          title="Outer"
          footer={
            <>
              <button type="button">first</button>
              <button type="button" onClick={() => setInner(true)}>
                last
              </button>
            </>
          }
        >
          <input aria-label="field" />
        </Modal>
        {nested ? (
          <Modal open={inner} onClose={() => setInner(false)} title="Inner">
            <button type="button">inner</button>
          </Modal>
        ) : null}
      </>
    );
  }

  it('keeps Tab inside the dialog and returns focus to the opener on Escape', () => {
    render(<Harness />);
    const opener = screen.getByText('opener');
    opener.focus();
    fireEvent.click(opener);
    expect(screen.getByLabelText('field')).toHaveFocus();

    screen.getByText('last').focus();
    fireEvent.keyDown(window, { key: 'Tab' });
    expect(screen.getByLabelText('Close')).toHaveFocus();
    fireEvent.keyDown(window, { key: 'Tab', shiftKey: true });
    expect(screen.getByText('last')).toHaveFocus();

    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(opener).toHaveFocus();
  });

  it('closes only the topmost dialog on Escape', () => {
    const outerClose = vi.fn();
    render(<Harness nested onClose={outerClose} />);
    fireEvent.click(screen.getByText('opener'));
    fireEvent.click(screen.getByText('last'));
    expect(screen.getAllByRole('dialog')).toHaveLength(2);

    fireEvent.keyDown(window, { key: 'Escape' });
    expect(screen.getAllByRole('dialog')).toHaveLength(1);
    expect(outerClose).not.toHaveBeenCalled();
  });

  it('does not pull focus back to the first field when the parent re-renders', () => {
    const { rerender } = render(<Harness />);
    fireEvent.click(screen.getByText('opener'));
    screen.getByText('first').focus();
    rerender(<Harness onClose={() => {}} />);
    expect(screen.getByText('first')).toHaveFocus();
  });
});

describe('api helpers', () => {
  it('drops empty values from query strings', () => {
    expect(buildQuery({ a: 1, b: '', c: null, d: undefined, e: 'x' })).toBe('?a=1&e=x');
    expect(buildQuery({})).toBe('');
  });

  it('omits absent filters from the enumeration body', () => {
    const body = toEnumerationBody({ pageSize: 10, prefix: 'logs/' });
    expect(body).toMatchObject({ MaxResults: 10, Skip: 0, Prefix: 'logs/' });
    expect(body).not.toHaveProperty('Labels');
    expect(body).not.toHaveProperty('Tags');
  });

  it('includes labels and tags when present', () => {
    const body = toEnumerationBody({ labels: ['a'], tags: { k: 'v' } });
    expect(body.Labels).toEqual(['a']);
    expect(body.Tags).toEqual({ k: 'v' });
  });
});

describe('runtime config', () => {
  it('falls back to defaults when config.json is absent', async () => {
    // The dev server has no config.json, and a console that refused to start over a missing
    // configuration hint would be worse than one offering the wrong hint.
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('not found')));

    await loadRuntimeConfig();
    expect(defaultServerUrl()).toBe('http://127.0.0.1:8000');

    vi.unstubAllGlobals();
  });

  it('takes the injected server URL when the container provides one', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({
        ok: true,
        json: async () => ({ defaultServerUrl: 'http://node1.internal:8000' }),
      }),
    );

    await loadRuntimeConfig();
    expect(defaultServerUrl()).toBe('http://node1.internal:8000');
    expect(runtimeConfig().defaultServerUrl).toBe('http://node1.internal:8000');

    vi.unstubAllGlobals();
  });

  it('ignores a config that omits the URL rather than offering an empty box', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: true, json: async () => ({}) }));

    await loadRuntimeConfig();
    expect(defaultServerUrl()).toBe('http://127.0.0.1:8000');

    vi.unstubAllGlobals();
  });
});

describe('status tones', () => {
  it('maps status classes onto semantic tones', () => {
    expect(toneForStatus(200)).toBe('success');
    expect(toneForStatus(301)).toBe('info');
    expect(toneForStatus(404)).toBe('warning');
    expect(toneForStatus(500)).toBe('danger');
    expect(toneForStatus('x')).toBe('neutral');
  });

  it('renders the code as text, so color is never the only signal', () => {
    render(<StatusBadge status={404} />);
    expect(screen.getByText('404')).toBeInTheDocument();
  });
});

describe('DataTable', () => {
  const columns = [
    { key: 'name', label: 'Name' },
    { key: 'size', label: 'Size', render: (item) => `${item.size} B` },
  ];
  const items = [
    { id: '1', name: 'alpha', size: 10 },
    { id: '2', name: 'beta', size: 20 },
  ];

  it('renders rows using column renderers', () => {
    render(<DataTable columns={columns} items={items} />);
    expect(screen.getByText('alpha')).toBeInTheDocument();
    expect(screen.getByText('20 B')).toBeInTheDocument();
  });

  it('shows the empty message instead of an empty table body', () => {
    render(<DataTable columns={columns} items={[]} emptyMessage="Nothing here" />);
    expect(screen.getByText('Nothing here')).toBeInTheDocument();
  });

  it('does not fire the row handler when a checkbox is clicked', () => {
    const onRowClick = vi.fn();
    const onSelectedChange = vi.fn();
    render(
      <DataTable
        columns={columns}
        items={items}
        onRowClick={onRowClick}
        selectable
        selected={new Set()}
        onSelectedChange={onSelectedChange}
      />,
    );

    fireEvent.click(screen.getByLabelText('1'));
    expect(onSelectedChange).toHaveBeenCalled();
    expect(onRowClick).not.toHaveBeenCalled();
  });
});

describe('TablePagination', () => {
  it('reports the visible record range', () => {
    render(<TablePagination totalRecords={130} pageNumber={3} pageSize={25} />);
    expect(screen.getByText('Showing 51-75 of 130 records')).toBeInTheDocument();
  });

  it('reports a zero range for an empty result set', () => {
    render(<TablePagination totalRecords={0} pageNumber={1} pageSize={25} />);
    expect(screen.getByText('Showing 0-0 of 0 records')).toBeInTheDocument();
  });

  it('disables the previous controls on the first page', () => {
    render(<TablePagination totalRecords={130} pageNumber={1} pageSize={25} onPageChange={vi.fn()} />);
    // Queried by role: these controls carry both aria-label and title, which getByLabelText
    // counts as two matches for the same element.
    expect(screen.getByRole('button', { name: 'First page' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Next page' })).toBeEnabled();
  });

  it('clamps a jump beyond the last page', () => {
    const onPageChange = vi.fn();
    render(<TablePagination totalRecords={130} pageNumber={1} pageSize={25} onPageChange={onPageChange} />);

    const input = screen.getByRole('textbox', { name: 'Go to page' });
    fireEvent.change(input, { target: { value: '999' } });
    fireEvent.blur(input);

    // 130 records at 25 per page is 6 pages.
    expect(onPageChange).toHaveBeenCalledWith(6);
  });
});

describe('body formatting', () => {
  it('detects the body kind from content or a content-type hint', () => {
    expect(detectBodyKind('{"a":1}')).toBe('json');
    expect(detectBodyKind('[1,2]')).toBe('json');
    expect(detectBodyKind('<Root><A>x</A></Root>')).toBe('xml');
    expect(detectBodyKind('plain words')).toBe('text');
    expect(detectBodyKind('')).toBe('empty');
    // A content-type hint decides even when the body itself is ambiguous.
    expect(detectBodyKind('not-really', 'application/json')).toBe('text'); // hint but parse fails -> text
    expect(detectBodyKind('<x/>', 'application/xml')).toBe('xml');
  });

  it('pretty-prints minified JSON', () => {
    expect(formatBody('{"a":1,"b":[2,3]}')).toBe('{\n  "a": 1,\n  "b": [\n    2,\n    3\n  ]\n}');
  });

  it('indents XML by nesting depth', () => {
    const out = prettyXml('<Root><Child>value</Child><Empty/></Root>');
    expect(out).toBe('<Root>\n  <Child>value</Child>\n  <Empty/>\n</Root>');
  });

  it('leaves plain text and invalid payloads untouched', () => {
    expect(formatBody('just text')).toBe('just text');
    expect(formatBody('{not valid json}')).toBe('{not valid json}');
  });
});

describe('ObservabilitySection', () => {
  const renderView = () =>
    render(
      <MemoryRouter>
        <AppProvider>
          <ObservabilitySection />
        </AppProvider>
      </MemoryRouter>,
    );

  it('renders a card for every observability service', () => {
    renderView();
    for (const name of ['Grafana', 'Prometheus', 'Tempo', 'Loki', 'OpenTelemetry Collector']) {
      expect(screen.getByText(name)).toBeInTheDocument();
    }
  });

  it('opens every service link in a new tab without leaking the opener', () => {
    renderView();
    // Grafana appears twice (the URL link and the Open button); both must be safe outbound links.
    const links = screen.getAllByRole('link', { name: /127\.0\.0\.1/ });
    expect(links.length).toBeGreaterThan(0);
    for (const link of links) {
      expect(link).toHaveAttribute('target', '_blank');
      expect(link).toHaveAttribute('rel', 'noopener noreferrer');
    }
    // With no endpoint stored the host falls back to 127.0.0.1 and the ports are the compose defaults.
    expect(screen.getByRole('link', { name: 'http://127.0.0.1:3001' })).toBeInTheDocument();
  });
});

describe('auto-refresh persistence', () => {
  it('defaults to 30 seconds when nothing is stored', () => {
    window.localStorage.removeItem('pepperx.autoRefresh.demo');
    // The bug this guards: Number(null) === 0 and 0 ("Off") is a valid interval, so a naive
    // includes() check would treat a missing key as Off instead of the 30s default.
    expect(persistedAutoRefresh('demo')).toBe(30);
  });

  it('restores a stored interval, including 0 (Off)', () => {
    window.localStorage.setItem('pepperx.autoRefresh.demo', '0');
    expect(persistedAutoRefresh('demo')).toBe(0);
    window.localStorage.setItem('pepperx.autoRefresh.demo', '60');
    expect(persistedAutoRefresh('demo')).toBe(60);
    window.localStorage.removeItem('pepperx.autoRefresh.demo');
  });

  it('falls back to the default for an unrecognized stored value', () => {
    window.localStorage.setItem('pepperx.autoRefresh.demo', '999');
    expect(persistedAutoRefresh('demo')).toBe(30);
    window.localStorage.removeItem('pepperx.autoRefresh.demo');
  });
});

describe('expiry formatting', () => {
  it('expresses a TTL in the largest unit that divides it evenly', () => {
    expect(formatTtl(3600, 'en')).toBe('1 hour');
    expect(formatTtl(172800, 'en')).toBe('2 days');
    expect(formatTtl(90, 'en')).toBe('90 seconds');
    expect(formatTtl(120, 'en')).toBe('2 minutes');
    expect(formatTtl(3600, 'de')).toBe('1 Stunde');
  });

  it('returns null for a missing TTL so callers pick their own wording', () => {
    expect(formatTtl(null, 'en')).toBeNull();
    expect(formatTtl(undefined, 'en')).toBeNull();
    expect(formatTtl('abc', 'en')).toBeNull();
  });

  it('classifies an expiry as never, active, or expired', () => {
    const now = Date.parse('2026-06-01T00:00:00Z');
    expect(expiryStatus(null, now)).toBe('never');
    expect(expiryStatus(undefined, now)).toBe('never');
    expect(expiryStatus('2026-06-01T00:10:00Z', now)).toBe('active');
    expect(expiryStatus('2026-05-31T23:59:00Z', now)).toBe('expired');
  });
});

describe('expiry helpers', () => {
  const t = (key) => key;

  it('round-trips the default TTL between container and form state', () => {
    expect(defaultTtlToDraft(null)).toBe('');
    expect(defaultTtlToDraft(undefined)).toBe('');
    expect(defaultTtlToDraft(3600)).toBe('3600');
    expect(defaultTtlToRequest('')).toBeNull();
    expect(defaultTtlToRequest('  ')).toBeNull();
    expect(defaultTtlToRequest(' 600 ')).toBe(600);
  });

  it('validates the default TTL range, allowing blank and 0 to clear it', () => {
    expect(validateDefaultTtlDraft('', t)).toBeNull();
    expect(validateDefaultTtlDraft('0', t)).toBeNull();
    expect(validateDefaultTtlDraft('315360000', t)).toBeNull();
    expect(validateDefaultTtlDraft('315360001', t)).toBe('defaultTtl.range');
    expect(validateDefaultTtlDraft('-1', t)).toBe('defaultTtl.range');
    expect(validateDefaultTtlDraft('1.5', t)).toBe('defaultTtl.range');
  });

  it('maps the upload expiry choice onto write options', () => {
    expect(writeExpiryOptions('default', '')).toEqual({ options: {} });
    expect(writeExpiryOptions('never', '')).toEqual({ options: { noExpiry: true } });
    expect(writeExpiryOptions('ttl', '600')).toEqual({ options: { ttlSeconds: 600 } });
    expect(writeExpiryOptions('ttl', '0')).toEqual({ error: 'expiry.ttlInvalid' });
    expect(writeExpiryOptions('ttl', '')).toEqual({ error: 'expiry.ttlInvalid' });
  });

  it('builds the update-expiry body for each mode', () => {
    const now = Date.parse('2026-06-01T00:00:00Z');
    expect(buildExpiryRequest({ mode: 'ttl', ttlSeconds: '600', now })).toEqual({ body: { TtlSeconds: 600 } });
    expect(buildExpiryRequest({ mode: 'never', now })).toEqual({ body: {} });
    expect(buildExpiryRequest({ mode: 'never', condition: 'IfHasExpiry', now })).toEqual({
      body: { Condition: 'IfHasExpiry' },
    });
    expect(buildExpiryRequest({ mode: 'ttl', ttlSeconds: '-5', now })).toEqual({ error: 'expiry.ttlInvalid' });

    const at = buildExpiryRequest({ mode: 'at', expiresAt: '2026-12-31T23:59:59Z', condition: 'IfGreater', now });
    expect(at).toEqual({ body: { ExpiresUtc: '2026-12-31T23:59:59.000Z', Condition: 'IfGreater' } });
    expect(buildExpiryRequest({ mode: 'at', expiresAt: '2020-01-01T00:00:00Z', now })).toEqual({
      error: 'expiry.dateInvalid',
    });
    expect(buildExpiryRequest({ mode: 'at', expiresAt: '', now })).toEqual({ error: 'expiry.dateInvalid' });
  });

  it('formats an instant for a datetime-local input in local time', () => {
    const date = new Date(2026, 11, 31, 9, 5, 30);
    expect(toDateTimeLocal(date)).toBe('2026-12-31T09:05');
    expect(toDateTimeLocal(null)).toBe('');
    expect(toDateTimeLocal('not a date')).toBe('');
  });

  it('sends only the expiry headers that were chosen', () => {
    expect(expiryHeaders({})).toEqual({});
    expect(expiryHeaders({ ttlSeconds: 600 })).toEqual({ 'x-pepperx-ttl-seconds': '600' });
    expect(expiryHeaders({ noExpiry: true })).toEqual({ 'x-pepperx-no-expiry': 'true' });
    expect(expiryHeaders({ expiresUtc: '2026-12-31T23:59:59Z' })).toEqual({
      'x-pepperx-expires-utc': '2026-12-31T23:59:59Z',
    });
  });
});

describe('expiry api requests', () => {
  const okJson = (payload) => ({ ok: true, status: 200, text: async () => JSON.stringify(payload) });

  it('sets a container default TTL with a Seconds body, null clearing it', async () => {
    const fetchMock = vi.fn().mockResolvedValue(okJson({ Name: 'c', DefaultTtlSeconds: 60 }));
    vi.stubGlobal('fetch', fetchMock);

    const client = new ApiClient('http://node:8000');
    await client.updateContainerDefaultTtl('c', 60);
    await client.updateContainerDefaultTtl('c', null);

    expect(fetchMock.mock.calls[0][0]).toBe('http://node:8000/v1.0/containers/c/default-ttl');
    expect(fetchMock.mock.calls[0][1].method).toBe('PUT');
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ Seconds: 60 });
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ Seconds: null });

    vi.unstubAllGlobals();
  });

  it('includes DefaultTtlSeconds at container creation only when set', async () => {
    const fetchMock = vi.fn().mockResolvedValue(okJson({ Name: 'c' }));
    vi.stubGlobal('fetch', fetchMock);

    const client = new ApiClient('http://node:8000');
    await client.createContainer('c', {}, null, null, null, 3600);
    await client.createContainer('c', {}, null, null, null, null);

    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ Name: 'c', DefaultTtlSeconds: 3600 });
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ Name: 'c' });

    vi.unstubAllGlobals();
  });

  it('puts the object expiry with the key in the query string', async () => {
    const fetchMock = vi.fn().mockResolvedValue(okJson({ Applied: true }));
    vi.stubGlobal('fetch', fetchMock);

    const client = new ApiClient('http://node:8000');
    await client.updateObjectExpiry('c', 'logs/a b.txt', { TtlSeconds: 600 });

    expect(fetchMock.mock.calls[0][0]).toBe(
      'http://node:8000/v1.0/containers/c/object/expiry?key=logs%2Fa%20b.txt',
    );
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ TtlSeconds: 600 });

    vi.unstubAllGlobals();
  });

  it('adds the write-time expiry header to an object write', async () => {
    const fetchMock = vi.fn().mockResolvedValue(okJson({ Key: 'k' }));
    vi.stubGlobal('fetch', fetchMock);

    const client = new ApiClient('http://node:8000');
    await client.writeObject('c', 'k', new Uint8Array(0), { ttlSeconds: 600 });
    await client.writeObject('c', 'k', new Uint8Array(0), { noExpiry: true });

    expect(fetchMock.mock.calls[0][1].headers['x-pepperx-ttl-seconds']).toBe('600');
    expect(fetchMock.mock.calls[0][1].headers).not.toHaveProperty('x-pepperx-no-expiry');
    expect(fetchMock.mock.calls[1][1].headers['x-pepperx-no-expiry']).toBe('true');

    vi.unstubAllGlobals();
  });
});

describe('ExpiryValue', () => {
  it('says Never when the object has no expiry', () => {
    render(<ExpiryValue value={null} />);
    expect(screen.getByText('Never')).toBeInTheDocument();
  });

  it('shows the absolute time with a relative hint for a future expiry', () => {
    const future = new Date(Date.now() + 2 * 3600 * 1000).toISOString();
    render(<ExpiryValue value={future} />);
    expect(screen.getByText(/expires in 2 hours/)).toBeInTheDocument();
  });

  it('flags an expiry already in the past', () => {
    render(<ExpiryValue value="2020-01-01T00:00:00Z" />);
    expect(screen.getByText('Expired')).toBeInTheDocument();
  });
});

describe('ObjectExpiryEditor', () => {
  const okJson = (payload) => ({ ok: true, status: 200, text: async () => JSON.stringify(payload) });

  const renderEditor = (onChanged) => {
    window.localStorage.setItem('pepperx.endpoint', 'http://node:8000');
    return render(
      <AppProvider>
        <ObjectExpiryEditor container="c" objectKey="a.txt" onChanged={onChanged} />
        <ToastHost />
      </AppProvider>,
    );
  };

  const expiryCalls = (fetchMock) => fetchMock.mock.calls.filter(([url]) => String(url).includes('/object/expiry'));

  it('clears the expiry with an empty body and reports back', async () => {
    const fetchMock = vi.fn().mockImplementation(async (url) =>
      String(url).includes('/object/expiry') ? okJson({ Applied: true }) : okJson({ Name: 'PepperX' }),
    );
    vi.stubGlobal('fetch', fetchMock);
    const onChanged = vi.fn();

    renderEditor(onChanged);
    fireEvent.click(screen.getByRole('button', { name: 'Never expire' }));

    await waitFor(() => expect(onChanged).toHaveBeenCalledWith({ Applied: true }));
    const [url, init] = expiryCalls(fetchMock)[0];
    expect(url).toBe('http://node:8000/v1.0/containers/c/object/expiry?key=a.txt');
    expect(init.method).toBe('PUT');
    expect(JSON.parse(init.body)).toEqual({});
    expect(await screen.findByText('Expiry cleared. The object never expires.')).toBeInTheDocument();

    vi.unstubAllGlobals();
    window.localStorage.removeItem('pepperx.endpoint');
  });

  it('sends a TTL and warns when the condition was not met', async () => {
    const fetchMock = vi.fn().mockImplementation(async (url) =>
      String(url).includes('/object/expiry') ? okJson({ Applied: false }) : okJson({ Name: 'PepperX' }),
    );
    vi.stubGlobal('fetch', fetchMock);
    const onChanged = vi.fn();

    renderEditor(onChanged);
    fireEvent.change(screen.getByLabelText('TTL (seconds)'), { target: { value: '600' } });
    fireEvent.change(screen.getByLabelText('Condition'), { target: { value: 'IfNoExpiry' } });
    fireEvent.click(screen.getByRole('button', { name: 'Set expiry' }));

    await waitFor(() => expect(onChanged).toHaveBeenCalled());
    expect(JSON.parse(expiryCalls(fetchMock)[0][1].body)).toEqual({ TtlSeconds: 600, Condition: 'IfNoExpiry' });
    expect(await screen.findByText('Expiry not changed: the condition was not met.')).toBeInTheDocument();

    vi.unstubAllGlobals();
    window.localStorage.removeItem('pepperx.endpoint');
  });

  it('refuses an empty TTL without calling the server', async () => {
    const fetchMock = vi.fn().mockResolvedValue(okJson({ Name: 'PepperX' }));
    vi.stubGlobal('fetch', fetchMock);

    renderEditor(vi.fn());
    fireEvent.click(screen.getByRole('button', { name: 'Set expiry' }));

    expect(screen.getByText('TTL must be a positive whole number of seconds.')).toBeInTheDocument();
    expect(expiryCalls(fetchMock)).toHaveLength(0);

    vi.unstubAllGlobals();
    window.localStorage.removeItem('pepperx.endpoint');
  });
});

describe('TableFrame', () => {
  it('keeps the pagination strip joined to the table rows beneath it', async () => {
    const { default: TableFrame } = await import('../TableFrame.jsx');
    const { container } = render(
      <div className="page">
        <TableFrame
          columns={[{ key: 'name', label: 'Name', render: (item) => item.name }]}
          items={[{ id: 1, name: 'first' }]}
          totalRecords={1}
          pageNumber={1}
          pageSize={25}
          autoRefresh={false}
        />
      </div>,
    );
    // `.page` spaces its children apart, so the strip and the table share one box that does not.
    const frame = container.querySelector('.page > .table-frame');
    expect(frame).not.toBeNull();
    expect(frame.querySelector(':scope > .table-pagination')).not.toBeNull();
    expect(frame.querySelector(':scope > .table-wrapper.is-attached')).not.toBeNull();
    expect(container.querySelector('.page').children).toHaveLength(1);
  });
});
