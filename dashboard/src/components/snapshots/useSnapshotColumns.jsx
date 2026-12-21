/**
 * The columns every snapshot table shares: name (a link to the snapshot's page), container (on the node-wide list),
 * kind, state, instant, objects, size (hidden at first), exclusive bytes, and expiry.
 */

import React from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { SnapshotKindLabel, SnapshotStateBadge } from './SnapshotDialogs.jsx';
import { containerTabPath } from '@utils/snapshots.js';

export default function useSnapshotColumns({ linkTo, container = null }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return [
    {
      key: 'Name',
      label: t('common.name'),
      required: true,
      render: (item) => (
        <Link to={linkTo(item)} className="link-text" onClick={(event) => event.stopPropagation()}>
          <strong>{item.Name}</strong>
        </Link>
      ),
    },
    ...(container
      ? []
      : [
          {
            key: 'ContainerName',
            label: t('search.container'),
            render: (item) => (
              <Link to={containerTabPath(item.ContainerName, 'snapshots')} onClick={(event) => event.stopPropagation()}>
                {item.ContainerName}
              </Link>
            ),
          },
        ]),
    { key: 'Kind', label: t('snapshots.kindLabel'), render: (item) => <SnapshotKindLabel kind={item.Kind} /> },
    { key: 'State', label: t('common.status'), render: (item) => <SnapshotStateBadge state={item.State} /> },
    {
      key: 'AsOfUtc',
      label: t('snapshots.asOf'),
      tooltip: t('snapshots.asOfHint'),
      render: (item) => (item.AsOfUtc ? <span title={formatters.dateTime(item.AsOfUtc)}>{formatters.dateTimeShort(item.AsOfUtc)}</span> : <span className="muted">—</span>),
    },
    { key: 'ObjectCount', label: t('containers.objects'), align: 'right', render: (item) => formatters.number(item.ObjectCount) },
    { key: 'TotalBytes', label: t('containers.size'), align: 'right', defaultHidden: true, render: (item) => formatters.bytes(item.TotalBytes) },
    {
      key: 'ExclusiveBytes',
      label: t('snapshots.exclusiveBytes'),
      tooltip: t('snapshots.exclusiveBytesHint'),
      align: 'right',
      render: (item) =>
        item.ExclusiveBytes === null || item.ExclusiveBytes === undefined ? (
          <span className="muted" title={t('snapshots.exclusiveBytesPending')}>
            —
          </span>
        ) : (
          <span title={item.ExclusiveBytesUtc ? t('snapshots.exclusiveBytesAt', { time: formatters.dateTime(item.ExclusiveBytesUtc) }) : undefined}>{formatters.bytes(item.ExclusiveBytes)}</span>
        ),
    },
    {
      key: 'ExpiresUtc',
      label: t('backups.expires'),
      render: (item) => (item.ExpiresUtc ? <span title={formatters.dateTime(item.ExpiresUtc)}>{formatters.relative(item.ExpiresUtc)}</span> : <span className="muted">{t('expiry.never')}</span>),
    },
  ];
}
