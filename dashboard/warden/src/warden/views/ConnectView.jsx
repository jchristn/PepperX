/**
 * Connect (S22.4): how to reach the active tenant's buckets over S3 through Warden. The endpoints in path-style and,
 * for every base domain the tenant can use, virtual-hosted style; then copy-paste snippets for the AWS CLI, boto3, the
 * AWS SDK for JavaScript v3, and AWSSDK.S3, with a presigned URL and a presigned POST each.
 *
 * The tenant's own `s3BaseDomain` comes from `GET /v1.0/tenants/{tenantGuid}`; the shared base domains and the signing
 * region from `GET /v1.0/settings`, which only system administrators may read, so anyone else is told that shared
 * domains, if any, come from the administrator. Either read failing leaves the page working in path-style.
 *
 * FP9: an NFS card below (`NfsConnect`) shows how to mount the tenant's containers with mutual TLS or Kerberos.
 * FP10: an SMB card (`SmbConnect`) shows how to open them as shares.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import PageHeader, { Card } from '@components/PageHeader.jsx';
import { useAuth } from '../auth/AuthContext.jsx';
import NfsConnect from '../components/NfsConnect.jsx';
import SmbConnect from '../components/SmbConnect.jsx';
import S3Connect, { S3DocsLink } from '../components/S3Connect.jsx';
import { DEFAULT_REGION, S3_DOC_ANCHORS } from '../s3.js';

export default function ConnectView() {
  const { t } = useTranslation();
  const { api, tenantId, allows, whoami } = useAuth();
  const globalAdmin = allows('globalAdmin');
  const [tenant, setTenant] = useState(null);
  const [s3Settings, setS3Settings] = useState(null);
  const [loaded, setLoaded] = useState(false);

  useEffect(() => {
    let cancelled = false;
    setLoaded(false);
    const reads = [
      tenantId ? api.collection('tenants').read(tenantId) : Promise.resolve(null),
      globalAdmin ? api.settings() : Promise.resolve(null),
    ];
    void Promise.allSettled(reads).then(([tenantRead, settingsRead]) => {
      if (cancelled) return;
      setTenant(tenantRead.status === 'fulfilled' ? tenantRead.value : null);
      setS3Settings(settingsRead.status === 'fulfilled' ? settingsRead.value?.dataPlane?.s3Protocol || null : null);
      setLoaded(true);
    });
    return () => {
      cancelled = true;
    };
  }, [api, tenantId, globalAdmin]);

  const shared = s3Settings?.baseDomains || [];
  const region = s3Settings?.regions?.[0] || DEFAULT_REGION;

  return (
    <div className="page">
      <PageHeader title={t('warden.nav.connect')} subtitle={t('warden.pages.connect.summary')} />
      {!tenantId ? <div className="banner banner-info">{t('warden.pages.connect.noTenant')}</div> : null}
      {!globalAdmin ? <div className="banner banner-info">{t('warden.pages.connect.sharedDomainsHidden')}</div> : null}
      {globalAdmin && s3Settings && s3Settings.postObjectEnabled === false ? (
        <div className="banner banner-warning">
          {t('warden.pages.connect.postUploadsOff')} <S3DocsLink anchor={S3_DOC_ANCHORS.postUploads}>{t('warden.s3.docsLink')}</S3DocsLink>
        </div>
      ) : null}
      <Card title={tenant?.name || whoami?.tenantName ? t('warden.pages.connect.cardTitle', { tenant: tenant?.name || whoami?.tenantName }) : t('warden.settings.s3.title')}>
        {loaded ? (
          <S3Connect
            key={`${tenantId || ''}|${tenant?.s3BaseDomain || ''}|${shared.join(',')}|${region}`}
            accessKey={whoami?.accessKey || ''}
            tenantDomain={tenant?.s3BaseDomain || ''}
            sharedDomains={shared}
            region={region}
          />
        ) : null}
      </Card>
      <NfsConnect api={api} tenantId={tenantId} allows={allows} />
      <SmbConnect api={api} tenantId={tenantId} allows={allows} whoami={whoami} />
    </div>
  );
}
