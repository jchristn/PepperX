/**
 * A file or folder name, exactly as stored. White space at either end is easy to miss and part of the name, so it is
 * drawn as a box; bytes that are not text show as the replacement character with a note.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { hasEdgeSpace, shownPath } from '@utils/files.js';
import { isBytes } from '@utils/keys.js';

export default function FileName({ name }) {
  const { t } = useTranslation();
  const text = shownPath(name);
  if (isBytes(name)) {
    return (
      <bdi className="file-name" title={t('files.notText')}>
        {text}
      </bdi>
    );
  }
  if (!hasEdgeSpace(text)) return <bdi className="file-name">{text}</bdi>;
  const [, lead, middle, trail] = /^(\s*)([\s\S]*?)(\s*)$/.exec(text);
  return (
    <bdi className="file-name" title={t('files.edgeSpace')}>
      {lead ? <span className="edge-space">{lead}</span> : null}
      {middle}
      {trail ? <span className="edge-space">{trail}</span> : null}
    </bdi>
  );
}
