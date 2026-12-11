/**
 * Warden's API Explorer: a full-width operation dropdown at the top, the request card beneath it, and the response
 * card beneath that, with Headers and Body tabs that each carry the copy control.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import ApiExplorerView from '../views/ApiExplorerView.jsx';

const SPEC = {
  paths: {
    '/v1.0/tenants': { get: { summary: 'List tenants', tags: ['Tenants'] } },
    '/v1.0/users': { get: { summary: 'List users', tags: ['Users'] } },
  },
};

const api = {
  openApi: vi.fn(() => Promise.resolve(SPEC)),
  executeRaw: vi.fn(() => Promise.resolve(new Response('[]', { status: 200, headers: { 'content-type': 'application/json', 'x-request-id': 'req-9' } }))),
};

vi.mock('../auth/AuthContext.jsx', () => ({ useAuth: () => ({ api, managementUrl: 'http://127.0.0.1:8100' }) }));

beforeEach(() => i18n.changeLanguage('en'));
afterEach(() => cleanup());

describe('Warden API Explorer', () => {
  it('stacks the dropdown, the request, and the tabbed response', async () => {
    const { container } = render(<ApiExplorerView />);

    const select = await screen.findByRole('combobox', { name: 'Operation' });
    expect(within(select).getAllByRole('group').map((group) => group.getAttribute('label'))).toEqual(['Tenants', 'Users']);
    expect(container.querySelector('.explorer-layout')).toBeNull();

    fireEvent.change(select, { target: { value: 'get:/v1.0/tenants' } });
    expect(screen.getByText(/curl -X GET/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Copy as curl' })).toBeInTheDocument();

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Send request' }));
    });

    const cards = Array.from(container.querySelectorAll('.page > .card'));
    expect(cards).toHaveLength(3);
    expect(cards[0]).toContainElement(select);
    const response = cards[2];
    expect(within(response).getAllByRole('tab').map((tab) => tab.textContent)).toEqual(['Headers', 'Body']);
    expect(within(response).getByRole('tab', { name: 'Body' })).toHaveAttribute('aria-selected', 'true');
    expect(within(within(response).getByRole('tabpanel')).getAllByRole('button', { name: 'Copy' }).length).toBeGreaterThan(0);

    fireEvent.click(within(response).getByRole('tab', { name: 'Headers' }));
    const panel = within(response).getByRole('tabpanel');
    expect(within(panel).getByText('req-9')).toBeInTheDocument();
    expect(within(panel).getByRole('button', { name: 'Copy headers' })).toBeInTheDocument();
  });
});
