/**
 * The Files tab and the file parts of the other pages (FP15.2): path and name rules, permission bits, deleting and zip downloads,
 * where uploads go, a container's file settings, the Files settings, and the NFS commands of the Connect page. The
 * whole path in a browser against a running server is `qa/files.mjs` and `qa/mount.mjs`.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import ApiClient from '../../utils/api.js';
import AppContext from '../../context/AppContext.jsx';
import FilesSettings from '../FilesSettings.jsx';
import NfsConnectCard from '../files/NfsConnectCard.jsx';
import ContainersView from '../../views/ContainersView.jsx';
import FilesView from '../../views/FilesView.jsx';
import { saveZip } from '../../utils/download.js';
import { filesDraft, filesRequest, isFilesDraftValid } from '../../utils/containerFiles.js';
import {
  bitOf,
  countEntries,
  deleteFiles,
  filesPath,
  foldersFirst,
  freeName,
  hasEdgeSpace,
  joinPath,
  lookUpTarget,
  nameProblem,
  octalMode,
  parentPath,
  parseMode,
  pathFromParams,
  splitPath,
  stemLength,
  symbolicMode,
} from '../../utils/files.js';
import { filesUpdate, toFilesDraft, validateFilesDraft } from '../../utils/filesSettings.js';
import { nfsCommands, nfsListener, nfsVersions } from '../../utils/nfsSnippets.js';

beforeEach(async () => {
  localStorage.clear();
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const refused = (errorType, status = 409, context = {}) => Object.assign(new Error(errorType), { errorType, status, context });

/** What the server answers about a delete. */
const status = (State, Deleted, Failures = [], Failed = Failures.length) => ({ JobId: 'job_1', State, Deleted, Failed, Failures, Error: null });

/**
 * A filesystem in memory behind the client's methods. `tree` maps a path to its text, or to null for a folder. Every
 * change is recorded in `calls`, with the names exactly as they were sent.
 */
function fakeFiles(tree, { pageSize = 1000 } = {}) {
  const nodes = new Map([[1, { Kind: 'Directory', children: new Map() }]]);
  let nextId = 2;
  const walk = (path, make = false) => {
    let id = 1;
    for (const part of path.split('/').filter(Boolean)) {
      const { children } = nodes.get(id);
      if (!children?.has(part)) {
        if (!make) return null;
        nodes.set(nextId, { Kind: 'Directory', children: new Map() });
        children.set(part, nextId);
        nextId += 1;
      }
      id = children.get(part);
    }
    return id;
  };
  for (const [path, text] of Object.entries(tree)) {
    if (text === null) walk(path, true);
    else {
      const at = path.lastIndexOf('/');
      const folder = nodes.get(walk(path.slice(0, Math.max(at, 0)), true));
      nodes.set(nextId, { Kind: 'File', text });
      folder.children.set(path.slice(at + 1), nextId);
      nextId += 1;
    }
  }
  const calls = [];
  const entryOf = ([name, id]) => ({ Name: name, ObjectId: id, Kind: nodes.get(id).Kind, Attributes: { SizeBytes: nodes.get(id).text?.length ?? 0, Uid: 0, Gid: 0, Mode: '0644', ModifiedUtc: '2026-12-25T00:00:00Z' } });
  return {
    calls,
    has: (path) => walk(path) !== null,
    readContainer: vi.fn(async (name) => ({ Name: name, VersioningState: 'Unversioned' })),
    resolveFilePath: vi.fn(async (container, path) => {
      const id = walk(path);
      if (id === null) throw refused('NotFound', 404, { ResolvedPath: '' });
      return { Path: path, Object: { ObjectId: id, Kind: nodes.get(id).Kind } };
    }),
    listFolderEntries: vi.fn(async (container, id, { continuationToken, prefix = '' } = {}) => {
      const all = [...nodes.get(id).children].map(entryOf).filter((entry) => entry.Name.startsWith(prefix)).sort((a, b) => (a.Name < b.Name ? -1 : 1));
      const rest = continuationToken ? all.filter((entry) => entry.Name > continuationToken) : all;
      const items = rest.slice(0, pageSize);
      const endOfResults = rest.length <= pageSize;
      return { items, totalCount: all.length, endOfResults, continuationToken: endOfResults ? null : items[items.length - 1].Name };
    }),
    deleteFiles: vi.fn(async (container, wanted) => {
      let deleted = 0;
      const drop = (id) => {
        for (const child of nodes.get(id).children?.values() ?? []) drop(child);
        deleted += 1;
      };
      for (const { ParentId, Name, ExpectKind } of wanted) {
        const { children } = nodes.get(ParentId);
        calls.push(['delete', ParentId, Name, ExpectKind]);
        drop(children.get(Name));
        children.delete(Name);
      }
      return status('Completed', deleted);
    }),
    renameFolderEntry: vi.fn(async (container, { sourceId, entry, targetId = sourceId, name = entry.Name, replace }) => {
      const from = nodes.get(sourceId).children;
      const to = nodes.get(targetId).children;
      if (to.has(name) && !replace) throw refused('AlreadyExists', 409, { ObjectId: to.get(name) });
      calls.push(['rename', sourceId, entry.Name, targetId, name, Boolean(replace)]);
      const id = from.get(entry.Name);
      from.delete(entry.Name);
      to.set(name, id);
    }),
    createFolder: vi.fn(async (container, parentId, name) => {
      calls.push(['mkdir', parentId, name]);
      nodes.set(nextId, { Kind: 'Directory', children: new Map() });
      nodes.get(parentId).children.set(name, nextId);
      nextId += 1;
    }),
    readFileObject: vi.fn(async (container, id) => ({ ObjectId: id, Kind: nodes.get(id).Kind, SizeBytes: nodes.get(id).text?.length })),
    keyRenames: vi.fn(async () => ({ items: [], totalCount: 0 })),
  };
}

