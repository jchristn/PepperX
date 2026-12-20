/** The volumes table, for all of them or for those of one storage node, with their menu. */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { bytesToMove, fillPercent, volumeActions } from '@utils/storage.js';
import { FillMeter, StateBadge, When } from './Meters.jsx';
import { actionItems } from './StorageActionDialog.jsx';

/** How far a volume's integrity check is, beside when the last one ended. */
function IntegrityCell({ volume }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const isUnderWay = volume.ScrubBytesTotal > 0 && volume.ScrubBytesVerified > 0 && volume.ScrubBytesVerified < volume.ScrubBytesTotal;
  return (
    <span className="cell-stack">
      <When value={volume.LastScrubCompletedUtc} missing={t('storage.volumes.notChecked')} />
      {isUnderWay ? (
        <span className="cell-note">
          {t('storage.overview.integrityRound')}: {formatters.percent(volume.ScrubBytesVerified / volume.ScrubBytesTotal, 0)}
        </span>
      ) : null}
    </span>
  );
}

/**
 * @param {object} props
 * @param {object} props.list From `useListState`.
 * @param {{ items: object[], totalCount: number }} props.page
 * @param {Map<string, object>} props.nodes Storage nodes by ID.
 * @param {(id: string) => string} props.hostOf The name of a storage node.
 * @param {number} props.volumeCount How many volumes the cluster has: the only one cannot be drained.
 * @param {object[]} [props.jobs] Open storage jobs, for how much a drain still has to move.
 */
export default function VolumesTable({ list, page, nodes, hostOf, volumeCount, jobs = [], showNode = true, readOnly, onAction, onJson }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return (
    <TableFrame
      {...list.frame}
      items={page.items}
      totalRecords={page.totalCount}
      rowId={(item) => item.Id}
      emptyMessage={t('storage.volumes.empty')}
      columns={[
        {
          key: 'volume',
          label: t('storage.volumes.volume'),
          render: (item) => (
            <span className="cell-stack">
              <strong className="mono break-all volume-path">{item.Path}</strong>
              <CopyableId value={item.Id} />
            </span>
          ),
        },
        ...(showNode
          ? [
              {
                key: 'node',
                label: t('cluster.columns.storageNode'),
                render: (item) => <Link to={`/cluster/storage-nodes/${encodeURIComponent(item.StorageNodeId)}`}>{hostOf(item.StorageNodeId)}</Link>,
              },
            ]
          : []),
        {
          key: 'state',
          label: t('cluster.columns.state'),
          render: (item) => (
            <span className="cell-stack">
              <span className="badge-row">
                {/* What a storage node last said about its disks is out of date once it is down. */}
                {nodes.get(item.StorageNodeId)?.State === 'Down' && item.Health !== 'Failed' ? (
                  <Badge tone="danger" title={t('storage.volumes.nodeDownHint')}>
                    {t('storage.volumes.nodeDown')}
                  </Badge>
                ) : (
                  <StateBadge group="volumeHealth" value={item.Health} />
                )}
                {item.State === 'Active' ? null : <StateBadge group="volumeState" value={item.State} />}
              </span>
              {item.DrainedByErrors ? <span className="cell-note">{t('storage.volumes.autoDrained')}</span> : null}
              {!item.DrainedByErrors && item.State === 'Draining' ? (
                <span className="cell-note">{t('cluster.leftToMove', { bytes: formatters.bytes(bytesToMove(item, jobs)) })}</span>
              ) : null}
              {item.LastError ? <span className="cell-secondary break-all">{item.LastError}</span> : null}
            </span>
          ),
        },
        { key: 'used', label: t('cluster.columns.used'), render: (item) => <FillMeter name={item.Path} percent={fillPercent(item)} /> },
        { key: 'free', label: t('cluster.free'), align: 'right', render: (item) => formatters.bytes(item.FreeBytes) },
        { key: 'errors', label: t('cluster.columns.errors'), align: 'right', render: (item) => formatters.number(item.ErrorCount) },
        { key: 'integrity', label: t('storage.volumes.integrity'), render: (item) => <IntegrityCell volume={item} /> },
        {
          key: 'actions',
          label: '',
          style: { width: '48px' },
          render: (item) => (
            <ActionMenu
              label={t('storage.volumeActions.actionsFor', { volume: item.Path, host: hostOf(item.StorageNodeId) })}
              items={[
                ...actionItems(t, volumeActions(item, { node: nodes.get(item.StorageNodeId), isOnly: volumeCount < 2, readOnly }), (action) => onAction(action, item)),
                { key: 'json', label: t('common.viewJson'), onClick: () => onJson(item) },
              ]}
            />
          ),
        },
      ]}
    />
  );
}
