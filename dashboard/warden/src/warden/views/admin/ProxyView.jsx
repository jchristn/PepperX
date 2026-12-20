/**
 * Proxy (W14.5): the PepperX controllers as the embedded Switchboard of the Warden replica that answered sees them, the
 * Warden replicas sharing the database, and node drain and undrain. System administrators only; the server answers
 * 403 to anyone else.
 *
 * Node health, drain state, and the drain deadline are shared (a drain is recorded in the database and every replica
 * applies it), but the in-flight counts are the answering replica's own, so the page names that replica.
 *
 * The node list and the replica list are two requests, and behind the edge each can be answered by a different
 * replica, so the instances' own `self` flag can name another replica than the one whose counts are shown. The page
 * therefore takes the answering replica from one response (see `answeredBy`) and uses it for both the banner and the
 * "This replica" mark.
 *
 * The storage nodes have a card of their own (ST24.3): read-only, from PepperX's admin API, because the proxy never
 * sends clients to them. "Drain" on a controller stops client traffic and moves no data; on a storage node it moves
 * its data, and is done on the Cluster page.
 */

import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import { InfoIcon, RefreshIcon } from '@components/Icons.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import { StateBadge, When } from '@components/storage/Meters.jsx';
import { allNodes } from '@components/storage/loaders.js';
import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { nodeLabels, plainAddress } from '@utils/storage.js';
import WardenDataClient from '../../api/dataPlaneClient.js';
import { useAuth } from '../../auth/AuthContext.jsx';
import { EyeIcon } from '../../components/WardenIcons.jsx';
import { FailureState } from '../../components/UnavailableState.jsx';
import { pathFor } from '../../navigation.js';

/** How often the page refreshes itself while a node is draining, so the counts and the deadline stay current. */
export const DRAIN_POLL_MS = 5000;

/**
 * The drain state of one node, as one of `inRotation`, `draining`, `drainPending` (recorded in the database, not yet
 * applied by this replica), `leaving` (draining here without a recorded drain: the node is leaving the DNS answer),
 * or `notResolving` (a recorded drain for an address that no longer resolves).
 *
 * @param {import('../../api/wardenApi.js').ProxyNode} node
 */
export function nodeState(node) {
  if (node.present === false) return 'notResolving';
  if (node.drainRequested) return node.draining ? 'draining' : 'drainPending';
  if (node.draining) return 'leaving';
  return 'inRotation';
}

/**
 * The replica the page names, for both the banner and the "This replica" mark: the replica that answered the node
 * list (its `reportedBy`, since the in-flight counts are its own), or, with no nodes, the replica that answered the
 * replica list (its `self` row). Never mixes the two responses, so the banner and the mark always agree.
 *
 * @param {import('../../api/wardenApi.js').ProxyNode[]} nodes
 * @param {import('../../api/wardenApi.js').WardenInstance[]} instances
 * @returns {string|null}
 */
export function answeredBy(nodes, instances) {
  const fromNodes = (nodes || []).find((node) => node.reportedBy)?.reportedBy;
  if (fromNodes) return fromNodes;
  return (instances || []).find((instance) => instance.self)?.id || null;
}

const STATE_TONES = { inRotation: 'success', draining: 'warning', drainPending: 'warning', leaving: 'warning', notResolving: 'neutral' };

/** The ID the drain routes take: the node's address. */
const nodeKey = (node) => node?.id || node?.hostname || '';

function Count({ value }) {
  const formatters = useFormatters();
  const number = Number(value) || 0;
  return <span className={number ? undefined : 'muted'}>{formatters.number(number)}</span>;
}

