/**
 * The W16.6 pages that were "later": Backups, Analytics, Capacity, Clients, and Node settings. Each renders a copied
 * PepperX view (or Warden's own tenant view) with a stub client in `AppContext`, as the data plane provider would.
 */

import React from 'react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import { NOT_SUPPORTED_IN_MODE, WardenBackupsView, probeBackups } from '../views/dataPlane/BackupsPage.jsx';

afterEach(() => cleanup());

function notSupported() {
  const error = new Error('Backups are not supported in Memory mode.');
  error.status = 409;
  error.errorType = NOT_SUPPORTED_IN_MODE;
  return error;
}

function renderWith(value, element, path = '/dashboard/backups') {
  i18n.changeLanguage('en');
  return render(
    <MemoryRouter initialEntries={[path]}>
      <AppContext.Provider value={{ notify: vi.fn(), ...value }}>{element}</AppContext.Provider>
    </MemoryRouter>,
  );
}

describe('Backups', () => {
  it("shows a Memory-mode node's NotSupportedInMode answer, code and message", async () => {
    const client = { tenantScoped: true, listBackups: vi.fn(async () => Promise.reject(notSupported())) };
    renderWith({ client, mode: 'Memory', serverInfo: { Mode: 'Memory' } }, <WardenBackupsView />);
    expect(await screen.findByText(i18n.t('warden.backups.notSupportedTitle'))).toBeInTheDocument();
    expect(screen.getByText('409 NotSupportedInMode')).toBeInTheDocument();
    expect(screen.getByText('Backups are not supported in Memory mode.')).toBeInTheDocument();
    expect(client.listBackups).toHaveBeenCalledWith({ maxResults: 1 });
  });

  it('treats another failure as supported, so the copied view reports it', async () => {
    const denied = Object.assign(new Error('denied'), { status: 403, errorType: 'AuthorizationDenied' });
    expect(await probeBackups({ listBackups: async () => Promise.reject(denied) })).toEqual({ supported: true });
    expect(await probeBackups({ listBackups: async () => ({ items: [] }) })).toEqual({ supported: true });
  });

  it("lists the tenant's backups and offers only the tenant's containers, never the whole node", async () => {
    const client = {
      tenantScoped: true,
      listBackups: vi.fn(async () => ({ items: [{ Id: 'bkp_1', Name: 'nightly', Scope: 'Container', ContainerName: 'media', State: 'Completed', ObjectCount: 3, TotalBytes: 30, CreatedUtc: '2026-12-09T00:00:00Z' }], totalCount: 1, endOfResults: true })),
      statistics: vi.fn(async () => ({ ContainerCount: 1, TenantScoped: true })),
      enumerateContainers: vi.fn(async () => ({ items: [{ Id: 'wct_1', Name: 'media' }, { Id: 'wct_2', Name: 'logs' }] })),
      createBackup: vi.fn(async () => ({ Id: 'bkp_2', Name: '', State: 'Completed' })),
    };
    renderWith({ client, mode: 'Durable', serverInfo: { Mode: 'Durable' } }, <WardenBackupsView />);
    expect(await screen.findByText('nightly')).toBeInTheDocument();
    await waitFor(() => expect(client.enumerateContainers).toHaveBeenCalled());
    fireEvent.click(screen.getAllByRole('button', { name: i18n.t('backups.create') })[0]);
    const scope = await screen.findByLabelText(i18n.t('backups.scope'));
    const options = [...scope.querySelectorAll('option')].map((option) => option.textContent);
    expect(options).not.toContain(i18n.t('backups.scopeNode'));
    expect(options).toEqual([i18n.t('backups.scopeContainer', { container: 'media' }), i18n.t('backups.scopeContainer', { container: 'logs' })]);
    const buttons = screen.getAllByRole('button', { name: i18n.t('backups.create') });
    fireEvent.click(buttons[buttons.length - 1]);
    await waitFor(() => expect(client.createBackup).toHaveBeenCalledWith({ name: '', container: 'media', retentionDays: '', includeVersions: false }, { async: true }));
  });

  it('still offers a whole-node backup to a node-scoped client (PepperX behavior)', async () => {
    const client = {
      tenantScoped: false,
      listBackups: vi.fn(async () => ({ items: [], totalCount: 0, endOfResults: true })),
      statistics: vi.fn(async () => ({})),
      enumerateContainers: vi.fn(async () => ({ items: [{ Id: 'c1', Name: 'media' }] })),
    };
    renderWith({ client, mode: 'Durable', serverInfo: { Mode: 'Durable' } }, <WardenBackupsView />);
    await waitFor(() => expect(client.listBackups).toHaveBeenCalled());
    fireEvent.click(screen.getAllByRole('button', { name: i18n.t('backups.create') })[0]);
    const scope = await screen.findByLabelText(i18n.t('backups.scope'));
    expect([...scope.querySelectorAll('option')].map((option) => option.textContent)).toContain(i18n.t('backups.scopeNode'));
  });
});
