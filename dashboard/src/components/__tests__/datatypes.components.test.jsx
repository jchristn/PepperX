/**
 * v0.2.0 (M16) component tests: the Memory-mode banner, gauges, value viewers, the envelope editor,
 * the command console, the Query view's degrade path, Backups, Storage settings, the restart
 * confirmation, Connect, and the Grafana links. Every server call goes through a routed fetch mock.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import { AppProvider } from '../../context/AppContext.jsx';
import ToastHost from '../Toast.jsx';
import ModeBanner from '../ModeBanner.jsx';
import { MemoryGauge, TypeCountGrid } from '../DataTypePanels.jsx';
import ReplyView from '../values/ReplyView.jsx';
import JsonTree from '../values/JsonTree.jsx';
import CommandConsole from '../values/CommandConsole.jsx';
import ValueViewer from '../values/ValueViewer.jsx';
import EnvelopeEditor from '../values/EnvelopeEditor.jsx';
import { HashViewer, SortedSetViewer, StreamViewer } from '../values/CollectionViewers.jsx';
import StorageSettings from '../StorageSettings.jsx';
import RestartModal from '../RestartModal.jsx';
import QueryView from '../../views/QueryView.jsx';
import BackupsView from '../../views/BackupsView.jsx';
import ClientsView from '../../views/ClientsView.jsx';
import ObservabilitySection from '../ObservabilitySection.jsx';
import { CacheMemoryNote } from '../../views/ContainersView.jsx';
import { ENVELOPE_CONTENT_TYPE } from '../../utils/api.js';
import { textToBase64 } from '../../utils/valueTypes.js';

const ENDPOINT = 'http://node:8000';

function response({ status = 200, json, text, headers = {} }) {
  const lower = Object.fromEntries(Object.entries(headers).map(([name, value]) => [name.toLowerCase(), value]));
  const body = json !== undefined ? JSON.stringify(json) : text ?? '';
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: (name) => lower[name.toLowerCase()] ?? null },
    text: async () => body,
    arrayBuffer: async () => new TextEncoder().encode(body).buffer,
  };
}

/**
 * A fetch mock routed by `METHOD path-regex`. The node root answers with the given mode; anything
 * unrouted answers an empty object, so incidental loads (stats, health) never fail a test.
 */
function routedFetch(mode, routes = []) {
  return vi.fn(async (url, init = {}) => {
    const method = init.method || 'GET';
    const path = String(url).replace(ENDPOINT, '');
    for (const [pattern, handler] of routes) {
      const [routeMethod, routePath] = pattern.split(' ');
      if (routeMethod === method && new RegExp(routePath).test(path)) {
        return handler({ path, init, body: typeof init.body === 'string' ? JSON.parse(init.body) : init.body });
      }
    }
    if (path === '/' || path === '') return response({ json: { Name: 'PepperX', Version: '0.3.0', Mode: mode } });
    if (path.startsWith('/v1.0/containers/enumerate')) return response({ json: { Objects: [{ Id: 'c1', Name: 'demo' }], TotalRecords: 1 } });
    return response({ json: {} });
  });
}

function renderWithApp(ui, { mode = 'Durable', routes = [], path = '/' } = {}) {
  const fetchMock = routedFetch(mode, routes);
  vi.stubGlobal('fetch', fetchMock);
  const utils = render(
    <MemoryRouter initialEntries={[path]}>
      <AppProvider>
        {ui}
        <ToastHost />
      </AppProvider>
    </MemoryRouter>,
  );
  return { ...utils, fetchMock };
}

const calls = (fetchMock, method, fragment) =>
  fetchMock.mock.calls.filter(([url, init = {}]) => (init.method || 'GET') === method && String(url).includes(fragment));