/** The storage nodes, read-only. They do not depend on the proxy's answer, so a failure here leaves the rest as it is. */
function StorageNodes({ reloadKey }) {
  const { t } = useTranslation();
  const { dataUrl, getToken } = useAuth();
  const client = useMemo(() => new WardenDataClient(dataUrl, { getToken, getTenantId: () => null, nodeScope: true, systemAdmin: true }), [dataUrl, getToken]);
  const [state, setState] = useState({ loaded: false, items: [], error: null });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let alive = true;
    allNodes(client).then(
      (items) => alive && setState({ loaded: true, items, error: null }),
      (error) => alive && setState({ loaded: true, items: [], error }),
    );
    return () => {
      alive = false;
    };
  }, [client, reloadKey, attempt]);

  const labels = useMemo(() => nodeLabels(state.items), [state.items]);
  const sorted = useMemo(() => [...state.items].sort((a, b) => labels.get(a.Id).localeCompare(labels.get(b.Id), undefined, { numeric: true })), [state.items, labels]);
  const columns = [
    {
      key: 'id',
      label: t('cluster.columns.storageNode'),
      render: (node) => (
        <span className="warden-stack-cell">
          <Link to={`${pathFor('cluster')}/storage-nodes/${encodeURIComponent(node.Id)}`}>{labels.get(node.Id)}</Link>
          <CopyableId value={node.Id} />
        </span>
      ),
    },
    { key: 'state', label: t('cluster.columns.state'), render: (node) => <StateBadge group="nodeState" value={node.State} /> },
    {
      key: 'address',
      label: t('warden.pages.proxy.address'),
      cellClass: 'mono',
      render: (node) => (node.IsInProcess ? <Badge title={t('cluster.inProcessHint')}>{t('cluster.inProcess')}</Badge> : plainAddress(node.Address)),
    },
    { key: 'lastSeen', label: t('cluster.columns.lastSeen'), render: (node) => <When value={node.LastSeenUtc} missing={t('warden.common.none')} /> },
  ];

  return (
    <Card title={t('cluster.storageNodes')} help={t('warden.pages.proxy.storageNodesHelp')} actions={<Link to={pathFor('cluster')}>{t('warden.pages.proxy.clusterLink')}</Link>}>
      {state.error ? <FailureState error={state.error} onRetry={() => setAttempt((previous) => previous + 1)} /> : null}
      {!state.loaded ? <LoadingState /> : state.error ? null : <DataTable columns={columns} items={sorted} rowId={(node) => node.Id} emptyMessage={t('warden.common.none')} />}
    </Card>
  );
}

