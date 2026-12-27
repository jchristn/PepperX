/**
 * File sharing > Open files and locks (archive/FILE_PROTOCOLS_PLAN.md FP16.6): what the clients of every controller hold.
 */

import React, { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import FileHolds from '@components/files/FileHolds.jsx';

export default function FileHoldsView() {
  const { t } = useTranslation();
  const { client } = useApp();
  const source = useMemo(() => (client ? { list: (query) => client.listFileHolds(query), release: (request) => client.releaseFileHolds(request) } : null), [client]);
  return <FileHolds source={source} breadcrumb={t('nav.files')} />;
}