function Where() {
  const { pathname, search } = useLocation();
  return <output data-testid="where">{pathname + search}</output>;
}

function renderWith(client, element, { url = '/', route = '/', extra = {} } = {}) {
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client, notify, endpoint: 'http://node:8000', mode: 'Durable', serverInfo: null, ...extra }}>
      <MemoryRouter initialEntries={[url]}>
        <Where />
        <Routes>
          <Route path={route} element={element} />
          <Route path="*" element={<p>elsewhere</p>} />
        </Routes>
      </MemoryRouter>
    </AppContext.Provider>,
  );
  return notify;
}

const openFiles = (client, path = '', extra = {}) => renderWith(client, <FilesView />, { url: filesPath('shop', path), route: '/data/containers/:container/files', extra });

// ------------------------------------------------------------------------------------------------ rules

describe('paths and names', () => {
  it('keeps every space of a path through the URL and back', () => {
    for (const path of [' a / b ', 'x+y/&=?#%20', '\u65e5\u672c/\ud83d\udcc4', '"q"/<b>']) {
      const url = new URL(filesPath('shop', path), 'http://d');
      expect(pathFromParams(url.searchParams)).toBe(path);
    }
    expect(pathFromParams(new URLSearchParams('path=/a//b/'))).toBe('a/b');
    // Bytes that are not text go as base64, and stay bytes.
    const bytes = new Uint8Array([0x61, 0xff]);
    expect(pathFromParams(new URL(filesPath('shop', bytes), 'http://d').searchParams)).toEqual(bytes);
    expect(splitPath(joinPath('dir', bytes))).toHaveLength(2);
    expect(parentPath('a/b/c')).toBe('a/b');
  });

  it('refuses what the server refuses, and nothing else', () => {
    expect(nameProblem('')).toEqual(['files.nameEmpty']);
    expect(nameProblem('.')).toEqual(['files.nameDot']);
    expect(nameProblem('..')).toEqual(['files.nameDot']);
    expect(nameProblem('a/b')).toEqual(['files.nameSlash']);
    expect(nameProblem('a\u0000')).toEqual(['files.nameNul']);
    expect(nameProblem('\u65e5'.repeat(86))).toEqual(['files.nameTooLong', { bytes: '258' }]);
    for (const name of [' ', ' a', 'a ', '...', '\u65e5'.repeat(85), '<b>', 'a\\b', 'CON']) expect(nameProblem(name)).toBeNull();
    expect(hasEdgeSpace('a ')).toBe(true);
    expect(hasEdgeSpace('a b')).toBe(false);
    expect(stemLength('a.tar.gz')).toBe(5);
    expect(stemLength('.profile')).toBe(8);
  });

  it('finds a free name within the length limit', async () => {
    const taken = new Set(['q.csv', 'q (1).csv']);
    expect(await freeName('q.csv', async (name) => taken.has(name))).toBe('q (2).csv');
    const long = await freeName(`${'\u65e5'.repeat(83)}.txt`, async () => false);
    expect(new TextEncoder().encode(long).length).toBeLessThanOrEqual(255);
    expect(long).toMatch(/ \(1\)\.txt$/);
  });

  it('reads and writes permission bits', () => {
    expect(symbolicMode(0o644)).toBe('rw-r--r--');
    expect(symbolicMode(0o7755)).toBe('rwsr-sr-t');
    expect(symbolicMode(0o1666)).toBe('rw-rw-rwT');
    expect(bitOf('group', 'write')).toBe(0o020);
    expect(octalMode(420)).toBe('0644');
    expect(parseMode('0644')).toBe(420);
    expect(parseMode('0888')).toBeNull();
    expect(foldersFirst([{ Name: 'a', Kind: 'File' }, { Name: 'b', Kind: 'Directory' }]).map((entry) => entry.Name)).toEqual(['b', 'a']);
  });
});

