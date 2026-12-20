/** Protection policies: how many copies or shards PepperX keeps, across what, and who uses each. */

import React, { useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { PlusIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { Card } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import PolicyDialog from '@components/storage/PolicyDialog.jsx';
import ReprotectBox, { canReprotect } from '@components/storage/ReprotectBox.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import StoragePage from '@components/storage/StoragePage.jsx';
import { allNodes, allPolicies, orElse } from '@components/storage/loaders.js';
import { availableDomains, errorText, isWeaker, policyLayout, policyNeeds, policySurvives, spaceFactor } from '@utils/storage.js';
import { focusIfLost } from './ClusterView.jsx';

const HEADING = 'policies-heading';

/** Make a policy the default, optionally rewriting the data that followed the old one. */
function MakeDefaultDialog({ policy, current, followers, freeBytes, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [reprotect, setReprotect] = useState(true);
  const [refusal, setRefusal] = useState(null);
  useEffect(() => {
    setReprotect(true);
    setRefusal(null);
  }, [policy]);
  if (!policy) return null;
  const stored = { count: current?.ExtentCount ?? 0, bytes: current?.ExtentBytes ?? 0 };
  const willReprotect = reprotect && Boolean(current) && canReprotect(stored, current, policy, freeBytes);
  const isWeakening = Boolean(current) && isWeaker(current, policy);
  return (
    <ConfirmModal
      open
      danger={isWeakening}
      title={t('storage.policies.makeDefaultTitle', { name: policy.Name })}
      message={t('storage.policies.makeDefaultMessage', { count: followers, name: policy.Name })}
      detail={isWeakening ? t('storage.policies.lessMessage') : null}
      confirmLabel={t('storage.policies.makeDefault')}
      describedBy={refusal ? 'default-refusal' : undefined}
      onCancel={onClose}
      onConfirm={async () => {
        try {
          await client.updateProtectionPolicy(policy.Id, willReprotect ? { IsDefault: true, Reprotect: true } : { IsDefault: true });
        } catch (caught) {
          setRefusal(caught);
          return;
        }
        notify(t('storage.policies.madeDefault', { name: policy.Name }), 'success');
        onClose();
        await onDone();
      }}
    >
      {refusal ? <DialogBanner id="default-refusal">{errorText(t, refusal, { conflict: t('storage.reason.conflict') })}</DialogBanner> : null}
      {stored.count > 0 && current ? (
        <ReprotectBox id="default-reprotect" checked={reprotect} onChange={setReprotect} stored={stored} before={current} after={policy} freeBytes={freeBytes} />
      ) : null}
    </ConfirmModal>
  );
}

/**
 * `extraColumns` (before the actions) and `extraActions(policy)` (menu items) are what Warden adds about tenants, and
 * `paused` stops the refresh while a dialog of its own is open.
 */
export default function PoliciesView({ extraColumns = [], extraActions = () => [], paused: isPausedOutside = false }) {
  const { t } = useTranslation();
  const { client, notify, mode } = useApp();
  const formatters = useFormatters();
  const [params, setParams] = useSearchParams();
  const editId = params.get('edit');
  const list = useListState('storage.policies');
  const [form, setForm] = useState(null);
  const [makingDefault, setMakingDefault] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [refusal, setRefusal] = useState(null);
  const [json, setJson] = useState(null);
  const readOnly = mode === 'Memory';
  const paused = Boolean(form || makingDefault || deleting || json) || isPausedOutside;

  const live = useLive(
    async () => {
      const [page, policies, nodes, health, stats] = await Promise.all([
        client.protectionPolicies({ ...list.query, ordering: 'KeyAscending' }),
        allPolicies(client),
        orElse(allNodes(client), []),
        orElse(client.storageHealth()),
        orElse(client.statistics()),
      ]);
      return { page, policies, nodes, health, stats };
    },
    [client, list.pageKey],
    { paused, isBusy: (data) => data.policies.some((policy) => policy.ReprotectJobId) },
  );

  const data = live.data;
  const policies = useMemo(() => data?.policies ?? [], [data]);
  const current = policies.find((policy) => policy.IsDefault);
  // A policy counts the containers that name it; those that name none follow the default.
  const followers = data?.stats ? Math.max(0, data.stats.ContainerCount - policies.reduce((sum, policy) => sum + policy.ContainerCount, 0)) : 0;
  const freeBytes = data?.health?.Capacity.RawFreeBytes ?? null;

  // A link from another page opens the form, once the policy is here.
  useEffect(() => {
    if (!editId || !data || readOnly) return;
    const policy = policies.find((entry) => entry.Id === editId);
    if (policy) setForm({ policy });
    setParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.delete('edit');
        return next;
      },
      { replace: true },
    );
  }, [editId, data, policies, readOnly, setParams]);

  const reload = async () => {
    await live.reload();
    focusIfLost(HEADING);
  };

  const menuFor = (policy) => {
    const off = readOnly ? t('storage.reason.memory') : null;
    const inUse = policy.ContainerCount > 0 || policy.ExtentCount > 0;
    const deleteOff = off ?? (policy.IsDefault ? t('storage.policies.deleteDefaultOff') : inUse ? t('storage.policies.deleteInUseOff') : null);
    return [
      { key: 'edit', label: t('common.edit'), disabled: Boolean(off), reason: off, onClick: () => setForm({ policy }) },
      { key: 'default', label: t('storage.policies.makeDefault'), hidden: policy.IsDefault, disabled: Boolean(off), reason: off, onClick: () => setMakingDefault(policy) },
      ...extraActions(policy),
      {
        key: 'delete',
        label: t('common.delete'),
        variant: 'danger',
        disabled: Boolean(deleteOff),
        reason: deleteOff,
        onClick: () => {
          setRefusal(null);
          setDeleting(policy);
        },
      },
      { key: 'json', label: t('common.viewJson'), onClick: () => setJson(policy) },
    ];
  };

  return (
    <StoragePage
      title={t('storage.policies.title')}
      subtitle={t('storage.policies.subtitle')}
      live={live}
      storageKey="storage.policies"
      paused={paused}
      actions={
        readOnly ? null : (
          <button type="button" className="button-primary" onClick={() => setForm({ policy: null })} disabled={!data}>
            <PlusIcon size={16} />
            {t('storage.policies.create')}
          </button>
        )
      }
    >
      <Card title={t('storage.policies.title')} titleId={HEADING}>
        <TableFrame
          {...list.frame}
          items={data?.page.items}
          totalRecords={data?.page.totalCount}
          rowId={(policy) => policy.Id}
          emptyMessage={t('common.none')}
          columns={[
            {
              key: 'policy',
              label: t('storage.policies.policy'),
              render: (policy) => (
                <span className="cell-stack">
                  <span className="badge-row">
                    {readOnly ? (
                      <strong>{policy.Name}</strong>
                    ) : (
                      <button type="button" className="link-button" onClick={() => setForm({ policy })}>
                        {policy.Name}
                      </button>
                    )}
                    {policy.IsDefault ? <Badge tone="info">{t('storage.policies.default')}</Badge> : null}
                  </span>
                  <CopyableId value={policy.Id} />
                </span>
              ),
            },
            {
              key: 'protection',
              label: t('storage.policies.protection'),
              render: (policy) => (
                <span className="cell-stack">
                  <span>{policyLayout(t, policy)}</span>
                  {policy.OutdatedExtentCount > 0 ? <span className="cell-note">{t('storage.policies.oldLayout', { count: policy.OutdatedExtentCount })}</span> : null}
                </span>
              ),
            },
            {
              key: 'status',
              label: t('common.status'),
              render: (policy) => (
                <span className="cell-stack">
                  <span>
                    <Badge tone={policy.IsSatisfiable ? 'success' : 'warning'}>{t(policy.IsSatisfiable ? 'storage.policies.ok' : 'storage.policies.needsMore')}</Badge>
                  </span>
                  {policy.IsSatisfiable ? null : <span className="cell-note">{policyNeeds(t, policy, availableDomains(data?.nodes, policy.FailureDomainLevel))}</span>}
                </span>
              ),
            },
            { key: 'survives', label: t('storage.policies.survives'), render: (policy) => policySurvives(t, policy, { short: true }) },
            {
              key: 'space',
              label: t('storage.policies.space'),
              align: 'right',
              render: (policy) => <span title={t('storage.policies.spaceHelp')}>{t('storage.policies.spaceFactor', { factor: Math.round(spaceFactor(policy) * 100) / 100 })}</span>,
            },
            {
              key: 'containers',
              label: t('storage.policies.containers'),
              align: 'right',
              render: (policy) => formatters.number(policy.ContainerCount + (policy.IsDefault ? followers : 0)),
            },
            ...extraColumns,
            {
              key: 'actions',
              label: '',
              style: { width: '48px' },
              render: (policy) => <ActionMenu label={t('storage.policies.actionsFor', { name: policy.Name })} items={menuFor(policy)} />,
            },
          ]}
        />
      </Card>

      <PolicyDialog open={Boolean(form)} policy={form?.policy ?? null} nodes={data?.nodes ?? []} freeBytes={freeBytes} onClose={() => setForm(null)} onSaved={live.reload} />
      <MakeDefaultDialog policy={makingDefault} current={current} followers={followers} freeBytes={freeBytes} onClose={() => setMakingDefault(null)} onDone={live.reload} />
      <ConfirmModal
        open={Boolean(deleting)}
        danger
        title={t('storage.policies.deleteTitle', { name: deleting?.Name })}
        message={t('storage.policies.deleteMessage')}
        confirmLabel={t('common.delete')}
        describedBy={refusal ? 'delete-policy-refusal' : undefined}
        onCancel={() => setDeleting(null)}
        onConfirm={async () => {
          try {
            await client.deleteProtectionPolicy(deleting.Id);
          } catch (caught) {
            setRefusal(caught);
            return;
          }
          notify(t('storage.policies.deleted', { name: deleting.Name }), 'success');
          setDeleting(null);
          await reload();
        }}
      >
        {refusal ? <DialogBanner id="delete-policy-refusal">{errorText(t, refusal, { conflict: t('storage.policies.deleteInUseOff') })}</DialogBanner> : null}
      </ConfirmModal>
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={t('storage.policies.policy')} id={json?.Id} value={json} />
    </StoragePage>
  );
}
