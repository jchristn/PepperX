/**
 * A page whose plan item has not landed yet (the data plane pages need W8; node settings need W14). The route,
 * the sidebar entry, and the role gate are real, so the shell can be checked end to end.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import PageHeader from '@components/PageHeader.jsx';
import { UnavailableState } from '../components/UnavailableState.jsx';

export default function PendingView({ item }) {
  const { t } = useTranslation();
  return (
    <div className="page">
      <PageHeader title={t(`warden.nav.${item.id}`)} subtitle={t('warden.pages.pending.summary')} />
      <UnavailableState route={item.path} planItem={item.planItem} pending />
    </div>
  );
}