describe('counting and deleting a folder', () => {
  const TREE = { 'd/1': 'xx', 'd/2': 'xxx', 'd/in/3': 'x', 'd /stay': 'x', 'e': 'x' };
  const listed = async (client) => (await client.listFolderEntries('shop', 1)).items;

  it('counts through the pages, and stops at its limit', async () => {
    const client = fakeFiles(TREE, { pageSize: 1 });
    const chosen = (await listed(fakeFiles(TREE))).filter((entry) => entry.Name === 'd');
    expect(await countEntries(client, 'shop', chosen)).toEqual({ files: 3, folders: 2, bytes: 6, isMore: false });
    expect((await countEntries(client, 'shop', chosen, { limit: 2 })).isMore).toBe(true);
  });

  const folder = { id: 1, path: '' };
  const file = (Name) => ({ Name, Kind: 'File' });

  it('names exactly what was chosen, and what it was', async () => {
    const client = { deleteFiles: vi.fn(async () => status('Completed', 3)) };
    const entries = [{ Name: ' d ', Kind: 'Directory' }, { Name: 'l', Kind: 'Symlink' }, { Name: 'caf\ufffd', NameBase64: 'Y2Fm6Q==', Kind: 'File' }];
    expect(await deleteFiles(client, 'shop', { id: 7, path: 'x' }, entries)).toEqual({ deleted: 3, failed: 0, failures: [], isStopped: false, error: null });
    expect(client.deleteFiles).toHaveBeenCalledWith('shop', [
      { ParentId: 7, Name: ' d ', ExpectKind: 'Directory' },
      { ParentId: 7, Name: 'l', ExpectKind: 'File' },
      { ParentId: 7, NameBase64: 'Y2Fm6Q==', ExpectKind: 'File' },
    ]);
  });

  it('follows a long delete through a failed read, and tells what was left; a name that was gone is no failure', async () => {
    const left = { Path: 'd/2', Error: 'ShareModeConflict', Message: 'open' };
    const answers = [status('Running', 10), refused('Unreachable', 0), status('Running', 20), status('Completed', 30, [left, { Path: 'x', Error: 'NotFound' }])];
    const client = {
      deleteFiles: vi.fn(async () => status('Queued', 0)),
      readFileDelete: vi.fn(async () => {
        const answer = answers.shift();
        if (answer instanceof Error) throw answer;
        return answer;
      }),
    };
    const seen = [];
    const result = await deleteFiles(client, 'shop', folder, [file('d')], { pauseMs: 1, onProgress: (done) => seen.push(done) });
    expect(result).toEqual({ deleted: 30, failed: 1, failures: [left], isStopped: false, error: null });
    expect(seen).toEqual([0, 10, 10, 20, 30]);
  });

  it('stops the delete on the server when asked, and keeps what it answered', async () => {
    const stop = new AbortController();
    const client = {
      deleteFiles: vi.fn(async () => status('Running', 1)),
      cancelFileDelete: vi.fn(async () => status('Running', 5)),
      readFileDelete: vi.fn(async () => status('Cancelled', 6)),
    };
    const wait = deleteFiles(client, 'shop', folder, Array.from({ length: 1500 }, (_, index) => file(`${index}`)), { signal: stop.signal, pauseMs: 20 });
    stop.abort();
    expect(await wait).toMatchObject({ deleted: 6, isStopped: true, error: null });
    expect(client.cancelFileDelete).toHaveBeenCalledTimes(1);
    expect(client.deleteFiles).toHaveBeenCalledTimes(1);
  });

  it('sends more than a call takes in several, and ends at the first that fails', async () => {
    const answers = [status('Completed', 1000), { ...status('Failed', 3), Error: 'disk' }];
    const client = { deleteFiles: vi.fn(async () => answers.shift()) };
    const result = await deleteFiles(client, 'shop', folder, Array.from({ length: 2500 }, (_, index) => file(`${index}`)));
    expect(client.deleteFiles.mock.calls.map((call) => call[1].length)).toEqual([1000, 1000]);
    expect(result.deleted).toBe(1003);
    expect(result.error.message).toBe('disk');
    const gone = await deleteFiles({ deleteFiles: vi.fn(async () => Promise.reject(refused('Forbidden', 403))) }, 'shop', folder, [file('a')]);
    expect(gone.error.errorType).toBe('Forbidden');
  });

  it('asks once for a new folder, however many files go into it', async () => {
    const client = fakeFiles({ up: null });
    client.resolveFilePath.mockImplementation(async () => {
      throw refused('NotFound', 404, { ResolvedPath: 'up' });
    });
    const absent = new Map();
    for (const name of ['new/a', 'new/b', 'new/c/d']) expect((await lookUpTarget(client, 'shop', 'up', name, absent)).path).toBe(`up/${name}`);
    expect(client.resolveFilePath).toHaveBeenCalledTimes(1);
  });
});

