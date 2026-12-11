/**
 * API Explorer layout: the operation dropdown at the top, the request card beneath it, the response card beneath
 * that, and the response in Headers and Body tabs, each with the copy control.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import ResponseTabs, { headersText } from '../ResponseTabs.jsx';

const SPEC = {
  paths: {
    '/v1.0/containers': { get: { summary: 'List containers', tags: ['Containers'] } },
    '/v1.0/containers/{container}': { delete: { summary: 'Delete a container', tags: ['Containers'], parameters: [{ name: 'container', in: 'path' }] } },
  },
};

const client = {
  openApiSpec: vi.fn(() => Promise.resolve(SPEC)),
  enumerateContainers: vi.fn(() => Promise.resolve({ items: [] })),
  executeExplorer: vi.fn(() =>
    Promise.resolve(new Response('{"Name":"alpha"}', { status: 200, headers: { 'content-type': 'application/json', 'x-request-id': 'req-1' } })),
  ),
};

vi.mock('@context/AppContext.jsx', () => ({ useApp: () => ({ client, endpoint: 'http://127.0.0.1:8000' }) }));

beforeEach(() => i18n.changeLanguage('en'));
afterEach(() => cleanup());

describe('ResponseTabs', () => {
  it('has Headers and Body tabs, opens on Body, and offers a copy control in each', () => {
    render(<ResponseTabs headers={{ 'content-type': 'text/plain', 'x-request-id': 'abc' }} body="hello" contentType="text/plain" />);

    const tabs = screen.getAllByRole('tab');
    expect(tabs.map((tab) => tab.textContent)).toEqual(['Headers', 'Body']);
    expect(screen.getByRole('tab', { name: 'Body' })).toHaveAttribute('aria-selected', 'true');
    const bodyPanel = screen.getByRole('tabpanel');
    expect(within(bodyPanel).getByText('hello')).toBeInTheDocument();
    expect(within(bodyPanel).getByRole('button', { name: 'Copy' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'Headers' }));
    const headersPanel = screen.getByRole('tabpanel');
    expect(within(headersPanel).getByText('x-request-id')).toBeInTheDocument();
    expect(within(headersPanel).getByRole('button', { name: 'Copy headers' })).toBeInTheDocument();
  });

  it('copies headers as Name: value lines', () => {
    expect(headersText({ a: '1', 'x-b': 'two' })).toBe('a: 1\nx-b: two');
  });
});

describe('ApiExplorerView', () => {
  it('stacks the operation dropdown, the request card, and the response card', async () => {
    const { default: ApiExplorerView } = await import('../../views/ApiExplorerView.jsx');
    const { container } = render(<ApiExplorerView />);

    const select = await screen.findByRole('combobox', { name: 'Operations' });
    expect(select).toHaveClass('explorer-operation-select');
    fireEvent.change(select, { target: { value: 'get:/v1.0/containers' } });

    // The credential is part of the request card, not a card between the dropdown and the request.
    expect(screen.getByLabelText('Type')).toBeInTheDocument();
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Execute' }));
    });

    const cards = Array.from(container.querySelectorAll('.page > .card'));
    expect(cards).toHaveLength(3);
    expect(cards[0]).toContainElement(select);
    expect(cards[1]).toContainElement(screen.getByLabelText('Type'));
    expect(within(cards[2]).getAllByRole('tab').map((tab) => tab.textContent)).toEqual(['Headers', 'Body']);
  });
});
