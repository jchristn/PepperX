/**
 * Identifiers carry the shared copy control: table ID columns, the record viewer's ID fields, and a failure's
 * request ID. Names, emails, and secrets that are not identifiers do not.
 */

import React from 'react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import RecordModal from '../components/RecordModal.jsx';
import { FailureState } from '../components/UnavailableState.jsx';
import { credentialsConfig, userRoleMapsConfig } from '../views/admin/resources.jsx';

beforeEach(() => i18n.changeLanguage('en'));
afterEach(() => cleanup());

const ctx = { t: i18n.t.bind(i18n), formatters: { relative: () => '', dateTime: () => '', list: (items) => items.join(', ') }, auth: {} };

function cell(config, key, item) {
  const column = config.columns(ctx).find((entry) => entry.key === key);
  return render(<div>{column.render(item)}</div>);
}

describe('ID columns', () => {
  it('render the ID in code with the copy control', () => {
    const { container } = cell(credentialsConfig, 'accessKey', { accessKey: 'AKIA1234' });
    expect(container.querySelector('code')).toHaveTextContent('AKIA1234');
    expect(screen.getByRole('button', { name: 'Copy' })).toBeInTheDocument();
    cleanup();

    const owner = cell(credentialsConfig, 'userId', { userId: 'usr_1' });
    expect(owner.container.querySelector('code')).toHaveTextContent('usr_1');
    cleanup();

    const role = cell(userRoleMapsConfig, 'roleId', { roleId: 'rol_1' });
    expect(within(role.container).getByRole('button', { name: 'Copy' })).toBeInTheDocument();
  });

  it('show "None" without a copy control when the ID is missing', () => {
    const { container } = cell(credentialsConfig, 'userId', {});
    expect(container.querySelector('button')).toBeNull();
  });
});

describe('RecordModal view', () => {
  it('gives ID fields the copy control and leaves other fields as text', () => {
    render(
      <RecordModal
        open
        mode="view"
        title="Credential"
        record={{ id: 'crd_1', name: 'deploy', userId: 'usr_9' }}
        fields={[
          { name: 'name', labelKey: 'warden.fields.name', type: 'text' },
          { name: 'userId', labelKey: 'warden.fields.ownerUser', type: 'text', mono: true },
        ]}
        onClose={() => {}}
        onSave={() => {}}
      />,
    );
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText('usr_9').tagName).toBe('CODE');
    expect(within(dialog).getByText('deploy').tagName).toBe('DD');
    // The record ID in the header and the owner ID.
    expect(within(dialog).getAllByRole('button', { name: 'Copy' })).toHaveLength(2);
  });
});

describe('FailureState', () => {
  it('shows the request ID with the copy control', () => {
    render(<FailureState error={{ message: 'Nope', requestId: 'req_42' }} />);
    expect(screen.getByText('req_42').tagName).toBe('CODE');
    expect(screen.getByRole('button', { name: 'Copy' })).toBeInTheDocument();
  });
});
