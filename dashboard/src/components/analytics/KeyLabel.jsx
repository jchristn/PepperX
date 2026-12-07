/**
 * An object key in the Analytics tables, displayed as everywhere else in the dashboard (M24.7): text
 * as it is, a key that is not valid UTF-8 in redis-cli quoted form with a "binary" badge, and the empty
 * key as `""` with an "empty key" badge. A null key (keys not captured) is a dash.
 */

import React from 'react';

import ObjectKeyLabel from '@components/KeyLabel.jsx';
import { formatKey } from '@utils/analytics.js';

export default function KeyLabel({ value, base64 = null }) {
  if (!formatKey(value, base64)) return <span className="muted">{'—'}</span>;
  return <ObjectKeyLabel value={value ?? null} keyBase64={base64} className="mono break-all" />;
}