// ------------------------------------------------------------------------------------------------ the page

describe('the Files tab', () => {
  it('renames exactly the entry that was chosen, with every space kept', async () => {
    const client = fakeFiles({ ' a.txt': '1', 'a.txt': '2', 'a.txt ': '3' });
    const notify = openFiles(client);
    fireEvent.click((await screen.findAllByRole('button', { name: /^Actions for/ }))[2]);
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Rename' }));
    const field = screen.getByRole('textbox', { name: /^New name for/ });
    expect(field).toHaveValue('a.txt ');
    fireEvent.change(field, { target: { value: ' b  .txt ' } });
    fireEvent.keyDown(field, { key: 'Enter' });
    await waitFor(() => expect(client.calls).toEqual([['rename', 1, 'a.txt ', 1, ' b  .txt ', false]]));
    await waitFor(() => expect(notify).toHaveBeenCalledWith('Renamed a.txt  to  b  .txt .', 'success'));
  });

  it('shows HTML in a name as text', async () => {
    openFiles(fakeFiles({ '<img src=x>.txt': 'x' }));
    expect(await screen.findByText('<img src=x>.txt')).toBeInTheDocument();
    expect(document.querySelector('tbody img')).toBeNull();
  });

  it('asks before it replaces, and does nothing on Cancel', async () => {
    const client = fakeFiles({ a: '1', b: '2' });
    openFiles(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for a' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Rename' }));
    const field = screen.getByRole('textbox', { name: 'New name for a' });
    fireEvent.change(field, { target: { value: 'b' } });
    fireEvent.keyDown(field, { key: 'Enter' });
    const dialog = await screen.findByRole('dialog', { name: 'Replace b?' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(client.calls).toEqual([]);
  });

  it('says what a folder holds before it deletes it', async () => {
    const client = fakeFiles({ 'd/1': 'xx', 'd/in/2': 'x', keep: 'x' });
    openFiles(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for d' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete folder d?' });
    expect(await within(dialog).findByText('2 files and 2 folders, 3 B')).toBeInTheDocument();
    expect(client.calls).toEqual([]);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(client.has('d')).toBe(false));
    expect(client.has('keep')).toBe(true);
  });

  it('shows what could not be deleted, and reads the folder again on Close', async () => {
    const client = fakeFiles({ a: '1' });
    client.deleteFiles.mockResolvedValue(status('Completed', 0, [{ Path: 'a', Error: 'ShareModeConflict', Message: 'open' }]));
    openFiles(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for a' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete a?' });
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Delete' })).toBeEnabled());
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    expect(await within(dialog).findByText(/1 item could not be deleted\./)).toBeInTheDocument();
    expect(dialog.querySelector('.upload-failures')).toHaveTextContent('/a');
    const reads = client.listFolderEntries.mock.calls.length;
    fireEvent.click(within(dialog).getAllByRole('button', { name: 'Close' }).pop());
    await waitFor(() => expect(client.listFolderEntries.mock.calls.length).toBeGreaterThan(reads));
  });

  it('downloads a folder, or what is selected, as a zip', async () => {
    const client = fakeFiles({ 'd/1': 'x', e: 'x' });
    client.openZip = vi.fn(async () => Promise.reject(refused('StaleObject', 404)));
    const notify = openFiles(client, '', { mayDo: (resource, operation) => operation === 'Read' });
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for d' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Download as zip' }));
    await waitFor(() => expect(client.openZip).toHaveBeenCalledWith('shop', [{ ParentId: 1, Name: 'd', ExpectKind: 'Directory' }], expect.anything()));
    await waitFor(() => expect(notify).toHaveBeenCalledWith(expect.stringMatching(/^d\.zip was not downloaded/), 'danger'));
    fireEvent.click(screen.getAllByRole('checkbox')[0]);
    fireEvent.click(await screen.findByRole('button', { name: 'Download as zip' }));
    await waitFor(() => expect(client.openZip.mock.calls[1]?.[1]).toHaveLength(2));
    await waitFor(() => expect(notify).toHaveBeenCalledWith(expect.stringMatching(/^shop\.zip was not downloaded/), 'danger'));
  });

  it('asks for the name when more than a thousand entries go', async () => {
    const tree = Object.fromEntries(Array.from({ length: 1001 }, (_, index) => [`d/${index}`, 'x']));
    openFiles(fakeFiles(tree));
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for d' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    const dialog = await screen.findByRole('dialog', { name: 'Delete folder d?' });
    const word = await within(dialog).findByLabelText('Type d to confirm');
    expect(within(dialog).getByRole('button', { name: 'Delete' })).toBeDisabled();
    fireEvent.change(word, { target: { value: 'd' } });
    expect(within(dialog).getByRole('button', { name: 'Delete' })).toBeEnabled();
  });

  it('leaves out what the caller may not do', async () => {
    openFiles(fakeFiles({ a: '1' }), '', { mayDo: (resource, operation) => operation === 'Read' });
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for a' }));
    const items = (await screen.findAllByRole('menuitem')).map((item) => item.textContent);
    expect(items).toContain('Download');
    for (const item of ['Rename', 'Move', 'Delete']) expect(items).not.toContain(item);
    for (const name of ['New folder', 'Upload files', 'Upload folder']) expect(screen.queryByRole('button', { name })).toBeNull();
    // A row can be selected for a zip download, not for a change.
    fireEvent.click(screen.getAllByRole('checkbox')[0]);
    expect(await screen.findByRole('button', { name: 'Download as zip' })).toBeInTheDocument();
    for (const name of ['Move', 'Delete']) expect(screen.queryByRole('button', { name })).toBeNull();
  });

  it('says why a change was refused and keeps the name that was typed', async () => {
    const client = fakeFiles({ a: '1' });
    client.renameFolderEntry.mockRejectedValue(Object.assign(new Error('Your role does not allow Object:Update.'), { status: 403, errorType: 'Forbidden' }));
    openFiles(client);
    fireEvent.click(await screen.findByRole('button', { name: 'Actions for a' }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Rename' }));
    const field = screen.getByRole('textbox', { name: 'New name for a' });
    fireEvent.change(field, { target: { value: 'b' } });
    fireEvent.keyDown(field, { key: 'Enter' });
    expect(await screen.findByText(/Your role does not allow Object:Update\./)).toBeInTheDocument();
    expect(field).toHaveValue('b');
  });

  it('opens the folder of a file that a link names, with its details', async () => {
    openFiles(fakeFiles({ 'd/a.txt': 'x' }), 'd/a.txt');
    expect(await screen.findByRole('dialog', { name: 'a.txt' })).toBeInTheDocument();
    expect(screen.getByTestId('where')).toHaveTextContent('/data/containers/shop/files?path=d');
  });
});

