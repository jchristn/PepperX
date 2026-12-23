/**
 * File attributes in the copied object detail (FILE_PROTOCOLS_PLAN.md FP1.6): shown read-only when the metadata carries
 * a FileAttributes block, absent otherwise, and translated.
 */

import React from 'react';
import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import i18n from '../../i18n/index.js';
import AppContext from '../../context/AppContext.jsx';
import { ObjectDetailModal } from '../../components/ObjectModals.jsx';

const DETAIL = { Key: 'docs/report.pdf', ContentLength: 5, ContentType: 'application/pdf', Labels: [], Tags: {} };
const ATTRIBUTES = { ObjectId: 4182, Kind: 'File', Mode: '0644', Uid: 1000, Gid: 1000, ModifiedUtc: '2026-12-23T10:14:02Z' };

function renderModal(detail, language = 'en') {
  i18n.changeLanguage(language);
  return render(
    <AppContext.Provider value={{ client: { objectUrl: () => '#', downloadObject: vi.fn() }, notify: vi.fn() }}>
      <ObjectDetailModal detail={detail} container="media" onClose={() => {}} />
    </AppContext.Provider>,
  );
}

describe('file attributes in the object detail', () => {
  it('shows the object ID, mode, owner, group, and modified time', () => {
    renderModal({ ...DETAIL, FileAttributes: ATTRIBUTES });
    expect(screen.getByRole('heading', { name: i18n.t('fileAttributes.section') })).toBeInTheDocument();
    expect(screen.getByText(i18n.t('fileAttributes.objectId')).nextElementSibling).toHaveTextContent('4182');
    expect(screen.getByText(i18n.t('fileAttributes.mode')).nextElementSibling).toHaveTextContent('0644');
    expect(screen.getByText(i18n.t('fileAttributes.owner')).nextElementSibling).toHaveTextContent('1000');
    expect(screen.getByText(i18n.t('fileAttributes.group')).nextElementSibling).toHaveTextContent('1000');
    expect(screen.getByText(i18n.t('fileAttributes.modified')).nextElementSibling.textContent).not.toBe('');
  });

  it('is absent without a FileAttributes block', () => {
    renderModal(DETAIL);
    expect(screen.queryByRole('heading', { name: i18n.t('fileAttributes.section') })).toBeNull();
  });

  it('is translated', () => {
    renderModal({ ...DETAIL, FileAttributes: ATTRIBUTES }, 'de');
    expect(screen.getByRole('heading', { name: 'Dateiattribute' })).toBeInTheDocument();
    i18n.changeLanguage('en');
  });
});
