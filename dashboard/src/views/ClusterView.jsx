/**
 * The controllers that answer clients and the storage nodes that hold data, with what may be done to a storage node.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import useLive from '@hooks/useLive.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { Field, FilterActions, FilterGrid } from '@components/FilterBar.jsx';
import { AlertIcon, PlusIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { Card, Metric } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import AddStorageNodesDialog from '@components/storage/AddStorageNodesDialog.jsx';
import { FillMeter, StateBadge, When } from '@components/storage/Meters.jsx';
import StorageActionDialog, { actionItems, freeBytesElsewhere } from '@components/storage/StorageActionDialog.jsx';
import StoragePage, { CardFailed } from '@components/storage/StoragePage.jsx';
import { allNodes, openJobs, orElse, part } from '@components/storage/loaders.js';
import { NODE_STATES, TONES, bytesToMove, extentsMissing, fillPercent, isOpenJob, nodeActions, nodeLabels, plainAddress, usedBytes, wireText } from '@utils/storage.js';
import { storageShape } from '@utils/storageShape.js';
import { MISSING_VALUE } from '../i18n/formatters.js';

/** From this many storage nodes on, the table has filters. */
const FILTERS_FROM = 10;
const NODES_HEADING = 'storage-nodes-heading';

/** Put focus on a heading when the row that had it is gone. */
export function focusIfLost(id) {
  window.setTimeout(() => {
    if (!document.activeElement || document.activeElement === document.body) document.getElementById(id)?.focus();
  }, 0);
}

/** Why a storage node is in its state, and what comes next: the line under its badge. */
export function nodeStateNote(t, formatters, node, jobs) {
  const startsIn = node.RepairStartsUtc ? new Date(node.RepairStartsUtc).getTime() - Date.now() : 0;
  if (node.State === 'Down') {
    const repair = jobs.find((job) => job.Kind === 'Repair' && job.StorageNodeId === node.Id && isOpenJob(job));
    if (repair) return t('cluster.repairing', { percent: formatters.percent(Math.floor(repair.Progress) / 100, 0) });
    if (startsIn > 0) return t('cluster.repairIn', { duration: formatters.approximate(startsIn) });
  }
  if (node.State === 'Draining') return t('cluster.leftToMove', { bytes: formatters.bytes(bytesToMove(node, jobs)) });
  return null;
}