// ------------------------------------------------------------------------------------------------ containers

describe('saving a zip', () => {
  const body = (...chunks) =>
    new ReadableStream({
      start(controller) {
        for (const chunk of chunks) {
          if (chunk instanceof Error) controller.error(chunk);
          else controller.enqueue(new TextEncoder().encode(chunk));
        }
        if (!(chunks[chunks.length - 1] instanceof Error)) controller.close();
      },
    });
  const pick = () => {
    const written = [];
    const file = { remove: vi.fn(async () => {}), createWritable: async () => new WritableStream({ write: (chunk) => void written.push(new TextDecoder().decode(chunk)) }) };
    vi.stubGlobal('showSaveFilePicker', vi.fn(async () => file));
    return { file, written };
  };

  it('writes into the file that was picked as it arrives', async () => {
    const { file, written } = pick();
    const seen = [];
    expect(await saveZip({ openZip: async () => ({ body: body('PK', 'end') }) }, 'shop', [], 'd.zip', { onProgress: (bytes) => seen.push(bytes) })).toBe(true);
    expect(written).toEqual(['PK', 'end']);
    expect(seen).toEqual([0, 2, 5]);
    expect(file.remove).not.toHaveBeenCalled();
  });

  it('leaves no file behind when it breaks or is refused', async () => {
    const { file } = pick();
    await expect(saveZip({ openZip: async () => Promise.reject(refused('StaleObject', 404)) }, 'shop', [], 'd.zip')).rejects.toMatchObject({ status: 404 });
    expect(file.remove).toHaveBeenCalledTimes(1);
    vi.stubGlobal('showSaveFilePicker', undefined);
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    await expect(saveZip({ openZip: async () => ({ body: body('PK', new Error('cut')) }) }, 'shop', [], 'd.zip')).rejects.toThrow('cut');
    expect(click).not.toHaveBeenCalled();
    click.mockRestore();
  });

  it('asks for nothing when no file is picked', async () => {
    vi.stubGlobal('showSaveFilePicker', vi.fn(async () => Promise.reject(Object.assign(new Error('x'), { name: 'AbortError' }))));
    const client = { openZip: vi.fn() };
    expect(await saveZip(client, 'shop', [], 'd.zip')).toBe(false);
    expect(client.openZip).not.toHaveBeenCalled();
  });
});