export default function ProxyView() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { api } = useAuth();
  const { notify } = useApp();
  const [nodes, setNodes] = useState({ loaded: false, items: [], error: null });
  const [instances, setInstances] = useState({ loaded: false, items: [], error: null });
  const [details, setDetails] = useState(null);
  const [json, setJson] = useState(null);
  const [drain, setDrain] = useState(null);
  const [reloads, setReloads] = useState(0);
  const mounted = useRef(true);

  const load = useCallback(async () => {
    const [nodeResult, instanceResult] = await Promise.allSettled([api.proxyNodes(), api.proxyInstances()]);
    if (!mounted.current) return;
    setNodes(nodeResult.status === 'fulfilled' ? { loaded: true, items: nodeResult.value, error: null } : { loaded: true, items: [], error: nodeResult.reason });
    setInstances(
      instanceResult.status === 'fulfilled' ? { loaded: true, items: instanceResult.value, error: null } : { loaded: true, items: [], error: instanceResult.reason },
    );
  }, [api]);

  useEffect(() => {
    mounted.current = true;
    void load();
    return () => {
      mounted.current = false;
    };
  }, [load]);

  const draining = nodes.items.some((node) => node.drainRequested || node.draining);
  useEffect(() => {
    if (!draining) return undefined;
    const timer = window.setInterval(() => void load(), DRAIN_POLL_MS);
    return () => window.clearInterval(timer);
  }, [draining, load]);

  const when = (value) =>
    value ? (
      <span className="warden-nowrap" title={formatters.dateTime(value)}>
        {formatters.relative(value)}
      </span>
    ) : (
      <span className="muted">{t('warden.common.none')}</span>
    );

  const deadline = (node) => {
    if (!node.drainDeadlineUtc) return <span className="muted">{t('warden.common.none')}</span>;
    const passed = new Date(node.drainDeadlineUtc).getTime() <= Date.now();
    return (
      <span className="warden-stack-cell">
        <span>{formatters.dateTimeShort(node.drainDeadlineUtc)}</span>
        <span className="muted">{passed ? t('warden.pages.proxy.deadlinePassed') : formatters.relative(node.drainDeadlineUtc)}</span>
      </span>
    );
  };

  const nodeColumns = [
    {
      key: 'id',
      label: t('cluster.columns.controller'),
      render: (node) => (
        <span className="warden-stack-cell warden-node-cell">
          <CopyableId value={`${nodeKey(node)}${node.port ? `:${node.port}` : ''}`} />
          <span className="row warden-nowrap">
            <button
              type="button"
              className={node.drainRequested ? 'button-secondary button-small' : 'button-danger button-small'}
              onClick={() => setDrain(node)}
              aria-label={t(node.drainRequested ? 'warden.pages.proxy.undrainNode' : 'warden.pages.proxy.drainNode', { node: nodeKey(node) })}
            >
              {node.drainRequested ? t('warden.actions.undrain') : t('warden.actions.drain')}
            </button>
            <button
              type="button"
              className="button-icon"
              onClick={() => setDetails(node)}
              title={t('warden.pages.proxy.detailsFor', { node: nodeKey(node) })}
              aria-label={t('warden.pages.proxy.detailsFor', { node: nodeKey(node) })}
            >
              <EyeIcon size={16} />
            </button>
          </span>
        </span>
      ),
    },
    {
      key: 'healthy',
      label: t('warden.fields.health'),
      render: (node) => (
        <span className="warden-stack-cell">
          <span>
            <Badge tone={node.healthy ? 'success' : 'danger'} title={node.lastError || undefined}>
              {node.healthy ? t('warden.health.healthy') : t('warden.health.unhealthy')}
            </Badge>
          </span>
          {node.lastCheckUtc ? (
            <span className="muted warden-small" title={formatters.dateTime(node.lastCheckUtc)}>
              {t('warden.pages.proxy.checked', { when: formatters.relative(node.lastCheckUtc) })}
            </span>
          ) : null}
        </span>
      ),
    },
    {
      key: 'state',
      label: t('warden.pages.proxy.columns.state'),
      render: (node) => {
        const state = nodeState(node);
        return (
          <span className="row">
            <Badge tone={STATE_TONES[state]}>{t(`warden.pages.proxy.state.${state}`)}</Badge>
            {state !== 'inRotation' && node.idle ? <Badge tone="info">{t('warden.pages.proxy.idle')}</Badge> : null}
          </span>
        );
      },
    },
    { key: 'drainDeadlineUtc', label: t('warden.pages.proxy.columns.deadline'), render: deadline },
    { key: 'inFlightRequests', label: t('warden.pages.proxy.columns.requests'), align: 'right', render: (node) => <Count value={node.inFlightRequests} /> },
    { key: 'tcpConnections', label: t('warden.pages.proxy.columns.tcp'), align: 'right', render: (node) => <Count value={node.tcpConnections} /> },
    { key: 'webSocketConnections', label: t('warden.pages.proxy.columns.webSockets'), align: 'right', render: (node) => <Count value={node.webSocketConnections} /> },
  ];

  const reporter = answeredBy(nodes.items, instances.items);

  const instanceColumns = [
    {
      key: 'id',
      label: t('warden.fields.instance'),
      render: (instance) => (
        <span className="row warden-nowrap">
          <CopyableId value={instance.id} />
          {reporter && instance.id === reporter ? (
            <Badge tone="info" title={t('warden.pages.proxy.selfHelp')}>
              {t('warden.pages.proxy.self')}
            </Badge>
          ) : null}
          <button
            type="button"
            className="button-icon"
            onClick={() => setJson(instance)}
            title={t('warden.pages.proxy.jsonFor', { name: instance.id })}
            aria-label={t('warden.pages.proxy.jsonFor', { name: instance.id })}
          >
            <EyeIcon size={16} />
          </button>
        </span>
      ),
    },
    {
      key: 'status',
      label: t('warden.pages.proxy.columns.status'),
      render: (instance) => (
        <span className="row">
          <Badge tone={instance.alive ? 'success' : 'danger'}>{instance.alive ? t('warden.pages.proxy.alive') : t('warden.pages.proxy.expired')}</Badge>
          {instance.draining ? (
            <Badge tone="warning" title={t('warden.pages.proxy.shuttingDownHelp')}>
              {t('warden.pages.proxy.shuttingDown')}
            </Badge>
          ) : null}
        </span>
      ),
    },
    {
      key: 'version',
      label: t('warden.fields.version'),
      render: (instance) => instance.version || <span className="muted" title={t('warden.pages.proxy.versionUnknown')}>{t('warden.common.unknown')}</span>,
    },
    { key: 'startedUtc', label: t('warden.pages.proxy.columns.started'), render: (instance) => when(instance.startedUtc) },
    {
      key: 'lastHeartbeatUtc',
      label: t('warden.fields.lastHeartbeat'),
      render: (instance) => (
        <span className="warden-stack-cell">
          {when(instance.lastHeartbeatUtc)}
          {instance.expiresUtc ? (
            <span className="muted warden-small" title={formatters.dateTime(instance.expiresUtc)}>
              {t('warden.pages.proxy.heartbeatExpires', { when: formatters.relative(instance.expiresUtc) })}
            </span>
          ) : null}
        </span>
      ),
    },
    {
      key: 'leases',
      label: t('warden.pages.proxy.columns.leases'),
      render: (instance) =>
        instance.leases?.length ? (
          <span className="chip-list">
            {instance.leases.map((lease) => (
              <CopyableId key={lease} value={lease} />
            ))}
          </span>
        ) : (
          <span className="muted">{t('warden.common.none')}</span>
        ),
    },
  ];

  const surfaceColumns = [
    { key: 'instance', label: t('warden.fields.instance'), cellClass: 'mono', render: (surface) => <CopyableId value={surface.instance} /> },
    { key: 'port', label: t('warden.pages.proxy.columns.port'), cellClass: 'mono', render: (surface) => surface.port },
    {
      key: 'healthy',
      label: t('warden.fields.health'),
      render: (surface) => <Badge tone={surface.healthy ? 'success' : 'danger'}>{surface.healthy ? t('warden.health.healthy') : t('warden.health.unhealthy')}</Badge>,
    },
    { key: 'draining', label: t('warden.fields.draining'), render: (surface) => (surface.draining ? t('warden.common.yes') : t('warden.common.no')) },
    { key: 'inFlightRequests', label: t('warden.pages.proxy.columns.requests'), align: 'right', render: (surface) => <Count value={surface.inFlightRequests} /> },
    { key: 'tcpConnections', label: t('warden.pages.proxy.columns.tcp'), align: 'right', render: (surface) => <Count value={surface.tcpConnections} /> },
  ];


  const confirmDrain = async () => {
    const target = drain;
    const id = nodeKey(target);
    try {
      if (target.drainRequested) {
        await api.undrainNode(id);
        notify(t('warden.pages.proxy.undrained', { node: id }), 'success');
      } else {
        await api.drainNode(id);
        notify(t('warden.pages.proxy.drained', { node: id }), 'success');
      }
    } catch (error) {
      notify(error?.status === 403 ? t('warden.states.forbidden') : error?.message || t('warden.states.failed'), 'danger');
    }
    setDrain(null);
    await load();
  };

  const refresh = (
    <button
      type="button"
      className="button-icon"
      onClick={() => {
        setReloads((previous) => previous + 1);
        void load();
      }}
      title={t('warden.common.refresh')}
      aria-label={t('warden.common.refresh')}
    >
      <RefreshIcon size={16} />
    </button>
  );

  const drainId = nodeKey(drain);
  const undraining = Boolean(drain?.drainRequested);

  return (
    <div className="page">
      <PageHeader title={t('warden.nav.proxy')} subtitle={t('warden.pages.proxy.summary')} actions={refresh} />
      {!nodes.loaded ? (
        <LoadingState />
      ) : (
        <>
          <div className="banner banner-info" role="note">
            <InfoIcon size={16} />
            <span>
              {reporter ? t('warden.pages.proxy.reportedBy', { instance: reporter }) : t('warden.pages.proxy.reportedByUnknown')}
              {draining ? ` ${t('warden.pages.proxy.polling', { seconds: DRAIN_POLL_MS / 1000 })}` : null}
            </span>
          </div>
          <Card title={t('warden.pages.proxy.nodes')} help={t('warden.pages.proxy.nodesHelp')}>
            {nodes.error ? <FailureState error={nodes.error} onRetry={() => void load()} /> : null}
            <DataTable columns={nodeColumns} items={nodes.items} rowId={nodeKey} emptyMessage={nodes.error ? t('warden.common.none') : t('warden.pages.proxy.noNodes')} />
          </Card>
          <StorageNodes reloadKey={reloads} />
          <Card title={t('warden.pages.proxy.instances')} help={t('warden.pages.proxy.instancesHelp')}>
            {instances.error ? <FailureState error={instances.error} onRetry={() => void load()} /> : null}
            <DataTable
              columns={instanceColumns}
              items={instances.items}
              rowId={(instance) => instance.id}
              emptyMessage={instances.error ? t('warden.common.none') : t('warden.pages.proxy.noInstances')}
            />
          </Card>
        </>
      )}

      <Modal open={Boolean(details)} onClose={() => setDetails(null)} title={t('warden.pages.proxy.detailsTitle', { node: nodeKey(details) })} size="large">
        {details ? (
          <div className="stack">
            {details.lastError ? (
              <div className="banner banner-warning" role="note">
                <span>{t('warden.pages.proxy.lastError', { error: details.lastError })}</span>
              </div>
            ) : null}
            <p className="muted">{t('warden.pages.proxy.surfacesHelp', { instance: details.reportedBy || t('warden.common.unknown') })}</p>
            <DataTable columns={surfaceColumns} items={details.surfaces || []} rowId={(surface) => surface.instance} emptyMessage={t('warden.common.none')} />
            <JsonViewer value={details} />
          </div>
        ) : null}
      </Modal>

      <Modal open={Boolean(json)} onClose={() => setJson(null)} title={t('warden.actions.viewJson')} size="large">
        <JsonViewer value={json} />
      </Modal>

      <ConfirmModal
        open={Boolean(drain)}
        danger={!undraining}
        title={undraining ? t('warden.confirm.undrainTitle') : t('warden.confirm.drainTitle')}
        message={t(undraining ? 'warden.confirm.undrainMessage' : 'warden.confirm.drainMessage', { node: drainId })}
        detail={
          undraining
            ? drain?.present === false
              ? t('warden.pages.proxy.undrainGoneDetail')
              : t('warden.pages.proxy.undrainDetail')
            : t('warden.pages.proxy.drainDetail')
        }
        confirmLabel={undraining ? t('warden.actions.undrain') : t('warden.actions.drain')}
        cancelLabel={t('warden.common.cancel')}
        onCancel={() => setDrain(null)}
        onConfirm={confirmDrain}
      />
    </div>
  );
}
