/** Lua scripts in the node dashboard: the editor, the console, the settings section, the library list, and the translations. */

import React from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import { ApiError } from '../../utils/api.js';
import { SCRIPTING_FIELDS, buildScriptCall, linesToList, scriptingUpdate, toScriptingDraft, validateScriptingDraft } from '../../utils/scripts.js';
import { SCRIPT_BODIES, exampleBody } from '../../views/ApiExplorerView.jsx';
import CommandConsole, { toCommandRequest } from '../values/CommandConsole.jsx';
import ScriptEditor from '../values/ScriptEditor.jsx';
import ScriptingSettings from '../ScriptingSettings.jsx';
import FunctionLibraries from '../FunctionLibraries.jsx';

const locales = import.meta.glob('../../i18n/*.json', { eager: true, import: 'default' });

const scripting = (changes = {}) => ({
  Enabled: true,
  BusyReplyThresholdMs: 5000,
  MaxDurationMs: 30000,
  MaxMemoryBytes: 67108864,
  MaxTotalMemoryBytes: 536870912,
  MaxConcurrent: 0,
  MaxCommandsPerScript: 100000,
  MaxScriptBytes: 1048576,
  MaxReplyDepth: 128,
  MaxCachedScripts: 500,
  MaxCacheBytes: 67108864,
  AllowOnCommandInterface: true,
  AllowOnMcp: false,
  SharedPathEnabled: false,
  FunctionDirectory: '',
  ...changes,
});

const libraries = { Enabled: true, Libraries: [{ Name: 'counters', Engine: 'LUA', SizeBytes: 120, Functions: [{ Name: 'bump', Description: 'Add', Flags: ['no-writes'] }] }] };

function renderWith(element, client = {}) {
  const full = {
    serverSettings: vi.fn(async () => ({ Scripting: scripting() })),
    functionLibraries: vi.fn(async ({ withCode } = {}) => (withCode ? { ...libraries, Libraries: [{ ...libraries.Libraries[0], Code: '#!lua name=counters' }] } : libraries)),
    command: vi.fn(async () => ({ Reply: ['visits', 6] })),
    ...client,
  };
  const notify = vi.fn();
  render(
    <AppContext.Provider value={{ client: full, notify, mode: 'Memory' }}>
      <MemoryRouter>{element}</MemoryRouter>
    </AppContext.Provider>,
  );
  return { client: full, notify };
}

const refuse = () => Promise.reject(new ApiError(400, 'CommandNotAllowed', 'EVAL is not allowed on the command interface: scripts run only over RESP.'));

afterEach(() => window.localStorage.clear());

describe('script calls', () => {
  it('puts the number of keys before the keys and takes lines as they are', () => {
    expect(linesToList('a\r\n\n b \n\n')).toEqual(['a', '', ' b ']);
    expect(linesToList('')).toEqual([]);
    expect(buildScriptCall({ kind: 'script', target: 'return 1', keys: 'a\nb', args: '7' })).toEqual({ command: 'EVAL', args: ['return 1', 2, 'a', 'b', '7'] });
    expect(buildScriptCall({ kind: 'function', target: 'bump', readOnly: true })).toEqual({ command: 'FCALL_RO', args: ['bump', 0] });
  });

  it('never sends a key with a script typed in the console, also when the console is bound to an object', () => {
    for (const command of ['EVAL', 'eval_ro', 'EVALSHA', 'EVALSHA_RO', 'FCALL', 'FCALL_RO', 'SCRIPT', 'FUNCTION']) {
      expect(toCommandRequest(`${command} "return 1" 0`, 'k')).toEqual({ command, key: null, args: ['return 1', '0'] });
    }
    expect(toCommandRequest('EVALUATE k').key).toBe('k');
  });

  it('offers a script body for both command routes in the API explorer', () => {
    for (const path of ['command', 'transaction']) {
      const body = exampleBody({ method: 'POST', path: `/v1.0/containers/{container}/${path}` }, SCRIPT_BODIES);
      expect(JSON.parse(body)).toBeTruthy();
      expect(body).toContain('EVAL');
    }
  });
});