describe('a container\u2019s file settings', () => {
  const SETTINGS = { Files: { PieceBytes: 8388608, DefaultUid: 5, DefaultGid: 6, DefaultFileMode: 416, DefaultDirectoryMode: 488 } };

  it('sends only what was chosen', () => {
    const draft = filesDraft(SETTINGS);
    expect(filesRequest(draft)).toEqual({});
    expect(filesRequest({ ...draft, pieceBytes: '1048576', nameCase: 'Insensitive' })).toEqual({ PieceBytes: 1048576, NameCase: 'Insensitive' });
    expect(filesRequest({ ...draft, uid: '1000', touched: true })).toEqual({ DefaultUid: 1000, DefaultGid: 6, DefaultFileMode: 416, DefaultDirectoryMode: 488 });
    expect(isFilesDraftValid({ ...draft, uid: '4294967295' })).toBe(false);
    expect(isFilesDraftValid({ ...draft, fileMode: null })).toBe(false);
  });

  it('creates a container with them and says how to share it', async () => {
    const client = {
      enumerateContainers: vi.fn(async () => ({ items: [], totalCount: 0 })),
      statistics: vi.fn(async () => ({ Containers: [] })),
      serverSettings: vi.fn(async () => SETTINGS),
      listNfsExports: vi.fn(async () => ({ items: [], totalCount: 0 })),
      listSmbShares: vi.fn(async () => ({ items: [], totalCount: 0 })),
      listSmbAccounts: vi.fn(async () => ({ items: [], totalCount: 0 })),
      createContainer: vi.fn(async () => ({})),
    };
    renderWith(client, <ContainersView />);
    fireEvent.click((await screen.findAllByRole('button', { name: 'New container' }))[0]);
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Name'), { target: { value: 'photos' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Files' }));
    expect(within(dialog).getByRole('option', { name: '8 MiB (recommended)' }).selected).toBe(true);
    fireEvent.change(within(dialog).getByLabelText('Chunk size'), { target: { value: '1048576' } });
    fireEvent.click(within(dialog).getByLabelText(/^Case-insensitive/));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(client.createContainer).toHaveBeenCalled());
    expect(client.createContainer.mock.calls[0].slice(-1)[0]).toEqual({ PieceBytes: 1048576, NameCase: 'Insensitive' });
    expect(await screen.findByText('Container photos created. Share it with file clients:')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Export over NFS' })).toHaveAttribute('href', '/files/exports?add=photos');
  });

  it('puts the fields in the request body', async () => {
    const fetchMock = vi.fn(async () => ({ ok: true, status: 201, headers: { get: () => null }, text: async () => '{}' }));
    vi.stubGlobal('fetch', fetchMock);
    const client = new ApiClient('http://node:8000');
    await client.renameFolderEntry('shop', { sourceId: 7, entry: { Name: ' a ' }, name: 'b ' });
    expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ SourceParentId: 7, TargetParentId: 7, Replace: false, SourceName: ' a ', TargetName: 'b ' });
    await client.deleteFiles('shop', [{ ParentId: 7, Name: ' a+b ' }]);
    await client.cancelFileDelete('shop', 'job_1');
    await client.openZip('shop', [{ Path: '' }]);
    expect(fetchMock.mock.calls.slice(1).map(([url, init]) => `${init.method} ${new URL(url).pathname}`)).toEqual([
      'POST /v1.0/containers/shop/fs/delete',
      'DELETE /v1.0/containers/shop/fs/delete/job_1',
      'POST /v1.0/containers/shop/fs/zip',
    ]);
    expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ Entries: [{ ParentId: 7, Name: ' a+b ' }] });
  });
});