beforeEach(() => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('ModeBanner', () => {
  it('shows a persistent banner in Memory mode with no way to dismiss it', async () => {
    renderWithApp(<ModeBanner />, { mode: 'Memory' });
    const banner = await screen.findByRole('status');
    expect(banner).toHaveTextContent('Memory mode:');
    expect(banner).toHaveTextContent('data is lost on restart');
    expect(within(banner).queryByRole('button')).toBeNull();
  });

  it('stays hidden in Durable mode', async () => {
    const { fetchMock } = renderWithApp(<ModeBanner />, { mode: 'Durable' });
    await waitFor(() => expect(calls(fetchMock, 'GET', '/').length).toBeGreaterThan(0));
    expect(screen.queryByText('Memory mode:')).toBeNull();
  });
});

describe('MemoryGauge and TypeCountGrid', () => {
  it('grades the gauge at the warning and danger thresholds', () => {
    const { container, rerender } = render(<MemoryGauge usedBytes={10} maxBytes={100} />);
    expect(container.querySelector('.memory-gauge')).toHaveClass('is-ok');
    rerender(<MemoryGauge usedBytes={85} maxBytes={100} />);
    expect(container.querySelector('.memory-gauge')).toHaveClass('is-warning');
    rerender(<MemoryGauge usedBytes={96} maxBytes={100} />);
    expect(container.querySelector('.memory-gauge')).toHaveClass('is-danger');
    expect(screen.getByRole('meter')).toHaveAttribute('aria-valuenow', '96');
    expect(container.querySelectorAll('.memory-gauge-mark')).toHaveLength(3);
  });

  it('says there is no limit when none is set', () => {
    render(<MemoryGauge usedBytes={10} maxBytes={0} />);
    expect(screen.getAllByText(/no limit/i).length).toBeGreaterThan(0);
  });

  it('lists every type with its count, linking to the filtered Objects view', () => {
    render(
      <MemoryRouter>
        <TypeCountGrid keysByType={{ Hash: 3, Stream: 1 }} container="demo" />
      </MemoryRouter>,
    );
    expect(screen.getByText('Hash').closest('a')).toHaveAttribute('href', '/data/objects?container=demo&valueType=Hash');
    expect(screen.getByText('Vector set')).toBeInTheDocument();
  });
});

describe('ReplyView and JsonTree', () => {
  it('renders every reply kind distinctly', () => {
    const { container } = render(<ReplyView reply={[null, 'text', 3, true, { field: 'v' }]} />);
    expect(screen.getByText('(nil)')).toBeInTheDocument();
    expect(screen.getByText('"text"', { exact: false })).toBeInTheDocument();
    expect(container.querySelector('.reply-number')).toHaveTextContent('3');
    expect(screen.getByText('(true)')).toBeInTheDocument();
    expect(container.querySelector('.reply-map')).toHaveTextContent('field');
  });

  it('collapses and expands JSON nodes', () => {
    render(<JsonTree value={{ outer: { inner: 1 } }} />);
    expect(screen.getByText('inner')).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole('button', { name: 'Collapse' })[1]);
    expect(screen.queryByText('inner')).toBeNull();
  });
});

describe('collection viewers', () => {
  const show = (value) => ({ text: value, binary: false });

  it('shows hash fields with their own expiry', () => {
    render(
      <HashViewer
        envelope={{ Type: 'Hash', Value: { name: 'Ada', session: 'x' }, FieldExpiresUtc: { session: '2099-01-01T00:00:00Z' } }}
        show={show}
      />,
    );
    expect(screen.getByText('Ada')).toBeInTheDocument();
    expect(screen.getByText('Never')).toBeInTheDocument();
  });

  it('offers coordinates for a geo sorted set', () => {
    render(<SortedSetViewer envelope={{ Type: 'SortedSet', Value: [{ Member: 'Palermo', Score: 3479099956230698 }] }} show={show} offset={0} />);
    expect(screen.getByLabelText('Show as coordinates')).toBeChecked();
    expect(screen.getByText(/13\.36138/)).toBeInTheDocument();
    expect(screen.getByText(/38\.11555/)).toBeInTheDocument();
  });

  it('lists stream entries and consumer groups with pending counts', () => {
    render(
      <StreamViewer
        envelope={{
          Type: 'Stream',
          LastId: '1700000000000-1',
          Value: [{ Id: '1700000000000-0', Fields: ['temp', '21'] }],
          Groups: [{ Name: 'workers', LastDeliveredId: '1700000000000-0', EntriesRead: 1, Consumers: ['w1'], Pending: 1 }],
        }}
        show={show}
      />,
    );
    expect(screen.getAllByText('1700000000000-0').length).toBeGreaterThan(0);
    expect(screen.getByText('temp')).toBeInTheDocument();
    expect(screen.getByText('workers')).toBeInTheDocument();
    expect(screen.getByText('w1')).toBeInTheDocument();
  });
});

