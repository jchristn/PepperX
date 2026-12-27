/**
 * File attributes in the copied object detail (archive/FILE_PROTOCOLS_PLAN.md FP1.6): shown read-only when the metadata carries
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

  it('shows the times, link count, change counter, and Windows attributes', () => {
    renderModal({
      ...DETAIL,
      FileAttributes: {
        ObjectId: 78, Kind: 'File', Mode: '0644', Uid: 0, Gid: 0, LinkCount: 2, ChangeCounter: 7,
        AccessedUtc: '2026-12-23T10:14:02Z', ModifiedUtc: '2026-12-23T10:14:02Z', ChangedUtc: '2026-12-23T10:14:02Z', BirthUtc: '2026-12-22T10:14:02Z',
        DosAttributes: ['ReadOnly', 'Hidden', 'SomethingNew'],
      },
    });
    const value = (name) => screen.getByText(i18n.t(`fileAttributes.${name}`)).nextElementSibling;
    expect(value('linkCount')).toHaveTextContent('2');
    expect(value('changeCounter')).toHaveTextContent('7');
    for (const name of ['accessed', 'modified', 'changed', 'created']) expect(value(name), name).toHaveTextContent('2026');
    expect(value('windowsAttributes')).toHaveTextContent('Read-only, Hidden, SomethingNew');
  });

  it('leaves out what the server does not send', () => {
    renderModal({ ...DETAIL, FileAttributes: { ...ATTRIBUTES, DosAttributes: [] } });
    for (const name of ['accessed', 'changed', 'created', 'linkCount', 'changeCounter', 'windowsAttributes']) {
      expect(screen.queryByText(i18n.t(`fileAttributes.${name}`)), name).toBeNull();
    }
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