// ------------------------------------------------------------------------------------------------ settings and commands

describe('the Files settings', () => {
  const settings = { Files: { PieceBytes: 4194304, InlineMaxBytes: 4096, DefaultFileMode: 420, RenameWorkers: 2 } };

  it('sends what changed, permissions as numbers, and checks the bounds', () => {
    const draft = toFilesDraft(settings);
    expect(draft.DefaultFileMode).toBe('0644');
    expect(filesUpdate(settings, draft)).toEqual({});
    expect(filesUpdate(settings, { ...draft, DefaultFileMode: '0600', PieceBytes: '1048576' })).toEqual({ FilesDefaultFileMode: 384, FilesPieceBytes: 1048576 });
    const errors = validateFilesDraft({ ...draft, PieceBytes: '1', DefaultFileMode: '9', InlineMaxBytes: 'x' }, settings);
    expect(Object.keys(errors).sort()).toEqual(['DefaultFileMode', 'InlineMaxBytes', 'PieceBytes']);
  });

  it('shows only what the controller reports, and saves', async () => {
    const client = { updateServerSettings: vi.fn(async () => ({ ...settings, AppliedLive: ['Files.PieceBytes'], RestartRequired: [] })), clusterSettings: vi.fn(async () => null) };
    renderWith(client, <FilesSettings settings={settings} />);
    expect(screen.queryByLabelText(/^Lock lease/)).toBeNull();
    fireEvent.change(screen.getByLabelText(/^Chunk size/), { target: { value: '8388608' } });
    fireEvent.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(client.updateServerSettings).toHaveBeenCalled());
    expect(client.updateServerSettings.mock.calls[0][0]).toEqual({ FilesPieceBytes: 8388608 });
  });
});