describe('ValueViewer', () => {
  const envelopeRoute = (handler) => [
    'GET /v1.0/containers/demo/object\\?',
    ({ path }) => {
      const params = new URLSearchParams(path.split('?')[1]);
      return response({
        json: handler(params),
        headers: { 'Content-Type': ENVELOPE_CONTENT_TYPE, 'x-pepperx-version': '4', 'x-pepperx-value-type': 'List' },
      });
    },
  ];

  it('pages a list by offset and count', async () => {
    const { fetchMock } = renderWithApp(<ValueViewer container="demo" objectKey="queue" valueType="List" />, {
      routes: [
        envelopeRoute((params) => {
          const offset = Number(params.get('offset'));
          return { Type: 'List', Count: 120, Value: Array.from({ length: 50 }, (_, index) => `item-${offset + index}`) };
        }),
      ],
    });
    expect(await screen.findByText('item-0')).toBeInTheDocument();
    expect(screen.getByText('Version 4')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(await screen.findByText('item-50')).toBeInTheDocument();
    const reads = calls(fetchMock, 'GET', '/object?');
    expect(reads.at(-1)[0]).toContain('offset=50&count=50');
  });

  it('toggles binary members between text and base64', async () => {
    renderWithApp(<ValueViewer container="demo" objectKey="tags" valueType="Set" />, {
      routes: [envelopeRoute(() => ({ Type: 'Set', Encoding: 'Base64', Count: 1, Value: [textToBase64('red')] }))],
    });
    expect(await screen.findByText('red')).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Show as base64'));
    expect(screen.getByText(textToBase64('red'))).toBeInTheDocument();
  });

  it('explains a value that no longer exists', async () => {
    renderWithApp(<ValueViewer container="demo" objectKey="gone" />, {
      routes: [['GET /v1.0/containers/demo/object\\?', () => response({ status: 404, json: { Error: 'NotFound', Message: 'Object not found.' } })]],
    });
    expect(await screen.findByText('This value no longer exists')).toBeInTheDocument();
  });
});

describe('EnvelopeEditor', () => {
  it('lists client-side problems by JSON path without calling the server', async () => {
    const { fetchMock } = renderWithApp(<EnvelopeEditor open container="demo" onClose={() => {}} />);
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'scores' } });
    fireEvent.change(screen.getByLabelText('Envelope'), {
      target: { value: '{"Type":"SortedSet","Value":[{"Member":"a","Score":"high"}]}' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('$.Value[0].Score');
    expect(calls(fetchMock, 'PUT', '/object')).toHaveLength(0);
  });

  it('writes a valid envelope and shows the server path of a rejected one', async () => {
    const onSaved = vi.fn();
    const { fetchMock } = renderWithApp(<EnvelopeEditor open container="demo" onClose={() => {}} onSaved={onSaved} />, {
      routes: [
        [
          'PUT /v1.0/containers/demo/object',
          ({ path }) =>
            path.includes('key=bad')
              ? response({ status: 400, json: { Error: 'InvalidValueEnvelope', Message: 'Score is not a number (at $.Value[0].Score)' } })
              : response({ json: { Key: 'good' } }),
        ],
      ],
    });
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'good' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith('good', { Key: 'good' }));
    expect(calls(fetchMock, 'PUT', '/object')[0][1].headers['Content-Type']).toBe(ENVELOPE_CONTENT_TYPE);

    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'bad' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('$.Value[0].Score');
  });
});