describe('ScriptEditor', () => {
  it('runs a multi-line script with keys and arguments and shows the reply', async () => {
    const { client } = renderWith(<ScriptEditor container="demo" />);
    const source = screen.getByLabelText('Script');
    expect(source.tagName).toBe('TEXTAREA');
    fireEvent.change(source, { target: { value: 'local a = 1\nreturn a' } });
    fireEvent.change(screen.getByLabelText('Keys'), { target: { value: 'k1\nk2' } });
    fireEvent.change(screen.getByLabelText('Arguments'), { target: { value: 'x' } });
    fireEvent.keyDown(source, { key: 'Enter' });
    expect(client.command).not.toHaveBeenCalled();
    fireEvent.keyDown(source, { key: 'Enter', ctrlKey: true });
    await waitFor(() => expect(client.command).toHaveBeenCalledWith('demo', null, 'EVAL', ['local a = 1\nreturn a', 2, 'k1', 'k2', 'x']));
    expect(await screen.findByText(/visits/, { selector: '.script-result *' })).toBeInTheDocument();
    expect(screen.queryByText(/does not run scripts from the dashboard/)).toBeNull();
  });

  it('calls a function read-only and offers the names of the node', async () => {
    const { client } = renderWith(<ScriptEditor container="demo" />);
    fireEvent.change(screen.getByLabelText('Run'), { target: { value: 'function' } });
    await waitFor(() => expect(document.querySelector('#script-functions option')).toHaveValue('bump'));
    expect(screen.getByRole('button', { name: 'Run script' })).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Function'), { target: { value: 'bump' } });
    fireEvent.click(screen.getByLabelText('Read-only (refuses writes)'));
    fireEvent.click(screen.getByRole('button', { name: 'Run script' }));
    await waitFor(() => expect(client.command).toHaveBeenCalledWith('demo', null, 'FCALL_RO', ['bump', 1, 'visits', '1']));
  });

  it('says where to allow scripts, before and after a refusal', async () => {
    renderWith(<ScriptEditor container="demo" />, { serverSettings: async () => ({ Scripting: scripting({ AllowOnCommandInterface: false }) }), command: refuse });
    expect(await screen.findByText(/does not run scripts from the dashboard/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Settings' })).toHaveAttribute('href', '/node/settings');
    fireEvent.click(screen.getByRole('button', { name: 'Run script' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('not allowed on the command interface');
  });

  it('links a refused script in the console to the settings, and no other refusal', async () => {
    renderWith(<CommandConsole container="demo" />, { command: refuse });
    const input = screen.getByLabelText('Command');
    fireEvent.change(input, { target: { value: 'EVAL "return 1" 0' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(await screen.findByRole('link', { name: 'Allow scripts in Settings' })).toBeInTheDocument();
    fireEvent.change(input, { target: { value: 'PING' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(screen.getAllByRole('alert')).toHaveLength(2));
    expect(screen.getAllByRole('link')).toHaveLength(1);
  });
});

describe('ScriptingSettings', () => {
  it('sends only what changed, warns, and reports live and restart', async () => {
    const onSaved = vi.fn();
    const result = { Scripting: scripting(), AppliedLive: ['Resp.Scripting.AllowOnCommandInterface'], RestartRequired: ['Resp.Scripting.Enabled'] };
    const updateServerSettings = vi.fn(async () => result);
    renderWith(<ScriptingSettings settings={{ Scripting: scripting({ AllowOnCommandInterface: false, FunctionDirectory: '/functions' }) }} onSaved={onSaved} />, { updateServerSettings });
    expect(screen.getByText('/functions')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    fireEvent.click(screen.getByLabelText('Allow on REST and WebSockets'));
    expect(screen.getByRole('alert')).toHaveTextContent('can then run code');
    fireEvent.click(screen.getByLabelText('Run scripts'));
    fireEvent.change(document.getElementById('scripting-MaxDurationMs'), { target: { value: '1000' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateServerSettings).toHaveBeenCalledWith({ ScriptingEnabled: false, ScriptingAllowOnCommandInterface: true, ScriptingMaxDurationMs: 1000 }));
    expect(await screen.findByText(/Resp.Scripting.AllowOnCommandInterface/)).toBeInTheDocument();
    expect(onSaved).toHaveBeenCalledWith(result);
  });

  it('validates ranges and the limits that depend on each other', () => {
    const draft = toScriptingDraft({ Scripting: scripting() });
    expect(Object.keys(draft)).toHaveLength(SCRIPTING_FIELDS.length);
    expect(validateScriptingDraft(draft)).toEqual({});
    expect(scriptingUpdate({ Scripting: scripting() }, draft)).toEqual({});
    expect(Object.keys(validateScriptingDraft({ ...draft, MaxReplyDepth: '0', MaxConcurrent: '1.5', MaxScriptBytes: '' }))).toEqual(['MaxConcurrent', 'MaxScriptBytes', 'MaxReplyDepth']);
    expect(validateScriptingDraft({ ...draft, MaxTotalMemoryBytes: '1048576' }).MaxTotalMemoryBytes.params.min).toBe(67108864);
    expect(validateScriptingDraft({ ...draft, MaxScriptBytes: '67108864', MaxCacheBytes: '1048576' }).MaxCacheBytes.params.min).toBe(67108864);
    expect(toScriptingDraft({})).toBeNull();
  });
});

describe('FunctionLibraries', () => {
  it('lists libraries read-only and shows the source on request', async () => {
    const { client } = renderWith(<FunctionLibraries />);
    expect(await screen.findByText('counters')).toBeInTheDocument();
    expect(screen.getByText('bump')).toBeInTheDocument();
    expect(client.functionLibraries).toHaveBeenCalledTimes(1);
    expect(screen.getAllByRole('button').map((button) => button.textContent)).not.toContain('Delete');
    fireEvent.click(screen.getByRole('button', { name: 'View source' }));
    expect(await within(await screen.findByRole('dialog')).findByText('#!lua name=counters')).toBeInTheDocument();
    expect(client.functionLibraries).toHaveBeenLastCalledWith({ withCode: true });
  });

  it('shows nothing on a node without the route', async () => {
    const functionLibraries = vi.fn(() => Promise.reject(new ApiError(404, 'NotFound', 'No matching route.')));
    renderWith(<FunctionLibraries />, { functionLibraries });
    await waitFor(() => expect(screen.queryByText('Function libraries')).toBeNull());
  });
});

describe('translations', () => {
  it('have every script text in all six languages', () => {
    const files = Object.entries(locales);
    expect(files).toHaveLength(6);
    const english = locales['../../i18n/en.json'];
    for (const [file, texts] of files) {
      for (const section of [texts.scripts, texts.settings.scriptingField, texts.settings.scriptingHint]) {
        expect(Object.values(section).every((text) => text.trim().length > 0), file).toBe(true);
      }
      expect(Object.keys(texts.scripts), file).toEqual(Object.keys(english.scripts));
      for (const field of SCRIPTING_FIELDS) {
        expect(texts.settings.scriptingField[field.name], `${file} ${field.name}`).toBeTruthy();
        expect(texts.settings.scriptingHint[field.name], `${file} ${field.name}`).toBeTruthy();
      }
      if (file.endsWith('en.json')) continue;
      expect(texts.scripts.notAllowed, file).not.toBe(english.scripts.notAllowed);
    }
  });
});