describe('NFS commands', () => {
  const at = { host: 'files.example', name: 'shop' };

  it('mounts each version with the options it needs', () => {
    expect(nfsCommands({ ...at, vers: '4.2' }).linux.mount).toBe('sudo mkdir -p /mnt/shop &&\n  sudo mount -t nfs -o vers=4.2 files.example:/shop /mnt/shop');
    expect(nfsCommands({ ...at, vers: '4.1', port: 12049 }).linux.mount).toContain('-o vers=4.1,port=12049 ');
    expect(nfsCommands({ ...at, vers: '3', mountPort: 12048 }).linux.mount).toContain('-o vers=3,proto=tcp,port=2049,mountport=12048 ');
    expect(nfsCommands({ ...at, vers: '3', hasRpcBind: false }).linux.mount).toContain('mountport=20048,nolock ');
    expect(nfsCommands({ ...at, vers: '4.2', tls: true }).linux.mount).toContain('-o vers=4.2,xprtsec=tls ');
    expect(nfsCommands({ ...at, vers: '4.2' }).linux.fstab).toBe('files.example:/shop  /mnt/shop  nfs  vers=4.2,_netdev  0  0');
    expect(nfsCommands({ ...at, host: 'fd00::1', name: 'a/b', vers: '4.2' }).linux.mount).toContain('[fd00::1]:/a/b /mnt/a-b');
  });

  it('offers macOS and Windows only what their clients can do', () => {
    expect(nfsCommands({ ...at, vers: '4.2' }).macos.mount).toBe('mkdir -p ~/shop &&\n  sudo mount -t nfs -o vers=4 files.example:/shop ~/shop');
    expect(nfsCommands({ ...at, vers: '4.2', versions: ['4.2', '3'] }).macos.isV3).toBe(true);
    expect(nfsCommands({ ...at, vers: '4.2', versions: ['4.2'] })).toMatchObject({ macos: null, windows: null });
    expect(nfsCommands({ ...at, vers: '4.2', tls: true })).toMatchObject({ macos: null, windows: null });
    expect(nfsCommands({ ...at, vers: '4.2' }).windows).toBe('mount -o anon \\\\files.example\\shop Z:');
  });

  it('reads the versions and the address from the settings', () => {
    expect(nfsVersions({ Nfs: { EnableV3: false, EnableV40: true, EnableV41: false, EnableV42: true } })).toEqual(['4.2', '4.0']);
    expect(nfsListener({ Nfs: { Hostname: '*', Port: 2049, RpcBindPort: 0 } }, 'http://node:8000')).toMatchObject({ host: 'node', hasRpcBind: false });
    expect(nfsListener({ Nfs: { Hostname: '10.0.0.9' } }, 'http://node:8000').host).toBe('10.0.0.9');
  });

  it('shows the commands for the export of the link, and says when NFS is off', async () => {
    const client = { listNfsExports: vi.fn(async () => ({ items: [{ Id: '1', Name: 'a', ClientNetworks: ['10.0.0.0/8'], Squash: 'Root', AnonymousUid: 65534 }, { Id: '2', Name: 'b', ClientNetworks: [], RequireTls: true, Squash: 'None' }], totalCount: 2 })) };
    const settings = { Nfs: { Enabled: false, EnableV3: true, EnableV40: true, EnableV41: true, EnableV42: true, Tls: {} } };
    renderWith(client, <NfsConnectCard settings={settings} />, { url: '/?export=b' });
    await waitFor(() => expect(screen.getByLabelText('Export')).toHaveValue('b'));
    expect(screen.getByText(/NFS is off on this controller\./)).toBeInTheDocument();
    // The export requires TLS, which NFSv3 is not offered with.
    expect(within(screen.getByLabelText('Version')).getAllByRole('option').map((option) => option.value)).toEqual(['4.2', '4.1', '4.0']);
    expect(screen.getAllByText(/xprtsec=tls/).length).toBeGreaterThan(0);
    fireEvent.change(screen.getByLabelText('Export'), { target: { value: 'a' } });
    expect(screen.getByText(/Allows clients on 10\.0\.0\.0\/8\./)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'Windows' }));
    expect(screen.getByRole('link', { name: 'Use SMB' })).toBeInTheDocument();
  });

  it('offers to add an export when there is none', async () => {
    renderWith({ listNfsExports: vi.fn(async () => ({ items: [], totalCount: 0 })) }, <NfsConnectCard settings={{ Nfs: { Enabled: true } }} />);
    expect(await screen.findByRole('link', { name: 'Add export' })).toHaveAttribute('href', '/files/exports?add=');
  });
});
