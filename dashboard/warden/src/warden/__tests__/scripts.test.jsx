/** Lua scripts on Warden's data pages: what a caller without node access sees, and which routes it never calls. */

import React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import { ApiError } from '../../utils/api.js';
import CommandConsole from '../../components/values/CommandConsole.jsx';
import ScriptEditor from '../../components/values/ScriptEditor.jsx';
import QueryView from '../../views/QueryView.jsx';

const REFUSED = /Warden or the controller refused the script/;
const locales = import.meta.glob('../../i18n/warden/*.json', { eager: true, import: 'default' });
const denied = () => Promise.reject(new ApiError(403, 'AuthorizationDenied', 'Access denied.'));

function renderWarden(element, { systemAdmin = false, command = denied, context = {} } = {}) {
  const client = {
    systemAdmin,
    serverSettings: vi.fn(async () => ({ Scripting: { Enabled: true, AllowOnCommandInterface: false } })),
    functionLibraries: vi.fn(async () => ({ Libraries: [] })),
    enumerateContainers: vi.fn(async () => ({ items: [{ Name: 'demo' }], totalCount: 1 })),
    listIndexes: vi.fn(async () => []),
    command: vi.fn(command),
  };
  render(
    <AppContext.Provider value={{ client, notify: vi.fn(), mode: 'Memory', warden: true, ...context }}>
      <MemoryRouter initialEntries={['/dashboard/data/query?container=demo']}>{element}</MemoryRouter>
    </AppContext.Provider>,
  );
  return client;
}

describe('scripts through Warden', () => {
  it('explains a refusal to a tenant without asking for node settings or libraries', async () => {
    const client = renderWarden(<ScriptEditor container="demo" />);
    expect(screen.queryByText(REFUSED)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Run script' }));
    expect(await screen.findByText(REFUSED)).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('Access denied.');
    expect(screen.queryByRole('link')).toBeNull();
    expect(client.serverSettings).not.toHaveBeenCalled();
    expect(client.functionLibraries).not.toHaveBeenCalled();
  });

  it('tells a system administrator beforehand and links the node settings', async () => {
    const client = renderWarden(<ScriptEditor container="demo" />, { systemAdmin: true });
    expect(await screen.findByText(REFUSED)).toBeInTheDocument();
    expect(screen.getByRole('link')).toHaveAttribute('href', '/node/settings');
    expect(client.functionLibraries).not.toHaveBeenCalled();
  });

  it('explains a refused script in the console, with the link for system administrators only', async () => {
    renderWarden(<CommandConsole container="demo" />);
    const input = screen.getByLabelText('Command');
    fireEvent.change(input, { target: { value: 'EVAL "return 1" 0' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(await screen.findByText(REFUSED)).toBeInTheDocument();
    expect(screen.queryByRole('link')).toBeNull();
    fireEvent.change(input, { target: { value: 'GET k' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(screen.getAllByRole('alert')).toHaveLength(2));
    expect(screen.getAllByText(REFUSED)).toHaveLength(1);
  });

  it('shows the editor only to callers whose permissions include scripts', async () => {
    const mayDo = vi.fn((resource) => resource !== 'Script');
    renderWarden(<QueryView />, { context: { mayDo } });
    await waitFor(() => expect(mayDo).toHaveBeenCalledWith('Script', 'Read'));
    expect(screen.queryByRole('button', { name: 'Run script' })).toBeNull();
  });

  it('shows the editor to a caller with the permission', async () => {
    renderWarden(<QueryView />, { context: { mayDo: () => true } });
    expect(await screen.findByRole('button', { name: 'Run script' })).toBeInTheDocument();
  });

  it('has the texts in all six languages', () => {
    const files = Object.entries(locales);
    expect(files).toHaveLength(6);
    for (const [file, texts] of files) {
      expect(texts.scripts?.notAllowed, file).toContain('AllowOnCommandInterface');
      expect(texts.settings.sectionHelp.scripting, file).toContain('WebSocket');
      expect(texts.settings.sectionHelp.scripting, file).toContain('AllowOnCommandInterface');
    }
  });
});
