/**
 * A key as the operator should read it (D39, D40): text keys as they are, keys that are not valid UTF-8
 * in redis-cli's quoted form with a "binary" badge, and the empty key as `""` with an "empty key" badge.
 * Accepts a server model (`Key` plus `KeyBase64`) or any key reference.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { formatKey, formatKeyRef } from '@utils/keys.js';
import { Badge } from './Badges.jsx';

export default function KeyLabel({ item = undefined, value = undefined, keyBase64 = null, className = 'mono' }) {
  const { t } = useTranslation();
  const shown = item !== undefined ? formatKeyRef(item) : formatKey(value ?? null, keyBase64);

  return (
    <span className="key-label">
      <span className={className}>{shown.text}</span>
      {shown.kind === 'binary' ? (
        <>
          {' '}
          <Badge tone="info" title={t('keys.binaryHint')}>
            {t('keys.binary')}
          </Badge>
        </>
      ) : null}
      {shown.kind === 'empty' ? (
        <>
          {' '}
          <Badge tone="warning" title={t('keys.emptyHint')}>
            {t('keys.empty')}
          </Badge>
        </>
      ) : null}
    </span>
  );
}