export default function ClusterView() {
  const { t } = useTranslation();
  const { client, mode } = useApp();
  const formatters = useFormatters();
  const navigate = useNavigate();
  const readOnly = mode === 'Memory';

  const controllers = useListState('cluster.controllers');
  const list = useListState('cluster.storageNodes', ['state', 'zone', 'host']);
  const [draft, setDraft] = useState(list.filters);
  const [target, setTarget] = useState(null);
  const [json, setJson] = useState(null);
  const [adding, setAdding] = useState(false);
  const paused = Boolean(target || json || adding);

  useEffect(() => setDraft(list.filters), [list.filterKey]); // eslint-disable-line react-hooks/exhaustive-deps

  const live = useLive(
    async () => {
      const [members, page, nodes, health, jobs, memory] = await Promise.all([
        client.clusterMembers({ ...controllers.query, role: 'Controller', ordering: 'CreatedAscending' }),
        client.storageNodes({
          ...list.query,
          ordering: 'CreatedAscending',
          state: list.filters.state,
          zone: list.filters.zone,
          prefix: list.filters.host,
          caseInsensitive: list.filters.host ? true : undefined,
        }),
        allNodes(client),
        part(client.storageHealth()),
        orElse(openJobs(client), []),
        readOnly ? orElse(client.statistics()).then((stats) => stats?.Memory ?? null) : null,
      ]);
      return { members, page, nodes, health, jobs, memory };
    },
    [client, readOnly, controllers.pageKey, list.pageKey, list.filterKey],
    { paused, isBusy: (data) => data.nodes.some((node) => node.State === 'Draining') || data.jobs.length > 0 },
  );

  const data = live.data;
  const nodes = useMemo(() => data?.nodes ?? [], [data]);
  const labels = useMemo(() => nodeLabels([...nodes, ...(data?.page.items ?? []).filter((item) => !nodes.some((node) => node.Id === item.Id))]), [nodes, data]);
  const labelOf = (node) => labels.get(node.Id) ?? node.Hostname ?? node.Id;
  const shape = storageShape(mode, nodes);
  const health = data?.health.value ?? null;
  const zones = [...new Set(nodes.map((node) => node.FailureDomain?.Zone).filter(Boolean))].sort();
  const hasDomains = nodes.some((node) => [node.FailureDomain?.Zone, node.FailureDomain?.Rack].some((name) => name && name !== 'default'));
  const mismatched = nodes.filter((node) => node.LastErrorCode === 'ProtocolMismatch');
  const refused = nodes.filter((node) => node.LastErrorCode === 'NotAuthorized');
  const downCount = nodes.filter((node) => node.State === 'Down').length;
  const alive = data?.members.items.filter((member) => member.IsHealthy).length ?? 0;
  const used = usedBytes(nodes);
  const total = nodes.reduce((sum, node) => sum + (node.TotalBytes ?? 0), 0);

  const openAction = (node) => (action) =>
    setTarget({
      action,
      kind: 'nodes',
      record: node,
      freeElsewhere: freeBytesElsewhere(nodes, node.Id),
      // The count is the cluster's, so it only describes this storage node while it is the only one down.
      toRepair: downCount === 1 ? extentsMissing(health) : null,
    });

  const controllerColumns = [
    {
      key: 'name',
      label: t('cluster.columns.controller'),
      render: (item) => (
        <span className="cell-stack">
          <strong>{item.Hostname || item.Id}</strong>
          <CopyableId value={item.Id} />
        </span>
      ),
    },
    {
      key: 'state',
      label: t('cluster.columns.state'),
      render: (item) => <Badge tone={item.IsHealthy ? 'success' : 'danger'}>{item.IsHealthy ? t('capacity.alive') : t('capacity.dead')}</Badge>,
    },
    { key: 'version', label: t('cluster.columns.version'), render: (item) => item.Version || MISSING_VALUE },
    {
      key: 'protocols',
      label: t('cluster.columns.protocols'),
      render: (item) => (item.Controller?.Protocols?.length ? formatters.list(item.Controller.Protocols, 'unit') : MISSING_VALUE),
    },
    {
      key: 'jobs',
      label: t('cluster.columns.backgroundJobs'),
      render: (item) => (item.Controller?.RunBackgroundJobs ? t('cluster.on') : t('cluster.off')),
    },
    { key: 'heartbeat', label: t('cluster.columns.heartbeat'), render: (item) => <When value={item.LastSeenUtc} /> },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <ActionMenu
          label={t('cluster.controllerActions', { host: item.Hostname || item.Id })}
          items={[{ key: 'json', label: t('common.viewJson'), onClick: () => setJson({ type: t('cluster.columns.controller'), value: item }) }]}
        />
      ),
    },
  ];

  const nodeColumns = [
    {
      key: 'name',
      label: t('cluster.columns.storageNode'),
      render: (item) => (
        <span className="cell-stack">
          <Link to={`/cluster/storage-nodes/${encodeURIComponent(item.Id)}`} onClick={(event) => event.stopPropagation()}>
            <strong>{labelOf(item)}</strong>
          </Link>
          <CopyableId value={item.Id} />
          {item.IsInProcess || !item.Address ? null : <span className="cell-secondary">{plainAddress(item.Address)}</span>}
        </span>
      ),
    },
    {
      key: 'state',
      label: t('cluster.columns.state'),
      render: (item) => {
        const note = nodeStateNote(t, formatters, item, data?.jobs ?? []);
        return (
          <span className="cell-stack">
            <span className="badge-row">
              <StateBadge group="nodeState" value={item.State} />
              {item.IsInProcess ? <Badge title={t('cluster.inProcessHint')}>{t('cluster.inProcess')}</Badge> : null}
            </span>
            {note ? <span className="cell-note">{note}</span> : null}
          </span>
        );
      },
    },
    {
      key: 'used',
      label: t('cluster.columns.used'),
      render: (item) => (
        <span className="cell-stack">
          <FillMeter name={labelOf(item)} percent={fillPercent(item)} />
          <span className="cell-note">{t('storage.usedOf', { used: formatters.bytes(item.UsedBytes), total: formatters.bytes(item.TotalBytes) })}</span>
        </span>
      ),
    },
    ...(hasDomains
      ? [
          { key: 'zone', label: t('cluster.columns.zone'), render: (item) => item.FailureDomain?.Zone || MISSING_VALUE },
          { key: 'rack', label: t('cluster.columns.rack'), render: (item) => item.FailureDomain?.Rack || MISSING_VALUE },
        ]
      : []),
    ...(readOnly ? [{ key: 'backend', label: t('cluster.backend'), render: (item) => wireText(t, 'cluster.backendName', item.Backend) }] : []),
    { key: 'errors', label: t('cluster.columns.errors'), align: 'right', render: (item) => formatters.number(item.ErrorCount) },
    {
      key: 'version',
      label: t('cluster.columns.version'),
      render: (item) => (
        <span className="cell-stack">
          <span>{item.Version || MISSING_VALUE}</span>
          <NodeProblemBadges node={item} />
        </span>
      ),
    },
    { key: 'lastSeen', label: t('cluster.columns.lastSeen'), render: (item) => <When value={item.LastSeenUtc} /> },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <ActionMenu
          label={t('storage.nodeActions.actionsFor', { host: labelOf(item) })}
          items={[
            { key: 'view', label: t('common.view'), onClick: () => navigate(`/cluster/storage-nodes/${encodeURIComponent(item.Id)}`) },
            ...actionItems(t, nodeActions(item, { isOnly: nodes.length < 2, readOnly }), openAction(item)),
            { key: 'json', label: t('common.viewJson'), onClick: () => setJson({ type: t('cluster.columns.storageNode'), value: item }) },
          ]}
        />
      ),
    },
  ];

  const memoryRatio = data?.memory?.MaxMemoryBytes > 0 ? data.memory.UsedBytes / data.memory.MaxMemoryBytes : null;

  return (
    <StoragePage
      title={t('cluster.title')}
      subtitle={readOnly ? t('cluster.subtitleMemory') : t('cluster.subtitle')}
      live={live}
      storageKey="cluster"
      paused={paused}
      memoryNote={false}
    >
      <div className="metric-grid">
        <Metric
          label={t('cluster.controllers')}
          value={t('cluster.controllersAlive', { alive, total: data?.members.totalCount ?? 0 })}
          tone={alive < (data?.members.items.length ?? 0) ? 'danger' : null}
        />
        <Metric
          label={t('cluster.storageNodes')}
          value={t('cluster.storageNodesHealthy', { healthy: nodes.filter((node) => node.State === 'Healthy').length, total: nodes.length })}
          note={downCount > 0 ? t('cluster.nodesDown', { count: downCount }) : shape === 'SingleNode' || readOnly ? t('cluster.inProcess') : null}
          tone={downCount > 0 ? 'danger' : null}
        />
        {readOnly ? (
          <Metric
            label={t('home.memoryUsed')}
            value={data?.memory ? formatters.bytes(data.memory.UsedBytes) : MISSING_VALUE}
            note={memoryRatio === null ? null : t('home.memoryOfLimit', { percent: formatters.percent(memoryRatio) })}
          />
        ) : (
          <>
            <Metric
              label={t('cluster.data')}
              value={
                <Link className={`text-${TONES.verdict[health?.Status ?? 'Unknown'] ?? 'warning'}`} to="/storage/overview">
                  {wireText(t, 'storage.verdictShort', health?.Status ?? 'Unknown')}
                </Link>
              }
              note={extentsMissing(health) > 0 ? t('cluster.extents', { count: extentsMissing(health) }) : null}
            />
            <Metric
              label={t('cluster.used')}
              value={data ? formatters.bytes(used) : MISSING_VALUE}
              note={
                total > 0
                  ? t('cluster.usedOf', { percent: formatters.percent(used / total, 0), total: formatters.bytes(total) })
                  : null
              }
            />
          </>
        )}
      </div>

      {mismatched.length > 0 ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>{t('cluster.versionMismatchBanner', { hosts: formatters.list(mismatched.map(labelOf)) })}</span>
        </div>
      ) : null}
      {refused.length > 0 ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>{t('cluster.keyMismatchBanner', { hosts: formatters.list(refused.map(labelOf)) })}</span>
        </div>
      ) : null}
      {data?.health.error && !readOnly ? <CardFailed onRetry={() => void live.reload()} /> : null}

      <Card title={t('cluster.controllers')} help={t('cluster.controllersHelp')}>
        <TableFrame
          {...controllers.frame}
          columns={controllerColumns}
          items={data?.members.items}
          totalRecords={data?.members.totalCount}
          rowId={(item) => item.Id}
          emptyMessage={t('common.none')}
        />
      </Card>

      <Card
        title={t('cluster.storageNodes')}
        titleId={NODES_HEADING}
        help={t('cluster.storageNodesHelp')}
        actions={
          readOnly ? null : (
            <button type="button" className="button-primary" onClick={() => setAdding(true)}>
              <PlusIcon size={16} />
              {t('cluster.add.action')}
            </button>
          )
        }
      >
        {nodes.length >= FILTERS_FROM || list.isFiltered ? (
          <form
            className="card-padded storage-filters"
            onSubmit={(event) => {
              event.preventDefault();
              list.setFilters({ ...draft, host: draft.host.trim() });
            }}
          >
            <FilterGrid>
              <Field id="cluster-state" label={t('cluster.filterState')}>
                <select id="cluster-state" value={draft.state} onChange={(event) => setDraft({ ...draft, state: event.target.value })}>
                  <option value="">{t('cluster.all')}</option>
                  {NODE_STATES.map((state) => (
                    <option key={state} value={state}>
                      {t(`storage.nodeState.${state}`)}
                    </option>
                  ))}
                </select>
              </Field>
              <Field id="cluster-zone" label={t('cluster.filterZone')}>
                <select id="cluster-zone" value={draft.zone} onChange={(event) => setDraft({ ...draft, zone: event.target.value })}>
                  <option value="">{t('cluster.all')}</option>
                  {[...new Set([...zones, draft.zone].filter(Boolean))].map((zone) => (
                    <option key={zone} value={zone}>
                      {zone}
                    </option>
                  ))}
                </select>
              </Field>
              <Field id="cluster-host" label={t('cluster.filterText')} hint={t('cluster.filterTextHint')}>
                <input id="cluster-host" type="search" value={draft.host} onChange={(event) => setDraft({ ...draft, host: event.target.value })} />
              </Field>
            </FilterGrid>
            <FilterActions
              onApply={() => list.setFilters({ ...draft, host: draft.host.trim() })}
              onClear={() => list.setFilters({ state: '', zone: '', host: '' })}
            />
          </form>
        ) : null}
        <TableFrame
          {...list.frame}
          columns={nodeColumns}
          items={data?.page.items}
          totalRecords={data?.page.totalCount}
          rowId={(item) => item.Id}
          onRowClick={(item) => navigate(`/cluster/storage-nodes/${encodeURIComponent(item.Id)}`)}
          emptyMessage={t('cluster.noMatch')}
        />
      </Card>

      <AddStorageNodesDialog open={adding} shape={shape} onClose={() => setAdding(false)} />
      <StorageActionDialog
        target={target}
        hostOf={labelOf}
        onClose={() => setTarget(null)}
        onDone={async () => {
          await live.reload();
          focusIfLost(NODES_HEADING);
        }}
      />
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={json?.type} id={json?.value.Id} value={json?.value} />
    </StoragePage>
  );
}

/** What stops a storage node from working with the rest of the cluster. */
export function NodeProblemBadges({ node }) {
  const { t } = useTranslation();
  return (
    <>
      {node.LastErrorCode === 'ProtocolMismatch' ? <Badge tone="warning">{t('cluster.versionMismatch')}</Badge> : null}
      {node.LastErrorCode === 'NotAuthorized' ? <Badge tone="warning">{t('cluster.keyMismatch')}</Badge> : null}
      {node.ClusterKeyMatch === 'Previous' ? <Badge title={t('cluster.keyPreviousHint')}>{t('cluster.keyPrevious')}</Badge> : null}
    </>
  );
}
