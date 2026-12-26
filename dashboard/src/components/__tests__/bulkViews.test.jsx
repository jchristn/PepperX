/**
 * Multi-delete on the Containers and Objects pages: row-by-row deletes through the client, the typed count for
 * containers that hold objects, the empty key left unselectable, and a caller who may not delete.
 */

import React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import ContainersView from '../../views/ContainersView.jsx';
import ObjectsView from '../../views/ObjectsView.jsx';

function containersClient(containers) {
  let list = [...containers];
  return {
    enumerateContainers: vi.fn(async () => ({ items: list, totalCount: list.length })),
    statistics: vi.fn(async () => ({ ContainerCount: list.length, ObjectCount: 0, TotalBytes: 0, Containers: [] })),
    serverSettings: vi.fn(async () => ({})),
    listNfsExports: vi.fn(async () => ({ items: [], totalCount: 0 })),
    listSmbShares: vi.fn(async () => ({ items: [], totalCount: 0 })),
    listSmbAccounts: vi.fn(async () => ({ items: [], totalCount: 0 })),
    deleteContainer: vi.fn(async (name) => {
      if (name === 'locked') throw new Error('Container is in use.');
      list = list.filter((entry) => entry.Name !== name);
    }),
  };
}

function renderWith(client, element, { path = '/', url = '/', extra = {} } = {}) {
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client, notify, mode: 'Memory', ...extra }}>
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route path={path} element={element} />
        </Routes>
      </MemoryRouter>
    </AppContext.Provider>,
  );
  return notify;
}

const container = (name, objects = 0) => ({ Id: `id-${name}`, Name: name, ObjectCount: objects, TotalBytes: 0, Tags: {}, CreatedUtc: '2026-12-01T00:00:00Z' });

describe('Containers multi-delete', () => {
  it('deletes the selected containers one by one and reports the one that failed', async () => {
    const client = containersClient([container('alpha'), container('beta', 3), container('locked')]);
    const notify = renderWith(client, <ContainersView />);

    await screen.findByText('alpha');
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    expect(screen.getByText('3 selected')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Delete selected' }));

    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText('Delete the selected records (3)? This cannot be undone.')).toBeInTheDocument();
    expect(within(dialog).getByText('Selected containers that hold objects: 1. Their objects are deleted with them.')).toBeInTheDocument();
    const confirm = within(dialog).getByRole('button', { name: 'Delete selected' });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Type 3 to confirm'), { target: { value: '3' } });
    fireEvent.click(confirm);

    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('locked')).toBeInTheDocument();
    expect(within(alert).getByText('Container is in use.')).toBeInTheDocument();
    expect(client.deleteContainer).toHaveBeenCalledWith('alpha', false);
    expect(client.deleteContainer).toHaveBeenCalledWith('beta', true);
    await waitFor(() => expect(screen.queryByText('alpha')).not.toBeInTheDocument());
    expect(screen.getByRole('checkbox', { name: 'Select locked' })).toBeChecked();
    expect(notify).toHaveBeenCalledWith('Records deleted: 2.', 'warning');
  });

  it('draws no checkboxes when the data plane says the caller may not delete containers', async () => {
    const client = containersClient([container('alpha')]);
    renderWith(client, <ContainersView />, { extra: { mayDelete: () => false } });
    await screen.findByText('alpha');
    expect(screen.queryByRole('checkbox', { name: 'Select alpha' })).not.toBeInTheDocument();
  });
});

describe('Objects multi-delete', () => {
  it('deletes the selected objects and leaves the empty key unselectable', async () => {
    const objects = [
      { Key: 'one', ValueType: 'String', SizeBytes: 1, CreatedUtc: '2026-12-01T00:00:00Z' },
      { Key: '', ValueType: 'String', SizeBytes: 1, CreatedUtc: '2026-12-01T00:00:00Z' },
    ];
    const client = {
      enumerateContainers: vi.fn(async () => ({ items: [container('box')], totalCount: 1 })),
      enumerateObjects: vi.fn(async () => ({ items: objects, totalCount: objects.length })),
      statistics: vi.fn(async () => ({ Containers: [] })),
      deleteObject: vi.fn(async () => {}),
    };
    renderWith(client, <ObjectsView />, { path: '/data/containers/:container', url: '/data/containers/box' });

    await screen.findByRole('checkbox', { name: 'Select one' });
    const disabled = screen.getAllByRole('checkbox').find((box) => box.disabled);
    expect(disabled).toBeTruthy();
    expect(disabled.getAttribute('title')).toMatch(/empty key/i);

    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    expect(screen.getByText('1 selected')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Delete selected' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete selected' }));

    await waitFor(() => expect(client.deleteObject).toHaveBeenCalledTimes(1));
    expect(client.deleteObject.mock.calls[0][0]).toBe('box');
  });
});
