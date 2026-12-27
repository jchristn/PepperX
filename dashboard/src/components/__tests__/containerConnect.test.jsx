/** How to connect to one container: in its details, from its menu, and on the Objects page, for its own shares and exports only. */

import React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import ContainersView from '../../views/ContainersView.jsx';
import ObjectsView from '../../views/ObjectsView.jsx';

const SETTINGS = {
  Protocols: [
    { Name: 'REST', Scheme: 'http', Hostname: '*', Port: 8000, Enabled: true },
    { Name: 'S3', Scheme: 'http', Hostname: '*', Port: 8001, Enabled: true },
    { Name: 'RESP', Scheme: 'redis', Hostname: '*', Port: 6379, PublicPort: 16382, Enabled: true },
    { Name: 'NFS', Scheme: 'nfs', Hostname: '*', Port: 2049, PublicPort: 12049, Enabled: true },
    { Name: 'SMB', Scheme: 'smb', Hostname: '*', Port: 445, PublicPort: 10445, Enabled: true },
  ],
  Smb: { Enable: true, AllowGuest: true, MaxDialect: '3.1.1' },
  Nfs: { Enable: true, Versions: ['4.2', '4.0', '3'] },
};
const TEAM = { Id: 'con_1', Name: 'team', ObjectCount: 2, TotalBytes: 10, Tags: {}, RespDatabaseIndex: 3, CreatedUtc: '2026-12-01T00:00:00Z', LastUpdateUtc: '2026-12-01T00:00:00Z' };
const PLAIN = { ...TEAM, Id: 'con_2', Name: 'plain', RespDatabaseIndex: null };
const SHARES = [{ Id: 'shr_1', Name: 'team-share', ContainerName: 'team', GuestAccess: 'ReadWrite', Accounts: null, ClientNetworks: ['0.0.0.0/0'] }];
const EXPORTS = [{ Id: 'nfx_1', Name: 'team-export', ContainerName: 'team', Squash: 'None', ClientNetworks: ['0.0.0.0/0'] }];
const listOf = (all) => vi.fn(async ({ container } = {}) => {
  const items = container ? all.filter((entry) => entry.ContainerName === container) : all;
  return { items, totalCount: items.length };
});

function show(element, url = '/', path = '/') {
  const client = {
    baseUrl: 'http://10.1.2.3:18200',
    objectUrl: () => '',
    enumerateContainers: vi.fn(async () => ({ items: [TEAM, PLAIN], totalCount: 2 })),
    enumerateObjects: vi.fn(async () => ({ items: [], totalCount: 0 })),
    readContainer: vi.fn(async (name) => (name === 'team' ? TEAM : PLAIN)),
    containerCache: vi.fn(async () => null),
    containerMultipartUploads: vi.fn(async () => ({ Uploads: [] })),
    statistics: vi.fn(async () => ({ Containers: [] })),
    serverSettings: vi.fn(async () => SETTINGS),
    listNfsExports: listOf(EXPORTS),
    listSmbShares: listOf(SHARES),
    listSmbAccounts: vi.fn(async () => ({ items: [], totalCount: 0 })),
  };
  render(
    <AppContext.Provider value={{ client, endpoint: client.baseUrl, notify: vi.fn(), mode: 'Memory' }}>
      <MemoryRouter initialEntries={[url]}>
        <Routes>
          <Route path={path} element={element} />
        </Routes>
      </MemoryRouter>
    </AppContext.Provider>,
  );
  return client;
}

const openMenu = async (name, item) => {
  fireEvent.click(await screen.findByRole('button', { name: `Actions for container ${name}` }));
  fireEvent.click(await screen.findByRole('menuitem', { name: item }));
  return screen.findByRole('dialog');
};

describe('How to connect to a container', () => {
  it('shows its own share, export, and database with the ports clients use, from its menu', async () => {
    const client = show(<ContainersView />);
    const dialog = await openMenu('team', 'How to connect');
    fireEvent.click(await within(dialog).findByRole('tab', { name: 'macOS' }));
    expect(within(dialog).getByText('smb://guest@10.1.2.3:10445/team-share')).toBeInTheDocument();
    expect(client.listSmbShares).toHaveBeenCalledWith({ container: 'team', pageSize: 100 });

    fireEvent.click(within(dialog).getByRole('tab', { name: 'NFS' }));
    expect((await within(dialog).findAllByText(/10\.1\.2\.3:\/team-export/)).length).toBeGreaterThan(0);
    expect(client.listNfsExports).toHaveBeenCalledWith({ container: 'team', maxResults: 1000 });
    fireEvent.click(within(dialog).getByRole('tab', { name: 'Windows' }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Use SMB' }));
    expect(within(dialog).getByRole('tab', { name: 'SMB' })).toHaveAttribute('aria-selected', 'true');

    fireEvent.click(within(dialog).getByRole('tab', { name: 'Redis' }));
    expect(within(dialog).getByText('redis-cli -h 10.1.2.3 -p 16382 -n 3')).toBeInTheDocument();
  });

  it('offers to share a container that is not shared', async () => {
    show(<ContainersView />);
    const dialog = await openMenu('plain', 'How to connect');
    expect(await within(dialog).findByText('This container is not shared over SMB yet.')).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: /Add share/ })).toHaveAttribute('href', '/files/shares?add=plain');
    fireEvent.click(within(dialog).getByRole('tab', { name: 'NFS' }));
    expect(await within(dialog).findByText('This container is not exported over NFS yet.')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('tab', { name: 'Redis' }));
    expect(within(dialog).getByText(/has no Redis database index/)).toBeInTheDocument();
  });

  it('is part of the details, which fill the window', async () => {
    show(<ContainersView />);
    const dialog = await openMenu('team', 'View');
    expect(dialog).toHaveClass('modal-full');
    expect(within(dialog).getByRole('heading', { name: 'How to connect' })).toBeInTheDocument();
    expect(await within(dialog).findByRole('tab', { name: 'macOS' })).toBeInTheDocument();
  });

  it('keeps an edit while another section is open, and Save opens the section of a field it refuses', async () => {
    show(<ContainersView />);
    const dialog = await openMenu('team', 'Edit');
    expect(within(dialog).getByRole('tab', { name: 'Settings' })).toHaveAttribute('aria-selected', 'true');
    const expiry = within(dialog).getByLabelText('Multipart upload expiry (days)');
    fireEvent.change(expiry, { target: { value: '9999' } });
    fireEvent.click(within(dialog).getByRole('tab', { name: 'Uploads' }));
    expect(expiry).not.toBeVisible();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(within(dialog).getByRole('tab', { name: 'Settings' })).toHaveAttribute('aria-selected', 'true');
    expect(expiry).toBeVisible();
    expect(expiry).toHaveValue(9999);
  });

  it('opens from the Objects page', async () => {
    show(<ObjectsView />, '/data/containers/team', '/data/containers/:container');
    fireEvent.click(await screen.findByRole('button', { name: 'How to connect' }));
    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(within(dialog).getByRole('tab', { name: 'macOS' })).toBeInTheDocument());
  });
});
