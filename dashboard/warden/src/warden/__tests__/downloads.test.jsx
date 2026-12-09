/**
 * Object downloads in the copied PepperX views: with a client that downloads with its own credentials (the Warden data
 * plane client), the download is a button that calls it, never a plain link that would answer 401.
 */

import React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import { ObjectDetailModal } from '../../components/ObjectModals.jsx';

const DETAIL = { Key: 'docs/report.pdf', ContentLength: 5, ContentType: 'application/pdf', Labels: [], Tags: {} };

function renderModal(client, notify = vi.fn()) {
  i18n.changeLanguage('en');
  return render(
    <AppContext.Provider value={{ client, notify }}>
      <ObjectDetailModal detail={DETAIL} container="media" onClose={() => {}} />
    </AppContext.Provider>,
  );
}

describe('object download in the detail modal', () => {
  it('downloads through the client with its credentials', async () => {
    const downloadObject = vi.fn(async () => 'report.pdf');
    renderModal({ downloadObject, objectUrl: () => 'http://127.0.0.1:8000/unused' });
    const button = screen.getByRole('button', { name: i18n.t('objects.downloadPayload') });
    expect(button.closest('a')).toBeNull();
    fireEvent.click(button);
    expect(downloadObject).toHaveBeenCalledWith('media', 'docs/report.pdf');
  });

  it('reports a refused download', async () => {
    const notify = vi.fn();
    const downloadObject = vi.fn(async () => {
      throw new Error('Not permitted.');
    });
    renderModal({ downloadObject, objectUrl: () => '' }, notify);
    fireEvent.click(screen.getByRole('button', { name: i18n.t('objects.downloadPayload') }));
    await waitFor(() => expect(notify).toHaveBeenCalledWith('Not permitted.', 'danger'));
  });

  it('keeps the plain link for a client without credentialed downloads', () => {
    renderModal({ objectUrl: () => 'http://127.0.0.1:9000/v1.0/containers/media/object?key=x' });
    const link = screen.getByRole('link', { name: i18n.t('objects.downloadPayload') });
    expect(link).toHaveAttribute('href', 'http://127.0.0.1:9000/v1.0/containers/media/object?key=x');
  });
});
