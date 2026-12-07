/**
 * An object key as M24 displays it: text when printable, a "binary" badge over the base64 form when
 * not, and an "empty key" badge for a zero-length key. A null key (keys not captured) is a dash.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';
import { formatKey } from '@utils/analytics.js';

export default function KeyLabel({ value, base64 = null }) {
  const { t } = useTranslation();
  const key = formatKey(value, base64);
  if (!key) return <span className="muted">{'\u2014'}</span>;
  if (key.empty) return <Badge tone="neutral">{t('analytics.keys.empty')}</Badge>;
  return (
    <span className="key-label">
      {key.binary ? <Badge tone="warning">{t('analytics.keys.binary')}</Badge> : null}
      <span className="mono break-all">{key.text}</span>
    </span>
  );
}
