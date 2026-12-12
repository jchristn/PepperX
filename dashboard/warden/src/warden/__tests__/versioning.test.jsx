/**
 * Versioning through Warden (S3_VERSIONING_PLAN.md V15): the data plane context answers `mayDo` from the caller's
 * effective permissions (D3: `Object:Read`, `Object:Update`, `ObjectVersion:Delete`, `Container:Update`), a version
 * downloads with the session headers, and the tenant's capacity shows each container's noncurrent figures.
 */

import React from 'react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext, { useApp } from '../../context/AppContext.jsx';
import AuthContext from '../auth/AuthContext.jsx';
import WardenDataClient from '../api/dataPlaneClient.js';
import { DataPlaneProvider } from '../components/DataPlane.jsx';
import { TenantCapacityView } from '../views/dataPlane/CapacityPage.jsx';

const DATA = 'http://127.0.0.1:8000';

function reply(status, json) {
  const body = json === undefined ? '' : JSON.stringify(json);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => body };
}

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

function Probe() {
  const { mayDo } = useApp();
  const checks = [
    ['Object', 'Read'],
    ['Object', 'Update'],
    ['ObjectVersion', 'Delete'],
    ['Container', 'Update'],
  ];
  return (
    <ul>
      {checks.map(([type, operation]) => (
        <li key={`${type}:${operation}`}>{`${type}:${operation}=${mayDo(type, operation)}`}</li>
      ))}
    </ul>
  );
}

function renderProbe(whoami) {
  vi.stubGlobal('fetch', vi.fn(async () => reply(200, { Name: 'PepperX', Mode: 'Durable' })));
  render(
    <MemoryRouter>
      <AuthContext.Provider value={{ dataUrl: DATA, getToken: () => 'tok', tenantId: 'ten_acme', whoami }}>
        <AppContext.Provider value={{ notify: vi.fn() }}>
          <DataPlaneProvider>
            <Probe />
          </DataPlaneProvider>
        </AppContext.Provider>
      </AuthContext.Provider>
    </MemoryRouter>,
  );
}

describe('versioning permissions on the data plane', () => {
  it('answers each versioning operation from the effective permissions', async () => {
    renderProbe({
      permissions: [
        { type: 'Permit', scope: 'Tenant', resourceTypes: ['Object'], operationTypes: ['Read', 'Update'] },
        { type: 'Permit', scope: 'Tenant', resourceTypes: ['Container'], operationTypes: ['Read'] },
      ],
    });
    expect(await screen.findByText('Object:Read=true')).toBeInTheDocument();
    expect(screen.getByText('Object:Update=true')).toBeInTheDocument();
    expect(screen.getByText('ObjectVersion:Delete=false')).toBeInTheDocument();
    expect(screen.getByText('Container:Update=false')).toBeInTheDocument();
  });

  it('lets a tenant administrator delete versions permanently', async () => {
    renderProbe({ isTenantAdmin: true, permissions: [] });
    expect(await screen.findByText('ObjectVersion:Delete=true')).toBeInTheDocument();
    expect(screen.getByText('Container:Update=true')).toBeInTheDocument();
  });

  it('honors a grant of ObjectVersion:Delete on its own', async () => {
    renderProbe({ permissions: [{ type: 'Permit', scope: 'Tenant', resourceTypes: ['ObjectVersion'], operationTypes: ['Delete'] }] });
    expect(await screen.findByText('ObjectVersion:Delete=true')).toBeInTheDocument();
    expect(screen.getByText('Object:Read=false')).toBeInTheDocument();
  });
});

describe('version downloads and figures', () => {
  it('downloads one version with the session headers', async () => {
    const blob = new Blob(['old']);
    const fetchMock = vi.fn(async () => ({ ok: true, status: 200, headers: { get: () => null }, blob: async () => blob }));
    vi.stubGlobal('fetch', fetchMock);
    URL.createObjectURL = vi.fn(() => 'blob:version');
    URL.revokeObjectURL = vi.fn();
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    const client = new WardenDataClient(DATA, { getToken: () => 'tok', getTenantId: () => 'ten_acme' });
    await client.downloadObject('media', 'a.txt', undefined, { versionId: 'v1' });
    click.mockRestore();
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe(`${DATA}/v1.0/containers/media/object?key=a.txt&versionId=v1`);
    expect(init.headers.Authorization).toBe('Bearer tok');
    await new Promise((resolve) => setTimeout(resolve, 5));
    delete URL.createObjectURL;
    delete URL.revokeObjectURL;
  });

  it("carries each container's versioning figures into the tenant statistics", async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url) => {
        if (url.endsWith('/v1.0/containers/enumerate')) {
          return reply(200, {
            Objects: [{ Name: 'media', VersioningState: 'Enabled', NoncurrentVersionCount: 4, NoncurrentBytes: 4096, DeleteMarkerCount: 1 }],
            TotalRecords: 1,
            EndOfResults: true,
          });
        }
        return reply(200, { Objects: [], TotalRecords: 2, EndOfResults: true });
      }),
    );
    const stats = await new WardenDataClient(DATA, { getToken: () => 'tok' }).tenantStatistics();
    expect(stats.Containers).toEqual([
      { Name: 'media', ObjectCount: 2, TotalBytes: null, VersioningState: 'Enabled', NoncurrentVersionCount: 4, NoncurrentBytes: 4096, DeleteMarkerCount: 1 },
    ]);
  });

  it('shows the noncurrent columns on the tenant capacity when the node reports them', async () => {
    i18n.changeLanguage('en');
    const client = {
      tenantStatistics: vi.fn(async () => ({
        ContainerCount: 1,
        ObjectCount: 2,
        TotalBytes: null,
        StorageFreeBytes: null,
        Containers: [{ Name: 'media', ObjectCount: 2, TotalBytes: null, VersioningState: 'Enabled', NoncurrentVersionCount: 4, NoncurrentBytes: 4096, DeleteMarkerCount: 1 }],
        TenantScoped: true,
      })),
    };
    render(
      <MemoryRouter>
        <AuthContext.Provider value={{ tenantId: 'ten_acme', tenantName: 'acme' }}>
          <AppContext.Provider value={{ client, notify: vi.fn() }}>
            <TenantCapacityView />
          </AppContext.Provider>
        </AuthContext.Provider>
      </MemoryRouter>,
    );
    expect(await screen.findByRole('columnheader', { name: 'Noncurrent versions' })).toBeInTheDocument();
    const row = screen.getAllByRole('row')[1];
    expect(within(row).getByText('4')).toBeInTheDocument();
    expect(within(row).getByText('1')).toBeInTheDocument();
  });
});