describe('CommandConsole', () => {
  it('runs a command, shows the reply, and recalls history', async () => {
    const { fetchMock } = renderWithApp(<CommandConsole container="demo" />, {
      routes: [
        [
          'POST /v1.0/containers/demo/command',
          ({ body }) =>
            body.Command === 'NOPE'
              ? response({ status: 400, json: { Error: 'CommandError', Message: "ERR unknown command 'NOPE'" } })
              : response({ json: { Reply: ['a', 'b'] } }),
        ],
      ],
    });
    const input = screen.getByLabelText('Command');
    fireEvent.change(input, { target: { value: 'LRANGE queue 0 -1' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(await screen.findByText('LRANGE queue 0 -1')).toBeInTheDocument();
    const [url, init] = calls(fetchMock, 'POST', '/command')[0];
    expect(url).toBe(`${ENDPOINT}/v1.0/containers/demo/command?key=queue`);
    expect(JSON.parse(init.body)).toEqual({ Command: 'LRANGE', Arguments: ['0', '-1'] });

    fireEvent.change(input, { target: { value: 'NOPE k' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(await screen.findByText(/unknown command 'NOPE'/)).toBeInTheDocument();

    fireEvent.keyDown(input, { key: 'ArrowUp' });
    expect(input).toHaveValue('NOPE k');
    fireEvent.keyDown(input, { key: 'ArrowUp' });
    expect(input).toHaveValue('LRANGE queue 0 -1');
    expect(JSON.parse(window.localStorage.getItem('pepperx.console.history'))).toEqual(['NOPE k', 'LRANGE queue 0 -1']);
  });

  it('refuses an unterminated quote locally', async () => {
    const { fetchMock } = renderWithApp(<CommandConsole container="demo" />);
    // Let the provider finish reading the node before interacting.
    await waitFor(() => expect(fetchMock).toHaveBeenCalled());
    await act(async () => {});
    const input = screen.getByLabelText('Command');
    fireEvent.change(input, { target: { value: 'SET k "open' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(screen.getByText('A quoted argument is not closed.')).toBeInTheDocument();
    expect(calls(fetchMock, 'POST', '/command')).toHaveLength(0);
  });
});

describe('QueryView', () => {
  it('explains that search is unavailable when the node does not know FT commands', async () => {
    renderWithApp(<QueryView />, {
      path: '/query?container=demo',
      routes: [
        ['GET /v1.0/containers/demo/indexes', () => response({ status: 404, json: { Error: 'NotFound', Message: 'No matching route.' } })],
        ['POST /v1.0/containers/demo/command', () => response({ status: 400, json: { Error: 'CommandError', Message: "ERR unknown command 'FT._LIST'" } })],
      ],
    });
    expect(await screen.findByText('The query engine is not available on this controller')).toBeInTheDocument();
  });

  it('lists indexes and runs a search with highlighted matches', async () => {
    const { fetchMock } = renderWithApp(<QueryView />, {
      path: '/query?container=demo',
      routes: [
        ['GET /v1.0/containers/demo/indexes/idx', () => response({ json: { index_name: 'idx', num_docs: 1, attributes: [] } })],
        ['GET /v1.0/containers/demo/indexes', () => response({ json: ['idx'] })],
        [
          'POST /v1.0/containers/demo/command',
          () => response({ json: { Reply: [1, 'doc:1', '0.5', ['title', 'a <b>red</b> bike']] } }),
        ],
      ],
    });
    expect(await screen.findByText('Index idx')).toBeInTheDocument();
    fireEvent.change(document.getElementById('query-text'), { target: { value: 'red' } });
    fireEvent.click(screen.getByRole('button', { name: 'Search' }));
    await waitFor(() => expect(calls(fetchMock, 'POST', '/command').length).toBeGreaterThan(0));
    expect(await screen.findByText('red', { selector: 'mark' })).toBeInTheDocument();
    const body = JSON.parse(calls(fetchMock, 'POST', '/command').at(-1)[1].body);
    expect(body.Command).toBe('FT.SEARCH');
    expect(body.Arguments.slice(0, 2)).toEqual(['idx', 'red']);
  });

  it('shows every field flag of the selected index', async () => {
    renderWithApp(<QueryView />, {
      path: '/query?container=demo',
      routes: [
        [
          'GET /v1.0/containers/demo/indexes/idx',
          () =>
            response({
              json: {
                index_name: 'idx',
                attributes: [{ identifier: 'title', attribute: 'title', type: 'TEXT', WEIGHT: '1', flags: ['SORTABLE', 'NOSTEM'] }],
              },
            }),
        ],
        ['GET /v1.0/containers/demo/indexes', () => response({ json: ['idx'] })],
      ],
    });
    expect(await screen.findByText('WEIGHT=1 SORTABLE NOSTEM')).toBeInTheDocument();
  });

  it('says near the container picker that indexes need database 0', async () => {
    renderWithApp(<QueryView />, {
      path: '/query?container=demo',
      routes: [['GET /v1.0/containers/demo/indexes', () => response({ json: [] })]],
    });
    expect(await screen.findByText(/can only be created on a container mapped to RESP database 0/)).toBeInTheDocument();
  });

  it('warns when the selected container is mapped to another database', async () => {
    renderWithApp(<QueryView />, {
      path: '/query?container=db3',
      routes: [
        ['POST /v1.0/containers/enumerate', () => response({ json: { Objects: [{ Id: 'c3', Name: 'db3', RespDatabaseIndex: 3 }], TotalRecords: 1 } })],
        ['GET /v1.0/containers/db3/indexes', () => response({ json: [] })],
      ],
    });
    expect(await screen.findByText(/Container db3 is mapped to RESP database 3/)).toBeInTheDocument();
  });

  it('creates an index with FT.CREATE and explains the db != 0 refusal', async () => {
    let refuse = true;
    const { fetchMock } = renderWithApp(<QueryView />, {
      path: '/query?container=demo',
      routes: [
        ['GET /v1.0/containers/demo/indexes', () => response({ json: refuse ? [] : ['books'] })],
        [
          'POST /v1.0/containers/demo/command',
          () =>
            refuse
              ? response({ status: 400, json: { Error: 'CommandError', Message: 'Cannot create index on db != 0' } })
              : response({ json: { Reply: 'OK' } }),
        ],
      ],
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Create index' }));
    fireEvent.change(document.getElementById('create-index-name'), { target: { value: 'books' } });
    fireEvent.change(document.getElementById('create-index-prefixes'), { target: { value: 'book:' } });
    fireEvent.change(document.getElementById('create-index-schema'), { target: { value: 'title TEXT SORTABLE' } });
    const dialog = screen.getByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create index' }));
    expect(await within(dialog).findByText(/The server refused the index: "Cannot create index on db != 0"/)).toBeInTheDocument();
    const body = JSON.parse(calls(fetchMock, 'POST', '/command').at(-1)[1].body);
    expect(body).toMatchObject({
      Command: 'FT.CREATE',
      Arguments: ['books', 'ON', 'HASH', 'PREFIX', 1, 'book:', 'SCHEMA', 'title', 'TEXT', 'SORTABLE'],
    });
    refuse = false;
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create index' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe('BackupsView', () => {
  const backup = { Id: 'b1', Name: 'nightly', Scope: 'Container', ContainerName: 'demo', State: 'Completed', ObjectCount: 3, TotalBytes: 30, CreatedUtc: '2026-01-01T00:00:00Z' };

  it('explains why backups do not exist in Memory mode', async () => {
    const { fetchMock } = renderWithApp(<BackupsView />, { mode: 'Memory' });
    expect(await screen.findByText('Backups are not available in Memory mode')).toBeInTheDocument();
    expect(calls(fetchMock, 'GET', '/v1.0/backups')).toHaveLength(0);
  });

  it('lists backups and creates one in the background with progress', async () => {
    let reads = 0;
    const { fetchMock } = renderWithApp(<BackupsView />, {
      routes: [
        ['GET /v1.0/backups\\?', () => response({ json: { Objects: [backup], TotalRecords: 1, EndOfResults: true } })],
        ['POST /v1.0/backups', () => response({ status: 202, json: { ...backup, Id: 'b2', Name: 'new', State: 'Creating', Progress: 0 } })],
        [
          'GET /v1.0/backups/b2',
          () => {
            reads += 1;
            return response({ json: { ...backup, Id: 'b2', Name: 'new', State: 'Completed', Progress: 100 } });
          },
        ],
      ],
    });
    expect(await screen.findByText('nightly')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Create backup' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'new' } });
    expect(within(dialog).getByLabelText('Run in the background and show progress')).toBeChecked();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create backup' }));
    await waitFor(() => expect(calls(fetchMock, 'POST', '/v1.0/backups?async=true')).toHaveLength(1), { timeout: 3000 });
    await waitFor(() => expect(reads).toBeGreaterThan(0), { timeout: 3000 });
    expect(await screen.findByText('Backup new completed.')).toBeInTheDocument();
  });

  it('restores with a typed clear-target confirmation and shows the summary', async () => {
    const { fetchMock } = renderWithApp(<BackupsView />, {
      routes: [
        ['GET /v1.0/backups\\?', () => response({ json: { Objects: [backup], TotalRecords: 1, EndOfResults: true } })],
        [
          'POST /v1.0/backups/b1/restore',
          () => response({ json: { BackupId: 'b1', ObjectsRestored: 3, StructuredRestored: 1, ExpiredSkipped: 0, Failed: 0, BytesRestored: 30, Containers: ['copy'], Warnings: [] } }),
        ],
      ],
    });
    await screen.findByText('nightly');
    fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Restore' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Target container'), { target: { value: 'copy' } });
    fireEvent.click(within(dialog).getByLabelText('Delete everything in the target before restoring'));
    const restore = within(dialog).getByRole('button', { name: 'Restore' });
    expect(restore).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Type copy to confirm clearing the target'), { target: { value: 'copy' } });
    expect(restore).toBeEnabled();
    fireEvent.click(restore);
    expect(await within(dialog).findByText('Restore result')).toBeInTheDocument();
    expect(JSON.parse(calls(fetchMock, 'POST', '/restore')[0][1].body)).toEqual({ ClearTarget: true, TargetContainer: 'copy' });
  });

  it('deletes after confirmation', async () => {
    const { fetchMock } = renderWithApp(<BackupsView />, {
      routes: [
        ['GET /v1.0/backups\\?', () => response({ json: { Objects: [backup], TotalRecords: 1, EndOfResults: true } })],
        ['DELETE /v1.0/backups/b1', () => response({ status: 204 })],
      ],
    });
    await screen.findByText('nightly');
    fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Delete backup nightly?');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(calls(fetchMock, 'DELETE', '/v1.0/backups/b1')).toHaveLength(1));
  });
});

describe('StorageSettings', () => {
  const settings = {
    Mode: 'Durable',
    Memory: { MaxMemoryBytes: 0, EvictionPolicy: 'noeviction', EvictionSampleSize: 5, ActiveExpiryIntervalMs: 100, ActiveExpirySampleSize: 20, MaxObjectBytes: 536870912, LockStripes: 64 },
    StructuredValues: { StructuredSnapshotDelaySeconds: 1, MaxStructuredWriteBytes: 67108864, MaxRenderMembers: 10000, MaxJsonDocumentBytes: 67108864, VectorExactScanThreshold: 1000 },
    RespDataTypes: { NotifyKeyspaceEvents: '', MaxTransactionCommands: 10000, MaxSubscriptionsPerConnection: 10000, PubSubOutputBufferBytes: 33554432, StreamNodeMaxEntries: 100 },
  };

  it('composes notification flags and reports what applied live', async () => {
    const { fetchMock } = renderWithApp(<StorageSettings settings={settings} />, {
      routes: [['PUT /v1.0/admin/settings', () => response({ json: { ...settings, AppliedLive: ['Resp.NotifyKeyspaceEvents'], RestartRequired: [], Warnings: [] } })]],
    });
    await screen.findByText('Storage settings');
    fireEvent.click(screen.getByLabelText(/Keyevent channel/));
    fireEvent.click(screen.getByLabelText(/Expired events/));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/admin/settings')).toHaveLength(1));
    expect(JSON.parse(calls(fetchMock, 'PUT', '/admin/settings')[0][1].body)).toEqual({ RespNotifyKeyspaceEvents: 'xE' });
    expect(await screen.findByText('Resp.NotifyKeyspaceEvents', { exact: false })).toBeInTheDocument();
  });

  it('needs the target mode typed before a mode change is saved', async () => {
    const { fetchMock } = renderWithApp(<StorageSettings settings={settings} />, {
      routes: [['PUT /v1.0/admin/settings', () => response({ json: { ...settings, Mode: 'Memory', AppliedLive: [], RestartRequired: ['Mode'], Warnings: [] } })]],
    });
    await screen.findByText('Storage settings');
    fireEvent.change(screen.getByLabelText(/^Mode/), { target: { value: 'Memory' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const dialog = await screen.findByRole('dialog');
    const confirm = within(dialog).getByRole('button', { name: 'Change mode' });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Type memory to confirm'), { target: { value: 'memory' } });
    fireEvent.click(confirm);
    await waitFor(() => expect(calls(fetchMock, 'PUT', '/admin/settings')).toHaveLength(1));
    expect(JSON.parse(calls(fetchMock, 'PUT', '/admin/settings')[0][1].body)).toEqual({ Mode: 'Memory' });
  });

  it('rejects an out-of-range value next to its field', async () => {
    const { fetchMock } = renderWithApp(<StorageSettings settings={settings} />);
    await screen.findByText('Storage settings');
    fireEvent.change(screen.getByLabelText(/^Eviction sample size/), { target: { value: '100' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(screen.getByText('Must be at most 64.')).toBeInTheDocument();
    expect(calls(fetchMock, 'PUT', '/admin/settings')).toHaveLength(0);
  });
});

describe('RestartModal', () => {
  it('shows the live key count and needs restart typed in Memory mode', async () => {
    const { fetchMock } = renderWithApp(<RestartModal open onClose={() => {}} />, {
      mode: 'Memory',
      routes: [
        ['GET /v1.0/admin/memory', () => response({ json: { Applicable: true, Keys: 17, UsedBytes: 20866 } })],
        ['POST /v1.0/admin/restart', () => response({ json: {} })],
      ],
    });
    expect(await screen.findByText(/discards all 17 keys/)).toBeInTheDocument();
    const confirm = screen.getByRole('button', { name: 'Discard data and restart' });
    expect(confirm).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Type restart to confirm'), { target: { value: 'restart' } });
    fireEvent.click(confirm);
    await waitFor(() => expect(calls(fetchMock, 'POST', '/admin/restart?confirmDataLoss=true')).toHaveLength(1));
  });

  it('asks a plain confirmation in Durable mode and sends no data-loss flag', async () => {
    const { fetchMock } = renderWithApp(<RestartModal open onClose={() => {}} />, {
      routes: [['POST /v1.0/admin/restart', () => response({ json: {} })]],
    });
    await waitFor(() => expect(calls(fetchMock, 'GET', '/').length).toBeGreaterThan(0));
    expect(screen.queryByLabelText('Type restart to confirm')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Restart controller' }));
    await waitFor(() => expect(calls(fetchMock, 'POST', '/admin/restart')).toHaveLength(1));
    expect(calls(fetchMock, 'POST', '/admin/restart')[0][0]).toBe(`${ENDPOINT}/v1.0/admin/restart`);
  });
});

describe('ClientsView', () => {
  it('explains the mode and shows snippets for the chosen language', async () => {
    renderWithApp(<ClientsView />, {
      mode: 'Memory',
      routes: [['GET /v1.0/admin/settings', () => response({ json: { Protocols: [{ Name: 'RESP', Port: 6390, Enabled: true }] } })]],
    });
    expect(await screen.findByText('This controller runs in Memory mode')).toBeInTheDocument();
    await waitFor(() => expect(screen.getAllByText(/6390/).length).toBeGreaterThan(0));
    fireEvent.click(screen.getByRole('tab', { name: 'curl' }));
    expect(screen.getByText('Transaction')).toBeInTheDocument();
  });
});

describe('Memory-mode explanations and links', () => {
  it('explains the container cache in Memory mode', () => {
    render(<CacheMemoryNote />);
    expect(screen.getByRole('note')).toHaveTextContent('Memory mode');
  });

  it('links the memory and data-type Grafana dashboards', async () => {
    renderWithApp(<ObservabilitySection />);
    expect(screen.getByRole('link', { name: /PepperX memory/ })).toHaveAttribute('href', 'http://node:3001/d/pepperx-memory');
    expect(screen.getByRole('link', { name: /PepperX data types/ })).toHaveAttribute('href', 'http://node:3001/d/pepperx-data-types');
    await act(async () => {});
  });
});
