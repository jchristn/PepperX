/**
 * Storage (ST18.3), for system administrators: the copied PepperX views through the admin routes that Warden forwards to
 * them unchanged. Every tenant shares the storage, which the note says. Policies also shows and changes which tenants
 * may choose each policy, through Warden's management API; PepperX knows no tenants.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import PoliciesView from '@views/PoliciesView.jsx';
import RebalancePlanView from '@views/RebalancePlanView.jsx';
import RebalanceView from '@views/RebalanceView.jsx';
import StorageJobsView from '@views/StorageJobsView.jsx';
import StorageOverviewView from '@views/StorageOverviewView.jsx';
import VolumesView from '@views/VolumesView.jsx';
import { useAuth } from '../../auth/AuthContext.jsx';
import { nodePage } from '../../components/DataPlane.jsx';
import NodeScopeNote from '../../components/NodeScopeNote.jsx';
import PublishPolicyDialog from '../../components/PublishPolicyDialog.jsx';

function withStorageNote(View) {
  function WardenStorageView() {
    const { t } = useTranslation();
    return (
      <div className="page">
        <NodeScopeNote>{t('warden.nodePages.storageNote')}</NodeScopeNote>
        <View />
      </div>
    );
  }
  WardenStorageView.displayName = `Warden(${View.displayName || View.name})`;
  return WardenStorageView;
}

/**
 * Cell of the policy list: who may choose the policy. It reads the publication again with every new `policy` object, so
 * a refresh of the list refreshes it too, and takes over what the dialog `saved` at once.
 */
export function PublishedTo({ policy, saved = null }) {
  const { t } = useTranslation();
  const { api } = useAuth();
  const [publication, setPublication] = useState(null);
  const [error, setError] = useState(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let alive = true;
    setError(null);
    api.policyPublication(policy.Id).then(
      (answer) => alive && setPublication(answer),
      (caught) => alive && setError(caught),
    );
    return () => {
      alive = false;
    };
  }, [api, policy, attempt]);

  useEffect(() => {
    if (saved) setPublication(saved);
  }, [saved]);

  if (error) {
    return (
      <span className="cell-stack">
        <span className="text-warning" title={error.message || undefined}>
          {t('warden.policies.unknown')}
        </span>
        <button type="button" className="link-button" onClick={() => setAttempt((previous) => previous + 1)}>
          {t('warden.common.retry')}
        </button>
      </span>
    );
  }
  return publication ? <PublicationText publication={publication} /> : <span className="muted">{t('common.loading')}</span>;
}

function PublicationText({ publication }) {
  const { t } = useTranslation();
  if (publication.scope === 'all') return t('warden.policies.allTenants');
  if (publication.scope === 'tenants') return t('warden.policies.tenants', { count: publication.tenantIds.length });
  return <span className="muted">{t('warden.policies.notPublished')}</span>;
}

/** The copied policy list, with who each policy is published to. */
export function WardenPoliciesView() {
  const { t } = useTranslation();
  const { mode } = useApp();
  const [publishing, setPublishing] = useState(null);
  const [saved, setSaved] = useState({});
  const off = mode === 'Memory' ? t('storage.reason.memory') : null;

  return (
    <div className="page">
      <NodeScopeNote>{t('warden.nodePages.storageNote')}</NodeScopeNote>
      <PoliciesView
        paused={Boolean(publishing)}
        extraColumns={[{ key: 'publishedTo', label: t('warden.policies.publishedTo'), render: (policy) => <PublishedTo policy={policy} saved={saved[policy.Id]} /> }]}
        extraActions={(policy) => [{ key: 'publish', label: t('warden.policies.publish'), disabled: Boolean(off), reason: off, onClick: () => setPublishing(policy) }]}
      />
      <PublishPolicyDialog
        policy={publishing}
        onClose={() => setPublishing(null)}
        onSaved={(publication) => setSaved((previous) => ({ ...previous, [publication.policyId]: publication }))}
      />
    </div>
  );
}

export const StorageOverviewPage = nodePage(withStorageNote(StorageOverviewView));
export const StorageVolumesPage = nodePage(withStorageNote(VolumesView));
export const StoragePoliciesPage = nodePage(WardenPoliciesView);
export const StorageJobsPage = nodePage(withStorageNote(StorageJobsView));
export const StorageRebalancePage = nodePage(withStorageNote(RebalanceView));
export const StorageRebalancePlanPage = nodePage(withStorageNote(RebalancePlanView));
