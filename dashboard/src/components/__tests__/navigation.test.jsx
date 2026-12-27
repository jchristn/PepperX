/**
 * Sections and tabs: the sidebar's short list, the tab strip inside Data and Node, one URL per tab (so back and
 * bookmarks work), and the redirects that keep the old top-level page URLs working.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import resources from '../../i18n/resources.js';
import App from '../../App.jsx';
import { LEGACY_PATHS, SECTIONS, tabPath } from '../../utils/navigation.js';

const ENDPOINT = 'http://node:8000';

function reply(json) {
  const body = JSON.stringify(json);
  return { ok: true, status: 200, headers: { get: () => null }, text: async () => body };
}

/** Every route answers an empty object, except the node root, which names its mode. */
const nodeFetch = () =>
  vi.fn(async (url) => {
    const path = String(url).replace(ENDPOINT, '');
    if (path === '/' || path === '') return reply({ Name: 'PepperX', Version: '0.3.0', Mode: 'Memory' });
    return reply({});
  });

let navigateTo = null;
function LocationProbe() {
  const location = useLocation();
  navigateTo = useNavigate();
  return <output data-testid="location">{`${location.pathname}${location.search}${location.hash}`}</output>;
}

function renderAt(path) {
  vi.stubGlobal('fetch', nodeFetch());
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
      <LocationProbe />
    </MemoryRouter>,
  );
}

const location = () => screen.getByTestId('location').textContent;

beforeEach(async () => {
  window.localStorage.setItem('pepperx.endpoint', ENDPOINT);
  window.localStorage.setItem('pepperx.setupDismissed', 'true');
  await i18n.changeLanguage('en');
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('sidebar', () => {
  it('lists nine entries, with the grouped pages behind Data, Storage, File sharing, and Controller', async () => {
    renderAt('/');
    await waitFor(() => expect(document.querySelector('.sidebar-nav')).not.toBeNull());
    const nav = document.querySelector('.sidebar-nav');
    const links = within(nav).getAllByRole('link').map((link) => link.textContent);
    expect(links).toEqual(['Home', 'Data', 'Analytics', 'API Explorer', 'Cluster', 'Storage', 'Jobs', 'File sharing', 'Controller']);
  });

  it('keeps an entry active on every tab and detail page under it', async () => {
    renderAt('/data/containers/demo');
    const nav = document.querySelector('.sidebar-nav');
    await waitFor(() => expect(within(nav).getByRole('link', { name: 'Data' })).toHaveClass('is-active'));
    expect(within(nav).getByRole('link', { name: 'Controller' })).not.toHaveClass('is-active');
  });
});

describe('section tabs', () => {
  it('opens the first tab from the section URL and shows every tab as a link', async () => {
    renderAt('/data');
    await waitFor(() => expect(location()).toBe('/data/containers'));
    const tabs = screen.getByRole('navigation', { name: 'Data pages' });
    expect(within(tabs).getAllByRole('link').map((link) => link.getAttribute('href'))).toEqual(SECTIONS.data.tabs.map((tab) => tabPath('data', tab.id)));
    expect(within(tabs).getByRole('link', { name: 'Containers' })).toHaveAttribute('aria-current', 'page');
  });

  it('gives each tab its own URL, so back returns to the previous tab', async () => {
    renderAt('/node/capacity');
    const tabs = await screen.findByRole('navigation', { name: 'Controller pages' });
    fireEvent.click(within(tabs).getByRole('link', { name: 'Connect' }));
    await waitFor(() => expect(location()).toBe('/node/clients'));
    expect(within(tabs).getByRole('link', { name: 'Connect' })).toHaveClass('is-active');
    navigateTo(-1);
    await waitFor(() => expect(location()).toBe('/node/capacity'));
    expect(within(screen.getByRole('navigation', { name: 'Controller pages' })).getByRole('link', { name: 'Capacity' })).toHaveClass('is-active');
  });

  it('keeps the Containers tab active on a container page', async () => {
    renderAt('/data/containers/demo');
    const tabs = await screen.findByRole('navigation', { name: 'Data pages' });
    expect(within(tabs).getByRole('link', { name: 'Containers' })).toHaveClass('is-active');
  });

  it('sends an unknown tab to the section\'s first tab', async () => {
    renderAt('/node/nothing');
    await waitFor(() => expect(location()).toBe('/node/capacity'));
  });
});

describe('old URLs', () => {
  it('maps every page that moved to its tab', () => {
    expect(LEGACY_PATHS).toEqual({
      '/containers': '/data/containers',
      '/objects': '/data/objects',
      '/uploads': '/data/uploads',
      '/search': '/data/search',
      '/query': '/data/query',
      '/backups': '/data/backups',
      '/snapshots': '/data/snapshots',
      '/capacity': '/node/capacity',
      '/clients': '/node/clients',
      '/settings': '/node/settings',
    });
  });

  it.each([
    ['/containers', '/data/containers'],
    ['/objects?container=demo&key=a', '/data/objects?container=demo&key=a'],
    ['/query?container=demo', '/data/query?container=demo'],
    ['/containers/demo?prefix=x', '/data/containers/demo?prefix=x'],
    ['/capacity', '/node/capacity'],
    ['/settings#analytics-settings', '/node/settings#analytics-settings'],
  ])('redirects %s to %s, keeping the query string and hash', async (from, to) => {
    renderAt(from);
    await waitFor(() => expect(location()).toBe(to));
  });
});

describe('catalogs', () => {
  it('names the sections and the tab strip in every locale', () => {
    for (const [locale, { translation }] of Object.entries(resources)) {
      for (const key of ['data', 'cluster', 'storage', 'files', 'node', 'sectionTabs']) expect(translation.nav[key], `${locale} nav.${key}`).toBeTruthy();
      expect(translation.nav.sectionTabs, locale).toContain('{{section}}');
    }
  });
});
