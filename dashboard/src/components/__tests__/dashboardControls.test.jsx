/**
 * The Columns control on every table, hover tooltips on every control, the S3 and REST URLs of containers and objects,
 * dropping files on the Objects page, and the browser tab titles.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import DataTable from '../DataTable.jsx';
import TableFrame from '../TableFrame.jsx';
import ObjectsView from '../../views/ObjectsView.jsx';
import { applyAutoTooltips, describeElement } from '../../utils/autoTooltips.js';
import { describeColumns } from '../../hooks/useColumnVisibility.js';
import { encodeS3Key, restContainerUrl, s3BaseFromSettings, s3ContainerUrl, s3ObjectUrl } from '../../utils/objectUrls.js';
import { formatPageTitle, pageLabelKey } from '../../utils/pageTitle.js';

const COLUMNS = [
  { key: 'name', label: 'Name', render: (item) => item.name },
  { key: 'size', label: 'Size', render: (item) => item.size },
  { key: 'type', label: 'Type', defaultHidden: true, render: (item) => item.type },
  { key: 'owner', label: 'Owner', required: true, render: (item) => item.owner },
  { key: 'actions', label: '', render: () => <button type="button">Go</button> },
];
const ROWS = [{ id: 1, name: 'alpha', size: '1 KB', type: 'String', owner: 'ops' }];

function headers() {
  return screen.getAllByRole('columnheader').map((cell) => cell.textContent);
}

beforeEach(() => window.localStorage.clear());
afterEach(() => vi.restoreAllMocks());

describe('the Columns control', () => {
  it('sits in the paging strip of a paged table, hides and shows columns, and remembers the choice', () => {
    const props = { columns: COLUMNS, items: ROWS, totalRecords: 1, pageNumber: 1, pageSize: 25, storageKey: 'cols-test' };
    const { unmount } = render(<TableFrame {...props} />);

    const strip = screen.getByRole('group', { name: /Page 1 of 1/ });
    const trigger = within(strip).getByRole('button', { name: /Columns \(1 hidden\)/ });
    expect(headers()).toEqual(['Name', 'Size', 'Owner', '']);

    fireEvent.click(trigger);
    const panel = screen.getByRole('dialog', { name: 'Choose which columns this table shows' });
    // The first column and a required one cannot be hidden; a column without a label is not listed.
    expect(within(panel).getByRole('checkbox', { name: /Name/ })).toBeDisabled();
    expect(within(panel).getByRole('checkbox', { name: /Owner/ })).toBeDisabled();
    expect(within(panel).queryByRole('checkbox', { name: /^$/ })).toBeNull();

    fireEvent.click(within(panel).getByRole('checkbox', { name: /Size/ }));
    fireEvent.click(within(panel).getByRole('checkbox', { name: /Type/ }));
    expect(headers()).toEqual(['Name', 'Type', 'Owner', '']);

    unmount();
    render(<TableFrame {...props} />);
    expect(headers()).toEqual(['Name', 'Type', 'Owner', '']);

    fireEvent.click(screen.getByRole('button', { name: /Columns/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Default columns' }));
    expect(headers()).toEqual(['Name', 'Size', 'Owner', '']);
  });

  it('is drawn in a strip of its own above a table without paging', () => {
    render(<DataTable columns={COLUMNS} items={ROWS} />);
    expect(screen.getByRole('button', { name: /Columns/ })).toBeInTheDocument();
    expect(headers()).toEqual(['Name', 'Size', 'Owner', '']);
  });

  it('describes which columns are required and which are shown', () => {
    const described = describeColumns(COLUMNS, { size: false });
    expect(described.map((column) => [column.key, column.required, column.shown])).toEqual([
      ['name', true, true],
      ['size', false, false],
      ['type', false, false],
      ['owner', true, true],
      ['actions', true, true],
    ]);
  });

  it('gives each column header a tooltip: its own, or its label', () => {
    render(<DataTable columns={[{ key: 'a', label: 'Alpha', tooltip: 'What alpha means' }, { key: 'b', label: 'Beta' }]} items={[]} />);
    expect(screen.getByRole('columnheader', { name: 'Alpha' })).toHaveAttribute('title', 'What alpha means');
    expect(screen.getByRole('columnheader', { name: 'Beta' })).toHaveAttribute('title', 'Beta');
  });
});

describe('hover tooltips', () => {
  it('gives every control without a title its label, and keeps titles that components wrote', () => {
    document.body.innerHTML = `
      <button id="b1">Save</button>
      <button id="b2" title="Saves the settings">Save</button>
      <button id="b3" aria-label="Close dialog"><svg></svg></button>
      <label for="f1">Server URL</label><input id="f1" />
      <input id="f2" placeholder="Search keys" />
      <select id="s1"><option>Ten</option></select>
      <table><thead><tr><th id="h1">Size</th></tr></thead><tbody><tr><td id="c1">4 KB</td></tr></tbody></table>
      <a id="l1" href="/x">Open</a>`;
    applyAutoTooltips(document.body);
    const title = (id) => document.getElementById(id).getAttribute('title');
    expect(title('b1')).toBe('Save');
    expect(title('b2')).toBe('Saves the settings');
    expect(title('b3')).toBe('Close dialog');
    expect(title('f1')).toBe('Server URL');
    expect(title('f2')).toBe('Search keys');
    expect(title('s1')).toBe('Ten');
    expect(title('h1')).toBe('Size');
    expect(title('c1')).toBe('4 KB');
    expect(title('l1')).toBe('Open');

    // A change of text (a change of language) moves the tooltip with it; a title a component writes later wins.
    document.getElementById('b1').textContent = 'Speichern';
    document.getElementById('h1').setAttribute('title', 'Bytes stored');
    applyAutoTooltips(document.body);
    expect(title('b1')).toBe('Speichern');
    expect(title('h1')).toBe('Bytes stored');
    document.body.innerHTML = '';
  });

  it('leaves an element with nothing to say without a tooltip', () => {
    const element = document.createElement('button');
    expect(describeElement(element)).toBe('');
  });
});

describe('object and container URLs', () => {
  const settings = {
    Protocols: [
      { Name: 'REST', Scheme: 'http', Hostname: '*', Port: 8000 },
      { Name: 'S3', Scheme: 'http', Hostname: '*', Port: 8001 },
    ],
  };

  it('finds the S3 listener at the host the dashboard uses, moving its port as a proxy moves the REST port', () => {
    expect(s3BaseFromSettings(settings, 'http://127.0.0.1:8000')).toBe('http://127.0.0.1:8001');
    expect(s3BaseFromSettings(settings, 'http://127.0.0.1:18000')).toBe('http://127.0.0.1:18001');
    expect(s3BaseFromSettings({ Protocols: [] }, 'http://127.0.0.1:8000')).toBeNull();
  });

  it('builds path-style S3 URLs, keeps slashes in keys, and has none for a key that is not text', () => {
    expect(s3ContainerUrl('http://h:8001/', 'my box')).toBe('http://h:8001/my%20box');
    expect(encodeS3Key('a b/c?d')).toBe('a%20b/c%3Fd');
    expect(s3ObjectUrl('http://h:8001', 'box', 'dir/file one.txt')).toBe('http://h:8001/box/dir/file%20one.txt');
    expect(s3ObjectUrl('http://h:8001', 'box', { Key: null, KeyBase64: '/w==' })).toBeNull();
    expect(s3ObjectUrl(null, 'box', 'k')).toBeNull();
    expect(restContainerUrl({ baseUrl: 'http://h:8000' }, 'box')).toBe('http://h:8000/v1.0/containers/box');
  });
});

describe('the Objects page', () => {
  function renderObjects(client, extra = {}) {
    const notify = vi.fn();
    render(
      <AppContext.Provider value={{ client, notify, mode: 'Memory', endpoint: 'http://127.0.0.1:8000', mayDelete: () => true, ...extra }}>
        <MemoryRouter initialEntries={['/data/containers/box']}>
          <Routes>
            <Route path="/data/containers/:container" element={<ObjectsView />} />
          </Routes>
        </MemoryRouter>
      </AppContext.Provider>,
    );
    return notify;
  }

  function objectsClient() {
    return {
      baseUrl: 'http://127.0.0.1:8000',
      objectUrl: (container, key) => `http://127.0.0.1:8000/v1.0/containers/${container}/object?key=${encodeURIComponent(key)}`,
      enumerateContainers: vi.fn(async () => ({ items: [], totalCount: 0 })),
      enumerateObjects: vi.fn(async () => ({ items: [{ Key: 'docs/a.txt', ValueType: 'String', SizeBytes: 3, CreatedUtc: '2026-12-01T00:00:00Z' }], totalCount: 1 })),
      statistics: vi.fn(async () => ({ Containers: [] })),
      serverSettings: vi.fn(async () => ({
        Protocols: [
          { Name: 'REST', Scheme: 'http', Hostname: '*', Port: 8000 },
          { Name: 'S3', Scheme: 'http', Hostname: '*', Port: 8001 },
        ],
      })),
      writeObject: vi.fn(async () => {}),
    };
  }

  it("shows the container's REST and S3 URLs, and each object's URLs from its menu", async () => {
    renderObjects(objectsClient());
    await screen.findByText('docs/a.txt');
    expect(await screen.findByText('http://127.0.0.1:8001/box')).toBeInTheDocument();
    expect(screen.getByText('http://127.0.0.1:8000/v1.0/containers/box')).toBeInTheDocument();

    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Get S3 URL' }));
    expect(screen.getByDisplayValue('http://127.0.0.1:8001/box/docs/a.txt')).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole('button', { name: 'Close' }).at(-1));

    fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]);
    fireEvent.click(screen.getByRole('menuitem', { name: 'Get REST URL' }));
    expect(screen.getByDisplayValue('http://127.0.0.1:8000/v1.0/containers/box/object?key=docs%2Fa.txt')).toBeInTheDocument();
  });

  it('uses the S3 listener that the shell gives, as Warden does', async () => {
    renderObjects(objectsClient(), { s3Url: 'http://127.0.0.1:28001' });
    expect(await screen.findByText('http://127.0.0.1:28001/box')).toBeInTheDocument();
  });

  it('uploads files dropped on the page, each under its file name', async () => {
    const client = objectsClient();
    const notify = renderObjects(client);
    await screen.findByText('docs/a.txt');
    const page = document.querySelector('.objects-page');
    const files = [new File(['one'], 'one.txt', { type: 'text/plain' }), new File(['two'], 'two.bin')];
    const dataTransfer = { types: ['Files'], files, dropEffect: 'none' };

    fireEvent.dragEnter(page, { dataTransfer });
    expect(screen.getByText('Drop files to upload them into box')).toBeInTheDocument();
    await act(async () => {
      fireEvent.drop(page, { dataTransfer });
    });

    await waitFor(() => expect(client.writeObject).toHaveBeenCalledTimes(2));
    expect(client.writeObject.mock.calls[0][0]).toBe('box');
    expect(client.writeObject.mock.calls[0][1]).toBe('one.txt');
    expect(client.writeObject.mock.calls[0][3]).toEqual({ contentType: 'text/plain' });
    expect(client.writeObject.mock.calls[1][3]).toEqual({ contentType: 'application/octet-stream' });
    await waitFor(() => expect(notify).toHaveBeenCalledWith('Uploaded 2 files into box.', 'success'));
    expect(screen.queryByText('Drop files to upload them into box')).toBeNull();
  });

  it('shows fewer columns by default, and keeps the others a click away', async () => {
    renderObjects(objectsClient());
    await screen.findByText('docs/a.txt');
    const names = screen.getAllByRole('columnheader').map((cell) => cell.textContent).filter(Boolean);
    expect(names).toEqual(['Key', 'Type', 'Size', 'Created']);
    expect(screen.getByRole('button', { name: /Columns \(4 hidden\)/ })).toBeInTheDocument();
  });
});

describe('browser tab titles', () => {
  it('put the product first, then the page or tab', () => {
    expect(formatPageTitle('Home')).toBe('PepperX | Home');
    expect(formatPageTitle(null)).toBe('PepperX');
    expect(pageLabelKey('/')).toBe('nav.home');
    expect(pageLabelKey('/data/containers')).toBe('nav.containers');
    expect(pageLabelKey('/data/containers/box')).toBe('nav.containers');
    expect(pageLabelKey('/storage/rebalance/plan_1')).toBe('nav.storageRebalance');
    expect(pageLabelKey('/cluster/storage-nodes/stn_1')).toBe('nav.cluster');
    expect(pageLabelKey('/explorer')).toBe('nav.explorer');
    expect(pageLabelKey('/connect')).toBe('connect.connect');
  });
});
