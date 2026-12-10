/**
 * The caller's role as a compact pill (W16.4). The badges and their precedence are `ROLE_BADGES` in `auth/access.js`.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';

const TONES = {
  globalAdmin: 'danger',
  tenantAdmin: 'warning',
  securityAdmin: 'warning',
  containerAdmin: 'info',
  operator: 'info',
  auditor: 'success',
  viewer: 'neutral',
  member: 'neutral',
};

export default function RoleBadge({ badge }) {
  const { t } = useTranslation();
  if (!badge) return null;
  return (
    <Badge tone={TONES[badge] || 'neutral'} title={t(`warden.roles.${badge}Help`)}>
      {t(`warden.roles.${badge}`)}
    </Badge>
  );
}
