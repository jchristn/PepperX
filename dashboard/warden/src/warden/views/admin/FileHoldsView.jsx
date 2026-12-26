/**
 * Activity > Open files and locks (FP16.6): what NFS and SMB clients hold in the active tenant's containers, and its
 * release (`/v1.0/tenants/{tenantGuid}/file-protocols/holds`, Admin on Tenant). The list and the dialog are the node
 * dashboard's (`components/files/FileHolds.jsx`).
 */

import React, { useMemo } from 'react';
import { useTranslation } from 'react-i18next';

import FileHolds from '@components/files/FileHolds.jsx';
import PageHeader from '@components/PageHeader.jsx';
import { useAuth } from '../../auth/AuthContext.jsx';
import { ChooseTenantState, FailureState, UnavailableState } from '../../components/UnavailableState.jsx';

export default function FileHoldsView() {
  const { t } = useTranslation();
  const { api, tenantId } = useAuth();
  const source = useMemo(
    () => ({ list: (query) => api.fileHolds(tenantId, query), release: (request) => api.releaseFileHolds(tenantId, request) }),
    [api, tenantId],
  );

  if (!tenantId) {
    return (
      <div className="page">
        <PageHeader title={t('fileHolds.title')} subtitle={t('fileHolds.subtitle')} />
        <ChooseTenantState />
      </div>
    );
  }

  const renderError = (error, retry) => {
    if (error.isMissingRoute) return <UnavailableState route="GET /v1.0/tenants/{tenantGuid}/file-protocols/holds" planItem="FP16" />;
    // 503: no node answered Warden.
    return <FailureState error={error.status === 503 ? { message: t('warden.fileHolds.noNode'), requestId: error.requestId } : error} onRetry={retry} />;
  };

  return <FileHolds key={tenantId} source={source} renderError={renderError} />;
}
